using System;
using System.Collections.Generic;
using System.Linq;
using ThemeEditor.Models;

namespace ThemeEditor.ViewModels
{
    public class PropertyChangeAction : IUndoableAction
    {
        private readonly PropertyViewModel _property;
        private readonly string _oldValue;
        private string _newValue;

        public PropertyChangeAction(PropertyViewModel property, string oldValue, string newValue)
        {
            _property = property;
            _oldValue = oldValue;
            _newValue = newValue;
        }

        public void Undo() => _property.Value = _oldValue;
        public void Redo() => _property.Value = _newValue;

        /// <summary>Typing into one field produces a single undo step.</summary>
        public bool TryMerge(IUndoableAction next)
        {
            if (next is PropertyChangeAction pca && pca._property == _property)
            {
                _newValue = pca._newValue;
                return true;
            }
            return false;
        }
    }

    public readonly record struct PlacementMove(PlacementViewModel Item, int OldRow, int OldCol, int NewRow, int NewCol);

    public class MoveWidgetsAction : IUndoableAction
    {
        private static readonly TimeSpan NudgeWindow = TimeSpan.FromSeconds(1.5);

        private readonly MainWindowViewModel _owner;
        private readonly List<PlacementMove> _moves;
        private readonly bool _isNudge;
        private DateTime _lastChange = DateTime.UtcNow;

        public MoveWidgetsAction(MainWindowViewModel owner, List<PlacementMove> moves, bool isNudge = false)
        {
            _owner = owner;
            _moves = moves;
            _isNudge = isNudge;
        }

        public void Undo()
        {
            foreach (var m in _moves) _owner.MoveTo(m.Item, m.OldRow, m.OldCol);
        }

        public void Redo()
        {
            foreach (var m in _moves) _owner.MoveTo(m.Item, m.NewRow, m.NewCol);
        }

        /// <summary>A run of arrow key nudges on the same selection becomes one undo step.</summary>
        public bool TryMerge(IUndoableAction next)
        {
            if (!_isNudge || next is not MoveWidgetsAction other || !other._isNudge) return false;
            if (DateTime.UtcNow - _lastChange > NudgeWindow) return false;
            if (other._moves.Count != _moves.Count ||
                !other._moves.Select(m => m.Item).ToHashSet().SetEquals(_moves.Select(m => m.Item)))
                return false;

            for (int i = 0; i < _moves.Count; i++)
            {
                var newer = other._moves.First(m => m.Item == _moves[i].Item);
                _moves[i] = _moves[i] with { NewRow = newer.NewRow, NewCol = newer.NewCol };
            }
            _lastChange = DateTime.UtcNow;
            return true;
        }
    }
}

namespace ThemeEditor.ViewModels
{
    /// <summary>
    /// Undo for structural edits (add, delete, rename, resize...): restores
    /// the document's lines and their contents as they were.
    /// </summary>
    public sealed class SnapshotAction : IUndoableAction
    {
        private readonly ConfigDocument _document;
        private readonly DocumentSnapshot _before;
        private readonly DocumentSnapshot _after;

        public SnapshotAction(ConfigDocument document, DocumentSnapshot before, DocumentSnapshot after, string description)
        {
            _document = document;
            _before = before;
            _after = after;
            Description = description;
        }

        public string Description { get; }

        public void Undo() => _document.Restore(_before);
        public void Redo() => _document.Restore(_after);
        public bool TryMerge(IUndoableAction next) => false;
    }
}
