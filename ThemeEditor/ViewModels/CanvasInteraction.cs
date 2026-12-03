using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using ThemeEditor.Models;

namespace ThemeEditor.ViewModels
{
    /// <summary>A snap guide as a line in display pixels, ready to draw.</summary>
    public sealed record GuideLine(Point Start, Point End);

    /// <summary>
    /// Mouse gestures on the display: dragging widgets, resizing with the
    /// handles and marquee selection. Positions are in display pixels, so the
    /// view only forwards pointer events and draws <see cref="Guides"/> and
    /// <see cref="Marquee"/>.
    /// </summary>
    public sealed partial class CanvasInteraction : ObservableObject
    {
        private enum Gesture { None, Drag, Resize, Marquee }

        private readonly MainWindowViewModel _owner;
        private Gesture _gesture;
        private Point _start;
        private List<(PlacementViewModel Item, int Row, int Col, Box Bounds)> _origins = new();
        private PlacementViewModel? _resizeItem;
        private bool _resizeWidth, _resizeHeight;
        private Box _resizeStart;

        public CanvasInteraction(MainWindowViewModel owner) => _owner = owner;

        public ObservableCollection<GuideLine> Guides { get; } = new();

        /// <summary>The marquee rectangle, in display pixels; only meaningful while <see cref="IsMarqueeVisible"/>.</summary>
        [ObservableProperty] private Rect _marquee;
        [ObservableProperty] private bool _isMarqueeVisible;
        public bool IsActive => _gesture != Gesture.None;

        /// <summary>About five screen pixels, whatever the zoom.</summary>
        private double SnapThreshold => 5 / _owner.Zoom;

        private bool Snapping(KeyModifiers modifiers) => _owner.SnapEnabled && !modifiers.HasFlag(KeyModifiers.Alt);

        /// <summary>Starts a resize from one of the handles: "E", "S" or "SE".</summary>
        public void PressHandle(PlacementViewModel item, string handle, Point position)
        {
            _gesture = Gesture.Resize;
            _resizeItem = item;
            _resizeWidth = handle is "E" or "SE";
            _resizeHeight = handle is "S" or "SE";
            _resizeStart = item.Bounds;
            _start = position;
            _owner.BeginResize();
        }

        /// <summary>Selects <paramref name="item"/> (or toggles it with Ctrl/Shift) and starts dragging the selection.</summary>
        public void PressItem(PlacementViewModel item, Point position, bool additive)
        {
            if (additive) _owner.ToggleSelection(item);
            else if (!item.IsSelected) _owner.SelectOnly(item);
            else _owner.SelectedItem = item;

            _gesture = Gesture.Drag;
            _start = position;
            _origins = _owner.SelectedItems.Where(i => !i.IsLocked).Select(i => (i, i.Row, i.Col, i.Bounds)).ToList();
        }

        /// <summary>Starts a marquee selection on empty space.</summary>
        public void PressEmpty(Point position, bool additive)
        {
            if (!additive) _owner.SelectOnly(null);
            _gesture = Gesture.Marquee;
            _start = position;
            Marquee = new Rect(position, position);
            IsMarqueeVisible = true;
        }

        public void Move(Point position, KeyModifiers modifiers)
        {
            int row = (int)Math.Floor(position.Y) + 1, col = (int)Math.Floor(position.X) + 1;
            _owner.PointerText = row >= 1 && col >= 1 && row <= _owner.DisplayHeight && col <= _owner.DisplayWidth ? $"X{row}.Y{col}" : string.Empty;

            switch (_gesture)
            {
                case Gesture.Resize: Resize(position, modifiers); break;
                case Gesture.Drag: Drag(position, modifiers); break;
                case Gesture.Marquee: Select(position); break;
            }
        }

        public void Release()
        {
            switch (_gesture)
            {
                case Gesture.Resize when _resizeItem != null:
                    _owner.EndResize(_resizeItem);
                    break;
                case Gesture.Drag:
                    _owner.RecordMoves(_origins
                        .Where(o => o.Item.Row != o.Row || o.Item.Col != o.Col)
                        .Select(o => new PlacementMove(o.Item, o.Row, o.Col, o.Item.Row, o.Item.Col))
                        .ToList());
                    break;
                case Gesture.Marquee:
                    _owner.SelectedItem = _owner.SelectedItems.LastOrDefault();
                    break;
            }
            _gesture = Gesture.None;
            _resizeItem = null;
            _origins = new();
            IsMarqueeVisible = false;
            SetGuides(Array.Empty<SnapGuide>());
        }

        public void Leave()
        {
            if (!IsActive) _owner.PointerText = string.Empty;
        }

        private void Drag(Point position, KeyModifiers modifiers)
        {
            if (_origins.Count == 0) return;
            // Positions are whole pixels; every selected widget moves by the same offset.
            int dCol = (int)Math.Round(position.X - _start.X);
            int dRow = (int)Math.Round(position.Y - _start.Y);
            IReadOnlyList<SnapGuide> guides = Array.Empty<SnapGuide>();
            if (Snapping(modifiers))
            {
                var moving = Box.Union(_origins.Select(o => o.Bounds)).Offset(dCol, dRow);
                var snap = SnapEngine.SnapMove(moving, _owner.SnapTargets(_origins.Select(o => o.Item)),
                    _owner.DisplayWidth, _owner.DisplayHeight, SnapThreshold);
                dCol += snap.Dx;
                dRow += snap.Dy;
                guides = snap.Guides;
            }
            foreach (var (item, r, c, _) in _origins)
                _owner.MoveTo(item, r + dRow, c + dCol);
            SetGuides(guides);
        }

        private void Resize(Point position, KeyModifiers modifiers)
        {
            if (_resizeItem == null) return;
            var start = _resizeStart;
            int width = _resizeWidth ? Math.Max(1, start.Width + (int)Math.Round(position.X - _start.X)) : start.Width;
            int height = _resizeHeight ? Math.Max(1, start.Height + (int)Math.Round(position.Y - _start.Y)) : start.Height;
            bool keepAspect = _resizeWidth && _resizeHeight && modifiers.HasFlag(KeyModifiers.Shift);

            // Shift on the corner keeps the aspect ratio.
            if (keepAspect && start.Width > 0 && start.Height > 0)
            {
                double scale = Math.Max((double)width / start.Width, (double)height / start.Height);
                width = Math.Max(1, (int)Math.Round(start.Width * scale));
                height = Math.Max(1, (int)Math.Round(start.Height * scale));
            }

            IReadOnlyList<SnapGuide> guides = Array.Empty<SnapGuide>();
            if (Snapping(modifiers) && !keepAspect)
            {
                var snap = SnapEngine.SnapResize(start with { Width = width, Height = height }, _resizeWidth, _resizeHeight,
                    _owner.SnapTargets(new[] { _resizeItem }), _owner.DisplayWidth, _owner.DisplayHeight, SnapThreshold);
                width = snap.Width;
                height = snap.Height;
                guides = snap.Guides;
            }

            _owner.ResizeTo(_resizeItem, width, height, _resizeWidth, _resizeHeight);
            _owner.PointerText = $"{width} x {height} px";
            SetGuides(guides);
        }

        private void Select(Point position)
        {
            var rect = new Rect(_start, position).Normalize();
            Marquee = rect;
            _owner.SelectWhere(item => rect.Intersects(new Rect(item.Left, item.Top, Math.Max(1, item.Width), Math.Max(1, item.Height))));
        }

        private void SetGuides(IReadOnlyList<SnapGuide> guides)
        {
            Guides.Clear();
            foreach (var g in guides)
            {
                Guides.Add(g.Vertical
                    ? new GuideLine(new Point(g.Position, g.From - 4), new Point(g.Position, g.To + 4))
                    : new GuideLine(new Point(g.From - 4, g.Position), new Point(g.To + 4, g.Position)));
            }
        }
    }
}
