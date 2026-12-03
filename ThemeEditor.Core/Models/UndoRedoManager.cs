using System;
using System.Collections.Generic;

namespace ThemeEditor.Models
{
    public interface IUndoableAction
    {
        void Undo();
        void Redo();
        bool TryMerge(IUndoableAction next);
    }

    public class UndoRedoManager
    {
        private readonly Stack<IUndoableAction> _undoStack = new();
        private readonly Stack<IUndoableAction> _redoStack = new();

        public bool IsUndoRedoing { get; private set; }
        public bool CanUndo => _undoStack.Count > 0;
        public bool CanRedo => _redoStack.Count > 0;

        /// <summary>Raised whenever CanUndo or CanRedo may have changed.</summary>
        public event EventHandler? StateChanged;

        public void Push(IUndoableAction action)
        {
            if (IsUndoRedoing) return;

            // Only merge at the tip of history. After an Undo the top of the undo
            // stack is an older action; merging into it would leave stale redo
            // entries that overwrite this edit when replayed.
            if (_redoStack.Count == 0 && _undoStack.Count > 0 && _undoStack.Peek().TryMerge(action))
                return;

            _undoStack.Push(action);
            _redoStack.Clear();
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Undo()
        {
            if (!CanUndo) return;
            IsUndoRedoing = true;
            try
            {
                var action = _undoStack.Pop();
                action.Undo();
                _redoStack.Push(action);
            }
            finally { IsUndoRedoing = false; }
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Redo()
        {
            if (!CanRedo) return;
            IsUndoRedoing = true;
            try
            {
                var action = _redoStack.Pop();
                action.Redo();
                _undoStack.Push(action);
            }
            finally { IsUndoRedoing = false; }
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Clear()
        {
            _undoStack.Clear();
            _redoStack.Clear();
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
