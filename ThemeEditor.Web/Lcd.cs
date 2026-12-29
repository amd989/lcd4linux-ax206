using System.Text;
using ThemeEditor.Models;
using ThemeEditor.Rendering;

namespace ThemeEditor.Web;

public sealed record ThemeInfo(string Name, string File)
{
    internal string FullPath { get; init; } = "";
}

/// <summary>The themes installed under DataDir/themes, one folder each, like lcd4linux-theme lists them.</summary>
public sealed class ThemeCatalog(EditorOptions options)
{
    public IReadOnlyList<ThemeInfo> List()
    {
        if (!Directory.Exists(options.ThemesDir)) return Array.Empty<ThemeInfo>();

        var themes = new List<ThemeInfo>();
        foreach (var dir in Directory.GetDirectories(options.ThemesDir).Order(StringComparer.Ordinal))
        {
            // The first .conf in shell glob order, as lcd4linux-theme picks it.
            var conf = Directory.GetFiles(dir, "*.conf").Order(StringComparer.Ordinal).FirstOrDefault();
            if (conf == null) continue;
            var name = Path.GetFileName(dir);
            themes.Add(new ThemeInfo(name, Path.GetRelativePath(options.DataDir, conf).Replace('\\', '/')) { FullPath = conf });
        }
        return themes;
    }

    /// <summary>Looks a theme up by name. Only listed names match, so a name can't reach outside the themes folder.</summary>
    public ThemeInfo? Find(string name) => List().FirstOrDefault(t => t.Name == name);

    public Theme Load(ThemeInfo theme) => Theme.Load(theme.FullPath, options.DataDir);
}

public sealed record ActiveStatus(bool Exists, string? Theme, bool Modified);

/// <summary>The configs lcd4linux runs, changed the same way lcd4linux-theme changes them.</summary>
public sealed class ActiveConfig(EditorOptions options, DisplayCatalog displays, TimeProvider clock)
{
    // One for all displays: a change to one looks at the ports of the others.
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ActiveStatus Status(LcdDisplay display)
    {
        if (!File.Exists(display.ConfigFile)) return new ActiveStatus(false, null, false);
        if (!File.Exists(display.MarkerFile)) return new ActiveStatus(true, null, false);

        var theme = File.ReadAllText(display.MarkerFile).Trim();
        return new ActiveStatus(true, theme.Length == 0 ? null : theme, IsNewerThanMarker(display));
    }

    public Theme? Load(LcdDisplay display) =>
        File.Exists(display.ConfigFile) ? Theme.Load(display.ConfigFile, options.DataDir) : null;

    /// <summary>The display's Port, or null when it has none or it is an expression.</summary>
    public string? Port(LcdDisplay display) => Load(display) is { } config ? DisplaySettings.Read(config).Port : null;

    /// <summary>
    /// Installs a theme as a display's config, keeping the settings that belong to
    /// the display (see <see cref="DisplaySettings"/>): backs up a config that differs,
    /// writes it readable by its owner only (a config can hold passwords)
    /// and records the theme name.
    /// </summary>
    public Task<string?> ApplyAsync(LcdDisplay display, ThemeInfo theme, CancellationToken cancellationToken) =>
        WithGateAsync(() =>
        {
            var current = Load(display);
            var settings = current == null ? new DisplaySettings(null, null, null) : DisplaySettings.Read(current);
            return ApplyAsync(display, theme, settings, cancellationToken);
        }, cancellationToken);

    /// <summary>
    /// Adds a display with a theme on a USB port. The main display has to be tied to
    /// its own port, as it could pick the new display otherwise; when it isn't yet,
    /// <paramref name="mainPort"/> says where it is. Returns whether that changed it.
    /// </summary>
    public Task<bool> AddAsync(string name, string port, ThemeInfo theme, string? mainPort, CancellationToken cancellationToken) =>
        WithGateAsync(async () =>
        {
            var display = displays.New(name);
            CheckPort(display, port);

            var main = Load(displays.Main) ?? throw new DisplayException("Set up the first display before adding another: apply a theme to it.");
            bool pinMain = DisplaySettings.IsAx206(main) && !DisplaySettings.IsPhysicalPort(DisplaySettings.Read(main).Port);
            if (pinMain)
            {
                if (string.IsNullOrEmpty(mainPort))
                    throw new DisplayException("The first display isn't tied to a USB port yet, so the two could swap. Choose the port it is on too.");
                CheckPort(displays.Main, mainPort);
                if (mainPort == port) throw new DisplayException("Both displays can't be on the same USB port.");
                await SetPortAsync(displays.Main, main, mainPort, cancellationToken);
            }

            await ApplyAsync(display, theme, new DisplaySettings(port, null, null), cancellationToken);
            return pinMain;
        }, cancellationToken);

    /// <summary>Takes an added display off the list, keeping its config as a backup.</summary>
    public Task<string> RemoveAsync(LcdDisplay display, CancellationToken cancellationToken) =>
        WithGateAsync(() =>
        {
            var backup = Backup(display);
            File.Delete(display.ConfigFile);
            File.Delete(display.MarkerFile);
            return Task.FromResult(backup);
        }, cancellationToken);

    /// <summary>Text of a display's config, or null when there is none.</summary>
    public string? ReadSource(LcdDisplay display) => Load(display)?.Document.ToText();

    /// <summary>Saves new text over a display's config, keeping its encoding and permissions.</summary>
    public Task SaveSourceAsync(LcdDisplay display, string text, CancellationToken cancellationToken) =>
        WithGateAsync(() =>
        {
            var existing = Load(display);
            if (existing != null)
            {
                existing.WithText(text).Save(display.ConfigFile);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(display.ConfigFile)!);
                Theme.FromText(text, options.DataDir).Save(display.ConfigFile);
                MakeOwnerOnly(display.ConfigFile);
            }
            return Task.FromResult(true);
        }, cancellationToken);

    private async Task<string?> ApplyAsync(LcdDisplay display, ThemeInfo theme, DisplaySettings settings, CancellationToken cancellationToken)
    {
        var incoming = Theme.Load(theme.FullPath, options.DataDir);
        var taken = Others(display).Select(d => DisplaySettings.Read(d.Config).VncPort).OfType<int>().ToList();
        settings.ApplyTo(incoming, taken);
        if (!display.IsMain && DisplaySettings.IsAx206(incoming) && !DisplaySettings.IsPhysicalPort(DisplaySettings.Read(incoming).Port))
            throw new DisplayException($"The {display.Name} display has no USB port, so it could take over another display. Set its Port to one such as 'usb:1-6' first.");

        var backup = await InstallAsync(display, incoming, cancellationToken);
        // Written after the config so it is not older than it, which would read as "modified".
        await File.WriteAllTextAsync(display.MarkerFile, theme.Name + "\n", cancellationToken);
        return backup;
    }

    private async Task SetPortAsync(LcdDisplay display, Theme config, string port, CancellationToken cancellationToken)
    {
        bool marked = File.Exists(display.MarkerFile) && !IsNewerThanMarker(display);
        new DisplaySettings(port, null, null).ApplyTo(config, Array.Empty<int>());
        await InstallAsync(display, config, cancellationToken);
        // A new port doesn't make it an edited theme.
        if (marked) File.SetLastWriteTimeUtc(display.MarkerFile, File.GetLastWriteTimeUtc(display.ConfigFile));
    }

    private void CheckPort(LcdDisplay display, string port)
    {
        if (!DisplaySettings.IsPhysicalPort(port))
            throw new DisplayException($"'{port}' is not a USB port. Use a name such as usb:1-5.");
        foreach (var other in Others(display))
            if (DisplaySettings.Read(other.Config).Port == port)
                throw new DisplayException($"{port} is already used by the {other.Display.Name} display.");
    }

    private IEnumerable<(LcdDisplay Display, Theme Config)> Others(LcdDisplay display) =>
        from other in displays.List()
        where other.Name != display.Name
        let config = Load(other)
        where config != null
        select (other, config);

    /// <summary>Puts a config in place in one step. Returns the backup of the one it replaces, if that differs.</summary>
    private async Task<string?> InstallAsync(LcdDisplay display, Theme config, CancellationToken cancellationToken)
    {
        var bytes = config.ToBytes();
        string? backup = null;
        if (File.Exists(display.ConfigFile) &&
            !(await File.ReadAllBytesAsync(display.ConfigFile, cancellationToken)).AsSpan().SequenceEqual(bytes))
            backup = Backup(display);

        Directory.CreateDirectory(Path.GetDirectoryName(display.ConfigFile)!);
        var temp = TempPathFor(display.ConfigFile);
        try
        {
            await File.WriteAllBytesAsync(temp, bytes, cancellationToken);
            MakeOwnerOnly(temp);
            File.Move(temp, display.ConfigFile, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
        return backup;
    }

    private string Backup(LcdDisplay display)
    {
        var name = $"{display.ConfigFile}.bak.{clock.GetLocalNow():yyyyMMdd-HHmmss}";
        var backup = name;
        for (int i = 1; File.Exists(backup); i++) backup = $"{name}-{i}";
        File.Copy(display.ConfigFile, backup);
        MakeOwnerOnly(backup);
        return backup;
    }

    private async Task<T> WithGateAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try { return await action(); }
        finally { _gate.Release(); }
    }

    private static bool IsNewerThanMarker(LcdDisplay display) =>
        File.GetLastWriteTimeUtc(display.ConfigFile) > File.GetLastWriteTimeUtc(display.MarkerFile);

    private static string TempPathFor(string target) =>
        Path.Combine(Path.GetDirectoryName(target) ?? ".", "." + Path.GetFileName(target) + "." + Path.GetRandomFileName() + ".tmp");

    private static void MakeOwnerOnly(string path)
    {
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Renders a theme to PNG with the same renderer as the desktop editor.</summary>
public static class Preview
{
    /// <summary>Default sample level for live readings, in percent, as in the desktop editor.</summary>
    public const double DefaultLevel = RenderedTheme.DefaultLevel;

    public static byte[] RenderPng(Theme theme, double level, DateTime now)
    {
        using var rendered = RenderedTheme.Render(theme, RenderedTheme.Level(level), now);
        return rendered.ToPng();
    }
}

/// <summary>
/// Editing needs the password, sent as HTTP Basic auth (any user name). The
/// page sends it from script rather than letting the browser remember it, so
/// another site can't make the browser send it (no cross-site request forgery).
/// </summary>
public static class EditorAuth
{
    /// <param name="allowBearer">Also takes the password as a bearer token, the way MCP clients send one.</param>
    public static IResult? Check(HttpContext context, EditorOptions options, bool allowBearer = false)
    {
        if (!options.EditingEnabled)
            return Results.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "Editing is off",
                detail: "Set a password (ThemeEditor__Password) to apply themes, edit the config or restart lcd4linux.");

        var header = context.Request.Headers.Authorization.ToString();
        return HasPassword(header, options.Password!) || (allowBearer && IsBearer(header, options.Password!))
            ? null
            : Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Wrong or missing password");
    }

    internal static bool HasPassword(string header, string password)
    {
        const string scheme = "Basic ";
        if (!header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) return false;

        string decoded;
        try
        {
            decoded = Encoding.UTF8.GetString(Convert.FromBase64String(header[scheme.Length..].Trim()));
        }
        catch (FormatException)
        {
            return false;
        }

        int colon = decoded.IndexOf(':');
        return colon >= 0 && Same(decoded[(colon + 1)..], password);
    }

    internal static bool IsBearer(string header, string password)
    {
        const string scheme = "Bearer ";
        return header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) && Same(header[scheme.Length..].Trim(), password);
    }

    private static bool Same(string text, string password)
    {
        // Compare hashes so the time taken doesn't depend on where the strings differ.
        var given = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text));
        var expected = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(password));
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(given, expected);
    }
}
