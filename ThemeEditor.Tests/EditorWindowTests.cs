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
            Assert.Empty(vm.Items.Where(i => i.IsHitTestable));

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

        private static string Snapshot(MainWindowViewModel vm)
        {
            using var stream = new MemoryStream();
            vm.DisplayImage!.Save(stream);
            return Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(stream.ToArray()));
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
