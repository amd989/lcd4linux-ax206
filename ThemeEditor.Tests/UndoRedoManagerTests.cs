using System.Collections.Generic;
using ThemeEditor.Models;
using Xunit;

namespace ThemeEditor.Tests
{
    public class UndoRedoManagerTests
    {
        /// <summary>Sets one key in a shared dictionary; merges with later sets of the same key.</summary>
        private sealed class SetAction : IUndoableAction
        {
            private readonly Dictionary<string, string> _state;
            private readonly string _key;
            private readonly string _old;
            private string _new;

            public SetAction(Dictionary<string, string> state, string key, string value)
            {
                _state = state;
                _key = key;
                _old = state.TryGetValue(key, out var v) ? v : "";
                _new = value;
                state[key] = value;
            }

            public void Undo() => _state[_key] = _old;
            public void Redo() => _state[_key] = _new;

            public bool TryMerge(IUndoableAction next)
            {
                if (next is SetAction s && s._key == _key)
                {
                    _new = s._new;
                    return true;
                }
                return false;
            }
        }

        [Fact]
        public void ConsecutiveEditsToOneKeyMergeIntoOneStep()
        {
            var state = new Dictionary<string, string>();
            var undo = new UndoRedoManager();

            undo.Push(new SetAction(state, "p", "1"));
            undo.Push(new SetAction(state, "p", "12"));
            undo.Undo();

            Assert.Equal("", state["p"]);
            Assert.False(undo.CanUndo);
        }

        [Fact]
        public void EditAfterUndoClearsRedoEvenWhenItMerges()
        {
            var state = new Dictionary<string, string>();
            var undo = new UndoRedoManager();

            undo.Push(new SetAction(state, "p", "a"));
            undo.Push(new SetAction(state, "q", "x"));
            undo.Undo();                              // q back on the redo stack
            undo.Push(new SetAction(state, "p", "b")); // could merge into the "p" step

            Assert.False(undo.CanRedo);
            undo.Redo();                              // must be a no-op
            Assert.Equal("b", state["p"]);
            Assert.Equal("", state["q"]);
        }

        /// <summary>Mimics a view model whose property setter records an undo step.</summary>
        private sealed class ReentrantAction : IUndoableAction
        {
            private readonly UndoRedoManager _undo;
            private readonly Dictionary<string, string> _state;
            public ReentrantAction(UndoRedoManager undo, Dictionary<string, string> state) { _undo = undo; _state = state; }
            public void Undo() => _undo.Push(new SetAction(_state, "echo", "undo"));
            public void Redo() => _undo.Push(new SetAction(_state, "echo", "redo"));
            public bool TryMerge(IUndoableAction next) => false;
        }

        [Fact]
        public void ActionsPushedDuringUndoOrRedoAreIgnored()
        {
            var state = new Dictionary<string, string>();
            var undo = new UndoRedoManager();

            undo.Push(new ReentrantAction(undo, state));
            undo.Undo();
            Assert.False(undo.CanUndo);
            Assert.True(undo.CanRedo);

            undo.Redo();
            Assert.True(undo.CanUndo);
            Assert.False(undo.CanRedo);
        }
    }
}
