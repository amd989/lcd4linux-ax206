using ThemeEditor.Models;
using ThemeEditor.Rendering;

namespace ThemeEditor.Web;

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

/// <summary>
/// The browser editor's back end. It keeps no state: the browser sends the
/// config text and the steps to apply, and gets back the new text with a
/// rendered frame. The steps themselves are <see cref="ThemeSteps"/> in Core.
/// </summary>
public static class EditorApi
{
    public static EditResponse Edit(EditRequest request, string dataDir, DateTime now)
    {
        var theme = Theme.FromText(request.Text, dataDir);
        double level = RenderedTheme.Level(request.Level);
        var select = request.Ops is { Length: > 0 } ops ? ThemeSteps.Apply(theme, ops, level, now) : null;

        var text = theme.Document.ToText();
        var selectIndexes = select?.Select(p => theme.Placements.IndexOf(p)).Where(i => i >= 0).ToArray();
        return Render(Theme.FromText(text, dataDir), text, level, now, selectIndexes);
    }

    private static EditResponse Render(Theme theme, string text, double level, DateTime now, int[]? select)
    {
        using var rendered = RenderedTheme.Render(theme, level, now);
        var display = rendered.Display;

        var placements = rendered.Frame.Widgets.Select((w, i) =>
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
            text, "data:image/png;base64," + Convert.ToBase64String(rendered.ToPng()),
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
