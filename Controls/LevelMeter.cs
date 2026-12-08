using System;
using System.Windows;
using System.Windows.Media;

namespace DazzlePad.Controls
{
    /// <summary>Индикатор уровня в дБ с удержанием пика.</summary>
    public sealed class LevelMeter : FrameworkElement
    {
        double _value, _peak;
        int _peakHold;

        Brush _bg = Brushes.Gray, _fill = Brushes.Cyan, _peakBrush = Brushes.White;

        void RefreshTheme()
        {
            _bg = ThemeManager.B("TrackColor");
            var g = new LinearGradientBrush(new GradientStopCollection
            {
                new GradientStop(ThemeManager.C("Accent2Color"), 0),
                new GradientStop(ThemeManager.C("AccentColor"), 0.75),
                new GradientStop(ThemeManager.C("DangerColor"), 1),
            }, new Point(0, 0.5), new Point(1, 0.5));
            g.Freeze();
            _fill = g;
            _peakBrush = ThemeManager.B("TextColor");
            InvalidateVisual();
        }

        void OnThemeChanged() => Dispatcher.BeginInvoke(new Action(RefreshTheme));

        public LevelMeter()
        {
            RefreshTheme();
            Loaded += (_, _) => { ThemeManager.Changed -= OnThemeChanged; ThemeManager.Changed += OnThemeChanged; RefreshTheme(); };
            Unloaded += (_, _) => ThemeManager.Changed -= OnThemeChanged;
            Height = 6;
            SnapsToDevicePixels = true;
        }

        /// <summary>v — линейный пик 0..1 (вызывать ~30 раз в секунду).</summary>
        public void Push(float v)
        {
            double db = 20 * Math.Log10(Math.Max(v, 1e-5));
            double x = Math.Clamp((db + 54) / 54, 0, 1);
            _value = x > _value ? x : _value * 0.86;
            if (x >= _peak) { _peak = x; _peakHold = 25; }
            else if (_peakHold > 0) _peakHold--;
            else _peak = Math.Max(0, _peak - 0.02);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight, r = h / 2;
            dc.DrawRoundedRectangle(_bg, null, new Rect(0, 0, w, h), r, r);
            if (_value > 0.005)
            {
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, w * _value, h), r, r));
                dc.DrawRoundedRectangle(_fill, null, new Rect(0, 0, w, h), r, r);
                dc.Pop();
            }
            if (_peak > 0.02)
                dc.DrawRectangle(_peakBrush, null, new Rect(Math.Min(w - 2, w * _peak), 0, 2, h));
        }
    }
}
