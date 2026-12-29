using System;
using SkiaSharp;
using ThemeEditor.Models;

namespace ThemeEditor.Rendering
{
    /// <summary>A theme rendered once, for callers that don't keep a renderer around.</summary>
    public sealed class RenderedTheme : IDisposable
    {
        /// <summary>Default sample level for live readings, in percent.</summary>
        public const double DefaultLevel = 65;

        private readonly ThemeRenderer _renderer;

        private RenderedTheme(ThemeRenderer renderer, DisplayInfo display, DisplayFrame frame)
        {
            _renderer = renderer;
            Display = display;
            Frame = frame;
        }

        public DisplayInfo Display { get; }
        public DisplayFrame Frame { get; }

        /// <summary>A sample level inside 0 to 100, or the default when there is none.</summary>
        public static double Level(double? level) => level is { } l && double.IsFinite(l) ? Math.Clamp(l, 0, 100) : DefaultLevel;

        public static RenderedTheme Render(Theme theme, double level, DateTime now)
        {
            var display = ThemeRenderer.ReadDisplayInfo(theme, ThemeRenderer.CreateEvaluator(theme, level, now));
            var renderer = new ThemeRenderer();
            try
            {
                return new RenderedTheme(renderer, display, renderer.Render(theme, display, level, now));
            }
            catch
            {
                renderer.Dispose();
                throw;
            }
        }

        public byte[] ToPng()
        {
            using var image = SKImage.FromBitmap(Frame.Bitmap);
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            return png.ToArray();
        }

        public void Dispose()
        {
            Frame.Dispose();
            _renderer.Dispose();
        }
    }
}
