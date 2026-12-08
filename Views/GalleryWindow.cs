using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using DazzlePad.Audio;
using DazzlePad.Core;
using DazzlePad.Input;

namespace DazzlePad.Views
{
    /// <summary>
    /// Галерея откатов (как галерея NVIDIA): все откаты по дням, волна, источники, быстрые действия.
    /// </summary>
    public sealed class GalleryWindow : Window
    {
        readonly MainWindow _main;
        readonly StackPanel _list = new();
        readonly TextBox _search = new() { Padding = new Thickness(10, 7, 10, 7), Width = 260 };
        readonly TextBlock _summary = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5, Margin = new Thickness(14, 0, 0, 0) };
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
            var title = new TextBlock { Text = "🎞  Галерея откатов", FontSize = 20, VerticalAlignment = VerticalAlignment.Center };
            title.SetResourceReference(StyleProperty, "H2");
            var close = new Button { Content = "" };
            close.SetResourceReference(StyleProperty, "TitleBtn");
            close.Click += (_, _) => Close();
            var head = new DockPanel { Background = Brushes.Transparent, Margin = new Thickness(0, 0, 0, 14) };
            DockPanel.SetDock(close, Dock.Right);
            head.Children.Add(close);
            head.Children.Add(title);
            head.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };

            // ---- фильтры
            var ph = new TextBlock { Text = "🔍  Поиск…", IsHitTestVisible = false, Margin = new Thickness(13, 8, 0, 0), Opacity = 0.6 };
            var searchBox = new Grid { Margin = new Thickness(0, 0, 14, 0) };
            searchBox.Children.Add(_search);
            searchBox.Children.Add(ph);
            _search.TextChanged += (_, _) => { ph.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Build(); };
            var filters = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var (id, label) in ReplayGallery.Filters)
            {
                var rb = new RadioButton { Content = label, GroupName = "gf", IsChecked = id == "all", Margin = new Thickness(0, 0, 6, 0) };
                rb.SetResourceReference(StyleProperty, "Chip");
                string f = id;
                rb.Checked += (_, _) => { _filter = f; Build(); };
                filters.Children.Add(rb);
            }
            _summary.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            _sortBtn.Margin = new Thickness(8, 0, 0, 0);
            _sortBtn.SetResourceReference(StyleProperty, "GhostBtn");
            _sortBtn.Click += (_, _) => SortMenu();
            filters.Children.Add(_sortBtn);
            var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            DockPanel.SetDock(searchBox, Dock.Left);
            bar.Children.Add(searchBox);
            bar.Children.Add(filters);
            bar.Children.Add(_summary);

            var scroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };
            var root = new DockPanel { Margin = new Thickness(24, 18, 18, 18) };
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

        readonly Button _sortBtn = new() { Padding = new Thickness(12, 6, 12, 6) };

        void SortMenu()
        {
            var m = new ContextMenu { PlacementTarget = _sortBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var (id, t) in ReplayGallery.Sorts)
            {
                var mi = new MenuItem { Header = t, IsCheckable = true, IsChecked = id == App.Settings.GallerySort };
                string v = id;
                mi.Click += (_, _) => { App.Settings.GallerySort = v; App.Settings.Save(); Build(); };
                m.Items.Add(mi);
            }
            m.IsOpen = true;
        }

        IEnumerable<Sound> Filtered() => ReplayGallery.Query(_filter, App.Settings.GallerySort, _search.Text);

        void Build()
        {
            _list.Children.Clear();
            _playButtons.Clear();
            var items = Filtered().ToList();
            long size = 0;
            foreach (var s in items) try { size += new FileInfo(s.FullPath).Length; } catch { }
            int all = App.Library.Sounds.Count(s => s.IsReplay);
            _summary.Text = $"{items.Count} из {all} · {size / 1048576.0:0} МБ" + (App.Settings.MaxReplays > 0 ? $" · хранятся последние {App.Settings.MaxReplays} (избранные — всегда)" : "");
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
            _sortBtn.Content = "⇅  " + ReplayGallery.SortTitle(App.Settings.GallerySort) + "  ▾";
            if (!ReplayGallery.ByDate(App.Settings.GallerySort)) { foreach (var s in items) _list.Children.Add(Row(s)); return; }
            foreach (var day in items.GroupBy(s => s.Added.Date))
            {
                var h = new TextBlock { Text = $"{ReplayGallery.DayLabel(day.Key)}  ·  {day.Count()}", Margin = new Thickness(4, 14, 0, 8) };
                h.SetResourceReference(StyleProperty, "Caps");
                _list.Children.Add(h);
                foreach (var s in day) _list.Children.Add(Row(s));
            }
        }

        FrameworkElement Row(Sound s)
        {
            // волна
            var wave = new Canvas { Width = 180, Height = 40, ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
            ReplayGallery.LoadWave(s, wave, Dispatcher);

            var name = new TextBlock { Text = (s.Favorite ? "★ " : "") + s.Name, FontWeight = FontWeights.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
            var meta = new TextBlock { Text = $"{s.Added:HH:mm}  ·  {MainWindow.Fmt(s.Duration)}", FontSize = 12, Margin = new Thickness(0, 3, 0, 0) };
            meta.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            var srcs = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
            foreach (var st in s.Stems)
            {
                string icon = st.Key == "mic" ? "🎙 " : st.Key == "system" ? "🔊 " : st.Key == AudioDoc.InsertKey ? "" : "🎯 ";
                var chip = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 1, 7, 2), Margin = new Thickness(0, 0, 5, 3), Opacity = st.On ? 1 : 0.5,
                                        Child = new TextBlock { Text = icon + (StemMix.IsApp(st.Key) ? st.Title : StemMix.TitleFor(st.Key) is { Length: > 0 } t ? t : st.Title), FontSize = 11 },
                                        ToolTip = st.On ? "Слышно в откате" : "Записано, но выключено — включите в редакторе" };
                chip.SetResourceReference(Border.BackgroundProperty, "PanelAltBrush");
                srcs.Children.Add(chip);
            }
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(name);
            info.Children.Add(meta);
            if (s.Stems.Count > 0) info.Children.Add(srcs);

            Button B(string text, string tip, Action act, string style = "GhostBtn")
            {
                var b = new Button { Content = text, ToolTip = tip, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(4, 0, 0, 0), MinWidth = 38 };
                b.SetResourceReference(StyleProperty, style);
                b.Click += (_, _) => act();
                return b;
            }
            var play = B("🎧", "Прослушать только себе", () => { if (App.Audio.IsPlaying(s.Id)) App.Audio.StopKey(s.Id); else _main.PlaySound(s, monitorOnly: true); });
            _playButtons[s.Id] = play;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            buttons.Children.Add(play);
            buttons.Children.Add(B("📢", "Включить в эфир", () => _main.PlaySound(s), "PrimaryBtn"));
            buttons.Children.Add(B("✂", "Редактор: обрезать, вырезать, источники", () => AudioEditor.Show(_main, s)));
            buttons.Children.Add(B("📤", "В чат: mp3 в буфер обмена", () => _main.ShareSound(s)));
            buttons.Children.Add(B(s.Favorite ? "★" : "☆", s.Favorite ? "Убрать из избранного" : "В избранное — не удалится по лимиту", () => { s.Favorite = !s.Favorite; App.Library.Commit(); }));
            var more = B("⋯", "Ещё", () => { });
            more.Click += (_, _) => More(s, more);
            buttons.Children.Add(more);

            var dock = new DockPanel();
            DockPanel.SetDock(wave, Dock.Left);
            DockPanel.SetDock(buttons, Dock.Right);
            dock.Children.Add(wave);
            dock.Children.Add(buttons);
            dock.Children.Add(info);
            var row = new Border { Child = dock, CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 8), BorderThickness = new Thickness(1) };
            row.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
            row.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "HoverBrush");
            row.MouseLeave += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
            return row;
        }

        void More(Sound s, FrameworkElement target)
        {
            var m = new ContextMenu { PlacementTarget = target, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            MenuItem Item(string h, Action a) { var mi = new MenuItem { Header = h }; mi.Click += (_, _) => a(); return mi; }
            m.Items.Add(Item("✎   Переименовать…", () =>
            {
                var name = InputDialog.Ask(this, "Переименовать откат", "Новое название", s.Name);
                if (string.IsNullOrWhiteSpace(name)) return;
                s.Name = name.Trim();
                App.Library.Commit();
            }));
            var move = new MenuItem { Header = "⇢   Перенести в категорию" };
            foreach (var c in App.Library.Categories.Where(c => c != Library.ReplayCategory))
            {
                string cat = c;
                move.Items.Add(Item(cat, () => { s.Category = cat; App.Library.Commit(); }));
            }
            if (move.Items.Count > 0) m.Items.Add(move);
            m.Items.Add(Item("📂   Показать в папке", () => { try { Process.Start("explorer.exe", "/select,\"" + s.FullPath + "\""); } catch { } }));
            m.Items.Add(new Separator());
            m.Items.Add(Item("🗑   Удалить", () =>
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
                b.Content = App.Audio.IsPlaying(id) ? "■" : "🎧";
        }

    }
}
