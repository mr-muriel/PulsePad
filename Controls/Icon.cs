using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;

namespace DazzlePad.Controls
{
    /// <summary>Векторный значок: рисуется цветом текста родителя, поэтому сам подхватывает тему, наведение и «выключено».</summary>
    public sealed class Icon : FrameworkElement
    {
        public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(string), typeof(Icon),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(nameof(Size), typeof(double), typeof(Icon),
            new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(Icon),
            new FrameworkPropertyMetadata(SystemColors.ControlTextBrush, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

        public string Kind { get => (string)GetValue(KindProperty); set => SetValue(KindProperty, value); }
        public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
        public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

        static readonly Dictionary<string, Geometry> Cache = new();

        public Icon()
        {
            VerticalAlignment = VerticalAlignment.Center;
            IsHitTestVisible = false;
        }

        static Geometry? Geo(string kind)
        {
            if (Cache.TryGetValue(kind, out var g)) return g;
            if (!IconData.Paths.TryGetValue(kind, out var d)) return null;
            g = Geometry.Parse(d);
            g.Freeze();
            return Cache[kind] = g;
        }

        public static bool Has(string kind) => IconData.Paths.ContainsKey(kind);

        /// <summary>Нарисовать значок внутри чужого OnRender (круговое меню), центр — в точке c.</summary>
        public static void Draw(DrawingContext dc, string kind, Brush brush, Point c, double size)
        {
            var g = Geo(kind);
            if (g == null) return;
            double k = size / 24;
            dc.PushTransform(new TranslateTransform(c.X - size / 2, c.Y - size / 2));
            dc.PushTransform(new ScaleTransform(k, k));
            if (kind.EndsWith("-fill")) dc.DrawGeometry(brush, null, g);
            else dc.DrawGeometry(null, new Pen(brush, Math.Clamp(1.6 / k, 1.6, 2.6)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, g);
            dc.Pop();
            dc.Pop();
        }

        protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

        protected override void OnRender(DrawingContext dc)
        {
            var g = Geo(Kind);
            if (g == null) return;
            double k = Size / 24;
            dc.PushTransform(new TranslateTransform((ActualWidth - Size) / 2, (ActualHeight - Size) / 2));
            dc.PushTransform(new ScaleTransform(k, k));
            if (Kind.EndsWith("-fill")) dc.DrawGeometry(Foreground, null, g);
            else
            {
                // толщина линии почти не зависит от размера: мелкие значки не «худеют»
                var pen = new Pen(Foreground, Math.Clamp(1.6 / k, 1.6, 2.6)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
                dc.DrawGeometry(null, pen, g);
            }
            dc.Pop();
            dc.Pop();
        }
    }

    /// <summary>Содержимое кнопок и пунктов меню: значок, при желании с подписью.</summary>
    public static class Ui
    {
        public static Icon Ico(string kind, double size = 16) => new() { Kind = kind, Size = size, HorizontalAlignment = HorizontalAlignment.Center };

        /// <summary>Свой цвет значка из палитры темы (иначе — цвет текста родителя).</summary>
        public static Icon Tint(this Icon ico, string brushKey)
        {
            ico.SetResourceReference(Icon.ForegroundProperty, brushKey);
            return ico;
        }

        public static StackPanel Label(string kind, string text, double size = 16, double gap = 9, string? tail = null)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(Ico(kind, size));
            sp.Children.Add(new TextBlock { Text = text, Margin = new Thickness(gap, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            if (tail != null)
            {
                var t = Ico(tail, 14);
                t.Margin = new Thickness(6, 1, 0, 0);
                sp.Children.Add(t);
            }
            return sp;
        }

        /// <summary>Сменить значок кнопки, не пересоздавая содержимое (вызывается из таймеров).</summary>
        public static void SetIcon(ContentControl b, string kind)
        {
            var ico = b.Content as Icon ?? (b.Content is StackPanel { Children: { Count: > 0 } ch } ? ch[0] as Icon : null);
            if (ico == null) b.Content = Ico(kind);
            else if (ico.Kind != kind) ico.Kind = kind;
        }

        /// <summary>То же вместе с подписью: «Прослушать» ↔ «Стоп».</summary>
        public static void SetLabel(ContentControl b, string kind, string text)
        {
            SetIcon(b, kind);
            if (b.Content is StackPanel { Children: { Count: > 1 } ch } && ch[1] is TextBlock t && t.Text != text) t.Text = text;
        }

        /// <summary>Поле поиска: значок и подсказка рисуются шаблоном, отдельные надписи поверх не нужны.</summary>
        public static TextBox Search(string hint)
        {
            var t = new TextBox { Tag = hint };
            t.SetResourceReference(FrameworkElement.StyleProperty, "SearchBox");
            return t;
        }
    }

    /// <summary>{c:Ico search} — значок в разметке.</summary>
    [MarkupExtensionReturnType(typeof(object))]
    public sealed class IcoExtension : MarkupExtension
    {
        public string Kind { get; set; }
        public double Size { get; set; } = 16;
        public IcoExtension(string kind) => Kind = kind;
        public override object ProvideValue(IServiceProvider sp) => Ui.Ico(Kind, Size);
    }

    /// <summary>{c:Label plus, 'Добавить'} — значок с подписью в разметке.</summary>
    [MarkupExtensionReturnType(typeof(object))]
    public sealed class LabelExtension : MarkupExtension
    {
        public string Kind { get; set; }
        public string Text { get; set; }
        public double Size { get; set; } = 16;
        public LabelExtension(string kind, string text) { Kind = kind; Text = text; }
        public override object ProvideValue(IServiceProvider sp) => Ui.Label(Kind, Text, Size);
    }
}
