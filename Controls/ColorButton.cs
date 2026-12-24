using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace DazzlePad.Controls
{
    /// <summary>Кнопка-образец цвета: по клику — палитра (оттенок/насыщенность/яркость, HEX, готовые цвета).</summary>
    public sealed class ColorButton : Button
    {
        static readonly string[] Presets =
        {
            "#000000", "#0A0C11", "#111827", "#1F2937", "#374151", "#6B7280", "#9CA3AF", "#E5E7EB", "#F9FAFB", "#FFFFFF",
            "#EF4444", "#F97316", "#F59E0B", "#EAB308", "#84CC16", "#22C55E", "#10B981", "#14B8A6", "#06B6D4", "#0EA5E9",
            "#3B82F6", "#6366F1", "#8B5CF6", "#A855F7", "#D946EF", "#EC4899", "#F43F5E", "#FF2A6D", "#FCEE0A", "#00FFC6",
        };

        readonly Border _swatch = new() { Width = 26, Height = 26, CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1) };
        readonly TextBlock _label = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), FontFamily = new FontFamily("Consolas, Segoe UI") };
        readonly Popup _popup = new() { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Bottom, PopupAnimation = PopupAnimation.Fade, VerticalOffset = 6 };
        readonly Slider _hue = new() { Minimum = 0, Maximum = 360 };
        readonly Slider _sat = new() { Minimum = 0, Maximum = 1 };
        readonly Slider _val = new() { Minimum = 0, Maximum = 1 };
        readonly Border _preview = new() { Height = 38, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1) };
        readonly TextBox _hexBox = new() { Margin = new Thickness(10, 0, 0, 0), Width = 110 };
        bool _sync;
        string _hex = "#8B5CF6";

        public event Action? Changed;

        public string Hex
        {
            get => _hex;
            set { _hex = Normalize(value) ?? _hex; SyncFromHex(); }
        }

        public ColorButton()
        {
            SetResourceReference(StyleProperty, typeof(Button));   // стиль по типу к наследнику сам не применяется
            HorizontalContentAlignment = HorizontalAlignment.Left;
            Padding = new Thickness(8, 6, 14, 6);
            FontWeight = FontWeights.Normal;
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(_swatch);
            sp.Children.Add(_label);
            Content = sp;
            _swatch.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            _preview.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            BuildPopup();
            Click += (_, _) => _popup.IsOpen = true;
            SyncFromHex();
        }

        static Label Caption(string t)
        {
            var l = new Label { Content = t, Padding = new Thickness(0, 10, 0, 4), FontSize = 12 };
            l.SetResourceReference(ForegroundProperty, "MutedBrush");
            return l;
        }

        void BuildPopup()
        {
            foreach (var s in new[] { _hue, _sat, _val }) s.SetResourceReference(StyleProperty, "GradientSlider");
            var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
            for (int i = 0; i <= 6; i++) rainbow.GradientStops.Add(new GradientStop(FromHsv(i * 60, 1, 1), i / 6.0));
            _hue.Background = rainbow;

            var top = new DockPanel();
            DockPanel.SetDock(_hexBox, Dock.Right);
            top.Children.Add(_hexBox);
            top.Children.Add(_preview);

            var presets = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            foreach (var p in Presets)
            {
                var b = new Border
                {
                    Width = 22, Height = 22, Margin = new Thickness(0, 0, 4, 4), CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand,
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(p)), BorderThickness = new Thickness(1), ToolTip = p,
                };
                b.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
                string hex = p;
                b.MouseLeftButtonUp += (_, _) => { Hex = hex; Changed?.Invoke(); };
                presets.Children.Add(b);
            }

            var panel = new StackPanel { Width = 290 };
            panel.Children.Add(top);
            panel.Children.Add(Caption("Оттенок"));
            panel.Children.Add(_hue);
            panel.Children.Add(Caption("Насыщенность"));
            panel.Children.Add(_sat);
            panel.Children.Add(Caption("Яркость"));
            panel.Children.Add(_val);
            panel.Children.Add(presets);

            var root = new Border { Padding = new Thickness(14), CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Child = panel };
            root.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
            root.SetResourceReference(Border.BorderBrushProperty, "DialogBorderBrush");
            _popup.Child = root;
            _popup.PlacementTarget = this;

            _hue.ValueChanged += (_, _) => FromSliders();
            _sat.ValueChanged += (_, _) => FromSliders();
            _val.ValueChanged += (_, _) => FromSliders();
            _hexBox.TextChanged += (_, _) =>
            {
                if (_sync) return;
                var n = Normalize(_hexBox.Text);
                if (n == null) return;
                _hex = n;
                SyncFromHex(keepText: true);
                Changed?.Invoke();
            };
        }

        void FromSliders()
        {
            if (_sync) return;
            var c = FromHsv(_hue.Value, _sat.Value, _val.Value);
            _hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            SyncFromHex(keepSliders: true);
            Changed?.Invoke();
        }

        void SyncFromHex(bool keepSliders = false, bool keepText = false)
        {
            _sync = true;
            var c = (Color)ColorConverter.ConvertFromString(_hex);
            var brush = new SolidColorBrush(c);
            _swatch.Background = brush;
            _preview.Background = brush;
            _label.Text = _hex;
            if (!keepText) _hexBox.Text = _hex;
            var (h, s, v) = ToHsv(c);
            if (!keepSliders)
            {
                if (s > 0.001 && v > 0.001) _hue.Value = h;
                _sat.Value = s;
                _val.Value = v;
            }
            double hue = _hue.Value;
            _sat.Background = new LinearGradientBrush(FromHsv(hue, 0, Math.Max(0.15, _val.Value)), FromHsv(hue, 1, Math.Max(0.15, _val.Value)), 0);
            _val.Background = new LinearGradientBrush(Colors.Black, FromHsv(hue, _sat.Value, 1), 0);
            _sync = false;
        }

        static string? Normalize(string? t)
        {
            if (string.IsNullOrWhiteSpace(t)) return null;
            t = t.Trim().TrimStart('#');
            if (t.Length == 3) t = $"{t[0]}{t[0]}{t[1]}{t[1]}{t[2]}{t[2]}";
            if (t.Length != 6 || !int.TryParse(t, NumberStyles.HexNumber, null, out _)) return null;
            return "#" + t.ToUpperInvariant();
        }

        public static Color FromHsv(double h, double s, double v)
        {
            h = ((h % 360) + 360) % 360;
            double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
            (double r, double g, double b) = h switch
            {
                < 60 => (c, x, 0.0),
                < 120 => (x, c, 0.0),
                < 180 => (0.0, c, x),
                < 240 => (0.0, x, c),
                < 300 => (x, 0.0, c),
                _ => (c, 0.0, x),
            };
            return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
        }

        public static (double h, double s, double v) ToHsv(Color c)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            double h = 0;
            if (d > 1e-9)
            {
                if (max == r) h = 60 * (((g - b) / d) % 6);
                else if (max == g) h = 60 * ((b - r) / d + 2);
                else h = 60 * ((r - g) / d + 4);
            }
            if (h < 0) h += 360;
            return (h, max <= 0 ? 0 : d / max, max);
        }
    }
}
