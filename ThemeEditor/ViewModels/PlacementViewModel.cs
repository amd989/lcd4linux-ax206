using CommunityToolkit.Mvvm.ComponentModel;
using ThemeEditor.Models;
using ThemeEditor.Rendering;

namespace ThemeEditor.ViewModels
{
    /// <summary>
    /// One layout entry on the canvas. Position and size come from the last
    /// render, so the selection box always matches what is drawn.
    /// </summary>
    public sealed partial class PlacementViewModel : ObservableObject
    {
        private readonly MainWindowViewModel _owner;

        public PlacementViewModel(LayoutPlacement placement, MainWindowViewModel owner)
        {
            Placement = placement;
            _owner = owner;
        }

        public LayoutPlacement Placement { get; }

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ClassName))]
        [NotifyPropertyChangedFor(nameof(CanResize))]
        private WidgetViewModel? _widget;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ZIndex))]
        private int _order;

        public string Name => Placement.WidgetName;
        public string ClassName => Widget?.ClassName ?? "missing";
        public int Layer => Placement.Layer;

        /// <summary>Overlay stacking: lcd4linux draws layer 0 on top; later entries win inside a layer.</summary>
        public int ZIndex => -Layer * 10000 + Order;

        [ObservableProperty] private int _left;
        [ObservableProperty] private int _top;
        [ObservableProperty] private int _width;
        [ObservableProperty] private int _height;
        [ObservableProperty] private bool _isSupported = true;
        [ObservableProperty] private bool _isVisible = true;
        [ObservableProperty] private string? _warning;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ShowHandles))]
        private bool _isSelected;

        /// <summary>Hidden in the editor only; not saved.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsHitTestable))]
        [NotifyPropertyChangedFor(nameof(IsShown))]
        private bool _isHidden;

        /// <summary>Locked by the user in the widget list; not saved.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsLocked))]
        [NotifyPropertyChangedFor(nameof(IsHitTestable))]
        [NotifyPropertyChangedFor(nameof(ShowHandles))]
        private bool _isUserLocked;

        /// <summary>A full screen background image, locked so clicks reach the widgets on top.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsLocked))]
        [NotifyPropertyChangedFor(nameof(IsHitTestable))]
        [NotifyPropertyChangedFor(nameof(ShowHandles))]
        private bool _isBackground;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ShowHandles))]
        private bool _isOnlySelection;

        public bool IsLocked => IsUserLocked || IsBackground;
        public bool IsHitTestable => !IsLocked && !IsHidden;
        public bool IsShown => !IsHidden;
        public bool HasWarning => Warning != null;

        /// <summary>Resize handles appear on a single selected widget whose size comes from its properties.</summary>
        public bool CanResize => Widget != null && WidgetSchema.SizeKeys(ClassName, null).WidthKey != null;
        public bool ShowHandles => IsSelected && IsOnlySelection && CanResize && !IsLocked;

        partial void OnWarningChanged(string? value) => OnPropertyChanged(nameof(HasWarning));
        partial void OnIsSelectedChanged(bool value) => _owner.OnSelectionChanged();
        partial void OnIsHiddenChanged(bool value)
        {
            if (value) IsSelected = false;
            _owner.QueueRender();
        }
        partial void OnIsUserLockedChanged(bool value)
        {
            if (value) IsSelected = false;
        }

        /// <summary>Row as written in the layout key (the X in X16.Y6).</summary>
        public int Row
        {
            get => Placement.Row;
            set => _owner.MoveWithUndo(this, value, Placement.Col);
        }

        /// <summary>Column as written in the layout key (the Y in X16.Y6).</summary>
        public int Col
        {
            get => Placement.Col;
            set => _owner.MoveWithUndo(this, Placement.Row, value);
        }

        /// <summary>Layer edit from the properties panel; moves the entry to another Layer block.</summary>
        public int LayerEdit
        {
            get => Placement.Layer;
            set => _owner.SetLayer(this, value);
        }

        public Box Bounds => new(Left, Top, Width, Height);

        internal void Apply(PlacedWidget placed, bool background)
        {
            Left = placed.Left;
            Top = placed.Top;
            Width = placed.Render.Width;
            Height = placed.Render.Height;
            IsSupported = placed.Render.Supported;
            IsVisible = placed.Render.Visible;
            Warning = placed.Render.Warning;
            IsBackground = background;
        }

        /// <summary>Re-reads everything that comes from the config line.</summary>
        internal void NotifyMoved()
        {
            OnPropertyChanged(nameof(Row));
            OnPropertyChanged(nameof(Col));
            OnPropertyChanged(nameof(Layer));
            OnPropertyChanged(nameof(LayerEdit));
            OnPropertyChanged(nameof(ZIndex));
            OnPropertyChanged(nameof(Name));
        }
    }
}
