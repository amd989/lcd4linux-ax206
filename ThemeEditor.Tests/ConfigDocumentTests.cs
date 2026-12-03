using System.Collections.Generic;
using System.IO;
using System.Linq;
using ThemeEditor.Models;
using Xunit;

namespace ThemeEditor.Tests
{
    public class ConfigDocumentTests
    {
        public static string RepoRoot => FindRepoRoot(Directory.GetCurrentDirectory()) ?? FindRepoRoot(SourceDirectory())
            ?? throw new DirectoryNotFoundException("themes folder not found above the test directory");

        private static string? FindRepoRoot(string? dir)
        {
            while (dir != null && !Directory.Exists(Path.Combine(dir, "themes")))
                dir = Path.GetDirectoryName(dir);
            return dir;
        }

        private static string? SourceDirectory([System.Runtime.CompilerServices.CallerFilePath] string path = "") =>
            Path.GetDirectoryName(path);

        public static IEnumerable<object[]> AllConfigs() =>
            Directory.GetFiles(Path.Combine(RepoRoot, "themes"), "*.conf", SearchOption.AllDirectories)
                .Concat(Directory.GetFiles(RepoRoot, "*.conf"))
                .Concat(Directory.GetFiles(RepoRoot, "lcd4linux.conf.sample"))
                .Select(f => new object[] { Path.GetRelativePath(RepoRoot, f) });

        [Theory]
        [MemberData(nameof(AllConfigs))]
        public void RoundTripIsByteIdentical(string relativePath)
        {
            var path = Path.Combine(RepoRoot, relativePath);
            var text = File.ReadAllText(path);
            var doc = ConfigDocument.Parse(text);
            Assert.Equal(text, doc.ToText());
        }

        [Theory]
        [MemberData(nameof(AllConfigs))]
        public void SavingUnchangedThemeKeepsFileIdentical(string relativePath)
        {
            var path = Path.Combine(RepoRoot, relativePath);
            var original = File.ReadAllBytes(path);
            var copy = Path.Combine(Path.GetTempPath(), "te-" + Path.GetRandomFileName() + ".conf");
            try
            {
                File.WriteAllBytes(copy, original);
                var theme = Theme.Load(copy);
                theme.Save(copy);
                Assert.Equal(original, File.ReadAllBytes(copy));
            }
            finally
            {
                File.Delete(copy);
            }
        }

        [Fact]
        public void ParsesSectionsEntriesAndComments()
        {
            var doc = ConfigDocument.Parse(
                "Display dpf {\n" +
                "    Driver     'DPF'   # trailing comment\n" +
                "    Orientation 1\n" +
                "}\n" +
                "# top comment\n" +
                "Widget 'CPU' {\n" +
                "    class 'Truetype'\n" +
                "    expression '#1 is not a comment'\n" +
                "}\n" +
                "Display 'DPF'\n");

            Assert.Empty(doc.Errors);
            var display = doc.Root.SectionsOfType("display").Single();
            Assert.Equal("dpf", display.Name);
            Assert.Equal("'DPF'", display.Find("driver")!.Value);
            Assert.Equal("1", display.Find("Orientation")!.Value);

            var widget = doc.Root.SectionsOfType("Widget").Single();
            Assert.Equal("CPU", widget.Name);
            Assert.Equal("'#1 is not a comment'", widget.Find("expression")!.Value);
            Assert.Equal("'DPF'", doc.Root.Find("Display")!.Value);
        }

        [Fact]
        public void LaterDuplicateKeyWins()
        {
            var doc = ConfigDocument.Parse("Widget A {\n  size 10\n  size 12\n}\n");
            Assert.Equal("12", doc.Root.Sections.Single().Find("size")!.Value);
        }

        [Fact]
        public void SetValueKeepsAlignmentAndComment()
        {
            var doc = ConfigDocument.Parse("Widget A {\n    fcolor     'ffffff'   # white\n}\n");
            var entry = doc.Root.Sections.Single().Find("fcolor")!;
            doc.SetValue(entry, "'ff0000'");
            Assert.Equal("Widget A {\n    fcolor     'ff0000'   # white\n}\n", doc.ToText());
        }

        [Fact]
        public void SetKeyKeepsValueColumnWhenItFits()
        {
            var doc = ConfigDocument.Parse("Layout L {\n    Layer 1 {\n        X11.Y11     'CPU'\n    }\n}\n");
            var entry = doc.Root.Sections.Single().Sections.Single().Entries.Single();
            doc.SetKey(entry, "X120.Y9");
            Assert.Contains("        X120.Y9     'CPU'\n", doc.ToText());
            doc.SetKey(entry, "X1200.Y1200");
            Assert.Contains("        X1200.Y1200 'CPU'\n", doc.ToText());
        }

        [Fact]
        public void AddEntryUsesSiblingIndentation()
        {
            var doc = ConfigDocument.Parse("Widget A {\n\tclass 'Truetype'\n}\n");
            doc.AddEntry(doc.Root.Sections.Single(), "size", "12");
            Assert.Equal("Widget A {\n\tclass 'Truetype'\n\tsize 12\n}\n", doc.ToText());
        }

        [Fact]
        public void KeepsCrLfLineEndings()
        {
            var text = "Widget A {\r\n    size 10\r\n}\r\n";
            var doc = ConfigDocument.Parse(text);
            doc.SetValue(doc.Root.Sections.Single().Find("size")!, "11");
            Assert.Equal("Widget A {\r\n    size 11\r\n}\r\n", doc.ToText());
        }

        [Fact]
        public void ReportsUnbalancedBraces()
        {
            Assert.NotEmpty(ConfigDocument.Parse("Widget A {\n size 1\n").Errors);
            Assert.NotEmpty(ConfigDocument.Parse("}\n").Errors);
        }
    }

    public class ThemeTests
    {
        private const string Sample =
            "Display dpf {\n    Driver 'DPF'\n}\n" +
            "Display other {\n    Driver 'Image'\n}\n" +
            "Widget CPU {\n    class 'Truetype'\n}\n" +
            "Layout first {\n    Layer 1 {\n        X1.Y1 'CPU'\n    }\n}\n" +
            "Layout second {\n    Layer 2 {\n        X16.Y6    'CPU'\n        X20.Y40   'CPU'\n    }\n    Row3.Col4 'CPU'\n}\n" +
            "Display 'DPF'\n" +
            "Layout 'second'\n";

        [Fact]
        public void SelectsDisplayAndLayoutByTopLevelKeys()
        {
            var theme = Theme.FromText(Sample, ".");
            Assert.Equal("dpf", theme.Display!.Name);
            Assert.Equal("second", theme.Layout!.Name);
        }

        [Fact]
        public void ReadsEveryPlacementIncludingRepeatsAndRowCol()
        {
            var theme = Theme.FromText(Sample, ".");
            Assert.Equal(3, theme.Placements.Count);
            Assert.All(theme.Placements, p => Assert.Equal("CPU", p.WidgetName));
            Assert.Equal((2, 16, 6), (theme.Placements[0].Layer, theme.Placements[0].Row, theme.Placements[0].Col));
            Assert.Equal((1, 3, 4), (theme.Placements[2].Layer, theme.Placements[2].Row, theme.Placements[2].Col));
        }

        [Fact]
        public void MovingAPlacementRewritesOnlyItsKey()
        {
            var theme = Theme.FromText(Sample, ".");
            theme.MovePlacement(theme.Placements[0], 100, 7);
            theme.MovePlacement(theme.Placements[2], 5, 6);
            var expected = Sample
                .Replace("X16.Y6    'CPU'", "X100.Y7   'CPU'")
                .Replace("Row3.Col4 'CPU'", "Row5.Col6 'CPU'");
            Assert.Equal(expected, theme.Document.ToText());
        }

        [Theory]
        [MemberData(nameof(ConfigDocumentTests.AllConfigs), MemberType = typeof(ConfigDocumentTests))]
        public void EveryLayoutEntryInShippedThemesIsUnderstood(string relativePath)
        {
            if (!relativePath.Replace('\\', '/').StartsWith("themes/")) return;
            var theme = Theme.Load(Path.Combine(ConfigDocumentTests.RepoRoot, relativePath));
            Assert.Empty(theme.Document.Errors);
            Assert.NotNull(theme.Layout);
            Assert.NotEmpty(theme.Placements);
            foreach (var p in theme.Placements)
                Assert.True(theme.FindWidget(p.WidgetName) != null, $"layout references unknown widget '{p.WidgetName}'");
        }
    }
}
