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
    public partial class MainWindowViewModel : ViewModelBase
    {
        private readonly ThemeRenderer _renderer = new();
        private readonly Dictionary<ConfigSection, WidgetViewModel> _widgetViewModels = new();
        private readonly DispatcherTimer _clock;
        private Theme? _theme;
        private string _savedText = string.Empty;
        private bool _renderQueued;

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
        }

        public UndoRedoManager UndoManager { get; } = new();

        /// <summary>Layout entries drawn on the canvas, in layout order.</summary>
        public ObservableCollection<PlacementViewModel> Items { get; } = new();

        public bool HasTheme => _theme != null;
        public Theme? Theme => _theme;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(SelectedWidget))]
        [NotifyPropertyChangedFor(nameof(HasSelection))]
        private PlacementViewModel? _selectedItem;

        public WidgetViewModel? SelectedWidget => SelectedItem?.Widget;
        public bool HasSelection => SelectedItem != null;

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

        [ObservableProperty] private double _zoom = 1.0;

        /// <summary>Level (0..100) used for every live reading in the preview.</summary>
        [ObservableProperty] private double _sampleLevel = 65;

        [ObservableProperty] private bool _showOutlines = true;
        [ObservableProperty] private bool _showReference;
        [ObservableProperty] private double _referenceOpacity = 0.5;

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

        partial void OnSelectedItemChanged(PlacementViewModel? oldValue, PlacementViewModel? newValue)
        {
            if (newValue != null && !newValue.IsSelected)
            {
                foreach (var item in Items) item.IsSelected = item == newValue;
            }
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

            var evaluator = ThemeRenderer.CreateEvaluator(theme, SampleLevel, DateTime.Now);
            var display = ThemeRenderer.ReadDisplayInfo(theme, evaluator);
            DisplaySizeSource = display.Source;
            DisplayWidth = display.Width;
            DisplayHeight = display.Height;

            BuildItems();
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

        private void OnDocumentChanged(object? sender, EventArgs e)
        {
            if (_theme == null) return;
            IsDirty = _theme.Document.ToText() != _savedText;
            QueueRender();
        }

        // ------------------------------------------------------------------
        // Canvas items
        // ------------------------------------------------------------------

        private void BuildItems()
        {
            Items.Clear();
            _widgetViewModels.Clear();
            if (_theme == null) return;

            int order = 0;
            foreach (var placement in _theme.Placements)
            {
                var section = _theme.FindWidget(placement.WidgetName);
                WidgetViewModel? widget = null;
                if (section != null && !_widgetViewModels.TryGetValue(section, out widget))
                {
                    widget = new WidgetViewModel(section, _theme.Document, UndoManager);
                    _widgetViewModels[section] = widget;
                }
                Items.Add(new PlacementViewModel(placement, widget, this, order++));
            }
        }

        public IEnumerable<PlacementViewModel> SelectedItems => Items.Where(i => i.IsSelected);

        public void SelectOnly(PlacementViewModel? item)
        {
            foreach (var i in Items) i.IsSelected = i == item;
            SelectedItem = item;
        }

        public void SelectAll()
        {
            foreach (var i in Items) i.IsSelected = !i.IsLocked;
            SelectedItem = Items.LastOrDefault(i => i.IsSelected);
        }

        /// <summary>Moves without recording undo; used while dragging and by undo itself.</summary>
        public void MoveTo(PlacementViewModel item, int row, int col)
        {
            if (_theme == null) return;
            _theme.MovePlacement(item.Placement, row, col);
            item.NotifyMoved();
        }

        public void MoveWithUndo(PlacementViewModel item, int row, int col)
        {
            int oldRow = item.Row, oldCol = item.Col;
            MoveTo(item, row, col);
            if (item.Row != oldRow || item.Col != oldCol)
                UndoManager.Push(new MoveWidgetsAction(this, new List<PlacementMove> { new(item, oldRow, oldCol, item.Row, item.Col) }));
        }

        /// <summary>Moves the selection by a pixel offset as one undo step.</summary>
        public void Nudge(int dRow, int dCol)
        {
            var moves = new List<PlacementMove>();
            foreach (var item in SelectedItems.Where(i => !i.IsLocked).ToList())
            {
                int oldRow = item.Row, oldCol = item.Col;
                MoveTo(item, oldRow + dRow, oldCol + dCol);
                moves.Add(new PlacementMove(item, oldRow, oldCol, item.Row, item.Col));
            }
            if (moves.Count > 0)
                UndoManager.Push(new MoveWidgetsAction(this, moves, isNudge: true));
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

            using var frame = _renderer.Render(_theme, info, SampleLevel, DateTime.Now);
            var old = DisplayImage;
            DisplayImage = ToAvaloniaBitmap(frame.Bitmap);
            old?.Dispose();

            for (int i = 0; i < Items.Count && i < frame.Widgets.Count; i++)
            {
                var placed = frame.Widgets[i];
                Items[i].Apply(placed, IsBackground(placed, info));
            }

            int warnings = frame.Widgets.Count(w => w.Render.Warning != null);
            StatusText = warnings == 0
                ? $"{Items.Count} widgets placed"
                : $"{Items.Count} widgets placed, {warnings} with problems (red outline)";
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
