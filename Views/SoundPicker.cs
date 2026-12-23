using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DazzlePad.Controls;
using DazzlePad.Core;

namespace DazzlePad.Views
{
    /// <summary>Выбор звука из библиотеки (или файла с диска) — для вставки и склейки в редакторе.</summary>
    public static class SoundPicker
    {
        public sealed record Result(Sound? Sound, string? File)
        {
            public string Path => Sound?.FullPath ?? File ?? "";
            public string Name => Sound?.Name ?? System.IO.Path.GetFileNameWithoutExtension(File ?? "");
        }

        public static Result? Pick(Window owner, string title, string? excludeId)
        {
            Result? result = null;
            Window? w = null;

            var search = Ui.Search("Название звука");
            search.Margin = new Thickness(0, 0, 0, 10);

            var list = new ListBox { Height = 380, BorderThickness = new Thickness(0), Background = Brushes.Transparent };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);

            void Fill()
            {
                string q = search.Text.Trim();
                list.Items.Clear();
                foreach (var s in App.Library.Sounds.Where(x => x.Id != excludeId && System.IO.File.Exists(x.FullPath)
                                                                && (q.Length == 0 || x.Name.Contains(q, StringComparison.OrdinalIgnoreCase))))
                {
                    var name = new TextBlock { Text = s.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
                    var meta = new TextBlock
                    {
                        Text = (s.Category.Length > 0 ? s.Category : "Без категории") + ", " + TimeSpan.FromSeconds(s.Duration).ToString(@"m\:ss"),
                        FontSize = 11.5,
                    };
                    meta.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                    var sp = new StackPanel { Margin = new Thickness(4, 3, 4, 3) };
                    sp.Children.Add(name);
                    sp.Children.Add(meta);
                    list.Items.Add(new ListBoxItem { Content = sp, Tag = s });
                }
                if (list.Items.Count > 0) list.SelectedIndex = 0;
            }
            search.TextChanged += (_, _) => Fill();
            Fill();

            void Accept()
            {
                if (list.SelectedItem is ListBoxItem { Tag: Sound s }) { result = new Result(s, null); w!.Close(); }
            }
            list.MouseDoubleClick += (_, _) => Accept();
            search.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Down && list.Items.Count > 0) { list.SelectedIndex = Math.Min(list.Items.Count - 1, list.SelectedIndex + 1); e.Handled = true; }
                else if (e.Key == Key.Up && list.Items.Count > 0) { list.SelectedIndex = Math.Max(0, list.SelectedIndex - 1); e.Handled = true; }
            };

            var file = new Button { Content = Ui.Label("folder", "Файл с диска…") };
            file.SetResourceReference(FrameworkElement.StyleProperty, "GhostBtn");
            file.Click += (_, _) =>
            {
                var d = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Звук для вставки",
                    Filter = "Звуки|" + string.Join(";", Paths.AudioExts.Select(x => "*" + x)) + "|Все файлы|*.*",
                };
                if (d.ShowDialog(w!) == true) { result = new Result(null, d.FileName); w!.Close(); }
            };
            var cancel = new Button { Content = "Отмена", Margin = new Thickness(10, 0, 0, 0) };
            cancel.SetResourceReference(FrameworkElement.StyleProperty, "GhostBtn");
            cancel.Click += (_, _) => w!.Close();
            var ok = new Button { Content = "Выбрать", IsDefault = true, Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(20, 0, 20, 0) };
            ok.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryBtn");
            ok.Click += (_, _) => Accept();
            var buttons = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
            DockPanel.SetDock(file, Dock.Left);
            buttons.Children.Add(file);
            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            right.Children.Add(cancel);
            right.Children.Add(ok);
            buttons.Children.Add(right);

            var head = new TextBlock { Text = title, FontSize = 18, Margin = new Thickness(0, 0, 0, 12) };
            head.SetResourceReference(FrameworkElement.StyleProperty, "H2");
            var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
            panel.Children.Add(head);
            panel.Children.Add(search);
            panel.Children.Add(list);
            panel.Children.Add(buttons);
            var root = new Border { Child = panel };
            root.SetResourceReference(FrameworkElement.StyleProperty, "DialogRoot");

            w = new Window
            {
                Owner = owner, Title = title, Width = 560, SizeToContent = SizeToContent.Height,
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = root,
            };
            w.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            w.SetResourceReference(Control.FontFamilyProperty, "UiFont");
            w.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is Border or StackPanel) try { w.DragMove(); } catch { } };
            w.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { w.Close(); e.Handled = true; } };
            w.Loaded += (_, _) => search.Focus();
            w.ShowDialog();
            return result;
        }
    }
}
