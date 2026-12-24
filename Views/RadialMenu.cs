using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DazzlePad.Controls;
using DazzlePad.Core;
using DazzlePad.Input;

namespace DazzlePad.Views
{
    /// <summary>
    /// Круговое меню звуков. Клавишу держат, ведут мышь в сторону нужного звука и отпускают — он играет.
    /// Короткое нажатие оставляет меню открытым, тогда звук выбирают щелчком. Колесо проворачивает дугу с категориями
    /// (образец: Open UI 1749962984).
    /// </summary>
    public sealed class RadialMenu : Window
    {
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

        const int Slots = 8;
        const double Side = 860, Inner = 96, Outer = 252, ArcR = 322, HoldLimit = 230;

        sealed record Stop(string Key, string Title, CategoryLook Look, int Page, int Pages, List<Sound> Sounds);

        static RadialMenu? _open;

        /// <param name="hk">Чем вызвали: пока эта клавиша нажата, меню ждёт отпускания. null — открыли кнопкой.</param>
        public static void Open(MainWindow main, Hotkey? hk)
        {
            if (_open != null) { _open.Finish(null, false); return; }
            var stops = BuildStops();
            if (stops.Count == 0) { main.Notify("В круговом меню пока пусто: добавьте звуки"); return; }
            _open = new RadialMenu(main, hk, stops);
            _open.Launch();
        }

        public static void CloseAny() { try { _open?.Finish(null, false); } catch { } }

        static List<Stop> BuildStops()
        {
            var lib = App.Library;
            var res = new List<Stop>();
            void Add(string key, string title, CategoryLook look, IEnumerable<Sound> sounds)
            {
                var pages = sounds.Chunk(Slots).ToList();
                for (int i = 0; i < pages.Count; i++) res.Add(new Stop(key, title, look, i, pages.Count, pages[i].ToList()));
            }
            CategoryLook Theme(string icon, string color) => new(icon, "", Palette.Brush(ThemeManager.C(color)));
            Add("*fav", "Избранное", new("star-fill", "", Palette.Brush((Color)ColorConverter.ConvertFromString("#FFC857"))), lib.Sounds.Where(s => s.Favorite && !s.IsReplay));
            foreach (var c in lib.Categories.Where(c => c != Library.ReplayCategory))
                Add(c, c, CategoryLook.Of(c), lib.Sounds.Where(s => s.Category == c).OrderByDescending(s => s.Favorite));
            Add("*none", "Без категории", Theme("library", "AccentColor"), lib.Sounds.Where(s => s.Category.Length == 0).OrderByDescending(s => s.Favorite));
            Add("*replay", "Откаты", Theme("history", "Accent2Color"), lib.Sounds.Where(s => s.IsReplay).OrderByDescending(s => s.ReplayKey).Take(Slots * 3));
            return res;
        }

        // ================================================================ состояние
        readonly MainWindow _main;
        readonly List<Stop> _stops;
        readonly List<Stop> _decks;           // по одной записи на категорию — пилюли на дуге
        readonly int _holdVk;
        readonly bool _fromGame;
        readonly IntPtr _back;
        readonly Face _face;
        readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(12) };
        readonly DateTime _t0 = DateTime.UtcNow;
        int _at, _hot = -1;
        bool _holding, _moved, _closing;
        POINT _start;
        double _spin;                          // положение дуги: какая категория наверху (дробное, пока крутится)
        readonly double[] _lift = new double[Slots];

        Stop Now => _stops[_at];
        int DeckAt => _decks.FindIndex(d => d.Key == Now.Key);

        RadialMenu(MainWindow main, Hotkey? hk, List<Stop> stops)
        {
            _main = main;
            _stops = stops;
            _decks = stops.Where(s => s.Page == 0).ToList();
            _at = Math.Max(0, stops.FindIndex(s => s.Key == App.Settings.RadialDeck));
            _spin = DeckAt;
            _back = GetForegroundWindow();
            _fromGame = hk != null;
            if (hk is { } k)
            {
                _holdVk = KeyInterop.VirtualKeyFromKey(k.Key);
                _holding = Down(_holdVk);
            }

            Title = "PulsePad: круговое меню";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Width = Height = Side;
            Left = Top = -10000;
            Opacity = 0;
            SetResourceReference(FontFamilyProperty, "UiFont");
            Overlay.MakeOverlay(this, clickThrough: false, noActivate: false);
            Content = _face = new Face(this);

            MouseWheel += (_, e) => { Step(e.Delta > 0 ? -1 : 1); e.Handled = true; };
            MouseLeftButtonDown += (_, e) => Click(e.GetPosition(_face), false);
            MouseRightButtonDown += (_, e) => Click(e.GetPosition(_face), true);
            PreviewKeyDown += OnKey;
            Deactivated += (_, _) =>
            {
                // пока клавиша зажата, фокус не важен: мышь и клавиша опрашиваются напрямую
                if (_holding || (DateTime.UtcNow - _t0).TotalMilliseconds < 400) return;
                Finish(null, false);
            };
            _timer.Tick += (_, _) => OnTick();
            Closed += (_, _) => { _timer.Stop(); if (_open == this) _open = null; };
        }

        static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        void Launch()
        {
            Show();
            Overlay.CenterOnGame(this);
            Activate();
            Focus();
            if (_fromGame)
            {
                // выбор — это направление от центра, поэтому курсор начинает в центре
                var c = _face.PointToScreen(new Point(Side / 2, Side / 2));
                SetCursorPos((int)c.X, (int)c.Y);
            }
            GetCursorPos(out _start);
            double ms = TilePanel.MotionOff ? 0 : 130;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var grow = new ScaleTransform(0.92, 0.92, Side / 2, Side / 2);
            _face.RenderTransform = grow;
            grow.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
            grow.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
            BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(ms)));
            _timer.Start();
        }

        // ================================================================ управление
        void OnKey(object sender, KeyEventArgs e)
        {
            e.Handled = true;   // иначе Alt+буква в окне без меню пищит на каждый автоповтор
            switch (e.Key == Key.System ? e.SystemKey : e.Key)
            {
                case Key.Escape: Finish(null, false); break;
                case Key.Left or Key.Up or Key.PageUp: Step(-1); break;
                case Key.Right or Key.Down or Key.PageDown: Step(1); break;
            }
        }

        void Step(int d) => Go((_at + d + _stops.Count) % _stops.Count);

        void Go(int i)
        {
            if (i == _at) return;
            _at = i;
            _hot = -1;   // в новой категории под курсором может не быть звука; выбор пересчитает ближайший OnTick
            App.Settings.RadialDeck = Now.Key;
            Array.Clear(_lift);
            if (TilePanel.MotionOff) _spin = DeckAt;
            _face.InvalidateVisual();
        }

        void OnTick()
        {
            if (_closing) return;
            GetCursorPos(out var cur);
            var p = _face.PointFromScreen(new Point(cur.X, cur.Y));
            var v = p - new Point(Side / 2, Side / 2);
            if (Math.Abs(cur.X - _start.X) + Math.Abs(cur.Y - _start.Y) > 12) _moved = true;

            int hot = v.Length < Inner || (!_holding && v.Length > Outer + 14) ? -1 : SlotAt(v);
            if (hot >= Now.Sounds.Count) hot = -1;
            bool redraw = hot != _hot;
            _hot = hot;

            if (_holding)
            {
                if (!Down(_holdVk))
                {
                    _holding = false;
                    if (_hot >= 0 && _moved) { Finish(Now.Sounds[_hot], false); return; }
                    // короткое нажатие — меню остаётся; долго держали и передумали — закрываем
                    if ((DateTime.UtcNow - _t0).TotalMilliseconds > 450) { Finish(null, false); return; }
                    if (!IsActive) Activate();
                    redraw = true;
                }
                else if (v.Length > HoldLimit)
                {
                    // курсор не уходит далеко от меню: сменить направление можно коротким движением
                    var c = _face.PointToScreen(new Point(Side / 2, Side / 2) + v * (HoldLimit / v.Length));
                    SetCursorPos((int)c.X, (int)c.Y);
                }
            }

            for (int i = 0; i < Slots; i++)
            {
                double to = i == _hot ? 1 : 0, now = TilePanel.MotionOff ? to : _lift[i] + (to - _lift[i]) * 0.38;
                if (Math.Abs(to - now) < 0.01) now = to;
                if (now != _lift[i]) { _lift[i] = now; redraw = true; }
            }
            double diff = DeckAt - _spin;
            if (diff != 0)
            {
                _spin = Math.Abs(diff) < 0.004 ? DeckAt : _spin + diff * 0.24;
                redraw = true;
            }
            if (redraw || Now.Sounds.Any(s => App.Audio.IsPlaying(s.Id))) _face.InvalidateVisual();
        }

        /// <summary>Сектор 0 — вверху, дальше по часовой стрелке.</summary>
        static int SlotAt(Vector v)
        {
            double a = Math.Atan2(v.X, -v.Y) * 180 / Math.PI;
            return (int)Math.Floor(((a + 360 + 180.0 / Slots) % 360) / (360.0 / Slots));
        }

        void Click(Point p, bool onlyMe)
        {
            var v = p - new Point(Side / 2, Side / 2);
            int pill = _face.PillAt(p);
            if (pill >= 0) { Go(_stops.FindIndex(s => s.Key == _decks[pill].Key)); return; }
            if (v.Length < Inner) { Finish(null, false); return; }
            int i = v.Length > Outer + 14 ? -1 : SlotAt(v);
            if (i >= 0 && i < Now.Sounds.Count) Finish(Now.Sounds[i], onlyMe);
            else if (v.Length > Outer + 14) Finish(null, false);
        }

        void Finish(Sound? play, bool onlyMe)
        {
            if (_closing) return;
            _closing = true;
            _timer.Stop();
            if (_open == this) _open = null;
            App.Settings.Save();
            if (_fromGame && IsActive && _back != IntPtr.Zero) SetForegroundWindow(_back);   // вернуть управление игре
            // повторный выбор играющего звука его останавливает, какой бы ни была настройка «Повторное нажатие»
            if (play != null && App.Audio.IsPlaying(play.Id)) App.Audio.StopKey(play.Id);
            else if (play != null) _main.PlaySound(play, onlyMe);
            Dispatcher.BeginInvoke(new Action(Close));
        }

        // ================================================================ рисунок
        sealed class Face : FrameworkElement
        {
            readonly RadialMenu _m;
            readonly List<(Rect box, int deck)> _pills = new();
            readonly Dictionary<string, ImageSource?> _covers = new();
            static readonly FontFamily EmojiFont = new("Segoe UI Emoji");

            public Face(RadialMenu m) { _m = m; Width = Height = Side; }

            public int PillAt(Point p)
            {
                foreach (var (box, deck) in _pills) if (box.Contains(p)) return deck;
                return -1;
            }

            static Point At(double deg, double r) =>
                new(Side / 2 + r * Math.Sin(deg * Math.PI / 180), Side / 2 - r * Math.Cos(deg * Math.PI / 180));

            static Geometry Wedge(double mid, double r0, double r1)
            {
                // зазор между секторами одинаковой ширины у центра и у края
                const double gap = 5;
                double half = 180.0 / Slots, g0 = gap / r0 * 90 / Math.PI, g1 = gap / r1 * 90 / Math.PI;
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    c.BeginFigure(At(mid - half + g0, r0), true, true);
                    c.LineTo(At(mid - half + g1, r1), true, true);
                    c.ArcTo(At(mid + half - g1, r1), new Size(r1, r1), 0, false, SweepDirection.Clockwise, true, true);
                    c.LineTo(At(mid + half - g0, r0), true, true);
                    c.ArcTo(At(mid - half + g0, r0), new Size(r0, r0), 0, false, SweepDirection.Counterclockwise, true, true);
                }
                g.Freeze();
                return g;
            }

            FormattedText Text(string s, double size, Brush b, FontWeight w, double max, int lines, FontFamily? font = null) =>
                new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface(font ?? _m.FontFamily, FontStyles.Normal, w, FontStretches.Normal), size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip)
                { MaxTextWidth = max, MaxLineCount = lines, Trimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center };

            static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

            void Mark(DrawingContext dc, CategoryLook look, Point c, double size, Brush? tint = null)
            {
                var b = tint ?? look.Brush;
                if (look.Emoji.Length > 0)
                {
                    var t = Text(look.Emoji, size * 0.9, b, FontWeights.Normal, size * 3, 1, EmojiFont);
                    dc.DrawText(t, new Point(c.X - size * 1.5, c.Y - t.Height / 2));
                }
                else if (look.Kind.Length > 0) Controls.Icon.Draw(dc, look.Kind, b, c, size);
            }

            protected override void OnRender(DrawingContext dc)
            {
                var stop = _m.Now;
                var center = new Point(Side / 2, Side / 2);
                Brush text = Res("TextBrush"), muted = Res("MutedBrush");
                Color bg = ThemeManager.C("BgColor");

                // затемнение под меню: игра видна вокруг, но надписи читаются на любой картинке
                var shade = new RadialGradientBrush();
                shade.GradientStops.Add(new GradientStop(Color.FromArgb(0xD8, bg.R, bg.G, bg.B), 0));
                shade.GradientStops.Add(new GradientStop(Color.FromArgb(0xD0, bg.R, bg.G, bg.B), 0.74));
                shade.GradientStops.Add(new GradientStop(Color.FromArgb(0, bg.R, bg.G, bg.B), 1));
                dc.DrawEllipse(shade, null, center, Side / 2, Side / 2);

                var playing = App.Audio.ProgressMap();
                double step = 360.0 / Slots;
                var drop = new TranslateTransform(0, 6);
                drop.Freeze();

                // нижние грани, потом лица: пэды имеют толщину, как в главном окне
                for (int pass = 0; pass < 2; pass++)
                    for (int i = 0; i < Slots; i++)
                    {
                        double mid = i * step, k = _m._lift[i];
                        var shape = Wedge(mid, Inner + 10 + k * 2, Outer + k * 12);
                        if (i >= stop.Sounds.Count)
                        {
                            if (pass == 1) dc.DrawGeometry(Res("SoftBrush"), null, shape);
                            continue;
                        }
                        var s = stop.Sounds[i];
                        var hue = Palette.ForSound(s);
                        bool on = playing.TryGetValue(s.Id, out var part);
                        Color face = Palette.Pad(hue, lit: false);
                        if (pass == 0)
                        {
                            dc.PushTransform(drop);
                            dc.DrawGeometry(Palette.Brush(Palette.Mix(face, Colors.Black, 0.42)), null, shape);
                            dc.Pop();
                            continue;
                        }
                        dc.DrawGeometry(Palette.Brush(Palette.Mix(face, Palette.Pad(hue, lit: true), Math.Max(k, on ? 0.7 : 0))), null, shape);
                        if (k > 0) dc.DrawGeometry(null, new Pen(Palette.Brush(hue), 2 * k), shape);

                        var c = At(mid, (Inner + Outer) / 2 + 7 + k * 6);
                        double top = c.Y - 34;
                        string cover = s.CoverPath;
                        if (cover.Length > 0)
                        {
                            if (!_covers.TryGetValue(cover, out var img)) _covers[cover] = img = CoverHelper.Load(cover, 96);
                            if (img != null)
                            {
                                var r = new Rect(c.X - 19, top - 3, 38, 38);
                                dc.PushClip(new RectangleGeometry(r, 8, 8));
                                dc.DrawRectangle(new ImageBrush(img) { Stretch = Stretch.UniformToFill }, null, r);
                                dc.Pop();
                                top += 14;
                            }
                        }
                        else Mark(dc, on ? new(i == _m._hot ? "stop-fill" : "volume-2", "", Palette.Brush(hue)) : s.IsReplay ? new("history", "", Palette.Brush(hue)) : MarkOf(s, stop), new Point(c.X, top + 11), 21);
                        // у верхних и нижних секторов места по ширине больше
                        var name = Text(s.Name, 13.5, text, FontWeights.SemiBold, 122, 2);
                        dc.DrawText(name, new Point(c.X - 61, top + 28));
                        if (on)
                        {
                            var bar = new Rect(c.X - 30, top + 32 + name.Height, 60, 3);
                            dc.DrawRoundedRectangle(Res("TrackBrush"), null, bar, 1.5, 1.5);
                            dc.DrawRoundedRectangle(Palette.Brush(hue), null, new Rect(bar.X, bar.Y, 60 * Math.Clamp(part, 0, 1), 3), 1.5, 1.5);
                        }
                    }

                // центр: что выбрано и что будет
                dc.DrawEllipse(Res("PanelBrush"), null, center, Inner - 4, Inner - 4);
                if (_m._hot >= 0 && _m._hot < stop.Sounds.Count)
                {
                    var s = stop.Sounds[_m._hot];
                    var n = Text(s.Name, 16, text, FontWeights.SemiBold, 150, 3);
                    var d = Text(playing.ContainsKey(s.Id) ? "Остановить" : MainWindow.Fmt(s.Duration), 13, muted, FontWeights.Normal, 150, 1);
                    double y = center.Y - (n.Height + d.Height + 4) / 2;
                    dc.DrawText(n, new Point(center.X - 75, y));
                    dc.DrawText(d, new Point(center.X - 75, y + n.Height + 4));
                }
                else
                {
                    var n = Text(stop.Title, 16, text, FontWeights.SemiBold, 150, 2);
                    var d = Text(_m._holding ? "Наведите на звук\nи отпустите клавишу" : "Щёлкните по звуку\nEsc: закрыть", 12.5, muted, FontWeights.Normal, 160, 2);
                    double y = center.Y - (n.Height + d.Height + 6) / 2;
                    dc.DrawText(n, new Point(center.X - 75, y));
                    dc.DrawText(d, new Point(center.X - 80, y + n.Height + 6));
                }
                if (stop.Pages > 1)
                    for (int i = 0; i < stop.Pages; i++)
                        dc.DrawEllipse(i == stop.Page ? stop.Look.Brush : Res("TrackBrush"), null, new Point(center.X + (i - (stop.Pages - 1) / 2.0) * 13, center.Y + 68), 3.5, 3.5);

                DrawArc(dc, text, muted, bg);
            }

            /// <summary>У звука своего значка нет: показываем значок его категории (в «Избранном» они разные).</summary>
            static CategoryLook MarkOf(Sound s, Stop stop)
            {
                var look = s.Category.Length > 0 ? CategoryLook.Of(s.Category) : new CategoryLook("music", "", Palette.Brush(Palette.ForSound(s)));
                if (look.Kind == "dot-fill" || (look.Kind.Length == 0 && look.Emoji.Length == 0)) look = look with { Kind = "music" };
                return look with { Brush = Palette.Brush(Palette.ForSound(s)) };
            }

            // ---- дуга категорий: выбранная всегда наверху по центру, соседние расходятся по кругу
            void DrawArc(DrawingContext dc, Brush text, Brush muted, Color bg)
            {
                _pills.Clear();
                var items = new List<(FormattedText t, double w)>();
                foreach (var d in _m._decks)
                {
                    var t = Text(d.Title.Length > 18 ? d.Title[..17].TrimEnd() + "…" : d.Title, 13.5, text, FontWeights.SemiBold, 200, 1);
                    t.TextAlignment = TextAlignment.Left;
                    items.Add((t, t.Width + 52));
                }
                // углы копятся по ширине пилюль, поэтому длинные названия не налезают друг на друга
                var pos = new double[items.Count];
                for (int i = 1; i < items.Count; i++) pos[i] = pos[i - 1] + ((items[i - 1].w + items[i].w) / 2 + 12) / ArcR * 180 / Math.PI;
                int lo = Math.Clamp((int)Math.Floor(_m._spin), 0, items.Count - 1), hi = Math.Min(items.Count - 1, lo + 1);
                double zero = pos[lo] + (pos[hi] - pos[lo]) * (_m._spin - lo);
                for (int i = 0; i < items.Count; i++)
                {
                    double a = pos[i] - zero;
                    double fade = Math.Clamp((92 - Math.Abs(a)) / 26, 0, 1);
                    if (fade <= 0) continue;
                    double sel = Math.Clamp(1 - Math.Abs(i - _m._spin), 0, 1);
                    var c = At(a, ArcR);
                    var (t, w) = items[i];
                    var box = new Rect(c.X - w / 2, c.Y - 18, w, 36);
                    if (box.Left < 2 || box.Right > Side - 2) continue;
                    var look = _m._decks[i].Look;
                    dc.PushOpacity(fade);
                    dc.DrawRoundedRectangle(Palette.Brush(Palette.Mix(ThemeManager.C("PanelColor"), Palette.Pad(look.Brush.Color, lit: false), sel)),
                                            new Pen(look.Brush, 1.5 * sel), box, 18, 18);
                    Mark(dc, look, new Point(box.X + 22, c.Y), 17);
                    t.SetForegroundBrush(sel > 0.5 ? text : muted);
                    dc.DrawText(t, new Point(box.X + 37, c.Y - t.Height / 2));
                    dc.Pop();
                    _pills.Add((box, i));
                }
            }
        }
    }
}
