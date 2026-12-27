using System.Collections.Concurrent;
using System.Diagnostics;

namespace ThemeEditor.Web;

public sealed record DaemonState(string Mode, bool? Running, string? Message);

public sealed record RestartResult(bool Ok, string Message);

/// <summary>Restarts a display's lcd4linux so it picks up a new config. Each display has its own process.</summary>
public interface IDaemonControl
{
    DaemonState State(LcdDisplay display);

    /// <summary>The last lines that lcd4linux or the restart command printed.</summary>
    IReadOnlyList<string> RecentOutput(LcdDisplay display);

    /// <summary>Also starts lcd4linux for a display that was just added.</summary>
    Task<RestartResult> RestartAsync(LcdDisplay display, CancellationToken cancellationToken);

    /// <summary>Null when displays can be added and removed here, or how to do it instead.</summary>
    string? HowToChangeDisplays { get; }

    /// <summary>Stops lcd4linux for a display that is being removed.</summary>
    Task StopAsync(LcdDisplay display, CancellationToken cancellationToken);
}

/// <summary>Keeps the last few hundred lines of output.</summary>
internal sealed class OutputLog
{
    private const int Capacity = 300;
    private readonly Queue<string> _lines = new();

    public void Add(string? line)
    {
        if (line == null) return;
        lock (_lines)
        {
            _lines.Enqueue($"{DateTime.Now:HH:mm:ss} {line}");
            while (_lines.Count > Capacity) _lines.Dequeue();
        }
    }

    public IReadOnlyList<string> Snapshot()
    {
        lock (_lines) return _lines.ToArray();
    }
}

/// <summary>Someone else runs lcd4linux; the server only writes the config.</summary>
internal sealed class UnmanagedDaemon : IDaemonControl
{
    private const string Message = "lcd4linux is not managed by this server. Restart it yourself to pick up changes.";

    public DaemonState State(LcdDisplay display) => new("none", null, Message);

    public IReadOnlyList<string> RecentOutput(LcdDisplay display) => Array.Empty<string>();

    public Task<RestartResult> RestartAsync(LcdDisplay display, CancellationToken cancellationToken) =>
        Task.FromResult(new RestartResult(false, Message));

    public string HowToChangeDisplays => "lcd4linux is not managed by this server, so displays can't be added or removed here.";

    public Task StopAsync(LcdDisplay display, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Restarts lcd4linux with a shell command, such as systemctl on a host install.</summary>
internal sealed class CommandDaemon(EditorOptions options, ILogger<CommandDaemon> logger) : IDaemonControl
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<string, OutputLog> _logs = new();
    private readonly ConcurrentDictionary<string, string> _lastResults = new();

    public DaemonState State(LcdDisplay display) => new("command", null, _lastResults.GetValueOrDefault(display.Name));

    public IReadOnlyList<string> RecentOutput(LcdDisplay display) => LogOf(display).Snapshot();

    public string HowToChangeDisplays =>
        "Each display has its own service here. Use sudo lcd4linux-theme add and sudo lcd4linux-theme remove.";

    public Task StopAsync(LcdDisplay display, CancellationToken cancellationToken) => Task.CompletedTask;

    private OutputLog LogOf(LcdDisplay display) => _logs.GetOrAdd(display.Name, _ => new OutputLog());

    public async Task<RestartResult> RestartAsync(LcdDisplay display, CancellationToken cancellationToken)
    {
        // A display's name is only letters, digits, - and _, so it needs no quoting.
        var command = display.IsMain ? options.RestartCommand : options.DisplayRestartCommand.Replace("{display}", display.Name);
        var log = LogOf(display);
        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", command } }
            : new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", command } };
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.UseShellExecute = false;

        log.Add($"$ {command}");
        try
        {
            using var process = new Process { StartInfo = start };
            process.OutputDataReceived += (_, e) => log.Add(e.Data);
            process.ErrorDataReceived += (_, e) => log.Add(e.Data);
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Timeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                return Finish(display, false, $"The restart command did not finish within {Timeout.TotalSeconds:0} seconds.");
            }

            return process.ExitCode == 0
                ? Finish(display, true, "lcd4linux restarted.")
                : Finish(display, false, $"The restart command exited with code {process.ExitCode}. See the log.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            logger.LogWarning(ex, "Could not run the restart command");
            return Finish(display, false, $"Could not run the restart command: {ex.Message}");
        }
    }

    private RestartResult Finish(LcdDisplay display, bool ok, string message)
    {
        LogOf(display).Add(message);
        _lastResults[display.Name] = message;
        return new RestartResult(ok, message);
    }
}

/// <summary>Runs lcd4linux itself, one process per display. Meant for a container.</summary>
internal sealed class ChildDaemon(EditorOptions options, DisplayCatalog displays, ILogger<ChildDaemon> logger) : IHostedService, IDaemonControl
{
    private readonly Dictionary<string, ChildProcess> _processes = new();
    private bool _stopping;

    public DaemonState State(LcdDisplay display) => Get(display)?.State ?? new DaemonState("child", false, "Not started");

    public IReadOnlyList<string> RecentOutput(LcdDisplay display) => Get(display)?.RecentOutput ?? Array.Empty<string>();

    public string? HowToChangeDisplays => null;

    public async Task<RestartResult> RestartAsync(LcdDisplay display, CancellationToken cancellationToken) =>
        await StartAsync(display)
            ? new RestartResult(true, "lcd4linux is starting.")
            : Get(display)?.Restart() ?? new RestartResult(false, "The server is shutting down.");

    public async Task StopAsync(LcdDisplay display, CancellationToken cancellationToken)
    {
        ChildProcess? process;
        lock (_processes) _processes.Remove(display.Name, out process);
        if (process == null) return;
        await process.StopAsync(cancellationToken);
        process.Dispose();
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var display in displays.List()) await StartAsync(display);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        List<ChildProcess> all;
        lock (_processes)
        {
            _stopping = true;
            all = _processes.Values.ToList();
        }
        return Task.WhenAll(all.Select(p => p.StopAsync(cancellationToken)));
    }

    private ChildProcess? Get(LcdDisplay display)
    {
        lock (_processes) return _processes.GetValueOrDefault(display.Name);
    }

    /// <summary>Returns false when the display already has a process, or the server is stopping.</summary>
    private async Task<bool> StartAsync(LcdDisplay display)
    {
        ChildProcess process;
        lock (_processes)
        {
            if (_stopping || _processes.ContainsKey(display.Name)) return false;
            process = _processes[display.Name] = new ChildProcess(options, display, logger);
        }
        await process.StartAsync(CancellationToken.None);
        return true;
    }
}

/// <summary>
/// Runs one display's lcd4linux as a child process and keeps it running, the way systemd
/// does on a host: when it exits it is started again after a pause, and a
/// restart stops it and starts it at once.
/// </summary>
internal sealed class ChildProcess(EditorOptions options, LcdDisplay display, ILogger logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(10);
    private readonly OutputLog _log = new();
    private readonly SemaphoreSlim _wake = new(0, 1);
    private volatile Process? _process;
    private volatile string? _message = "Starting";

    public DaemonState State
    {
        get
        {
            var process = _process;
            bool running = process != null && !SafeHasExited(process);
            return new DaemonState("child", running, running ? $"Running (pid {process!.Id})" : _message);
        }
    }

    public IReadOnlyList<string> RecentOutput => _log.Snapshot();

    public RestartResult Restart()
    {
        if (!File.Exists(display.ConfigFile))
            return new RestartResult(false, "There is no config yet. Apply a theme first.");

        try { _wake.Release(); } catch (SemaphoreFullException) { }
        return new RestartResult(true, "lcd4linux is restarting.");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (!File.Exists(display.ConfigFile))
            {
                _message = "Waiting for a config. Apply a theme to start lcd4linux.";
                await WaitForWakeAsync(Task.Delay(RetryDelay, stoppingToken), stoppingToken);
                continue;
            }

            var process = Start();
            if (process == null)
            {
                await WaitForWakeAsync(Task.Delay(RetryDelay, stoppingToken), stoppingToken);
                continue;
            }

            _process = process;
            bool restartRequested = await WaitForWakeAsync(process.WaitForExitAsync(stoppingToken), stoppingToken);
            Stop(process);
            _process = null;

            if (stoppingToken.IsCancellationRequested) break;
            if (restartRequested)
            {
                _log.Add("Restarting lcd4linux");
                process.Dispose();
                continue;
            }

            _message = $"lcd4linux exited with code {process.ExitCode}. Trying again in {RetryDelay.TotalSeconds:0} seconds.";
            _log.Add(_message);
            process.Dispose();
            await WaitForWakeAsync(Task.Delay(RetryDelay, stoppingToken), stoppingToken);
        }
    }

    private Process? Start()
    {
        var start = new ProcessStartInfo(options.Lcd4LinuxPath)
        {
            ArgumentList = { "-F", "-f", display.ConfigFile },
            WorkingDirectory = options.DataDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        // As in lcd4linux-ax206@.service: themes that keep a temp file have one per display.
        if (!display.IsMain) start.Environment["LCD4LINUX_DISPLAY"] = display.Name;
        try
        {
            var process = new Process { StartInfo = start };
            process.OutputDataReceived += (_, e) => _log.Add(e.Data);
            process.ErrorDataReceived += (_, e) => _log.Add(e.Data);
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            _log.Add($"Started lcd4linux (pid {process.Id})");
            return process;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            _message = $"Could not start {options.Lcd4LinuxPath}: {ex.Message}";
            _log.Add(_message);
            logger.LogError(ex, "Could not start lcd4linux");
            return null;
        }
    }

    private static void Stop(Process process)
    {
        if (SafeHasExited(process)) return;
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(5000);
        }
        catch (InvalidOperationException) { }
    }

    private static bool SafeHasExited(Process process)
    {
        try { return process.HasExited; }
        catch (InvalidOperationException) { return true; }
    }

    /// <summary>Waits for <paramref name="other"/> or a restart request; true when a restart was requested.</summary>
    private async Task<bool> WaitForWakeAsync(Task other, CancellationToken stoppingToken)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var wake = _wake.WaitAsync(cancel.Token);
        try
        {
            await Task.WhenAny(wake, other);
        }
        finally
        {
            cancel.Cancel();
        }

        // Only the wait is awaited: other may be a process that is still running.
        try { await wake; } catch (OperationCanceledException) { }
        return wake.IsCompletedSuccessfully;
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        var process = _process;
        if (process != null) Stop(process);
    }
}
