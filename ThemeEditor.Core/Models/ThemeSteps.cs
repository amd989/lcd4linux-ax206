using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using ThemeEditor.Rendering;

namespace ThemeEditor.Models
{
    /// <summary>
    /// One editing step, as the browser editor and the MCP server send it.
    /// Placements are referred to by their index in the text the steps start
    /// from, or by widget name when the widget is placed once.
    /// </summary>
    public sealed record EditOp(
        [property: Description("What to do: add, setProperties, addProperty, set, removeProperty, move, resize, layer, align, distribute, duplicate, delete, place, deleteWidget, rename or setVariable.")]
        string Op,
        [property: Description("Placement index as listed before this batch of steps. Only needed when a widget is placed more than once; otherwise use widget.")]
        int? Index = null,
        [property: Description("Placement indexes for align, distribute, duplicate and delete. Prefer widgets.")]
        int[]? Indexes = null,
        [property: Description("1-based pixel row, down from the top edge (add, move, place).")]
        int? Row = null,
        [property: Description("1-based pixel column, across from the left edge (add, move, place).")]
        int? Col = null,
        [property: Description("On-screen width in pixels (resize, add).")]
        int? Width = null,
        [property: Description("On-screen height in pixels (resize, add).")]
        int? Height = null,
        [property: Description("For resize: false leaves the width alone.")]
        bool? ChangeWidth = null,
        [property: Description("For resize: false leaves the height alone.")]
        bool? ChangeHeight = null,
        [property: Description("Name of the widget the step is about.")]
        string? Widget = null,
        [property: Description("Property name (set, addProperty, removeProperty) or variable name (setVariable).")]
        string? Key = null,
        [property: Description("Value as written in the config, so strings need quotes: 'ffffff', not ffffff.")]
        string? Value = null,
        [property: Description("Widget class for add: Truetype, Image, GraphicBar, Gauge or Sparkline.")]
        string? ClassName = null,
        [property: Description("Layer 0 to 4; 0 is drawn on top (add, place, layer). Default 1.")]
        int? Layer = null,
        [property: Description("New widget name (add, rename).")]
        string? Name = null,
        [property: Description("For align: Left, CenterX, Right, Top, CenterY or Bottom. For distribute: Horizontal or Vertical.")]
        string? Mode = null,
        [property: Description("Widget names for align, distribute, duplicate and delete.")]
        string[]? Widgets = null,
        [property: Description("Properties to set, by name (add, setProperties). Values as written in the config, so strings need quotes.")]
        Dictionary<string, string>? Properties = null);

    /// <summary>An edit that can't be made; the message is shown to the user.</summary>
    public sealed class EditException(string message) : Exception(message);

    /// <summary>
    /// Applies <see cref="EditOp"/> steps to a theme. Steps go through the same
    /// code as the desktop editor, so untouched lines keep their exact bytes.
    /// </summary>
    public static class ThemeSteps
    {
        private static readonly Regex PropertyKey = new(@"\A[A-Za-z_][A-Za-z0-9_]*\z", RegexOptions.Compiled);

        /// <summary>
        /// Applies the steps in order. Returns the placements to select
        /// afterwards, or null to keep the selection. When a step fails the
        /// theme is left half edited, so callers work on a copy.
        /// </summary>
        public static IReadOnlyList<LayoutPlacement>? Apply(Theme theme, IEnumerable<EditOp> ops, double level, DateTime now)
        {
            // Indexes refer to the text as sent, so resolve them before anything moves.
            var context = new Context(theme, theme.Placements.ToList(), level, now);
            List<LayoutPlacement>? select = null;
            foreach (var op in ops) select = Apply(context, op) ?? select;
            return select;
        }

        private sealed record Context(Theme Theme, List<LayoutPlacement> Initial, double Level, DateTime Now)
        {
            public LayoutPlacement At(EditOp op) =>
                op.Index == null && op.Widget != null ? At(op.Widget) : At(op.Index);

            public List<LayoutPlacement> AtAll(EditOp op) =>
                (op.Indexes ?? Array.Empty<int>()).Select(i => At(i))
                .Concat((op.Widgets ?? Array.Empty<string>()).Select(At))
                .Distinct().ToList();

            private LayoutPlacement At(int? index) =>
                index is { } i && i >= 0 && i < Initial.Count && Theme.Placements.Contains(Initial[i])
                    ? Initial[i]
                    : throw new EditException("That widget is no longer in the layout.");

            private LayoutPlacement At(string widget)
            {
                var found = Theme.Placements.Where(p => p.WidgetName.Equals(widget, StringComparison.OrdinalIgnoreCase)).ToList();
                return found.Count switch
                {
                    1 => found[0],
                    0 => throw new EditException($"There is no widget called '{widget}' in the layout."),
                    _ => throw new EditException($"'{widget}' is placed {found.Count} times, so say which one by its index."),
                };
            }
        }

        private static List<LayoutPlacement>? Apply(Context context, EditOp op)
        {
            var theme = context.Theme;
            switch (op.Op)
            {
                case "move":
                {
                    var placement = context.At(op);
                    theme.MovePlacement(placement, op.Row ?? placement.Row, op.Col ?? placement.Col);
                    return null;
                }

                case "resize":
                    // Without the flags, a missing width or height means "leave it".
                    Resize(theme, WidgetOf(theme, context.At(op)), op.Width, op.Height,
                        op.ChangeWidth ?? op.Width != null, op.ChangeHeight ?? op.Height != null);
                    return null;

                case "set":
                {
                    var widget = Named(theme, op.Widget);
                    var entry = widget.Find(op.Key ?? "") ?? throw new EditException($"{widget.Name} has no '{op.Key}' property.");
                    theme.Document.SetValue(entry, Value(op.Key, op.Value ?? ""));
                    return null;
                }

                case "setProperties":
                    SetProperties(theme, Named(theme, op.Widget), op.Properties);
                    return null;

                case "addProperty":
                {
                    var widget = Named(theme, op.Widget);
                    var key = op.Key ?? "";
                    CheckKey(key);
                    if (widget.Find(key) != null) throw new EditException($"{widget.Name} already has '{key}'.");
                    var definition = WidgetSchema.Find(ThemeEditing.ClassName(widget), key);
                    theme.Document.AddEntry(widget, key,
                        op.Value != null ? Value(key, op.Value) : definition != null ? ThemeEditing.DefaultValue(definition) : "''");
                    return null;
                }

                case "removeProperty":
                {
                    var widget = Named(theme, op.Widget);
                    if (string.Equals(op.Key, "class", StringComparison.OrdinalIgnoreCase))
                        throw new EditException("Every widget needs a class.");
                    var entry = widget.Find(op.Key ?? "") ?? throw new EditException($"{widget.Name} has no '{op.Key}' property.");
                    theme.Document.RemoveEntry(entry);
                    return null;
                }

                case "add":
                {
                    var className = WidgetSchema.CreatableClasses.FirstOrDefault(c => c.Equals(op.ClassName, StringComparison.OrdinalIgnoreCase))
                        ?? throw new EditException($"Can't add a '{op.ClassName}' widget.");
                    var placement = ThemeEditing.AddWidget(theme, className, Layer(op.Layer), Math.Max(1, op.Row ?? 1), Math.Max(1, op.Col ?? 1));
                    var widget = WidgetOf(theme, placement);
                    if (op.Name != null) Rename(theme, widget, op.Name);
                    SetProperties(theme, widget, op.Properties);
                    if (op.Width != null || op.Height != null)
                        Resize(theme, widget, op.Width, op.Height, op.Width != null, op.Height != null);
                    return new() { placement };
                }

                case "place":
                {
                    var widget = Named(theme, op.Widget);
                    return new() { theme.AddPlacement(widget.Name, Layer(op.Layer), Math.Max(1, op.Row ?? 1), Math.Max(1, op.Col ?? 1)) };
                }

                case "duplicate":
                    return context.AtAll(op).Select(p => ThemeEditing.Duplicate(theme, p)).OfType<LayoutPlacement>().ToList();

                case "delete":
                    foreach (var placement in context.AtAll(op))
                        ThemeEditing.DeletePlacement(theme, placement);
                    return new();

                case "deleteWidget":
                {
                    var widget = Named(theme, op.Widget);
                    if (theme.IsPlaced(widget.Name)) throw new EditException($"{widget.Name} is still placed in a layout.");
                    theme.RemoveWidget(widget);
                    return null;
                }

                case "rename":
                    Rename(theme, Named(theme, op.Widget), op.Name ?? "");
                    return null;

                case "layer":
                {
                    var placement = context.At(op);
                    theme.SetPlacementLayer(placement, Layer(op.Layer));
                    return new() { placement };
                }

                case "align":
                case "distribute":
                {
                    var placements = context.AtAll(op);
                    var boxes = BoxesOf(theme, placements, context.Level, context.Now);
                    List<(int Dx, int Dy)> offsets;
                    if (op.Op == "align")
                    {
                        if (placements.Count < 2) throw new EditException("Select at least two widgets to align.");
                        if (!Enum.TryParse<SnapEngine.Alignment>(op.Mode, out var alignment)) throw new EditException($"Unknown alignment '{op.Mode}'.");
                        offsets = SnapEngine.Align(boxes, alignment);
                    }
                    else
                    {
                        if (placements.Count < 3) throw new EditException("Select at least three widgets to distribute.");
                        offsets = SnapEngine.Distribute(boxes, horizontal: op.Mode != "Vertical");
                    }
                    for (int i = 0; i < placements.Count; i++)
                        theme.MovePlacement(placements[i], placements[i].Row + offsets[i].Dy, placements[i].Col + offsets[i].Dx);
                    return null;
                }

                case "setVariable":
                {
                    var key = op.Key ?? "";
                    CheckKey(key);
                    var value = Value(key, op.Value ?? "");
                    var variables = theme.Variables ?? theme.Document.AddSection(theme.Document.Root, "Variables", "", Array.Empty<(string, string)>());
                    Set(theme, variables, key, value);
                    return null;
                }

                default:
                    throw new EditException($"Unknown edit '{op.Op}'.");
            }
        }

        private static void Resize(Theme theme, ConfigSection widget, int? width, int? height, bool changeWidth, bool changeHeight)
        {
            if (!ThemeEditing.Resize(theme, widget, width ?? 1, height ?? 1, changeWidth, changeHeight))
                throw new EditException($"A {ThemeEditing.ClassName(widget)} widget's size comes from its content.");
        }

        /// <summary>Sets several properties, adding the ones the widget doesn't have yet.</summary>
        private static void SetProperties(Theme theme, ConfigSection widget, Dictionary<string, string>? properties)
        {
            foreach (var (key, value) in properties ?? new())
            {
                CheckKey(key);
                var className = ThemeEditing.ClassName(widget);
                // Catches a misspelled name, which lcd4linux would silently ignore.
                if (widget.Find(key) == null && WidgetSchema.For(className) is { Count: > 0 } known && WidgetSchema.Find(className, key) == null)
                    throw new EditException($"{className} widgets have no '{key}' property. They read: {string.Join(", ", known.Select(p => p.Key))}.");
                Set(theme, widget, key, Value(key, value));
            }
        }

        private static void Set(Theme theme, ConfigSection section, string key, string value)
        {
            var entry = section.Find(key);
            if (entry == null) theme.Document.AddEntry(section, key, value);
            else theme.Document.SetValue(entry, value);
        }

        private static void Rename(Theme theme, ConfigSection widget, string newName)
        {
            var name = newName.Trim();
            if (name == widget.Name) return;
            if (!Theme.ValidName.IsMatch(name))
                throw new EditException("Names may use letters, digits, '_', '-' and '.', and can't start with '-' or '.'.");
            var clash = theme.FindWidget(name);
            if (clash != null && clash != widget) throw new EditException($"A widget called '{name}' already exists.");
            theme.RenameWidget(widget, name);
        }

        private static void CheckKey(string key)
        {
            if (!PropertyKey.IsMatch(key)) throw new EditException("Property names use letters, digits and '_'.");
        }

        /// <summary>Refuses a value that would read back as something else, such as one holding a line break and another block.</summary>
        private static string Value(string? key, string value) =>
            ConfigDocument.IsValue(value)
                ? value
                : throw new EditException($"'{key}' can't have that value: it has to fit on one line, can't end with '{{', and a '#' has to be inside quotes.");

        private static int Layer(int? layer) => Math.Clamp(layer ?? 1, 0, ThemeRenderer.Layers - 1);

        private static ConfigSection Named(Theme theme, string? name) =>
            theme.FindWidget(name ?? "") ?? throw new EditException($"There is no widget called '{name}'.");

        private static ConfigSection WidgetOf(Theme theme, LayoutPlacement placement) =>
            theme.FindWidget(placement.WidgetName) ?? throw new EditException($"Widget '{placement.WidgetName}' is not defined.");

        /// <summary>Where the placements are drawn now, for align and distribute.</summary>
        private static List<Box> BoxesOf(Theme theme, List<LayoutPlacement> placements, double level, DateTime now)
        {
            using var rendered = RenderedTheme.Render(theme, level, now);
            return placements
                .Select(p => rendered.Frame.Widgets.First(w => w.Placement == p))
                .Select(w => new Box(w.Left, w.Top, w.Render.Width, w.Render.Height))
                .ToList();
        }
    }
}
