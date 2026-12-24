using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DazzlePad.Controls
{
    /// <summary>
    /// Сетка плиток, которая растягивает колонки на всю ширину. С Animate плитки не перескакивают на новое место,
    /// а доезжают: видно, куда сдвинулись соседи при перетаскивании.
    /// </summary>
    public sealed class TilePanel : Panel
    {
        public double MinItemWidth { get; set; } = 190;
        public double ItemHeight { get; set; } = 112;
        public double Spacing { get; set; } = 12;
        public bool Animate { get; set; }

        /// <summary>В Windows выключены эффекты анимации — всё переставляется сразу.</summary>
        public static bool MotionOff => !SystemParameters.ClientAreaAnimation;

        static readonly DependencyProperty SlotProperty = DependencyProperty.RegisterAttached("Slot", typeof(Point?), typeof(TilePanel));

        double _lastItemW = -1;

        (int cols, double itemW) Layout(double width)
        {
            if (double.IsInfinity(width) || width <= 0) width = 900;
            int cols = Math.Max(1, (int)((width + Spacing) / (MinItemWidth + Spacing)));
            double itemW = (width - Spacing * (cols - 1)) / cols;
            return (cols, Math.Max(40, itemW));
        }

        /// <summary>Место i-й плитки (координаты панели).</summary>
        public Rect SlotRect(int i)
        {
            var (cols, itemW) = Layout(ActualWidth);
            return new Rect(i % cols * (itemW + Spacing), i / cols * (ItemHeight + Spacing), itemW, ItemHeight);
        }

        /// <summary>Над каким местом точка; -1 — мимо сетки.</summary>
        public int SlotAt(Point p)
        {
            int n = InternalChildren.Count;
            if (n == 0) return -1;
            var (cols, itemW) = Layout(ActualWidth);
            double total = (n + cols - 1) / cols * (ItemHeight + Spacing);
            if (p.X < -30 || p.X > ActualWidth + 30 || p.Y < -30 || p.Y > total + ItemHeight) return -1;
            int c = Math.Clamp((int)Math.Floor((p.X + Spacing / 2) / (itemW + Spacing)), 0, cols - 1);
            int r = Math.Max(0, (int)Math.Floor((p.Y + Spacing / 2) / (ItemHeight + Spacing)));
            return Math.Min(n - 1, r * cols + c);
        }

        protected override Size MeasureOverride(Size available)
        {
            var (cols, itemW) = Layout(available.Width);
            foreach (UIElement c in InternalChildren) c.Measure(new Size(itemW, ItemHeight));
            int n = InternalChildren.Count;
            int rows = (n + cols - 1) / cols;
            double w = double.IsInfinity(available.Width) ? cols * (itemW + Spacing) : available.Width;
            return new Size(w, rows == 0 ? 0 : rows * ItemHeight + (rows - 1) * Spacing);
        }

        protected override Size ArrangeOverride(Size final)
        {
            var (cols, itemW) = Layout(final.Width);
            bool move = Animate && !MotionOff && Math.Abs(itemW - _lastItemW) < 0.5;   // при изменении ширины окна не «плывём»
            _lastItemW = itemW;
            for (int i = 0; i < InternalChildren.Count; i++)
            {
                var child = InternalChildren[i];
                var to = new Point(i % cols * (itemW + Spacing), i / cols * (ItemHeight + Spacing));
                var from = (Point?)child.GetValue(SlotProperty);
                child.Arrange(new Rect(to, new Size(itemW, ItemHeight)));
                if (from != to) child.SetValue(SlotProperty, (Point?)to);
                if (!Animate) continue;
                if (move && from is { } f && f != to) Slide(child, f - to);
                else if (!move && child.RenderTransform is TranslateTransform still && !still.IsFrozen)
                {
                    still.BeginAnimation(TranslateTransform.XProperty, null);
                    still.BeginAnimation(TranslateTransform.YProperty, null);
                }
            }
            return final;
        }

        static void Slide(UIElement child, Vector delta)
        {
            if (child.RenderTransform is not TranslateTransform t || t.IsFrozen) child.RenderTransform = t = new TranslateTransform();
            // если плитка ещё едет, продолжаем с того места, где она сейчас видна
            double x = t.X + delta.X, y = t.Y + delta.Y;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var time = TimeSpan.FromMilliseconds(230);
            t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, 0, time) { EasingFunction = ease });
            t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(y, 0, time) { EasingFunction = ease });
        }
    }
}
