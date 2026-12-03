using System.Reflection;

namespace ThemeEditor.Models
{
    /// <summary>
    /// The editor's version for display. Releases build with -p:Version from the
    /// tag; local builds use 0.0.0-dev. The SDK appends the commit after a '+'.
    /// </summary>
    public static class AppVersion
    {
        private const string DevVersion = "0.0.0-dev";

        public static string Text { get; } = Describe(
            typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

        /// <summary>Turns "0.15.2+3f9c2a1..." into "Version 0.15.2 (3f9c2a1)".</summary>
        internal static string Describe(string? informationalVersion)
        {
            if (string.IsNullOrWhiteSpace(informationalVersion)) return "Unknown version";

            var plus = informationalVersion.IndexOf('+');
            var version = plus >= 0 ? informationalVersion[..plus] : informationalVersion;
            var commit = plus >= 0 ? informationalVersion[(plus + 1)..] : string.Empty;
            if (commit.Length > 7) commit = commit[..7];

            var name = version == DevVersion ? "Development build" : $"Version {version}";
            return commit.Length > 0 ? $"{name} ({commit})" : name;
        }
    }
}
