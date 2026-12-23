using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DazzlePad.Controls;
using DazzlePad.Core;

namespace DazzlePad.Views
{
    /// <summary>Оформление звуков и категорий: значок категории, цвет звука, обложка звука.</summary>
    public static class LookPickers
    {
        static readonly string[] Emoji =
        {
            "😂", "🤣", "😎", "😈", "💀", "🤡", "👻", "👽", "🤖", "🐸", "🐱", "🐶", "🦆", "🐒", "🦄",
            "🔥", "💥", "⚡", "✨", "💫", "🌈", "❄", "☠", "💣", "🎯", "🏆", "👑", "💎", "💰", "🚨",
            "🎵", "🎶", "🎤", "🎧", "🎸", "🥁", "🎹", "🎺", "📯", "🔔", "📢", "🔊", "🎙", "📻", "💿",
            "🎮", "🕹", "👾", "⚔", "🔫", "🏹", "🛡", "🚀", "🚗", "✈", "⚽", "🏀", "🍕", "🍺", "☕",
            "❤", "💜", "💙", "💚", "💛", "🧡", "🖤", "👍", "👎", "👏", "🙏", "💪", "🤝", "😱", "🥳",
            "⭐", "🌙", "☀", "🌊", "🍀", "🎬", "📺", "📱", "💻", "🗿", "🧠", "👀", "💬", "❓", "❗",
        };

        static readonly string[] ColorHex =
        {
            "#8B5CF6", "#A855F7", "#D946EF", "#EC4899", "#FF4D8D", "#F43F5E", "#EF4444", "#FF6B4A",
            "#F97316", "#FFB547", "#EAB308", "#A3E635", "#3DDC97", "#10B981", "#14B8A6", "#22D3EE",
            "#0EA5E9", "#3B82F6", "#6366F1", "#94A3B8", "#E5E7EB", "#FFFFFF",
        };

        // ================================================================ значок категории
        /// <summary>Эмодзи, своя картинка или «без значка». Отмена — ничего не меняет.</summary>
        public static void PickCategoryIcon(Window owner, string category)
        {
            string? result = null;
            Window? w = null;
            var grid = new WrapPanel { Width = 15 * 40 };
            foreach (var e in Emoji)
            {
                var b = new Button { Content = new TextBlock { Text = e, FontSize = 19, FontFamily = new FontFamily("Segoe UI Emoji") }, Width = 38, Height = 38, Margin = new Thickness(0, 0, 2, 2), Padding = new Thickness(0) };
                b.SetResourceReference(FrameworkElement.StyleProperty, "GhostBtn");
                string em = e;
                b.Click += (_, _) => { result = em; w!.Close(); };
                grid.Children.Add(b);
            }
            var own = Ghost(Ui.Label("image", "Своя картинка…"));
            own.Click += (_, _) =>
            {
                var d = new Microsoft.Win32.OpenFileDialog { Title = "Картинка для значка", Filter = CoverHelper.ImageFilter };
                if (d.ShowDialog(w!) != true) return;
                var path = CoverHelper.SaveFile(d.FileName, "cat-" + category, size: 64, png: true);
                if (path == null) { Dlg.Show(w, "Не получилось открыть эту картинку.", "Значок", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
                result = Library.ImgPrefix + Path.GetRelativePath(Paths.Lib, path);
                w!.Close();
            };
            var none = Ghost("Без значка");
            none.Margin = new Thickness(8, 0, 0, 0);
            none.Click += (_, _) => { result = ""; w!.Close(); };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
            row.Children.Add(own);
            row.Children.Add(none);

            w = Dialog(owner, $"Значок «{category}»", "Выберите эмодзи или свою картинку — он будет слева от названия категории.", grid, row);
            w.ShowDialog();
            if (result != null) App.Library.SetCategoryIcon(category, result);
        }

        // ================================================================ цвет звука
        public static void PickColor(Window owner, Sound s)
        {
            string? result = null;
            Window? w = null;
            var grid = new WrapPanel { Width = 11 * 40 };
            foreach (var hex in ColorHex)
            {
                var c = (Color)ColorConverter.ConvertFromString(hex);
                var sw = new Border
                {
                    Width = 34, Height = 34, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand,
                    Background = new SolidColorBrush(c), BorderThickness = new Thickness(hex.Equals(s.Color, StringComparison.OrdinalIgnoreCase) ? 3 : 1),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(120, 128, 128, 128)), ToolTip = hex,
                };
                if (hex.Equals(s.Color, StringComparison.OrdinalIgnoreCase)) sw.SetResourceReference(Border.BorderBrushProperty, "TextBrush");
                string h = hex;
                sw.MouseLeftButtonUp += (_, _) => { result = h; w!.Close(); };
                grid.Children.Add(sw);
            }
            var custom = new ColorButton { Hex = s.Color.Length > 0 ? s.Color : "#" + Palette.ForSound(s).ToString()[3..] };
            var apply = new Button { Content = "Этот", Margin = new Thickness(8, 0, 0, 0) };
            apply.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryBtn");
            apply.Click += (_, _) => { result = custom.Hex; w!.Close(); };
            var auto = Ghost("Как у категории");
            auto.Margin = new Thickness(14, 0, 0, 0);
            auto.Click += (_, _) => { result = ""; w!.Close(); };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            row.Children.Add(custom);
            row.Children.Add(apply);
            row.Children.Add(auto);

            w = Dialog(owner, $"Цвет «{s.Name}»", "Цвет пэда. «Как у категории» — вернуть общий цвет.", grid, row);
            w.ShowDialog();
            if (result != null) { s.Color = result; App.Library.Commit(); }
        }

        // ================================================================ обложка звука
        public static bool PickCoverFile(Window owner, Sound s)
        {
            var d = new Microsoft.Win32.OpenFileDialog { Title = "Обложка для «" + s.Name + "»", Filter = CoverHelper.ImageFilter };
            if (d.ShowDialog(owner) != true) return false;
            var path = CoverHelper.SaveFile(d.FileName, "cover-" + s.Id);
            if (path == null) { Dlg.Show(owner, "Не получилось открыть эту картинку.", "Обложка", MessageBoxButton.OK, MessageBoxImage.Warning); return false; }
            App.Library.SetCover(s, path);
            return true;
        }

        public static bool CoverFromClipboard(Window owner, Sound s)
        {
            try
            {
                BitmapSource? img = Clipboard.ContainsImage() ? Clipboard.GetImage() : null;
                byte[]? data = null;
                if (img != null)
                {
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(img));
                    using var ms = new MemoryStream();
                    enc.Save(ms);
                    data = ms.ToArray();
                }
                else if (Clipboard.ContainsFileDropList())
                {
                    var f = Clipboard.GetFileDropList().Cast<string>().FirstOrDefault();
                    if (f != null && File.Exists(f)) data = File.ReadAllBytes(f);
                }
                var path = data != null ? CoverHelper.Save(data, "cover-" + s.Id) : null;
                if (path == null) { Dlg.Show(owner, "В буфере обмена нет картинки. Скопируйте картинку (правый клик → «Копировать изображение») и попробуйте снова.", "Обложка"); return false; }
                App.Library.SetCover(s, path);
                return true;
            }
            catch (Exception ex)
            {
                Dlg.Show(owner, "Не получилось взять картинку: " + ex.Message, "Обложка", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }

        public static void RemoveCover(Sound s)
        {
            CoverHelper.Forget(s.CoverPath);
            App.Library.SetCover(s, "");
        }

        // ================================================================ окно
        static Button Ghost(object text)
        {
            var b = new Button { Content = text };
            b.SetResourceReference(FrameworkElement.StyleProperty, "GhostBtn");
            return b;
        }

        static Window Dialog(Window owner, string title, string hint, UIElement body, UIElement bottom)
        {
            var head = new DockPanel { Background = Brushes.Transparent };
            var close = new Button { Content = Ui.Ico("x", 17) };
            close.SetResourceReference(FrameworkElement.StyleProperty, "CloseBtn");
            DockPanel.SetDock(close, Dock.Right);
            head.Children.Add(close);
            var t = new TextBlock { Text = title, FontSize = 18, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            t.SetResourceReference(FrameworkElement.StyleProperty, "H2");
            head.Children.Add(t);
            var h = new TextBlock { Text = hint, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 14), FontSize = 12.5 };
            h.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            var panel = new StackPanel { Margin = new Thickness(24, 18, 24, 20) };
            panel.Children.Add(head);
            panel.Children.Add(h);
            panel.Children.Add(body);
            panel.Children.Add(bottom);
            var root = new Border { Child = panel };
            root.SetResourceReference(FrameworkElement.StyleProperty, "DialogRoot");
            var w = new Window
            {
                Owner = owner, Title = title, SizeToContent = SizeToContent.WidthAndHeight,
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = root,
            };
            w.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            w.SetResourceReference(Control.FontFamilyProperty, "UiFont");
            close.Click += (_, _) => w.Close();
            head.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { w.DragMove(); } catch { } };
            w.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { w.Close(); e.Handled = true; } };
            return w;
        }
    }
}
