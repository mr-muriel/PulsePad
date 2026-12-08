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

        static void MakeOverlay(Window w, bool clickThrough, bool noActivate = true)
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
        static TextBlock _toastIcon = null!, _toastTitle = null!, _toastSub = null!;
        static DispatcherTimer? _toastTimer;

        /// <summary>Плашка в углу экрана с игрой, как «Повтор сохранён» у NVIDIA.</summary>
        public static void Toast(string title, string subtitle = "", string icon = "⟲")
        {
            var S = App.Settings;
            if (!S.OverlayToasts) return;
            if (_toast == null)
            {
                _toastIcon = new TextBlock { FontSize = 22, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
                _toastIcon.SetResourceReference(TextBlock.ForegroundProperty, "Accent2Brush");
                _toastTitle = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, MaxWidth = 380, TextTrimming = TextTrimming.CharacterEllipsis };
                _toastSub = new TextBlock { FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0), MaxWidth = 380, TextTrimming = TextTrimming.CharacterEllipsis };
                _toastSub.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                texts.Children.Add(_toastTitle);
                texts.Children.Add(_toastSub);
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(_toastIcon);
                row.Children.Add(texts);
                var bar = new Border { Width = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 14, 0) };
                bar.SetResourceReference(Border.BackgroundProperty, "AccentGradient");
                var dock = new DockPanel();
                DockPanel.SetDock(bar, Dock.Left);
                dock.Children.Add(bar);
                dock.Children.Add(row);
                var card = new Border { Child = dock, CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 12, 22, 12), BorderThickness = new Thickness(1), Margin = new Thickness(12) };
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
            _toastIcon.Text = icon;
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
                var pill = new Border { Child = row, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 5, 12, 5), Background = new SolidColorBrush(Color.FromArgb(0xA6, 0x10, 0x10, 0x14)) };
                _ind = Bare(clickThrough: true);
                _ind.Content = pill;
                _ind.Opacity = 0.9;
            }
            _indText.Text = $"⟲ ОТКАТ · {MainWindow.Fmt(App.Audio.Replay.CapacitySec)}";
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
            readonly StackPanel _sources = new() { Orientation = Orientation.Horizontal };
            readonly StackPanel _recent = new();
            readonly TextBox _search = new() { Padding = new Thickness(10, 6, 10, 6) };
            readonly Button _sortBtn = new();
            string _filter = "all";
            readonly Dictionary<string, Button> _playBtns = new();
            string GalleryTitle = "Галерея";
            TextBlock? _galleryTitle;
            readonly TextBlock _recInfo = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 10) };
            readonly TextBlock _nowPlaying = new() { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 10) };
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

                var title = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 22) };
                var logo = new TextBlock { Text = "PULSE", FontSize = 26, FontWeight = FontWeights.Black, Foreground = Brushes.White };
                var logo2 = new TextBlock { Text = "PAD", FontSize = 26, FontWeight = FontWeights.Black };
                logo2.SetResourceReference(TextBlock.ForegroundProperty, "Accent2Brush");
                var hint = new TextBlock { Text = $"   {DateTime.Now:HH:mm}  ·  Esc или {(Hotkey.Pretty(S.HkOverlay) is { Length: > 0 } hk ? hk : "щелчок мимо")} — закрыть", FontSize = 13, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 5), Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)) };
                title.Children.Add(logo);
                title.Children.Add(logo2);
                title.Children.Add(hint);

                var tiles = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
                tiles.Children.Add(ReplayTile());
                tiles.Children.Add(VoiceTile());
                tiles.Children.Add(PlayerTile());

                var srcCard = Tile("🔊", "Что пишется в откат", 0);
                _sources.Margin = new Thickness(0, 6, 0, 0);
                var srcScroll = new ScrollViewer { Content = _sources, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxWidth = 1080 };
                ((StackPanel)srcCard.Child).Children.Add(srcScroll);
                srcCard.Width = double.NaN;
                srcCard.MaxWidth = 1140;

                // ---- галерея целиком, как в NVIDIA App: поиск, фильтры, сортировка, плитки по дням
                var recentCard = Tile("🎞", "Галерея", 0);
                var gsp = (StackPanel)recentCard.Child;
                _galleryTitle = (TextBlock)((StackPanel)gsp.Children[0]).Children[1];
                var ph = new TextBlock { Text = "🔍  Поиск…", IsHitTestVisible = false, Margin = new Thickness(12, 7, 0, 0), Opacity = 0.6 };
                _search.TextChanged += (_, _) => { ph.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; BuildRecent(); };
                var searchBox = new Grid { Margin = new Thickness(0, 0, 12, 8), Width = 230 };
                searchBox.Children.Add(_search);
                searchBox.Children.Add(ph);
                var gbar = new WrapPanel { Margin = new Thickness(0, 8, 0, 6) };
                gbar.Children.Add(searchBox);
                foreach (var (id, label) in ReplayGallery.Filters)
                {
                    var rb = new RadioButton { Content = label, GroupName = "ovgf", IsChecked = id == _filter, Margin = new Thickness(0, 0, 6, 8) };
                    rb.SetResourceReference(StyleProperty, "Chip");
                    string f = id;
                    rb.Checked += (_, _) => { _filter = f; BuildRecent(); };
                    gbar.Children.Add(rb);
                }
                _sortBtn.Margin = new Thickness(8, 0, 6, 8);
                _sortBtn.Padding = new Thickness(12, 6, 12, 6);
                _sortBtn.SetResourceReference(StyleProperty, "GhostBtn");
                _sortBtn.Click += (_, _) => SortMenu();
                gbar.Children.Add(_sortBtn);
                var galleryBtn = Btn("⤢  Открыть окном", () => { Close(); _main.OpenGallery(); }, primary: false, tip: "Галерея отдельным окном — с волнами и источниками");
                galleryBtn.Margin = new Thickness(0, 0, 0, 8);
                gbar.Children.Add(galleryBtn);
                gsp.Children.Add(gbar);
                gsp.Children.Add(_recent);
                recentCard.Width = double.NaN;
                recentCard.MaxWidth = 1140;

                var col = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(40, 60, 40, 40) };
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

            void LibChanged() => Dispatcher.BeginInvoke(new Action(BuildRecent));

            public void Open()
            {
                Show();
                var h = new WindowInteropHelper(this).Handle;
                var m = MonitorOfForeground();
                // окно перекрывает весь экран с игрой (координаты в пикселях — WPF сам пересчитает масштаб)
                SetWindowPos(h, HWND_TOPMOST, m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top, SWP_SHOWWINDOW);
                Activate();
                Focus();
                BuildSources();
                BuildRecent();
                Refresh();
                _timer.Start();
                BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(140)));
            }

            // ---------------- плитки
            static Border Tile(string icon, string title, double width = 330)
            {
                var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
                head.Children.Add(new TextBlock { Text = icon, FontSize = 18, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
                var t = new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                head.Children.Add(t);
                var sp = new StackPanel();
                sp.Children.Add(head);
                var b = new Border { Child = sp, CornerRadius = new CornerRadius(16), Padding = new Thickness(20, 16, 20, 16), Margin = new Thickness(8), BorderThickness = new Thickness(1) };
                if (width > 0) b.Width = width;
                b.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
                b.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
                return b;
            }

            static Button Btn(string text, Action act, bool primary = false, string? tip = null)
            {
                var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(12, 7, 12, 7), ToolTip = tip };
                b.SetResourceReference(StyleProperty, primary ? "PrimaryBtn" : "GhostBtn");
                b.Click += (_, _) => act();
                return b;
            }

            Border ReplayTile()
            {
                var tile = Tile("⟲", "Откат");
                var sp = (StackPanel)tile.Child;
                _recInfo.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                sp.Children.Add(_recInfo);
                var row = new WrapPanel();
                foreach (var (label, sec) in new (string, double?)[] { ("15 с", 15), ("30 с", 30), ("1 мин", 60), ("Всё", null) })
                {
                    var b = Btn("💾  " + label, () => { _main.QuickReplay(false, sec ?? Rec.FilledSec); BuildRecent(); }, primary: label == "30 с", tip: "Сохранить последние " + label.ToLowerInvariant());
                    row.Children.Add(b);
                }
                sp.Children.Add(row);
                sp.Children.Add(Btn("✂  Выбрать кусок в окне отката…", () => { Close(); _main.OpenReplay(); }));
                return tile;
            }

            CheckBox _voice = null!, _mute = null!;

            Border VoiceTile()
            {
                var tile = Tile("🎙", "Эфир");
                var sp = (StackPanel)tile.Child;
                _voice = new CheckBox { Content = "Голос в эфир", Margin = new Thickness(0, 8, 0, 8) };
                _voice.SetResourceReference(StyleProperty, "CheckChip");
                _voice.Click += (_, _) => _main.SetVoice(_voice.IsChecked == true);
                _mute = new CheckBox { Content = "Не пускать голос, пока играет звук", Margin = new Thickness(0, 0, 0, 10) };
                _mute.SetResourceReference(StyleProperty, "CheckChip");
                _mute.Click += (_, _) => _main.SetMuteWhilePlaying(_mute.IsChecked == true);
                sp.Children.Add(_voice);
                sp.Children.Add(_mute);
                sp.Children.Add(Btn("■  Остановить все звуки", () => App.Audio.StopAll()));
                return tile;
            }

            Border PlayerTile()
            {
                var tile = Tile("🎵", "Плеер");
                var sp = (StackPanel)tile.Child;
                _nowPlaying.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                sp.Children.Add(_nowPlaying);
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(Btn("⏮", _main.PlayerPrev));
                row.Children.Add(Btn("⏯", _main.PlayerToggle, primary: true));
                row.Children.Add(Btn("⏭", () => _main.PlayerNext(false)));
                sp.Children.Add(row);
                return tile;
            }

            void BuildSources()
            {
                _sources.Children.Clear();
                CheckBox Chip(string text, bool on, bool enabled, Action<bool> set, string? tip = null)
                {
                    var cb = new CheckBox { Content = text, IsChecked = on, IsEnabled = enabled, ToolTip = tip, Margin = new Thickness(0, 0, 8, 0) };
                    cb.SetResourceReference(StyleProperty, "CheckChip");
                    ToolTipService.SetShowOnDisabled(cb, true);
                    cb.Click += (_, _) => { set(cb.IsChecked == true); S.Save(); _main.RefreshReplayInfo(); BuildSources(); };
                    return cb;
                }
                _sources.Children.Add(Chip("🎙  Мой микрофон", S.ReplayMic, true, v => S.ReplayMic = v));
                _sources.Children.Add(Chip("🔊  Весь звук ПК", S.ReplaySystem, true, v => S.ReplaySystem = v));
                foreach (var st in Rec.AppStatus(takePeaks: false).Where(a => !a.Auto || a.Heard))
                {
                    string app = st.Name;
                    _sources.Children.Add(Chip((st.Auto ? "✨ " : "") + app, !S.ReplayAppsOff.Contains(app, StringComparer.OrdinalIgnoreCase), !S.ReplaySystem,
                        v => { S.ReplayAppsOff.RemoveAll(a => string.Equals(a, app, StringComparison.OrdinalIgnoreCase)); if (!v) S.ReplayAppsOff.Add(app); },
                        S.ReplaySystem ? "Уже входит во «Весь звук ПК» (дорожка всё равно сохраняется — включите её потом в редакторе)" : null));
                }
            }

            void SortMenu()
            {
                var m = new ContextMenu { PlacementTarget = _sortBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
                foreach (var (id, t) in ReplayGallery.Sorts)
                {
                    var mi = new MenuItem { Header = t, IsCheckable = true, IsChecked = id == S.GallerySort };
                    string v = id;
                    mi.Click += (_, _) => { S.GallerySort = v; S.Save(); BuildRecent(); };
                    m.Items.Add(mi);
                }
                m.IsOpen = true;
            }

            /// <summary>Вся галерея откатов плитками (как в NVIDIA App): по дням при сортировке по дате.</summary>
            void BuildRecent()
            {
                _recent.Children.Clear();
                _playBtns.Clear();
                _sortBtn.Content = "⇅  " + ReplayGallery.SortTitle(S.GallerySort) + "  ▾";
                var list = ReplayGallery.Query(_filter, S.GallerySort, _search.Text);
                int all = App.Library.Sounds.Count(x => x.IsReplay);
                GalleryTitle = list.Count == all ? $"Галерея · {all}" : $"Галерея · {list.Count} из {all}";
                if (list.Count == 0)
                {
                    var none = new TextBlock { Text = all == 0 ? "Пока нет — сохраните первый откат кнопкой выше." : "Ничего не найдено.", Margin = new Thickness(0, 6, 0, 10) };
                    none.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                    _recent.Children.Add(none);
                    UpdateTitle();
                    return;
                }
                IEnumerable<IGrouping<DateTime, Sound>> groups = ReplayGallery.ByDate(S.GallerySort)
                    ? list.GroupBy(x => x.Added.Date)
                    : list.GroupBy(_ => DateTime.MinValue);
                foreach (var g in groups)
                {
                    if (g.Key != DateTime.MinValue)
                    {
                        var h = new TextBlock { Text = $"{ReplayGallery.DayLabel(g.Key)}  ·  {g.Count()}", Margin = new Thickness(2, 8, 0, 6) };
                        h.SetResourceReference(StyleProperty, "Caps");
                        _recent.Children.Add(h);
                    }
                    var wrap = new WrapPanel();
                    foreach (var snd in g) wrap.Children.Add(ClipTile(snd));
                    _recent.Children.Add(wrap);
                }
                UpdateTitle();
            }

            void UpdateTitle() { if (_galleryTitle != null) _galleryTitle.Text = GalleryTitle; }

            FrameworkElement ClipTile(Sound s)
            {
                var wave = new Canvas { Width = 224, Height = 44, ClipToBounds = true, Margin = new Thickness(0, 0, 0, 8) };
                ReplayGallery.LoadWave(s, wave, Dispatcher);
                var name = new TextBlock { Text = (s.Favorite ? "★ " : "") + s.Name, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxHeight = 38, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = s.Name };
                var meta = new TextBlock { Text = $"{Ago(s.Added)} · {MainWindow.Fmt(s.Duration)}" + (s.Stems.Count > 1 ? $" · {s.Stems.Count} дорожки" : ""), FontSize = 12, Margin = new Thickness(0, 2, 0, 8), TextWrapping = TextWrapping.Wrap };
                meta.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                var row = new WrapPanel();
                var snd = s;
                var play = Btn(App.Audio.IsPlaying(s.Id) ? "■" : "🎧", () => { if (App.Audio.IsPlaying(snd.Id)) App.Audio.StopKey(snd.Id); else _main.PlaySound(snd, monitorOnly: true); }, tip: "Прослушать только себе");
                _playBtns[s.Id] = play;
                row.Children.Add(play);
                row.Children.Add(Btn("📢", () => _main.PlaySound(snd), primary: true, tip: "Включить в эфир"));
                row.Children.Add(Btn("✂", () => { Close(); AudioEditor.Show(_main, snd); }, tip: "Редактор: обрезать, вырезать, источники"));
                row.Children.Add(Btn("📤", () => _main.ShareSound(snd), tip: "В чат: mp3 в буфер обмена"));
                row.Children.Add(Btn(s.Favorite ? "★" : "☆", () => { snd.Favorite = !snd.Favorite; App.Library.Commit(); }, tip: s.Favorite ? "Убрать из избранного" : "В избранное — не удалится по лимиту"));
                var sp = new StackPanel();
                sp.Children.Add(wave);
                sp.Children.Add(name);
                sp.Children.Add(meta);
                sp.Children.Add(row);
                var card = new Border { Child = sp, CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 12, 6, 6), Margin = new Thickness(0, 0, 10, 10), Width = 250, BorderThickness = new Thickness(1) };
                card.SetResourceReference(Border.BackgroundProperty, "PanelAltBrush");
                card.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
                card.MouseEnter += (_, _) => card.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
                card.MouseLeave += (_, _) => card.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
                return card;
            }

            void Refresh()
            {
                double filled = Rec.FilledSec, cap = Rec.CapacitySec;
                _recInfo.Text = App.Audio.Recording
                    ? $"Пишется · в буфере {MainWindow.Fmt(filled)} из {MainWindow.Fmt(cap)}\n{MainWindow.DescribePick(Rec.DefaultPick())}"
                    : "Откат выключен в настройках";
                _voice.IsChecked = S.MicPassthrough;
                _mute.IsChecked = S.MuteMicWhilePlaying;
                _nowPlaying.Text = _main.NowPlayingTrack() is string t ? "▶  " + t : "Ничего не играет";
                foreach (var (id, b) in _playBtns) b.Content = App.Audio.IsPlaying(id) ? "■" : "🎧";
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
