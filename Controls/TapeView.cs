using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace DazzlePad.Controls
{
    /// <summary>
    /// Лента отката: всё, что сейчас лежит в буфере, вживую. Вверх — ваш голос, вниз — звук ПК, справа — «сейчас».
    /// Щелчок сохраняет кусок от этого места до текущего момента.
    /// </summary>
    public sealed class TapeView : FrameworkElement
    {
        const int Bins = 180;
        const double Pad = 14, RulerH = 18;

        readonly float[] _mic = new float[Bins], _pc = new float[Bins];   // кольцо; _head — текущая (недописанная) ячейка
        int _head, _count;
        double _cap = 120, _filled;
        bool _active;
        DateTime _binStart = DateTime.UtcNow;
        double _hover = -1;

        Brush _bg = Brushes.Black, _micBrush = Brushes.White, _pcBrush = Brushes.White, _axis = Brushes.Gray, _label = Brushes.Gray,
              _text = Brushes.White, _sel = Brushes.Transparent, _pill = Brushes.Black;

        /// <summary>Просят сохранить последние N секунд.</summary>
        public event Action<double>? Capture;

        public TapeView()
        {
            Height = 92;
            RefreshTheme();
            Loaded += (_, _) => { ThemeManager.Changed -= OnTheme; ThemeManager.Changed += OnTheme; RefreshTheme(); };
            Unloaded += (_, _) => ThemeManager.Changed -= OnTheme;
        }

        void OnTheme() => Dispatcher.BeginInvoke(new Action(RefreshTheme));

        void RefreshTheme()
        {
            _bg = ThemeManager.B("WaveBgColor");
            _micBrush = ThemeManager.B("AccentColor");
            _pcBrush = ThemeManager.B("Accent2Color");
            _axis = ThemeManager.B("TextColor", 0x20);
            _label = ThemeManager.B("MutedColor");
            _text = ThemeManager.B("TextColor");
            _sel = ThemeManager.B("TextColor", 0x14);
            _pill = ThemeManager.B("PanelAltColor");
            InvalidateVisual();
        }

        /// <summary>Вызывать ~30 раз в секунду, в том числе когда окно скрыто: лента должна совпадать с буфером.</summary>
        public void Push(float mic, float pc, bool active, double filledSec, double capacitySec)
        {
            bool redraw = active != _active;
            if (Math.Abs(capacitySec - _cap) > 0.5 || (active && !_active))
            {
                // буфер начали заново — старая картинка ему больше не соответствует
                Array.Clear(_mic);
                Array.Clear(_pc);
                _head = 0;
                _count = 1;
                _cap = Math.Max(1, capacitySec);
                _binStart = DateTime.UtcNow;
                redraw = true;
            }
            _active = active;
            _filled = filledSec;
            if (active)
            {
                double binSec = _cap / Bins;
                var now = DateTime.UtcNow;
                // после сна компьютера не прокручиваем больше одной полной ленты
                for (int guard = 0; (now - _binStart).TotalSeconds >= binSec; guard++)
                {
                    if (guard >= Bins) { _binStart = now; break; }
                    _binStart = _binStart.AddSeconds(binSec);
                    _head = (_head + 1) % Bins;
                    _count = Math.Min(Bins, _count + 1);
                    _mic[_head] = _pc[_head] = 0;
                    redraw = true;
                }
                if (mic > _mic[_head] * 1.1f) { _mic[_head] = mic; redraw = true; }
                if (pc > _pc[_head] * 1.1f) { _pc[_head] = pc; redraw = true; }
            }
            if (redraw && IsVisible) InvalidateVisual();
        }

        double SecondsAt(double x)
        {
            double w = ActualWidth - 2 * Pad;
            return Math.Clamp((Pad + w - x) / w, 0, 1) * _cap;
        }

        bool CanCapture(double sec) => _active && sec >= 1 && _filled >= 1;

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _hover = e.GetPosition(this).X;
            Cursor = CanCapture(SecondsAt(_hover)) ? Cursors.Hand : null;
            InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = -1;
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            double sec = SecondsAt(e.GetPosition(this).X);
            if (CanCapture(sec)) Capture?.Invoke(Math.Min(sec, _filled));
        }

        static double Level(float v) => Math.Clamp((20 * Math.Log10(Math.Max(v, 1e-5)) + 48) / 48, 0, 1);

        FormattedText Text(string s, double size, Brush b, bool strong = false) =>
            new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface((FontFamily)FindResource("UiFont"), FontStyles.Normal, strong ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
                size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);

        protected override void OnRender(DrawingContext dc)
        {
            double W = ActualWidth, H = ActualHeight, w = W - 2 * Pad;
            dc.DrawRoundedRectangle(_bg, null, new Rect(0, 0, W, H), 10, 10);
            if (w < 60) return;
            double top = 8, bottom = H - RulerH, mid = top + (bottom - top) * 0.5, half = (bottom - top) / 2 - 1;

            if (!_active)
            {
                var off = Text("Откат выключен. Включите «Вести буфер отката» в настройках.", 13, _label);
                dc.DrawText(off, new Point((W - off.Width) / 2, (H - off.Height) / 2));
                return;
            }

            // шкала времени: шаг подбирается под длину буфера
            double step = _cap <= 30 ? 5 : _cap <= 75 ? 15 : _cap <= 180 ? 30 : 60;
            for (double s = step; s < _cap - step * 0.3; s += step)
            {
                double x = Pad + w - s / _cap * w;
                dc.DrawRectangle(_axis, null, new Rect(x, top, 1, bottom - top));
                var t = Text(s < 60 ? $"−{s:0} с" : s % 60 == 0 ? $"−{s / 60:0} мин" : $"−{(int)(s / 60)}:{s % 60:00}", 11, _label);
                dc.DrawText(t, new Point(x - t.Width / 2, bottom + 1));
            }
            var nowT = Text("сейчас", 11, _label);
            dc.DrawText(nowT, new Point(Pad + w - nowT.Width, bottom + 1));

            double hoverSec = _hover >= 0 ? Math.Min(SecondsAt(_hover), _filled) : -1;
            bool pick = _hover >= 0 && CanCapture(hoverSec);
            double hx = Pad + w - hoverSec / _cap * w;
            if (pick) dc.DrawRoundedRectangle(_sel, null, new Rect(hx, top - 4, Pad + w - hx + 4, bottom - top + 6), 5, 5);

            dc.DrawRectangle(_axis, null, new Rect(Pad, mid, w, 1));
            double bin = w / Bins, bw = Math.Max(1.5, bin * 0.6);
            for (int i = 0; i < _count; i++)
            {
                int k = (_head - i + Bins) % Bins;
                double x = Pad + w - (i + 1) * bin;
                double a = Level(_mic[k]) * half, b = Level(_pc[k]) * half;
                bool dim = pick && x < hx - bin;
                if (dim) dc.PushOpacity(0.35);
                if (a > 0.7) dc.DrawRoundedRectangle(_micBrush, null, new Rect(x, mid - a, bw, a), 1, 1);
                if (b > 0.7) dc.DrawRoundedRectangle(_pcBrush, null, new Rect(x, mid + 1, bw, b), 1, 1);
                if (dim) dc.Pop();
            }

            if (!pick) return;
            dc.DrawRectangle(_text, null, new Rect(hx, top - 4, 1.5, bottom - top + 6));
            var ts = TimeSpan.FromSeconds(hoverSec);
            var tip = Text($"Сохранить последние {(int)ts.TotalMinutes}:{ts.Seconds:00}", 12.5, _text, strong: true);
            double tw = tip.Width + 20, th = 26;
            double tx = hx + 8 + tw < W - 6 ? hx + 8 : hx - 8 - tw;
            tx = Math.Clamp(tx, 6, Math.Max(6, W - tw - 6));
            dc.DrawRoundedRectangle(_pill, null, new Rect(tx, mid - th / 2, tw, th), 7, 7);
            dc.DrawText(tip, new Point(tx + 10, mid - tip.Height / 2));
        }
    }
}
