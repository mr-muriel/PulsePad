using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DazzlePad.Audio;
using DazzlePad.Controls;

namespace DazzlePad.Views
{
    /// <summary>Окно «Добавить приложения»: галочками выбираем, звук каких программ писать в откат.</summary>
    public static class AppPicker
    {
        public static List<string>? Pick(Window? owner, IReadOnlyCollection<string> already, string? hintText = null)
        {
            var have = new HashSet<string>(already, StringComparer.OrdinalIgnoreCase);
            var chosen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<AppFinder.AppEntry> all = new();

            var title = new TextBlock { Text = "Добавить приложения" };
            title.SetResourceReference(FrameworkElement.StyleProperty, "H2");
            title.FontSize = 18;
            var hint = new TextBlock
            {
                Text = hintText ?? "Звук отмеченных программ будет писаться в откат отдельно — например, только Discord или только игра. Сверху — те, что сейчас играют звук.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 12),
                LineHeight = 19,
            };
            hint.SetResourceReference(FrameworkElement.StyleProperty, "Muted");
            hint.FontSize = 12.5;

            var search = Ui.Search("Название приложения");
            search.Margin = new Thickness(0, 0, 0, 10);
            var list = new StackPanel();
            var scroll = new ScrollViewer { Content = list, Height = 330, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 6, 0) };
            var status = new TextBlock { Text = "Ищу запущенные приложения…", Margin = new Thickness(4, 10, 0, 0) };
            status.SetResourceReference(FrameworkElement.StyleProperty, "Muted");
            list.Children.Add(status);

            var refresh = new Button { Content = Ui.Label("refresh-cw", "Обновить список") };
            refresh.SetResourceReference(FrameworkElement.StyleProperty, "GhostBtn");
            var cancel = new Button { Content = "Отмена", IsCancel = true };
            cancel.SetResourceReference(FrameworkElement.StyleProperty, "GhostBtn");
            var ok = new Button { Content = "Добавить", IsDefault = true, Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(22, 0, 22, 0), IsEnabled = false };
            ok.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryBtn");

            var buttons = new DockPanel { Margin = new Thickness(0, 16, 0, 0), LastChildFill = false };
            DockPanel.SetDock(ok, Dock.Right);
            DockPanel.SetDock(cancel, Dock.Right);
            buttons.Children.Add(refresh);
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);

            var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
            panel.Children.Add(title);
            panel.Children.Add(hint);
            panel.Children.Add(search);
            panel.Children.Add(scroll);
            panel.Children.Add(buttons);

            var root = new Border { Child = panel };
            root.SetResourceReference(FrameworkElement.StyleProperty, "DialogRoot");

            var w = new Window
            {
                Owner = owner,
                Width = 560,
                SizeToContent = SizeToContent.Height,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = owner?.Topmost ?? false,
                WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                Content = root,
                Title = "Добавить приложения",
            };
            w.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            w.SetResourceReference(Control.FontFamilyProperty, "UiFont");
            w.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is Border or StackPanel or TextBlock)
                    try { w.DragMove(); } catch { }
            };

            void Render()
            {
                list.Children.Clear();
                string q = search.Text.Trim();
                var items = all.Where(a => q.Length == 0 || a.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                                                      || a.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
                if (items.Count == 0)
                {
                    var empty = new TextBlock { Text = all.Count == 0 ? "Ничего не нашлось. Запустите нужную программу и нажмите «Обновить список»." : "Ничего не нашлось.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 10, 0, 0) };
                    empty.SetResourceReference(FrameworkElement.StyleProperty, "Muted");
                    list.Children.Add(empty);
                    return;
                }
                foreach (var a in items) list.Children.Add(Row(a));
            }

            UIElement Row(AppFinder.AppEntry a)
            {
                bool added = have.Contains(a.Name);
                var name = new TextBlock { Text = a.Title, FontWeight = FontWeights.SemiBold, FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 330 };
                var exe = new TextBlock { Text = a.Name + ".exe" + (added ? ", уже добавлено" : ""), FontSize = 11.5 };
                exe.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(name);
                info.Children.Add(exe);

                var content = new DockPanel { LastChildFill = true, Width = 420 };
                if (a.PlayingAudio)
                {
                    var badge = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 2, 8, 2), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
                    badge.SetResourceReference(Border.BackgroundProperty, "SoftBrush");
                    var bt = new TextBlock { Text = "играет звук", FontSize = 11, FontWeight = FontWeights.SemiBold };
                    bt.SetResourceReference(TextBlock.ForegroundProperty, "Accent2Brush");
                    badge.Child = bt;
                    DockPanel.SetDock(badge, Dock.Right);
                    content.Children.Add(badge);
                }
                content.Children.Add(info);

                var cb = new CheckBox { Content = content, IsChecked = added || chosen.Contains(a.Name), IsEnabled = !added, Margin = new Thickness(10, 8, 10, 8) };
                cb.Checked += (_, _) => { chosen.Add(a.Name); ok.IsEnabled = chosen.Count > 0; };
                cb.Unchecked += (_, _) => { chosen.Remove(a.Name); ok.IsEnabled = chosen.Count > 0; };

                var row = new Border { CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 0, 4), Child = cb, Background = Brushes.Transparent };
                row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "HoverBrush");
                row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
                return row;
            }

            async void Load()
            {
                list.Children.Clear();
                list.Children.Add(status);
                refresh.IsEnabled = false;
                try { all = await Task.Run(AppFinder.ListApps); }
                catch { all = new(); }
                refresh.IsEnabled = true;
                Render();
            }

            search.TextChanged += (_, _) => Render();
            refresh.Click += (_, _) => Load();
            ok.Click += (_, _) => w.DialogResult = true;
            w.Loaded += (_, _) => { search.Focus(); Load(); };
            return w.ShowDialog() == true ? chosen.ToList() : null;
        }
    }
}
