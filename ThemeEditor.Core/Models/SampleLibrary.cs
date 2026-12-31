using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ThemeEditor.Models
{
    /// <summary>One of the themes that ship with the editor.</summary>
    public sealed record SampleTheme(string Name, string ConfigPath, string? PreviewPath);

    /// <summary>
    /// The themes and fonts bundled with the editor (the repository's themes/ and fonts/),
    /// and copying one into a folder of the user's, laid out the way lcd4linux expects:
    /// <c>themes/&lt;Name&gt;/</c> next to <c>fonts/</c>, so the config's relative paths resolve.
    /// </summary>
    public static class SampleLibrary
    {
        /// <summary>The folder name the build copies themes/ and fonts/ into.</summary>
        public const string FolderName = "Samples";

        /// <summary>
        /// Finds the bundled samples for an app in <paramref name="baseDirectory"/>: Samples/ next
        /// to the executable, or Contents/Resources/Samples in a Mac app bundle (whose executable
        /// sits in Contents/MacOS, where only code belongs). Null when the build has none.
        /// </summary>
        public static string? FindRoot(string baseDirectory)
        {
            var candidates = new[]
            {
                Path.Combine(baseDirectory, FolderName),
                Path.Combine(baseDirectory, "..", "Resources", FolderName),
            };
            return candidates
                .Select(Path.GetFullPath)
                .FirstOrDefault(c => Directory.Exists(Path.Combine(c, "themes")));
        }

        /// <summary>The themes under <paramref name="root"/>/themes, by name. A folder without a .conf is skipped.</summary>
        public static IReadOnlyList<SampleTheme> List(string root)
        {
            var themes = Path.Combine(root, "themes");
            if (!Directory.Exists(themes)) return Array.Empty<SampleTheme>();

            var result = new List<SampleTheme>();
            foreach (var dir in Directory.EnumerateDirectories(themes).Order(StringComparer.OrdinalIgnoreCase))
            {
                var config = Directory.EnumerateFiles(dir, "*.conf").Order(StringComparer.Ordinal).FirstOrDefault();
                if (config == null) continue;
                var preview = Path.Combine(dir, "preview.png");
                result.Add(new SampleTheme(Path.GetFileName(dir), config, File.Exists(preview) ? preview : null));
            }
            return result;
        }

        /// <summary>Where <see cref="CopyTo"/> puts <paramref name="sample"/> in <paramref name="destination"/>.</summary>
        public static string TargetFolder(SampleTheme sample, string destination) =>
            Path.Combine(destination, "themes", sample.Name);

        /// <summary>
        /// Copies <paramref name="sample"/> to <c>destination/themes/&lt;Name&gt;</c> and the bundled
        /// fonts to <c>destination/fonts</c>, and returns the copied config's path. The folder keeps
        /// the sample's name because configs refer to their own images as themes/&lt;Name&gt;/...
        /// Fonts already in the destination are left alone; with <paramref name="replace"/> the
        /// theme's own folder is replaced, otherwise files already there are kept.
        /// </summary>
        public static string CopyTo(SampleTheme sample, string root, string destination, bool replace)
        {
            var sourceDir = Path.GetDirectoryName(sample.ConfigPath)!;
            var targetDir = TargetFolder(sample, destination);

            if (replace && Directory.Exists(targetDir)) Directory.Delete(targetDir, recursive: true);
            CopyTree(sourceDir, targetDir);

            var fonts = Path.Combine(root, "fonts");
            if (Directory.Exists(fonts)) CopyTree(fonts, Path.Combine(destination, "fonts"));

            return Path.Combine(targetDir, Path.GetFileName(sample.ConfigPath));
        }

        /// <summary>Copies every file under <paramref name="source"/> that <paramref name="target"/> doesn't have yet.</summary>
        private static void CopyTree(string source, string target)
        {
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var dest = Path.Combine(target, Path.GetRelativePath(source, file));
                if (File.Exists(dest)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file, dest);
            }
        }
    }
}
