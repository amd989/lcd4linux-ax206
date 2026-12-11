using System.Text.RegularExpressions;
using SkiaSharp;
using ThemeEditor.Models;
using ThemeEditor.Rendering;

namespace ThemeEditor.Web;

/// <summary>
/// One editing step. Placements are referred to by their index in the text
/// the request was sent with; widgets by name.
/// </summary>
public sealed record EditOp(
    string Op,
    int? Index = null,
    int[]? Indexes = null,
    int? Row = null,
    int? Col = null,
    int? Width = null,
    int? Height = null,
    bool? ChangeWidth = null,
    bool? ChangeHeight = null,
    string? Widget = null,
    string? Key = null,
    string? Value = null,
    string? ClassName = null,
    int? Layer = null,
    string? Name = null,
    string? Mode = null);

public sealed record EditRequest(string Text, double? Level = null, EditOp[]? Ops = null);

public sealed record OptionDto(string Value, string Label);

public sealed record PropertyDto(string Key, string Value, string Kind, string Description, bool Known, OptionDto[]? Options);

public sealed record MissingPropertyDto(string Key, string Kind, string Description);

public sealed record WidgetDto(string Name, string ClassName, bool Placed, PropertyDto[] Properties, MissingPropertyDto[] Missing);

public sealed record PlacementDto(
    int Index, string Widget, string ClassName, int Layer, int Row, int Col,
    int Left, int Top, int Width, int Height,
    bool Supported, bool Visible, string? Warning, bool Background, bool CanResize);

public sealed record EditResponse(
    string Text,
    string Image,
    int Width,
    int Height,
    IReadOnlyList<PlacementDto> Placements,
    IReadOnlyList<WidgetDto> Widgets,
    int[]? Select,
    string[] CreatableClasses,
    int Layers);

/// <summary>An edit that can't be made; the message is shown to the user.</summary>
public sealed class EditException(string message) : Exception(message);

/// <summary>
/// The browser editor's back end. It keeps no state: the browser sends the
/// config text and the steps to apply, and gets back the new text with a
/// rendered frame. Steps go through the same Core code as the desktop editor,
/// so untouched lines keep their exact bytes.
/// </summary>
public static class EditorApi
{
    private static readonly Regex PropertyKey = new(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

    public static EditResponse Edit(EditRequest request, string dataDir, DateTime now)
    {
        var theme = Theme.FromText(request.Text, dataDir);
        double level = request.Level is { } l && double.IsFinite(l) ? Math.Clamp(l, 0, 100) : Preview.DefaultLevel;

        List<LayoutPlacement>? select = null;
        if (request.Ops is { Length: > 0 } ops)
        {
            // Indexes refer to the text as sent, so resolve them before anything moves.
            var initial = theme.Placements.ToList();
            LayoutPlacement At(int? index) =>
                index is { } i && i >= 0 && i < initial.Count ? initial[i] : throw new EditException("That widget is no longer in the layout.");
            List<LayoutPlacement> AtAll(int[]? indexes) => (indexes ?? Array.Empty<int>()).Distinct().Select(i => At(i)).ToList();

            foreach (var op in ops)
                select = Apply(theme, op, At, AtAll, level, now) ?? select;
        }

        var text = theme.Document.ToText();
        var selectIndexes = select?.Select(p => theme.Placements.IndexOf(p)).Where(i => i >= 0).ToArray();
        return Render(Theme.FromText(text, dataDir), text, level, now, selectIndexes);
    }

    /// <summary>Applies one step. Returns the placements to select afterwards, or null to keep the selection.</summary>
    private static List<LayoutPlacement>? Apply(
        Theme theme, EditOp op, Func<int?, LayoutPlacement> at, Func<int[]?, List<LayoutPlacement>> atAll, double level, DateTime now)
    {
        switch (op.Op)
        {
            case "move":
            {
                var placement = at(op.Index);
                theme.MovePlacement(placement, op.Row ?? placement.Row, op.Col ?? placement.Col);
                return null;
            }

            case "resize":
            {
                var widget = WidgetOf(theme, at(op.Index));
                if (!ThemeEditing.Resize(theme, widget, op.Width ?? 1, op.Height ?? 1, op.ChangeWidth ?? true, op.ChangeHeight ?? true))
                    throw new EditException($"A {ThemeEditing.ClassName(widget)} widget's size comes from its content.");
                return null;
            }

            case "set":
            {
                var widget = Named(theme, op.Widget);
                var entry = widget.Find(op.Key ?? "") ?? throw new EditException($"{widget.Name} has no '{op.Key}' property.");
                theme.Document.SetValue(entry, op.Value ?? "");
                return null;
            }

            case "addProperty":
            {
                var widget = Named(theme, op.Widget);
                var key = op.Key ?? "";
                if (!PropertyKey.IsMatch(key)) throw new EditException("Property names use letters, digits and '_'.");
                if (widget.Find(key) != null) throw new EditException($"{widget.Name} already has '{key}'.");
                var definition = WidgetSchema.Find(ThemeEditing.ClassName(widget), key);
                theme.Document.AddEntry(widget, key, op.Value ?? (definition != null ? ThemeEditing.DefaultValue(definition) : "''"));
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
                return new() { ThemeEditing.AddWidget(theme, className, Layer(op.Layer), Math.Max(1, op.Row ?? 1), Math.Max(1, op.Col ?? 1)) };
            }

            case "place":
            {
                var widget = Named(theme, op.Widget);
                return new() { theme.AddPlacement(widget.Name, Layer(op.Layer), Math.Max(1, op.Row ?? 1), Math.Max(1, op.Col ?? 1)) };
            }

            case "duplicate":
                return atAll(op.Indexes).Select(p => ThemeEditing.Duplicate(theme, p)).OfType<LayoutPlacement>().ToList();

            case "delete":
                foreach (var placement in atAll(op.Indexes))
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
            {
                var widget = Named(theme, op.Widget);
                var name = (op.Name ?? "").Trim();
                if (name == widget.Name) return null;
                if (!Theme.ValidName.IsMatch(name))
                    throw new EditException("Names may use letters, digits, '_', '-' and '.', and can't start with '-' or '.'.");
                var clash = theme.FindWidget(name);
                if (clash != null && clash != widget) throw new EditException($"A widget called '{name}' already exists.");
                theme.RenameWidget(widget, name);
                return null;
            }

            case "layer":
            {
                var placement = at(op.Index);
                theme.SetPlacementLayer(placement, Layer(op.Layer));
                return new() { placement };
            }

            case "align":
            case "distribute":
            {
                var placements = atAll(op.Indexes);
                var boxes = BoxesOf(theme, placements, level, now);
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

            default:
                throw new EditException($"Unknown edit '{op.Op}'.");
        }
    }

    private static int Layer(int? layer) => Math.Clamp(layer ?? 1, 0, ThemeRenderer.Layers - 1);

    private static ConfigSection Named(Theme theme, string? name) =>
        theme.FindWidget(name ?? "") ?? throw new EditException($"There is no widget called '{name}'.");

    private static ConfigSection WidgetOf(Theme theme, LayoutPlacement placement) =>
        theme.FindWidget(placement.WidgetName) ?? throw new EditException($"Widget '{placement.WidgetName}' is not defined.");

    /// <summary>Where the placements are drawn now, for align and distribute.</summary>
    private static List<Box> BoxesOf(Theme theme, List<LayoutPlacement> placements, double level, DateTime now)
    {
        var evaluator = ThemeRenderer.CreateEvaluator(theme, level, now);
        var display = ThemeRenderer.ReadDisplayInfo(theme, evaluator);
        using var renderer = new ThemeRenderer();
        using var frame = renderer.Render(theme, display, level, now);
        return placements
            .Select(p => frame.Widgets.First(w => w.Placement == p))
            .Select(w => new Box(w.Left, w.Top, w.Render.Width, w.Render.Height))
            .ToList();
    }

    private static EditResponse Render(Theme theme, string text, double level, DateTime now, int[]? select)
    {
        var evaluator = ThemeRenderer.CreateEvaluator(theme, level, now);
        var display = ThemeRenderer.ReadDisplayInfo(theme, evaluator);
        using var renderer = new ThemeRenderer();
        using var frame = renderer.Render(theme, display, level, now);
        using var image = SKImage.FromBitmap(frame.Bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);

        var placements = frame.Widgets.Select((w, i) =>
        {
            var className = w.Widget == null ? "missing" : ThemeEditing.ClassName(w.Widget);
            return new PlacementDto(
                i, w.Placement.WidgetName, className, w.Placement.Layer, w.Placement.Row, w.Placement.Col,
                w.Left, w.Top, w.Render.Width, w.Render.Height,
                w.Render.Supported, w.Render.Visible, w.Render.Warning,
                ThemeEditing.IsBackground(w, display), w.Widget != null && ThemeEditing.CanResize(className));
        }).ToList();

        var widgets = theme.Widgets.Select(section =>
        {
            var className = ThemeEditing.ClassName(section);
            var properties = section.Entries.Select(e =>
            {
                var info = ThemeEditing.Describe(className, e.Key, e.Value);
                return new PropertyDto(e.Key, e.Value, info.Kind.ToString(), info.Description, info.IsKnown,
                    info.Options?.Select(o => new OptionDto(o.Value, o.Label)).ToArray());
            }).ToArray();
            var missing = WidgetSchema.For(className)
                .Where(d => section.Find(d.Key) == null)
                .Select(d => new MissingPropertyDto(d.Key, d.Kind.ToString(), d.Description))
                .ToArray();
            return new WidgetDto(section.Name, className, theme.IsPlaced(section.Name), properties, missing);
        }).ToList();

        return new EditResponse(
            text, "data:image/png;base64," + Convert.ToBase64String(png.AsSpan()),
            display.Width, display.Height, placements, widgets, select,
            WidgetSchema.CreatableClasses, ThemeRenderer.Layers);
    }

    /// <summary>Fonts and images under the data folder, as paths a config can use.</summary>
    public static object Files(string dataDir)
    {
        IEnumerable<string> Find(string folder, params string[] patterns)
        {
            var root = Path.Combine(dataDir, folder);
            if (!Directory.Exists(root)) return Array.Empty<string>();
            return patterns
                .SelectMany(p => Directory.EnumerateFiles(root, p, SearchOption.AllDirectories))
                .Select(f => Path.GetRelativePath(dataDir, f).Replace('\\', '/'))
                .Order(StringComparer.Ordinal);
        }

        return new
        {
            Fonts = Find("fonts", "*.ttf", "*.otf").ToArray(),
            Images = Find("themes", "*.png", "*.jpg", "*.jpeg", "*.gif").ToArray(),
        };
    }
}
