using System;
using System.Windows;
using System.Windows.Controls;

namespace DazzlePad.Controls
{
    /// <summary>Сетка плиток, которая растягивает колонки на всю ширину.</summary>
    public sealed class TilePanel : Panel
    {
        public double MinItemWidth { get; set; } = 190;
        public double ItemHeight { get; set; } = 112;
        public double Spacing { get; set; } = 12;

        (int cols, double itemW) Layout(double width)
        {
            if (double.IsInfinity(width) || width <= 0) width = 900;
            int cols = Math.Max(1, (int)((width + Spacing) / (MinItemWidth + Spacing)));
            double itemW = (width - Spacing * (cols - 1)) / cols;
            return (cols, Math.Max(40, itemW));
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
            for (int i = 0; i < InternalChildren.Count; i++)
            {
                int r = i / cols, c = i % cols;
                InternalChildren[i].Arrange(new Rect(c * (itemW + Spacing), r * (ItemHeight + Spacing), itemW, ItemHeight));
            }
            return final;
        }
    }
}
