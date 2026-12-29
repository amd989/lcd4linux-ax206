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

    /// <summary>Which way up the display is, 0 to 3, or null when that is an expression or it isn't an AX206 display.</summary>
    public int? Orientation(LcdDisplay display) => Load(display) is { } config ? DisplaySettings.Read(config).Orientation : null;

    /// <summary>The display's light, 0 (off) to 7, or null when that is an expression or it isn't an AX206 display.</summary>
    public int? Backlight(LcdDisplay display) => Load(display) is { } config ? DisplaySettings.Read(config).Backlight : null;

    /// <summary>
    /// Turns a display upside down or back. Its theme is drawn for one shape, so this
    /// doesn't go from portrait to landscape. Returns the backup of the config it replaces.
    /// </summary>
    public Task<string?> SetOrientationAsync(LcdDisplay display, int? orientation, CancellationToken cancellationToken) =>
        WithGateAsync(() =>
        {
            if (orientation is not (>= 0 and <= 3)) throw new DisplayException("The orientation has to be 0 to 3.");
            var config = LoadAx206(display);
            if (DisplaySettings.Read(config).Orientation is not { } current)
                throw new DisplayException("The orientation isn't a plain number from 0 to 3. Change it in the config's text.");
            if (current % 2 != orientation % 2)
                throw new DisplayException($"This theme is drawn for {(current % 2 == 0 ? "landscape" : "portrait")}. Apply a theme with the other shape instead.");

            return SetAsync(display, config, new DisplaySettings(null, orientation, null), cancellationToken);
        }, cancellationToken);

    /// <summary>Changes how bright a display's light is. Returns the backup of the config it replaces.</summary>
    public Task<string?> SetBacklightAsync(LcdDisplay display, int? backlight, CancellationToken cancellationToken) =>
        WithGateAsync(() =>
        {
            if (backlight is not (>= 0 and <= DisplaySettings.BrightestBacklight)) throw new DisplayException("The backlight has to be 0 to 7.");
            var config = LoadAx206(display);
            if (DisplaySettings.Read(config).Backlight == null)
                throw new DisplayException("The backlight isn't a plain number from 0 to 7. Change it in the config's text.");

            return SetAsync(display, config, new DisplaySettings(null, null, null, backlight), cancellationToken);
        }, cancellationToken);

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
                await SetAsync(displays.Main, main, new DisplaySettings(mainPort, null, null), cancellationToken);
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
                CreateFolder(Path.GetDirectoryName(display.ConfigFile)!);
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
        await WriteAsync(display.MarkerFile, Encoding.UTF8.GetBytes(theme.Name + "\n"), OwnerWrites, cancellationToken);
        return backup;
    }

    private async Task<string?> SetAsync(LcdDisplay display, Theme config, DisplaySettings settings, CancellationToken cancellationToken)
    {
        bool marked = File.Exists(display.MarkerFile) && !IsNewerThanMarker(display);
        settings.ApplyTo(config, Array.Empty<int>());
        var backup = await InstallAsync(display, config, cancellationToken);
        // A setting of the display doesn't make it an edited theme.
        if (marked) File.SetLastWriteTimeUtc(display.MarkerFile, File.GetLastWriteTimeUtc(display.ConfigFile));
        return backup;
    }

    private Theme LoadAx206(LcdDisplay display)
    {
        var config = Load(display) ?? throw new DisplayException("There is no config yet. Apply a theme first.");
        return DisplaySettings.IsAx206(config) ? config : throw new DisplayException("The config doesn't drive an AX206 display.");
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

        CreateFolder(Path.GetDirectoryName(display.ConfigFile)!);
        var temp = TempPathFor(display.ConfigFile);
        try
        {
            await WriteAsync(temp, bytes, OwnerOnly, cancellationToken);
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

    // lcd4linux runs the commands in a config as root, so what is made here says who
    // can write to it, rather than leaving that to the umask.
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode OwnerWrites = OwnerOnly | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    private const UnixFileMode Folder = OwnerWrites | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    private static void MakeOwnerOnly(string path)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, OwnerOnly);
    }

    /// <summary>Creates a folder where it is missing, and those above it, that only its owner can write to.</summary>
    private static void CreateFolder(string path)
    {
        if (path.Length == 0 || Directory.Exists(path)) return;
        // One by one, as the mode only goes for the last folder of the path.
        if (Path.GetDirectoryName(path) is { } parent) CreateFolder(parent);
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, Folder);
    }

    /// <summary>Writes a file, which gets this mode when it is new.</summary>
    private static async Task WriteAsync(string path, byte[] bytes, UnixFileMode mode, CancellationToken cancellationToken)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = mode;
        await using var file = new FileStream(path, options);
        await file.WriteAsync(bytes, cancellationToken);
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
