using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ThemeEditor.ViewModels;

namespace ThemeEditor.Views
{
    public partial class McpDialog : Window
    {
        public McpDialog()
        {
            InitializeComponent();
        }

        private McpViewModel? Vm => DataContext as McpViewModel;

        private async void Choose_Click(object? sender, RoutedEventArgs e)
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Folder with themes and fonts",
                AllowMultiple = false,
            });
            if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path) Vm?.ChooseDataDir(path);
        }

        private async void Copy_Click(object? sender, RoutedEventArgs e)
        {
            if (Vm == null || Clipboard == null) return;
            await Clipboard.SetTextAsync(Vm.Command);
            Copy.Content = "Copied";
        }

        private void Help_Click(object? sender, RoutedEventArgs e) => Process.Start(new ProcessStartInfo
        {
            FileName = "https://github.com/amd989/lcd4linux-ax206/wiki/themes_with_ai_agents",
            UseShellExecute = true,
        });

        private void Close_Click(object? sender, RoutedEventArgs e) => Close();
    }
}
