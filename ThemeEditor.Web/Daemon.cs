using System.Diagnostics;

namespace ThemeEditor.Web;

public sealed record DaemonState(string Mode, bool? Running, string? Message);

public sealed record RestartResult(bool Ok, string Message);

/// <summary>Restarts lcd4linux so it picks up a new config.</summary>
public interface IDaemonControl
{
    DaemonState State { get; }

    /// <summary>The last lines lcd4linux or the restart command printed.</summary>
    IReadOnlyList<string> RecentOutput { get; }

    Task<RestartResult> RestartAsync(CancellationToken cancellationToken);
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
    public DaemonState State { get; } = new("none", null, "lcd4linux is not managed by this server. Restart it yourself to pick up changes.");

    public IReadOnlyList<string> RecentOutput { get; } = Array.Empty<string>();

    public Task<RestartResult> RestartAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new RestartResult(false, State.Message!));
}

/// <summary>Restarts lcd4linux with a shell command, such as systemctl on a host install.</summary>
internal sealed class CommandDaemon(EditorOptions options, ILogger<CommandDaemon> logger) : IDaemonControl
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private readonly OutputLog _log = new();
    private string? _lastResult;

    public DaemonState State => new("command", null, _lastResult);

    public IReadOnlyList<string> RecentOutput => _log.Snapshot();

    public async Task<RestartResult> RestartAsync(CancellationToken cancellationToken)
    {
        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", options.RestartCommand } }
            : new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", options.RestartCommand } };
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.UseShellExecute = false;

        _log.Add($"$ {options.RestartCommand}");
        try
        {
            using var process = new Process { StartInfo = start };
            process.OutputDataReceived += (_, e) => _log.Add(e.Data);
            process.ErrorDataReceived += (_, e) => _log.Add(e.Data);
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
                return Finish(false, $"The restart command did not finish within {Timeout.TotalSeconds:0} seconds.");
            }

            return process.ExitCode == 0
                ? Finish(true, "lcd4linux restarted.")
                : Finish(false, $"The restart command exited with code {process.ExitCode}. See the log.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            logger.LogWarning(ex, "Could not run the restart command");
            return Finish(false, $"Could not run the restart command: {ex.Message}");
        }
    }

    private RestartResult Finish(bool ok, string message)
    {
        _log.Add(message);
        _lastResult = message;
        return new RestartResult(ok, message);
    }
}

/// <summary>
/// Runs lcd4linux as a child process and keeps it running, the way systemd
/// does on a host: when it exits it is started again after a pause, and a
/// restart stops it and starts it at once. Meant for a container.
/// </summary>
internal sealed class ChildDaemon(EditorOptions options, ILogger<ChildDaemon> logger) : BackgroundService, IDaemonControl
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

    public Task<RestartResult> RestartAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(options.ConfigFile))
            return Task.FromResult(new RestartResult(false, "There is no config yet. Apply a theme first."));

        try { _wake.Release(); } catch (SemaphoreFullException) { }
        return Task.FromResult(new RestartResult(true, "lcd4linux is restarting."));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (!File.Exists(options.ConfigFile))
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
            ArgumentList = { "-F", "-f", options.ConfigFile },
            WorkingDirectory = options.DataDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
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
