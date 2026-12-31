using System;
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

        // Through Launcher rather than Process.Start, which the Mac App Store sandbox doesn't allow.
        private async void Help_Click(object? sender, RoutedEventArgs e) =>
            await Launcher.LaunchUriAsync(new Uri("https://github.com/amd989/lcd4linux-ax206/wiki/themes_with_ai_agents"));

        private void Close_Click(object? sender, RoutedEventArgs e) => Close();
    }
}
