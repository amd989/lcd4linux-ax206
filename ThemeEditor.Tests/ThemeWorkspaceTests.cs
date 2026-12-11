using System;
using System.IO;
using System.Linq;
using System.Text;
using ThemeEditor.Models;
using Xunit;

namespace ThemeEditor.Tests
{
    public class ThemeWorkspaceTests
    {
        [Fact]
        public void AConfigAwayFromItsThemeResolvesPathsAgainstTheGivenWorkspace()
        {
            // Like /etc/lcd4linux/lcd4linux.conf, which lcd4linux runs from /usr/share/lcd4linux.
            var dir = Directory.CreateTempSubdirectory("lcd4linux-etc").FullName;
            try
            {
                var config = Path.Combine(dir, "lcd4linux.conf");
                File.Copy(Path.Combine(ConfigDocumentTests.RepoRoot, "themes", "Cyberdeck", "dpf_cyberdeck.conf"), config);

                var theme = Theme.Load(config, ConfigDocumentTests.RepoRoot);

                Assert.Equal(ConfigDocumentTests.RepoRoot, theme.WorkspaceRoot);
                Assert.NotNull(theme.ResolvePath("fonts/roboto/Roboto-Bold.ttf"));
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public void WithTextKeepsALatin1FileLatin1()
        {
            var dir = Directory.CreateTempSubdirectory("lcd4linux-latin1").FullName;
            try
            {
                var path = Path.Combine(dir, "theme.conf");
                var latin1 = Encoding.Latin1;
                File.WriteAllBytes(path, latin1.GetBytes("Widget T {\n    text 'café'\n}\n"));

                var theme = Theme.Load(path);
                theme.WithText(theme.Document.ToText() + "# ü\n").Save(path);

                Assert.Equal(latin1.GetBytes("Widget T {\n    text 'café'\n}\n# ü\n"), File.ReadAllBytes(path));
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
