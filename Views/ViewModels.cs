using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using DazzlePad.Controls;
using DazzlePad.Core;
using DazzlePad.Input;

namespace DazzlePad.Views
{
    public abstract class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        protected void Raise([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }
    }

    public static class Palette
    {
        static readonly string[] Hex =
            { "#7BA7FF", "#5CCDB8", "#FF7D95", "#FFBE5C", "#96CF62", "#FF8F5E", "#B794FF", "#63C1F0", "#F07FB4", "#D3C055" };

        public static Color ForCategory(string cat)
        {
            if (cat == Library.ReplayCategory) return ThemeManager.C("Accent2Color");
            if (string.IsNullOrEmpty(cat)) return ThemeManager.C("AccentColor");
            if (App.Library?.CategoryColors.TryGetValue(cat, out var own) == true)
                try { return (Color)ColorConverter.ConvertFromString(own); } catch { }
            return DefaultFor(cat);
        }

        /// <summary>Цвет категории, если свой не выбран: постоянный для названия.</summary>
        public static Color DefaultFor(string cat)
        {
            int h = 0;
            foreach (char c in cat) h = unchecked(h * 31 + c);
            return (Color)ColorConverter.ConvertFromString(Hex[Math.Abs(h % Hex.Length)]);
        }

        /// <summary>Свой цвет звука, если задан, иначе цвет категории.</summary>
        public static Color ForSound(Sound s)
        {
            if (s.Color.Length > 0)
                try { return (Color)ColorConverter.ConvertFromString(s.Color); } catch { }
            return ForCategory(s.Category);
        }

        public static SolidColorBrush Brush(string cat) => Brush(ForCategory(cat));

        public static SolidColorBrush Brush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        /// <summary>
        /// Цвет пэда: оттенок звука при яркости, подобранной под тему. Простое смешивание с фоном давало грязно-серые тона.
        /// lit — «зажжённая» часть играющего пэда.
        /// </summary>
        public static Color Pad(Color c, bool lit)
        {
            var alt = ColorButton.ToHsv(ThemeManager.C("PanelAltColor"));
            var (h, s, _) = ColorButton.ToHsv(c);
            return alt.v < 0.6
                ? ColorButton.FromHsv(h, Math.Min(0.72, s * (lit ? 0.95 : 0.8)), Math.Min(0.75, alt.v + (lit ? 0.33 : 0.11)))
                : ColorButton.FromHsv(h, Math.Min(0.65, s) * (lit ? 0.7 : 0.28), lit ? 0.93 : 0.96);
        }

        public static Color Mix(Color a, Color b, double t) => Color.FromRgb(
            (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    public sealed class TileVM : Observable
    {
        public Sound Sound { get; }
        public TileVM(Sound s) { Sound = s; }

        public string Id => Sound.Id;
        public string Name => Sound.Name;
        public SolidColorBrush Accent => Palette.Brush(Palette.ForSound(Sound));
        /// <summary>Фон пэда: цвет звука, приглушённый под тему.</summary>
        public SolidColorBrush PadBrush => Palette.Brush(Palette.Pad(Palette.ForSound(Sound), lit: false));
        /// <summary>Нижняя грань пэда: тот же цвет, темнее.</summary>
        public SolidColorBrush LipBrush => Palette.Brush(Palette.Mix(Palette.Pad(Palette.ForSound(Sound), lit: false), Colors.Black, 0.42));
        /// <summary>«Зажжённая» часть играющего пэда.</summary>
        public Color LitColor => Palette.Pad(Palette.ForSound(Sound), lit: true);
        /// <summary>Цвет значка на пэде: чуть ближе к тексту, чтобы читался и на светлых темах.</summary>
        public SolidColorBrush Ink => Palette.Brush(Palette.Mix(Palette.ForSound(Sound), ThemeManager.C("TextColor"), 0.35));
        public ImageSource? Cover => CoverHelper.Load(Sound.CoverPath, 360);
        public bool HasCover => Cover != null;
        public string HotkeyText => Hotkey.Pretty(Sound.Hotkey);
        public bool HasHotkey => HotkeyText.Length > 0;
        public bool Favorite => Sound.Favorite;
        public bool Loop => Sound.Loop;
        public bool Missing => !System.IO.File.Exists(Sound.FullPath);
        public string CategoryText
        {
            get
            {
                string cat = string.IsNullOrEmpty(Sound.Category) ? "Без категории" : Sound.Category;
                if (Sound.Credit.Length == 0) return cat;
                int i = Sound.Credit.IndexOf(" · http", StringComparison.Ordinal);
                return cat + "\nИсточник: " + (i > 0 ? Sound.Credit[..i] : Sound.Credit);
            }
        }

        public string DurationText
        {
            get
            {
                var t = TimeSpan.FromSeconds(Sound.Duration);
                return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
            }
        }

        double _progress;
        public double Progress { get => _progress; set => Set(ref _progress, value); }

        bool _playing;
        public bool IsPlaying { get => _playing; set => Set(ref _playing, value); }

        public string CategoryName => string.IsNullOrEmpty(Sound.Category) ? "—" : Sound.Category;

        // пэд зажат мышью; пэд «в руке» (на его месте остаётся пустой слот)
        bool _pressed, _dragged;
        public bool IsPressed { get => _pressed; set => Set(ref _pressed, value); }
        public bool IsDragged { get => _dragged; set => Set(ref _dragged, value); }

        public void Refresh()
        {
            Raise(nameof(Name)); Raise(nameof(CategoryName)); Raise(nameof(LipBrush)); Raise(nameof(Accent)); Raise(nameof(PadBrush)); Raise(nameof(LitColor)); Raise(nameof(Ink)); Raise(nameof(HotkeyText));
            Raise(nameof(HasHotkey)); Raise(nameof(Favorite)); Raise(nameof(Loop)); Raise(nameof(DurationText));
            Raise(nameof(CategoryText)); Raise(nameof(Missing)); Raise(nameof(Cover)); Raise(nameof(HasCover));
        }
    }

    /// <summary>Значок категории: векторный (его имя после «ico:»), эмодзи или точка — всё в цвете категории.</summary>
    public readonly record struct CategoryLook(string Kind, string Emoji, SolidColorBrush Brush)
    {
        public const string Prefix = "ico:";

        public static CategoryLook Of(string cat) =>
            Of(App.Library.CategoryIcons.TryGetValue(cat, out var ic) ? ic : "", Palette.ForCategory(cat));

        public static CategoryLook Of(string icon, Color color)
        {
            var brush = Palette.Brush(color);
            if (icon.StartsWith(Prefix) && Icon.Has(icon[Prefix.Length..])) return new(icon[Prefix.Length..], "", brush);
            bool img = Library.IconImage(icon).Length > 0;
            return icon.Length == 0 || icon.StartsWith(Prefix) ? new("dot-fill", "", brush) : new("", img ? "" : icon, brush);
        }
    }

    public sealed class CategoryItem
    {
        public const string All = "\u0001all";

        public string Key { get; init; } = "";
        public string Title { get; init; } = "";
        public string Icon { get; init; } = "";          // эмодзи, если его выбрал пользователь
        public string IconKind { get; init; } = "";      // векторный значок
        public int Count { get; init; }
        public Brush IconBrush { get; init; } = Brushes.White;
        public ImageSource? IconImage { get; init; }
        public bool HasImage => IconImage != null;
        public bool LooksLike(CategoryItem o) =>
            Key == o.Key && Title == o.Title && Icon == o.Icon && IconKind == o.IconKind && Count == o.Count && ReferenceEquals(IconImage, o.IconImage)
            && (IconBrush as SolidColorBrush)?.Color == (o.IconBrush as SolidColorBrush)?.Color;
        public bool IsUser => Key != All && Key != Library.ReplayCategory;
    }
}
