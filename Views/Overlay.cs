using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using DazzlePad.Audio;
using DazzlePad.Controls;
using DazzlePad.Core;
using DazzlePad.Input;

namespace DazzlePad.Views
{
    /// <summary>
    /// Всё «как в NVIDIA»: уведомление в углу поверх игры, значок «откат пишется», панель-оверлей по горячей клавише.
    /// Работает поверх игр в оконном режиме и «без рамки» (полноэкранный эксклюзивный режим Windows не даёт перекрыть ничем).
    /// </summary>
    public static class Overlay
    {
        // ================================================================ Win32
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, System.Text.StringBuilder sb, int max);

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

        const int GWL_EXSTYLE = -20;
        const long WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
        static readonly IntPtr HWND_TOPMOST = new(-1);
        const uint SWP_NOSIZE = 0x1, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;

        internal static void MakeOverlay(Window w, bool clickThrough, bool noActivate = true)
        {
            w.SourceInitialized += (_, _) =>
            {
                var h = new WindowInteropHelper(w).Handle;
                long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64() | WS_EX_TOOLWINDOW;
                if (noActivate) ex |= WS_EX_NOACTIVATE;
                if (clickThrough) ex |= WS_EX_TRANSPARENT;
                SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(ex));
            };
        }

        /// <summary>Экран, на котором окно поверх (игра) — в пикселях.</summary>
        static RECT MonitorOfForeground()
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfoW(MonitorFromWindow(GetForegroundWindow(), 2 /* NEAREST */), ref mi);
            return mi.rcMonitor;
        }

        public static bool PulsePadInFront()
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
            return pid == Environment.ProcessId;
        }

        /// <summary>Поверх развёрнуто на весь экран окно (игра, видео) — не рабочий стол.</summary>
        public static bool FullscreenInFront()
        {
            var fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || PulsePadInFront()) return false;
            var sb = new System.Text.StringBuilder(64);
            GetClassNameW(fg, sb, 64);
            string cls = sb.ToString();
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;
            if (!GetWindowRect(fg, out var r)) return false;
            var m = MonitorOfForeground();
            return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
        }

        /// <summary>Поставить окно в угол экрана с игрой (в пикселях, без активации).</summary>
        static void PlaceInCorner(Window w, string corner, int margin = 24)
        {
            var h = new WindowInteropHelper(w).Handle;
            if (h == IntPtr.Zero || !GetWindowRect(h, out var r)) return;
            int ww = r.Right - r.Left, wh = r.Bottom - r.Top;
            var m = MonitorOfForeground();
            int x = corner.EndsWith("l") ? m.Left + margin : m.Right - ww - margin;
            int y = corner.StartsWith("b") ? m.Bottom - wh - margin - 40 : m.Top + margin;
            SetWindowPos(h, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }

        /// <summary>Поставить окно по центру экрана с игрой; размер окна не меняется.</summary>
        internal static void CenterOnGame(Window w)
        {
            var h = new WindowInteropHelper(w).Handle;
            var m = MonitorOfForeground();
            // второй проход — после пересчёта масштаба, если у этого экрана другой DPI
            for (int i = 0; i < 2; i++)
            {
                if (!GetWindowRect(h, out var r)) return;
                int ww = r.Right - r.Left, wh = r.Bottom - r.Top;
                SetWindowPos(h, HWND_TOPMOST, (m.Left + m.Right - ww) / 2, (m.Top + m.Bottom - wh) / 2, 0, 0, SWP_NOSIZE | SWP_SHOWWINDOW);
                w.UpdateLayout();
            }
        }

        static Window Bare(bool clickThrough, bool noActivate = true)
        {
            var w = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true, ShowActivated = !noActivate,
                SizeToContent = SizeToContent.WidthAndHeight, Left = -10000, Top = -10000, Focusable = !noActivate,
            };
            w.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            w.SetResourceReference(Control.FontFamilyProperty, "UiFont");
            MakeOverlay(w, clickThrough, noActivate);
            return w;
        }

        // ================================================================ уведомление в углу
        static Window? _toast;
        static Icon _toastIcon = null!;
        static TextBlock _toastTitle = null!, _toastSub = null!;
        static DispatcherTimer? _toastTimer;

        /// <summary>Плашка в углу экрана с игрой, как «Повтор сохранён» у NVIDIA.</summary>
        public static void Toast(string title, string subtitle = "", string icon = "history")
        {
            var S = App.Settings;
            if (!S.OverlayToasts) return;
            if (_toast == null)
            {
                _toastIcon = new Icon { Size = 22, Margin = new Thickness(0, 0, 14, 0) };
                _toastIcon.SetResourceReference(Icon.ForegroundProperty, "AccentBrush");
                _toastTitle = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, MaxWidth = 380, TextTrimming = TextTrimming.CharacterEllipsis };
                _toastSub = new TextBlock { FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0), MaxWidth = 380, TextTrimming = TextTrimming.CharacterEllipsis };
                _toastSub.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                texts.Children.Add(_toastTitle);
                texts.Children.Add(_toastSub);
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(_toastIcon);
                row.Children.Add(texts);
                var card = new Border { Child = row, CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 12, 20, 12), BorderThickness = new Thickness(1), Margin = new Thickness(12) };
                card.SetResourceReference(Border.BackgroundProperty, "ToastBrush");
                card.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
                card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.45 };
                _toast = Bare(clickThrough: true);
                _toast.Content = card;
                _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.2) };
                _toastTimer.Tick += (_, _) =>
                {
                    _toastTimer.Stop();
                    var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(350));
                    fade.Completed += (_, _) => { if (_toast.Opacity < 0.05) _toast.Hide(); };
                    _toast.BeginAnimation(UIElement.OpacityProperty, fade);
                };
            }
            _toastIcon.Kind = icon;
            _toastTitle.Text = title;
            _toastSub.Text = subtitle;
            _toastSub.Visibility = subtitle.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _toast.BeginAnimation(UIElement.OpacityProperty, null);
            _toast.Opacity = 0;
            _toast.Show();
            _toast.UpdateLayout();
            PlaceInCorner(_toast, S.OverlayCorner);
            _toast.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)));
            _toastTimer!.Stop();
            _toastTimer.Start();
        }

        // ================================================================ значок «откат пишется»
        static Window? _ind;
        static TextBlock _indText = null!;
        static string _indCorner = "";

        /// <summary>Раз в полсекунды: показать/спрятать значок «⟲ REC».</summary>
        public static void UpdateIndicator()
        {
            var S = App.Settings;
            bool rec = App.Audio.Recording;
            bool show = rec && S.IndicatorMode != "off" && !PulsePadInFront()
                        && (S.IndicatorMode == "always" || FullscreenInFront())
                        && (_panel == null || !_panel.IsVisible);
            if (!show)
            {
                _ind?.Hide();
                return;
            }
            if (_ind == null)
            {
                var dot = new Ellipse { Width = 9, Height = 9, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                dot.SetResourceReference(Shape.FillProperty, "DangerBrush");
                var pulse = new DoubleAnimation(1, 0.35, TimeSpan.FromSeconds(1)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
                dot.BeginAnimation(UIElement.OpacityProperty, pulse);
                _indText = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.White };
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(dot);
                row.Children.Add(_indText);
                var pill = new Border { Child = row, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 12, 5), Background = new SolidColorBrush(Color.FromArgb(0xA6, 0x10, 0x10, 0x14)) };
                _ind = Bare(clickThrough: true);
                _ind.Content = pill;
                _ind.Opacity = 0.9;
            }
            _indText.Text = $"Откат {MainWindow.Fmt(App.Audio.Replay.CapacitySec)}";
            if (!_ind.IsVisible || _indCorner != S.IndicatorCorner)
            {
                _ind.Show();
                _ind.UpdateLayout();
                _indCorner = S.IndicatorCorner;
            }
            PlaceInCorner(_ind, S.IndicatorCorner, 14);
        }

        // ================================================================ панель по горячей клавише
        static OverlayPanel? _panel;

        public static void TogglePanel(MainWindow main)
        {
            if (_panel != null && _panel.IsVisible) { _panel.Close(); return; }
            _panel = new OverlayPanel(main);
            _panel.Closed += (_, _) => _panel = null;
            _panel.Open();
        }

        public static void CloseAll()
        {
            RadialMenu.CloseAny();
            try { _panel?.Close(); } catch { }
            try { _toast?.Close(); } catch { }
            try { _ind?.Close(); } catch { }
            _toast = null;
            _ind = null;
        }

        /// <summary>Полупрозрачная панель на весь экран с игрой: откат, эфир, источники, плеер, последние откаты.</summary>
        sealed class OverlayPanel : Window
        {
            readonly MainWindow _main;
            AppSettings S => App.Settings;
            ReplayRecorder Rec => App.Audio.Replay;
            RoutingPanel _routing = null!;
            readonly StackPanel _recent = new();
            readonly TextBox _search = Ui.Search("Название звука");
            readonly WrapPanel _cats = new() { Margin = new Thickness(0, 0, 0, 4) };
            readonly WrapPanel _filters = new();
            static readonly SoundFilter F = new();   // выбранное помнится, пока программа открыта
            int _shown = PageSize;
            const int PageSize = 60;
            readonly Dictionary<string, Button> _playBtns = new();
            const double Gap = 10;
            readonly TextBlock _clock = new() { FontSize = 15, Margin = new Thickness(14, 3, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            TextBlock? _galleryTitle;
            readonly TextBlock _recInfo = new() { FontSize = 13, LineHeight = 19, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) };
            readonly TextBlock _nowPlaying = new() { FontSize = 13, LineHeight = 19, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 14) };
            readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };

            public OverlayPanel(MainWindow main)
            {
                _main = main;
                WindowStyle = WindowStyle.None;
                AllowsTransparency = true;
                ResizeMode = ResizeMode.NoResize;
                ShowInTaskbar = false;
                Topmost = true;
                Background = new SolidColorBrush(Color.FromArgb(0xC4, 0x06, 0x06, 0x0A));
                SetResourceReference(ForegroundProperty, "TextBrush");
                SetResourceReference(FontFamilyProperty, "UiFont");
                MakeOverlay(this, clickThrough: false, noActivate: false);
                Opacity = 0;

                // ---- шапка: название слева, как закрыть — справа
                var title = new DockPanel { Margin = new Thickness(4, 0, 4, 16) };
                var white = Brushes.White;
                var dim = new SolidColorBrush(Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF));
                var hint = new TextBlock
                {
                    Text = "Закрыть: Esc" + (Hotkey.Pretty(S.HkOverlay) is { Length: > 0 } hk ? " или " + hk : ""),
                    FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Foreground = dim,
                };
                DockPanel.SetDock(hint, Dock.Right);
                title.Children.Add(hint);
                title.Children.Add(new TextBlock { Text = "PulsePad", FontSize = 22, FontWeight = FontWeights.Bold, Foreground = white, VerticalAlignment = VerticalAlignment.Center });
                _clock.Foreground = dim;
                title.Children.Add(_clock);

                var tiles = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 0, -Gap, Gap) };
                foreach (var t in new[] { ReplayTile(), VoiceTile(), PlayerTile() })
                {
                    t.Margin = new Thickness(0, 0, Gap, 0);
                    tiles.Children.Add(t);
                }

                // ---- два отдельных списка: куда играть и что записывать
                _routing = new RoutingPanel(main, stacked: false);
                var srcCard = new Border { Child = _routing, CornerRadius = new CornerRadius(14), Padding = new Thickness(18, 16, 18, 16), Margin = new Thickness(0, 0, 0, Gap) };
                srcCard.SetResourceReference(Border.BackgroundProperty, "PanelBrush");

                // ---- все звуки: категории, фильтры, поиск, сортировка
                var recentCard = Tile("Звуки");
                var gsp = (StackPanel)recentCard.Child;
                _galleryTitle = (TextBlock)gsp.Children[0];
                _search.TextChanged += (_, _) => { _shown = PageSize; BuildRecent(); };
                _search.Width = 240;
                _search.Margin = new Thickness(0, 0, 12, 8);
                gsp.Children.Add(_cats);
                gsp.Children.Add(_filters);
                gsp.Children.Add(_recent);

                // ширина не зависит от содержимого: при пустом поиске карточки не «схлопываются»
                var col = new StackPanel { MaxWidth = 1160, Margin = new Thickness(40, 48, 40, 40) };
                col.Children.Add(title);
                col.Children.Add(tiles);
                col.Children.Add(srcCard);
                col.Children.Add(recentCard);
                var scroll = new ScrollViewer { Content = col, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                Content = scroll;

                // щелчок по пустому месту — закрыть
                MouseLeftButtonDown += (_, e) => { if (e.OriginalSource == scroll || e.OriginalSource is ScrollContentPresenter || e.OriginalSource == this) Close(); };
                PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
                _timer.Tick += (_, _) => Refresh();
                Closed += (_, _) => _timer.Stop();
                App.Library.Changed += LibChanged;
                Closed += (_, _) => App.Library.Changed -= LibChanged;
            }

            void LibChanged() => Dispatcher.BeginInvoke(new Action(() => { BuildFilters(); BuildRecent(); }));

            public void Open()
            {
                Show();
                var h = new WindowInteropHelper(this).Handle;
                var m = MonitorOfForeground();
                // окно перекрывает весь экран с игрой (координаты в пикселях — WPF сам пересчитает масштаб)
                SetWindowPos(h, HWND_TOPMOST, m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top, SWP_SHOWWINDOW);
                Activate();
                Focus();
                _routing.Build();
                BuildFilters();
                BuildRecent();
                Refresh();
                _timer.Start();
                BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(140)));
            }

            // ---------------- плитки
            static Border Tile(string title)
            {
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
                var b = new Border { Child = sp, CornerRadius = new CornerRadius(14), Padding = new Thickness(18, 14, 18, 16) };
                b.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
                return b;
            }

            static Button Btn(object content, Action act, string? style = null, string? tip = null)
            {
                var b = new Button { Content = content, Margin = new Thickness(0, 0, 6, 6), ToolTip = tip };
                if (style != null) b.SetResourceReference(StyleProperty, style);
                b.Click += (_, _) => act();
                return b;
            }

            Border ReplayTile()
            {
                var tile = Tile("Сохранить последние");
                var sp = (StackPanel)tile.Child;
                _recInfo.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                sp.Children.Add(_recInfo);
                var row = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(0, 0, -6, 0) };
                foreach (var (label, sec) in new (string, double?)[] { ("15 с", 15), ("30 с", 30), ("1 мин", 60), ("Всё", null) })
                {
                    var b = Btn(label, () => { _main.QuickReplay(false, sec ?? Rec.FilledSec); BuildRecent(); });
                    b.Padding = new Thickness(0);
                    row.Children.Add(b);
                }
                sp.Children.Add(row);
                var pick = Btn(Ui.Label("history", "Выбрать кусок"), () => { Close(); _main.OpenReplay(); }, "PrimaryBtn", "Окно отката: послушать и выделить нужное");
                pick.Margin = new Thickness(0, 2, 0, 0);
                sp.Children.Add(pick);
                return tile;
            }

            CheckBox _voice = null!, _mute = null!;

            Border VoiceTile()
            {
                var tile = Tile("Эфир");
                var sp = (StackPanel)tile.Child;
                _voice = new CheckBox { Content = "Голос в эфир", Margin = new Thickness(0, 4, 0, 12) };
                _voice.Click += (_, _) => _main.SetVoice(_voice.IsChecked == true);
                _mute = new CheckBox { Content = "Глушить голос под звук", Margin = new Thickness(0, 0, 0, 18) };
                _mute.Click += (_, _) => _main.SetMuteWhilePlaying(_mute.IsChecked == true);
                sp.Children.Add(_voice);
                sp.Children.Add(_mute);
                var stop = Btn(Ui.Label("stop-fill", "Остановить все звуки", 13), () => App.Audio.StopAll());
                stop.Margin = new Thickness(0);
                sp.Children.Add(stop);
                return tile;
            }

            Button _toggle = null!;

            Border PlayerTile()
            {
                var tile = Tile("Плеер");
                var sp = (StackPanel)tile.Child;
                _nowPlaying.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                sp.Children.Add(_nowPlaying);
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(Btn(Ui.Ico("skip-back"), _main.PlayerPrev, tip: "Предыдущий трек"));
                _toggle = Btn(Ui.Ico("play-fill", 15), _main.PlayerToggle, tip: "Играть / пауза");
                row.Children.Add(_toggle);
                row.Children.Add(Btn(Ui.Ico("skip-forward"), () => _main.PlayerNext(false), tip: "Следующий трек"));
                sp.Children.Add(row);
                return tile;
            }

            // ---------------- фильтры
            void Changed() { _shown = PageSize; BuildFilters(); BuildRecent(); }

            void BuildFilters()
            {
                _cats.Children.Clear();
                var lib = App.Library;
                if (F.Category.Length > 0 && F.Category != "*none" && !lib.Categories.Contains(F.Category)) F.Category = "";
                void Cat(string key, string title, CategoryLook look, int count)
                {
                    if (count == 0 && key.Length > 0 && key != Library.ReplayCategory) return;
                    var row = new StackPanel { Orientation = Orientation.Horizontal };
                    string img = lib.CategoryIcons.TryGetValue(key, out var ic) ? Library.IconImage(ic) : "";
                    if (img.Length > 0) row.Children.Add(new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(4), Background = new ImageBrush(CoverHelper.Load(img, 48)) { Stretch = Stretch.UniformToFill } });
                    else if (look.Emoji.Length > 0) row.Children.Add(new TextBlock { Text = look.Emoji, Foreground = look.Brush, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
                    else row.Children.Add(new Icon { Kind = look.Kind, Size = 16, Foreground = look.Brush });
                    row.Children.Add(new TextBlock { Text = title, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                    var n = new TextBlock { Text = count.ToString(), Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 };
                    n.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                    row.Children.Add(n);
                    var rb = new RadioButton { Content = row, GroupName = "ovcat", IsChecked = F.Category == key, Margin = new Thickness(0, 0, 4, 8) };
                    rb.SetResourceReference(StyleProperty, "Chip");
                    rb.Checked += (_, _) => { F.Category = key; if (key != Library.ReplayCategory && key.Length > 0) F.Source = ""; Changed(); };
                    _cats.Children.Add(rb);
                }
                CategoryLook Theme(string icon, string color) => new(icon, "", Palette.Brush(ThemeManager.C(color)));
                Cat("", "Все", Theme("library", "AccentColor"), lib.Sounds.Count);
                Cat(Library.ReplayCategory, "Откаты", Theme("history", "Accent2Color"), lib.Sounds.Count(x => x.IsReplay));
                foreach (var c in lib.Categories.Where(c => c != Library.ReplayCategory)) Cat(c, c, CategoryLook.Of(c), lib.Sounds.Count(x => x.Category == c));
                Cat("*none", "Без категории", Theme("folder", "MutedColor"), lib.Sounds.Count(x => x.Category.Length == 0));

                _filters.Children.Clear();
                _filters.Children.Add(_search);
                _filters.Children.Add(Pick("calendar", SoundFilter.Dates, () => F.Date, v => F.Date = v));
                _filters.Children.Add(Pick("timer", SoundFilter.Lengths, () => F.Length, v => F.Length = v));
                var sources = lib.Sounds.Where(x => x.IsReplay).SelectMany(x => x.Stems).Select(x => x.Title).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
                if (F.Source.Length > 0 && !sources.Contains(F.Source, StringComparer.OrdinalIgnoreCase)) F.Source = "";
                if (sources.Count > 0 && F.Category is ("" or Library.ReplayCategory))
                    _filters.Children.Add(Pick("app-window", sources.Select(x => (x, x)).Prepend(("", "Любой источник")).ToArray(), () => F.Source, v => F.Source = v));
                _filters.Children.Add(Toggle("star", "Избранные", F.Favorite, v => F.Favorite = v));
                _filters.Children.Add(Toggle("keyboard", "С клавишей", F.Hotkey, v => F.Hotkey = v));
                var sort = ReplayGallery.SortButton(() => S.GallerySort, v => { S.GallerySort = v; S.Save(); BuildRecent(); });
                sort.Margin = new Thickness(4, 0, 4, 8);
                _filters.Children.Add(sort);
                if (F.Active || _search.Text.Length > 0)
                {
                    var reset = Btn(Ui.Label("x", "Сбросить"), () => { F.Reset(); _search.Text = ""; Changed(); }, "GhostBtn", "Убрать фильтры, оставить категорию");
                    reset.Margin = new Thickness(0, 0, 4, 8);
                    _filters.Children.Add(reset);
                }
                if (F.Category == Library.ReplayCategory)
                {
                    var win = Btn(Ui.Ico("maximize-2"), () => { Close(); _main.OpenGallery(); }, "GhostBtn", "Галерея откатов отдельным окном");
                    win.Margin = new Thickness(0, 0, 0, 8);
                    _filters.Children.Add(win);
                }
            }

            CheckBox Toggle(string icon, string text, bool on, Action<bool> set)
            {
                var cb = new CheckBox { Content = Ui.Label(icon, text), IsChecked = on, Margin = new Thickness(0, 0, 4, 8) };
                cb.SetResourceReference(StyleProperty, "CheckChip");
                cb.Click += (_, _) => { set(cb.IsChecked == true); Changed(); };
                return cb;
            }

            /// <summary>Фильтр со списком. Когда выбрано не «любое», кнопка подсвечена.</summary>
            Button Pick(string icon, (string id, string title)[] items, Func<string> get, Action<string> set)
            {
                string cur = get();
                var b = new Button { Content = Ui.Label(icon, items.FirstOrDefault(x => x.id == cur).title ?? items[0].title, 16, 8, tail: "chevron-down"), Padding = new Thickness(11, 0, 11, 0), Margin = new Thickness(0, 0, 4, 8) };
                b.SetResourceReference(StyleProperty, "GhostBtn");
                if (cur.Length > 0) { b.SetResourceReference(BackgroundProperty, "SelectedItemBrush"); b.SetResourceReference(ForegroundProperty, "TextBrush"); }
                b.Click += (_, _) =>
                {
                    var m = new ContextMenu { PlacementTarget = b, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
                    foreach (var (id, t) in items)
                    {
                        var mi = new MenuItem { Header = t, IsCheckable = true, IsChecked = id == cur };
                        mi.Click += (_, _) => { set(id); Changed(); };
                        m.Items.Add(mi);
                    }
                    m.IsOpen = true;
                };
                return b;
            }

            /// <summary>Звуки по выбранным фильтрам; при сортировке по дате — с заголовками дней.</summary>
            void BuildRecent()
            {
                _recent.Children.Clear();
                _playBtns.Clear();
                var list = ReplayGallery.Sort(F.Apply(App.Library.Sounds, _search.Text), S.GallerySort).ToList();
                int all = App.Library.Sounds.Count(F.InCategory);
                string title = F.Category switch { "" => "Все звуки", "*none" => "Без категории", var c => c };
                _galleryTitle!.Text = list.Count == all ? $"{title}, {all}" : $"{title}, {list.Count} из {all}";
                if (list.Count == 0)
                {
                    var none = new TextBlock
                    {
                        Text = all > 0 ? "Ничего не найдено. Нажмите «Сбросить» или выберите другую категорию."
                             : F.Category == Library.ReplayCategory ? "Откатов пока нет. Сохраните первый кнопкой выше." : "Здесь пока нет звуков.",
                        FontSize = 13.5, Margin = new Thickness(0, 14, 0, 14),
                    };
                    none.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                    _recent.Children.Add(none);
                    return;
                }
                var part = list.Take(_shown).ToList();
                IEnumerable<IGrouping<DateTime, Sound>> groups = ReplayGallery.ByDate(S.GallerySort)
                    ? part.GroupBy(x => x.Added.Date)
                    : part.GroupBy(_ => DateTime.MinValue);
                foreach (var g in groups)
                {
                    if (g.Key != DateTime.MinValue)
                    {
                        var h = new TextBlock { Text = ReplayGallery.DayLabel(g.Key), Margin = new Thickness(0, 10, 0, 8) };
                        h.SetResourceReference(StyleProperty, "Caps");
                        _recent.Children.Add(h);
                    }
                    var wrap = new TilePanel { MinItemWidth = 240, ItemHeight = 134, Spacing = 8 };
                    foreach (var snd in g) wrap.Children.Add(ClipTile(snd));
                    _recent.Children.Add(wrap);
                }
                if (list.Count > part.Count)
                {
                    var more = Btn($"Показать ещё {Math.Min(PageSize, list.Count - part.Count)}", () => { _shown += PageSize; BuildRecent(); });
                    more.HorizontalAlignment = HorizontalAlignment.Center;
                    more.Margin = new Thickness(0, 14, 0, 0);
                    _recent.Children.Add(more);
                }
            }

            FrameworkElement ClipTile(Sound s)
            {
                var wave = ReplayGallery.Wave(s, 34);
                wave.Margin = new Thickness(0, 0, 6, 9);
                if (!s.IsReplay || s.Color.Length > 0) wave.Brush = Palette.Brush(Palette.ForSound(s));
                var name = new TextBlock { Text = s.Name, FontWeight = FontWeights.SemiBold, FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = s.Name };
                string extra = s.IsReplay ? Ago(s.Added) : Hotkey.Pretty(s.Hotkey) is { Length: > 0 } k ? k : s.Category.Length > 0 ? s.Category : Ago(s.Added);
                var meta = new TextBlock { Text = $"{extra}, {MainWindow.Fmt(s.Duration)}", TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0) };
                meta.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                var play = ReplayGallery.IconButton("headphones", "Прослушать только себе",
                    () => { if (App.Audio.IsPlaying(s.Id)) App.Audio.StopKey(s.Id); else _main.PlaySound(s, monitorOnly: true); });
                _playBtns[s.Id] = play;
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-8, 5, 0, 0) };
                row.Children.Add(play);
                row.Children.Add(ReplayGallery.AirButton(() => _main.PlaySound(s)));
                row.Children.Add(ReplayGallery.IconButton("scissors", "Редактор: обрезать, вырезать, источники", () => { Close(); AudioEditor.Show(_main, s); }));
                row.Children.Add(ReplayGallery.IconButton("send", "В чат: mp3 в буфер обмена", () => _main.ShareSound(s)));
                row.Children.Add(ReplayGallery.StarButton(s));
                var sp = new StackPanel();
                sp.Children.Add(wave);
                sp.Children.Add(name);
                sp.Children.Add(meta);
                sp.Children.Add(row);
                var card = new Border { Child = sp, CornerRadius = new CornerRadius(10), Padding = new Thickness(13, 12, 6, 6) };
                if (s.IsReplay && s.Color.Length == 0) card.SetResourceReference(Border.BackgroundProperty, "PanelAltBrush");
                else card.Background = Palette.Brush(Palette.Pad(Palette.ForSound(s), lit: false));
                return card;
            }

            void Refresh()
            {
                double filled = Rec.FilledSec, cap = Rec.CapacitySec;
                _recInfo.Text = App.Audio.Recording
                    ? $"В буфере {MainWindow.Fmt(filled)} из {MainWindow.Fmt(cap)}\n{MainWindow.DescribePick(Rec.DefaultPick())}"
                    : "Откат выключен в настройках";
                _voice.IsChecked = S.MicPassthrough;
                _mute.IsChecked = S.MuteMicWhilePlaying;
                _nowPlaying.Text = _main.NowPlayingTrack() is string t ? t : "Ничего не играет";
                _clock.Text = DateTime.Now.ToString("HH:mm");
                foreach (var (id, b) in _playBtns) Ui.SetIcon(b, App.Audio.IsPlaying(id) ? "stop-fill" : "headphones");
            }

            static string Ago(DateTime t)
            {
                var d = DateTime.Now - t;
                return d.TotalMinutes < 1 ? "только что"
                     : d.TotalHours < 1 ? $"{(int)d.TotalMinutes} мин назад"
                     : t.Date == DateTime.Today ? $"сегодня {t:HH:mm}"
                     : t.Date == DateTime.Today.AddDays(-1) ? $"вчера {t:HH:mm}"
                     : $"{t:dd.MM HH:mm}";
            }

            protected override void OnDeactivated(EventArgs e)
            {
                base.OnDeactivated(e);
                // ушли в игру (Alt+Tab, щелчок) — панель прячем, как NVIDIA
                if (IsVisible && !OwnedOrDialogOpen()) Dispatcher.BeginInvoke(new Action(() => { if (IsVisible && !IsActive && !OwnedOrDialogOpen()) Close(); }), DispatcherPriority.Background);
            }

            static bool OwnedOrDialogOpen() =>
                Application.Current.Windows.OfType<Window>().Any(w => w.IsActive && w is not OverlayPanel);
        }
    }
}
