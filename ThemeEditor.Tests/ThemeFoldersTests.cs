using System;
using System.IO;
using System.Linq;
using ThemeEditor.Mcp;
using ThemeEditor.Models;
using Xunit;

namespace ThemeEditor.Tests
{
    /// <summary>The MCP server only reaches the themes and fonts folders, and the import folder when there is one.</summary>
    public sealed class ThemeFoldersTests : IDisposable
    {
        private readonly McpTestData _data = new();

        public void Dispose() => _data.Dispose();

        [Theory]
        [InlineData("")]
        [InlineData("themes")]
        [InlineData("themes/")]
        [InlineData("themes/..")]
        [InlineData("../outside/secret.png")]
        [InlineData("themes/../../outside/secret.png")]
        [InlineData("themes/Sample/../../../outside/secret.png")]
        [InlineData("themes/.. /../outside/secret.png")]
        [InlineData("themes/.../x.png")]
        [InlineData("themes\\..\\..\\outside\\secret.png")]
        [InlineData("fonts/../other/x.ttf")]
        [InlineData("other/x.png")]
        [InlineData("Themes/Sample/Back.png")]
        [InlineData("/etc/passwd")]
        [InlineData("//server/share/x.png")]
        [InlineData("C:/Windows/win.ini")]
        [InlineData("themes/Sample/Back.png:stream")]
        [InlineData("themes/Sample/\0.png")]
        public void PathsOutsideAreRefused(string path) => Assert.Null(_data.Folders().Resolve(path));

        [Fact]
        public void AnAbsolutePathIsRefusedEvenInsideTheFolder() =>
            Assert.Null(_data.Folders().Resolve(_data.PathOf("themes/Sample/Back.png").Replace('\\', '/')));

        [Theory]
        [InlineData("themes/Sample/Back.png")]
        [InlineData("themes/./Sample//Back.png")]
        [InlineData("fonts/mono/Mono.ttf")]
        public void PathsInsideAreFound(string path) => Assert.True(File.Exists(_data.Folders().Resolve(path)));

        [Fact]
        public void LinksThatLeadOutsideAreRefused()
        {
            _data.Link(_data.PathOf("themes/Linked"), Path.Combine(_data.Root, "outside"));
            _data.Link(_data.PathOf("themes/Sample/more"), Path.Combine(_data.Root, "outside"));
            var folders = _data.Folders();

            Assert.True(File.Exists(_data.PathOf("themes/Linked/secret.png")));
            Assert.Null(folders.Resolve("themes/Linked/secret.png"));
            Assert.Null(folders.Resolve("themes/Sample/more/secret.png"));
            Assert.Null(folders.Resolve("themes/Sample/more/new.png"));
            Assert.Equal(new[] { "Sample" }, folders.Themes().Select(t => t.Name));
            Assert.DoesNotContain(folders.Images(), i => i.Contains("secret"));
        }

        [Fact]
        public void LinksThatStayInsideWork()
        {
            _data.Link(_data.PathOf("themes/Alias"), _data.PathOf("themes/Sample"));
            Assert.True(File.Exists(_data.Folders().Resolve("themes/Alias/Back.png")));
        }

        [Fact]
        public void TheThemesFolderMayBeALinkItself()
        {
            var moved = Path.Combine(_data.Root, "elsewhere");
            Directory.Move(_data.PathOf("themes"), moved);
            _data.Link(_data.PathOf("themes"), moved);
            Assert.NotNull(_data.Folders().Resolve("themes/Sample/Back.png"));
            Assert.Single(_data.Folders().Themes());
        }

        [Theory]
        [InlineData("")]
        [InlineData("..")]
        [InlineData("a/b")]
        [InlineData("a\\b")]
        [InlineData("-x")]
        [InlineData(".hidden")]
        [InlineData("a b")]
        [InlineData("a.b")]
        [InlineData("name\n")]
        [InlineData("con")]
        [InlineData("LPT1")]
        [InlineData("sample")]
        [InlineData("Sample")]
        public void BadOrTakenThemeNamesAreRefused(string name) =>
            Assert.Throws<EditException>(() => _data.Folders().NewThemeFolder(name));

        [Theory]
        [InlineData("../outside/secret.png")]
        [InlineData("missing.png")]
        [InlineData("linked/secret.png")]
        [InlineData("notes.txt")]
        public void OnlyPicturesInTheImportFolderCanBeImported(string name)
        {
            File.WriteAllText(Path.Combine(_data.Pictures, "notes.txt"), "text");
            _data.Link(Path.Combine(_data.Pictures, "linked"), Path.Combine(_data.Root, "outside"));
            var folders = _data.Folders();

            Assert.Equal(new[] { "photo.png" }, folders.Pictures());
            Assert.Throws<EditException>(() => folders.Picture(name));
            Assert.True(File.Exists(folders.Picture("photo.png")));
        }

        [Fact]
        public void WithoutAnImportFolderNothingCanBeImported()
        {
            var folders = _data.Folders(pictures: false);
            Assert.False(folders.CanImport);
            Assert.Empty(folders.Pictures());
            Assert.Throws<EditException>(() => folders.Picture("photo.png"));
        }
    }
}
