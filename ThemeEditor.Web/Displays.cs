using System.Text.RegularExpressions;
using ThemeEditor.Models;

namespace ThemeEditor.Web;

/// <summary>One screen: its name and the config its lcd4linux runs.</summary>
public sealed record LcdDisplay(string Name, string ConfigFile)
{
    /// <summary>The first display, which has the config and service from before there could be more.</summary>
    public const string MainName = "main";

    public bool IsMain => Name == MainName;

    /// <summary>Same marker lcd4linux-theme writes, so the CLI and the web UI agree on the current theme.</summary>
    public string MarkerFile => Path.Combine(Path.GetDirectoryName(ConfigFile) ?? ".", ".current-theme");
}

/// <summary>A change to a display that can't be made, with a reason for the person making it.</summary>
public sealed class DisplayException(string message) : Exception(message);

/// <summary>
/// The displays lcd4linux-theme manages: "main", and a folder with a config
/// for each added one under displays/ next to the main config.
/// </summary>
public sealed partial class DisplayCatalog(EditorOptions options)
{
    public LcdDisplay Main { get; } = new(LcdDisplay.MainName, options.ConfigFile);

    private string AddedDir => Path.Combine(Path.GetDirectoryName(options.ConfigFile) ?? ".", "displays");

    public IReadOnlyList<LcdDisplay> List()
    {
        var displays = new List<LcdDisplay> { Main };
        if (Directory.Exists(AddedDir))
            displays.AddRange(Directory.GetDirectories(AddedDir)
                .Select(dir => Path.GetFileName(dir)!)
                .Where(IsValidName)
                .Order(StringComparer.Ordinal)
                .Select(At)
                .Where(d => File.Exists(d.ConfigFile)));
        return displays;
    }

    /// <summary>Looks a display up by name. Only listed names match, so a name can't reach outside the folder.</summary>
    public LcdDisplay? Find(string name) => List().FirstOrDefault(d => d.Name == name);

    /// <summary>The display a request is about: ?display=name, or the main one.</summary>
    public LcdDisplay? For(HttpContext context)
    {
        var name = context.Request.Query["display"].ToString();
        return name.Length == 0 ? Main : Find(name);
    }

    /// <summary>Where a new display with this name goes, after checking the name.</summary>
    public LcdDisplay New(string name)
    {
        if (!IsValidName(name))
            throw new DisplayException($"'{name}' is not a valid name. Use up to 32 letters, digits, - and _, starting with a letter or digit.");
        if (File.Exists(At(name).ConfigFile))
            throw new DisplayException($"There is already a display called '{name}'.");
        return At(name);
    }

    /// <summary>The USB ports that have an AX206 display on them right now.</summary>
    public IReadOnlyList<string> ConnectedPorts()
    {
        if (!Directory.Exists(options.UsbDevicesDir)) return Array.Empty<string>();
        return Directory.GetDirectories(options.UsbDevicesDir)
            .Where(dir => ReadId(dir, "idVendor") == "1908" && ReadId(dir, "idProduct") == "0102")
            .Select(dir => "usb:" + Path.GetFileName(dir))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private LcdDisplay At(string name) => new(name, Path.Combine(AddedDir, name, "lcd4linux.conf"));

    private static bool IsValidName(string name) => name != LcdDisplay.MainName && NamePattern().IsMatch(name);

    private static string? ReadId(string device, string file)
    {
        // Unplugging a device removes its files at any moment.
        try { return File.ReadAllText(Path.Combine(device, file)).Trim(); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9_-]{0,31}\z")]
    private static partial Regex NamePattern();
}
