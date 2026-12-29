using System;
using System.Collections.Generic;
using System.Linq;

namespace ThemeEditor.Models
{
    public enum PropertyKind
    {
        Text,
        Expression,
        Number,
        Boolean,
        Color,
        Choice,
        Font,
        ImageFile,
        Class,
    }

    /// <param name="Default">Value lcd4linux uses when the key is missing, as written in a config (null when there is none).</param>
    public sealed record PropertyDefinition(string Key, PropertyKind Kind, string? Default, string Description, ChoiceOption[]? Options = null);

    /// <summary>One entry of a choice list: the value written to the config and the label shown for it.</summary>
    public sealed record ChoiceOption(string Value, string Label)
    {
        public override string ToString() => Label;
    }

    /// <summary>
    /// The properties each widget class reads, with the defaults from the
    /// property_load() calls in widget_*.c.
    /// </summary>
    public static class WidgetSchema
    {
        private static ChoiceOption[] Choices(params (string Value, string Label)[] options) =>
            options.Select(o => new ChoiceOption(o.Value, o.Label)).ToArray();

        private static readonly ChoiceOption[] BarDirections =
            Choices(("E", "East"), ("W", "West"), ("N", "North"), ("S", "South"));

        private static readonly PropertyDefinition[] Common =
        {
            new("update", PropertyKind.Text, "100", "Redraw interval in milliseconds; 0 draws once. Often a variable such as tick."),
            new("reload", PropertyKind.Boolean, "0", "Needed for text and images that change: without it they are drawn once, whatever update says. Other widgets ignore it."),
            new("visible", PropertyKind.Boolean, "1", "Expression; when 0 the area is painted with the display background."),
            new("inverted", PropertyKind.Boolean, "0", "Invert the widget's colors."),
            new("center", PropertyKind.Boolean, "0", "Center horizontally on the display, ignoring the column."),
        };

        private static readonly Dictionary<string, PropertyDefinition[]> Classes = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Truetype"] = new PropertyDefinition[]
            {
                new("expression", PropertyKind.Expression, "'Samsung'", "Text to draw. Strings need quotes: 'CPU' or precision(x, 1).'%'."),
                new("font", PropertyKind.Font, null, "TrueType font file, relative to the lcd4linux working directory."),
                new("size", PropertyKind.Number, "0", "Font size in points. 0 with width and height set picks the largest size that fits."),
                new("fcolor", PropertyKind.Color, "'ff0000'", "Text color, RRGGBB or RRGGBBAA (AA 00 is opaque, ff transparent)."),
                new("background", PropertyKind.Color, null, "Fill behind the text. Pure black (000000) is treated as no fill."),
                new("width", PropertyKind.Number, "0", "Box width in pixels. Needs height too."),
                new("height", PropertyKind.Number, "0", "Box height in pixels. Needs width too."),
                new("align", PropertyKind.Choice, "'C'", "Horizontal alignment inside the box.", Choices(("L", "Left"), ("C", "Center"), ("R", "Right"))),
                new("debugborder", PropertyKind.Color, "'000000'", "Draws the box outline in this color; black means off."),
            },
            ["Image"] = new PropertyDefinition[]
            {
                new("file", PropertyKind.ImageFile, null, "PNG, JPEG, GIF or BMP file, relative to the lcd4linux working directory."),
                new("scale", PropertyKind.Number, "100", "Scale in percent."),
                new("width", PropertyKind.Number, "0", "Fit inside this width, keeping the aspect ratio (scale must be 100)."),
                new("height", PropertyKind.Number, "0", "Fit inside this height, keeping the aspect ratio (scale must be 100)."),
            },
            ["GraphicBar"] = new PropertyDefinition[]
            {
                new("expression", PropertyKind.Expression, null, "Value shown by the bar."),
                new("min", PropertyKind.Number, null, "Value at the empty end. Auto-scales when missing."),
                new("max", PropertyKind.Number, null, "Value at the full end. Auto-scales when missing."),
                new("length", PropertyKind.Number, null, "Size along the direction of travel, in pixels."),
                new("width", PropertyKind.Number, null, "Thickness across the direction of travel, in pixels."),
                new("direction", PropertyKind.Choice, "'E'", "Direction the bar grows.", BarDirections),
                new("style", PropertyKind.Choice, "'0'", "Solid bar or hollow outline.", Choices(("0", "Solid"), ("H", "Hollow"))),
                new("color", PropertyKind.Color, "'00ff00'", "Bar color."),
                new("background", PropertyKind.Color, "'404040'", "Color of the unfilled part."),
                new("valuelow", PropertyKind.Number, null, "Below this value the bar uses colorlow."),
                new("colorlow", PropertyKind.Color, null, "Bar color below valuelow."),
                new("valuehigh", PropertyKind.Number, null, "Above this value the bar uses colorhigh."),
                new("colorhigh", PropertyKind.Color, null, "Bar color above valuehigh."),
            },
            ["Gauge"] = new PropertyDefinition[]
            {
                new("expression", PropertyKind.Expression, null, "Value shown by the gauge."),
                new("min", PropertyKind.Number, "0", "Value at the start of the arc."),
                new("max", PropertyKind.Number, "100", "Value at the end of the arc."),
                new("width", PropertyKind.Number, null, "Widget size in pixels (drawn rotated: this is the on-screen height)."),
                new("height", PropertyKind.Number, null, "Widget size in pixels (drawn rotated: this is the on-screen width)."),
                new("start", PropertyKind.Number, "135", "Start angle in degrees."),
                new("sweep", PropertyKind.Number, "270", "Length of the arc in degrees."),
                new("thickness", PropertyKind.Number, "0", "Ring thickness in pixels; 0 draws a filled pie."),
                new("direction", PropertyKind.Choice, "'CW'", "Fill direction of the arc.", Choices(("CW", "Clockwise"), ("CCW", "Counterclockwise"))),
                new("reverse", PropertyKind.Boolean, "0", "Fill the remaining part instead of the value."),
                new("color", PropertyKind.Color, "'00ff00'", "Arc color for the value."),
                new("background", PropertyKind.Color, "'333333'", "Color of the rest of the arc."),
                new("valuelow", PropertyKind.Number, null, "Below this value the arc uses colorlow."),
                new("colorlow", PropertyKind.Color, null, "Arc color below valuelow."),
                new("valuehigh", PropertyKind.Number, null, "Above this value the arc uses colorhigh."),
                new("colorhigh", PropertyKind.Color, null, "Arc color above valuehigh."),
            },
            ["Sparkline"] = new PropertyDefinition[]
            {
                new("expression", PropertyKind.Expression, null, "Value sampled on every update."),
                new("min", PropertyKind.Number, null, "Bottom of the scale. Auto-scales to the history when missing."),
                new("max", PropertyKind.Number, null, "Top of the scale. Auto-scales to the history when missing."),
                new("length", PropertyKind.Number, null, "On-screen width in pixels."),
                new("width", PropertyKind.Number, null, "On-screen height in pixels."),
                new("samples", PropertyKind.Number, null, "History length; defaults to length."),
                new("color", PropertyKind.Color, "'00ff00'", "Line color."),
                new("background", PropertyKind.Color, "'000000'", "Background color."),
                new("thickness", PropertyKind.Number, "1", "Line thickness in pixels."),
                new("stroke", PropertyKind.Choice, "'solid'", "Line style.", Choices(("solid", "Solid"), ("dashed", "Dashed"), ("dotted", "Dotted"))),
                new("smooth", PropertyKind.Boolean, "0", "Draw a smooth curve through the samples."),
                new("smoothsteps", PropertyKind.Number, "24", "Curve segments between samples when smooth is on."),
                new("valueblur", PropertyKind.Number, "0", "Smoothing passes over the values."),
                new("fillunder", PropertyKind.Boolean, "0", "Fill a fading gradient under the line."),
                new("fillalpha", PropertyKind.Number, "44", "Fill transparency at the line, 0 (opaque) to 127."),
                new("valuelow", PropertyKind.Number, null, "Below this value the line uses colorlow."),
                new("colorlow", PropertyKind.Color, null, "Line color below valuelow."),
                new("valuehigh", PropertyKind.Number, null, "Above this value the line uses colorhigh."),
                new("colorhigh", PropertyKind.Color, null, "Line color above valuehigh."),
            },
        };

        public static readonly string[] CreatableClasses = { "Truetype", "Image", "GraphicBar", "Gauge", "Sparkline" };

        public static readonly PropertyDefinition ClassProperty =
            new("class", PropertyKind.Class, null, "Widget type.",
                new[] { "Truetype", "Image", "GraphicBar", "Gauge", "Sparkline", "Text", "Bar", "Icon", "Timer", "Keypad", "GPO" }
                    .Select(c => new ChoiceOption(c, c)).ToArray());

        /// <summary>All properties a class reads, in a sensible editing order.</summary>
        public static IReadOnlyList<PropertyDefinition> For(string className)
        {
            if (!Classes.TryGetValue(className, out var specific)) return Array.Empty<PropertyDefinition>();
            var update = className.Equals("Gauge", StringComparison.OrdinalIgnoreCase) || className.Equals("Sparkline", StringComparison.OrdinalIgnoreCase)
                ? Common.Select(p => p.Key == "update" ? p with { Default = "1000" } : p)
                : Common;
            return specific.Concat(update).ToList();
        }

        public static PropertyDefinition? Find(string className, string key)
        {
            if (key.Equals("class", StringComparison.OrdinalIgnoreCase)) return ClassProperty;
            return For(className).FirstOrDefault(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Starting properties for a new widget. Live readings are used so the
        /// sample slider moves the new widget like the rest of the theme.
        /// </summary>
        public static List<(string Key, string Value)> Template(string className, string? font)
        {
            var cls = CreatableClasses.FirstOrDefault(c => c.Equals(className, StringComparison.OrdinalIgnoreCase)) ?? className;
            var list = new List<(string, string)> { ("class", $"'{cls}'") };
            switch (cls)
            {
                case "Truetype":
                    list.Add(("expression", "'Text'"));
                    if (font != null) list.Add(("font", $"'{font}'"));
                    list.AddRange(new[] { ("fcolor", "'ffffff'"), ("size", "14"), ("align", "'L'"), ("width", "100"), ("height", "20"), ("update", "0") });
                    break;
                case "Image":
                    list.AddRange(new[] { ("file", "''"), ("update", "0"), ("visible", "1") });
                    break;
                case "GraphicBar":
                    list.AddRange(new[]
                    {
                        ("expression", "proc_stat::cpu('busy', 500)"), ("min", "0"), ("max", "100"), ("length", "100"), ("width", "10"),
                        ("direction", "'E'"), ("color", "'00ff00'"), ("background", "'404040'"), ("update", "1000"),
                    });
                    break;
                case "Gauge":
                    list.AddRange(new[]
                    {
                        ("expression", "proc_stat::cpu('busy', 500)"), ("min", "0"), ("max", "100"), ("width", "80"), ("height", "80"),
                        ("start", "135"), ("sweep", "270"), ("thickness", "10"), ("color", "'00ff00'"), ("background", "'333333'"), ("update", "1000"),
                    });
                    break;
                case "Sparkline":
                    list.AddRange(new[]
                    {
                        ("expression", "proc_stat::cpu('busy', 500)"), ("min", "0"), ("max", "100"), ("length", "120"), ("width", "30"),
                        ("color", "'00ff00'"), ("background", "'000000ff'"), ("thickness", "1"), ("update", "1000"),
                    });
                    break;
            }
            return list;
        }

        /// <summary>
        /// Which properties set the on-screen width and height. Bars and
        /// gauges are drawn transposed, so this is not always width/height.
        /// </summary>
        public static (string? WidthKey, string? HeightKey) SizeKeys(string className, string? direction)
        {
            switch (className.ToLowerInvariant())
            {
                case "truetype":
                case "image":
                    return ("width", "height");
                case "gauge":
                    return ("height", "width");
                case "sparkline":
                    return ("length", "width");
                case "graphicbar":
                    var d = char.ToUpperInvariant((direction ?? "E").Trim('\'', '"').FirstOrDefault('E'));
                    return d is 'N' or 'S' ? ("width", "length") : ("length", "width");
                default:
                    return (null, null);
            }
        }
    }
}
