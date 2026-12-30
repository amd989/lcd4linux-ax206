using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SkiaSharp;
using ThemeEditor.Mcp;
using ThemeEditor.Models;
using ThemeEditor.Rendering;
using Xunit;

namespace ThemeEditor.Tests
{
    /// <summary>Making themes the way the MCP tools do.</summary>
    public sealed class ThemeStudioTests : IDisposable
    {
        private readonly McpTestData _data = new();
        private readonly ThemeStudio _studio;

        public ThemeStudioTests() => _studio = _data.Studio();

        public void Dispose()
        {
            _studio.Dispose();
            _data.Dispose();
        }

        private static EditOp Text(string name, int row, int col, string expression) =>
            new("add", ClassName: "Truetype", Name: name, Row: row, Col: col, Width: 100, Height: 20,
                Properties: new() { ["expression"] = expression, ["font"] = $"'{McpTestData.Font}'", ["size"] = "10" });

        private static EditOp Set(string widget, string key, string value) =>
            new("setProperties", Widget: widget, Properties: new() { [key] = value });

        private string Source(string name) => _studio.View(name, v => v.Theme.Document.ToText());

        private IReadOnlyList<string> Problems(string name) => _studio.View(name, v =>
        {
            using var rendered = _studio.Render(v.Theme, RenderedTheme.DefaultLevel);
            return ThemeProblems.Find(v.Theme, rendered, _studio.Now);
        });

        private SKColor Pixel(string name, int x, int y) => _studio.View(name, v =>
        {
            using var rendered = _studio.Render(v.Theme, RenderedTheme.DefaultLevel);
            return rendered.Frame.Bitmap.GetPixel(x, y);
        });

        [Fact]
        public void CreateEditPreviewSaveRoundTrip()
        {
            _studio.Create("MyNas", portrait: true, 320, 480, "102030");
            _studio.Edit("MyNas",
            [
                new("setVariable", Key: "disk", Value: "'sda'"),
                Text("Title", 10, 10, "'NAS'"),
                new("add", ClassName: "GraphicBar", Name: "Load", Row: 40, Col: 10, Width: 200, Height: 12, Properties: new() { ["color"] = "'ff0000'" }),
            ]);
            Assert.False(Directory.Exists(_data.PathOf("themes/MyNas")));
            Assert.Empty(Problems("MyNas"));
            Assert.Equal(new SKColor(0x10, 0x20, 0x30), Pixel("MyNas", 300, 300));
            Assert.Equal(SKColors.Red, Pixel("MyNas", 20, 45));

            var saved = _studio.Save("MyNas", overwrite: false);

            Assert.Equal(new[] { "themes/MyNas/background.png", "themes/MyNas/dpf_mynas.conf", "themes/MyNas/preview.png" }, saved.Files.Order(StringComparer.Ordinal));
            Assert.Equal(saved.Files.Order(StringComparer.Ordinal),
                Directory.GetFiles(_data.PathOf("themes/MyNas")).Select(f => "themes/MyNas/" + Path.GetFileName(f)).Order(StringComparer.Ordinal));
            Assert.Equal(new[] { "MyNas", "Sample" }, Directory.GetDirectories(_data.PathOf("themes")).Select(Path.GetFileName).Order());

            // The saved theme stands on its own, without the studio.
            var theme = Theme.Load(_data.PathOf("themes/MyNas/dpf_mynas.conf"));
            Assert.Empty(theme.Document.Errors);
            using var rendered = RenderedTheme.Render(theme, RenderedTheme.DefaultLevel, DateTime.Now);
            Assert.Equal((320, 480), (rendered.Display.Width, rendered.Display.Height));
            Assert.All(rendered.Frame.Widgets, w => Assert.Null(w.Render.Warning));
            Assert.Equal(rendered.ToPng(), _data.Read("themes/MyNas/preview.png"));
            Assert.Equal(("MyNas", false), _studio.List()[0]);
        }

        [Fact]
        public void UntouchedLinesKeepTheirExactBytes()
        {
            _studio.Edit("Sample", [Set("Temp", "size", "14"), new("move", Widget: "Temp", Row: 20, Col: 10)]);
            _studio.Save("Sample", overwrite: true);

            var expected = McpTestData.SampleText.Replace("size 12", "size 14").Replace("X10.Y10   ", "X20.Y10   ");
            Assert.Equal(Encoding.Latin1.GetBytes(expected), _data.Read(McpTestData.SampleConfig));
        }

        [Fact]
        public void ACharacterTheFileCannotHoldIsRefusedBeforeItIsLost()
        {
            var error = Assert.Throws<EditException>(() => _studio.Edit("Sample", [Set("Temp", "expression", "'\u2193'")]));
            Assert.Contains("Latin-1", error.Message);
            Assert.False(_studio.List().Single().Unsaved);
        }

        [Fact]
        public void AnExistingThemeIsOnlyReplacedWhenTheCallSaysSo()
        {
            _studio.Edit("Sample", [Set("Temp", "size", "14")]);
            _studio.SetPicture("Sample", null, null, null, _ => McpTestData.Png(320, 480, SKColors.Lime));
            var before = Directory.GetFiles(_data.PathOf("themes/Sample")).ToDictionary(f => f, File.ReadAllBytes);

            var error = Assert.Throws<EditException>(() => _studio.Save("Sample", overwrite: false));

            Assert.Contains("themes/Sample/Back.png", error.Message);
            Assert.Contains(McpTestData.SampleConfig, error.Message);
            Assert.Equal(before, Directory.GetFiles(_data.PathOf("themes/Sample")).ToDictionary(f => f, File.ReadAllBytes));

            _studio.Save("Sample", overwrite: true);
            Assert.Equal(McpTestData.Png(320, 480, SKColors.Lime), _data.Read("themes/Sample/Back.png"));
        }

        [Fact]
        public void AConfigChangedBySomethingElseIsNotOverwritten()
        {
            _studio.Edit("Sample", [Set("Temp", "size", "14")]);
            File.AppendAllText(_data.PathOf(McpTestData.SampleConfig), "\n# by hand");
            var bytes = _data.Read(McpTestData.SampleConfig);

            Assert.Throws<EditException>(() => _studio.Save("Sample", overwrite: true));
            Assert.Equal(bytes, _data.Read(McpTestData.SampleConfig));

            _studio.Discard("Sample");
            Assert.EndsWith("# by hand", Source("Sample"));
        }

        [Fact]
        public void ANewThemeDoesNotReplaceOneThatAppearedMeanwhile()
        {
            _studio.Create("Late", portrait: false, 480, 320, "000000");
            Directory.CreateDirectory(_data.PathOf("themes/Late"));
            Assert.Throws<EditException>(() => _studio.Save("Late", overwrite: true));
            Assert.Empty(Directory.GetFiles(_data.PathOf("themes/Late")));
        }

        [Fact]
        public void AFolderSwappedForALinkIsNotWrittenThrough()
        {
            _studio.Edit("Sample", [Set("Temp", "size", "14")]);
            _studio.SetPicture("Sample", "icon.png", 10, 10, _ => McpTestData.Png(10, 10, SKColors.Lime));
            var outside = Path.Combine(_data.Root, "outside", "Sample");
            Directory.Move(_data.PathOf("themes/Sample"), outside);
            _data.Link(_data.PathOf("themes/Sample"), outside);

            Assert.Throws<EditException>(() => _studio.Save("Sample", overwrite: true));
            Assert.False(File.Exists(Path.Combine(outside, "icon.png")));
        }

        [Fact]
        public void AFailedStepChangesNothingAndSaysWhichOneItWas()
        {
            _studio.Create("Steps", portrait: false, 480, 320, "000000");
            var before = Source("Steps");
            var error = Assert.Throws<EditException>(() => _studio.Edit("Steps", [Text("A", 1, 1, "'a'"), new("move", Widget: "Nope", Row: 1)]));
            Assert.StartsWith("Step 2 (move)", error.Message);
            Assert.Equal(before, Source("Steps"));
        }

        [Theory]
        [InlineData("'a'\n}\nWidget Evil {")]
        [InlineData("'a' {")]
        [InlineData("'a' # rest")]
        [InlineData("1\r2")]
        public void AValueCannotAddLinesOrBlocks(string value)
        {
            Assert.Throws<EditException>(() => _studio.Edit("Sample", [Set("Temp", "expression", value)]));
            Assert.Throws<EditException>(() => _studio.Edit("Sample", [new("setVariable", Key: "x", Value: value)]));
        }

        [Fact]
        public void MisspelledPropertiesAreRefused()
        {
            var error = Assert.Throws<EditException>(() => _studio.Edit("Sample", [Set("Temp", "colour", "'ffffff'")]));
            Assert.Contains("fcolor", error.Message);
        }

        [Fact]
        public void ACopyHasItsOwnPicturesAndLeavesTheOriginalAlone()
        {
            var files = Directory.GetFiles(_data.PathOf("themes/Sample")).ToDictionary(f => f, File.ReadAllBytes);
            _studio.Copy("Second", "Sample");
            Assert.Contains("file 'themes/Second/Back.png'", Source("Second"));
            Assert.Empty(Problems("Second"));
            _studio.Save("Second", overwrite: false);

            Assert.Equal(_data.Read("themes/Sample/Back.png"), _data.Read("themes/Second/Back.png"));
            Assert.Equal(Encoding.Latin1.GetBytes(McpTestData.SampleText.Replace("themes/Sample/", "themes/Second/")), _data.Read("themes/Second/dpf_second.conf"));
            Assert.Equal(files, Directory.GetFiles(_data.PathOf("themes/Sample")).ToDictionary(f => f, File.ReadAllBytes));
        }

        [Fact]
        public void AFailedCopyLeavesNothingBehind()
        {
            Assert.Throws<EditException>(() => _studio.Copy("Second", "Missing"));
            Assert.Throws<EditException>(() => _studio.Create("Big", portrait: false, 100000, 100000, "000000"));
            Assert.Equal(new[] { ("Sample", false) }, _studio.List());
        }

        [Fact]
        public void DrawsShapesAndKeepsWhatWasThere()
        {
            _studio.Create("Draw", portrait: false, 480, 320, "000000");
            void Draw(bool keep, params Shape[] shapes) => _studio.SetPicture("Draw", null, null, null,
                size => BackgroundPainter.Draw(size.Width, size.Height, shapes, keep ? size.Current : null, _studio.Folders.Resolve));

            Draw(false, new Shape("rect", Width: 480, Height: 320, Fill: "0000ff", FillTo: "00ff00", Gradient: "right"));
            Assert.True(Pixel("Draw", 2, 100).Blue > 240 && Pixel("Draw", 477, 100).Green > 240);

            Draw(true,
                new Shape("ellipse", X: 100, Y: 100, Width: 40, Height: 40, Fill: "ff0000"),
                new Shape("line", X: 0, Y: 10, X2: 480, Y2: 10, Stroke: "ffffff", StrokeWidth: 4),
                new Shape("path", X: 200, Y: 200, Path: "M0 0 L20 0 L20 20 L0 20 Z", Fill: "ffff00"),
                new Shape("arc", X: 300, Y: 100, Width: 80, Height: 80, Stroke: "ff00ff", StrokeWidth: 10),
                new Shape("text", X: 10, Y: 280, Text: "MMMM", Font: McpTestData.Font, Size: 40, Fill: "ffffff"));
            Assert.Equal(SKColors.Red, Pixel("Draw", 120, 120));
            Assert.Equal(SKColors.White, Pixel("Draw", 240, 10));
            Assert.Equal(SKColors.Yellow, Pixel("Draw", 210, 210));
            Assert.Equal(SKColors.Magenta, Pixel("Draw", 340, 100));
            Assert.True(Pixel("Draw", 2, 100).Blue > 240);
            Assert.Empty(Problems("Draw"));
        }

        [Theory]
        [InlineData("../../outside/secret.ttf")]
        [InlineData("/usr/share/fonts/x.ttf")]
        [InlineData(null)]
        public void DrawnTextOnlyUsesFontsInTheFolder(string? font) =>
            Assert.Throws<EditException>(() => BackgroundPainter.Draw(10, 10, [new Shape("text", Text: "x", Font: font)], null, _studio.Folders.Resolve));

        [Theory]
        [InlineData("../x.png")]
        [InlineData("a/b.png")]
        [InlineData("x.conf")]
        [InlineData("preview.png")]
        [InlineData("x.png\n")]
        public void PictureNamesCannotLeadElsewhere(string file) =>
            Assert.Throws<EditException>(() => _studio.SetPicture("Sample", file, 10, 10, _ => McpTestData.Png(10, 10, SKColors.Lime)));

        [Fact]
        public void AThemeWithoutABackgroundGetsOne()
        {
            _studio.Edit("Sample", [new("delete", Widgets: ["Background"])]);
            var path = _studio.SetPicture("Sample", null, null, null, _ => McpTestData.Png(320, 480, SKColors.Lime));
            Assert.Equal("themes/Sample/background.png", path);
            Assert.Equal(SKColors.Lime, Pixel("Sample", 200, 200));
        }

        [Theory]
        [InlineData("cover", 255)]
        [InlineData("contain", 0)]
        [InlineData("stretch", 255)]
        public void ImportedPicturesAreFitted(string fit, int cornerAlpha)
        {
            using var bitmap = SKBitmap.Decode(BackgroundPainter.Fit(_studio.Folders.Picture("photo.png"), 320, 480, fit));
            Assert.Equal((320, 480), (bitmap.Width, bitmap.Height));
            Assert.Equal(cornerAlpha, bitmap.GetPixel(0, 0).Alpha);
            Assert.Equal(255, bitmap.GetPixel(160, 240).Alpha);
        }

        [Fact]
        public void AThemeCannotShowFilesFromElsewhere()
        {
            _studio.Edit("Sample",
            [
                new("add", ClassName: "Image", Name: "Spy", Row: 50, Col: 50, Properties: new() { ["file"] = "'../outside/secret.png'" }),
                new("add", ClassName: "Image", Name: "Spy2", Row: 200, Col: 50,
                    Properties: new() { ["file"] = $"'{Path.Combine(_data.Root, "outside", "secret.png").Replace('\\', '/')}'" }),
            ]);
            Assert.NotEqual(SKColors.Red, Pixel("Sample", 100, 100));
            Assert.NotEqual(SKColors.Red, Pixel("Sample", 100, 250));
            Assert.Contains(Problems("Sample"), p => p.StartsWith("Spy:"));
            Assert.Contains(Problems("Sample"), p => p.StartsWith("Spy2:"));
        }

        [Fact]
        public void CommandsAreReportedAndNeverRun()
        {
            var marker = Path.Combine(_data.Root, "ran");
            _studio.Create("Exec", portrait: false, 480, 320, "000000");
            _studio.Edit("Exec", [Text("Run", 10, 10, $"exec('echo x > \"{marker}\"', 1000) . 'exec(no)'")]);
            Problems("Exec");
            var saved = _studio.Save("Exec", overwrite: false);

            Assert.False(File.Exists(marker));
            Assert.Equal(new[] { $"exec('echo x > \"{marker}\"')" }, saved.Commands);
        }

        [Fact]
        public void ProblemsAreFound()
        {
            _studio.Create("Bad", portrait: false, 480, 320, "000000");
            _studio.Edit("Bad",
            [
                Text("Cut", 10, 10, "'far too long for the box it is in'"),
                Text("Wide", 40, 10, "precision(proc_stat::cpu('busy', 500), 0) . '%'"),
                new("resize", Widget: "Wide", Width: 28),
                Text("Off", 70, 420, "'x'"),
                Text("Gone", 400, 10, "'x'"),
                Text("Unquoted", 100, 10, "CPU"),
                Text("Red", 130, 10, "'x'"),
                Set("Red", "fcolor", "'red'"),
                Text("One", 200, 10, "'x'"),
                Text("Two", 210, 10, "'x'"),
            ]);
            var problems = string.Join('\n', Problems("Bad"));

            Assert.Contains("Cut: text is", problems);
            Assert.Contains("at level 100 but the box is 28x", problems);
            Assert.Contains("Off: 39 px past the right edge", problems);
            Assert.Contains("Gone: completely outside the 480x320 display", problems);
            Assert.Contains("Unquoted: expression uses 'CPU'", problems);
            Assert.Contains("Red: fcolor 'red' is not a color", problems);
            Assert.Contains("Two over One (100x10 px)", problems);
        }

        /// <summary>widget_ttf.c and widget_image.c draw once unless reload is set, which the preview can't show.</summary>
        [Fact]
        public void TextThatNeverChangesOnTheDisplayIsAProblem()
        {
            _studio.Create("Still", portrait: false, 480, 320, "000000");
            _studio.Edit("Still",
            [
                Text("Clock", 10, 10, "strftime('%H:%M', time())"),
                Text("Label", 40, 10, "'CPU (now)'"),
                Text("Host", 70, 10, "uname('nodename')"),
                Set("Clock", "update", "tick"),
                Set("Label", "update", "tick"),
            ]);
            Assert.StartsWith("Clock: drawn once and never again", Assert.Single(Problems("Still")));

            _studio.Edit("Still", [Set("Clock", "reload", "1")]);
            Assert.Empty(Problems("Still"));

            // Without update, lcd4linux updates every 100 ms.
            _studio.Edit("Still", [Set("Clock", "reload", "0"), new("removeProperty", Widget: "Clock", Key: "update")]);
            Assert.StartsWith("Clock: drawn once and never again", Assert.Single(Problems("Still")));
        }

        [Theory]
        [InlineData("Sparkline", "netdev('eth0', 'Rx_bytes', 1000)", "100", true)]
        [InlineData("Sparkline", "netdev('eth0', 'Rx_bytes', 1000)", null, false)]
        [InlineData("Sparkline", "netdev('eth0', 'Rx_bytes', 1000)", "125000000", false)]
        [InlineData("Sparkline", "netdev('eth0', 'Rx_bytes', 1000) / 1048576", "100", false)]
        [InlineData("GraphicBar", "diskstats('^sda$', 'read_sectors', 1000)", "100", true)]
        [InlineData("GraphicBar", "proc_stat::cpu('busy', 500)", "100", false)]
        [InlineData("Gauge", "netdev('eth0', 'Rx_bytes', 1000)", null, true)]
        public void ARateOnAPercentScaleIsAProblem(string className, string expression, string? max, bool expected)
        {
            _studio.Create("Rate", portrait: false, 480, 320, "000000");
            _studio.Edit("Rate",
            [
                new("add", ClassName: className, Name: "Net", Row: 10, Col: 10, Width: 100, Height: 40),
                Set("Net", "expression", expression),
                max == null ? new("removeProperty", Widget: "Net", Key: "max") : Set("Net", "max", max),
            ]);
            Assert.Equal(expected, Problems("Rate").Any(p => p.StartsWith("Net: ") && p.Contains("per second")));
        }

        [Fact]
        public void MoreCommandsThanLcd4linuxCanRunAreAProblem()
        {
            _studio.Create("Many", portrait: false, 480, 320, "000000");
            EditOp Run(int i) => Text("Run" + i, 1 + i * 20, 1, $"exec('echo {i}', 1000)");
            _studio.Edit("Many", Enumerable.Range(0, 16).Select(Run).ToList());
            Assert.DoesNotContain(Problems("Many"), p => p.Contains("exec()"));
            _studio.Edit("Many", [Text("Last", 1, 200, "exec('echo 16', 1000)")]);
            Assert.Contains(Problems("Many"), p => p.StartsWith("17 different exec() commands"));
        }

        [Fact]
        public void TheShippedThemesHaveNoMadeUpProblems()
        {
            using var studio = new ThemeStudio(new ThemeFolders(ConfigDocumentTests.RepoRoot), TimeProvider.System);
            var found = studio.List().SelectMany(t => studio.View(t.Name, v =>
            {
                using var rendered = studio.Render(v.Theme, RenderedTheme.DefaultLevel);
                return ThemeProblems.Find(v.Theme, rendered, studio.Now);
            })).Where(p => p.Contains("is not a variable") || p.Contains("is not a color") || p.Contains("exec()"));

            // OPNSense really does write stroke solid without quotes.
            Assert.Equal(new[] { "Net_Sparkline_Down: stroke uses 'solid', which is not a variable. A string needs quotes: 'solid'" }, found);
        }
    }
}
