using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ThemeEditor.ViewModels;

namespace ThemeEditor.Views
{
    public partial class MainWindow : Window
    {
        private static readonly FilePickerFileType ConfigFiles = new("lcd4linux config") { Patterns = new[] { "*.conf", "*.conf.sample" } };

        private bool _isDragging;
        private bool _isSelecting;
        private bool _closeConfirmed;
        private Point _dragStart;
        private List<(PlacementViewModel Item, int Row, int Col)>? _dragOrigins;

        public MainWindow()
        {
            InitializeComponent();
            AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
            Closing += OnClosing;
        }

        private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

        // ------------------------------------------------------------------
        // Files
        // ------------------------------------------------------------------

        private async void Open_Click(object? sender, RoutedEventArgs e) => await OpenAsync();

        private async void Save_Click(object? sender, RoutedEventArgs e) => await SaveAsync(saveAs: false);

        private async void SaveAs_Click(object? sender, RoutedEventArgs e) => await SaveAsync(saveAs: true);

        private async void About_Click(object? sender, RoutedEventArgs e) => await new AboutDialog().ShowDialog(this);

        private async Task OpenAsync()
        {
            if (Vm == null || !await ConfirmDiscardAsync()) return;

            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open lcd4linux theme",
                AllowMultiple = false,
                FileTypeFilter = new[] { ConfigFiles, FilePickerFileTypes.All },
            });
            if (files.Count == 0) return;

            var path = files[0].TryGetLocalPath();
            if (path == null) return;
            await OpenPathAsync(path);
        }

        public async Task OpenPathAsync(string path)
        {
            if (Vm == null) return;
            var error = Vm.Load(path);
            if (error != null) await Dialogs.ShowMessageAsync(this, "Open theme", error);
            else FitToWindow();
        }

        /// <summary>Returns true when the file was written.</summary>
        private async Task<bool> SaveAsync(bool saveAs)
        {
            if (Vm == null || !Vm.HasTheme) return false;

            string? path = Vm.FilePath;
            if (saveAs || path == null)
            {
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Save theme as",
                    SuggestedFileName = Vm.FileName,
                    DefaultExtension = "conf",
                    FileTypeChoices = new[] { ConfigFiles },
                    ShowOverwritePrompt = true,
                });
                path = file?.TryGetLocalPath();
                if (path == null) return false;
            }

            var error = Vm.Save(path);
            if (error != null)
            {
                await Dialogs.ShowMessageAsync(this, "Save theme", error);
                return false;
            }
            return true;
        }

        /// <summary>Asks what to do with unsaved changes. Returns false when the user cancels.</summary>
        private async Task<bool> ConfirmDiscardAsync()
        {
            if (Vm == null || !Vm.IsDirty) return true;
            var choice = await Dialogs.AskAsync(this, "Unsaved changes",
                $"Save changes to {Vm.FileName} before continuing?", "Save", "Don't save", "Cancel");
            return choice switch
            {
                0 => await SaveAsync(saveAs: false),
                1 => true,
                _ => false,
            };
        }

        private async void OnClosing(object? sender, WindowClosingEventArgs e)
        {
            if (_closeConfirmed || Vm == null || !Vm.IsDirty) return;
            e.Cancel = true;
            if (await ConfirmDiscardAsync())
            {
                _closeConfirmed = true;
                Close();
            }
        }

        // ------------------------------------------------------------------
        // Keyboard
        // ------------------------------------------------------------------

        private async void OnPreviewKeyDown(object? sender, KeyEventArgs e)
        {
            if (Vm == null) return;
            bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
            bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

            if (ctrl && e.Key == Key.S) { e.Handled = true; await SaveAsync(saveAs: shift); return; }
            if (ctrl && e.Key == Key.O) { e.Handled = true; await OpenAsync(); return; }

            // Everything below acts on the canvas, not on text fields in the property panel.
            if (e.Source is TextBox || e.Source is NumericUpDown || FocusManager?.GetFocusedElement() is TextBox) return;

            if (ctrl && e.Key == Key.A) { Vm.SelectAll(); e.Handled = true; return; }
            if (e.Key == Key.Escape) { Vm.SelectOnly(null); e.Handled = true; return; }

            int step = shift ? 10 : 1;
            (int dRow, int dCol) = e.Key switch
            {
                Key.Up => (-step, 0),
                Key.Down => (step, 0),
                Key.Left => (0, -step),
                Key.Right => (0, step),
                _ => (0, 0),
            };
            if (dRow == 0 && dCol == 0 || !Vm.SelectedItems.Any()) return;
            Vm.Nudge(dRow, dCol);
            e.Handled = true;
        }

        // ------------------------------------------------------------------
        // Canvas mouse handling
        // ------------------------------------------------------------------

        private void Canvas_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (Vm == null || sender is not Control surface) return;
            var point = e.GetCurrentPoint(surface);
            if (!point.Properties.IsLeftButtonPressed) return;
            surface.Focus();

            bool additive = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            if (e.Source is Control { DataContext: PlacementViewModel item })
            {
                if (additive)
                {
                    item.IsSelected = !item.IsSelected;
                    Vm.SelectedItem = item.IsSelected ? item : Vm.SelectedItems.LastOrDefault();
                }
                else if (!item.IsSelected)
                {
                    Vm.SelectOnly(item);
                }
                else
                {
                    Vm.SelectedItem = item;
                }

                _isDragging = true;
                _dragStart = point.Position;
                _dragOrigins = Vm.SelectedItems.Where(i => !i.IsLocked).Select(i => (i, i.Row, i.Col)).ToList();
                e.Pointer.Capture(surface);
            }
            else
            {
                if (!additive) Vm.SelectOnly(null);
                _isSelecting = true;
                _dragStart = point.Position;
                Canvas.SetLeft(SelectionBox, _dragStart.X);
                Canvas.SetTop(SelectionBox, _dragStart.Y);
                SelectionBox.Width = 0;
                SelectionBox.Height = 0;
                SelectionBox.IsVisible = true;
                e.Pointer.Capture(surface);
            }
            e.Handled = true;
        }

        private void Canvas_PointerMoved(object? sender, PointerEventArgs e)
        {
            if (Vm == null || sender is not Control surface) return;
            var pos = e.GetPosition(surface);
            int row = (int)Math.Floor(pos.Y) + 1, col = (int)Math.Floor(pos.X) + 1;
            Vm.PointerText = row >= 1 && col >= 1 && row <= Vm.DisplayHeight && col <= Vm.DisplayWidth ? $"X{row}.Y{col}" : string.Empty;

            if (_isDragging && _dragOrigins != null)
            {
                // Positions are whole pixels; move every selected widget by the same offset.
                int dCol = (int)Math.Round(pos.X - _dragStart.X);
                int dRow = (int)Math.Round(pos.Y - _dragStart.Y);
                foreach (var (item, r, c) in _dragOrigins)
                    Vm.MoveTo(item, r + dRow, c + dCol);
            }
            else if (_isSelecting)
            {
                var rect = new Rect(_dragStart, pos).Normalize();
                Canvas.SetLeft(SelectionBox, rect.X);
                Canvas.SetTop(SelectionBox, rect.Y);
                SelectionBox.Width = rect.Width;
                SelectionBox.Height = rect.Height;
                foreach (var item in Vm.Items)
                {
                    if (item.IsLocked) continue;
                    item.IsSelected = rect.Intersects(new Rect(item.Left, item.Top, Math.Max(1, item.Width), Math.Max(1, item.Height)));
                }
            }
        }

        private void Canvas_PointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (Vm == null) return;
            if (_isDragging && _dragOrigins != null)
            {
                var moves = _dragOrigins
                    .Where(o => o.Item.Row != o.Row || o.Item.Col != o.Col)
                    .Select(o => new PlacementMove(o.Item, o.Row, o.Col, o.Item.Row, o.Item.Col))
                    .ToList();
                if (moves.Count > 0) Vm.UndoManager.Push(new MoveWidgetsAction(Vm, moves));
            }
            if (_isSelecting)
            {
                SelectionBox.IsVisible = false;
                Vm.SelectedItem = Vm.SelectedItems.LastOrDefault();
            }
            _isDragging = false;
            _isSelecting = false;
            _dragOrigins = null;
            e.Pointer.Capture(null);
        }

        private void Canvas_PointerExited(object? sender, PointerEventArgs e)
        {
            if (Vm != null && !_isDragging && !_isSelecting) Vm.PointerText = string.Empty;
        }

        private void Canvas_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
        {
            if (Vm == null || !e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
            double factor = e.Delta.Y > 0 ? 1.25 : 0.8;
            Vm.Zoom = Math.Clamp(Math.Round(Vm.Zoom * factor * 4) / 4, 0.5, 6);
            e.Handled = true;
        }

        private void Fit_Click(object? sender, RoutedEventArgs e) => FitToWindow();

        private void FitToWindow() => FitToWindow(5);

        private void FitToWindow(int attempts)
        {
            if (Vm == null) return;
            var viewport = CanvasScroller.Bounds.Size;
            if (viewport.Width < 50 || viewport.Height < 50)
            {
                // Not laid out yet (first load): try again once it is.
                if (attempts > 0)
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => FitToWindow(attempts - 1), Avalonia.Threading.DispatcherPriority.Loaded);
                return;
            }
            double fit = Math.Min((viewport.Width - 56) / Vm.DisplayWidth, (viewport.Height - 56) / Vm.DisplayHeight);
            Vm.Zoom = Math.Clamp(Math.Floor(fit * 4) / 4, 0.5, 6);
        }
    }
}
