using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using ThemeEditor.Models;
using ThemeEditor.Rendering;

namespace ThemeEditor.ViewModels
{
    /// <summary>A <c>Widget Name { ... }</c> block and its editable properties.</summary>
    public sealed partial class WidgetViewModel : ObservableObject
    {
        private readonly ConfigDocument _document;
        private readonly UndoRedoManager _undo;
        private string _className = string.Empty;

        public WidgetViewModel(ConfigSection section, ConfigDocument document, UndoRedoManager undo)
        {
            Section = section;
            _document = document;
            _undo = undo;
            Sync();
        }

        public ConfigSection Section { get; }
        public string Name => Section.Name;
        public string ClassName => ConfigDocument.Unquote(Section.Find("class")?.Value ?? "?");
        public ObservableCollection<PropertyViewModel> Properties { get; } = new();

        /// <summary>Properties this class understands that the widget doesn't set yet.</summary>
        public ObservableCollection<PropertyDefinition> MissingProperties { get; } = new();

        public bool HasMissingProperties => MissingProperties.Count > 0;

        /// <summary>Re-reads entries after a structural change, keeping existing rows.</summary>
        public void Sync()
        {
            var existing = Properties.ToDictionary(p => p.Entry);
            var entries = Section.Entries.ToList();
            bool classChanged = _className != ClassName;
            _className = ClassName;

            if (classChanged || entries.Count != Properties.Count || entries.Where((e, i) => Properties[i].Entry != e).Any())
            {
                Properties.Clear();
                foreach (var e in entries)
                    Properties.Add(!classChanged && existing.TryGetValue(e, out var p) ? p : new PropertyViewModel(e, _document, _undo, ClassName));
            }
            else
            {
                foreach (var p in Properties) p.Refresh();
            }

            MissingProperties.Clear();
            foreach (var def in WidgetSchema.For(ClassName))
                if (!entries.Any(e => e.Key.Equals(def.Key, StringComparison.OrdinalIgnoreCase)))
                    MissingProperties.Add(def);

            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(ClassName));
            OnPropertyChanged(nameof(HasMissingProperties));
        }

        public void RefreshValues()
        {
            foreach (var p in Properties) p.Refresh();
            if (_className != ClassName) Sync();
        }
    }

    public sealed partial class PropertyViewModel : ObservableObject
    {
        private readonly ConfigDocument _document;
        private readonly UndoRedoManager _undo;

        public PropertyViewModel(ConfigEntry entry, ConfigDocument document, UndoRedoManager undo, string className)
        {
            Entry = entry;
            _document = document;
            _undo = undo;
            Definition = WidgetSchema.Find(className, entry.Key);

            var kind = Definition?.Kind ?? Guess(entry.Key);
            // A number field that holds an expression (for example "update tick") stays a text field.
            if (kind == PropertyKind.Number && Value.Length > 0 && !IsNumber(Value)) kind = PropertyKind.Text;
            if (kind == PropertyKind.Boolean && Value is not ("0" or "1" or "")) kind = PropertyKind.Text;
            Kind = kind;

            // A value the list doesn't know (an expression, or an alias such as align 'M')
            // gets its own entry, so the dropdown still shows what the file says.
            var current = ConfigDocument.Unquote(Value);
            Options = Definition?.Options is { } defined && current.Length > 0 && !defined.Any(o => Matches(o, current))
                ? defined.Append(new ChoiceOption(current, current)).ToArray()
                : Definition?.Options;
        }

        public ConfigEntry Entry { get; }
        public PropertyDefinition? Definition { get; }
        public PropertyKind Kind { get; }

        public string Key => Entry.Key;
        public string Description => Definition?.Description ?? "Not a property this widget class reads.";
        public bool IsKnown => Definition != null;

        public string Value
        {
            get => Entry.Value;
            set
            {
                value ??= string.Empty;
                if (Entry.Value == value) return;
                var old = Entry.Value;
                _document.SetValue(Entry, value);
                Refresh();
                _undo.Push(new PropertyChangeAction(this, old, value));
            }
        }

        /// <summary>Live result of the expression, shown under the editor.</summary>
        [ObservableProperty] private string? _previewText;

        /// <summary>Re-reads the value after an undo or an edit through another editor.</summary>
        public void Refresh()
        {
            OnPropertyChanged(nameof(Value));
            OnPropertyChanged(nameof(NumericValue));
            OnPropertyChanged(nameof(BooleanValue));
            OnPropertyChanged(nameof(ColorValue));
            OnPropertyChanged(nameof(SelectedOption));
        }

        public bool IsClass => Kind == PropertyKind.Class;
        public bool IsColor => Kind == PropertyKind.Color;
        public bool IsNumeric => Kind == PropertyKind.Number;
        public bool IsBoolean => Kind == PropertyKind.Boolean;
        public bool IsChoice => Kind is PropertyKind.Choice or PropertyKind.Class;
        public bool IsExpression => Kind == PropertyKind.Expression;
        public bool IsFile => Kind is PropertyKind.Font or PropertyKind.ImageFile;
        public bool IsStandard => Kind is PropertyKind.Text;
        public bool CanRemove => !IsClass;
        /// <summary>Choices for the dropdown: labels on screen, values in the file.</summary>
        public ChoiceOption[]? Options { get; }

        public ChoiceOption? SelectedOption
        {
            get
            {
                var v = ConfigDocument.Unquote(Value);
                return Options?.FirstOrDefault(o => Matches(o, v));
            }
            set
            {
                if (value == null || Matches(value, ConfigDocument.Unquote(Value))) return;
                Value = $"'{value.Value}'";
            }
        }

        private static bool Matches(ChoiceOption option, string value) =>
            option.Value.Equals(value, StringComparison.OrdinalIgnoreCase);

        public bool BooleanValue
        {
            get => ConfigDocument.Unquote(Value) == "1";
            set => Value = value ? "1" : "0";
        }

        public decimal? NumericValue
        {
            get => decimal.TryParse(ConfigDocument.Unquote(Value), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
            set
            {
                if (value.HasValue)
                    Value = value.Value.ToString(value.Value == decimal.Truncate(value.Value) ? "0" : "0.###", CultureInfo.InvariantCulture);
            }
        }

        public Color ColorValue
        {
            get
            {
                if (!LcdColor.LooksLikeColor(Value)) return Colors.White;
                var c = LcdColor.ParseWidgetColor(Value);
                return Color.FromArgb(c.Alpha, c.Red, c.Green, c.Blue);
            }
            set => Value = $"'{LcdColor.FormatWidgetColor(value.R, value.G, value.B, value.A)}'";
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
