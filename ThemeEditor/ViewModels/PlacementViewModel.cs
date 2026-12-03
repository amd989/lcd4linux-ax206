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

        public PlacementViewModel(LayoutPlacement placement, WidgetViewModel? widget, MainWindowViewModel owner, int order)
        {
            Placement = placement;
            Widget = widget;
            _owner = owner;
            Order = order;
        }

        public LayoutPlacement Placement { get; }
        public WidgetViewModel? Widget { get; }
        public int Order { get; }

        public string Name => Placement.WidgetName;
        public string ClassName => Widget?.ClassName ?? "missing";
        public int Layer => Placement.Layer;

        /// <summary>Overlay stacking: lcd4linux draws layer 0 on top; later entries win inside a layer.</summary>
        public int ZIndex => -Layer * 10000 + Order;

        [ObservableProperty] private int _left;
        [ObservableProperty] private int _top;
        [ObservableProperty] private int _width;
        [ObservableProperty] private int _height;
        [ObservableProperty] private bool _isSelected;
        [ObservableProperty] private bool _isSupported = true;
        [ObservableProperty] private bool _isVisible = true;
        [ObservableProperty] private string? _warning;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsHitTestable))]
        private bool _isLocked;

        public bool HasWarning => Warning != null;
        public bool IsHitTestable => !IsLocked;

        partial void OnWarningChanged(string? value) => OnPropertyChanged(nameof(HasWarning));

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

        public string PositionKey => Placement.Entry.Key;

        internal void Apply(PlacedWidget placed, bool locked)
        {
            Left = placed.Left;
            Top = placed.Top;
            Width = placed.Render.Width;
            Height = placed.Render.Height;
            IsSupported = placed.Render.Supported;
            IsVisible = placed.Render.Visible;
            Warning = placed.Render.Warning;
            IsLocked = locked;
        }

        internal void NotifyMoved()
        {
            OnPropertyChanged(nameof(Row));
            OnPropertyChanged(nameof(Col));
            OnPropertyChanged(nameof(PositionKey));
        }
    }
}
