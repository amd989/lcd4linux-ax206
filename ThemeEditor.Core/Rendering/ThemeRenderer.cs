using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using SkiaSharp;
using ThemeEditor.Models;

namespace ThemeEditor.Rendering
{
    /// <summary>Where one layout entry ended up on screen.</summary>
    public sealed class PlacedWidget
    {
        public required LayoutPlacement Placement { get; init; }
        public ConfigSection? Widget { get; init; }
        public required WidgetRender Render { get; init; }

        /// <summary>0-based screen column (lcd4linux draws at Col - 1, or centered).</summary>
        public int Left { get; init; }

        /// <summary>0-based screen row (lcd4linux draws at Row - 1).</summary>
        public int Top { get; init; }

        /// <summary>Hidden in the editor only; left out of the frame.</summary>
        public bool Hidden { get; init; }
    }

    public sealed class DisplayFrame : IDisposable
    {
        public required SKBitmap Bitmap { get; init; }
        public required IReadOnlyList<PlacedWidget> Widgets { get; init; }

        public void Dispose() => Bitmap.Dispose();
    }

    public readonly record struct DisplayInfo(int Width, int Height, SKColor BaseColor, SKColor BackgroundColor, int Orientation, string Source);

    /// <summary>
    /// Renders a whole theme into one frame, compositing layers like
    /// drv_generic_graphic.c: inside a layer later widgets overwrite earlier
    /// pixels, and layer 0 is drawn on top of layer 1 and so on.
    /// </summary>
    public sealed class ThemeRenderer : IDisposable
    {
        public const int Layers = 5;

        private readonly Dictionary<ConfigSection, (string Key, WidgetRender Render)> _cache = new();

        /// <summary>Frees the cached widget bitmaps. A long-lived renderer can skip this.</summary>
        public void Dispose()
        {
            foreach (var (_, render) in _cache.Values) render.Dispose();
            _cache.Clear();
        }

        public static DisplayInfo ReadDisplayInfo(Theme theme, PreviewEvaluator evaluator)
        {
            var display = theme.Display;
            string Get(string key, string fallback)
            {
                var entry = display?.Find(key);
                return entry == null ? fallback : evaluator.Evaluate(entry.Value).AsString();
            }

            var baseColor = LcdColor.ParseDisplayColor(Get("Basecolor", "ffffff")) ?? SKColors.White;
            var background = LcdColor.ParseDisplayColor(Get("Background", "ffffff00")) ?? new SKColor(255, 255, 255, 0);
            int orientation = (int)PreviewValue.ParseLeadingNumber(Get("Orientation", "0"));

            var size = Regex.Match(Get("Size", ""), @"^\s*(\d+)\s*[xX*]\s*(\d+)");
            if (size.Success)
                return new DisplayInfo(int.Parse(size.Groups[1].Value), int.Parse(size.Groups[2].Value), baseColor, background, orientation, "Size property");

            // Most DPF themes start with a full screen background image at X1.Y1.
            foreach (var p in theme.Placements.Where(p => p.Row == 1 && p.Col == 1))
            {
                var widget = theme.FindWidget(p.WidgetName);
                if (widget == null) continue;
                var cls = evaluator.Evaluate(widget.Find("class")?.Value).AsString();
                if (!cls.Equals("Image", StringComparison.OrdinalIgnoreCase)) continue;
                var path = theme.ResolvePath(evaluator.Evaluate(widget.Find("file")?.Value).AsString());
                if (path == null) continue;
                using var codec = SKCodec.Create(path);
                if (codec != null && codec.Info.Width >= 64 && codec.Info.Height >= 64)
                    return new DisplayInfo(codec.Info.Width, codec.Info.Height, baseColor, background, orientation, "background image");
            }

            // AX206 picture frames are 480x320; Orientation 1 and 3 are portrait.
            bool portrait = orientation is 1 or 3;
            return new DisplayInfo(portrait ? 320 : 480, portrait ? 480 : 320, baseColor, background, orientation, "DPF default");
        }

        public DisplayFrame Render(Theme theme, DisplayInfo display, double sampleLevel, DateTime now, ISet<LayoutPlacement>? hidden = null)
        {
            var evaluator = CreateEvaluator(theme, sampleLevel, now);
            var ctx = new RenderContext(evaluator, theme.ResolvePath, display.Width);
            string variablesKey = VariablesKey(theme);

            var placed = new List<PlacedWidget>();
            var live = new HashSet<ConfigSection>();
            foreach (var placement in theme.Placements)
            {
                var widget = theme.FindWidget(placement.WidgetName);
                WidgetRender render;
                if (widget == null)
                {
                    render = new WidgetRender { Width = 40, Height = 12, Supported = false, Warning = $"Widget '{placement.WidgetName}' is not defined" };
                }
                else
                {
                    live.Add(widget);
                    render = GetOrRender(widget, ctx, variablesKey, sampleLevel, now, display.Width);
                }

                int left = placement.Col - 1;
                if (render.Center)
                    left = render.Width < display.Width ? display.Width / 2 - render.Width / 2 : 0;

                placed.Add(new PlacedWidget
                {
                    Placement = placement,
                    Widget = widget,
                    Render = render,
                    Left = left,
                    Top = placement.Row - 1,
                    Hidden = hidden?.Contains(placement) == true,
                });
            }

            // Drop cached renders for widgets that no longer exist.
            foreach (var stale in _cache.Keys.Where(k => !live.Contains(k)).ToList())
            {
                _cache[stale].Render.Dispose();
                _cache.Remove(stale);
            }

            return new DisplayFrame { Bitmap = Compose(display, placed), Widgets = placed };
        }

        public static PreviewEvaluator CreateEvaluator(Theme theme, double sampleLevel, DateTime now)
        {
            var variables = theme.Variables;
            return new PreviewEvaluator(name => variables?.Find(name)?.Value, sampleLevel, now);
        }

        private WidgetRender GetOrRender(ConfigSection widget, RenderContext ctx, string variablesKey, double sample, DateTime now, int cols)
        {
            var sb = new StringBuilder();
            foreach (var e in widget.Entries) sb.Append(e.Key).Append('\u0001').Append(e.Value).Append('\u0002');
            sb.Append(variablesKey).Append(sample).Append('|').Append(cols);
            if (sb.ToString().Contains("strftime", StringComparison.OrdinalIgnoreCase) || sb.ToString().Contains("time(", StringComparison.Ordinal))
                sb.Append('|').Append(now.ToString("yyyyMMddHHmm"));
            var key = sb.ToString();

            if (_cache.TryGetValue(widget, out var cached) && cached.Key == key)
                return cached.Render;

            cached.Render?.Dispose();
            var render = WidgetRenderer.Render(widget, ctx);
            _cache[widget] = (key, render);
            return render;
        }

        private static string VariablesKey(Theme theme)
        {
            var v = theme.Variables;
            if (v == null) return string.Empty;
            var sb = new StringBuilder();
            foreach (var e in v.Entries) sb.Append(e.Key).Append('=').Append(e.Value).Append(';');
            return sb.ToString();
        }

        private static SKBitmap Compose(DisplayInfo display, List<PlacedWidget> placed)
        {
            var info = new SKImageInfo(display.Width, display.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
            var layers = new SKBitmap?[Layers];
            using var copy = new SKPaint { BlendMode = SKBlendMode.Src };

            foreach (var item in placed)
            {
                int layer = item.Placement.Layer;
                if (item.Hidden || layer < 0 || layer >= Layers) continue;
                var r = item.Render;
                if (r.Width <= 0 || r.Height <= 0) continue;

                var target = layers[layer] ??= new SKBitmap(info);
                if (target.Width == 0) continue;
                using var canvas = new SKCanvas(target);
                if (!r.Visible)
                {
                    // Hidden widgets paint the display background color over their area.
                    using var bg = new SKPaint { Color = display.BackgroundColor, BlendMode = SKBlendMode.Src };
                    canvas.DrawRect(new SKRect(item.Left, item.Top, item.Left + r.Width, item.Top + r.Height), bg);
                }
                else if (r.Bitmap != null)
                {
                    canvas.DrawBitmap(r.Bitmap, item.Left, item.Top, copy);
                }
            }

            var frame = new SKBitmap(info);
            using (var canvas = new SKCanvas(frame))
            {
                canvas.Clear(display.BaseColor.WithAlpha(255));
                using var over = new SKPaint { BlendMode = SKBlendMode.SrcOver };
                for (int l = Layers - 1; l >= 0; l--)
                {
                    if (layers[l] == null) continue;
                    canvas.DrawBitmap(layers[l], 0, 0, over);
                    layers[l]!.Dispose();
                }
            }
            return frame;
        }
    }
}
