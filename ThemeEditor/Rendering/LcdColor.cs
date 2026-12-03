using System;
using System.Globalization;
using SkiaSharp;

namespace ThemeEditor.Rendering
{
    /// <summary>
    /// Color strings as lcd4linux reads them.
    /// <para>
    /// Widget colors (Truetype, GraphicBar, Gauge, Sparkline) go through GD:
    /// <c>RRGGBB</c> is opaque and the last byte of <c>RRGGBBAA</c> is halved
    /// into GD alpha, where 0 is opaque and 127 transparent. So <c>00</c> means
    /// opaque and <c>ff</c> means fully transparent.
    /// </para>
    /// <para>
    /// Display colors (Foreground, Background, Basecolor) go through
    /// color2RGBA() in rgb.c, where the alpha byte has its usual meaning.
    /// </para>
    /// </summary>
    public static class LcdColor
    {
        /// <summary>Parses a widget color with GD alpha semantics. Invalid input parses like strtoul: as black.</summary>
        public static SKColor ParseWidgetColor(string? value)
        {
            var s = Clean(value);
            ulong.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var l);
            if (s.Length == 8)
            {
                int gdAlpha = (int)(l & 0xff) / 2;
                return new SKColor((byte)(l >> 24), (byte)(l >> 16), (byte)(l >> 8), GdAlphaToByte(gdAlpha));
            }
            return new SKColor((byte)(l >> 16), (byte)(l >> 8), (byte)l, 255);
        }

        /// <summary>Parses a display color with rgb.c semantics. Returns null when invalid.</summary>
        public static SKColor? ParseDisplayColor(string? value)
        {
            var s = Clean(value);
            if (s.Length == 0 || !ulong.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var l))
                return null;
            return s.Length == 8
                ? new SKColor((byte)(l >> 24), (byte)(l >> 16), (byte)(l >> 8), (byte)l)
                : new SKColor((byte)(l >> 16), (byte)(l >> 8), (byte)l, 255);
        }

        /// <summary>
        /// Formats a color for a widget property. Opaque colors use the short
        /// <c>RRGGBB</c> form; others use <c>RRGGBBAA</c> with GD alpha.
        /// </summary>
        public static string FormatWidgetColor(byte r, byte g, byte b, byte a)
        {
            if (a == 255) return $"{r:x2}{g:x2}{b:x2}";
            int lcdAlpha = Math.Clamp(255 - a, 0, 255);
            return $"{r:x2}{g:x2}{b:x2}{lcdAlpha:x2}";
        }

        /// <summary>Converts GD alpha (0 opaque .. 127 transparent) the way the widgets copy pixels into their bitmap.</summary>
        public static byte GdAlphaToByte(int gdAlpha)
        {
            gdAlpha = Math.Clamp(gdAlpha, 0, 127);
            return gdAlpha == 127 ? (byte)0 : (byte)(255 - 2 * gdAlpha);
        }

        public static bool LooksLikeColor(string? value)
        {
            var s = Clean(value);
            return (s.Length == 6 || s.Length == 8) &&
                   ulong.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _);
        }

        private static string Clean(string? value) => (value ?? string.Empty).Trim().Trim('\'', '"').TrimStart('#');
    }
}
