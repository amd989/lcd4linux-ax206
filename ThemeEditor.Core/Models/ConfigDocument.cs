using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ThemeEditor.Models
{
    public enum ConfigLineKind
    {
        Blank,
        Comment,
        Entry,
        SectionOpen,
        SectionClose,
        Invalid,
    }

    /// <summary>
    /// One physical line of an lcd4linux config file. The line is split into
    /// spans so an edit can replace the key or value while keeping indentation,
    /// column alignment and trailing comments exactly as they were.
    /// Invariant: Text == Indent + Key + Separator + Value + Trailing.
    /// </summary>
    public sealed class ConfigLine
    {
        public ConfigLineKind Kind { get; internal set; }
        public string Indent { get; internal set; } = string.Empty;
        public string Key { get; internal set; } = string.Empty;
        public string Separator { get; internal set; } = string.Empty;
        public string Value { get; internal set; } = string.Empty;
        public string Trailing { get; internal set; } = string.Empty;

        public string Text => Indent + Key + Separator + Value + Trailing;

        /// <summary>The line's own terminator as read from the file, or null to use the document's default.</summary>
        public string? Newline { get; internal set; }

        internal static ConfigLine Raw(string text, ConfigLineKind kind) =>
            new() { Kind = kind, Trailing = text };
    }

    public sealed class DocumentChangedEventArgs : EventArgs
    {
        public DocumentChangedEventArgs(bool structural) { Structural = structural; }

        /// <summary>True when sections or entries were added, removed or moved.</summary>
        public bool Structural { get; }
    }

    public readonly record struct LineState(ConfigLineKind Kind, string Indent, string Key, string Separator, string Value, string Trailing);

    /// <summary>The document's lines and their contents at one moment, for undo.</summary>
    public sealed class DocumentSnapshot
    {
        internal DocumentSnapshot(List<(ConfigLine Line, LineState State)> lines) { Lines = lines; }
        internal List<(ConfigLine Line, LineState State)> Lines { get; }
    }

    public abstract class ConfigNode
    {
        public ConfigSection? Parent { get; internal set; }
    }

    public sealed class ConfigEntry : ConfigNode
    {
        internal ConfigEntry(ConfigLine line) { Line = line; }

        public ConfigLine Line { get; }
        public string Key => Line.Key;
        public string Value => Line.Value;
    }

    /// <summary>
    /// A block such as <c>Widget CPU { ... }</c>. The root section of a
    /// document has no open or close line.
    /// </summary>
    public sealed class ConfigSection : ConfigNode
    {
        internal ConfigSection(ConfigLine? openLine) { OpenLine = openLine; }

        public ConfigLine? OpenLine { get; }
        public ConfigLine? CloseLine { get; internal set; }

        /// <summary>Block keyword, for example "Widget", "Layout" or "Layer".</summary>
        public string Type => OpenLine?.Key ?? string.Empty;

        /// <summary>Block name as written, without surrounding quotes.</summary>
        public string Name => OpenLine == null ? string.Empty : ConfigDocument.Unquote(OpenLine.Value);

        internal List<ConfigNode> ChildList { get; } = new();

        public IReadOnlyList<ConfigNode> Children => ChildList;
        public IEnumerable<ConfigEntry> Entries => ChildList.OfType<ConfigEntry>();
        public IEnumerable<ConfigSection> Sections => ChildList.OfType<ConfigSection>();

        public bool Is(string type) => string.Equals(Type, type, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Finds an entry by key. Like lcd4linux (cfg_add), keys are case
        /// insensitive and a later duplicate overrides an earlier one.
        /// </summary>
        public ConfigEntry? Find(string key) =>
            Entries.LastOrDefault(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));

        public IEnumerable<ConfigSection> SectionsOfType(string type) => Sections.Where(s => s.Is(type));
    }

    /// <summary>
    /// Lossless model of an lcd4linux config file. Parsing follows cfg_read()
    /// in cfg.c; serializing an unmodified document returns the input byte for
    /// byte, and edits only touch the lines they change.
    /// </summary>
    public sealed class ConfigDocument
    {
        private List<ConfigLine> _lines = new();
        private readonly Dictionary<ConfigLine, ConfigNode> _nodes = new();
        private string _newline = "\n";
        private bool _trailingNewline;

        public ConfigSection Root { get; } = new(null);
        public IReadOnlyList<ConfigLine> Lines => _lines;
        public List<string> Errors { get; } = new();

        /// <summary>Raised after any edit. Not raised while parsing.</summary>
        public event EventHandler<DocumentChangedEventArgs>? Changed;

        public static ConfigDocument Parse(string text)
        {
            var doc = new ConfigDocument();
            int lf = 0, crlf = 0;

            // Lines end at '\n' only, like fgets() in cfg_read(); a lone '\r'
            // stays part of the line. Every line keeps its own terminator, so a
            // file with mixed LF and CRLF endings saves back byte for byte.
            int start = 0;
            while (start < text.Length)
            {
                int end = text.IndexOf('\n', start);
                if (end < 0)
                {
                    doc._lines.Add(ParseLine(text[start..]));
                    break;
                }

                bool isCrlf = end > start && text[end - 1] == '\r';
                if (isCrlf) crlf++; else lf++;

                var line = ParseLine(text[start..(isCrlf ? end - 1 : end)]);
                line.Newline = isCrlf ? "\r\n" : "\n";
                doc._lines.Add(line);
                start = end + 1;
            }

            doc._trailingNewline = doc._lines.Count > 0 && doc._lines[^1].Newline != null;
            // New lines use whichever ending the file uses most.
            doc._newline = crlf > lf ? "\r\n" : "\n";

            doc.BuildTree();
            return doc;
        }

        public string ToText()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < _lines.Count; i++)
            {
                sb.Append(_lines[i].Text);
                if (i < _lines.Count - 1 || _trailingNewline)
                    sb.Append(_lines[i].Newline ?? _newline);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Rebuilds the section tree from the lines. Nodes are keyed by their
        /// line, so an entry or section keeps its identity across edits and undo.
        /// </summary>
        private void BuildTree()
        {
            Errors.Clear();
            Root.ChildList.Clear();
            var current = Root;

            for (int i = 0; i < _lines.Count; i++)
            {
                var line = _lines[i];
                switch (line.Kind)
                {
                    case ConfigLineKind.Entry:
                        {
                            var entry = (ConfigEntry)GetNode(line, l => new ConfigEntry(l));
                            entry.Parent = current;
                            current.ChildList.Add(entry);
                            break;
                        }
                    case ConfigLineKind.SectionOpen:
                        {
                            var section = (ConfigSection)GetNode(line, l => new ConfigSection(l));
                            section.Parent = current;
                            section.ChildList.Clear();
                            section.CloseLine = null;
                            current.ChildList.Add(section);
                            current = section;
                            break;
                        }
                    case ConfigLineKind.SectionClose:
                        if (current.Parent == null)
                        {
                            Errors.Add($"line {i + 1}: unmatched closing brace");
                        }
                        else
                        {
                            current.CloseLine = line;
                            current = current.Parent;
                        }
                        break;
                    case ConfigLineKind.Invalid:
                        Errors.Add($"line {i + 1}: garbage after '}}'");
                        break;
                }
            }

            if (current != Root)
                Errors.Add($"section '{current.Type} {current.Name}' is never closed");

            // Nodes of removed lines are kept on purpose: undo puts the same
            // line objects back, and they should map to the same nodes again.
        }

        private ConfigNode GetNode(ConfigLine line, Func<ConfigLine, ConfigNode> create)
        {
            if (!_nodes.TryGetValue(line, out var node))
            {
                node = create(line);
                _nodes[line] = node;
            }
            return node;
        }

        // ------------------------------------------------------------------
        // Editing lines in place
        // ------------------------------------------------------------------

        public void SetValue(ConfigEntry entry, string value)
        {
            if (entry.Line.Value == value) return;
            entry.Line.Value = value;
            if (entry.Line.Separator.Length == 0 && value.Length > 0)
                entry.Line.Separator = " ";
            OnChanged(structural: false);
        }

        /// <summary>
        /// Renames a key and keeps the value in the same column when the new
        /// key still fits, so aligned layout blocks stay aligned.
        /// </summary>
        public void SetKey(ConfigEntry entry, string key)
        {
            var line = entry.Line;
            if (line.Key == key) return;
            int valueColumn = line.Key.Length + line.Separator.Length;
            line.Key = key;
            if (line.Value.Length > 0)
                line.Separator = new string(' ', Math.Max(1, valueColumn - key.Length));
            OnChanged(structural: false);
        }

        /// <summary>Renames a section, for example the name in <c>Widget CPU {</c>.</summary>
        public void RenameSection(ConfigSection section, string name)
        {
            var line = section.OpenLine ?? throw new InvalidOperationException("The root section has no name");
            if (line.Value == name) return;
            line.Value = name;
            if (line.Separator.Length == 0) line.Separator = " ";
            OnChanged(structural: true);
        }

        // ------------------------------------------------------------------
        // Structural edits
        // ------------------------------------------------------------------

        /// <summary>Appends an entry at the end of a section, matching the indentation of its siblings.</summary>
        public ConfigEntry AddEntry(ConfigSection section, string key, string value)
        {
            var line = NewEntryLine(section, key, value);
            _lines.Insert(EndIndex(section), line);
            BuildTree();
            OnChanged(structural: true);
            return (ConfigEntry)_nodes[line];
        }

        public void RemoveEntry(ConfigEntry entry)
        {
            _lines.Remove(entry.Line);
            BuildTree();
            OnChanged(structural: true);
        }

        /// <summary>Moves an entry to the end of another section, re-indented to fit there.</summary>
        public void MoveEntry(ConfigEntry entry, ConfigSection target)
        {
            if (entry.Parent == target) return;
            var template = NewEntryLine(target, entry.Key, entry.Value);
            _lines.Remove(entry.Line);
            entry.Line.Indent = template.Indent;
            _lines.Insert(EndIndex(target), entry.Line);
            BuildTree();
            OnChanged(structural: true);
        }

        /// <summary>
        /// Inserts a new section. It goes right after <paramref name="after"/>,
        /// right before <paramref name="before"/>, or at the end of the parent.
        /// Indentation copies an existing section of the same type when there is one.
        /// </summary>
        public ConfigSection AddSection(ConfigSection parent, string type, string name,
            IEnumerable<(string Key, string Value)> entries, ConfigSection? after = null, ConfigSection? before = null)
        {
            var sibling = parent.Sections.FirstOrDefault(s => s.Is(type)) ?? parent.Sections.FirstOrDefault();
            string indent = sibling?.OpenLine?.Indent ?? (parent.OpenLine == null ? string.Empty : parent.OpenLine.Indent + "    ");
            string childIndent = sibling?.Entries.FirstOrDefault()?.Line.Indent ?? indent + "    ";

            var block = new List<ConfigLine>
            {
                new() { Kind = ConfigLineKind.SectionOpen, Indent = indent, Key = type, Separator = name.Length > 0 ? " " : string.Empty, Value = name, Trailing = " {" },
            };
            block.AddRange(entries.Select(e => new ConfigLine
            {
                Kind = ConfigLineKind.Entry, Indent = childIndent, Key = e.Key, Separator = " ", Value = e.Value,
            }));
            block.Add(new ConfigLine { Kind = ConfigLineKind.SectionClose, Indent = indent, Key = "}" });

            int index;
            if (after?.CloseLine != null)
            {
                index = _lines.IndexOf(after.CloseLine) + 1;
                // Follow the file's habit of separating top level blocks with a blank line.
                if (parent == Root && index < _lines.Count && _lines[index].Kind == ConfigLineKind.Blank)
                    block.Insert(0, ConfigLine.Raw(string.Empty, ConfigLineKind.Blank));
            }
            else if (before?.OpenLine != null)
            {
                index = _lines.IndexOf(before.OpenLine);
            }
            else
            {
                index = EndIndex(parent);
                if (parent == Root && index > 0 && _lines[index - 1].Kind != ConfigLineKind.Blank)
                    block.Insert(0, ConfigLine.Raw(string.Empty, ConfigLineKind.Blank));
            }

            _lines.InsertRange(index, block);
            BuildTree();
            OnChanged(structural: true);
            return (ConfigSection)_nodes[block.First(l => l.Kind == ConfigLineKind.SectionOpen)];
        }

        /// <summary>Copies a section's lines verbatim under a new name, right after the original.</summary>
        public ConfigSection DuplicateSection(ConfigSection source, string newName)
        {
            if (source.OpenLine == null || source.CloseLine == null) throw new InvalidOperationException("Only closed sections can be copied");
            int start = _lines.IndexOf(source.OpenLine);
            int end = _lines.IndexOf(source.CloseLine);
            var copy = _lines.GetRange(start, end - start + 1).Select(Clone).ToList();
            copy[0].Value = newName;
            if (end + 1 < _lines.Count && _lines[end + 1].Kind == ConfigLineKind.Blank && source.Parent == Root)
                copy.Insert(0, ConfigLine.Raw(string.Empty, ConfigLineKind.Blank));
            _lines.InsertRange(end + 1, copy);
            BuildTree();
            OnChanged(structural: true);
            return (ConfigSection)_nodes[copy.First(l => l.Kind == ConfigLineKind.SectionOpen)];
        }

        /// <summary>Removes a section and everything in it, plus one now redundant blank line.</summary>
        public void RemoveSection(ConfigSection section)
        {
            if (section.OpenLine == null || section.CloseLine == null) throw new InvalidOperationException("Only closed sections can be removed");
            int start = _lines.IndexOf(section.OpenLine);
            int end = _lines.IndexOf(section.CloseLine);
            bool blankBefore = start > 0 && _lines[start - 1].Kind == ConfigLineKind.Blank;
            bool blankAfter = end + 1 >= _lines.Count || _lines[end + 1].Kind == ConfigLineKind.Blank;
            if (blankBefore && blankAfter) start--;
            _lines.RemoveRange(start, end - start + 1);
            BuildTree();
            OnChanged(structural: true);
        }

        // ------------------------------------------------------------------
        // Snapshots for undo of structural edits
        // ------------------------------------------------------------------

        public DocumentSnapshot Snapshot() =>
            new(_lines.Select(l => (l, new LineState(l.Kind, l.Indent, l.Key, l.Separator, l.Value, l.Trailing))).ToList());

        public void Restore(DocumentSnapshot snapshot)
        {
            _lines = snapshot.Lines.Select(x => x.Line).ToList();
            foreach (var (line, state) in snapshot.Lines)
            {
                line.Kind = state.Kind;
                line.Indent = state.Indent;
                line.Key = state.Key;
                line.Separator = state.Separator;
                line.Value = state.Value;
                line.Trailing = state.Trailing;
            }
            BuildTree();
            OnChanged(structural: true);
        }

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        private ConfigLine NewEntryLine(ConfigSection section, string key, string value)
        {
            var sibling = section.Entries.LastOrDefault();
            string indent;
            string separator = " ";

            if (sibling != null)
            {
                indent = sibling.Line.Indent;
                int column = sibling.Line.Key.Length + sibling.Line.Separator.Length;
                if (column > key.Length && sibling.Line.Separator.Length > 1)
                    separator = new string(' ', column - key.Length);
            }
            else if (section.OpenLine != null)
            {
                indent = section.OpenLine.Indent + "    ";
            }
            else
            {
                indent = string.Empty;
            }

            return new ConfigLine
            {
                Kind = ConfigLineKind.Entry,
                Indent = indent,
                Key = key,
                Separator = separator,
                Value = value,
            };
        }

        /// <summary>Where a new child goes: before the closing brace, or at the end of the file for the root.</summary>
        private int EndIndex(ConfigSection section)
        {
            if (section.CloseLine != null) return _lines.IndexOf(section.CloseLine);
            int index = _lines.Count;
            while (index > 0 && _lines[index - 1].Kind == ConfigLineKind.Blank) index--;
            return index;
        }

        private static ConfigLine Clone(ConfigLine l) => new()
        {
            Kind = l.Kind, Indent = l.Indent, Key = l.Key, Separator = l.Separator, Value = l.Value, Trailing = l.Trailing, Newline = l.Newline,
        };

        private void OnChanged(bool structural) => Changed?.Invoke(this, new DocumentChangedEventArgs(structural));

        // ------------------------------------------------------------------
        // Line parsing, mirroring strip() and cfg_read() in cfg.c
        // ------------------------------------------------------------------

        private static ConfigLine ParseLine(string text)
        {
            int commentStart = FindCommentStart(text);
            string code = commentStart >= 0 ? text[..commentStart] : text;
            string comment = commentStart >= 0 ? text[commentStart..] : string.Empty;

            int start = 0;
            while (start < code.Length && IsBlank(code[start])) start++;
            int end = code.Length;
            while (end > start && char.IsWhiteSpace(code[end - 1])) end--;

            if (start == end)
            {
                var kind = commentStart >= 0 ? ConfigLineKind.Comment : ConfigLineKind.Blank;
                return ConfigLine.Raw(text, kind);
            }

            string indent = code[..start];
            string body = code[start..end];
            string trailing = code[end..] + comment;

            int keyEnd = 0;
            while (keyEnd < body.Length && !IsBlank(body[keyEnd])) keyEnd++;
            int valueStart = keyEnd;
            while (valueStart < body.Length && IsBlank(body[valueStart])) valueStart++;

            string key = body[..keyEnd];
            string separator = body[keyEnd..valueStart];
            string value = body[valueStart..];

            if (key == "}")
            {
                return value.Length == 0
                    ? new ConfigLine { Kind = ConfigLineKind.SectionClose, Indent = indent, Key = key, Trailing = trailing }
                    : ConfigLine.Raw(text, ConfigLineKind.Invalid);
            }

            if (value.EndsWith('{'))
            {
                // Section header: the value without the brace is the name.
                string name = value[..^1];
                int nameEnd = name.Length;
                while (nameEnd > 0 && IsBlank(name[nameEnd - 1])) nameEnd--;
                return new ConfigLine
                {
                    Kind = ConfigLineKind.SectionOpen,
                    Indent = indent,
                    Key = key,
                    Separator = separator,
                    Value = name[..nameEnd],
                    Trailing = name[nameEnd..] + "{" + trailing,
                };
            }

            return new ConfigLine
            {
                Kind = ConfigLineKind.Entry,
                Indent = indent,
                Key = key,
                Separator = separator,
                Value = value,
                Trailing = trailing,
            };
        }

        /// <summary>
        /// True when an entry with this value reads back as the same single
        /// entry, rather than as a comment, a block or more than one line.
        /// </summary>
        public static bool IsValue(string value)
        {
            if (value.AsSpan().IndexOfAny('\n', '\r', '\0') >= 0) return false;
            var line = ParseLine("key " + value);
            return line.Kind == ConfigLineKind.Entry && line.Value == value.Trim();
        }

        /// <summary>Position of a '#' comment outside quotes, or -1.</summary>
        private static int FindCommentStart(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '"' || c == '\'')
                {
                    int close = s.IndexOf(c, i + 1);
                    if (close < 0) return -1;
                    i = close;
                    continue;
                }
                if (c == '#' && (i == 0 || s[i - 1] != '\\'))
                    return i;
            }
            return -1;
        }

        private static bool IsBlank(char c) => c == ' ' || c == '\t';

        /// <summary>Removes one pair of matching single or double quotes.</summary>
        public static string Unquote(string value)
        {
            if (value.Length >= 2 &&
                ((value[0] == '\'' && value[^1] == '\'') || (value[0] == '"' && value[^1] == '"')))
                return value[1..^1];
            return value;
        }
    }
}
