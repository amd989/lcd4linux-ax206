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

        internal static ConfigLine Raw(string text, ConfigLineKind kind) =>
            new() { Kind = kind, Trailing = text };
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
        private readonly List<ConfigLine> _lines = new();
        private string _newline = "\n";
        private bool _trailingNewline;

        public ConfigSection Root { get; } = new(null);
        public IReadOnlyList<ConfigLine> Lines => _lines;
        public List<string> Errors { get; } = new();

        /// <summary>Raised after any edit. Not raised while parsing.</summary>
        public event EventHandler? Changed;

        public static ConfigDocument Parse(string text)
        {
            var doc = new ConfigDocument();
            doc._newline = text.Contains("\r\n") ? "\r\n" : "\n";

            var raw = text.Split('\n');
            doc._trailingNewline = raw.Length > 0 && raw[^1].Length == 0;
            int count = doc._trailingNewline ? raw.Length - 1 : raw.Length;

            var current = doc.Root;
            for (int i = 0; i < count; i++)
            {
                var lineText = raw[i];
                if (lineText.EndsWith('\r')) lineText = lineText[..^1];

                var line = ParseLine(lineText);
                doc._lines.Add(line);

                switch (line.Kind)
                {
                    case ConfigLineKind.Entry:
                        current.ChildList.Add(new ConfigEntry(line) { Parent = current });
                        break;
                    case ConfigLineKind.SectionOpen:
                        var section = new ConfigSection(line) { Parent = current };
                        current.ChildList.Add(section);
                        current = section;
                        break;
                    case ConfigLineKind.SectionClose:
                        if (current.Parent == null)
                        {
                            doc.Errors.Add($"line {i + 1}: unmatched closing brace");
                            line.Kind = ConfigLineKind.Invalid;
                        }
                        else
                        {
                            current.CloseLine = line;
                            current = current.Parent;
                        }
                        break;
                    case ConfigLineKind.Invalid:
                        doc.Errors.Add($"line {i + 1}: garbage after '}}'");
                        break;
                }
            }

            if (current != doc.Root)
                doc.Errors.Add($"section '{current.Type} {current.Name}' is never closed");

            return doc;
        }

        public string ToText()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < _lines.Count; i++)
            {
                if (i > 0) sb.Append(_newline);
                sb.Append(_lines[i].Text);
            }
            if (_trailingNewline) sb.Append(_newline);
            return sb.ToString();
        }

        // ------------------------------------------------------------------
        // Editing
        // ------------------------------------------------------------------

        public void SetValue(ConfigEntry entry, string value)
        {
            if (entry.Line.Value == value) return;
            entry.Line.Value = value;
            if (entry.Line.Separator.Length == 0 && value.Length > 0)
                entry.Line.Separator = " ";
            OnChanged();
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
            OnChanged();
        }

        /// <summary>Appends an entry at the end of a section, matching the indentation of its siblings.</summary>
        public ConfigEntry AddEntry(ConfigSection section, string key, string value)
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

            var line = new ConfigLine
            {
                Kind = ConfigLineKind.Entry,
                Indent = indent,
                Key = key,
                Separator = separator,
                Value = value,
            };

            int index;
            if (section.CloseLine != null)
            {
                index = _lines.IndexOf(section.CloseLine);
            }
            else
            {
                // Root section: append after the last non blank line.
                index = _lines.Count;
                while (index > 0 && _lines[index - 1].Kind == ConfigLineKind.Blank) index--;
            }
            _lines.Insert(index, line);

            var entry = new ConfigEntry(line) { Parent = section };
            section.ChildList.Add(entry);
            OnChanged();
            return entry;
        }

        public void RemoveEntry(ConfigEntry entry)
        {
            _lines.Remove(entry.Line);
            entry.Parent?.ChildList.Remove(entry);
            OnChanged();
        }

        private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);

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
