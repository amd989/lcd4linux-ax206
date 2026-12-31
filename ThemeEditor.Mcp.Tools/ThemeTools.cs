using System.ComponentModel;
using System.Text;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using ThemeEditor.Models;
using ThemeEditor.Rendering;

namespace ThemeEditor.Mcp;

/// <summary>The tools an MCP client sees.</summary>
[McpServerToolType]
public sealed class ThemeTools(ThemeStudio studio)
{
    private const string Level = "Sample value for every live reading, 0 to 100. Default 65.";
    private const string ThemeName = "Name of the theme, as list_themes shows it.";
    private const string Png = "image/png";

    [McpServerTool(Name = "list_themes", Title = "List themes", ReadOnly = true, OpenWorld = false)]
    [Description("Lists the themes, and which of them have unsaved changes.")]
    public string ListThemes()
    {
        var themes = studio.List();
        return themes.Count == 0
            ? "There are no themes yet. Start one with create_theme."
            : string.Join('\n', themes.Select(t => t.Unsaved ? t.Name + " (unsaved changes)" : t.Name));
    }

    [McpServerTool(Name = "describe_widgets", Title = "Describe widgets", ReadOnly = true, OpenWorld = false)]
    [Description("Explains the theme format: coordinates, layers, expressions and functions for live readings, and every widget class with its properties. Read this before making or changing a theme.")]
    public string DescribeWidgets() => Guide.WidgetsAndFormat();

    [McpServerTool(Name = "list_files", Title = "List fonts and pictures", ReadOnly = true, OpenWorld = false)]
    [Description("Lists the fonts and pictures a theme can use, and the pictures import_picture can bring in.")]
    public string ListFiles([Description("Only the names that contain this text.")] string? contains = null)
    {
        var text = new StringBuilder();
        Section("Fonts", studio.Folders.Fonts());
        Section("Pictures in themes", studio.Folders.Images());
        if (studio.Folders.CanImport) Section("Pictures to import", studio.Folders.Pictures());
        else text.AppendLine("Pictures to import: no import folder is set (--pictures).");
        return text.ToString();

        void Section(string title, IReadOnlyList<string> files)
        {
            const int max = 200;
            var shown = files.Where(f => contains == null || f.Contains(contains, StringComparison.OrdinalIgnoreCase)).ToList();
            text.AppendLine($"{title} ({shown.Count}):");
            foreach (var file in shown.Take(max)) text.AppendLine(file);
            if (shown.Count > max) text.AppendLine($"... and {shown.Count - max} more. Narrow it down with contains.");
            text.AppendLine();
        }
    }

    [McpServerTool(Name = "read_theme", Title = "Read a theme", ReadOnly = true, OpenWorld = false)]
    [Description("Shows a theme's config, where each widget is on screen, and any problems. Includes unsaved changes.")]
    public string ReadTheme([Description(ThemeName)] string name) => studio.View(name, view =>
    {
        using var rendered = studio.Render(view.Theme, RenderedTheme.DefaultLevel);
        var text = new StringBuilder();
        text.AppendLine($"{view.ConfigPath}, display {rendered.Display.Width}x{rendered.Display.Height}{(view.Unsaved ? ", unsaved changes" : "")}");
        text.AppendLine().AppendLine("Placements (index, widget, class, layer, row, col, width x height):");
        for (int i = 0; i < rendered.Frame.Widgets.Count; i++)
        {
            var w = rendered.Frame.Widgets[i];
            var className = w.Widget == null ? "?" : ThemeEditing.ClassName(w.Widget);
            text.AppendLine($"{i} {w.Placement.WidgetName} {className} layer {w.Placement.Layer} row {w.Placement.Row} col {w.Placement.Col} {w.Render.Width}x{w.Render.Height}");
        }
        AddProblems(text.AppendLine(), view.Theme, rendered);
        text.AppendLine().AppendLine("Config:").Append(view.Theme.Document.ToText());
        return text.ToString();
    });

    [McpServerTool(Name = "preview_theme", Title = "Preview a theme", ReadOnly = true, OpenWorld = false)]
    [Description("Draws the theme as the display would show it, and lists problems such as text that is cut off. Live readings show a sample level; no commands run.")]
    public IEnumerable<ContentBlock> PreviewTheme(
        [Description(ThemeName)] string name,
        [Description(Level)] double? level = null,
        [Description("Enlarges the picture 1 to 4 times, to see details. Default 2.")] int scale = 2) =>
        Show(name, null, level, scale);

    [McpServerTool(Name = "create_theme", Title = "Start a theme", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Starts a new theme, blank or as a copy of another one. It stays in memory until save_theme. Fails when the name is taken.")]
    public IEnumerable<ContentBlock> CreateTheme(
        [Description("Name for the theme and its folder: letters, digits, '-' and '_'.")] string name,
        [Description("portrait or landscape. Default landscape. Ignored for a copy.")] string orientation = "landscape",
        [Description("Color of the plain background it starts with, RRGGBB. Ignored for a copy.")] string background = "101418",
        [Description("Theme to copy instead of starting blank.")] string? copyFrom = null,
        [Description("Display width in pixels, if it isn't a 480x320 display.")] int? width = null,
        [Description("Display height in pixels, if it isn't a 480x320 display.")] int? height = null)
    {
        if (copyFrom != null)
        {
            studio.Copy(name, copyFrom);
            return Show(name, $"Started {name} as a copy of {copyFrom}. Not saved yet.");
        }
        bool portrait = orientation.ToLowerInvariant() switch
        {
            "portrait" => true,
            "landscape" => false,
            _ => throw new EditException($"Unknown orientation '{orientation}'. Use portrait or landscape."),
        };
        studio.Create(name, portrait, width ?? (portrait ? 320 : 480), height ?? (portrait ? 480 : 320), background);
        return Show(name, $"Started {name}. Not saved yet.");
    }

    [McpServerTool(Name = "edit_theme", Title = "Edit a theme", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("""
        Changes widgets in one batch: either every step works or nothing changes. Returns a preview. Not saved until save_theme.
        Steps, with the fields they use:
        add: className, name, row, col, layer, width, height, properties
        setProperties: widget, properties (adds the missing ones). removeProperty: widget, key
        move: widget, row, col. resize: widget, width, height. layer: widget, layer. rename: widget, name
        align: widgets, mode. distribute: widgets, mode. duplicate: widgets. delete: widgets
        place: widget, row, col, layer (shows a widget once more). deleteWidget: widget (one that isn't placed)
        setVariable: key, value
        Values are written as in the config, so text needs quotes inside the string: "properties": {"expression": "'CPU'", "size": "12"}.
        """)]
    public IEnumerable<ContentBlock> EditTheme(
        [Description(ThemeName)] string name,
        [Description("The steps, in order.")] EditOp[] steps,
        [Description(Level)] double? level = null)
    {
        studio.Edit(name, steps);
        return Show(name, $"Made {steps.Length} {(steps.Length == 1 ? "change" : "changes")}. Not saved yet.", level);
    }

    [McpServerTool(Name = "draw_background", Title = "Draw a background", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Draws the theme's background from shapes: gradients, panels, lines, icons and labels that never change. Can also draw another picture, such as an icon for an Image widget. Not saved until save_theme.")]
    public IEnumerable<ContentBlock> DrawBackground(
        [Description(ThemeName)] string name,
        [Description("The shapes, drawn in order, so later ones are on top. Start with a rect over the whole display.")] Shape[] shapes,
        [Description("True to draw on top of what the picture shows now, false to start over.")] bool keep = false,
        [Description("Only for another picture than the background: its name, such as disk.png.")] string? file = null,
        [Description("Width of that picture.")] int? width = null,
        [Description("Height of that picture.")] int? height = null)
    {
        if (shapes.Length == 0) throw new EditException("There are no shapes to draw.");
        var path = studio.SetPicture(name, file, width, height,
            size => BackgroundPainter.Draw(size.Width, size.Height, shapes, keep ? size.Current : null, studio.Folders.Resolve));
        return Show(name, $"Drew {path}. Not saved yet.");
    }

    [McpServerTool(Name = "import_picture", Title = "Import a picture", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Brings a picture from the import folder into the theme, as its background or as a file for an Image widget. Not saved until save_theme.")]
    public IEnumerable<ContentBlock> ImportPicture(
        [Description(ThemeName)] string name,
        [Description("The picture, as list_files shows it under 'Pictures to import'.")] string picture,
        [Description("cover fills the size and crops, contain shows everything and leaves transparent edges, stretch distorts.")] string fit = "cover",
        [Description("Only when it isn't the background: a name for it, such as logo.png.")] string? file = null,
        [Description("Width to fit it to. Needed with file.")] int? width = null,
        [Description("Height to fit it to. Needed with file.")] int? height = null)
    {
        var source = studio.Folders.Picture(picture);
        var path = studio.SetPicture(name, file, width, height, size => BackgroundPainter.Fit(source, size.Width, size.Height, fit));
        return Show(name, $"Imported {picture} as {path}. Not saved yet.");
    }

    [McpServerTool(Name = "save_theme", Title = "Save a theme", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Writes the theme to the themes folder, with its pictures and a preview. Doesn't put it on a display. Replacing a theme that is already there needs overwrite, which is for the user to decide.")]
    public string SaveTheme(
        [Description(ThemeName)] string name,
        [Description("True to replace the files of a theme that is already there. Ask the user first.")] bool overwrite = false)
    {
        var saved = studio.Save(name, overwrite);
        var text = new StringBuilder($"Saved {name}:\n");
        foreach (var file in saved.Files) text.AppendLine("- " + file);
        text.AppendLine().AppendLine("It is not on any display yet. The user can apply it with lcd4linux-theme or the web editor.");
        if (saved.Commands.Count > 0)
        {
            text.AppendLine().AppendLine("Tell the user that lcd4linux runs these commands with its own rights, usually root, while the theme is active:");
            foreach (var command in saved.Commands) text.AppendLine("- " + command);
        }
        return text.ToString();
    }

    [McpServerTool(Name = "discard_changes", Title = "Discard changes", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Forgets the unsaved changes to a theme. A theme that was never saved is gone.")]
    public string DiscardChanges([Description(ThemeName)] string name)
    {
        studio.Discard(name);
        return $"Discarded the unsaved changes to {name}.";
    }

    private IEnumerable<ContentBlock> Show(string name, string? message, double? level = null, int scale = 2) => studio.View(name, view =>
    {
        double sample = RenderedTheme.Level(level);
        using var rendered = studio.Render(view.Theme, sample);
        var bitmap = rendered.Frame.Bitmap;
        scale = Math.Clamp(scale, 1, Math.Clamp(BackgroundPainter.MaxSide / Math.Max(bitmap.Width, bitmap.Height), 1, 4));

        var text = new StringBuilder();
        if (message != null) text.AppendLine(message);
        AddProblems(text, view.Theme, rendered);
        text.Append($"Preview of {name}, {bitmap.Width}x{bitmap.Height}, at sample level {sample:0.#}, enlarged {scale} times:");
        return new ContentBlock[]
        {
            new TextContentBlock { Text = text.ToString() },
            ImageContentBlock.FromBytes(scale == 1 ? rendered.ToPng() : BackgroundPainter.Enlarge(bitmap, scale), Png),
        };
    });

    private void AddProblems(StringBuilder text, Theme theme, RenderedTheme rendered)
    {
        var problems = ThemeProblems.Find(theme, rendered, studio.Now);
        if (problems.Count == 0)
        {
            text.AppendLine("No problems found.");
            return;
        }
        text.AppendLine("Problems:");
        foreach (var problem in problems) text.AppendLine("- " + problem);
    }
}
