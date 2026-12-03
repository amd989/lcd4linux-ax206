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
        public WidgetViewModel(ConfigSection section, ConfigDocument document, UndoRedoManager undo)
        {
            Section = section;
            Properties = new ObservableCollection<PropertyViewModel>(
                section.Entries.Select(e => new PropertyViewModel(e, document, undo)));
            foreach (var p in Properties)
                p.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(PropertyViewModel.Value) && p.IsClass)
                        OnPropertyChanged(nameof(ClassName));
                };
        }

        public ConfigSection Section { get; }
        public string Name => Section.Name;
        public string ClassName => ConfigDocument.Unquote(Section.Find("class")?.Value ?? "?");
        public ObservableCollection<PropertyViewModel> Properties { get; }
    }

    public sealed class PropertyViewModel : ObservableObject
    {
        private static readonly HashSet<string> ColorKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "fcolor", "color", "colorhigh", "colorlow", "background", "debugborder",
        };

        private static readonly HashSet<string> NumericKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "width", "height", "length", "max", "min", "samples", "size", "scale", "start", "sweep",
            "thickness", "valuelow", "valuehigh", "smoothsteps", "fillalpha", "valueblur",
        };

        private static readonly HashSet<string> BooleanKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "reload", "visible", "inverted", "center", "reverse", "smooth", "fillunder",
        };

        private static readonly Dictionary<string, string[]> ChoiceKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            ["align"] = new[] { "L", "C", "R" },
            ["style"] = new[] { "0", "H" },
            ["stroke"] = new[] { "solid", "dashed", "dotted" },
        };

        private static readonly string[] BarDirections = { "E", "W", "N", "S" };
        private static readonly string[] GaugeDirections = { "CW", "CCW" };

        public static readonly string[] Classes = { "Truetype", "Image", "GraphicBar", "Gauge", "Sparkline", "Text", "Bar", "Icon", "Timer", "Keypad", "GPO" };

        private readonly ConfigEntry _entry;
        private readonly ConfigDocument _document;
        private readonly UndoRedoManager _undo;

        public PropertyViewModel(ConfigEntry entry, ConfigDocument document, UndoRedoManager undo)
        {
            _entry = entry;
            _document = document;
            _undo = undo;

            var cls = ConfigDocument.Unquote(entry.Parent?.Find("class")?.Value ?? string.Empty);
            if (Key.Equals("direction", StringComparison.OrdinalIgnoreCase))
                Options = cls.Equals("Gauge", StringComparison.OrdinalIgnoreCase) ? GaugeDirections : BarDirections;
            else if (ChoiceKeys.TryGetValue(Key, out var options))
                Options = options;
            else if (IsClass)
                Options = Classes;

            // Fixed for the lifetime of the row so the editor doesn't swap under the cursor.
            IsNumeric = NumericKeys.Contains(Key) && (Value.Length == 0 || IsNumber(Value));
            IsBoolean = BooleanKeys.Contains(Key) && (Value is "0" or "1" or "");
            IsColor = ColorKeys.Contains(Key);
        }

        public string Key => _entry.Key;

        public string Value
        {
            get => _entry.Value;
            set
            {
                value ??= string.Empty;
                if (_entry.Value == value) return;
                var old = _entry.Value;
                _document.SetValue(_entry, value);
                Refresh();
                _undo.Push(new PropertyChangeAction(this, old, value));
            }
        }

        /// <summary>Re-reads the value after an undo or an edit through another editor.</summary>
        public void Refresh()
        {
            OnPropertyChanged(nameof(Value));
            OnPropertyChanged(nameof(NumericValue));
            OnPropertyChanged(nameof(BooleanValue));
            OnPropertyChanged(nameof(ColorValue));
            OnPropertyChanged(nameof(ColorBrush));
            OnPropertyChanged(nameof(SelectedOption));
        }

        public bool IsClass => Key.Equals("class", StringComparison.OrdinalIgnoreCase);
        public bool IsColor { get; }
        public bool IsNumeric { get; }
        public bool IsBoolean { get; }
        public string[]? Options { get; }
        public bool IsChoice => Options != null;
        public bool IsStandard => !IsColor && !IsNumeric && !IsBoolean && !IsChoice;

        /// <summary>Multi line editor for long expressions.</summary>
        public bool IsExpression => Key.Equals("expression", StringComparison.OrdinalIgnoreCase);

        public string? SelectedOption
        {
            get
            {
                var v = ConfigDocument.Unquote(Value);
                return Options?.FirstOrDefault(o => o.Equals(v, StringComparison.OrdinalIgnoreCase)) ?? v;
            }
            set
            {
                if (value == null || value.Equals(ConfigDocument.Unquote(Value), StringComparison.OrdinalIgnoreCase)) return;
                Value = $"'{value}'";
            }
        }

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

        public IBrush ColorBrush => new SolidColorBrush(ColorValue);

        private static bool IsNumber(string v) =>
            double.TryParse(ConfigDocument.Unquote(v), NumberStyles.Float, CultureInfo.InvariantCulture, out _);
    }
}
