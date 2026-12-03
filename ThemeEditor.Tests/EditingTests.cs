using System.Linq;
using ThemeEditor.Models;
using Xunit;

namespace ThemeEditor.Tests
{
    public class StructuralEditTests
    {
        private const string Sample =
            "Widget CPU {\n" +
            "    class 'Truetype'\n" +
            "    width 100\n" +
            "}\n" +
            "\n" +
            "Widget RAM {\n" +
            "    class 'Truetype'\n" +
            "}\n" +
            "\n" +
            "Layout main {\n" +
            "    Layer 1 {\n" +
            "        X10.Y10     'CPU'\n" +
            "        X30.Y10     'RAM'\n" +
            "    }\n" +
            "}\n" +
            "Layout other {\n" +
            "    Layer 1 {\n" +
            "        X5.Y5 'CPU'\n" +
            "    }\n" +
            "}\n" +
            "Layout 'main'\n";

        [Fact]
        public void AddWidgetGoesAfterLastWidgetWithBlankLine()
        {
            var theme = Theme.FromText(Sample, ".");
            theme.AddWidget("Gauge", new[] { ("class", "'Gauge'"), ("width", "80") });
            var text = theme.Document.ToText();
            Assert.Contains("Widget RAM {\n    class 'Truetype'\n}\n\nWidget Gauge {\n    class 'Gauge'\n    width 80\n}\n\nLayout main", text);
        }

        [Fact]
        public void AddPlacementCreatesMissingLayerInOrder()
        {
            var theme = Theme.FromText(Sample, ".");
            var p = theme.AddPlacement("RAM", 0, 7, 8);
            Assert.Equal((0, 7, 8), (p.Layer, p.Row, p.Col));
            Assert.Contains("Layout main {\n    Layer 0 {\n        X7.Y8 'RAM'\n    }\n    Layer 1 {", theme.Document.ToText());
        }

        [Fact]
        public void RenameUpdatesEveryLayout()
        {
            var theme = Theme.FromText(Sample, ".");
            theme.RenameWidget(theme.FindWidget("CPU")!, "Cpu_Text");
            var text = theme.Document.ToText();
            Assert.Contains("Widget Cpu_Text {", text);
            Assert.Contains("X10.Y10     'Cpu_Text'", text);
            Assert.Contains("X5.Y5 'Cpu_Text'", text);
            Assert.DoesNotContain("'CPU'", text);
        }

        [Fact]
        public void DuplicateCopiesBlockVerbatim()
        {
            var theme = Theme.FromText(Sample, ".");
            var name = theme.UniqueWidgetName("CPU");
            Assert.Equal("CPU_2", name);
            theme.DuplicateWidget(theme.FindWidget("CPU")!, name);
            Assert.Contains("}\n\nWidget CPU_2 {\n    class 'Truetype'\n    width 100\n}\n", theme.Document.ToText());
        }

        [Fact]
        public void RemoveWidgetDropsOneBlankLine()
        {
            var theme = Theme.FromText(Sample, ".");
            theme.RemoveWidget(theme.FindWidget("RAM")!);
            Assert.StartsWith("Widget CPU {\n    class 'Truetype'\n    width 100\n}\n\nLayout main", theme.Document.ToText());
        }

        [Fact]
        public void IsPlacedChecksAllLayouts()
        {
            var theme = Theme.FromText(Sample, ".");
            theme.RemovePlacement(theme.Placements.First(p => p.WidgetName == "CPU"));
            Assert.True(theme.IsPlaced("CPU"));   // still in layout 'other'
            Assert.Single(theme.Placements);
        }

        [Fact]
        public void SetLayerMovesEntryAndReindents()
        {
            var theme = Theme.FromText(Sample, ".");
            var ram = theme.Placements.First(p => p.WidgetName == "RAM");
            theme.SetPlacementLayer(ram, 2);
            Assert.Equal(2, ram.Layer);
            Assert.Contains("    Layer 2 {\n        X30.Y10     'RAM'\n    }\n}\nLayout other", theme.Document.ToText());
        }

        [Fact]
        public void SnapshotRestoreUndoesEverythingAndKeepsIdentity()
        {
            var theme = Theme.FromText(Sample, ".");
            var cpuPlacement = theme.Placements[0];
            var before = theme.Document.Snapshot();

            theme.RenameWidget(theme.FindWidget("CPU")!, "X1");
            theme.RemovePlacement(cpuPlacement);
            theme.AddWidget("New", new[] { ("class", "'Image'") });
            theme.Document.Restore(before);

            Assert.Equal(Sample, theme.Document.ToText());
            Assert.Same(cpuPlacement, theme.Placements[0]);
            Assert.Equal(10, cpuPlacement.Row);
        }
    }

    public class SnapEngineTests
    {
        [Fact]
        public void SnapsLeftEdgeToNeighbour()
        {
            var targets = new[] { new Box(100, 0, 50, 20) };
            var (dx, dy, guides) = SnapEngine.SnapMove(new Box(103, 50, 60, 10), targets, 480, 320, 5);
            Assert.Equal(-3, dx);
            Assert.Equal(0, dy);
            Assert.Contains(guides, g => g.Vertical && g.Position == 100);
        }

        [Fact]
        public void SnapsCenterToDisplayCenter()
        {
            var (dx, _, _) = SnapEngine.SnapMove(new Box(218, 100, 40, 10), System.Array.Empty<Box>(), 480, 320, 5);
            Assert.Equal(2, dx); // center 238 -> 240
        }

        [Fact]
        public void IgnoresFarTargets()
        {
            var (dx, dy, guides) = SnapEngine.SnapMove(new Box(50, 50, 10, 10), new[] { new Box(100, 100, 10, 10) }, 480, 320, 5);
            Assert.Equal((0, 0), (dx, dy));
            Assert.Empty(guides);
        }

        [Fact]
        public void AlignAndDistribute()
        {
            var boxes = new[] { new Box(10, 0, 10, 10), new Box(30, 5, 20, 10), new Box(100, 9, 10, 10) };
            var left = SnapEngine.Align(boxes, SnapEngine.Alignment.Left);
            Assert.Equal(new[] { (0, 0), (-20, 0), (-90, 0) }, left);

            // Span 10..110 holds 40 px of boxes, so gaps are 30 px.
            var spread = SnapEngine.Distribute(boxes, horizontal: true);
            Assert.Equal(new[] { (0, 0), (20, 0), (0, 0) }, spread);
        }
    }
}
