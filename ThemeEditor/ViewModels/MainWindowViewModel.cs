using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiaSharp;
using ThemeEditor.Models;
using ThemeEditor.Rendering;

namespace ThemeEditor.ViewModels
{
    public sealed class LayerGroupViewModel
    {
        public LayerGroupViewModel(int layer, IEnumerable<PlacementViewModel> items)
        {
            Layer = layer;
            Items = new ObservableCollection<PlacementViewModel>(items);
        }

        public int Layer { get; }
        public string Header => Layer == 0 ? "Layer 0 (top)" : $"Layer {Layer}";
        public ObservableCollection<PlacementViewModel> Items { get; }
    }

    public partial class MainWindowViewModel : ObservableObject
    {
        private readonly ThemeRenderer _renderer = new();
        private readonly Dictionary<ConfigSection, WidgetViewModel> _widgetViewModels = new();
        private readonly Dictionary<LayoutPlacement, PlacementViewModel> _itemCache = new();
        private readonly DispatcherTimer _clock;
        private Theme? _theme;
        private string _savedText = string.Empty;
        private bool _renderQueued;
        private bool _syncingSelection;

        public MainWindowViewModel()
        {
            UndoManager.StateChanged += (_, _) =>
            {
                UndoCommand.NotifyCanExecuteChanged();
                RedoCommand.NotifyCanExecuteChanged();
            };

            // Keeps clock widgets current; cached renders make this cheap.
            _clock = new DispatcherTimer(TimeSpan.FromSeconds(20), DispatcherPriority.Background, (_, _) => QueueRender());
            _clock.Start();

            Interaction = new CanvasInteraction(this);
        }

        public UndoRedoManager UndoManager { get; } = new();

        /// <summary>Mouse gestures on the display.</summary>
        public CanvasInteraction Interaction { get; }

        /// <summary>Layout entries drawn on the canvas, in layout order.</summary>
        public ObservableCollection<PlacementViewModel> Items { get; } = new();

        /// <summary>Widget list grouped by layer, for the outline panel.</summary>
        public ObservableCollection<LayerGroupViewModel> LayerGroups { get; } = new();

        /// <summary>Widgets defined in the file but not placed in the active layout.</summary>
        public ObservableCollection<WidgetViewModel> UnplacedWidgets { get; } = new();

        public bool HasUnplacedWidgets => UnplacedWidgets.Count > 0;

        public string[] CreatableClasses => WidgetSchema.CreatableClasses;

        public bool HasTheme => _theme != null;
        public Theme? Theme => _theme;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(SelectedWidget))]
        [NotifyPropertyChangedFor(nameof(HasSelection))]
        private PlacementViewModel? _selectedItem;

        public WidgetViewModel? SelectedWidget => SelectedItem?.Widget;
        public bool HasSelection => SelectedItem != null;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanAlign))]
        [NotifyPropertyChangedFor(nameof(CanDistribute))]
        [NotifyPropertyChangedFor(nameof(HasEditableSelection))]
        private int _selectionCount;

        public bool HasEditableSelection => SelectionCount > 0;
        public bool CanAlign => SelectionCount >= 2;
        public bool CanDistribute => SelectionCount >= 3;

        [ObservableProperty] private string _filterText = string.Empty;

        [ObservableProperty] private Bitmap? _displayImage;
        [ObservableProperty] private Bitmap? _referenceImage;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplaySizeText))]
        private int _displayWidth = 480;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplaySizeText))]
        private int _displayHeight = 320;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplaySizeText))]
        private string _displaySizeSource = string.Empty;

        public string DisplaySizeText => HasTheme ? $"{DisplayWidth} x {DisplayHeight} ({DisplaySizeSource})" : string.Empty;

        /// <summary>Zoom steps for the keyboard, the mouse wheel and Fit.</summary>
        public static readonly double[] ZoomLevels = { 0.5, 0.75, 1, 1.25, 1.5, 2, 2.5, 3, 4, 5, 6, 8 };
        public static double MinZoom => ZoomLevels[0];
        public static double MaxZoom => ZoomLevels[^1];

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HandleSize))]
        [NotifyPropertyChangedFor(nameof(HandleOffset))]
        [NotifyPropertyChangedFor(nameof(HairlineThickness))]
        private double _zoom = 1.0;

        /// <summary>Resize handles keep roughly the same size on screen at any zoom.</summary>
        public double HandleSize => Math.Max(2, 9 / Zoom);
        public Thickness HandleOffset => new(-HandleSize / 2);

        /// <summary>One screen pixel, for guides and the marquee.</summary>
        public double HairlineThickness => 1 / Zoom;

        [RelayCommand]
        public void ZoomIn() => Zoom = ZoomLevels.FirstOrDefault(z => z > Zoom + 1e-6, MaxZoom);

        [RelayCommand]
        public void ZoomOut() => Zoom = ZoomLevels.LastOrDefault(z => z < Zoom - 1e-6, MinZoom);

        [RelayCommand]
        public void ZoomActual() => Zoom = 1;

        /// <summary>The largest zoom step at which the whole display fits in the viewport.</summary>
        public void ZoomToFit(double viewportWidth, double viewportHeight)
        {
            double fit = Math.Min(viewportWidth / DisplayWidth, viewportHeight / DisplayHeight);
            Zoom = ZoomLevels.LastOrDefault(z => z <= fit + 1e-6, MinZoom);
        }

        /// <summary>Level (0..100) used for every live reading in the preview.</summary>
        [ObservableProperty] private double _sampleLevel = 65;

        [ObservableProperty] private bool _showOutlines = true;
        [ObservableProperty] private bool _showReference;
        [ObservableProperty] private double _referenceOpacity = 0.5;

        /// <summary>Snap to other widgets and the display while dragging (hold Alt to override).</summary>
        [ObservableProperty] private bool _snapEnabled = true;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(Title))]
        [NotifyPropertyChangedFor(nameof(FileName))]
        private string? _filePath;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(Title))]
        private bool _isDirty;

        [ObservableProperty] private string _statusText = "Open a theme (.conf) to start.";
        [ObservableProperty] private string _pointerText = string.Empty;

        public string FileName => FilePath == null ? "Untitled" : Path.GetFileName(FilePath);
        public string Title => HasTheme ? $"{FileName}{(IsDirty ? " *" : string.Empty)} - LCD4Linux Theme Editor" : "LCD4Linux Theme Editor";
        public bool HasReference => ReferenceImage != null;

        partial void OnSampleLevelChanged(double value) => QueueRender();
        partial void OnReferenceImageChanged(Bitmap? value) => OnPropertyChanged(nameof(HasReference));
        partial void OnDisplayWidthChanged(int value) => QueueRender();
        partial void OnDisplayHeightChanged(int value) => QueueRender();
        partial void OnFilterTextChanged(string value) => BuildGroups();

        partial void OnSelectedItemChanged(PlacementViewModel? oldValue, PlacementViewModel? newValue)
        {
            if (newValue != null && !newValue.IsSelected)
            {
                _syncingSelection = true;
                foreach (var item in Items) item.IsSelected = item == newValue;
                _syncingSelection = false;
                OnSelectionChanged();
            }
            UpdateExpressionPreviews();
        }

        /// <summary>Called by items when their IsSelected flag changes.</summary>
        internal void OnSelectionChanged()
        {
            if (_syncingSelection) return;
            var selected = Items.Where(i => i.IsSelected).ToList();
            SelectionCount = selected.Count;
            foreach (var i in Items) i.IsOnlySelection = selected.Count == 1 && i.IsSelected;
            if (SelectedItem != null && !SelectedItem.IsSelected)
                SelectedItem = selected.LastOrDefault();
        }

        // ------------------------------------------------------------------
        // File handling
        // ------------------------------------------------------------------

        /// <summary>Loads a theme. Returns an error message, or null on success.</summary>
        public string? Load(string path)
        {
            Theme theme;
            try
            {
                theme = Theme.Load(path);
            }
            catch (Exception ex)
            {
                return $"Could not open {Path.GetFileName(path)}: {ex.Message}";
            }

            if (_theme != null) _theme.Document.Changed -= OnDocumentChanged;
            _theme = theme;
            _theme.Document.Changed += OnDocumentChanged;
            _savedText = theme.Document.ToText();
            FilePath = path;
            IsDirty = false;
            UndoManager.Clear();
            SelectedItem = null;
            _itemCache.Clear();
            _widgetViewModels.Clear();

            var evaluator = ThemeRenderer.CreateEvaluator(theme, SampleLevel, DateTime.Now);
            var display = ThemeRenderer.ReadDisplayInfo(theme, evaluator);
            DisplaySizeSource = display.Source;
            DisplayWidth = display.Width;
            DisplayHeight = display.Height;

            SyncItems();
            LoadReferenceImage(path);
            OnPropertyChanged(nameof(HasTheme));
            OnPropertyChanged(nameof(Title));
            RenderNow();

            if (theme.Document.Errors.Count > 0)
                return "The theme has syntax problems lcd4linux will reject:\n" + string.Join("\n", theme.Document.Errors);
            return null;
        }

        /// <summary>Saves to <paramref name="path"/>, or to the current file. Returns an error message, or null.</summary>
        public string? Save(string? path = null)
        {
            if (_theme == null) return null;
            path ??= FilePath;
            if (path == null) return "No file name";
            try
            {
                _theme.Save(path);
            }
            catch (Exception ex)
            {
                return $"Could not save {Path.GetFileName(path)}: {ex.Message}";
            }
            FilePath = path;
            _savedText = _theme.Document.ToText();
            IsDirty = false;
            StatusText = $"Saved {Path.GetFileName(path)}";
            return null;
        }

        private void LoadReferenceImage(string themePath)
        {
            ReferenceImage?.Dispose();
            ReferenceImage = null;
            var reference = Path.Combine(Path.GetDirectoryName(themePath)!, "preview.png");
            if (!File.Exists(reference)) { ShowReference = false; return; }
            try { ReferenceImage = new Bitmap(reference); }
            catch { ReferenceImage = null; }
        }

        private void OnDocumentChanged(object? sender, DocumentChangedEventArgs e)
        {
            if (_theme == null) return;
            IsDirty = _theme.Document.ToText() != _savedText;
            if (e.Structural)
            {
                SyncItems();
            }
            else
            {
                foreach (var item in Items) item.NotifyMoved();
                SelectedWidget?.RefreshValues();
            }
            QueueRender();
        }

        // ------------------------------------------------------------------
        // Canvas items and the widget list
        // ------------------------------------------------------------------

        /// <summary>
        /// Brings canvas items in line with the layout. Items are cached per
        /// layout entry, so selection, hide and lock survive edits and undo.
        /// </summary>
        private void SyncItems()
        {
            if (_theme == null) return;

            var list = new List<PlacementViewModel>();
            int order = 0;
            foreach (var placement in _theme.Placements)
            {
                if (!_itemCache.TryGetValue(placement, out var item))
                    _itemCache[placement] = item = new PlacementViewModel(placement, this);
                item.Order = order++;
                item.Widget = GetWidgetViewModel(_theme.FindWidget(placement.WidgetName));
                item.NotifyMoved();
                list.Add(item);
            }

            var keep = list.ToHashSet();
            _syncingSelection = true;
            foreach (var gone in Items.Where(i => !keep.Contains(i))) gone.IsSelected = false;
            _syncingSelection = false;

            Items.Clear();
            foreach (var item in list) Items.Add(item);

            foreach (var w in _widgetViewModels.Values) w.Sync();

            if (SelectedItem != null && !keep.Contains(SelectedItem)) SelectedItem = null;
            else OnPropertyChanged(nameof(SelectedWidget));
            OnSelectionChanged();
            BuildGroups();
        }

        private WidgetViewModel? GetWidgetViewModel(ConfigSection? section)
        {
            if (section == null || _theme == null) return null;
            if (!_widgetViewModels.TryGetValue(section, out var vm))
                _widgetViewModels[section] = vm = new WidgetViewModel(section, _theme.Document, UndoManager);
            return vm;
        }

        private void BuildGroups()
        {
            LayerGroups.Clear();
            UnplacedWidgets.Clear();
            if (_theme == null) return;

            var filter = FilterText.Trim();
            bool Match(string name) => filter.Length == 0 || name.Contains(filter, StringComparison.OrdinalIgnoreCase);

            // Top layer first, like a layer list in an image editor.
            foreach (var group in Items.Where(i => Match(i.Name)).GroupBy(i => i.Layer).OrderBy(g => g.Key))
                LayerGroups.Add(new LayerGroupViewModel(group.Key, group.OrderByDescending(i => i.Order)));

            var placed = Items.Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var section in _theme.Widgets.Where(w => !placed.Contains(w.Name) && Match(w.Name)))
            {
                var vm = GetWidgetViewModel(section);
                if (vm != null) UnplacedWidgets.Add(vm);
            }
            OnPropertyChanged(nameof(HasUnplacedWidgets));
        }

        public IEnumerable<PlacementViewModel> SelectedItems => Items.Where(i => i.IsSelected);

        public void SelectOnly(PlacementViewModel? item)
        {
            _syncingSelection = true;
            foreach (var i in Items) i.IsSelected = i == item;
            _syncingSelection = false;
            SelectedItem = item;
            OnSelectionChanged();
        }

        public void SelectAll()
        {
            SelectWhere(_ => true);
            SelectedItem = Items.LastOrDefault(i => i.IsSelected);
        }

        /// <summary>Selects exactly the selectable items that match, keeping the current item when it still does.</summary>
        public void SelectWhere(Func<PlacementViewModel, bool> predicate)
        {
            _syncingSelection = true;
            foreach (var i in Items) i.IsSelected = i.IsHitTestable && predicate(i);
            _syncingSelection = false;
            OnSelectionChanged();
        }

        /// <summary>Ctrl or Shift click: adds or removes one item.</summary>
        public void ToggleSelection(PlacementViewModel item)
        {
            item.IsSelected = !item.IsSelected;
            SelectedItem = item.IsSelected ? item : SelectedItems.LastOrDefault();
        }

        [RelayCommand(CanExecute = nameof(CanUndo))]
        private void Undo() => UndoManager.Undo();
        private bool CanUndo() => UndoManager.CanUndo;

        [RelayCommand(CanExecute = nameof(CanRedo))]
        private void Redo() => UndoManager.Redo();
        private bool CanRedo() => UndoManager.CanRedo;

        // ------------------------------------------------------------------
        // Rendering
        // ------------------------------------------------------------------

        /// <summary>Coalesces bursts of edits (dragging, typing) into one render.</summary>
        public void QueueRender()
        {
            if (_renderQueued || _theme == null) return;
            _renderQueued = true;
            Dispatcher.UIThread.Post(RenderNow, DispatcherPriority.Background);
        }

        private void RenderNow()
        {
            _renderQueued = false;
            if (_theme == null) return;

            var evaluator = ThemeRenderer.CreateEvaluator(_theme, SampleLevel, DateTime.Now);
            var info = ThemeRenderer.ReadDisplayInfo(_theme, evaluator) with
            {
                Width = Math.Clamp(DisplayWidth, 16, 4096),
                Height = Math.Clamp(DisplayHeight, 16, 4096),
            };

            var hidden = Items.Where(i => i.IsHidden).Select(i => i.Placement).ToHashSet();
            using var frame = _renderer.Render(_theme, info, SampleLevel, DateTime.Now, hidden);
            var old = DisplayImage;
            DisplayImage = ToAvaloniaBitmap(frame.Bitmap);
            old?.Dispose();

            for (int i = 0; i < Items.Count && i < frame.Widgets.Count; i++)
            {
                var placed = frame.Widgets[i];
                Items[i].Apply(placed, IsBackground(placed, info));
            }
            UpdateExpressionPreviews();

            int warnings = frame.Widgets.Count(w => w.Render.Warning != null);
            StatusText = warnings == 0
                ? $"{Items.Count} widgets placed"
                : $"{Items.Count} widgets placed, {warnings} with problems (red outline)";
        }

        private void UpdateExpressionPreviews()
        {
            if (_theme == null || SelectedWidget == null) return;
            var evaluator = ThemeRenderer.CreateEvaluator(_theme, SampleLevel, DateTime.Now);
            foreach (var p in SelectedWidget.Properties.Where(p => p.IsExpression))
                p.PreviewText = "= " + evaluator.Evaluate(p.Value).AsString();
        }

        /// <summary>A full screen image at the origin is locked so clicks reach the widgets on top of it.</summary>
        private static bool IsBackground(PlacedWidget placed, DisplayInfo info) =>
            placed.Placement.WidgetName.Equals("Background", StringComparison.OrdinalIgnoreCase) ||
            (placed.Left == 0 && placed.Top == 0 && placed.Render.Width >= info.Width && placed.Render.Height >= info.Height);

        private static WriteableBitmap ToAvaloniaBitmap(SKBitmap source)
        {
            var bmp = new WriteableBitmap(new PixelSize(source.Width, source.Height), new Vector(96, 96),
                PixelFormat.Rgba8888, AlphaFormat.Premul);
            using var fb = bmp.Lock();
            var src = source.GetPixels();
            int rowBytes = Math.Min(fb.RowBytes, source.RowBytes);
            var buffer = new byte[rowBytes];
            for (int y = 0; y < source.Height; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(src + y * source.RowBytes, buffer, 0, rowBytes);
                System.Runtime.InteropServices.Marshal.Copy(buffer, 0, fb.Address + y * fb.RowBytes, rowBytes);
            }
            return bmp;
        }
    }
}
