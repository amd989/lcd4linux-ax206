using System;
using System.IO;
using System.Linq;
using SkiaSharp;
using ThemeEditor.Models;
using ThemeEditor.Rendering;
using Xunit;

namespace ThemeEditor.Tests
{
    public class RenderTests
    {
        private static readonly DateTime Noon = new(2026, 1, 2, 12, 34, 56);

        [Theory]
        [MemberData(nameof(ConfigDocumentTests.AllConfigs), MemberType = typeof(ConfigDocumentTests))]
        public void EveryShippedThemeRendersWithoutWarnings(string relativePath)
        {
            if (!relativePath.StartsWith("themes" + Path.DirectorySeparatorChar)) return;
            var theme = Theme.Load(Path.Combine(ConfigDocumentTests.RepoRoot, relativePath));
            var evaluator = ThemeRenderer.CreateEvaluator(theme, 65, Noon);
            var display = ThemeRenderer.ReadDisplayInfo(theme, evaluator);
            using var frame = new ThemeRenderer().Render(theme, display, 65, Noon);

            Assert.Equal(display.Width, frame.Bitmap.Width);
            var warnings = frame.Widgets.Where(w => w.Render.Warning != null)
                .Select(w => $"{w.Placement.WidgetName}: {w.Render.Warning}").ToList();
            Assert.Empty(warnings);

            var outDir = Environment.GetEnvironmentVariable("THEME_RENDER_OUT");
            if (!string.IsNullOrEmpty(outDir))
            {
                Directory.CreateDirectory(outDir);
                using var data = frame.Bitmap.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(Path.Combine(outDir, Path.GetFileNameWithoutExtension(relativePath) + ".png"), data.ToArray());
            }
        }
    }
}
