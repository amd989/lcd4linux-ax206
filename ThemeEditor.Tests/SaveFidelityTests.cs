using System;
using System.IO;
using System.Linq;
using System.Text;
using ThemeEditor.Models;
using Xunit;

namespace ThemeEditor.Tests
{
    /// <summary>Saving must give back exactly the bytes that were loaded, plus only the user's edits.</summary>
    public class SaveFidelityTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "te-save-" + Path.GetRandomFileName());

        public SaveFidelityTests() => Directory.CreateDirectory(_dir);

        public void Dispose()
        {
            try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        }

        [Theory]
        [InlineData("")]
        [InlineData("\n")]
        [InlineData("a 1")]
        [InlineData("a 1\r\nb 2\nc 3\r\n")]
        [InlineData("a 1\nb 2\r\nc 3")]
        [InlineData("a 1\rb 2\n")]
        public void MixedLineEndingsRoundTrip(string text) =>
            Assert.Equal(text, ConfigDocument.Parse(text).ToText());

        [Fact]
        public void LoneCarriageReturnIsNotALineBreakLikeCfgRead()
        {
            var doc = ConfigDocument.Parse("a 1\rb 2\n");
            Assert.Single(doc.Root.Entries);
        }

        [Fact]
        public void EditKeepsOtherLinesEndings()
        {
            var doc = ConfigDocument.Parse("Widget W {\r\n    class 'Text'\n}\r\n");
            var widget = doc.Root.Sections.Single();
            doc.SetValue(widget.Find("class")!, "'Icon'");
            doc.AddEntry(widget, "width", "10");

            Assert.Equal("Widget W {\r\n    class 'Icon'\n    width 10\r\n}\r\n", doc.ToText());
        }

        [Fact]
        public void AppendingToFileWithoutFinalNewlineSeparatesLines()
        {
            var doc = ConfigDocument.Parse("a 1\nb 2");
            doc.AddEntry(doc.Root, "c", "3");
            Assert.Equal("a 1\nb 2\nc 3", doc.ToText());
        }

        [Fact]
        public void Latin1FileSavesBackUnchanged()
        {
            var path = Path.Combine(_dir, "latin1.conf");
            // 0xB0 is the degree sign in Latin-1 and invalid on its own in UTF-8.
            var original = new byte[] { (byte)'u', (byte)' ', (byte)'\'', 0xB0, (byte)'C', (byte)'\'', (byte)'\n' };
            File.WriteAllBytes(path, original);

            var theme = Theme.Load(path);
            Assert.Equal("'°C'", theme.Document.Root.Find("u")!.Value);
            theme.Save(path);

            Assert.Equal(original, File.ReadAllBytes(path));
        }

        [Fact]
        public void Latin1FileRefusesCharacterItCannotHold()
        {
            var path = Path.Combine(_dir, "latin1.conf");
            File.WriteAllBytes(path, new byte[] { (byte)'u', (byte)' ', 0xB0, (byte)'\n' });
            var theme = Theme.Load(path);
            theme.Document.SetValue(theme.Document.Root.Find("u")!, "'€'");

            Assert.Throws<EncoderFallbackException>(() => theme.Save(path));
            Assert.Equal(new byte[] { (byte)'u', (byte)' ', 0xB0, (byte)'\n' }, File.ReadAllBytes(path));
            Assert.Single(Directory.GetFiles(_dir)); // no temp file left behind
        }

        [Fact]
        public void Utf8WithBomRoundTrips()
        {
            var path = Path.Combine(_dir, "bom.conf");
            var original = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes("u '°C'\n")).ToArray();
            File.WriteAllBytes(path, original);

            Theme.Load(path).Save(path);

            Assert.Equal(original, File.ReadAllBytes(path));
        }

        [Fact]
        public void SavingThroughSymlinkWritesTargetAndKeepsLink()
        {
            var target = Path.Combine(_dir, "theme.conf");
            var link = Path.Combine(_dir, "lcd4linux.conf");
            File.WriteAllText(target, "a 1\n");
            try
            {
                File.CreateSymbolicLink(link, target);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return; // Windows without symlink rights: nothing to test.
            }

            var theme = Theme.Load(link);
            theme.Document.SetValue(theme.Document.Root.Find("a")!, "2");
            theme.Save(link);

            Assert.NotNull(new FileInfo(link).LinkTarget);
            Assert.Equal("a 2\n", File.ReadAllText(target));
        }

        [Fact]
        public void SavingKeepsUnixPermissions()
        {
            if (OperatingSystem.IsWindows()) return;

            var path = Path.Combine(_dir, "lcd4linux.conf");
            File.WriteAllText(path, "a 1\n");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);

            Theme.Load(path).Save(path);

            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
    }
}
