using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Data.Core.Plugins;
using System.IO;
using System.Linq;
using Avalonia.Markup.Xaml;
using ThemeEditor.Models;
using ThemeEditor.ViewModels;
using ThemeEditor.Views;

namespace ThemeEditor;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Avoid duplicate validations from both Avalonia and the CommunityToolkit. 
            // More info: https://docs.avaloniaui.net/docs/guides/development-guides/data-validation#manage-validationplugins
            DisableAvaloniaDataAnnotationValidation();
            var settings = EditorSettings.Load(EditorSettings.DefaultPath);
            var folders = FolderAccess.ForThisApp(settings);
            // The sandboxed Mac build gets back the folders the user granted on earlier runs.
            if (folders.RestoreAll()) settings.Save(EditorSettings.DefaultPath);

            var viewModel = new MainWindowViewModel();
            var window = new MainWindow
            {
                DataContext = viewModel,
                Settings = settings,
                SettingsPath = EditorSettings.DefaultPath,
                Folders = folders,
            };
            desktop.MainWindow = window;
            window.Opened += async (_, _) => await viewModel.Mcp.RestoreAsync();

            // "ThemeEditor path/to/theme.conf" opens the theme right away.
            var file = desktop.Args?.FirstOrDefault(File.Exists);
            if (file != null)
                window.Opened += async (_, _) => await window.OpenPathAsync(Path.GetFullPath(file));
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async void About_Click(object? sender, System.EventArgs e)
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
            await new AboutDialog().ShowDialog(owner);
    }

    private void DisableAvaloniaDataAnnotationValidation()
    {
        // Get an array of plugins to remove
        var dataValidationPluginsToRemove =
            BindingPlugins.DataValidators.OfType<DataAnnotationsValidationPlugin>().ToArray();

        // remove each entry found
        foreach (var plugin in dataValidationPluginsToRemove)
        {
            BindingPlugins.DataValidators.Remove(plugin);
        }
    }
}
