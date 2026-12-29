using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SkiaSharp;
using ThemeEditor.Models;

namespace ThemeEditor.Rendering
{
    /// <summary>Output of rendering one widget, in screen orientation.</summary>
    public sealed class WidgetRender : IDisposable
    {
        public SKBitmap? Bitmap { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }

        /// <summary>False when the widget's <c>visible</c> property evaluates to 0.</summary>
        public bool Visible { get; init; } = true;

        /// <summary>True when lcd4linux centers the widget horizontally (<c>center 1</c>).</summary>
        public bool Center { get; init; }

        /// <summary>False for classes the preview can't draw; the editor shows a placeholder.</summary>
        public bool Supported { get; init; } = true;

        /// <summary>Problems worth showing to the user, such as a missing font file.</summary>
        public string? Warning { get; init; }

        /// <summary>Size of the text itself, for a Truetype widget. Text larger than the widget is cut off.</summary>
        public (int Width, int Height)? TextSize { get; init; }

        public void Dispose() => Bitmap?.Dispose();
    }

    public sealed class RenderContext
    {
        public RenderContext(PreviewEvaluator evaluator, Func<string, string?> resolvePath, int displayCols)
        {
            Evaluator = evaluator;
            ResolvePath = resolvePath;
            DisplayCols = displayCols;
        }

        public PreviewEvaluator Evaluator { get; }
        public Func<string, string?> ResolvePath { get; }
        public int DisplayCols { get; }
        public double SampleLevel => Evaluator.SampleLevel;
    }

    /// <summary>
    /// Draws widgets the way lcd4linux does. Each method follows the matching
    /// widget_*_render() in the C sources, including GD quirks, so the preview
    /// matches the device pixel for pixel where it can.
    /// </summary>
    public static class WidgetRenderer
    {
        private static readonly Dictionary<string, SKTypeface> Typefaces = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, (DateTime Stamp, SKBitmap Bitmap)> Images = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>GD renders FreeType text at 96 dpi; sizes in the config are points.</summary>
        private const float PointsToPixels = 96f / 72f;

        public static WidgetRender Render(ConfigSection widget, RenderContext ctx)
        {
            var props = new Props(widget, ctx);
            var cls = props.Str("class").ToLowerInvariant();
            try
            {
                return cls switch
                {
                    "truetype" => RenderTruetype(props, ctx),
                    "image" => RenderImage(props, ctx),
                    "graphicbar" => RenderGraphicBar(props, ctx),
                    "gauge" => RenderGauge(props),
                    "sparkline" => RenderSparkline(props, ctx),
                    _ => Placeholder(props, cls),
                };
            }
            catch (Exception ex)
            {
                return new WidgetRender { Width = 40, Height = 16, Supported = false, Warning = ex.Message };
            }
        }

        // ------------------------------------------------------------------
        // Truetype (widget_ttf.c)
        // ------------------------------------------------------------------

        private static WidgetRender RenderTruetype(Props p, RenderContext ctx)
        {
            string text = p.Has("expression") ? p.Str("expression") : "Samsung";
            string fontName = p.Str("font");
            double size = p.Num("size", 0);
            int boxW = (int)p.Num("width", 0);
            int boxH = (int)p.Num("height", 0);
            string align = p.Has("align") ? p.Str("align") : "C";
            string? warning = null;

            var fontPath = ctx.ResolvePath(fontName);
            SKTypeface typeface;
            if (fontPath == null)
            {
                warning = string.IsNullOrEmpty(fontName) ? "No font set" : $"Font not found: {fontName}";
                typeface = SKTypeface.Default;
            }
            else
            {
                typeface = LoadTypeface(fontPath);
            }

            using var font = new SKPaint { Typeface = typeface, IsAntialias = true, SubpixelText = true, LcdRenderText = false };
            Rect brect, mrect;

            int x, y;
            if (boxW > 0 && boxH > 0 && size == 0)
            {
                // Auto size: shrink until text and line height fit the box.
                size = boxH;
                do
                {
                    size--;
                    mrect = Measure(font, size, "[Äp}§|");
                    brect = Measure(font, size, text);
                }
                while (size > 1 && (brect.Right - brect.Left > boxW || mrect.Bottom - mrect.Top > boxH));
                x = boxW;
                y = boxH;
            }
            else
            {
                mrect = Measure(font, size, "[Äp}§|");
                brect = Measure(font, size, text);
                if (boxW > 0 && boxH > 0)
                {
                    x = boxW;
                    y = boxH;
                }
                else
                {
                    x = brect.Right - brect.Left;
                    y = mrect.Bottom - mrect.Top;
                }
            }

            x = Math.Max(1, x);
            y = Math.Max(1, y);
            var bmp = NewBitmap(x, y);
            using var canvas = new SKCanvas(bmp);
            canvas.Clear(SKColors.Transparent);

            int textX;
            if (boxW > 0 && boxH > 0)
            {
                textX = char.ToUpperInvariant(align.FirstOrDefault('C')) switch
                {
                    'R' => boxW - brect.Right - brect.Left,
                    'L' => brect.Left,
                    _ => (boxW - brect.Right - brect.Left) / 2 - brect.Left,
                };
            }
            else
            {
                textX = brect.Left;
            }
            int textY = (boxH - mrect.Bottom - mrect.Top) / 2;

            if (p.Has("background"))
            {
                var bg = GdColor(p.Str("background"));
                // GD returns the packed color as the color index, so pure
                // opaque black (index 0) is treated as "no background".
                if (bg.Index != 0)
                    FillInclusive(canvas, 1, 1, boxW - 1, boxH - 1, bg.Color, SKBlendMode.SrcOver);
            }

            var border = GdColor(p.Has("debugborder") ? p.Str("debugborder") : "000000");
            if (border.Index != 0)
                StrokeInclusive(canvas, 1, 1, boxW - 1, boxH - 1, border.Color);

            font.TextSize = (float)(size * PointsToPixels);
            font.Color = GdColor(p.Str("fcolor", "ff0000")).Color;
            canvas.DrawText(text, textX, textY, font);

            if (p.Bool("inverted")) Invert(bmp);
            return new WidgetRender
            {
                Bitmap = bmp, Width = x, Height = y,
                Visible = p.Bool("visible", true), Center = p.Bool("center"), Warning = warning,
                TextSize = (brect.Right - brect.Left, brect.Bottom - brect.Top),
            };
        }

        private readonly record struct Rect(int Left, int Top, int Right, int Bottom);

        /// <summary>Bounding box like gdImageStringFT's brect, relative to the baseline origin.</summary>
        private static Rect Measure(SKPaint font, double size, string text)
        {
            font.TextSize = (float)(Math.Max(size, 0) * PointsToPixels);
            if (text.Length == 0) return new Rect(0, 0, 0, 0);
            var b = new SKRect();
            font.MeasureText(text, ref b);
            return new Rect((int)Math.Floor(b.Left), (int)Math.Floor(b.Top), (int)Math.Ceiling(b.Right), (int)Math.Ceiling(b.Bottom));
        }

        private static SKTypeface LoadTypeface(string path)
        {
            lock (Typefaces)
            {
                if (!Typefaces.TryGetValue(path, out var tf))
                {
                    tf = SKTypeface.FromFile(path) ?? SKTypeface.Default;
                    Typefaces[path] = tf;
                }
                return tf;
            }
        }

        // ------------------------------------------------------------------
        // Image (widget_image.c)
        // ------------------------------------------------------------------

        private static WidgetRender RenderImage(Props p, RenderContext ctx)
        {
            var file = p.Str("file");
            var path = ctx.ResolvePath(file);
            var source = path == null ? null : LoadImage(path);
            if (source == null)
            {
                return new WidgetRender
                {
                    Width = Math.Max(16, (int)p.Num("width", 64)),
                    Height = Math.Max(16, (int)p.Num("height", 64)),
                    Supported = false,
                    Warning = string.IsNullOrEmpty(file) ? "No image file set" : $"Image not found: {file}",
                };
            }

            int w = source.Width, h = source.Height;
            int targetW = (int)p.Num("width", 0);
            int targetH = (int)p.Num("height", 0);
            int scale = (int)p.Num("scale", 100);

            if ((targetW > 0 || targetH > 0) && scale == 100)
            {
                float wf = (float)targetW / w;
                float hf = (float)targetH / h;
                if (wf == 0) wf = hf + 1;
                if (hf == 0) hf = wf + 1;
                if (wf > hf) { w = (int)(hf * w); h = targetH; }
                else { h = (int)(wf * h); w = targetW; }
            }
            if (scale != 100 && scale > 1)
            {
                w = w * scale / 100;
                h = h * scale / 100;
            }

            w = Math.Max(1, w);
            h = Math.Max(1, h);
            var bmp = NewBitmap(w, h);
            using (var canvas = new SKCanvas(bmp))
            {
                canvas.Clear(SKColors.Transparent);
                using var img = SKImage.FromBitmap(source);
                // gdImageCopyResized is nearest neighbour.
                using var nearest = new SKPaint { FilterQuality = SKFilterQuality.None };
                canvas.DrawImage(img, new SKRect(0, 0, w, h), nearest);
            }
            if (p.Bool("inverted")) Invert(bmp);
            return new WidgetRender { Bitmap = bmp, Width = w, Height = h, Visible = p.Bool("visible", true), Center = p.Bool("center") };
        }

        private static SKBitmap? LoadImage(string path)
        {
            var stamp = File.GetLastWriteTimeUtc(path);
            lock (Images)
            {
                if (Images.TryGetValue(path, out var cached) && cached.Stamp == stamp) return cached.Bitmap;
            }
            var bmp = SKBitmap.Decode(path);
            if (bmp == null) return null;
            if (bmp.ColorType != SKColorType.Rgba8888 || bmp.AlphaType != SKAlphaType.Premul)
            {
                var converted = NewBitmap(bmp.Width, bmp.Height);
                using (var c = new SKCanvas(converted)) { c.Clear(SKColors.Transparent); c.DrawBitmap(bmp, 0, 0); }
                bmp.Dispose();
                bmp = converted;
            }
            // The bitmap this replaces isn't disposed: another thread may be drawing it.
            lock (Images) Images[path] = (stamp, bmp);
            return bmp;
        }

        // ------------------------------------------------------------------
        // GraphicBar (widget_graphicbar.c)
        // GD x runs down the screen and GD y runs across, so the bitmap is
        // drawn in GD coordinates and transposed at the end.
        // ------------------------------------------------------------------

        private static WidgetRender RenderGraphicBar(Props p, RenderContext ctx)
        {
            int length = (int)p.Num("length", 0);
            int width = (int)p.Num("width", 0);
            if (length <= 0 || width <= 0)
                return new WidgetRender { Width = Math.Max(length, 20), Height = Math.Max(width, 8), Supported = false, Warning = "GraphicBar needs width and length" };

            char dir = char.ToUpperInvariant(p.Str("direction", "E").FirstOrDefault('E'));
            bool horizontal = dir is 'E' or 'W' || !"NS".Contains(dir);
            int xsize = horizontal ? width : length;
            int ysize = horizontal ? length : width;

            var (dval, dmin, dmax) = BarRange(p, ctx);

            double dlow = p.Has("valuelow") ? p.Num("valuelow", 0) : dval;
            double dhigh = p.Has("valuehigh") ? p.Num("valuehigh", 0) : dval;
            if (dmin == dmax) dmax += 1;

            int barend = (int)(length * ((dval - dmin) / (dmax - dmin)));
            int barstart = (int)(length * ((0 - dmin) / (dmax - dmin)));
            if (barend < 0) barend = 0;
            if (barstart < 0) barstart = 0;
            if (barstart > barend) (barstart, barend) = (barend, barstart);

            int xs, ys, xe, ye;
            switch (dir)
            {
                case 'N': xs = xsize - barend; ys = 0; xe = xsize - barstart; ye = ysize - 1; break;
                case 'S': xs = barstart; ys = 0; xe = barend; ye = ysize - 1; break;
                case 'W': xs = 0; ys = ysize - barend; xe = xsize - 1; ye = ysize - barstart; break;
                default: xs = 0; ys = barstart; xe = xsize - 1; ye = barend; break;
            }
            xe = Math.Min(xe, xsize - 1); ye = Math.Min(ye, ysize - 1);
            xs = Math.Min(xs, xsize - 1); ys = Math.Min(ys, ysize - 1);

            var gd = NewBitmap(xsize, ysize);
            using (var canvas = new SKCanvas(gd))
            {
                // gdImageFill disables blending while it floods the image.
                canvas.Clear(GdColor(p.Str("background", "404040")).Color);

                string barColor = dval < dlow ? p.Str("colorlow") : dval > dhigh ? p.Str("colorhigh") : p.Str("color", "00ff00");
                var color = GdColor(barColor).Color;
                bool hollow = char.ToUpperInvariant(p.Str("style", "0").FirstOrDefault('0')) == 'H';
                if (hollow) StrokeInclusive(canvas, xs, ys, xe, ye, color);
                else FillInclusive(canvas, xs, ys, xe, ye, color, SKBlendMode.SrcOver);
            }

            var bmp = Transpose(gd);
            gd.Dispose();
            if (p.Bool("inverted")) Invert(bmp);
            return new WidgetRender { Bitmap = bmp, Width = bmp.Width, Height = bmp.Height, Visible = p.Bool("visible", true) };
        }

        /// <summary>
        /// Value and range for bars. A live reading previews as the sample
        /// level placed inside the min..max range. Without an explicit max the
        /// C code auto-scales, which for a constant fills the bar.
        /// </summary>
        private static (double Value, double Min, double Max) BarRange(Props p, RenderContext ctx)
        {
            var value = p.Eval("expression");
            bool hasMin = p.Has("min"), hasMax = p.Has("max");
            double fraction = ctx.SampleLevel / 100.0;

            if (value.IsSample)
            {
                double min = hasMin ? p.Num("min", 0) : 0;
                double max = hasMax ? p.Num("max", 100) : (hasMin ? min + 100 : 100);
                return (min + fraction * (max - min), min, max);
            }

            double dval = value.AsNumber();
            double dmin = hasMin ? p.Num("min", 0) : Math.Min(0, dval);
            double dmax = hasMax ? p.Num("max", 0) : Math.Max(0, dval);
            return (dval, dmin, dmax);
        }

        // ------------------------------------------------------------------
        // Gauge (widget_gauge.c)
        // ------------------------------------------------------------------

        private static WidgetRender RenderGauge(Props p)
        {
            int xsize = (int)p.Num("width", 0);
            int ysize = (int)p.Num("height", 0);
            if (xsize <= 0 || ysize <= 0)
                return new WidgetRender { Width = Math.Max(xsize, 32), Height = Math.Max(ysize, 32), Supported = false, Warning = "Gauge needs width and height" };

            double dmin = p.Has("min") ? p.Num("min", 0) : 0.0;
            double dmax = p.Has("max") ? p.Num("max", 100) : 100.0;
            if (dmin == dmax) dmax += 1;

            var value = p.Eval("expression");
            double dval = value.IsSample ? dmin + p.SampleLevel / 100.0 * (dmax - dmin) : value.AsNumber();
            double scaled = Math.Clamp((dval - dmin) / (dmax - dmin), 0, 1);

            int start = (int)p.Num("start", 135);
            int sweep = (int)p.Num("sweep", 270);
            int thickness = (int)p.Num("thickness", 0);

            var gd = NewBitmap(xsize, ysize);
            using (var canvas = new SKCanvas(gd))
            {
                canvas.Clear(SKColors.Transparent);

                int cx = xsize / 2, cy = ysize / 2;
                int diameter = Math.Min(xsize, ysize);

                var bg = GdColor(p.Str("background", "333333")).Color;
                var fg = GdColor(p.Str("color", "00ff00")).Color;
                if (p.Has("valuehigh") && p.Has("colorhigh") && dval > p.Num("valuehigh", 0))
                    fg = GdColor(p.Str("colorhigh")).Color;
                else if (p.Has("valuelow") && p.Has("colorlow") && dval < p.Num("valuelow", 0))
                    fg = GdColor(p.Str("colorlow")).Color;

                bool ccw = p.Str("direction", "CW").Equals("CCW", StringComparison.OrdinalIgnoreCase);
                int valueDegrees = (int)(scaled * sweep + 0.5);
                int fullStart, fullEnd, valStart, valEnd;
                if (ccw)
                {
                    fullStart = start - sweep; fullEnd = start;
                    valStart = start - valueDegrees; valEnd = start;
                }
                else
                {
                    fullStart = start; fullEnd = start + sweep;
                    valStart = start; valEnd = start + valueDegrees;
                }

                bool reverse = p.Bool("reverse");
                // Blending is off in the C code, so every draw replaces pixels.
                FilledArc(canvas, cx, cy, diameter - 1, fullStart, fullEnd, reverse ? fg : bg);
                if (valEnd > valStart)
                    FilledArc(canvas, cx, cy, diameter - 1, valStart, valEnd, reverse ? bg : fg);

                if (thickness > 0)
                {
                    int inner = diameter - 2 * thickness;
                    if (inner > 0)
                    {
                        using var punch = new SKPaint { Color = SKColors.Transparent, BlendMode = SKBlendMode.Src, IsAntialias = false };
                        canvas.DrawOval(cx + 0.5f, cy + 0.5f, inner / 2f, inner / 2f, punch);
                    }
                }
            }

            var bmp = Transpose(gd);
            gd.Dispose();
            if (p.Bool("inverted")) Invert(bmp);
            return new WidgetRender { Bitmap = bmp, Width = bmp.Width, Height = bmp.Height, Visible = p.Bool("visible", true) };
        }

        /// <summary>gdImageFilledArc with gdArc style, including its angle normalisation.</summary>
        private static void FilledArc(SKCanvas canvas, int cx, int cy, int w, int s, int e, SKColor color)
        {
            if (s % 360 == e % 360)
            {
                s = 0; e = 360;
            }
            else
            {
                if (s > 360) s %= 360;
                if (e > 360) e %= 360;
                while (s < 0) s += 360;
                while (e < s) e += 360;
                if (s == e) { s = 0; e = 360; }
            }

            using var paint = new SKPaint { Color = color, BlendMode = SKBlendMode.Src, IsAntialias = false, Style = SKPaintStyle.Fill };
            float r = w / 2f;
            var oval = new SKRect(cx + 0.5f - r, cy + 0.5f - r, cx + 0.5f + r, cy + 0.5f + r);
            if (e - s >= 360)
                canvas.DrawOval(oval, paint);
            else
                canvas.DrawArc(oval, s, e - s, true, paint);
        }

        // ------------------------------------------------------------------
        // Sparkline (widget_sparkline.c)
        // ------------------------------------------------------------------

        private static WidgetRender RenderSparkline(Props p, RenderContext ctx)
        {
            int xsize = (int)p.Num("width", 0);
            int ysize = (int)p.Num("length", 0);
            if (xsize <= 0 || ysize <= 0)
                return new WidgetRender { Width = Math.Max(ysize, 32), Height = Math.Max(xsize, 16), Supported = false, Warning = "Sparkline needs width and length" };

            int samples = p.Has("samples") ? (int)(p.Num("samples", ysize) + 0.5) : ysize;
            if (samples < 2) samples = ysize;
            samples = Math.Clamp(samples, 2, 4096);

            var value = p.Eval("expression");
            bool hasMin = p.Has("min"), hasMax = p.Has("max");
            double min = hasMin ? p.Num("min", 0) : 0;
            double max = hasMax ? p.Num("max", 100) : 100;

            var history = new double[samples];
            for (int i = 0; i < samples; i++)
            {
                double level;
                if (value.IsSample)
                {
                    // A calm, repeatable trace around the sample level.
                    double t = (double)i / (samples - 1) * 2 * Math.PI;
                    double wave = Math.Sin(1.3 * t) + 0.45 * Math.Sin(3.1 * t + 1) + 0.15 * Math.Sin(8.7 * t + 2);
                    level = Math.Clamp(ctx.SampleLevel + 12 * wave / 1.6, 0, 100);
                    history[i] = min + level / 100.0 * (max - min);
                }
                else
                {
                    history[i] = value.AsNumber();
                }
            }

            // Without explicit limits the widget auto-scales to the history.
            double dmin = hasMin ? min : history.Min();
            double dmax = hasMax ? max : history.Max();
            if (dmin == dmax) dmax += 1;

            int blur = Math.Clamp((int)(p.Num("valueblur", 0) + 0.5), 0, 16);
            for (int pass = 0; pass < blur; pass++)
            {
                var copy = (double[])history.Clone();
                for (int i = 0; i < samples; i++)
                    history[i] = (copy[Math.Max(0, i - 1)] + copy[i] + copy[Math.Min(samples - 1, i + 1)]) / 3.0;
            }

            var pts = new SKPoint[samples];
            for (int i = 0; i < samples; i++)
            {
                float gy = (float)(i * (double)(ysize - 1) / (samples - 1));
                double scaled = Math.Clamp((history[i] - dmin) / (dmax - dmin), 0, 1);
                float gx = (float)((1.0 - scaled) * (xsize - 1));
                pts[i] = new SKPoint(gx, gy);
            }

            bool smooth = (int)(p.Num("smooth", 0) + 0.5) != 0;
            int steps = Math.Clamp((int)(p.Num("smoothsteps", 24) + 0.5), 2, 64);
            var poly = smooth ? CatmullRom(pts, steps) : pts;

            var gd = NewBitmap(xsize, ysize);
            using (var canvas = new SKCanvas(gd))
            {
                canvas.Clear(GdColor(p.Str("background", "000000")).Color);

                var lineColor = GdColor(p.Str("color", "00ff00")).Color;
                if ((int)(p.Num("fillunder", 0) + 0.5) != 0)
                    FillUnder(gd, poly, xsize, ysize, lineColor, Math.Clamp((int)(p.Num("fillalpha", 44) + 0.5), 0, 127));

                int thickness = Math.Clamp((int)(p.Num("thickness", 1) + 0.5), 1, 32);
                var stroke = p.Str("stroke", "solid").ToLowerInvariant();
                if (stroke.Length == 0 && p.Raw("stroke") is { } rawStroke) stroke = rawStroke.Trim('\'', '"').ToLowerInvariant();

                using var paint = new SKPaint
                {
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = thickness,
                    IsAntialias = false,
                    StrokeCap = SKStrokeCap.Round,
                    StrokeJoin = SKStrokeJoin.Round,
                };
                if (stroke is "dashed" or "dash")
                    paint.PathEffect = SKPathEffect.CreateDash(new[] { 6f, 4f }, 0);
                else if (stroke is "dotted" or "dot")
                    paint.PathEffect = SKPathEffect.CreateDash(new[] { 1f, 3f }, 0);

                bool hasLow = p.Has("valuelow") && p.Has("colorlow");
                bool hasHigh = p.Has("valuehigh") && p.Has("colorhigh");
                double vlow = p.Num("valuelow", 0), vhigh = p.Num("valuehigh", 0);
                var lowColor = hasLow ? GdColor(p.Str("colorlow")).Color : lineColor;
                var highColor = hasHigh ? GdColor(p.Str("colorhigh")).Color : lineColor;

                int perSegment = smooth ? steps : 1;
                for (int seg = 0; seg < samples - 1; seg++)
                {
                    double mid = (history[seg] + history[seg + 1]) / 2;
                    paint.Color = hasHigh && mid > vhigh ? highColor : hasLow && mid < vlow ? lowColor : lineColor;
                    using var path = new SKPath();
                    int from = seg * perSegment;
                    path.MoveTo(poly[from].X + 0.5f, poly[from].Y + 0.5f);
                    for (int j = from + 1; j <= from + perSegment && j < poly.Length; j++)
                        path.LineTo(poly[j].X + 0.5f, poly[j].Y + 0.5f);
                    canvas.DrawPath(path, paint);
                }
            }

            var bmp = Transpose(gd);
            gd.Dispose();
            if (p.Bool("inverted")) Invert(bmp);
            return new WidgetRender { Bitmap = bmp, Width = bmp.Width, Height = bmp.Height, Visible = p.Bool("visible", true) };
        }

        /// <summary>Catmull-Rom curve through the points; segment k occupies indices [k*steps, (k+1)*steps].</summary>
        private static SKPoint[] CatmullRom(SKPoint[] ctrl, int steps)
        {
            var packed = new SKPoint[(ctrl.Length - 1) * steps + 1];
            int idx = 0;
            for (int seg = 0; seg < ctrl.Length - 1; seg++)
            {
                var p0 = ctrl[Math.Max(seg - 1, 0)];
                var p1 = ctrl[seg];
                var p2 = ctrl[seg + 1];
                var p3 = ctrl[Math.Min(seg + 2, ctrl.Length - 1)];
                for (int j = seg == 0 ? 0 : 1; j <= steps; j++)
                {
                    float t = (float)j / steps, t2 = t * t, t3 = t2 * t;
                    packed[idx++] = new SKPoint(
                        0.5f * (2 * p1.X + (-p0.X + p2.X) * t + (2 * p0.X - 5 * p1.X + 4 * p2.X - p3.X) * t2 + (-p0.X + 3 * p1.X - 3 * p2.X + p3.X) * t3),
                        0.5f * (2 * p1.Y + (-p0.Y + p2.Y) * t + (2 * p0.Y - 5 * p1.Y + 4 * p2.Y - p3.Y) * t2 + (-p0.Y + 3 * p1.Y - 3 * p2.Y + p3.Y) * t3));
                }
            }
            return packed;
        }

        /// <summary>Gradient under the curve: <paramref name="alphaCurve"/> GD alpha at the line, fading to transparent at the far edge.</summary>
        private static void FillUnder(SKBitmap gd, SKPoint[] pts, int xsize, int ysize, SKColor color, int alphaCurve)
        {
            int xlast = xsize - 1;
            using var canvas = new SKCanvas(gd);
            using var paint = new SKPaint { IsAntialias = false, BlendMode = SKBlendMode.SrcOver };
            for (int iy = 0; iy < ysize; iy++)
            {
                double xc = CurveXAt(pts, iy + 0.5);
                if (xc < 0 || xc > xlast) continue;
                double span = Math.Max(1.0, xlast - xc);
                for (int ix = (int)Math.Floor(xc); ix <= xlast; ix++)
                {
                    if (ix < 0) continue;
                    double frac = Math.Clamp((ix - xc) / span, 0, 1);
                    int a = Math.Min(127, alphaCurve + (int)((127 - alphaCurve) * frac + 0.5));
                    paint.Color = color.WithAlpha(LcdColor.GdAlphaToByte(a));
                    canvas.DrawPoint(ix, iy, paint);
                }
            }
        }

        private static double CurveXAt(SKPoint[] pts, double y)
        {
            double best = -1;
            for (int i = 0; i < pts.Length - 1; i++)
            {
                var a = pts[i];
                var b = pts[i + 1];
                double lo = Math.Min(a.Y, b.Y), hi = Math.Max(a.Y, b.Y);
                if (y < lo || y > hi) continue;
                double x = hi - lo < 1e-9 ? Math.Min(a.X, b.X) : a.X + (b.X - a.X) * (y - a.Y) / (b.Y - a.Y);
                if (best < 0 || x < best) best = x;
            }
            if (best < 0 && pts.Length > 0)
                best = y < pts[0].Y ? pts[0].X : pts[^1].X;
            return best;
        }

        // ------------------------------------------------------------------
        // Classes without a pixel preview (text, bar, icon, ...)
        // ------------------------------------------------------------------

        private static WidgetRender Placeholder(Props p, string cls)
        {
            // Character based widgets use the 6x8 default font on graphic displays.
            int chars = (int)p.Num(cls == "bar" ? "length" : "width", 10);
            return new WidgetRender
            {
                Width = Math.Max(6, chars * 6),
                Height = 8,
                Supported = false,
                Visible = p.Bool("visible", true),
                Warning = string.IsNullOrEmpty(cls) ? "Widget has no class" : $"No preview for class '{cls}'",
            };
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        private readonly record struct GdColorValue(SKColor Color, long Index);

        /// <summary>A widget color plus the value GD would use as its color index.</summary>
        private static GdColorValue GdColor(string value)
        {
            var c = LcdColor.ParseWidgetColor(value);
            var clean = value.Trim().Trim('\'', '"');
            int gdAlpha = clean.Length == 8 && ulong.TryParse(clean, System.Globalization.NumberStyles.HexNumber, null, out var l)
                ? (int)(l & 0xff) / 2
                : 0;
            long index = ((long)gdAlpha << 24) | ((long)c.Red << 16) | ((long)c.Green << 8) | c.Blue;
            return new GdColorValue(c, index);
        }

        private static SKBitmap NewBitmap(int w, int h) =>
            new(new SKImageInfo(Math.Max(1, w), Math.Max(1, h), SKColorType.Rgba8888, SKAlphaType.Premul));

        /// <summary>Filled rectangle with inclusive corners, like gdImageFilledRectangle.</summary>
        private static void FillInclusive(SKCanvas canvas, int x1, int y1, int x2, int y2, SKColor color, SKBlendMode mode)
        {
            if (x2 < x1) (x1, x2) = (x2, x1);
            if (y2 < y1) (y1, y2) = (y2, y1);
            using var paint = new SKPaint { Color = color, BlendMode = mode, IsAntialias = false };
            canvas.DrawRect(new SKRect(x1, y1, x2 + 1, y2 + 1), paint);
        }

        /// <summary>One pixel outline with inclusive corners, like gdImageRectangle.</summary>
        private static void StrokeInclusive(SKCanvas canvas, int x1, int y1, int x2, int y2, SKColor color)
        {
            if (x2 < x1) (x1, x2) = (x2, x1);
            if (y2 < y1) (y1, y2) = (y2, y1);
            using var paint = new SKPaint { Color = color, IsAntialias = false, Style = SKPaintStyle.Stroke, StrokeWidth = 1 };
            canvas.DrawRect(new SKRect(x1 + 0.5f, y1 + 0.5f, x2 + 0.5f, y2 + 0.5f), paint);
        }

        /// <summary>Swaps rows and columns: GD x becomes the screen row.</summary>
        internal static SKBitmap Transpose(SKBitmap src)
        {
            var dst = NewBitmap(src.Height, src.Width);
            var si = MemoryMarshal.Cast<byte, uint>(src.GetPixelSpan());
            int sw = src.Width, sh = src.Height;
            var di = new int[sw * sh];
            for (int y = 0; y < sh; y++)
                for (int x = 0; x < sw; x++)
                    di[x * sh + y] = (int)si[y * sw + x];
            Marshal.Copy(di, 0, dst.GetPixels(), di.Length);
            return dst;
        }

        private static void Invert(SKBitmap bmp)
        {
            for (int y = 0; y < bmp.Height; y++)
                for (int x = 0; x < bmp.Width; x++)
                {
                    var c = bmp.GetPixel(x, y);
                    bmp.SetPixel(x, y, new SKColor((byte)(255 - c.Red), (byte)(255 - c.Green), (byte)(255 - c.Blue), c.Alpha));
                }
        }

        /// <summary>Evaluated widget properties.</summary>
        private sealed class Props
        {
            private readonly ConfigSection _section;
            private readonly RenderContext _ctx;

            public Props(ConfigSection section, RenderContext ctx) { _section = section; _ctx = ctx; }

            public double SampleLevel => _ctx.SampleLevel;
            public string? Raw(string key) => _section.Find(key)?.Value;
            public bool Has(string key) => !string.IsNullOrWhiteSpace(Raw(key));
            public PreviewValue Eval(string key) => _ctx.Evaluator.Evaluate(Raw(key));
            public string Str(string key, string fallback = "") => Has(key) ? Eval(key).AsString() : fallback;
            public double Num(string key, double fallback) => Has(key) ? Eval(key).AsNumber() : fallback;
            public bool Bool(string key, bool fallback = false) => Has(key) ? Eval(key).AsNumber() != 0 : fallback;
        }
    }
}
