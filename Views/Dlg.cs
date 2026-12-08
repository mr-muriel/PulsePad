using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DazzlePad.Views
{
    /// <summary>
    /// Стилизованные окна-вопросы вместо системного MessageBox: в цветах текущей темы,
    /// с крупной иконкой, Enter — основная кнопка, Esc — отмена. Вызов как у MessageBox.
    /// </summary>
    public static class Dlg
    {
        public static MessageBoxResult Show(string text, string title = "PulsePad",
                                            MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage icon = MessageBoxImage.None)
            => Show(null, text, title, buttons, icon);

        public static MessageBoxResult Show(Window? owner, string text, string title = "PulsePad",
                                            MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage icon = MessageBoxImage.None)
        {
            var spec = buttons switch
            {
                MessageBoxButton.OKCancel => new[] { ("OK", MessageBoxResult.OK), ("Отмена", MessageBoxResult.Cancel) },
                MessageBoxButton.YesNo => new[] { ("Да", MessageBoxResult.Yes), ("Нет", MessageBoxResult.No) },
                MessageBoxButton.YesNoCancel => new[] { ("Да", MessageBoxResult.Yes), ("Нет", MessageBoxResult.No), ("Отмена", MessageBoxResult.Cancel) },
                _ => new[] { ("OK", MessageBoxResult.OK) },
            };
            var cancel = buttons switch
            {
                MessageBoxButton.YesNo => MessageBoxResult.No,
                MessageBoxButton.OK => MessageBoxResult.OK,
                _ => MessageBoxResult.Cancel,
            };
            return Run(owner, text, title, icon, spec, cancel, danger: false);
        }

        /// <summary>Подтверждение с понятной кнопкой («Удалить», «Переназначить»…). danger — красная кнопка.</summary>
        public static bool Confirm(Window? owner, string text, string title, string yes, bool danger = false, string no = "Отмена")
            => Run(owner, text, title, danger ? MessageBoxImage.Warning : MessageBoxImage.Question,
                   new[] { (yes, MessageBoxResult.Yes), (no, MessageBoxResult.No) }, MessageBoxResult.No, danger) == MessageBoxResult.Yes;

        static MessageBoxResult Run(Window? owner, string text, string title, MessageBoxImage icon,
                                    (string label, MessageBoxResult res)[] buttons, MessageBoxResult cancelResult, bool danger)
        {
            owner ??= Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                      ?? Application.Current?.MainWindow;
            if (owner != null && !owner.IsLoaded) owner = null;

            // иконка: кружок с символом в цвете смысла
            (string glyph, string brush) = icon switch
            {
                MessageBoxImage.Warning => ("!", "WarnBrush"),
                MessageBoxImage.Error => ("✕", "DangerBrush"),
                MessageBoxImage.Question => ("?", "AccentBrush"),
                MessageBoxImage.Information => ("i", "Accent2Brush"),
                _ => ("♪", "AccentBrush"),
            };
            if (danger) brush = "DangerBrush";
            var ring = new Border { Width = 46, Height = 46, CornerRadius = new CornerRadius(23), BorderThickness = new Thickness(2), VerticalAlignment = VerticalAlignment.Top };
            ring.SetResourceReference(Border.BorderBrushProperty, brush);
            var fill = new Border { CornerRadius = new CornerRadius(23), Opacity = 0.14 };
            fill.SetResourceReference(Border.BackgroundProperty, brush);
            var g = new TextBlock { Text = glyph, FontSize = 22, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            g.SetResourceReference(TextBlock.ForegroundProperty, brush);
            var iconGrid = new Grid { Width = 46, Height = 46, VerticalAlignment = VerticalAlignment.Top };
            iconGrid.Children.Add(fill);
            iconGrid.Children.Add(ring);
            iconGrid.Children.Add(g);

            var head = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap };
            head.SetResourceReference(FrameworkElement.StyleProperty, "H2");
            head.FontSize = 17;
            var body = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 20, FontSize = 13.5, Margin = new Thickness(0, 8, 0, 0) };
            body.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            var texts = new StackPanel { Margin = new Thickness(16, 2, 0, 0) };
            texts.Children.Add(head);
            texts.Children.Add(body);
            var top = new DockPanel();
            DockPanel.SetDock(iconGrid, Dock.Left);
            top.Children.Add(iconGrid);
            top.Children.Add(texts);

            var result = cancelResult;
            Window? w = null;
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
            for (int i = 0; i < buttons.Length; i++)
            {
                var (label, res) = buttons[i];
                bool primary = i == 0;
                var b = new Button
                {
                    Content = new TextBlock { Text = label, FontWeight = primary ? FontWeights.Bold : FontWeights.Normal },
                    MinWidth = 96,
                    Margin = new Thickness(10, 0, 0, 0),
                    IsDefault = primary,   // Esc обрабатываем сами (IsCancel вместе с Click закрывал бы окно дважды)
                };
                b.SetResourceReference(FrameworkElement.StyleProperty, primary ? (danger ? "DangerBtn" : "PrimaryBtn") : "GhostBtn");
                b.Click += (_, _) => { result = res; w!.Close(); };
                row.Children.Add(b);
            }

            var panel = new StackPanel { Margin = new Thickness(24, 22, 24, 20) };
            panel.Children.Add(top);
            panel.Children.Add(row);
            var root = new Border { Child = panel, Opacity = 0 };
            root.SetResourceReference(FrameworkElement.StyleProperty, "DialogRoot");
            root.RenderTransformOrigin = new Point(0.5, 0.5);
            var scale = new ScaleTransform(0.96, 0.96);
            root.RenderTransform = scale;

            w = new Window
            {
                Title = title,
                Width = 470,
                SizeToContent = SizeToContent.Height,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = owner == null,
                Topmost = owner == null,
                WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                Content = root,
            };
            if (owner != null) w.Owner = owner;
            w.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            w.SetResourceReference(Control.FontFamilyProperty, "UiFont");
            w.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { w.DragMove(); } catch { } };
            // Esc закрывает с результатом «отмена», даже если отдельной кнопки отмены нет
            w.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { result = cancelResult; w.Close(); e.Handled = true; } };
            w.Loaded += (_, _) =>
            {
                var d = new Duration(TimeSpan.FromMilliseconds(140));
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, d) { EasingFunction = ease });
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, 1, d) { EasingFunction = ease });
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, 1, d) { EasingFunction = ease });
                (row.Children[0] as Button)?.Focus();
            };
            try { w.ShowDialog(); }
            catch (InvalidOperationException)   // окно-владелец закрывается / приложение ещё не готово
            {
                return MessageBox.Show(text, title, buttons.Length == 1 ? MessageBoxButton.OK : MessageBoxButton.YesNo) switch
                {
                    MessageBoxResult.Yes or MessageBoxResult.OK => buttons[0].res,
                    _ => cancelResult,
                };
            }
            return result;
        }
    }
}
