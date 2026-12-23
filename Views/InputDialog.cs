using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DazzlePad.Views
{
    /// <summary>Маленький стилизованный диалог «введите название».</summary>
    public static class InputDialog
    {
        public static string? Ask(Window owner, string title, string label, string initial)
        {
            var box = new TextBox { Text = initial, Margin = new Thickness(0, 8, 0, 0) };
            var ok = new Button { Content = "Готово", IsDefault = true, Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(20, 0, 20, 0) };
            ok.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryBtn");
            var cancel = new Button { Content = "Отмена", IsCancel = true };
            cancel.SetResourceReference(FrameworkElement.StyleProperty, "GhostBtn");

            var titleText = new TextBlock { Text = title };
            titleText.SetResourceReference(FrameworkElement.StyleProperty, "H2");
            var labelText = new TextBlock { Text = label, Margin = new Thickness(0, 14, 0, 0) };
            labelText.SetResourceReference(FrameworkElement.StyleProperty, "Muted");

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
            buttons.Children.Add(cancel);
            buttons.Children.Add(ok);

            var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
            panel.Children.Add(titleText);
            panel.Children.Add(labelText);
            panel.Children.Add(box);
            panel.Children.Add(buttons);

            var root = new Border { Child = panel };
            root.SetResourceReference(FrameworkElement.StyleProperty, "DialogRoot");

            var w = new Window
            {
                Owner = owner,
                Width = 440,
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
            w.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not TextBox) try { w.DragMove(); } catch { } };
            ok.Click += (_, _) => w.DialogResult = true;
            w.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
            return w.ShowDialog() == true ? box.Text : null;
        }
    }
}
