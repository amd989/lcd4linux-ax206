using System.Text;
using System.Text.RegularExpressions;
using ThemeEditor.Models;
using ThemeEditor.Rendering;

namespace ThemeEditor.Mcp;

/// <summary>What a theme looks like now, for a tool to describe.</summary>
/// <param name="Unsaved">True when there are changes that aren't on disk.</param>
public sealed record ThemeView(string Name, string ConfigPath, Theme Theme, bool Unsaved);

/// <param name="Files">What was written, as paths a config would use.</param>
/// <param name="Commands">The commands lcd4linux will run when the theme is applied.</param>
public sealed record SavedTheme(IReadOnlyList<string> Files, IReadOnlyList<string> Commands);

/// <summary>
/// Themes being worked on. Changes stay in memory, and drawn pictures in a
/// temporary folder, until <see cref="Save"/> writes them. One instance serves
/// every client, a call at a time.
/// </summary>
public sealed partial class ThemeStudio(ThemeFolders folders, TimeProvider time) : IDisposable
{
    private const int MaxDrafts = 20;
    private const string PreviewFile = "preview.png";
    private const string BackgroundWidget = "Background";

    /// <summary>Layer for a background: under the default layer 1, with room for frames in between.</summary>
    private const int BackgroundLayer = 2;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Draft> _drafts = new(StringComparer.Ordinal);
    private string? _tempDir;
    private long _pictureVersion;

    private sealed class Draft
    {
        public required string Name { get; init; }
        public required string ConfigPath { get; init; }
        public required Theme Theme { get; set; }

        /// <summary>The config as it was on disk when work started, or null for a theme that isn't there yet.</summary>
        public byte[]? Original { get; init; }

        /// <summary>Unsaved pictures: the path the config uses, and the temporary file.</summary>
        public Dictionary<string, string> Pictures { get; } = new(StringComparer.Ordinal);

        public string Folder => ConfigPath[..ConfigPath.LastIndexOf('/')];
    }

    public ThemeFolders Folders => folders;

    public DateTime Now => time.GetLocalNow().DateTime;

    public IReadOnlyList<(string Name, bool Unsaved)> List()
    {
        lock (_gate)
            return folders.Themes().Select(t => t.Name).Union(_drafts.Keys).Order(StringComparer.OrdinalIgnoreCase)
                .Select(n => (n, _drafts.ContainsKey(n))).ToList();
    }

    /// <summary>Hands the theme to <paramref name="use"/>, with its unsaved changes if there are any.</summary>
    public T View<T>(string name, Func<ThemeView, T> use)
    {
        lock (_gate)
        {
            bool unsaved = _drafts.TryGetValue(name, out var draft);
            draft ??= Open(name);
            return use(new ThemeView(name, draft.ConfigPath, draft.Theme, unsaved));
        }
    }

    /// <summary>Starts an empty theme with a plain background.</summary>
    public void Create(string name, bool portrait, int width, int height, string color)
    {
        if (!HexColor().IsMatch(color)) throw new EditException($"'{color}' isn't a color. Use RRGGBB.");
        if (width is < 64 or > BackgroundPainter.MaxSide || height is < 64 or > BackgroundPainter.MaxSide)
            throw new EditException($"A display has to be between 64 and {BackgroundPainter.MaxSide} pixels wide and high.");
        lock (_gate)
        {
            Add(name, ConfigFor(name, portrait, color), null, draft =>
                SetPicture(draft, null, _ => BackgroundPainter.Draw(width, height,
                    [new Shape("rect", Width: width, Height: height, Fill: color)], null, folders.Resolve), new(width, height)));
        }
    }

    /// <summary>Starts a theme as a copy of another one, with its own copies of the pictures.</summary>
    public void Copy(string name, string from)
    {
        lock (_gate)
        {
            var source = _drafts.TryGetValue(from, out var open) ? open : Open(from);
            Add(name, source.Theme.Document.ToText(), source.Theme, draft =>
            {
                string oldFolder = source.Folder + "/", newFolder = draft.Folder + "/";

                var pictures = folders.Images().Where(p => p.StartsWith(oldFolder, StringComparison.Ordinal) && folders.Resolve(p) != null)
                    .ToDictionary(p => p, p => folders.Resolve(p)!);
                foreach (var (path, file) in source.Pictures) pictures[path] = file;
                pictures.Remove(oldFolder + PreviewFile);
                foreach (var (path, file) in pictures)
                    Stage(draft, newFolder + path[oldFolder.Length..], File.ReadAllBytes(file));

                foreach (var entry in draft.Theme.Widgets.SelectMany(w => w.Entries).Where(e => e.Key.Equals("file", StringComparison.OrdinalIgnoreCase)).ToList())
                    draft.Theme.Document.SetValue(entry, entry.Value.Replace(oldFolder, newFolder, StringComparison.Ordinal));
            });
        }
    }

    /// <summary>Applies the steps, or none of them when one fails.</summary>
    public void Edit(string name, IReadOnlyList<EditOp> steps)
    {
        if (steps.Count == 0) throw new EditException("There are no steps.");
        lock (_gate)
        {
            bool isNew = !_drafts.TryGetValue(name, out var draft);
            draft ??= Open(name);
            Change(draft, steps);
            if (isNew) Keep(draft);
        }
    }

    /// <summary>
    /// Stores a picture with the theme. Without a file name it becomes the
    /// background, and the theme gets a widget that shows it if it has none.
    /// Returns the path a config uses for it.
    /// </summary>
    /// <param name="paint">Makes the PNG for a size, from the file the picture has now, if any.</param>
    public string SetPicture(string name, string? file, int? width, int? height, Func<(int Width, int Height, byte[]? Current), byte[]> paint)
    {
        lock (_gate)
        {
            bool isNew = !_drafts.TryGetValue(name, out var draft);
            draft ??= Open(name);

            var display = DisplayOf(draft.Theme);
            if (file != null && (width == null || height == null))
                throw new EditException("Give the width and height of the picture. Only a background can do without, as it covers the display.");
            var path = SetPicture(draft, file, paint, new(width ?? display.Width, height ?? display.Height));
            if (isNew) Keep(draft);
            return path;
        }
    }

    /// <summary>Writes a theme to its folder. This doesn't put it on a display.</summary>
    public SavedTheme Save(string name, bool overwrite)
    {
        lock (_gate)
        {
            if (!_drafts.TryGetValue(name, out var draft))
                throw new EditException(folders.FindTheme(name) != null ? $"{name} has no unsaved changes." : NoTheme(name));

            var files = draft.Pictures.ToDictionary(p => p.Key, p => File.ReadAllBytes(p.Value), StringComparer.Ordinal);
            using (var rendered = Render(draft.Theme, RenderedTheme.DefaultLevel))
                files[$"{draft.Folder}/{PreviewFile}"] = rendered.ToPng();

            if (draft.Original == null) WriteNew(draft, files);
            else WriteExisting(draft, files, overwrite);

            Drop(draft);
            return new SavedTheme(files.Keys.Append(draft.ConfigPath).ToList(), ThemeProblems.Commands(draft.Theme));
        }
    }

    public void Discard(string name)
    {
        lock (_gate)
        {
            if (!_drafts.TryGetValue(name, out var draft)) throw new EditException($"{name} has no unsaved changes.");
            Drop(draft);
        }
    }

    public RenderedTheme Render(Theme theme, double level)
    {
        DisplayOf(theme);
        return RenderedTheme.Render(theme, level, Now);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _drafts.Clear();
            if (_tempDir != null) TryDelete(_tempDir);
            _tempDir = null;
        }
    }

    // ------------------------------------------------------------------
    // Drafts
    // ------------------------------------------------------------------

    private Draft Open(string name)
    {
        var file = folders.FindTheme(name) ?? throw new EditException(NoTheme(name));
        var loaded = Theme.Load(file.FullPath, folders.DataDir);
        return NewDraft(name, file.ConfigPath, loaded.Document.ToText(), loaded, loaded.ToBytes());
    }

    /// <summary>Starts a new theme and fills it, or leaves nothing behind when that fails.</summary>
    private void Add(string name, string text, Theme? like, Action<Draft> fill)
    {
        if (_drafts.Keys.FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } taken)
            throw new EditException($"There is already an unsaved theme called {taken}.");
        var folder = folders.NewThemeFolder(name);
        var draft = NewDraft(name, $"{folder}/dpf_{name.ToLowerInvariant()}.conf", text, like ?? Theme.FromText("", folders.DataDir), null);
        Keep(draft);
        try
        {
            fill(draft);
        }
        catch
        {
            Drop(draft);
            throw;
        }
    }

    private Draft NewDraft(string name, string configPath, string text, Theme like, byte[]? original)
    {
        Draft? draft = null;
        string? Find(string path) =>
            draft!.Pictures.TryGetValue(path, out var staged) ? staged
            : folders.Resolve(path) is { } full && File.Exists(full) ? full
            : null;
        return draft = new Draft { Name = name, ConfigPath = configPath, Theme = like.WithText(text, Find), Original = original };
    }

    private void Keep(Draft draft)
    {
        if (_drafts.Count >= MaxDrafts)
            throw new EditException($"There are already {MaxDrafts} themes with unsaved changes: {string.Join(", ", _drafts.Keys)}. Save or discard one first.");
        _drafts.Add(draft.Name, draft);
    }

    private void Drop(Draft draft)
    {
        _drafts.Remove(draft.Name);
        if (_tempDir != null) TryDelete(Path.Combine(_tempDir, draft.Name));
    }

    private static string NoTheme(string name) => $"There is no theme called '{name}'. See list_themes.";

    private void Change(Draft draft, IReadOnlyList<EditOp> steps)
    {
        // A failed step leaves a theme half edited, so work on a copy.
        var copy = draft.Theme.WithText(draft.Theme.Document.ToText());
        int step = 0;
        IEnumerable<EditOp> Counted()
        {
            foreach (var op in steps)
            {
                step++;
                yield return op;
            }
        }

        try
        {
            ThemeSteps.Apply(copy, Counted(), RenderedTheme.DefaultLevel, Now);
        }
        catch (Exception ex) when (ex is EditException or InvalidOperationException or ArgumentException)
        {
            throw new EditException($"Step {step} ({steps[step - 1].Op}) failed, so nothing was changed: {ex.Message}");
        }

        try
        {
            copy.ToBytes();
        }
        catch (EncoderFallbackException ex)
        {
            throw new EditException($"Nothing was changed: this config is saved as Latin-1, which has no character for '{ex.CharUnknown}'.");
        }
        draft.Theme = copy;
    }

    // ------------------------------------------------------------------
    // Pictures
    // ------------------------------------------------------------------

    private string SetPicture(Draft draft, string? file, Func<(int Width, int Height, byte[]? Current), byte[]> paint, (int Width, int Height) size)
    {
        var background = file == null ? BackgroundOf(draft.Theme) : null;
        string path;
        if (file != null)
        {
            if (!PictureName().IsMatch(file) || file.Equals(PreviewFile, StringComparison.OrdinalIgnoreCase))
                throw new EditException($"'{file}' can't be a picture name. Use letters, digits, '-' and '_', ending in .png. {PreviewFile} is made when the theme is saved.");
            path = $"{draft.Folder}/{file}";
        }
        else
        {
            // Keep the file the theme already uses, when it is its own and can hold a PNG.
            var used = ConfigDocument.Unquote(background?.Find("file")?.Value ?? "");
            path = used.StartsWith(draft.Folder + "/", StringComparison.Ordinal) && PictureName().IsMatch(used[(draft.Folder.Length + 1)..])
                ? used
                : draft.Folder + "/background.png";
        }

        var current = draft.Theme.ResolvePath(path) is { } existing ? File.ReadAllBytes(existing) : null;
        var png = paint((size.Width, size.Height, current));

        if (file == null)
        {
            if (background == null)
            {
                var name = draft.Theme.UniqueWidgetName(BackgroundWidget);
                Change(draft,
                [
                    new EditOp("add", ClassName: "Image", Name: name, Layer: BackgroundLayer, Row: 1, Col: 1,
                        Properties: new() { ["file"] = $"'{path}'" }),
                ]);
            }
            else if (ConfigDocument.Unquote(background.Find("file")?.Value ?? "") != path)
            {
                Change(draft, [new EditOp("setProperties", Widget: background.Name, Properties: new() { ["file"] = $"'{path}'" })]);
            }
        }
        Stage(draft, path, png);
        return path;
    }

    private void Stage(Draft draft, string path, byte[] png)
    {
        _tempDir ??= Directory.CreateTempSubdirectory("theme-editor-mcp-").FullName;
        // The path is inside the draft's folder and was checked, so it is safe to use under another one.
        var temp = Path.Combine(_tempDir, draft.Name, path[(draft.Folder.Length + 1)..]);
        Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
        File.WriteAllBytes(temp, png);
        // The renderer keeps pictures by time, and two in a row can get the same one.
        File.SetLastWriteTimeUtc(temp, DateTime.UnixEpoch.AddMinutes(++_pictureVersion));
        draft.Pictures[path] = temp;
    }

    /// <summary>The widget that shows a picture over the whole display, if there is one.</summary>
    private ConfigSection? BackgroundOf(Theme theme)
    {
        using var rendered = Render(theme, RenderedTheme.DefaultLevel);
        return rendered.Frame.Widgets.LastOrDefault(w => w.Widget != null &&
            ThemeEditing.ClassName(w.Widget).Equals("Image", StringComparison.OrdinalIgnoreCase) &&
            ThemeEditing.IsBackground(w, rendered.Display))?.Widget;
    }

    private DisplayInfo DisplayOf(Theme theme)
    {
        var display = ThemeRenderer.ReadDisplayInfo(theme, ThemeRenderer.CreateEvaluator(theme, RenderedTheme.DefaultLevel, Now));
        if (display.Width is < 1 or > BackgroundPainter.MaxSide || display.Height is < 1 or > BackgroundPainter.MaxSide)
            throw new EditException($"The theme's display is {display.Width}x{display.Height}, which is too large to draw.");
        return display;
    }

    // ------------------------------------------------------------------
    // Writing
    // ------------------------------------------------------------------

    /// <summary>Builds the folder under a temporary name and renames it, so a theme is there completely or not at all.</summary>
    private void WriteNew(Draft draft, Dictionary<string, byte[]> files)
    {
        folders.NewThemeFolder(draft.Name);
        var target = folders.Resolve(draft.Folder) ?? throw new EditException($"{draft.Folder} is not a folder this server may write.");
        var building = Path.Combine(Path.GetDirectoryName(target)!, $".{draft.Name}.{Path.GetRandomFileName()}");
        try
        {
            foreach (var (path, bytes) in files.Append(new(draft.ConfigPath, draft.Theme.ToBytes())))
            {
                var file = Path.Combine(building, path[(draft.Folder.Length + 1)..]);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, bytes);
            }
            Directory.Move(building, target);
        }
        catch
        {
            TryDelete(building);
            throw;
        }
    }

    private void WriteExisting(Draft draft, Dictionary<string, byte[]> files, bool overwrite)
    {
        var config = folders.Resolve(draft.ConfigPath);
        if (config == null || !File.Exists(config) || !File.ReadAllBytes(config).AsSpan().SequenceEqual(draft.Original))
            throw new EditException($"{draft.ConfigPath} was changed by something else since work on it started, so it was left alone. " +
                "Call discard_changes and make the changes again, or copy your version to a new theme with create_theme.");

        var targets = files.Keys.ToDictionary(p => p, p =>
            folders.Resolve(p) ?? throw new EditException($"{p} is not a file this server may write."));
        if (!overwrite)
            throw new EditException("This would replace " + string.Join(", ", targets.Where(t => File.Exists(t.Value)).Select(t => t.Key).Append(draft.ConfigPath)) +
                ". If the user wants that, call save_theme again with overwrite true. To keep the original, copy it to a new theme with create_theme instead.");

        // The config goes last: until then the old one still works.
        foreach (var (path, target) in targets) Replace(target, files[path]);
        draft.Theme.Save(config);
    }

    private static void Replace(string target, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = Path.Combine(Path.GetDirectoryName(target)!, $".{Path.GetFileName(target)}.{Path.GetRandomFileName()}.tmp");
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, target, overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    private static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Leftovers in the temporary folder do no harm.
        }
    }

    private static string ConfigFor(string name, bool portrait, string color) => $$"""
        # Theme: {{name}}

        Display dpf {
            Driver 'DPF'
            Port 'usb0'
            Font '6x8'
            Foreground 'ffffff'
            Background '000000'
            Basecolor '{{color}}'
            Orientation {{(portrait ? 1 : 0)}}
            Backlight backlight
        }


        Variables {
            backlight 7
            tick 1000
            tack 500
        }


        Layout layout_{{name.ToLowerInvariant()}} {
            Layer 1 {
            }
            Layer 2 {
            }
        }


        Display 'dpf'

        Layout 'layout_{{name.ToLowerInvariant()}}'

        """.ReplaceLineEndings("\n");

    [GeneratedRegex(@"\A[0-9A-Fa-f]{6}\z")]
    private static partial Regex HexColor();

    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9_-]{0,63}\.png\z", RegexOptions.IgnoreCase)]
    private static partial Regex PictureName();
}
