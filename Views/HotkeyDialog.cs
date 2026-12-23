using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DazzlePad.Controls;

namespace DazzlePad.Views
{
    /// <summary>Окошко «нажмите сочетание»: сразу ждёт нажатия. Возвращает сочетание, "" — снять, null — отмена.</summary>
    public static class HotkeyDialog
    {
        public static string? Ask(Window owner, string title, string current)
        {
            var titleText = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap };
            titleText.SetResourceReference(FrameworkElement.StyleProperty, "H2");
            titleText.FontSize = 17;
            var hint = new TextBlock
            {
                Text = "Нажмите нужное сочетание — например Ctrl+Alt+1 или просто F7. Работает везде, даже в игре.\nEsc — отмена, Backspace — без горячей клавиши.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 14),
                LineHeight = 19,
            };
            hint.SetResourceReference(FrameworkElement.StyleProperty, "Muted");
            hint.FontSize = 12.5;

            var box = new HotkeyBox { Value = current };
            string result = current;
            bool done = false;

            var cancel = new Button { Content = "Отмена", IsCancel = true };
            cancel.SetResourceReference(FrameworkElement.StyleProperty, "GhostBtn");
            var ok = new Button { Content = "Готово", IsDefault = true, Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(22, 0, 22, 0) };
            ok.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryBtn");
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            buttons.Children.Add(cancel);
            buttons.Children.Add(ok);

            var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
            panel.Children.Add(titleText);
            panel.Children.Add(hint);
            panel.Children.Add(box);
            panel.Children.Add(buttons);
            var root = new Border { Child = panel };
            root.SetResourceReference(FrameworkElement.StyleProperty, "DialogRoot");

            var w = new Window
            {
                Owner = owner,
                Width = 470,
                SizeToContent = SizeToContent.Height,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = System.Windows.Media.Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = root,
                Title = title,
            };
            w.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            w.SetResourceReference(Control.FontFamilyProperty, "UiFont");
            w.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is Border or StackPanel) try { w.DragMove(); } catch { } };
            box.Changed += () => { result = box.Value; done = true; };
            ok.Click += (_, _) => w.DialogResult = true;
            w.Loaded += (_, _) => box.Begin();
            bool? r = w.ShowDialog();
            App.Keyboard?.CancelCapture();
            if (r != true) return null;
            return done ? result : box.Value;
        }
    }
}
