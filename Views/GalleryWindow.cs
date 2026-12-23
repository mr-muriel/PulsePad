using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DazzlePad.Audio;
using DazzlePad.Controls;
using DazzlePad.Core;
using DazzlePad.Input;

namespace DazzlePad.Views
{
    /// <summary>
    /// Галерея откатов : все откаты по дням, волна, источники, быстрые действия.
    /// </summary>
    public sealed class GalleryWindow : Window
    {
        readonly MainWindow _main;
        readonly StackPanel _list = new();
        readonly TextBox _search = Ui.Search("Название отката");
        readonly TextBlock _summary = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Right };
        string _filter = "all";
        readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(300) };
        readonly Dictionary<string, Button> _playButtons = new();

        public GalleryWindow(MainWindow main)
        {
            _main = main;
            Owner = null;
            Title = "Галерея откатов — PulsePad";
            Width = 1000;
            Height = 760;
            MinWidth = 760;
            MinHeight = 480;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            SetResourceReference(ForegroundProperty, "TextBrush");
            SetResourceReference(FontFamilyProperty, "UiFont");
            try { Icon = main.Icon; } catch { }

            // ---- шапка
            var title = new TextBlock { Text = "Галерея откатов", FontSize = 20, VerticalAlignment = VerticalAlignment.Center };
            title.SetResourceReference(StyleProperty, "H2");
            var close = new Button { Content = Ui.Ico("x", 17) };
            close.SetResourceReference(StyleProperty, "CloseBtn");
            close.Click += (_, _) => Close();
            var head = new DockPanel { Background = Brushes.Transparent, Margin = new Thickness(0, 0, 0, 14) };
            DockPanel.SetDock(close, Dock.Right);
            head.Children.Add(close);
            head.Children.Add(title);
            head.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };

            // ---- фильтры
            _search.Width = 240;
            _search.Margin = new Thickness(0, 0, 12, 0);
            _search.TextChanged += (_, _) => Build();
            var filters = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var (id, label) in ReplayGallery.Filters)
            {
                var rb = new RadioButton { Content = label, GroupName = "gf", IsChecked = id == "all", Margin = new Thickness(0, 0, 4, 0) };
                rb.SetResourceReference(StyleProperty, "Chip");
                string f = id;
                rb.Checked += (_, _) => { _filter = f; Build(); };
                filters.Children.Add(rb);
            }
            _summary.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            var sort = ReplayGallery.SortButton(() => App.Settings.GallerySort, v => { App.Settings.GallerySort = v; App.Settings.Save(); Build(); });
            sort.Margin = new Thickness(8, 0, 0, 0);
            filters.Children.Add(sort);
            var bar = new DockPanel { Margin = new Thickness(0, 0, 8, 6) };
            bar.Children.Add(_search);
            bar.Children.Add(filters);
            bar.Children.Add(_summary);

            var scroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };
            var root = new DockPanel { Margin = new Thickness(24, 14, 16, 16) };
            DockPanel.SetDock(head, Dock.Top);
            DockPanel.SetDock(bar, Dock.Top);
            root.Children.Add(head);
            root.Children.Add(bar);
            root.Children.Add(scroll);
            var card = new Border { Child = root };
            card.SetResourceReference(StyleProperty, "DialogRoot");
            Content = card;

            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
            App.Library.Changed += LibChanged;
            Closed += (_, _) => { App.Library.Changed -= LibChanged; _timer.Stop(); };
            _timer.Tick += (_, _) => UpdatePlaying();
            _timer.Start();
            Build();
        }

        void LibChanged() => Dispatcher.BeginInvoke(new Action(Build));

        IEnumerable<Sound> Filtered() => ReplayGallery.Query(_filter, App.Settings.GallerySort, _search.Text);

        void Build()
        {
            _list.Children.Clear();
            _playButtons.Clear();
            var items = Filtered().ToList();
            long size = 0;
            foreach (var s in items) try { size += new FileInfo(s.FullPath).Length; } catch { }
            int all = App.Library.Sounds.Count(s => s.IsReplay);
            _summary.Text = $"{items.Count} из {all}, {size / 1048576.0:0} МБ";
            _summary.ToolTip = App.Settings.MaxReplays > 0 ? $"Хранятся последние {App.Settings.MaxReplays}, избранные — всегда" : null;
            if (items.Count == 0)
            {
                var none = new TextBlock
                {
                    Text = all == 0 ? $"Откатов пока нет. Нажмите {Hotkey.Pretty(App.Settings.HkReplayQuick)} в игре — и здесь появится первый." : "Ничего не найдено.",
                    Margin = new Thickness(4, 30, 0, 0), FontSize = 14,
                };
                none.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                _list.Children.Add(none);
                return;
            }
            if (!ReplayGallery.ByDate(App.Settings.GallerySort)) { foreach (var s in items) _list.Children.Add(Row(s)); return; }
            foreach (var day in items.GroupBy(s => s.Added.Date))
            {
                var h = new TextBlock { Text = ReplayGallery.DayLabel(day.Key), Margin = new Thickness(12, 14, 0, 6) };
                h.SetResourceReference(StyleProperty, "Caps");
                _list.Children.Add(h);
                foreach (var s in day) _list.Children.Add(Row(s));
            }
        }

        FrameworkElement Row(Sound s)
        {
            var wave = ReplayGallery.Wave(s, 34);
            wave.Width = 190;
            wave.VerticalAlignment = VerticalAlignment.Center;
            wave.Margin = new Thickness(0, 0, 18, 0);

            var name = new TextBlock { Text = s.Name, FontWeight = FontWeights.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
            var meta = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0) };
            TextBlock Muted(string t, double left = 0)
            {
                var tb = new TextBlock { Text = t, FontSize = 12.5, Margin = new Thickness(left, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                tb.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                return tb;
            }
            meta.Children.Add(Muted($"{s.Added:HH:mm}, {MainWindow.Fmt(s.Duration)}"));
            foreach (var st in s.Stems)
            {
                var ico = Ui.Ico(StemMix.IconFor(st.Key), 13).Tint("MutedBrush");
                var src = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 0, 0, 0), Opacity = st.On ? 1 : 0.5, Background = Brushes.Transparent,
                                           ToolTip = st.On ? "Слышно в откате" : "Записано, но выключено. Включается в редакторе" };
                src.Children.Add(ico);
                src.Children.Add(Muted(StemMix.IsApp(st.Key) ? st.Title : StemMix.Clean(st.Title), 5));
                meta.Children.Add(src);
            }
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(name);
            info.Children.Add(meta);

            var play = ReplayGallery.IconButton("headphones", "Прослушать только себе",
                () => { if (App.Audio.IsPlaying(s.Id)) App.Audio.StopKey(s.Id); else _main.PlaySound(s, monitorOnly: true); });
            _playButtons[s.Id] = play;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            buttons.Children.Add(play);
            buttons.Children.Add(ReplayGallery.AirButton(() => _main.PlaySound(s)));
            buttons.Children.Add(ReplayGallery.IconButton("scissors", "Редактор: обрезать, вырезать, источники", () => AudioEditor.Show(_main, s)));
            buttons.Children.Add(ReplayGallery.IconButton("send", "В чат: mp3 в буфер обмена", () => _main.ShareSound(s)));
            buttons.Children.Add(ReplayGallery.StarButton(s));
            var more = ReplayGallery.IconButton("ellipsis", "Ещё", () => { });
            more.Click += (_, _) => More(s, more);
            buttons.Children.Add(more);

            var dock = new DockPanel();
            DockPanel.SetDock(wave, Dock.Left);
            DockPanel.SetDock(buttons, Dock.Right);
            dock.Children.Add(wave);
            dock.Children.Add(buttons);
            dock.Children.Add(info);
            var row = new Border { Child = dock, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 9, 8, 9), Margin = new Thickness(0, 0, 0, 2), Background = Brushes.Transparent };
            row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "OverlayBrush");
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            return row;
        }

        void More(Sound s, FrameworkElement target)
        {
            var m = new ContextMenu { PlacementTarget = target, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            MenuItem Item(object h, Action a) { var mi = new MenuItem { Header = h }; mi.Click += (_, _) => a(); return mi; }
            m.Items.Add(Item(Ui.Label("pencil", "Переименовать…"), () =>
            {
                var name = InputDialog.Ask(this, "Переименовать откат", "Новое название", s.Name);
                if (string.IsNullOrWhiteSpace(name)) return;
                s.Name = name.Trim();
                App.Library.Commit();
            }));
            var move = new MenuItem { Header = Ui.Label("corner-down-right", "Перенести в категорию") };
            foreach (var c in App.Library.Categories.Where(c => c != Library.ReplayCategory))
            {
                string cat = c;
                move.Items.Add(Item(cat, () => { s.Category = cat; App.Library.Commit(); }));
            }
            if (move.Items.Count > 0) m.Items.Add(move);
            m.Items.Add(Item(Ui.Label("folder-open", "Показать в папке"), () => { try { Process.Start("explorer.exe", "/select,\"" + s.FullPath + "\""); } catch { } }));
            m.Items.Add(new Separator());
            m.Items.Add(Item(Ui.Label("trash-2", "Удалить"), () =>
            {
                if (!Dlg.Confirm(this, $"«{s.Name}» уйдёт в корзину (через 30 дней удалится насовсем).", "Удалить откат?", "Удалить", danger: true)) return;
                App.Audio.StopKey(s.Id);
                App.Library.Remove(s);
            }));
            m.IsOpen = true;
        }

        void UpdatePlaying()
        {
            foreach (var (id, b) in _playButtons)
                Ui.SetIcon(b, App.Audio.IsPlaying(id) ? "stop-fill" : "headphones");
        }

    }
}
