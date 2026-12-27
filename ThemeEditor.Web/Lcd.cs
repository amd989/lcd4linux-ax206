using System.Text;
using SkiaSharp;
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

/// <summary>The config lcd4linux runs, changed the same way lcd4linux-theme changes it.</summary>
public sealed class ActiveConfig(EditorOptions options, TimeProvider clock)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ActiveStatus Status()
    {
        if (!File.Exists(options.ConfigFile)) return new ActiveStatus(false, null, false);
        if (!File.Exists(options.MarkerFile)) return new ActiveStatus(true, null, false);

        var theme = File.ReadAllText(options.MarkerFile).Trim();
        bool modified = File.GetLastWriteTimeUtc(options.ConfigFile) > File.GetLastWriteTimeUtc(options.MarkerFile);
        return new ActiveStatus(true, theme.Length == 0 ? null : theme, modified);
    }

    public Theme? Load() =>
        File.Exists(options.ConfigFile) ? Theme.Load(options.ConfigFile, options.DataDir) : null;

    /// <summary>
    /// Installs a theme as the live config, keeping the settings that belong to
    /// the display (see <see cref="DisplaySettings"/>): backs up a config that differs,
    /// writes it readable by its owner only (lcd4linux refuses anything wider)
    /// and records the theme name.
    /// </summary>
    public async Task<string?> ApplyAsync(ThemeInfo theme, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var incoming = Theme.Load(theme.FullPath, options.DataDir);
            if (Load() is { } current) DisplaySettings.Read(current).ApplyTo(incoming, Array.Empty<int>());
            var bytes = incoming.ToBytes();
            string? backup = await BackupIfDifferentAsync(bytes, cancellationToken);

            Directory.CreateDirectory(Path.GetDirectoryName(options.ConfigFile)!);
            var temp = TempPathFor(options.ConfigFile);
            try
            {
                await File.WriteAllBytesAsync(temp, bytes, cancellationToken);
                MakeOwnerOnly(temp);
                File.Move(temp, options.ConfigFile, overwrite: true);
            }
            catch
            {
                TryDelete(temp);
                throw;
            }

            // Written after the config so it is not older than it, which would read as "modified".
            await File.WriteAllTextAsync(options.MarkerFile, theme.Name + "\n", cancellationToken);
            return backup;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Text of the live config, or null when there is none.</summary>
    public string? ReadSource() => Load()?.Document.ToText();

    /// <summary>Saves new text over the live config, keeping its encoding and permissions.</summary>
    public async Task SaveSourceAsync(string text, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var existing = Load();
            if (existing != null)
            {
                existing.WithText(text).Save(options.ConfigFile);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(options.ConfigFile)!);
                Theme.FromText(text, options.DataDir).Save(options.ConfigFile);
                MakeOwnerOnly(options.ConfigFile);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<string?> BackupIfDifferentAsync(byte[] incoming, CancellationToken cancellationToken)
    {
        if (!File.Exists(options.ConfigFile)) return null;
        var current = await File.ReadAllBytesAsync(options.ConfigFile, cancellationToken);
        if (current.AsSpan().SequenceEqual(incoming)) return null;

        var name = $"{options.ConfigFile}.bak.{clock.GetLocalNow():yyyyMMdd-HHmmss}";
        var backup = name;
        for (int i = 1; File.Exists(backup); i++) backup = $"{name}-{i}";
        File.Copy(options.ConfigFile, backup);
        MakeOwnerOnly(backup);
        return backup;
    }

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
    public const double DefaultLevel = 65;

    public static byte[] RenderPng(Theme theme, double level, DateTime now)
    {
        level = double.IsFinite(level) ? Math.Clamp(level, 0, 100) : DefaultLevel;
        var evaluator = ThemeRenderer.CreateEvaluator(theme, level, now);
        var display = ThemeRenderer.ReadDisplayInfo(theme, evaluator);

        using var renderer = new ThemeRenderer();
        using var frame = renderer.Render(theme, display, level, now);
        using var image = SKImage.FromBitmap(frame.Bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}

/// <summary>
/// Editing needs the password, sent as HTTP Basic auth (any user name). The
/// page sends it from script rather than letting the browser remember it, so
/// another site can't make the browser send it (no cross-site request forgery).
/// </summary>
public static class EditorAuth
{
    public static IResult? Check(HttpContext context, EditorOptions options)
    {
        if (!options.EditingEnabled)
            return Results.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "Editing is off",
                detail: "Set a password (ThemeEditor__Password) to apply themes, edit the config or restart lcd4linux.");

        return HasPassword(context.Request.Headers.Authorization.ToString(), options.Password!)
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
        if (colon < 0) return false;

        // Compare hashes so the time taken doesn't depend on where the strings differ.
        var given = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(decoded[(colon + 1)..]));
        var expected = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(password));
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(given, expected);
    }
}
