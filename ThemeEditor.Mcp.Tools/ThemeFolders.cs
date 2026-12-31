using System.IO.Enumeration;
using System.Text.RegularExpressions;
using ThemeEditor.Models;

namespace ThemeEditor.Mcp;

/// <summary>A theme on disk: its folder name and config file, as a path a config would use.</summary>
public sealed record ThemeFile(string Name, string ConfigPath, string FullPath);

/// <summary>
/// The only folders the MCP server touches: themes/ and fonts/ under the data
/// folder, and an optional folder of pictures to import from. Every path is
/// checked after following links, so neither "..", an absolute path nor a link
/// leads anywhere else.
/// </summary>
public sealed partial class ThemeFolders
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsLinux() || OperatingSystem.IsFreeBSD() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    private static readonly string[] ImageTypes = { ".png", ".jpg", ".jpeg", ".gif", ".bmp" };
    private static readonly string[] FontTypes = { ".ttf", ".otf" };

    /// <summary>Names Windows gives to devices, whatever folder they are in.</summary>
    private static readonly Regex DeviceName = new(@"\A(con|prn|aux|nul|com\d|lpt\d)\z", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly string? _picturesDir;

    public ThemeFolders(string dataDir, string? picturesDir = null)
    {
        DataDir = Path.GetFullPath(dataDir);
        _picturesDir = string.IsNullOrWhiteSpace(picturesDir) ? null : Path.GetFullPath(picturesDir);
    }

    /// <summary>lcd4linux's working directory, holding themes/ and fonts/.</summary>
    public string DataDir { get; }

    public bool CanImport => _picturesDir != null;

    private string ThemesDir => Path.Combine(DataDir, "themes");

    /// <summary>The themes, one folder each with the first .conf in it, like lcd4linux-theme lists them.</summary>
    public IReadOnlyList<ThemeFile> Themes()
    {
        if (!Directory.Exists(ThemesDir)) return Array.Empty<ThemeFile>();
        var themes = new List<ThemeFile>();
        foreach (var dir in Directory.GetDirectories(ThemesDir).Order(StringComparer.Ordinal))
        {
            var conf = Directory.GetFiles(dir, "*.conf").Order(StringComparer.Ordinal).FirstOrDefault();
            if (conf == null) continue;
            var path = ToConfigPath(conf);
            if (Resolve(path) is { } full) themes.Add(new ThemeFile(Path.GetFileName(dir), path, full));
        }
        return themes;
    }

    public ThemeFile? FindTheme(string name) => Themes().FirstOrDefault(t => t.Name == name);

    /// <summary>Checks a name for a new theme and returns its folder, as a path a config would use.</summary>
    public string NewThemeFolder(string name)
    {
        if (!ThemeName().IsMatch(name) || DeviceName.IsMatch(name))
            throw new EditException($"'{name}' can't be a theme name. Use up to 64 letters, digits, '-' and '_', starting with a letter or digit.");
        // Compared without case, as the same folder on Windows and a confusing one elsewhere.
        if (Directory.Exists(ThemesDir) &&
            Directory.GetDirectories(ThemesDir).Select(Path.GetFileName).FirstOrDefault(d => name.Equals(d, StringComparison.OrdinalIgnoreCase)) is { } taken)
            throw new EditException($"There is already a folder themes/{taken}. Choose another name, or edit that theme.");
        return "themes/" + name;
    }

    /// <summary>
    /// The file a path in a config stands for, or null when it isn't inside
    /// themes/ or fonts/. The file doesn't have to exist.
    /// </summary>
    public string? Resolve(string path)
    {
        var parts = Parts(path);
        if (parts == null || parts.Length < 2 || parts[0] is not ("themes" or "fonts")) return null;
        return Inside(Path.Combine(DataDir, parts[0]), parts[1..]);
    }

    /// <summary>A picture in the import folder, by the name <see cref="Pictures"/> lists it under.</summary>
    public string Picture(string name)
    {
        if (_picturesDir == null)
            throw new EditException("There is no folder to import pictures from. The person running this server can set one with --pictures.");
        var full = Parts(name) is { } parts ? Inside(_picturesDir, parts) : null;
        if (full == null || !IsImage(full) || !File.Exists(full))
            throw new EditException($"There is no picture '{name}' in the import folder. See list_files.");
        return full;
    }

    public IReadOnlyList<string> Fonts() => Files(Path.Combine(DataDir, "fonts"), DataDir, FontTypes);

    public IReadOnlyList<string> Images() => Files(ThemesDir, DataDir, ImageTypes);

    public IReadOnlyList<string> Pictures() => _picturesDir == null ? Array.Empty<string>() : Files(_picturesDir, _picturesDir, ImageTypes);

    private static bool IsImage(string path) => ImageTypes.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private string ToConfigPath(string full) => Path.GetRelativePath(DataDir, full).Replace('\\', '/');

    private static IReadOnlyList<string> Files(string folder, string relativeTo, string[] types)
    {
        if (!Directory.Exists(folder)) return Array.Empty<string>();
        // Links to folders aren't followed, so this can't wander off or go in circles. A folder that is
        // only marked as a reparse point, as OneDrive does, is not a link.
        var files = new FileSystemEnumerable<string>(folder, (ref FileSystemEntry e) => e.ToFullPath(),
            new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.Hidden })
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory,
            ShouldRecursePredicate = (ref FileSystemEntry e) =>
                !e.Attributes.HasFlag(FileAttributes.ReparsePoint) || e.ToFileSystemInfo().LinkTarget == null,
        };
        return files
            .Where(f => types.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Select(f => Path.GetRelativePath(relativeTo, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Splits a relative path with forward slashes, or null when it is anything else.</summary>
    private static string[]? Parts(string path)
    {
        if (path.Length == 0 || path[0] == '/' || path.AsSpan().IndexOfAny('\\', ':', '\0') >= 0) return null;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToArray();
        // Windows drops trailing dots and spaces, which would make ".. " another way to write "..".
        return parts.Length == 0 || parts.Any(p => p.TrimEnd('.', ' ').Length == 0) ? null : parts;
    }

    private static string? Inside(string folder, string[] parts)
    {
        try
        {
            var root = RealPath(folder);
            var full = RealPath(Path.Combine(parts.Prepend(folder).ToArray()));
            if (!Path.EndsInDirectorySeparator(root)) root += Path.DirectorySeparatorChar;
            return full.StartsWith(root, PathComparison) ? full : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The path with every link and junction on the way replaced by what it points to.</summary>
    private static string RealPath(string path, int depth = 0)
    {
        if (depth > 40) throw new IOException("Too many links.");
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var parent = Path.GetDirectoryName(path);
        if (parent == null) return path;

        var current = Path.Combine(RealPath(parent, depth + 1), Path.GetFileName(path));
        FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
        if (info.LinkTarget == null) return current;
        var target = info.ResolveLinkTarget(returnFinalTarget: false) ?? throw new IOException("A link that can't be followed.");
        return RealPath(target.FullName, depth + 1);
    }

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9_-]{0,63}\z")]
    private static partial Regex ThemeName();
}
