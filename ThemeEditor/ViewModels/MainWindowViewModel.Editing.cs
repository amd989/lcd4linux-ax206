using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.Input;
using ThemeEditor.Models;

namespace ThemeEditor.ViewModels
{
    /// <summary>Editing operations: moving, structure changes, alignment and resizing.</summary>
    public partial class MainWindowViewModel
    {
        private DocumentSnapshot? _resizeBefore;
        private string? _resizeText;

        // ------------------------------------------------------------------
        // Moving
        // ------------------------------------------------------------------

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

        /// <summary>Records moves that already happened (a finished drag) as one undo step.</summary>
        public void RecordMoves(List<PlacementMove> moves)
        {
            if (moves.Count > 0) UndoManager.Push(new MoveWidgetsAction(this, moves));
        }

        /// <summary>Moves the selection by a pixel offset as one undo step.</summary>
        public void Nudge(int dRow, int dCol) => MoveSelectionBy(SelectedItems.Where(i => !i.IsLocked).Select(i => (i, dRow, dCol)).ToList(), nudge: true);

        private void MoveSelectionBy(List<(PlacementViewModel Item, int DRow, int DCol)> moves, bool nudge = false)
        {
            var record = new List<PlacementMove>();
            foreach (var (item, dRow, dCol) in moves)
            {
                if (dRow == 0 && dCol == 0) continue;
                int oldRow = item.Row, oldCol = item.Col;
                MoveTo(item, oldRow + dRow, oldCol + dCol);
                record.Add(new PlacementMove(item, oldRow, oldCol, item.Row, item.Col));
            }
            if (record.Count > 0)
                UndoManager.Push(new MoveWidgetsAction(this, record, nudge));
        }

        /// <summary>Boxes of every visible widget except <paramref name="exclude"/>, for snapping.</summary>
        public List<Box> SnapTargets(IEnumerable<PlacementViewModel> exclude)
        {
            var skip = exclude.ToHashSet();
            return Items.Where(i => !skip.Contains(i) && !i.IsHidden && !i.IsBackground && i.Width > 0 && i.Height > 0)
                .Select(i => i.Bounds).ToList();
        }

        // ------------------------------------------------------------------
        // Align and distribute
        // ------------------------------------------------------------------

        [RelayCommand]
        private void Align(string mode)
        {
            var items = SelectedItems.Where(i => !i.IsLocked).ToList();
            if (items.Count < 2 || !Enum.TryParse<SnapEngine.Alignment>(mode, out var alignment)) return;
            var offsets = SnapEngine.Align(items.Select(i => i.Bounds).ToList(), alignment);
            MoveSelectionBy(items.Select((item, k) => (item, offsets[k].Dy, offsets[k].Dx)).ToList());
            QueueRender();
        }

        [RelayCommand]
        private void Distribute(string axis)
        {
            var items = SelectedItems.Where(i => !i.IsLocked).ToList();
            if (items.Count < 3) return;
            var offsets = SnapEngine.Distribute(items.Select(i => i.Bounds).ToList(), axis == "Horizontal");
            MoveSelectionBy(items.Select((item, k) => (item, offsets[k].Dy, offsets[k].Dx)).ToList());
            QueueRender();
        }

        // ------------------------------------------------------------------
        // Structure changes (each one is a single undo step)
        // ------------------------------------------------------------------

        /// <summary>Runs an edit and records it for undo. Returns an error message, or null.</summary>
        private string? Record(string description, Action edit)
        {
            if (_theme == null) return "No theme is open";
            var doc = _theme.Document;
            var before = doc.Snapshot();
            var textBefore = doc.ToText();
            try
            {
                edit();
            }
            catch (Exception ex)
            {
                doc.Restore(before);
                return $"{description} failed: {ex.Message}";
            }
            // Multi-step edits (rename updates the block, then its references)
            // can pass through states where a placement has no widget; resync at the end.
            SyncItems();
            if (doc.ToText() != textBefore)
                UndoManager.Push(new SnapshotAction(doc, before, doc.Snapshot(), description));
            return null;
        }

        /// <summary>The layer new widgets go on: the selected widget's, or the busiest non background layer.</summary>
        private int DefaultLayer() =>
            SelectedItem?.Layer ??
            Items.Where(i => !i.IsBackground).GroupBy(i => i.Layer).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault(1);

        [RelayCommand]
        private void AddWidget(string className)
        {
            if (_theme == null) return;
            LayoutPlacement? placement = null;
            var error = Record($"Add {className}", () =>
                placement = ThemeEditing.AddWidget(_theme, className, DefaultLayer(), Math.Max(1, DisplayHeight / 2 - 10), Math.Max(1, DisplayWidth / 2 - 50)));
            Finish(error, placement == null ? null : new[] { placement });
        }

        [RelayCommand]
        private void PlaceWidget(WidgetViewModel widget)
        {
            if (_theme == null) return;
            LayoutPlacement? placement = null;
            var error = Record($"Place {widget.Name}", () =>
                placement = _theme.AddPlacement(widget.Name, DefaultLayer(), Math.Max(1, DisplayHeight / 2 - 10), Math.Max(1, DisplayWidth / 2 - 50)));
            Finish(error, placement == null ? null : new[] { placement });
        }

        [RelayCommand]
        private void DeleteUnplacedWidget(WidgetViewModel widget)
        {
            if (_theme == null) return;
            Finish(Record($"Delete {widget.Name}", () => _theme.RemoveWidget(widget.Section)), null);
        }

        [RelayCommand]
        public void DuplicateSelection()
        {
            if (_theme == null) return;
            var sources = SelectedItems.Where(i => !i.IsLocked && i.Widget != null).ToList();
            if (sources.Count == 0) return;
            var created = new List<LayoutPlacement>();
            var error = Record(sources.Count == 1 ? $"Duplicate {sources[0].Name}" : $"Duplicate {sources.Count} widgets", () =>
            {
                foreach (var source in sources)
                    if (ThemeEditing.Duplicate(_theme, source.Placement) is { } copy) created.Add(copy);
            });
            Finish(error, created);
        }

        [RelayCommand]
        public void DeleteSelection()
        {
            if (_theme == null) return;
            var targets = SelectedItems.Where(i => !i.IsLocked).ToList();
            if (targets.Count == 0) return;
            var error = Record(targets.Count == 1 ? $"Delete {targets[0].Name}" : $"Delete {targets.Count} widgets", () =>
            {
                foreach (var item in targets) ThemeEditing.DeletePlacement(_theme, item.Placement);
            });
            Finish(error, null);
        }

        /// <summary>Renames the selected widget and its layout references. Returns an error message, or null.</summary>
        public string? Rename(PlacementViewModel item, string newName)
        {
            if (_theme == null || item.Widget == null) return null;
            newName = newName.Trim();
            if (newName == item.Name) return null;
            if (!Theme.ValidName.IsMatch(newName))
                return "Names may use letters, digits, '_', '-' and '.', and can't start with '-' or '.'.";
            var clash = _theme.FindWidget(newName);
            if (clash != null && clash != item.Widget.Section)
                return $"A widget called '{newName}' already exists.";
            var error = Record($"Rename to {newName}", () => _theme.RenameWidget(item.Widget.Section, newName));
            Finish(error, new[] { item.Placement });
            return error;
        }

        public void SetLayer(PlacementViewModel item, int layer)
        {
            if (_theme == null) return;
            layer = Math.Clamp(layer, 0, Rendering.ThemeRenderer.Layers - 1);
            if (layer == item.Layer) return;
            var error = Record($"Move {item.Name} to layer {layer}", () => _theme.SetPlacementLayer(item.Placement, layer));
            Finish(error, new[] { item.Placement });
        }

        [RelayCommand]
        private void AddProperty(PropertyDefinition definition)
        {
            if (_theme == null || SelectedWidget == null) return;
            var section = SelectedWidget.Section;
            var value = ThemeEditing.DefaultValue(definition);
            Finish(Record($"Add {definition.Key}", () => _theme.Document.AddEntry(section, definition.Key, value)), null);
        }

        [RelayCommand]
        private void RemoveProperty(PropertyViewModel property)
        {
            if (_theme == null || property.IsClass) return;
            Finish(Record($"Remove {property.Key}", () => _theme.Document.RemoveEntry(property.Entry)), null);
        }

        /// <summary>Stores a picked font or image file as a path lcd4linux can resolve.</summary>
        public void SetFileProperty(PropertyViewModel property, string fullPath)
        {
            if (_theme == null) return;
            property.Value = $"'{_theme.ToConfigPath(fullPath)}'";
        }

        public string? WorkspaceRoot => _theme?.WorkspaceRoot;

        private void Finish(string? error, IEnumerable<LayoutPlacement>? select)
        {
            if (error != null)
            {
                StatusText = error;
                return;
            }
            if (select != null)
            {
                var items = select.Select(p => _itemCache.TryGetValue(p, out var vm) ? vm : null).Where(v => v != null).ToList();
                _syncingSelection = true;
                foreach (var i in Items) i.IsSelected = items.Contains(i);
                _syncingSelection = false;
                SelectedItem = items.LastOrDefault();
                OnSelectionChanged();
            }
            QueueRender();
        }

        // ------------------------------------------------------------------
        // Resizing through properties
        // ------------------------------------------------------------------

        public void BeginResize()
        {
            _resizeBefore = _theme?.Document.Snapshot();
            _resizeText = _theme?.Document.ToText();
        }

        /// <summary>
        /// Sets the properties that control the widget's on-screen size.
        /// Bars and gauges are drawn transposed, so the keys depend on the class.
        /// </summary>
        public void ResizeTo(PlacementViewModel item, int width, int height, bool changeWidth, bool changeHeight)
        {
            if (_theme == null || item.Widget == null) return;
            ThemeEditing.Resize(_theme, item.Widget.Section, width, height, changeWidth, changeHeight);
        }

        public void EndResize(PlacementViewModel item)
        {
            if (_theme == null || _resizeBefore == null) return;
            if (_theme.Document.ToText() == _resizeText) { _resizeBefore = null; return; }
            var after = _theme.Document.Snapshot();
            UndoManager.Push(new SnapshotAction(_theme.Document, _resizeBefore, after, $"Resize {item.Name}"));
            _resizeBefore = null;
        }
    }
}
