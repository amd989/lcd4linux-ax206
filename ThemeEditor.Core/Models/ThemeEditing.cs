using System;
using System.Globalization;
using System.IO;
using System.Linq;
using ThemeEditor.Rendering;

namespace ThemeEditor.Models
{
    /// <summary>How the editor shows one property: its schema entry, the control to use and the dropdown choices.</summary>
    public sealed record PropertyInfo(PropertyDefinition? Definition, PropertyKind Kind, ChoiceOption[]? Options)
    {
        public string Description => Definition?.Description ?? "Not a property this widget class reads.";
        public bool IsKnown => Definition != null;
    }

    /// <summary>
    /// Editing steps shared by the desktop editor and the web editor, on top of
    /// the structural edits <see cref="Theme"/> provides.
    /// </summary>
    public static class ThemeEditing
    {
        public static string ClassName(ConfigSection widget) =>
            ConfigDocument.Unquote(widget.Find("class")?.Value ?? "?");

        /// <summary>
        /// Sets the properties that control a widget's on-screen size. Bars and
        /// gauges are drawn transposed, so the keys depend on the class. Returns
        /// false when the class has no size properties.
        /// </summary>
        public static bool Resize(Theme theme, ConfigSection widget, int width, int height, bool changeWidth, bool changeHeight)
        {
            var className = ClassName(widget);
            var (wKey, hKey) = WidgetSchema.SizeKeys(className, widget.Find("direction")?.Value);
            if (wKey == null || hKey == null) return false;

            // A Truetype box only counts when both width and height are set.
            bool needsBoth = className.Equals("Truetype", StringComparison.OrdinalIgnoreCase);
            if (changeWidth || (needsBoth && widget.Find(wKey) == null)) SetOrAdd(theme, widget, wKey, Math.Max(1, width));
            if (changeHeight || (needsBoth && widget.Find(hKey) == null)) SetOrAdd(theme, widget, hKey, Math.Max(1, height));
            return true;
        }

        public static bool CanResize(string className) => WidgetSchema.SizeKeys(className, null).WidthKey != null;

        /// <summary>Removes a placement, and the widget too once nothing places it any more.</summary>
        public static void DeletePlacement(Theme theme, LayoutPlacement placement)
        {
            var widget = theme.FindWidget(placement.WidgetName);
            theme.RemovePlacement(placement);
            if (widget != null && !theme.IsPlaced(placement.WidgetName))
                theme.RemoveWidget(widget);
        }

        /// <summary>The font most widgets in the theme use, so new text matches; else the first font installed.</summary>
        public static string? DefaultFont(Theme theme)
        {
            var used = theme.Widgets.Select(w => w.Find("font")?.Value).Where(v => !string.IsNullOrWhiteSpace(v))
                .GroupBy(v => ConfigDocument.Unquote(v!)).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
            if (used != null) return used;
            var fonts = Path.Combine(theme.WorkspaceRoot, "fonts");
            if (!Directory.Exists(fonts)) return null;
            var first = Directory.EnumerateFiles(fonts, "*.ttf", SearchOption.AllDirectories).Order(StringComparer.Ordinal).FirstOrDefault();
            return first == null ? null : theme.ToConfigPath(first);
        }

        /// <summary>Adds a new widget of <paramref name="className"/> from its template and places it.</summary>
        public static LayoutPlacement AddWidget(Theme theme, string className, int layer, int row, int col)
        {
            bool text = className.Equals("Truetype", StringComparison.OrdinalIgnoreCase);
            var name = theme.UniqueWidgetName(text ? "Text" : className);
            theme.AddWidget(name, WidgetSchema.Template(className, text ? DefaultFont(theme) : null));
            return theme.AddPlacement(name, layer, row, col);
        }

        /// <summary>Copies the placed widget under a new name and places the copy 10 pixels down and right.</summary>
        public static LayoutPlacement? Duplicate(Theme theme, LayoutPlacement source)
        {
            var widget = theme.FindWidget(source.WidgetName);
            if (widget == null) return null;
            var name = theme.UniqueWidgetName(source.WidgetName);
            theme.DuplicateWidget(widget, name);
            return theme.AddPlacement(name, source.Layer, source.Row + 10, source.Col + 10);
        }

        /// <summary>What a newly added property starts as: lcd4linux's own default when it has one.</summary>
        public static string DefaultValue(PropertyDefinition definition) => definition.Default ?? definition.Kind switch
        {
            PropertyKind.Color => "'ffffff'",
            PropertyKind.Number => "0",
            PropertyKind.Boolean => "0",
            _ => "''",
        };

        /// <summary>Picks the control for a property, falling back to plain text when the value doesn't fit the schema.</summary>
        public static PropertyInfo Describe(string className, string key, string value)
        {
            var definition = WidgetSchema.Find(className, key);
            var kind = definition?.Kind ?? Guess(key);
            // A number field that holds an expression (for example "update tick") stays a text field.
            if (kind == PropertyKind.Number && value.Length > 0 && !IsNumber(value)) kind = PropertyKind.Text;
            if (kind == PropertyKind.Boolean && value is not ("0" or "1" or "")) kind = PropertyKind.Text;

            // A value the list doesn't know (an expression, or an alias such as align 'M')
            // gets its own entry, so the dropdown still shows what the file says.
            var current = ConfigDocument.Unquote(value);
            var options = definition?.Options is { } defined && current.Length > 0 && !defined.Any(o => Matches(o, current))
                ? defined.Append(new ChoiceOption(current, current)).ToArray()
                : definition?.Options;
            return new PropertyInfo(definition, kind, options);
        }

        public static bool Matches(ChoiceOption option, string value) =>
            option.Value.Equals(value, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// A full screen background image. Editors lock it so clicks reach the
        /// widgets drawn on top.
        /// </summary>
        public static bool IsBackground(PlacedWidget placed, DisplayInfo display) =>
            placed.Placement.WidgetName.Equals("Background", StringComparison.OrdinalIgnoreCase) ||
            (placed.Left == 0 && placed.Top == 0 && placed.Render.Width >= display.Width && placed.Render.Height >= display.Height);

        private static void SetOrAdd(Theme theme, ConfigSection section, string key, int value)
        {
            var text = value.ToString(CultureInfo.InvariantCulture);
            var entry = section.Find(key);
            if (entry == null) theme.Document.AddEntry(section, key, text);
            else theme.Document.SetValue(entry, text);
        }

        private static PropertyKind Guess(string key) => key.ToLowerInvariant() switch
        {
            "fcolor" or "color" or "colorhigh" or "colorlow" or "background" or "debugborder" => PropertyKind.Color,
            "expression" => PropertyKind.Expression,
            _ => PropertyKind.Text,
        };

        private static bool IsNumber(string v) =>
            double.TryParse(ConfigDocument.Unquote(v), NumberStyles.Float, CultureInfo.InvariantCulture, out _);
    }
}
