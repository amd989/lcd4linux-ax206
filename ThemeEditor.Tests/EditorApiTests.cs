using System;
using System.IO;
using System.Linq;
using ThemeEditor.Models;
using ThemeEditor.Web;
using Xunit;

namespace ThemeEditor.Tests
{
    /// <summary>The browser editor's back end: steps applied to config text, through the same Core code as the desktop editor.</summary>
    public class EditorApiTests
    {
        private static readonly DateTime Now = new(2026, 1, 1, 12, 0, 0);
        private static string Root => ConfigDocumentTests.RepoRoot;
        private static string Cyberdeck => File.ReadAllText(Path.Combine(Root, "themes", "Cyberdeck", "dpf_cyberdeck.conf"));

        private static EditResponse Edit(string text, params EditOp[] ops) =>
            EditorApi.Edit(new EditRequest(text, 65, ops), Root, Now);

        private static int IndexOf(EditResponse response, string widget) =>
            response.Placements.Single(p => p.Widget == widget).Index;

        private static string[] ChangedLines(string before, string after)
        {
            var a = before.Split('\n');
            var b = after.Split('\n');
            Assert.Equal(a.Length, b.Length);
            return a.Zip(b).Where(pair => pair.First != pair.Second).Select(pair => pair.Second.Trim()).ToArray();
        }

        [Fact]
        public void NoStepsRendersAndKeepsTheTextExactly()
        {
            var response = Edit(Cyberdeck);

            Assert.Equal(Cyberdeck, response.Text);
            Assert.Equal((480, 320), (response.Width, response.Height));
            Assert.StartsWith("data:image/png;base64,", response.Image);
            Assert.Contains(response.Placements, p => p.Background);
            Assert.Contains(response.Widgets, w => w.Name == "FPS_TTF" && w.Properties.Any(p => p.Key == "size" && p.Kind == "Number"));
            Assert.Null(response.Select);
        }

        [Fact]
        public void MovingAWidgetChangesOnlyItsLayoutLine()
        {
            var start = Edit(Cyberdeck);
            var fps = start.Placements.Single(p => p.Widget == "FPS_TTF");

            var moved = Edit(Cyberdeck, new EditOp("move", Index: fps.Index, Row: fps.Row - 20, Col: fps.Col + 5));

            var changed = Assert.Single(ChangedLines(Cyberdeck, moved.Text));
            Assert.StartsWith($"X{fps.Row - 20}.Y{fps.Col + 5}", changed);
            Assert.Equal(fps.Top - 20, moved.Placements[fps.Index].Top);
        }

        [Fact]
        public void ResizingAGaugeWritesItsSizeKeys()
        {
            var start = Edit(Cyberdeck);
            var gauge = start.Placements.Single(p => p.Widget == "CPU_Gauge");

            var resized = Edit(Cyberdeck, new EditOp("resize", Index: gauge.Index, Width: 98, Height: 98));

            Assert.Equal(new[] { "width 98", "height 98" }, ChangedLines(Cyberdeck, resized.Text));
            Assert.Equal((98, 98), (resized.Placements[gauge.Index].Width, resized.Placements[gauge.Index].Height));
        }

        [Fact]
        public void SettingAPropertyKeepsTheRestOfTheFile()
        {
            var edited = Edit(Cyberdeck, new EditOp("set", Widget: "FPS_TTF", Key: "size", Value: "30"));
            Assert.Equal(new[] { "size 30" }, ChangedLines(Cyberdeck, edited.Text));
        }

        [Fact]
        public void AddingThenDeletingAWidgetLeavesTheFileAsItWas()
        {
            var added = Edit(Cyberdeck, new EditOp("add", ClassName: "Truetype", Layer: 1, Row: 100, Col: 100));
            var index = Assert.Single(added.Select!);
            Assert.Equal("Text", added.Placements[index].Widget);
            Assert.Contains(added.Widgets, w => w.Name == "Text" && w.ClassName == "Truetype" && w.Placed);

            var deleted = Edit(added.Text, new EditOp("delete", Indexes: new[] { index }));

            Assert.Equal(Cyberdeck, deleted.Text);
            Assert.Empty(deleted.Select!);
        }

        [Fact]
        public void DuplicateSelectsTheCopies()
        {
            var start = Edit(Cyberdeck);
            var fps = IndexOf(start, "FPS_TTF");

            var copied = Edit(Cyberdeck, new EditOp("duplicate", Indexes: new[] { fps }));

            var copy = copied.Placements[Assert.Single(copied.Select!)];
            Assert.Equal("FPS_TTF_2", copy.Widget);
            Assert.Equal(start.Placements[fps].Row + 10, copy.Row);
        }

        [Fact]
        public void MovingToAnotherLayerKeepsTheSelectionOnTheWidget()
        {
            var start = Edit(Cyberdeck);
            var fps = IndexOf(start, "FPS_TTF");

            var moved = Edit(Cyberdeck, new EditOp("layer", Index: fps, Layer: 3));

            var placement = moved.Placements[Assert.Single(moved.Select!)];
            Assert.Equal(("FPS_TTF", 3), (placement.Widget, placement.Layer));
        }

        [Fact]
        public void RenameUpdatesTheLayoutToo()
        {
            var renamed = Edit(Cyberdeck, new EditOp("rename", Widget: "FPS_TTF", Name: "Frames"));

            Assert.Contains(renamed.Placements, p => p.Widget == "Frames");
            Assert.DoesNotContain(renamed.Placements, p => p.Widget == "FPS_TTF");
            Assert.Equal(2, ChangedLines(Cyberdeck, renamed.Text).Length);
        }

        [Fact]
        public void AlignMovesWidgetsToTheSameLeftEdge()
        {
            var start = Edit(Cyberdeck);
            var indexes = new[] { IndexOf(start, "CPU_Gauge"), IndexOf(start, "RAM_Gauge") };

            var aligned = Edit(Cyberdeck, new EditOp("align", Indexes: indexes, Mode: "Left"));

            var lefts = indexes.Select(i => aligned.Placements[i].Left).Distinct();
            Assert.Equal(indexes.Min(i => start.Placements[i].Left), Assert.Single(lefts));
        }

        [Fact]
        public void PropertiesCanBeAddedAndRemoved()
        {
            var added = Edit(Cyberdeck, new EditOp("addProperty", Widget: "FPS_TTF", Key: "debugborder"));
            Assert.Contains(added.Widgets.Single(w => w.Name == "FPS_TTF").Properties, p => p.Key == "debugborder");

            var removed = Edit(added.Text, new EditOp("removeProperty", Widget: "FPS_TTF", Key: "debugborder"));
            Assert.Equal(Cyberdeck, removed.Text);
        }

        [Theory]
        [InlineData("removeProperty", "FPS_TTF", "class")]
        [InlineData("set", "NoSuchWidget", "size")]
        [InlineData("set", "FPS_TTF", "nosuchkey")]
        [InlineData("addProperty", "FPS_TTF", "size")]
        [InlineData("addProperty", "FPS_TTF", "bad key")]
        [InlineData("explode", "FPS_TTF", "size")]
        public void BadStepsAreRefusedWithAMessage(string op, string widget, string key)
        {
            var error = Assert.Throws<EditException>(() => Edit(Cyberdeck, new EditOp(op, Widget: widget, Key: key, Value: "1")));
            Assert.False(string.IsNullOrWhiteSpace(error.Message));
        }

        [Fact]
        public void AnIndexOutsideTheLayoutIsRefused() =>
            Assert.Throws<EditException>(() => Edit(Cyberdeck, new EditOp("move", Index: 999, Row: 1, Col: 1)));

        [Fact]
        public void RenamingOntoAnotherWidgetIsRefused() =>
            Assert.Throws<EditException>(() => Edit(Cyberdeck, new EditOp("rename", Widget: "FPS_TTF", Name: "CPU_Gauge")));

        [Fact]
        public void FilesListsFontsAndImagesAsConfigPaths()
        {
            var files = EditorApi.Files(Root);
            var fonts = (string[])files.GetType().GetProperty("Fonts")!.GetValue(files)!;
            var images = (string[])files.GetType().GetProperty("Images")!.GetValue(files)!;

            Assert.Contains("fonts/roboto/Roboto-Bold.ttf", fonts);
            Assert.All(images, i => Assert.StartsWith("themes/", i));
        }
    }
}
