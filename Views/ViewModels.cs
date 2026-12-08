using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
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
            { "#8B5CF6", "#22D3EE", "#FF4D8D", "#FFB547", "#3DDC97", "#FF6B4A", "#B06BFF", "#4AD6FF", "#F472B6", "#A3E635" };

        public static Color ForCategory(string cat)
        {
            if (cat == Library.ReplayCategory) return ThemeManager.C("Accent2Color");
            if (string.IsNullOrEmpty(cat)) return ThemeManager.C("AccentColor");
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

        public static RadialGradientBrush Glow(string cat) => Glow(ForCategory(cat));

        public static RadialGradientBrush Glow(Color c)
        {
            var b = new RadialGradientBrush(Color.FromArgb(0x55, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B))
            {
                Center = new Point(0, 0),
                GradientOrigin = new Point(0, 0),
                RadiusX = 0.9,
                RadiusY = 1.2,
            };
            b.Freeze();
            return b;
        }
    }

    public sealed class TileVM : Observable
    {
        public Sound Sound { get; }
        public TileVM(Sound s) { Sound = s; }

        public string Id => Sound.Id;
        public string Name => Sound.Name;
        public SolidColorBrush Accent => Palette.Brush(Palette.ForSound(Sound));
        public RadialGradientBrush Glow => Palette.Glow(Palette.ForSound(Sound));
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

        // метки «вставить сюда» при перетаскивании (до или после этого звука)
        bool _dropBefore, _dropAfter;
        public bool DropBefore { get => _dropBefore; set => Set(ref _dropBefore, value); }
        public bool DropAfter { get => _dropAfter; set => Set(ref _dropAfter, value); }

        public void Refresh()
        {
            Raise(nameof(Name)); Raise(nameof(Accent)); Raise(nameof(Glow)); Raise(nameof(HotkeyText));
            Raise(nameof(HasHotkey)); Raise(nameof(Favorite)); Raise(nameof(Loop)); Raise(nameof(DurationText));
            Raise(nameof(CategoryText)); Raise(nameof(Missing)); Raise(nameof(Cover)); Raise(nameof(HasCover));
        }
    }

    public sealed class CategoryItem
    {
        public const string All = "\u0001all";

        public string Key { get; init; } = "";
        public string Title { get; init; } = "";
        public string Icon { get; init; } = "";
        public int Count { get; init; }
        public Brush IconBrush { get; init; } = Brushes.White;
        public ImageSource? IconImage { get; init; }
        public bool HasImage => IconImage != null;
        public bool HasGlyph => IconImage == null;
        public bool IsUser => Key != All && Key != Library.ReplayCategory;
    }
}
