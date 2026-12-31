using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ThemeEditor.Models;

namespace ThemeEditor.Views
{
    public partial class AboutDialog : Window
    {
        public AboutDialog()
        {
            InitializeComponent();
            VersionText.Text = AppVersion.Text;
        }

        // The launcher opens the link through the OS (NSWorkspace on the Mac), which the App
        // Sandbox allows; starting a process to do it is not.
        private async void GitHubLink_Click(object? sender, RoutedEventArgs e) =>
            await Launcher.LaunchUriAsync(new Uri("https://github.com/amd989/lcd4linux-ax206"));

        private void Close_Click(object? sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
