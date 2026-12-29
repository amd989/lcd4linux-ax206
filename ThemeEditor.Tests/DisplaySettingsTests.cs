using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ThemeEditor.Models;
using Xunit;

namespace ThemeEditor.Tests
{
    /// <summary>
    /// What a display keeps when another theme is applied. The cases in
    /// tests/display-settings are shared with the test of lcd4linux-theme, so
    /// the web UI and the command line tool can't drift apart.
    /// </summary>
    public class DisplaySettingsTests
    {
        private static string CasesDir => Path.Combine(ConfigDocumentTests.RepoRoot, "tests", "display-settings");

        public static IEnumerable<object[]> Cases() =>
            Directory.GetDirectories(CasesDir).Select(d => new object[] { Path.GetFileName(d) });

        private static Theme Load(string path) => Theme.Load(path, ConfigDocumentTests.RepoRoot);

        [Theory]
        [MemberData(nameof(Cases))]
        public void MatchesTheSharedCase(string name)
        {
            var dir = Path.Combine(CasesDir, name);
            var taken = Path.Combine(dir, "taken");
            var takenPorts = File.Exists(taken)
                ? File.ReadAllText(taken).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray()
                : Array.Empty<int>();

            var theme = Load(Path.Combine(dir, "theme.conf"));
            DisplaySettings.Read(Load(Path.Combine(dir, "current.conf"))).ApplyTo(theme, takenPorts);

            Assert.Equal(File.ReadAllBytes(Path.Combine(dir, "expected.conf")), theme.ToBytes());
        }

        public static IEnumerable<object[]> Themes() =>
            Directory.GetFiles(Path.Combine(ConfigDocumentTests.RepoRoot, "themes"), "*.conf", SearchOption.AllDirectories)
                .Select(f => new object[] { Path.GetRelativePath(ConfigDocumentTests.RepoRoot, f) });

        [Theory]
        [MemberData(nameof(Themes))]
        public void OnlyTheDisplaySettingsOfAShippedThemeChange(string relativePath)
        {
            var path = Path.Combine(ConfigDocumentTests.RepoRoot, relativePath);
            var theme = Load(path);
            new DisplaySettings("usb:1-6", 3, null, 2).ApplyTo(theme, Array.Empty<int>());

            var before = File.ReadAllText(path).Split('\n');
            var after = theme.Document.ToText().Split('\n');
            Assert.Equal(before.Length, after.Length);
            var changed = before.Zip(after).Where(p => p.First != p.Second).Select(p => Regex.Replace(p.Second.Trim(), @"\s+", " ")).ToList();
            Assert.Contains("Port 'usb:1-6'", changed);
            Assert.Contains(changed, line => line is "backlight 2" or "Backlight 2");
            Assert.All(changed, line => Assert.Contains(line, new[] { "Port 'usb:1-6'", "Orientation 3", "backlight 2", "Backlight 2" }));
        }

        [Theory]
        [MemberData(nameof(Themes))]
        public void AShippedThemeKeepsItsOwnSettings(string relativePath)
        {
            var path = Path.Combine(ConfigDocumentTests.RepoRoot, relativePath);
            var theme = Load(path);
            DisplaySettings.Read(Load(path)).ApplyTo(theme, Array.Empty<int>());
            Assert.Equal(File.ReadAllBytes(path), theme.ToBytes());
        }
    }
}
