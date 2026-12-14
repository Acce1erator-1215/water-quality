using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WaterQuality.Models;

namespace WaterQuality
{
    // The GitHub guides use one heading, paragraph or local screenshot per line.
    internal sealed class UserGuideWindow : Window
    {
        public UserGuideWindow(Language language)
        {
            var locale = LanguageExt.Resolve(language).ToString().ToLowerInvariant().Replace('_', '-');
            Width = Math.Min(1100, SystemParameters.WorkArea.Width - 20);
            Height = Math.Min(800, SystemParameters.WorkArea.Height - 20);
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SourceInitialized += (_, _) => App.ThemeCaption(this);
            SetResourceReference(BackgroundProperty, "Canvas");
            SetResourceReference(ForegroundProperty, "Ink");
            SetResourceReference(FontFamilyProperty, "InterfaceFont");
            var body = new StackPanel { Margin = new Thickness(25, 8, 25, 20), MaxWidth = 1230 };
            Content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = body
            };

            using var reader = new StreamReader(Open(locale + ".md"));
            while (reader.ReadLine() is string line)
            {
                if (line.StartsWith("[") && line.EndsWith($"](../gallery/{locale}.md)", StringComparison.Ordinal))
                {
                    var gallery = new Button
                    {
                        Content = line[1..line.IndexOf(']')],
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Padding = new Thickness(12, 6, 12, 6)
                    };
                    gallery.Click += (_, _) =>
                    {
                        var url = $"https://github.com/Acce1erator-1215/water-quality/blob/dev/docs/gallery/{locale}.md";
                        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
                        catch (System.ComponentModel.Win32Exception) { MessageBox.Show(this, url, Title); }
                    };
                    body.Children.Add(gallery);
                    continue;
                }
                if (line == "---" || string.IsNullOrWhiteSpace(line) || line.StartsWith("[")) continue;
                if (line.StartsWith("# "))
                {
                    Title = line[2..];
                    continue;
                }
                const string imagePath = "](images/";
                int index = line.IndexOf(imagePath, StringComparison.Ordinal);
                if (line.StartsWith("![") && index > 1)
                {
                    using var stream = Open(line[(index + imagePath.Length)..^1]);
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.StreamSource = stream;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    var image = new Image
                    {
                        Source = bitmap, StretchDirection = StretchDirection.DownOnly,
                        HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 3, 0, 14)
                    };
                    System.Windows.Automation.AutomationProperties.SetName(image, line[2..index]);
                    RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                    image.Cursor = System.Windows.Input.Cursors.Hand;
                    image.MouseLeftButtonUp += (_, _) =>
                    {
                        var zoom = new Window
                        {
                            Owner = this, Title = System.Windows.Automation.AutomationProperties.GetName(image), Background = Background,
                            WindowStartupLocation = WindowStartupLocation.CenterOwner,
                            Width = Math.Min(bitmap.PixelWidth + 42, SystemParameters.WorkArea.Width - 20),
                            Height = Math.Min(bitmap.PixelHeight + 70, SystemParameters.WorkArea.Height - 20),
                            Content = new ScrollViewer
                            {
                                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                                Content = new Image { Source = bitmap, Width = bitmap.PixelWidth, Height = bitmap.PixelHeight }
                            }
                        };
                        zoom.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) zoom.Close(); };
                        zoom.ShowDialog();
                    };
                    body.Children.Add(image);
                    continue;
                }
                bool title = line.StartsWith("## ");
                var block = new TextBlock
                {
                    Text = title ? line[3..] : line,
                    FontSize = title ? 23 : 16,
                    FontWeight = title ? FontWeights.SemiBold : FontWeights.Normal,
                    TextWrapping = TextWrapping.Wrap, LineHeight = title ? 31 : 25,
                    Margin = new Thickness(0, title ? 26 : 0, 0, 10)
                };
                block.SetResourceReference(TextBlock.ForegroundProperty, title ? "Accent" : "Ink");
                body.Children.Add(block);
            }
        }

        private static Stream Open(string file) =>
            typeof(UserGuideWindow).Assembly.GetManifestResourceStream("manual." + file)
                ?? throw new InvalidDataException(file);
    }
}
