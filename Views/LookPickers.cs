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

        static readonly string[] Kinds =
        {
            "music", "mic", "headphones", "volume-2", "radio", "megaphone", "drum", "guitar", "piano", "disc-3", "library", "bell",
            "gamepad-2", "swords", "bomb", "target", "shield", "trophy", "crown", "zap", "flame", "rocket", "gem", "siren",
            "smile", "laugh", "angry", "skull", "ghost", "bot", "cat", "dog", "bird", "fish", "eye", "thumbs-up",
            "star", "heart", "sparkles", "party-popper", "clapperboard", "tv", "image", "message-circle", "bookmark", "hash", "folder", "history",
            "coffee", "pizza", "car", "plane", "sun", "moon", "cloud", "leaf", "globe", "puzzle", "clock", "tag",
        };

        // ================================================================ значок и цвет категории
        /// <summary>Значок (векторный, эмодзи, своя картинка или точка) и его цвет. Меняет что-то только «Сохранить».</summary>
        public static void PickCategoryIcon(Window owner, string category)
        {
            var lib = App.Library;
            string icon = lib.CategoryIcons.TryGetValue(category, out var ic) ? ic : "";
            string color = lib.CategoryColors.TryGetValue(category, out var co) ? co : "";
            bool saved = false;
            Window? w = null;
            Color Current() => color.Length > 0 ? (Color)ColorConverter.ConvertFromString(color) : Palette.DefaultFor(category);

            // ---- как это будет выглядеть
            var preview = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 0, 14, 0), Height = 40, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 14) };
            preview.SetResourceReference(Border.BackgroundProperty, "PanelAltBrush");

            var icons = new WrapPanel { Width = 12 * 44 };
            var swatches = new WrapPanel { Width = 12 * 44 };
            bool emoji = icon.Length > 0 && !icon.StartsWith(CategoryLook.Prefix) && Library.IconImage(icon).Length == 0;

            void Select(Button b, bool on)
            {
                if (on) b.SetResourceReference(Control.BackgroundProperty, "SelectedItemBrush"); else b.ClearValue(Control.BackgroundProperty);
            }

            FrameworkElement Draw(string id, double size)
            {
                string img = Library.IconImage(id);
                if (img.Length > 0)
                    return new Border { Width = size + 2, Height = size + 2, CornerRadius = new CornerRadius(5), Background = new ImageBrush(CoverHelper.Load(img, 48)) { Stretch = Stretch.UniformToFill } };
                var look = CategoryLook.Of(id, Current());
                return look.Emoji.Length > 0
                    ? new TextBlock { Text = look.Emoji, FontSize = size - 1, FontFamily = new FontFamily("Segoe UI Emoji"), Foreground = look.Brush, VerticalAlignment = VerticalAlignment.Center }
                    : new Icon { Kind = look.Kind, Size = size, Foreground = look.Brush };
            }

            void Refresh()
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(Draw(icon, 19));
                row.Children.Add(new TextBlock { Text = category, FontSize = 14, FontWeight = FontWeights.Medium, Margin = new Thickness(11, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                preview.Child = row;

                icons.Children.Clear();
                foreach (var id in emoji ? Emoji : Kinds.Select(k => CategoryLook.Prefix + k))
                {
                    var b = new Button { Content = Draw(id, 20), Width = 42, Height = 40, Margin = new Thickness(0, 0, 2, 2), Padding = new Thickness(0) };
                    b.SetResourceReference(FrameworkElement.StyleProperty, "GhostBtn");
                    Select(b, id == icon);
                    b.Click += (_, _) => { icon = icon == id ? "" : id; Refresh(); };
                    icons.Children.Add(b);
                }

                swatches.Children.Clear();
                foreach (var hex in ColorHex.Prepend(""))
                {
                    var c = hex.Length > 0 ? (Color)ColorConverter.ConvertFromString(hex) : Palette.DefaultFor(category);
                    bool on = hex.Equals(color, StringComparison.OrdinalIgnoreCase);
                    var dot = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = new SolidColorBrush(c) };
                    if (hex.Length == 0) dot.Child = new TextBlock { Text = "А", FontWeight = FontWeights.Bold, FontSize = 13, Foreground = Brushes.Black, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    var ring = new Border { Child = dot, Padding = new Thickness(3), CornerRadius = new CornerRadius(19), BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent };
                    if (on) ring.SetResourceReference(Border.BorderBrushProperty, "TextBrush");
                    var b = new Button { Content = ring, Width = 40, Height = 40, Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 2), ToolTip = hex.Length == 0 ? "Автоматически, по названию" : hex };
                    b.SetResourceReference(FrameworkElement.StyleProperty, "GhostBtn");
                    b.Click += (_, _) => { color = hex; Refresh(); };
                    swatches.Children.Add(b);
                }
            }

            // ---- что выбираем: значки или эмодзи
            var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            foreach (var (title, isEmoji) in new[] { ("Значки", false), ("Эмодзи", true) })
            {
                var rb = new RadioButton { Content = title, IsChecked = emoji == isEmoji, GroupName = "caticon" };
                rb.SetResourceReference(FrameworkElement.StyleProperty, "Chip");
                rb.Checked += (_, _) => { emoji = isEmoji; Refresh(); };
                tabs.Children.Add(rb);
            }
            var own = Ghost(Ui.Label("image", "Своя картинка…"));
            own.Margin = new Thickness(8, 0, 0, 0);
            own.Click += (_, _) =>
            {
                var d = new Microsoft.Win32.OpenFileDialog { Title = "Картинка для значка", Filter = CoverHelper.ImageFilter };
                if (d.ShowDialog(w!) != true) return;
                var path = CoverHelper.SaveFile(d.FileName, "cat-" + category, size: 64, png: true);
                if (path == null) { Dlg.Show(w, "Не получилось открыть эту картинку.", "Значок", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
                icon = Library.ImgPrefix + Path.GetRelativePath(Paths.Lib, path);
                Refresh();
            };
            tabs.Children.Add(own);

            var colorHead = new TextBlock { Text = "Цвет значка и пэдов категории", Margin = new Thickness(0, 14, 0, 8) };
            colorHead.SetResourceReference(FrameworkElement.StyleProperty, "Caps");
            var custom = new ColorButton { Hex = "#" + Current().ToString()[3..] };
            var applyColor = Ghost("Взять этот цвет");
            applyColor.Click += (_, _) => { color = custom.Hex; Refresh(); };
            var customRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            customRow.Children.Add(custom);
            customRow.Children.Add(applyColor);

            var body = new StackPanel();
            body.Children.Add(preview);
            body.Children.Add(tabs);
            body.Children.Add(icons);
            body.Children.Add(colorHead);
            body.Children.Add(swatches);
            body.Children.Add(customRow);

            var save = new Button { Content = "Сохранить", MinWidth = 120 };
            save.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryBtn");
            save.Click += (_, _) => { saved = true; w!.Close(); };
            var cancel = Ghost("Отмена");
            cancel.Margin = new Thickness(0, 0, 8, 0);
            cancel.Click += (_, _) => w!.Close();
            var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            bottom.Children.Add(cancel);
            bottom.Children.Add(save);

            Refresh();
            w = Dialog(owner, $"Категория «{category}»", "Значок стоит слева от названия. Цвет получат и пэды категории, если у звука нет своего.", body, bottom);
            w.ShowDialog();
            if (saved) lib.SetCategoryLook(category, icon, color);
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
