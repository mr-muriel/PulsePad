using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace DazzlePad.Controls
{
    /// <summary>
    /// Волна буфера отката с выделением фрагмента: тяни края, двигай выделение, рисуй новое.
    /// Колесо мыши — приблизить/отдалить вокруг курсора, Shift+колесо — листать, у края при перетаскивании — само листает.
    /// </summary>
    public sealed class WaveformView : FrameworkElement
    {
        float[] _audio = Array.Empty<float>();
        int _sr = 48000;
        float[]? _peaks;
        int _peaksFor = -1;
        double _peaksFrom = -1, _peaksTo = -1;
        float _normGain = 1f;          // нормализация по всему звуку (чтобы при приближении высота не скакала)

        /// <summary>Видимый кусок (секунды). Без приближения — весь звук.</summary>
        public double ViewStart { get; private set; }
        public double ViewEnd { get; private set; }
        double ViewLen => Math.Max(1e-6, ViewEnd - ViewStart);
        /// <summary>Во сколько раз приближено (1 — весь звук).</summary>
        public double Zoom => Duration <= 0 ? 1 : Duration / ViewLen;
        public const double MinSel = 0.02;
        public event Action? ViewChanged;

        public double Duration => _audio.Length / (double)_sr;
        public double SelStart { get; private set; }
        public double SelEnd { get; private set; }
        public double Playhead { get; set; } = double.NaN;
        /// <summary>Шкала от начала (0:00 … 3:20) вместо «-N с … сейчас».</summary>
        public bool AbsoluteRuler { get; set; }

        /// <summary>
        /// Режим редактора: щелчок ставит курсор (без выделения), протяжка — выделяет, Shift+щелчок — выделяет от курсора.
        /// Без него (окно отката) выделение есть всегда.
        /// </summary>
        public bool EditorMode { get; set; }
        public double CursorPos { get; private set; }
        public bool HasSelection => !EditorMode || SelEnd - SelStart >= MinSel;
        /// <summary>Отметки склеек/вставок (секунды) — рисуются тонкими линиями.</summary>
        public List<double> Marks { get; } = new();
        public string EmptyText { get; set; } = "Буфер пока пуст — скажите что-нибудь или включите звук";

        public event Action? SelectionChanged;
        public event Action? UserEdited;

        const double Pad = 14, RulerH = 22, BarStep = 3, BarW = 2;

        Brush _bg = Brushes.Black, _dimBar = Brushes.Gray, _selFill = Brushes.Transparent, _handle = Brushes.White,
              _tick = Brushes.Gray, _label = Brushes.Gray, _selBar = Brushes.White, _pill = Brushes.Black, _text = Brushes.White;
        Pen _playPen = new(Brushes.Cyan, 2), _handlePen = new(Brushes.White, 2);
        static readonly Typeface Face = new(new FontFamily(new Uri("pack://application:,,,/"), "./Assets/Fonts/#Onest, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        void RefreshTheme()
        {
            var acc = ThemeManager.C("AccentColor");
            var acc2 = ThemeManager.C("Accent2Color");
            var text = ThemeManager.C("TextColor");
            var muted = ThemeManager.C("MutedColor");
            _bg = ThemeManager.B("WaveBgColor");
            _dimBar = ThemeManager.B("MutedColor", 0x70);
            _selFill = ThemeManager.B("AccentColor", 0x26);
            _handle = ThemeManager.B("TextColor");
            _tick = ThemeManager.B("TextColor", 0x24);
            _label = ThemeManager.B("MutedColor");
            _text = ThemeManager.B("TextColor");
            _pill = ThemeManager.B("PanelColor", 0xDD);
            _selBar = ThemeManager.B("AccentColor");
            _playPen = new Pen(ThemeManager.B("Accent2Color"), 2);
            _playPen.Freeze();
            _handlePen = new Pen(_handle, 2);
            _handlePen.Freeze();
            _ = text; _ = muted;
            InvalidateVisual();
        }

        void OnThemeChanged() => Dispatcher.BeginInvoke(new Action(RefreshTheme));

        public WaveformView()
        {
            RefreshTheme();
            Loaded += (_, _) => { ThemeManager.Changed -= OnThemeChanged; ThemeManager.Changed += OnThemeChanged; RefreshTheme(); };
            Unloaded += (_, _) => ThemeManager.Changed -= OnThemeChanged;
            ClipToBounds = true;
            Focusable = false;
            Cursor = Cursors.IBeam;
        }

        /// <summary>Заменить звук, сохранив масштаб и место (после правки в редакторе).</summary>
        public void ReplaceAudio(float[] audio, int sampleRate)
        {
            double v0 = ViewStart, v1 = ViewEnd;
            bool all = v1 - v0 >= Duration - 1e-6;
            SetAudio(audio, sampleRate);
            if (!all) SetView(v0, v1);
        }

        public void SetCursor(double t)
        {
            CursorPos = Math.Clamp(t, 0, Duration);
            SelStart = SelEnd = CursorPos;
            InvalidateVisual();
            SelectionChanged?.Invoke();
        }

        public void SetAudio(float[] audio, int sampleRate)
        {
            _audio = audio;
            _sr = sampleRate;
            _peaks = null;
            _peaksFor = -1;
            float max = 0;
            foreach (var v in audio) { float a = Math.Abs(v); if (a > max) max = a; }
            _normGain = max > 1e-4f ? Math.Min(1f / max, 8f) : 1f;
            ViewStart = 0;
            ViewEnd = Duration;
            ViewChanged?.Invoke();
            if (EditorMode) SetCursor(Math.Min(CursorPos, Duration));
            else SetSelection(0, Duration);
        }

        // ------------------- приближение
        public void SetView(double start, double end)
        {
            double d = Duration;
            if (d <= 0) return;
            double minLen = Math.Min(d, Math.Max(0.05, 400.0 / _sr));   // не ближе ~50 мс на всю ширину
            double len = Math.Clamp(end - start, minLen, d);
            start = Math.Clamp(start, 0, d - len);
            ViewStart = start;
            ViewEnd = start + len;
            InvalidateVisual();
            ViewChanged?.Invoke();
        }

        /// <summary>Приблизить (factor &gt; 1) или отдалить вокруг момента времени.</summary>
        public void ZoomAt(double t, double factor)
        {
            double len = ViewLen / factor;
            double k = (t - ViewStart) / ViewLen;   // точка под курсором остаётся на месте
            SetView(t - k * len, t - k * len + len);
        }

        public void ZoomIn() => ZoomAt((SelStart + SelEnd) / 2 is var c && c >= ViewStart && c <= ViewEnd ? c : (ViewStart + ViewEnd) / 2, 2);
        public void ZoomOut() => ZoomAt((ViewStart + ViewEnd) / 2, 0.5);
        public void ZoomAll() => SetView(0, Duration);
        public void ZoomToSelection()
        {
            double pad = (SelEnd - SelStart) * 0.08;
            SetView(SelStart - pad, SelEnd + pad);
        }
        public void PanBy(double seconds) => SetView(ViewStart + seconds, ViewEnd + seconds);

        public void SetSelection(double s, double e, bool user = false)
        {
            double d = Duration;
            if (e < s) (s, e) = (e, s);
            s = Math.Clamp(s, 0, d);
            e = Math.Clamp(e, 0, d);
            if (e - s < MinSel)
            {
                if (EditorMode) e = s;
                else e = Math.Min(d, s + MinSel);
            }
            SelStart = s;
            SelEnd = e;
            if (EditorMode) CursorPos = s;
            InvalidateVisual();
            SelectionChanged?.Invoke();
            if (user) UserEdited?.Invoke();
        }

        double WaveW => Math.Max(1, ActualWidth - 2 * Pad);
        double X(double t) => Pad + (Duration <= 0 ? 0 : (t - ViewStart) / ViewLen * WaveW);
        double T(double x) => Duration <= 0 ? 0 : Math.Clamp(ViewStart + (x - Pad) / WaveW * ViewLen, 0, Duration);

        void EnsurePeaks(int columns)
        {
            if (_peaks != null && _peaksFor == columns && _peaksFrom == ViewStart && _peaksTo == ViewEnd) return;
            _peaks = new float[columns];
            _peaksFor = columns;
            _peaksFrom = ViewStart;
            _peaksTo = ViewEnd;
            int n = _audio.Length;
            if (n == 0) return;
            long from = (long)(ViewStart * _sr), span = Math.Max(1, (long)(ViewLen * _sr));
            for (int c = 0; c < columns; c++)
            {
                long a = from + span * c / columns, b = from + span * (c + 1) / columns;
                if (b <= a) b = a + 1;
                a = Math.Clamp(a, 0, n);
                b = Math.Clamp(b, 0, n);
                float m = 0;
                for (long i = a; i < b; i++)
                {
                    float v = Math.Abs(_audio[i]);
                    if (v > m) m = v;
                }
                // мягкая нормализация, чтобы тихий голос был виден
                _peaks[c] = Math.Min(1f, m * _normGain);
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            dc.DrawRoundedRectangle(_bg, null, new Rect(0, 0, w, h), 10, 10);
            double waveTop = 12, waveH = h - RulerH - waveTop - 6, mid = waveTop + waveH / 2;
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

            if (Duration <= 0)
            {
                var ft = Text(EmptyText, 13, _label, dpi);
                dc.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2));
                return;
            }

            // шкала времени: отсчёт назад от «сейчас» (откат) или от начала (обрезка); шаг — по видимому куску
            double step = NiceStep(ViewLen);
            string Fmt(double v)
            {
                if (step >= 1) return AbsoluteRuler ? TimeSpan.FromSeconds(v).ToString(@"m\:ss") : $"{v:0}";
                string f = step >= 0.1 ? "0.0" : "0.00";
                return AbsoluteRuler ? $"{(int)(v / 60)}:{(v % 60).ToString("00." + f[2..], CultureInfo.InvariantCulture)}"
                                     : v.ToString(f, CultureInfo.InvariantCulture);
            }
            // метки — в «круглых» точках относительно начала (обрезка) или конца (откат)
            double first = AbsoluteRuler ? Math.Ceiling(ViewStart / step - 1e-9) * step : Math.Ceiling((Duration - ViewEnd) / step - 1e-9) * step;
            double last = AbsoluteRuler ? ViewEnd : Duration - ViewStart;
            for (double v = first; v <= last + 1e-9; v += step)
            {
                double t = AbsoluteRuler ? v : Duration - v;
                double x = X(t);
                dc.DrawRectangle(_tick, null, new Rect(x, waveTop, 1, waveH));
                string label = AbsoluteRuler ? Fmt(v) : v < 1e-6 ? "сейчас" : $"-{Fmt(v)} с";
                var ft = Text(label, 10.5, _label, dpi);
                double lx = Math.Clamp(x - ft.Width / 2, 2, w - ft.Width - 2);
                dc.DrawText(ft, new Point(lx, h - RulerH + 3));
            }

            // полоса прокрутки, когда приближено: где мы во всём звуке
            if (Zoom > 1.001)
            {
                double bx = Pad + ViewStart / Duration * WaveW, bw = Math.Max(14, ViewLen / Duration * WaveW);
                dc.DrawRoundedRectangle(_tick, null, new Rect(Pad, 3, WaveW, 4), 2, 2);
                dc.DrawRoundedRectangle(_selBar, null, new Rect(bx, 3, bw, 4), 2, 2);
            }

            // выделение
            double sx = X(SelStart), ex = X(SelEnd);
            bool sel = HasSelection;
            dc.PushClip(new RectangleGeometry(new Rect(Pad - 6, 0, WaveW + 12, h)));
            if (sel) dc.DrawRoundedRectangle(_selFill, null, new Rect(sx, waveTop - 4, Math.Max(1, ex - sx), waveH + 8), 8, 8);
            foreach (var m in Marks)
            {
                double mx = X(m);
                if (mx >= Pad - 1 && mx <= Pad + WaveW + 1) dc.DrawRectangle(_label, null, new Rect(mx, waveTop - 4, 1, waveH + 8));
            }

            // столбики волны
            int cols = Math.Max(1, (int)(WaveW / BarStep));
            EnsurePeaks(cols);
            for (int c = 0; c < cols; c++)
            {
                double x = Pad + c * BarStep;
                double amp = Math.Max(1.5, _peaks![c] * (waveH / 2 - 2));
                bool inSel = !sel || (x + BarW >= sx && x <= ex);
                dc.DrawRoundedRectangle(inSel ? _selBar : _dimBar, null, new Rect(x, mid - amp, BarW, amp * 2), 1, 1);
            }

            // курсор редактора (без выделения)
            if (!sel)
            {
                double cx0 = X(CursorPos);
                dc.DrawLine(_handlePen, new Point(cx0, waveTop - 4), new Point(cx0, waveTop + waveH + 4));
                var tri = new StreamGeometry();
                using (var g = tri.Open())
                {
                    g.BeginFigure(new Point(cx0 - 6, waveTop - 6), true, true);
                    g.LineTo(new Point(cx0 + 6, waveTop - 6), true, false);
                    g.LineTo(new Point(cx0, waveTop + 2), true, false);
                }
                dc.DrawGeometry(_handle, null, tri);
            }

            // ручки (только те, что в видимом куске)
            foreach (double hx in sel ? new[] { sx, ex } : Array.Empty<double>())
            {
                if (hx < Pad - 6 || hx > Pad + WaveW + 6) continue;
                dc.DrawLine(_handlePen, new Point(hx, waveTop - 4), new Point(hx, waveTop + waveH + 4));
                dc.DrawRoundedRectangle(_handle, null, new Rect(hx - 5, mid - 14, 10, 28), 5, 5);
            }

            // длительность выделения
            double sl = SelEnd - SelStart;
            if (sel)
            {
            var len = Text(sl < 1 ? $"{sl.ToString("0.00", CultureInfo.InvariantCulture)} с" : $"{sl.ToString("0.0", CultureInfo.InvariantCulture)} с", 12, _text, dpi);
            double cx = Math.Clamp((sx + ex) / 2 - len.Width / 2, 4, w - len.Width - 4);
            dc.DrawRoundedRectangle(_pill, null,
                                    new Rect(cx - 8, waveTop - 2, len.Width + 16, len.Height + 4), 8, 8);
            dc.DrawText(len, new Point(cx, waveTop));
            }

            if (!double.IsNaN(Playhead))
            {
                double px = X(Playhead);
                dc.DrawLine(_playPen, new Point(px, waveTop - 4), new Point(px, waveTop + waveH + 4));
            }
            dc.Pop();
        }

        static double NiceStep(double d)
        {
            foreach (var s in new double[] { 0.01, 0.02, 0.05, 0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300 })
                if (d / s <= 9) return s;
            return 600;
        }

        static FormattedText Text(string s, double size, Brush b, double dpi) =>
            new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, size, b, dpi);

        // ------------------- мышь
        enum Drag { None, Start, End, Move, New }
        Drag _drag;
        double _anchor, _moveOffset;

        bool _pending;
        double _downX;

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (Duration <= 0) return;
            double x = e.GetPosition(this).X, t = T(x);
            if (EditorMode)
            {
                bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                if (HasSelection && Math.Abs(x - X(SelStart)) < 9) _drag = Drag.Start;
                else if (HasSelection && Math.Abs(x - X(SelEnd)) < 9) _drag = Drag.End;
                else if (shift)
                {
                    _anchor = HasSelection ? (Math.Abs(t - SelStart) > Math.Abs(t - SelEnd) ? SelStart : SelEnd) : CursorPos;
                    _drag = Drag.New;
                    SetSelection(Math.Min(_anchor, t), Math.Max(_anchor, t), true);
                }
                else { _drag = Drag.New; _anchor = t; _pending = true; _downX = x; }
                CaptureMouse();
                e.Handled = true;
                return;
            }
            if (Math.Abs(x - X(SelStart)) < 9) _drag = Drag.Start;
            else if (Math.Abs(x - X(SelEnd)) < 9) _drag = Drag.End;
            else if (t > SelStart && t < SelEnd) { _drag = Drag.Move; _moveOffset = t - SelStart; }
            else { _drag = Drag.New; _anchor = t; SetSelection(t, t + MinSel, true); }
            CaptureMouse();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            double x = e.GetPosition(this).X, t = T(x);
            if (_drag == Drag.None)
            {
                bool nearHandle = HasSelection && (Math.Abs(x - X(SelStart)) < 9 || Math.Abs(x - X(SelEnd)) < 9);
                Cursor = nearHandle ? Cursors.SizeWE : (!EditorMode && t > SelStart && t < SelEnd ? Cursors.SizeAll : Cursors.IBeam);
                return;
            }
            if (_pending)
            {
                if (Math.Abs(x - _downX) < 3) return;   // ещё не тянем — это может быть щелчок
                _pending = false;
            }
            // тянем за край видимого куска — листаем
            if (Zoom > 1.001)
            {
                if (x < Pad) PanBy(-ViewLen * 0.03);
                else if (x > Pad + WaveW) PanBy(ViewLen * 0.03);
                t = T(x);
            }
            switch (_drag)
            {
                case Drag.Start: SetSelection(Math.Min(t, SelEnd - MinSel), SelEnd, true); break;
                case Drag.End: SetSelection(SelStart, Math.Max(t, SelStart + MinSel), true); break;
                case Drag.New: SetSelection(Math.Min(_anchor, t), Math.Max(_anchor, t), true); break;
                case Drag.Move:
                    double len = SelEnd - SelStart;
                    double s = Math.Clamp(t - _moveOffset, 0, Duration - len);
                    SetSelection(s, s + len, true);
                    break;
            }
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (_pending) { _pending = false; SetCursor(_anchor); UserEdited?.Invoke(); }
            _drag = Drag.None;
            ReleaseMouseCapture();
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (Duration <= 0) return;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) PanBy(-e.Delta / 120.0 * ViewLen * 0.15);
            else ZoomAt(T(e.GetPosition(this).X), e.Delta > 0 ? 1.4 : 1 / 1.4);
            e.Handled = true;
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo info)
        {
            base.OnRenderSizeChanged(info);
            _peaks = null;
            InvalidateVisual();
        }
    }
}
