namespace ThemeEditor.Web;

/// <summary>How the server restarts lcd4linux after a change.</summary>
public enum DaemonMode
{
    /// <summary>Not managed: changes are written and someone else restarts lcd4linux.</summary>
    None,

    /// <summary>Run <see cref="EditorOptions.RestartCommand"/>, such as systemctl, for a host install.</summary>
    Command,

    /// <summary>Run lcd4linux as a child process and restart it directly, for a container.</summary>
    Child,
}

/// <summary>
/// Settings from the "ThemeEditor" section, or ThemeEditor__Name environment
/// variables. The defaults match the Debian package layout.
/// </summary>
public sealed class EditorOptions
{
    public const string Section = "ThemeEditor";

    /// <summary>lcd4linux's working directory, holding themes/ and fonts/. Relative paths in configs resolve here.</summary>
    public string DataDir { get; set; } = "/usr/share/lcd4linux";

    /// <summary>
    /// The config the first display's lcd4linux runs. Added displays have theirs
    /// in displays/ next to it.
    /// </summary>
    public string ConfigFile { get; set; } = "/etc/lcd4linux/lcd4linux.conf";

    /// <summary>
    /// Needed for anything that changes the system or shows the live config.
    /// Left empty, the server is read-only: themes can be browsed and previewed, nothing else.
    /// </summary>
    public string? Password { get; set; }

    public DaemonMode Daemon { get; set; } = DaemonMode.Command;

    /// <summary>Shell command for <see cref="DaemonMode.Command"/>.</summary>
    public string RestartCommand { get; set; } = "systemctl restart lcd4linux-ax206";

    /// <summary>The same for an added display; {display} stands for its name.</summary>
    public string DisplayRestartCommand { get; set; } = "systemctl restart lcd4linux-ax206@{display}";

    /// <summary>The lcd4linux binary for <see cref="DaemonMode.Child"/>.</summary>
    public string Lcd4LinuxPath { get; set; } = "/usr/bin/lcd4linux";

    /// <summary>
    /// Serves the theme tools to MCP clients at <see cref="McpEndpoint.Path"/>. They can write
    /// themes, never apply one. Needs the password too.
    /// </summary>
    public bool Mcp { get; set; }

    /// <summary>A folder MCP clients may import pictures from. None when empty.</summary>
    public string? PicturesDir { get; set; }

    public string ThemesDir => Path.Combine(DataDir, "themes");

    /// <summary>Where Linux lists the USB devices, to show which ports have a display.</summary>
    public string UsbDevicesDir { get; set; } = "/sys/bus/usb/devices";

    public bool EditingEnabled => !string.IsNullOrEmpty(Password);
}
