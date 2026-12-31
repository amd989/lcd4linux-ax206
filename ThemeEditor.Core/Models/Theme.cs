using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ThemeEditor.Models
{
    /// <summary>
    /// One widget position inside a layout: <c>X16.Y6 'CPU'</c>. Row, column
    /// and layer are read from the config line every time, so they stay right
    /// after edits and undo.
    /// </summary>
    public sealed class LayoutPlacement
    {
        internal LayoutPlacement(ConfigEntry entry) { Entry = entry; }

        public ConfigEntry Entry { get; }

        /// <summary>Layer from the enclosing <c>Layer N</c> block; old style Row/Col keys directly in the layout are layer 1.</summary>
        public int Layer =>
            Entry.Parent is { } p && p.Is("Layer") && int.TryParse(p.Name, out int layer) ? layer : 1;

        /// <summary>1-based row as written in the config (lcd4linux draws at Row - 1).</summary>
        public int Row => ParseKey().Row;

        /// <summary>1-based column as written in the config (lcd4linux draws at Col - 1).</summary>
        public int Col => ParseKey().Col;

        /// <summary>True for the older <c>Row1.Col1</c> key style.</summary>
        public bool RowColStyle => Theme.RowColKey.IsMatch(Entry.Key);

        public string WidgetName => ConfigDocument.Unquote(Entry.Value);

        private (int Row, int Col) ParseKey()
        {
            var m = Theme.XyKey.Match(Entry.Key);
            if (!m.Success) m = Theme.RowColKey.Match(Entry.Key);
            return m.Success ? (int.Parse(m.Groups[2].Value), int.Parse(m.Groups[4].Value)) : (1, 1);
        }

        internal string FormatKey(int row, int col)
        {
            // Keep the case the author used for the X/Y or Row/Col letters.
            var m = Theme.XyKey.Match(Entry.Key);
            if (!m.Success) m = Theme.RowColKey.Match(Entry.Key);
            return $"{m.Groups[1].Value}{row}.{m.Groups[3].Value}{col}";
        }
    }

    /// <summary>
    /// An lcd4linux theme: the config document plus the pieces the editor
    /// cares about (selected display, selected layout, widgets, placements).
    /// </summary>
    public sealed class Theme
    {
        internal static readonly Regex XyKey = new(@"^([Xx])(\d+)\.([Yy])(\d+)$", RegexOptions.Compiled);
        internal static readonly Regex RowColKey = new(@"^([Rr]ow)(\d+)\.([Cc]ol)(\d+)$", RegexOptions.Compiled);

        /// <summary>Allowed section names, from validchars() in cfg.c.</summary>
        public static readonly Regex ValidName = new(@"^[A-Za-z0-9_][A-Za-z0-9_.\-]*$", RegexOptions.Compiled);

        private readonly Dictionary<ConfigEntry, LayoutPlacement> _placementCache = new();

        private Theme(ConfigDocument document, string? filePath, string workspaceRoot, bool hasBom)
        {
            Document = document;
            FilePath = filePath;
            WorkspaceRoot = workspaceRoot;
            HasBom = hasBom;
            ReadPlacements();
            // Subscribed before any view model, so placements are current when they react.
            Document.Changed += (_, e) => { if (e.Structural) ReadPlacements(); };
        }

        public ConfigDocument Document { get; }
        public string? FilePath { get; set; }
        public string WorkspaceRoot { get; }
        public bool HasBom { get; }

        /// <summary>
        /// Finds the files a config names, instead of looking them up as
        /// lcd4linux would. A server that renders configs it didn't write uses
        /// this to keep reads inside its own folders.
        /// </summary>
        public Func<string, string?>? FileResolver { get; init; }

        public List<LayoutPlacement> Placements { get; } = new();

        /// <summary>
        /// Encoding the file was read with: UTF-8 when its bytes are valid UTF-8,
        /// otherwise Latin-1 (lcd4linux itself just passes bytes through, and older
        /// themes use Latin-1 for characters such as the degree sign).
        /// </summary>
        public Encoding Encoding { get; private set; } = StrictUtf8;

        private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
        private static readonly Encoding StrictLatin1 =
            Encoding.GetEncoding("iso-8859-1", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

        public static Theme Load(string filePath) => Load(filePath, FindWorkspaceRoot(filePath));

        /// <summary>
        /// Loads a theme whose relative paths resolve against <paramref name="workspaceRoot"/>,
        /// for a config that lives away from its fonts and images, such as
        /// /etc/lcd4linux/lcd4linux.conf run from /usr/share/lcd4linux.
        /// </summary>
        public static Theme Load(string filePath, string workspaceRoot)
        {
            var bytes = File.ReadAllBytes(filePath);
            bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            int offset = bom ? 3 : 0;

            Encoding encoding = StrictUtf8;
            string text;
            try
            {
                text = StrictUtf8.GetString(bytes, offset, bytes.Length - offset);
            }
            catch (DecoderFallbackException) when (!bom)
            {
                // Every byte is a valid Latin-1 character, so this never fails and
                // encoding back gives the original bytes.
                encoding = StrictLatin1;
                text = StrictLatin1.GetString(bytes);
            }

            return new Theme(ConfigDocument.Parse(text), filePath, workspaceRoot, bom) { Encoding = encoding };
        }

        public static Theme FromText(string text, string workspaceRoot) =>
            new(ConfigDocument.Parse(text), null, workspaceRoot, false);

        /// <summary>
        /// A theme with new text that saves like this one: same file, workspace,
        /// byte order mark and encoding (a Latin-1 file stays Latin-1).
        /// </summary>
        public Theme WithText(string text, Func<string, string?>? fileResolver = null) =>
            new(ConfigDocument.Parse(text), FilePath, WorkspaceRoot, HasBom) { Encoding = Encoding, FileResolver = fileResolver ?? FileResolver };

        /// <summary>
        /// The bytes <see cref="Save"/> writes. Throws EncoderFallbackException for a
        /// character a Latin-1 file can't hold, rather than silently writing '?'.
        /// </summary>
        public byte[] ToBytes() =>
            new UTF8Encoding(HasBom).GetPreamble()
                .Concat(Encoding.GetBytes(Document.ToText()))
                .ToArray();

        /// <summary>
        /// Saves atomically. When <paramref name="filePath"/> is a symlink (such as
        /// /etc/lcd4linux.conf pointing into themes/) the link's target is written,
        /// and on Unix the file keeps its permission bits: a config can hold passwords,
        /// and lcd4linux refuses one that group or others can write to.
        /// </summary>
        public void Save(string filePath)
        {
            var bytes = ToBytes();
            var target = ResolveFinalTarget(filePath);

            // Write to a temp file next to the target so the final move is an
            // atomic rename and a failed write never truncates the theme.
            var temp = Path.Combine(Path.GetDirectoryName(target) ?? ".",
                "." + Path.GetFileName(target) + "." + Path.GetRandomFileName() + ".tmp");
            try
            {
                File.WriteAllBytes(temp, bytes);
            }
            catch (UnauthorizedAccessException)
            {
                // No right to create files in the folder, only to write this one: the Mac App
                // Store build's sandbox when only the file was granted, or a writable config in
                // a folder owned by root. Writing in place is the only way left.
                File.WriteAllBytes(target, bytes);
                FilePath = filePath;
                return;
            }
            try
            {
                if (!OperatingSystem.IsWindows() && File.Exists(target))
                    File.SetUnixFileMode(temp, File.GetUnixFileMode(target));
                File.Move(temp, target, overwrite: true);
            }
            catch
            {
                try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
            FilePath = filePath;
        }

        private static string ResolveFinalTarget(string path)
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.LinkTarget == null) return path;
            return info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path;
        }

        /// <summary>
        /// lcd4linux resolves relative paths (fonts, images) against its
        /// working directory, which is the folder that holds <c>themes/</c>.
        /// </summary>
        public static string FindWorkspaceRoot(string filePath)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
            var start = dir;
            while (!string.IsNullOrEmpty(dir))
            {
                if (Directory.Exists(Path.Combine(dir, "themes")) || Directory.Exists(Path.Combine(dir, "fonts")))
                    return dir;
                dir = Path.GetDirectoryName(dir);
            }
            return start ?? Environment.CurrentDirectory;
        }

        /// <summary>Resolves a path from the config the way lcd4linux would, with a fallback next to the theme.</summary>
        public string? ResolvePath(string relative)
        {
            if (string.IsNullOrWhiteSpace(relative)) return null;
            if (FileResolver != null) return FileResolver(relative);
            if (Path.IsPathRooted(relative) && File.Exists(relative)) return relative;

            var candidate = Path.Combine(WorkspaceRoot, relative);
            if (File.Exists(candidate)) return candidate;

            if (FilePath != null)
            {
                var dir = Path.GetDirectoryName(FilePath)!;
                candidate = Path.Combine(dir, relative);
                if (File.Exists(candidate)) return candidate;
                candidate = Path.Combine(dir, Path.GetFileName(relative));
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        /// <summary>Turns a picked file into the path lcd4linux expects: relative to the workspace when possible.</summary>
        public string ToConfigPath(string fullPath)
        {
            var relative = Path.GetRelativePath(WorkspaceRoot, fullPath);
            if (relative.StartsWith("..") || Path.IsPathRooted(relative)) return fullPath.Replace('\\', '/');
            return relative.Replace('\\', '/');
        }

        // ------------------------------------------------------------------
        // Sections
        // ------------------------------------------------------------------

        public ConfigSection? Variables => Document.Root.SectionsOfType("Variables").LastOrDefault();

        public ConfigSection? Display => SelectSection("Display");

        public ConfigSection? Layout => SelectSection("Layout");

        /// <summary>The second display that shows a copy of the first, named by the top level <c>Mirror</c> key.</summary>
        public ConfigSection? Mirror => FindSection("Display", Document.Root.Find("Mirror"));

        public IEnumerable<ConfigSection> Widgets => Document.Root.SectionsOfType("Widget");

        public ConfigSection? FindWidget(string name) =>
            Widgets.LastOrDefault(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Picks the section named by the top level <c>Display</c> or
        /// <c>Layout</c> key, falling back to the first one in the file.
        /// </summary>
        private ConfigSection? SelectSection(string type)
        {
            return FindSection(type, Document.Root.Find(type)) ?? Document.Root.SectionsOfType(type).FirstOrDefault();
        }

        private ConfigSection? FindSection(string type, ConfigEntry? selector)
        {
            if (selector == null) return null;
            var wanted = ConfigDocument.Unquote(selector.Value.Trim());
            return Document.Root.SectionsOfType(type)
                .LastOrDefault(s => string.Equals(s.Name, wanted, StringComparison.OrdinalIgnoreCase));
        }

        // ------------------------------------------------------------------
        // Layout placements (mirrors layout_init() in layout.c)
        // ------------------------------------------------------------------

        private void ReadPlacements()
        {
            Placements.Clear();
            var live = new HashSet<ConfigEntry>();
            var layout = Layout;
            if (layout != null)
            {
                foreach (var node in layout.Children)
                {
                    if (node is ConfigSection layer && layer.Is("Layer") && int.TryParse(layer.Name, out _))
                    {
                        foreach (var entry in layer.Entries)
                            if (XyKey.IsMatch(entry.Key) || RowColKey.IsMatch(entry.Key))
                                Placements.Add(GetPlacement(entry, live));
                    }
                    else if (node is ConfigEntry entry && RowColKey.IsMatch(entry.Key))
                    {
                        // Old style "Row1.Col1" directly inside the layout is layer 1.
                        Placements.Add(GetPlacement(entry, live));
                    }
                }
            }
        }

        private LayoutPlacement GetPlacement(ConfigEntry entry, HashSet<ConfigEntry> live)
        {
            live.Add(entry);
            if (!_placementCache.TryGetValue(entry, out var p))
                _placementCache[entry] = p = new LayoutPlacement(entry);
            return p;
        }

        public void MovePlacement(LayoutPlacement placement, int row, int col)
        {
            row = Math.Max(1, row);
            col = Math.Max(1, col);
            if (placement.Row == row && placement.Col == col) return;
            Document.SetKey(placement.Entry, placement.FormatKey(row, col));
        }

        // ------------------------------------------------------------------
        // Structural edits that keep widgets and layout in sync
        // ------------------------------------------------------------------

        /// <summary>A free widget name based on <paramref name="baseName"/>: CPU, CPU_2, CPU_3...</summary>
        public string UniqueWidgetName(string baseName)
        {
            baseName = Regex.Replace(baseName, @"[^A-Za-z0-9_.\-]", "_");
            if (baseName.Length == 0 || !ValidName.IsMatch(baseName)) baseName = "Widget";
            var stem = Regex.Replace(baseName, @"_\d+$", string.Empty);
            if (FindWidget(baseName) == null) return baseName;
            for (int i = 2; ; i++)
            {
                var candidate = $"{stem}_{i}";
                if (FindWidget(candidate) == null) return candidate;
            }
        }

        /// <summary>Adds a widget block after the last existing widget.</summary>
        public ConfigSection AddWidget(string name, IEnumerable<(string Key, string Value)> entries)
        {
            var last = Widgets.LastOrDefault();
            return Document.AddSection(Document.Root, "Widget", name, entries, after: last,
                before: last == null ? Document.Root.Sections.FirstOrDefault(s => s.Is("Layout")) : null);
        }

        public ConfigSection DuplicateWidget(ConfigSection widget, string newName) =>
            Document.DuplicateSection(widget, newName);

        /// <summary>Places a widget on a layer of the active layout, creating the layout or layer when needed.</summary>
        public LayoutPlacement AddPlacement(string widgetName, int layer, int row, int col)
        {
            var layerSection = EnsureLayer(layer);
            // Match the key style the theme already uses.
            var sample = Placements.FirstOrDefault(p => !p.RowColStyle);
            string x = "X", y = "Y";
            if (sample != null)
            {
                var m = XyKey.Match(sample.Entry.Key);
                x = m.Groups[1].Value;
                y = m.Groups[3].Value;
            }
            var entry = Document.AddEntry(layerSection, $"{x}{Math.Max(1, row)}.{y}{Math.Max(1, col)}", $"'{widgetName}'");
            return Placements.First(p => p.Entry == entry);
        }

        public void RemovePlacement(LayoutPlacement placement) => Document.RemoveEntry(placement.Entry);

        public void RemoveWidget(ConfigSection widget) => Document.RemoveSection(widget);

        /// <summary>True when any layout (not just the active one) places the widget.</summary>
        public bool IsPlaced(string widgetName) =>
            AllLayoutEntries().Any(e => string.Equals(ConfigDocument.Unquote(e.Value), widgetName, StringComparison.OrdinalIgnoreCase));

        /// <summary>Renames a widget and every layout entry that refers to it.</summary>
        public void RenameWidget(ConfigSection widget, string newName)
        {
            var oldName = widget.Name;
            var references = AllLayoutEntries()
                .Where(e => string.Equals(ConfigDocument.Unquote(e.Value), oldName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            Document.RenameSection(widget, newName);
            foreach (var entry in references)
            {
                var v = entry.Value;
                char q = v.Length > 0 && (v[0] == '\'' || v[0] == '"') ? v[0] : '\'';
                Document.SetValue(entry, $"{q}{newName}{q}");
            }
        }

        /// <summary>Moves a placement into another layer block, creating it when needed.</summary>
        public void SetPlacementLayer(LayoutPlacement placement, int layer)
        {
            if (placement.Layer == layer && placement.Entry.Parent?.Is("Layer") == true) return;
            var target = EnsureLayer(layer);
            Document.MoveEntry(placement.Entry, target);
        }

        private IEnumerable<ConfigEntry> AllLayoutEntries() =>
            Document.Root.SectionsOfType("Layout").SelectMany(l =>
                l.Entries.Concat(l.SectionsOfType("Layer").SelectMany(s => s.Entries)))
            .Where(e => XyKey.IsMatch(e.Key) || RowColKey.IsMatch(e.Key));

        private ConfigSection EnsureLayer(int layer)
        {
            var layout = Layout ?? Document.AddSection(Document.Root, "Layout", "layout", Array.Empty<(string, string)>());
            var existing = layout.SectionsOfType("Layer").FirstOrDefault(s => int.TryParse(s.Name, out int n) && n == layer);
            if (existing != null) return existing;

            // Keep layer blocks in numeric order.
            var next = layout.SectionsOfType("Layer")
                .Where(s => int.TryParse(s.Name, out int n) && n > layer)
                .OrderBy(s => int.Parse(s.Name))
                .FirstOrDefault();
            return Document.AddSection(layout, "Layer", layer.ToString(), Array.Empty<(string, string)>(), before: next);
        }
    }
}
