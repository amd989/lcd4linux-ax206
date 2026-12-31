using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using ThemeEditor.Models;
using ThemeEditor.ViewModels;

namespace ThemeEditor.Views
{
    public partial class MainWindow : Window
    {
        private static readonly FilePickerFileType ConfigFiles = new("lcd4linux config") { Patterns = new[] { "*.conf", "*.conf.sample" } };

        private bool _closeConfirmed;

        public MainWindow()
        {
            InitializeComponent();
            AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
            // Tunnel, so Ctrl + wheel zooms before the scroll viewer scrolls.
            CanvasArea.AddHandler(PointerWheelChangedEvent, Canvas_PointerWheelChanged, RoutingStrategies.Tunnel);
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

        private async void Mcp_Click(object? sender, RoutedEventArgs e)
        {
            if (Vm == null) return;
            // The folder the open theme is in is the likely one to make more themes in.
            if (Vm.Theme?.FilePath is { } path) Vm.Mcp.SuggestDataDir(path);
            await new McpDialog { DataContext = Vm.Mcp }.ShowDialog(this);
        }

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
            if (ctrl && Vm.HasTheme)
            {
                switch (e.Key)
                {
                    case Key.OemPlus or Key.Add: ZoomAroundCenter(Vm.ZoomIn); e.Handled = true; return;
                    case Key.OemMinus or Key.Subtract: ZoomAroundCenter(Vm.ZoomOut); e.Handled = true; return;
                    case Key.D0 or Key.NumPad0: FitToWindow(); e.Handled = true; return;
                    case Key.D1 or Key.NumPad1: ZoomAroundCenter(Vm.ZoomActual); e.Handled = true; return;
                }
            }

            // Everything below acts on the canvas, not on text fields in the panels.
            if (e.Source is TextBox || e.Source is NumericUpDown || FocusManager?.GetFocusedElement() is TextBox) return;

            if (ctrl && e.Key == Key.A) { Vm.SelectAll(); e.Handled = true; return; }
            if (ctrl && e.Key == Key.D) { Vm.DuplicateSelection(); e.Handled = true; return; }
            if (e.Key is Key.Delete or Key.Back) { Vm.DeleteSelection(); e.Handled = true; return; }
            if (e.Key == Key.Escape) { Vm.SelectOnly(null); e.Handled = true; return; }
            if (e.Key == Key.F2)
            {
                var box = this.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "NameBox");
                if (box != null) { box.Focus(); box.SelectAll(); }
                e.Handled = true;
                return;
            }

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
        // Canvas: pointer events go to the view model's CanvasInteraction.
        // They are handled for the whole canvas area, margin included, with
        // positions in display pixels.
        // ------------------------------------------------------------------

        private static bool IsAdditive(KeyModifiers m) => m.HasFlag(KeyModifiers.Control) || m.HasFlag(KeyModifiers.Shift);

        private void Canvas_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (Vm is not { HasTheme: true } || sender is not Control area) return;
            if ((e.Source as Visual)?.FindAncestorOfType<ScrollBar>(includeSelf: true) != null) return;
            var point = e.GetCurrentPoint(DisplaySurface);
            if (!point.Properties.IsLeftButtonPressed) return;
            DisplaySurface.Focus();

            var interaction = Vm.Interaction;
            if (e.Source is Border { Tag: string handle, DataContext: PlacementViewModel target })
                interaction.PressHandle(target, handle, point.Position);
            else if (e.Source is Control { DataContext: PlacementViewModel item })
                interaction.PressItem(item, point.Position, IsAdditive(e.KeyModifiers));
            else
                interaction.PressEmpty(point.Position, IsAdditive(e.KeyModifiers));

            e.Pointer.Capture(area);
            e.Handled = true;
        }

        private void Canvas_PointerMoved(object? sender, PointerEventArgs e)
        {
            if (Vm is { HasTheme: true })
                Vm.Interaction.Move(e.GetPosition(DisplaySurface), e.KeyModifiers);
        }

        private void Canvas_PointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            Vm?.Interaction.Release();
            e.Pointer.Capture(null);
        }

        private void Canvas_PointerExited(object? sender, PointerEventArgs e) => Vm?.Interaction.Leave();

        // ------------------------------------------------------------------
        // Zoom
        // ------------------------------------------------------------------

        /// <summary>Ctrl + wheel zooms around the pointer, so the pixel under it stays put.</summary>
        private void Canvas_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
        {
            if (Vm is not { HasTheme: true } || !e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
            var anchor = e.GetPosition(DisplaySurface);
            ZoomAround(anchor, e.Delta.Y > 0 ? Vm.ZoomIn : Vm.ZoomOut);
            e.Handled = true;
        }

        /// <summary>Keyboard zoom keeps the middle of the view in place.</summary>
        private void ZoomAroundCenter(Action change)
        {
            var viewport = CanvasScroller.Bounds;
            var center = CanvasScroller.TranslatePoint(new Point(viewport.Width / 2, viewport.Height / 2), DisplaySurface);
            if (center is { } c) ZoomAround(c, change);
            else change();
        }

        /// <summary>Applies a zoom change, then scrolls so <paramref name="anchor"/> (display pixels) stays where it was on screen.</summary>
        private void ZoomAround(Point anchor, Action change)
        {
            var before = DisplaySurface.TranslatePoint(anchor, CanvasScroller);
            change();
            CanvasScroller.UpdateLayout();
            var after = DisplaySurface.TranslatePoint(anchor, CanvasScroller);
            if (before is { } b && after is { } a)
                CanvasScroller.Offset += new Vector(a.X - b.X, a.Y - b.Y);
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
            // Leave room for the 24 px margin around the display and the scroll bars.
            Vm.ZoomToFit(viewport.Width - 56, viewport.Height - 56);
        }

        // ------------------------------------------------------------------
        // Panels
        // ------------------------------------------------------------------

        private void OutlineRow_PointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (Vm == null || sender is not Control { DataContext: PlacementViewModel item }) return;
            if (e.Source is Visual v && v.FindAncestorOfType<Avalonia.Controls.Primitives.ToggleButton>(includeSelf: true) != null) return;
            if (!item.IsHitTestable) return;
            if (IsAdditive(e.KeyModifiers)) Vm.ToggleSelection(item);
            else Vm.SelectOnly(item);
            e.Handled = true;
        }

        private async void NameBox_KeyDown(object? sender, KeyEventArgs e)
        {
            if (sender is not TextBox box) return;
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await CommitRename(box);
                DisplaySurface.Focus();
            }
            else if (e.Key == Key.Escape && box.DataContext is PlacementViewModel item)
            {
                box.Text = item.Name;
                e.Handled = true;
                DisplaySurface.Focus();
            }
        }

        private async void NameBox_LostFocus(object? sender, RoutedEventArgs e)
        {
            if (sender is TextBox box) await CommitRename(box);
        }

        private async Task CommitRename(TextBox box)
        {
            if (Vm == null || box.DataContext is not PlacementViewModel item) return;
            var text = box.Text ?? string.Empty;
            if (text == item.Name) return;
            var error = Vm.Rename(item, text);
            if (error != null)
            {
                box.Text = item.Name;
                await Dialogs.ShowMessageAsync(this, "Rename widget", error);
            }
        }

        private void AddProperty_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (Vm == null || sender is not ComboBox box || box.SelectedItem is not PropertyDefinition def) return;
            box.SelectedItem = null;
            Vm.AddPropertyCommand.Execute(def);
        }

        private async void BrowseFile_Click(object? sender, RoutedEventArgs e)
        {
            if (Vm == null || sender is not Control { DataContext: PropertyViewModel property }) return;
            bool font = property.Kind == PropertyKind.Font;

            IStorageFolder? start = null;
            if (Vm.WorkspaceRoot != null)
            {
                var folder = font ? System.IO.Path.Combine(Vm.WorkspaceRoot, "fonts") : System.IO.Path.GetDirectoryName(Vm.FilePath) ?? Vm.WorkspaceRoot;
                if (System.IO.Directory.Exists(folder))
                    start = await StorageProvider.TryGetFolderFromPathAsync(folder);
            }

            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = font ? "Choose a font" : "Choose an image",
                AllowMultiple = false,
                SuggestedStartLocation = start,
                FileTypeFilter = font
                    ? new[] { new FilePickerFileType("Fonts") { Patterns = new[] { "*.ttf", "*.otf", "*.ttc" } } }
                    : new[] { new FilePickerFileType("Images") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.gif", "*.bmp" } } },
            });
            var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
            if (path != null) Vm.SetFileProperty(property, path);
        }
    }
}
