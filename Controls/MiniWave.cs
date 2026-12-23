using System;
using System.Windows;
using System.Windows.Media;

namespace DazzlePad.Controls
{
    /// <summary>Миниатюра волны одним рисунком (без десятков вложенных элементов — галерея быстро перестраивается при поиске).</summary>
    public sealed class MiniWave : FrameworkElement
    {
        public static readonly DependencyProperty BrushProperty = DependencyProperty.Register(nameof(Brush), typeof(Brush), typeof(MiniWave),
            new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

        public Brush Brush { get => (Brush)GetValue(BrushProperty); set => SetValue(BrushProperty, value); }

        float[] _peaks = Array.Empty<float>();
        public float[] Peaks { get => _peaks; set { _peaks = value; InvalidateVisual(); } }

        public MiniWave()
        {
            SetResourceReference(BrushProperty, "MutedBrush");
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (_peaks.Length == 0)
            {
                dc.DrawRectangle(Brush, null, new Rect(0, h / 2, w, 1));   // ещё читается
                return;
            }
            double step = w / _peaks.Length, bw = Math.Max(1, step * 0.62), r = Math.Min(1.5, bw / 2);
            for (int i = 0; i < _peaks.Length; i++)
            {
                double bh = Math.Max(2, Math.Sqrt(Math.Clamp(_peaks[i], 0f, 1f)) * h);
                dc.DrawRoundedRectangle(Brush, null, new Rect(i * step, (h - bh) / 2, bw, bh), r, r);
            }
        }
    }
}
