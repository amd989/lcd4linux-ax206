using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ThemeEditor.Models;
using ThemeEditor.ViewModels;
using ThemeEditor.Views;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(ThemeEditor.Tests.TestAppBuilder))]

namespace ThemeEditor.Tests
{
    public class TestAppBuilder
    {
        public static AppBuilder BuildAvaloniaApp() =>
            AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }

    /// <summary>Drives the real window and view model headlessly.</summary>
    public class EditorWindowTests : IDisposable
    {
        private readonly string _copy;
        private readonly string _original;

        public EditorWindowTests()
        {
            // Work on a copy inside the theme folder so fonts and images resolve.
            var source = Path.Combine(ConfigDocumentTests.RepoRoot, "themes", "SimpleBlueGauge", "dpf_simplebluegauge.conf");
            _copy = Path.Combine(Path.GetDirectoryName(source)!, $"zz_test_{Guid.NewGuid():N}.conf");
            File.Copy(source, _copy);
            _original = File.ReadAllText(_copy);
        }

        public void Dispose() => File.Delete(_copy);

        private (MainWindow Window, MainWindowViewModel Vm) Open()
        {
            var vm = new MainWindowViewModel();
            var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
            window.Show();
            Assert.Null(vm.Load(_copy));
            Dispatcher.UIThread.RunJobs();
            return (window, vm);
        }

        private static void UndoAll(MainWindowViewModel vm)
        {
            while (vm.UndoManager.CanUndo) vm.UndoManager.Undo();
            Dispatcher.UIThread.RunJobs();
        }

        [AvaloniaFact]
        public void StructuralEditsAllUndoBackToTheOriginalFile()
        {
            var (window, vm) = Open();
            int count = vm.Items.Count;

            vm.AddWidgetCommand.Execute("Gauge");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(count + 1, vm.Items.Count);
            Assert.Equal("Gauge", vm.SelectedItem!.Name);
            Assert.True(vm.SelectedItem.Width > 0);

            vm.DuplicateSelection();
            Assert.Equal("Gauge_2", vm.SelectedItem!.Name);

            Assert.Null(vm.Rename(vm.SelectedItem, "Spare_Gauge"));
            Assert.Equal("Spare_Gauge", vm.SelectedItem!.Name);
            Assert.NotNull(vm.Rename(vm.SelectedItem, "bad name"));

            vm.SetLayer(vm.SelectedItem, 3);
            Assert.Equal(3, vm.SelectedItem!.Layer);

            vm.BeginResize();
            vm.ResizeTo(vm.SelectedItem, 120, 90, true, true);
            vm.EndResize(vm.SelectedItem);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal((120, 90), (vm.SelectedItem.Width, vm.SelectedItem.Height));

            var missing = vm.SelectedWidget!.MissingProperties.First(p => p.Key == "reverse");
            vm.AddPropertyCommand.Execute(missing);
            Assert.Contains(vm.SelectedWidget.Properties, p => p.Key == "reverse");
            vm.RemovePropertyCommand.Execute(vm.SelectedWidget.Properties.First(p => p.Key == "reverse"));

            vm.SelectAll();
            vm.AlignCommand.Execute("Left");
            vm.DeleteSelection();
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(vm.Items, i => i.IsHitTestable);

            Assert.True(vm.IsDirty);
            UndoAll(vm);
            Assert.Equal(_original, window.FindTheme().Document.ToText());
            Assert.False(vm.IsDirty);
            Assert.Equal(count, vm.Items.Count);

            // Redo everything, then undo again: still the original.
            while (vm.UndoManager.CanRedo) vm.UndoManager.Redo();
            UndoAll(vm);
            Assert.Equal(_original, window.FindTheme().Document.ToText());
            window.Close();
        }

        [AvaloniaFact]
        public void DraggingAWidgetMovesItAndSnaps()
        {
            var (window, vm) = Open();
            var item = vm.Items.First(i => i.Name == "CPU_Label_TTF");
            var surface = window.GetVisualDescendants().OfType<Panel>().First(p => p.Name == "DisplaySurface");

            Point ToWindow(double x, double y) => surface.TranslatePoint(new Point(x, y), window)!.Value;

            int startCol = item.Col, startRow = item.Row;
            var from = ToWindow(item.Left + 5, item.Top + 5);
            // Drag 40 px right and 1 px down: snapping should not pull it off the drag much.
            var to = ToWindow(item.Left + 45, item.Top + 6);
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(to);
            window.MouseUp(to, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            Assert.True(item.IsSelected);
            Assert.InRange(item.Col - startCol, 35, 45);
            Assert.InRange(item.Row - startRow, -5, 5);
            Assert.True(vm.UndoManager.CanUndo);
            vm.UndoManager.Undo();
            Assert.Equal((startRow, startCol), (item.Row, item.Col));
            window.Close();
        }

        [AvaloniaFact]
        public void GesturesWorkWithoutTheWindow()
        {
            var vm = new MainWindowViewModel();
            Assert.Null(vm.Load(_copy));
            Dispatcher.UIThread.RunJobs();
            var gauge = vm.Items.First(i => i.ClassName == "Gauge");
            var interaction = vm.Interaction;

            // Drag: one undo step, guides cleared on release.
            int row = gauge.Row, col = gauge.Col;
            interaction.PressItem(gauge, new Point(gauge.Left + 2, gauge.Top + 2), additive: false);
            interaction.Move(new Point(gauge.Left + 2 + 17, gauge.Top + 2 + 3), KeyModifiers.Alt);
            Assert.True(interaction.IsActive);
            interaction.Release();
            Assert.Equal((row + 3, col + 17), (gauge.Row, gauge.Col));
            Assert.Empty(interaction.Guides);
            vm.UndoManager.Undo();
            Assert.Equal((row, col), (gauge.Row, gauge.Col));
            Assert.False(vm.UndoManager.CanUndo);

            // Marquee: selects what it touches, hides itself on release.
            interaction.PressEmpty(new Point(gauge.Left - 1, gauge.Top - 1), additive: false);
            interaction.Move(new Point(gauge.Left + 1, gauge.Top + 1), KeyModifiers.None);
            Assert.True(interaction.IsMarqueeVisible);
            Assert.True(gauge.IsSelected);
            interaction.Release();
            Assert.False(interaction.IsMarqueeVisible);
            Assert.True(vm.SelectedItem!.IsSelected);

            // Resize from the corner handle, Alt to skip snapping.
            vm.SelectOnly(gauge);
            Dispatcher.UIThread.RunJobs();
            int w = gauge.Width, h = gauge.Height;
            interaction.PressHandle(gauge, "SE", new Point(gauge.Left + w, gauge.Top + h));
            interaction.Move(new Point(gauge.Left + w + 20, gauge.Top + h + 10), KeyModifiers.Alt);
            interaction.Release();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal((w + 20, h + 10), (gauge.Width, gauge.Height));
            UndoAll(vm);
            Assert.Equal(_original, vm.Theme!.Document.ToText());
        }

        [AvaloniaFact]
        public void ZoomStepsAndFit()
        {
            var vm = new MainWindowViewModel();
            Assert.Null(vm.Load(_copy));

            vm.Zoom = MainWindowViewModel.MinZoom;
            vm.ZoomIn();
            Assert.Equal(0.75, vm.Zoom);
            vm.ZoomOut();
            vm.ZoomOut();
            Assert.Equal(MainWindowViewModel.MinZoom, vm.Zoom);
            vm.Zoom = 1.1;
            vm.ZoomIn();
            Assert.Equal(1.25, vm.Zoom);
            vm.Zoom = MainWindowViewModel.MaxZoom;
            vm.ZoomIn();
            Assert.Equal(MainWindowViewModel.MaxZoom, vm.Zoom);

            vm.ZoomToFit(vm.DisplayWidth * 2.2, vm.DisplayHeight * 3);
            Assert.Equal(2, vm.Zoom);
            vm.ZoomToFit(10, 10);
            Assert.Equal(MainWindowViewModel.MinZoom, vm.Zoom);
        }

        [AvaloniaFact]
        public void CtrlWheelZoomsAroundThePointer()
        {
            var (window, vm) = Open();
            var surface = window.GetVisualDescendants().OfType<Panel>().First(p => p.Name == "DisplaySurface");
            var scroller = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "CanvasScroller");

            // Zoom in far enough that the display overflows the view, then aim off centre in the view.
            vm.Zoom = 4;
            Dispatcher.UIThread.RunJobs();
            var aim = new Point(scroller.Bounds.Width / 2 + 120, scroller.Bounds.Height / 2 + 60);
            var target = scroller.TranslatePoint(aim, surface)!.Value;
            var onScreen = surface.TranslatePoint(target, window)!.Value;

            window.MouseWheel(onScreen, new Vector(0, 1), RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(5, vm.Zoom);
            Assert.True(scroller.Offset.X > 0);
            var after = surface.TranslatePoint(target, window)!.Value;
            Assert.InRange(after.X - onScreen.X, -2, 2);
            Assert.InRange(after.Y - onScreen.Y, -2, 2);
            window.Close();
        }

        [AvaloniaFact]
        public void MarginAroundTheDisplayTakesClicksAndZoom()
        {
            var (window, vm) = Open();
            var surface = window.GetVisualDescendants().OfType<Panel>().First(p => p.Name == "DisplaySurface");
            vm.Zoom = 0.5;
            Dispatcher.UIThread.RunJobs();

            // A marquee started in the margin, above and left of the display, selects what it crosses.
            var margin = surface.TranslatePoint(new Point(-20 / vm.Zoom, -20 / vm.Zoom), window)!.Value;
            var item = vm.Items.First(i => i.IsHitTestable);
            var inside = surface.TranslatePoint(new Point(item.Left + 1, item.Top + 1), window)!.Value;
            window.MouseDown(margin, MouseButton.Left);
            window.MouseMove(inside);
            window.MouseUp(inside, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.True(item.IsSelected);

            // A plain click in the margin clears the selection.
            window.MouseDown(margin, MouseButton.Left);
            window.MouseUp(margin, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(vm.SelectedItems);

            // Ctrl + wheel zooms there too, instead of scrolling.
            window.MouseWheel(margin, new Vector(0, 1), RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0.75, vm.Zoom);
            window.Close();
        }

        private static string Snapshot(MainWindowViewModel vm)
        {
            using var stream = new MemoryStream();
            vm.DisplayImage!.Save(stream);
            return Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(stream.ToArray()));
        }

        [AvaloniaFact]
        public void AboutIsAvailableBeforeAThemeIsOpen()
        {
            var window = new MainWindow { DataContext = new MainWindowViewModel(), Width = 1400, Height = 900 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var about = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "About");
            Assert.True(about.IsEffectivelyVisible);
            Assert.True(about.IsEffectivelyEnabled);
            window.Close();
        }

        [AvaloniaFact]
        public void ChoicesShowLabelsAndSaveValues()
        {
            var (window, vm) = Open();
            vm.SelectOnly(vm.Items.First(i => i.ClassName == "Truetype"));
            Dispatcher.UIThread.RunJobs();
            var align = vm.SelectedWidget!.Properties.First(p => p.Key == "align");
            Assert.Equal(new[] { "Left", "Center", "Right" }, align.Options!.Select(o => o.Label));
            Assert.Equal("Center", align.SelectedOption!.Label);

            // Picking a label writes its code to the file.
            align.SelectedOption = align.Options!.First(o => o.Label == "Right");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("'R'", align.Value);
            Assert.Contains("align 'R'", vm.Theme!.Document.ToText());

            // And the dropdown shows the label, not the code.
            var combo = window.GetVisualDescendants().OfType<ComboBox>().First(c => ReferenceEquals(c.DataContext, align) && c.IsVisible);
            Assert.Equal("Right", combo.SelectionBoxItem?.ToString());

            UndoAll(vm);
            Assert.Equal(_original, vm.Theme.Document.ToText());
            window.Close();
        }

        [AvaloniaFact]
        public void PropertiesPanelShowsTheSelection()
        {
            var (window, vm) = Open();
            vm.SelectOnly(vm.Items.First(i => i.ClassName == "Gauge"));
            Dispatcher.UIThread.RunJobs();

            var nameBox = window.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "NameBox");
            Assert.NotNull(nameBox);
            Assert.Equal("CPU_Gauge", nameBox!.Text);
            Assert.Contains(vm.SelectedWidget!.Properties, p => p.Key == "sweep" && p.IsNumeric);
            Assert.Contains(vm.SelectedWidget.Properties, p => p.Key == "expression" && p.PreviewText == "= 65");

            // Handles only show for a single selection.
            var gauge = vm.SelectedItem!;
            Assert.True(gauge.ShowHandles);
            vm.Items.First(i => i.Name == "CPU_Label_TTF").IsSelected = true;
            Assert.False(gauge.ShowHandles);
            Assert.Equal(2, vm.SelectionCount);
            Assert.True(vm.CanAlign);
            vm.SelectOnly(gauge);

            // Hiding a widget in the editor removes it from the preview.
            var label = vm.Items.First(i => i.Name == "RAM_Label_TTF");
            var before = Snapshot(vm);
            label.IsHidden = true;
            Dispatcher.UIThread.RunJobs();
            Assert.False(label.IsShown);
            Assert.NotEqual(before, Snapshot(vm));
            label.IsHidden = false;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(before, Snapshot(vm));

            // THEME_RENDER_OUT=folder saves a picture of the window for a visual check.
            var outDir = Environment.GetEnvironmentVariable("THEME_RENDER_OUT");
            if (!string.IsNullOrEmpty(outDir))
            {
                vm.Items.First(i => i.Name == "RAM_Label_TTF").IsHidden = true;
                vm.Items.First(i => i.Name == "DISK_Label_TTF").IsUserLocked = true;
                Dispatcher.UIThread.RunJobs();
                Directory.CreateDirectory(outDir);
                window.CaptureRenderedFrame()?.Save(Path.Combine(outDir, "editor-window.png"));
            }
            window.Close();
        }
    }

    internal static class WindowExtensions
    {
        public static Theme FindTheme(this MainWindow window) => ((MainWindowViewModel)window.DataContext!).Theme!;
    }
}
