using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ThemeEditor.Models
{
    /// <summary>
    /// The settings that belong to the display a config runs on rather than to
    /// its theme: which USB port it is on, which way up it is mounted and the
    /// port of its VNC mirror. They are carried over when another theme is
    /// applied. lcd4linux-theme follows the same rules, and the cases in
    /// tests/display-settings check both.
    /// </summary>
    /// <param name="Port">The DPF driver's Port, or null to leave the theme's.</param>
    /// <param name="Orientation">0 to 3, or null to leave the theme's.</param>
    /// <param name="VncPort">Port of the VNC mirror, or null when the config has none.</param>
    public sealed record DisplaySettings(string? Port, int? Orientation, int? VncPort)
    {
        private const int DefaultVncPort = 5900;
        private const int LastPort = 65535;

        /// <summary>A quoted Port with nothing in it that needs escaping. Anything else is an expression.</summary>
        private static readonly Regex PlainPort = new(@"^(['""])([A-Za-z0-9:._/-]+)\1$", RegexOptions.Compiled);

        public static DisplaySettings Read(Theme config)
        {
            var display = config.Display;
            var vnc = VncMirror(config);
            bool dpf = HasDriver(display, "DPF");
            return new DisplaySettings(
                dpf ? ReadPort(display!) : null,
                dpf ? ReadOrientation(display!) : null,
                vnc == null ? null : ReadNumber(vnc.Find("Port"), DefaultVncPort));
        }

        /// <summary>
        /// Writes the settings into a theme. The orientation is kept only when the
        /// theme has the same shape, portrait or landscape, as it was drawn for that
        /// shape. A VNC mirror avoids <paramref name="takenVncPorts"/>, the ports of
        /// the other displays.
        /// </summary>
        public void ApplyTo(Theme theme, IReadOnlyCollection<int> takenVncPorts)
        {
            var display = theme.Display;
            if (HasDriver(display, "DPF"))
            {
                if (Port != null && ReadPort(display!) != Port)
                    Set(theme, display!, "Port", $"'{Port}'");
                if (Orientation is { } mounted && ReadOrientation(display!) is { } drawn && mounted != drawn && mounted % 2 == drawn % 2)
                    Set(theme, display!, "Orientation", mounted.ToString(CultureInfo.InvariantCulture));
            }

            if (VncMirror(theme) is { } vnc && ReadNumber(vnc.Find("Port"), DefaultVncPort) is { } themePort)
            {
                int port = VncPort ?? themePort;
                var taken = new HashSet<int>(takenVncPorts);
                while (taken.Contains(port) && port < LastPort) port++;
                if (port != themePort)
                {
                    var number = port.ToString(CultureInfo.InvariantCulture);
                    bool quoted = vnc.Find("Port")?.Value.StartsWith('\'') == true;
                    Set(theme, vnc, "Port", quoted ? $"'{number}'" : number);
                }
            }
        }

        private static ConfigSection? VncMirror(Theme config)
        {
            var mirror = config.Mirror;
            return HasDriver(mirror, "VNC") ? mirror : null;
        }

        private static bool HasDriver(ConfigSection? display, string driver) =>
            display?.Find("Driver") is { } entry &&
            string.Equals(ConfigDocument.Unquote(entry.Value), driver, StringComparison.OrdinalIgnoreCase);

        private static string? ReadPort(ConfigSection display)
        {
            var match = PlainPort.Match(display.Find("Port")?.Value ?? "");
            return match.Success ? match.Groups[2].Value : null;
        }

        private static int? ReadOrientation(ConfigSection display) =>
            ReadNumber(display.Find("Orientation"), 0) is { } value and <= 3 ? value : null;

        /// <summary>A plain number, the default when there is no entry, or null for an expression.</summary>
        private static int? ReadNumber(ConfigEntry? entry, int missing)
        {
            if (entry == null) return missing;
            return int.TryParse(ConfigDocument.Unquote(entry.Value), NumberStyles.None, CultureInfo.InvariantCulture, out int value)
                ? value
                : null;
        }

        private static void Set(Theme theme, ConfigSection section, string key, string value)
        {
            if (section.Find(key) is { } entry) theme.Document.SetValue(entry, value);
            else theme.Document.AddEntry(section, key, value);
        }
    }
}
