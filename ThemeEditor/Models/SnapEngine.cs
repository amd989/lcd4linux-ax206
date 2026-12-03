using System;
using System.Collections.Generic;
using System.Linq;

namespace ThemeEditor.Models
{
    /// <summary>Axis aligned box in display pixels.</summary>
    public readonly record struct Box(int Left, int Top, int Width, int Height)
    {
        public int Right => Left + Width;
        public int Bottom => Top + Height;
        public double CenterX => Left + Width / 2.0;
        public double CenterY => Top + Height / 2.0;

        public Box Offset(int dx, int dy) => this with { Left = Left + dx, Top = Top + dy };

        public static Box Union(IEnumerable<Box> boxes)
        {
            var list = boxes.ToList();
            if (list.Count == 0) return default;
            int l = list.Min(b => b.Left), t = list.Min(b => b.Top);
            return new Box(l, t, list.Max(b => b.Right) - l, list.Max(b => b.Bottom) - t);
        }
    }

    /// <summary>A guide line to draw while snapping. Vertical guides sit at X = Position.</summary>
    public readonly record struct SnapGuide(bool Vertical, double Position, double From, double To);

    /// <summary>
    /// Snaps edges and centers of a moving or resizing box to the edges and
    /// centers of other widgets and of the display.
    /// </summary>
    public static class SnapEngine
    {
        public static (int Dx, int Dy, List<SnapGuide> Guides) SnapMove(
            Box moving, IReadOnlyCollection<Box> targets, int displayWidth, int displayHeight, double threshold)
        {
            var guides = new List<SnapGuide>();
            var xs = new[] { (double)moving.Left, moving.CenterX, moving.Right };
            var ys = new[] { (double)moving.Top, moving.CenterY, moving.Bottom };

            var (dx, xGuide) = Best(xs, VerticalLines(targets, displayWidth, displayHeight), threshold);
            var (dy, yGuide) = Best(ys, HorizontalLines(targets, displayWidth, displayHeight), threshold);
            int ix = (int)Math.Round(dx), iy = (int)Math.Round(dy);

            var snapped = moving.Offset(ix, iy);
            if (xGuide is { } gx) guides.Add(Stretch(gx, snapped, vertical: true));
            if (yGuide is { } gy) guides.Add(Stretch(gy, snapped, vertical: false));
            return (ix, iy, guides);
        }

        /// <summary>Snaps the right and/or bottom edge of a box being resized.</summary>
        public static (int Width, int Height, List<SnapGuide> Guides) SnapResize(
            Box resizing, bool snapRight, bool snapBottom, IReadOnlyCollection<Box> targets,
            int displayWidth, int displayHeight, double threshold)
        {
            var guides = new List<SnapGuide>();
            int width = resizing.Width, height = resizing.Height;

            if (snapRight)
            {
                var (d, g) = Best(new[] { (double)resizing.Right }, VerticalLines(targets, displayWidth, displayHeight), threshold);
                width += (int)Math.Round(d);
                if (g is { } gv) guides.Add(Stretch(gv, resizing with { Width = width }, vertical: true));
            }
            if (snapBottom)
            {
                var (d, g) = Best(new[] { (double)resizing.Bottom }, HorizontalLines(targets, displayWidth, displayHeight), threshold);
                height += (int)Math.Round(d);
                if (g is { } gh) guides.Add(Stretch(gh, resizing with { Height = height }, vertical: false));
            }
            return (Math.Max(1, width), Math.Max(1, height), guides);
        }

        private readonly record struct Line(double Position, double From, double To);

        private static IEnumerable<Line> VerticalLines(IEnumerable<Box> targets, int w, int h)
        {
            yield return new Line(0, 0, h);
            yield return new Line(w / 2.0, 0, h);
            yield return new Line(w, 0, h);
            foreach (var b in targets)
            {
                yield return new Line(b.Left, b.Top, b.Bottom);
                yield return new Line(b.CenterX, b.Top, b.Bottom);
                yield return new Line(b.Right, b.Top, b.Bottom);
            }
        }

        private static IEnumerable<Line> HorizontalLines(IEnumerable<Box> targets, int w, int h)
        {
            yield return new Line(0, 0, w);
            yield return new Line(h / 2.0, 0, w);
            yield return new Line(h, 0, w);
            foreach (var b in targets)
            {
                yield return new Line(b.Top, b.Left, b.Right);
                yield return new Line(b.CenterY, b.Left, b.Right);
                yield return new Line(b.Bottom, b.Left, b.Right);
            }
        }

        /// <summary>Smallest offset that puts one of <paramref name="own"/> on a target line.</summary>
        private static (double Delta, Line? Line) Best(double[] own, IEnumerable<Line> lines, double threshold)
        {
            double best = double.MaxValue;
            Line? bestLine = null;
            foreach (var line in lines)
                foreach (var p in own)
                {
                    double d = line.Position - p;
                    if (Math.Abs(d) <= threshold && Math.Abs(d) < Math.Abs(best))
                    {
                        best = d;
                        bestLine = line;
                    }
                }
            return bestLine == null ? (0, null) : (best, bestLine);
        }

        private static SnapGuide Stretch(Line line, Box box, bool vertical) => vertical
            ? new SnapGuide(true, line.Position, Math.Min(line.From, box.Top), Math.Max(line.To, box.Bottom))
            : new SnapGuide(false, line.Position, Math.Min(line.From, box.Left), Math.Max(line.To, box.Right));

        // ------------------------------------------------------------------
        // Align and distribute
        // ------------------------------------------------------------------

        public enum Alignment { Left, CenterX, Right, Top, CenterY, Bottom }

        /// <summary>Offsets (dx, dy) that align every box to the selection's bounds.</summary>
        public static List<(int Dx, int Dy)> Align(IReadOnlyList<Box> boxes, Alignment alignment)
        {
            var all = Box.Union(boxes);
            return boxes.Select(b => alignment switch
            {
                Alignment.Left => (all.Left - b.Left, 0),
                Alignment.Right => (all.Right - b.Right, 0),
                Alignment.CenterX => ((int)Math.Round(all.CenterX - b.CenterX), 0),
                Alignment.Top => (0, all.Top - b.Top),
                Alignment.Bottom => (0, all.Bottom - b.Bottom),
                _ => (0, (int)Math.Round(all.CenterY - b.CenterY)),
            }).ToList();
        }

        /// <summary>Offsets that make the gaps between boxes equal, keeping the outermost two in place.</summary>
        public static List<(int Dx, int Dy)> Distribute(IReadOnlyList<Box> boxes, bool horizontal)
        {
            var result = boxes.Select(_ => (0, 0)).ToList();
            if (boxes.Count < 3) return result;

            var order = Enumerable.Range(0, boxes.Count)
                .OrderBy(i => horizontal ? boxes[i].Left : boxes[i].Top).ToList();
            int start = horizontal ? boxes[order[0]].Left : boxes[order[0]].Top;
            int end = horizontal ? boxes[order[^1]].Right : boxes[order[^1]].Bottom;
            int total = order.Sum(i => horizontal ? boxes[i].Width : boxes[i].Height);
            double gap = (double)(end - start - total) / (boxes.Count - 1);

            double pos = start;
            foreach (var i in order)
            {
                int current = horizontal ? boxes[i].Left : boxes[i].Top;
                int delta = (int)Math.Round(pos) - current;
                result[i] = horizontal ? (delta, 0) : (0, delta);
                pos += (horizontal ? boxes[i].Width : boxes[i].Height) + gap;
            }
            return result;
        }
    }
}
