using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ThemeEditor.Models
{
    /// <summary>One widget position inside a layout: <c>X16.Y6 'CPU'</c>.</summary>
    public sealed class LayoutPlacement
    {
        internal LayoutPlacement(ConfigEntry entry, int layer, int row, int col, bool rowColStyle)
        {
            Entry = entry;
            Layer = layer;
            Row = row;
            Col = col;
            RowColStyle = rowColStyle;
        }

        public ConfigEntry Entry { get; }
        public int Layer { get; }

        /// <summary>1-based row as written in the config (lcd4linux draws at Row - 1).</summary>
        public int Row { get; internal set; }

        /// <summary>1-based column as written in the config (lcd4linux draws at Col - 1).</summary>
        public int Col { get; internal set; }

        /// <summary>True for the older <c>Row1.Col1</c> key style.</summary>
        public bool RowColStyle { get; }

        public string WidgetName => ConfigDocument.Unquote(Entry.Value);

        internal string FormatKey(int row, int col)
        {
            // Keep the case the author used for the X/Y or Row/Col letters.
            var key = Entry.Key;
            if (RowColStyle)
            {
                var m = Theme.RowColKey.Match(key);
                return $"{m.Groups[1].Value}{row}.{m.Groups[3].Value}{col}";
            }
            var xy = Theme.XyKey.Match(key);
            return $"{xy.Groups[1].Value}{row}.{xy.Groups[3].Value}{col}";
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

        private Theme(ConfigDocument document, string? filePath, string workspaceRoot, bool hasBom)
        {
            Document = document;
            FilePath = filePath;
            WorkspaceRoot = workspaceRoot;
            HasBom = hasBom;
            Placements = ReadPlacements();
        }

        public ConfigDocument Document { get; }
        public string? FilePath { get; set; }
        public string WorkspaceRoot { get; }
        public bool HasBom { get; }
        public List<LayoutPlacement> Placements { get; }

        public static Theme Load(string filePath)
        {
            var bytes = File.ReadAllBytes(filePath);
            bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            var text = new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
            return new Theme(ConfigDocument.Parse(text), filePath, FindWorkspaceRoot(filePath), bom);
        }

        public static Theme FromText(string text, string workspaceRoot) =>
            new(ConfigDocument.Parse(text), null, workspaceRoot, false);

        public void Save(string filePath)
        {
            var bytes = new UTF8Encoding(HasBom).GetPreamble()
                .Concat(new UTF8Encoding(false).GetBytes(Document.ToText()))
                .ToArray();
            // Write to a temp file first so a failed write never truncates the theme.
            var temp = filePath + ".tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, filePath, overwrite: true);
            FilePath = filePath;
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

        // ------------------------------------------------------------------
        // Sections
        // ------------------------------------------------------------------

        public ConfigSection? Variables => Document.Root.SectionsOfType("Variables").LastOrDefault();

        public ConfigSection? Display => SelectSection("Display");

        public ConfigSection? Layout => SelectSection("Layout");

        public IEnumerable<ConfigSection> Widgets => Document.Root.SectionsOfType("Widget");

        public ConfigSection? FindWidget(string name) =>
            Widgets.LastOrDefault(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Picks the section named by the top level <c>Display</c> or
        /// <c>Layout</c> key, falling back to the first one in the file.
        /// </summary>
        private ConfigSection? SelectSection(string type)
        {
            var candidates = Document.Root.SectionsOfType(type).ToList();
            var selector = Document.Root.Find(type);
            if (selector != null)
            {
                var wanted = ConfigDocument.Unquote(selector.Value.Trim());
                var match = candidates.LastOrDefault(s => string.Equals(s.Name, wanted, StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;
            }
            return candidates.FirstOrDefault();
        }

        // ------------------------------------------------------------------
        // Layout placements (mirrors layout_init() in layout.c)
        // ------------------------------------------------------------------

        private List<LayoutPlacement> ReadPlacements()
        {
            var result = new List<LayoutPlacement>();
            var layout = Layout;
            if (layout == null) return result;

            foreach (var node in layout.Children)
            {
                if (node is ConfigSection layer && layer.Is("Layer") && int.TryParse(layer.Name, out int layerIndex))
                {
                    foreach (var entry in layer.Entries)
                        AddPlacement(result, entry, layerIndex);
                }
                else if (node is ConfigEntry entry && RowColKey.IsMatch(entry.Key))
                {
                    // Old style "Row1.Col1" directly inside the layout is layer 1.
                    AddPlacement(result, entry, 1);
                }
            }
            return result;
        }

        private static void AddPlacement(List<LayoutPlacement> result, ConfigEntry entry, int layer)
        {
            var xy = XyKey.Match(entry.Key);
            if (xy.Success)
            {
                result.Add(new LayoutPlacement(entry, layer, int.Parse(xy.Groups[2].Value), int.Parse(xy.Groups[4].Value), false));
                return;
            }
            var rc = RowColKey.Match(entry.Key);
            if (rc.Success)
                result.Add(new LayoutPlacement(entry, layer, int.Parse(rc.Groups[2].Value), int.Parse(rc.Groups[4].Value), true));
        }

        public void MovePlacement(LayoutPlacement placement, int row, int col)
        {
            row = Math.Max(1, row);
            col = Math.Max(1, col);
            if (placement.Row == row && placement.Col == col) return;
            placement.Row = row;
            placement.Col = col;
            Document.SetKey(placement.Entry, placement.FormatKey(row, col));
        }
    }
}
