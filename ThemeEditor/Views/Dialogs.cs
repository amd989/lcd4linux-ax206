using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace ThemeEditor.Views
{
    /// <summary>Small modal dialogs built in code.</summary>
    public static class Dialogs
    {
        public static Task ShowMessageAsync(Window owner, string title, string message) =>
            AskAsync(owner, title, message, "OK");

        /// <summary>Shows a message with buttons. Returns the index of the clicked button, or -1 when closed.</summary>
        public static async Task<int> AskAsync(Window owner, string title, string message, params string[] buttons)
        {
            int result = -1;
            var dialog = new Window
            {
                Title = title,
                Width = 440,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = new SolidColorBrush(Color.Parse("#1F1F26")),
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
            for (int i = 0; i < buttons.Length; i++)
            {
                int index = i;
                var button = new Button { Content = buttons[i], MinWidth = 84, HorizontalContentAlignment = HorizontalAlignment.Center };
                if (i == 0) button.Classes.Add("accent");
                button.Click += (_, _) => { result = index; dialog.Close(); };
                row.Children.Add(button);
            }

            dialog.Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(20),
                Spacing = 18,
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Gainsboro },
                    row,
                },
            };

            await dialog.ShowDialog(owner);
            return result;
        }
    }
}
