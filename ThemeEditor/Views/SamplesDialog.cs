using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ThemeEditor.Models;

namespace ThemeEditor.Views
{
    /// <summary>Lets the user pick one of the bundled themes to start from.</summary>
    public static class SamplesDialog
    {
        private sealed record Item(SampleTheme Sample, Bitmap? Preview);

        /// <summary>Shows the gallery. Returns the chosen theme, or null when cancelled.</summary>
        public static async Task<SampleTheme?> PickAsync(Window owner, IReadOnlyList<SampleTheme> samples)
        {
            var items = samples.Select(s => new Item(s, LoadPreview(s.PreviewPath))).ToList();
            SampleTheme? result = null;

            var dialog = new Window
            {
                Title = "New from sample",
                Width = 900,
                Height = 640,
                MinWidth = 520,
                MinHeight = 360,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = new SolidColorBrush(Color.Parse("#1F1F26")),
            };

            var list = new ListBox
            {
                ItemsSource = items,
                Background = Brushes.Transparent,
                SelectionMode = SelectionMode.Single,
                ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel()),
                ItemTemplate = new FuncDataTemplate<Item>((item, _) => new StackPanel
                {
                    Width = 200,
                    Spacing = 6,
                    Margin = new Thickness(4),
                    Children =
                    {
                        new Border
                        {
                            Height = 134,
                            Background = Brushes.Black,
                            CornerRadius = new CornerRadius(3),
                            ClipToBounds = true,
                            Child = new Image { Source = item?.Preview, Stretch = Stretch.Uniform },
                        },
                        new TextBlock
                        {
                            Text = item?.Sample.Name,
                            Foreground = Brushes.Gainsboro,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                        },
                    },
                }),
            };

            // Wrap at the window's width rather than scroll sideways.
            ScrollViewer.SetHorizontalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);

            var create = new Button { Content = "Create…", MinWidth = 96, IsEnabled = false, HorizontalContentAlignment = HorizontalAlignment.Center };
            create.Classes.Add("accent");
            var cancel = new Button { Content = "Cancel", MinWidth = 84, HorizontalContentAlignment = HorizontalAlignment.Center };

            void Accept()
            {
                if (list.SelectedItem is not Item chosen) return;
                result = chosen.Sample;
                dialog.Close();
            }

            list.SelectionChanged += (_, _) => create.IsEnabled = list.SelectedItem != null;
            list.DoubleTapped += (_, _) => Accept();
            create.Click += (_, _) => Accept();
            cancel.Click += (_, _) => dialog.Close();

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Right,
                Children = { create, cancel },
            };
            var hint = new TextBlock
            {
                Text = "Pick a theme to start from. It is copied, with the fonts it needs, into a folder you choose next.",
                Foreground = new SolidColorBrush(Color.Parse("#A0A0B0")),
                TextWrapping = TextWrapping.Wrap,
            };

            var layout = new DockPanel { Margin = new Thickness(16) };
            DockPanel.SetDock(hint, Dock.Top);
            DockPanel.SetDock(buttons, Dock.Bottom);
            hint.Margin = new Thickness(0, 0, 0, 12);
            buttons.Margin = new Thickness(0, 12, 0, 0);
            layout.Children.Add(hint);
            layout.Children.Add(buttons);
            layout.Children.Add(list);
            dialog.Content = layout;

            try
            {
                await dialog.ShowDialog(owner);
            }
            finally
            {
                foreach (var item in items) item.Preview?.Dispose();
            }
            return result;
        }

        private static Bitmap? LoadPreview(string? path)
        {
            if (path == null) return null;
            try
            {
                using var stream = File.OpenRead(path);
                return Bitmap.DecodeToWidth(stream, 400);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                return null;
            }
        }
    }
}
