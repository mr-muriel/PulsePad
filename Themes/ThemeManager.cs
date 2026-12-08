using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using DazzlePad.Core;

namespace DazzlePad
{
    public sealed record ThemeInfo(string Id, string Name, string Bg, string Panel, string PanelAlt, string Accent, string Accent2, string Text, bool IsCustom = false);

    /// <summary>Темы оформления: встроенные (Themes/Palettes) и свои (data\themes). Меняются на лету.</summary>
    public static class ThemeManager
    {
        public static readonly ThemeInfo[] BuiltIn =
        {
            new("neon", "Неон", "#0A0C11", "#11141C", "#171B26", "#8B5CF6", "#22D3EE", "#E8EAF2"),
            new("cyber", "Киберпанк", "#0B0A12", "#13111D", "#1B1828", "#FF2A6D", "#FCEE0A", "#F3EFFF"),
            new("aurora", "Аврора", "#07110F", "#0C1A17", "#112320", "#10B981", "#22D3EE", "#E6F4F1"),
            new("sunset", "Закат", "#120A0C", "#1A1013", "#23161A", "#FF7A45", "#FF3D7F", "#F8ECEA"),
            new("crimson", "Багровая", "#0A0808", "#141010", "#1C1616", "#E11D48", "#FB923C", "#F5EAEA"),
            new("ocean", "Океан", "#070B14", "#0D1322", "#131B2E", "#3B82F6", "#06B6D4", "#E6ECF8"),
            new("graphite", "Графит", "#0C0C0D", "#151517", "#1C1C1F", "#F4F4F5", "#A1A1AA", "#EDEDEF"),
            new("light", "Светлая", "#F3F4F8", "#FFFFFF", "#F7F8FB", "#7C3AED", "#0EA5E9", "#1A1D29"),
            new("sakura", "Сакура", "#120B10", "#1B1118", "#24161F", "#F472B6", "#C084FC", "#F8EAF1"),
            new("mint", "Мята", "#08100E", "#0E1916", "#13211D", "#2DD4BF", "#A3E635", "#E6F5EF"),
            new("amber", "Янтарь", "#0F0C07", "#17130C", "#1F1910", "#F59E0B", "#FB7185", "#F7F0E4"),
            new("midnight", "Полночь", "#07071A", "#0E0E26", "#141432", "#6366F1", "#EC4899", "#E9E8FF"),
            new("forest", "Лес", "#0A0F08", "#11180E", "#172014", "#84CC16", "#FACC15", "#EEF3E8"),
            new("vampire", "Вампир", "#14121B", "#1C1A26", "#242132", "#BD93F9", "#50FA7B", "#F2F0FA"),
            new("ice", "Лёд", "#EEF4F8", "#FFFFFF", "#F5F9FC", "#0284C7", "#14B8A6", "#14212B"),
        };

        static List<CustomTheme> _custom = new();
        public static IReadOnlyList<CustomTheme> Custom => _custom;

        public static IEnumerable<ThemeInfo> All =>
            BuiltIn.Concat(_custom.Select(c => new ThemeInfo(c.Id, c.Name, c.Bg, c.Panel, c.PanelAlt, c.Accent, c.Accent2, c.Text, true)));

        public static string Current { get; private set; } = "neon";

        /// <summary>Срабатывает после смены темы (для элементов, которые рисуют себя сами).</summary>
        public static event Action? Changed;

        public static void LoadCustom() => _custom = CustomTheme.LoadAll();

        public static void Apply(string? id)
        {
            var custom = _custom.FirstOrDefault(c => c.Id == id);
            if (custom != null)
            {
                if (SetPalette(Build(custom))) Current = custom.Id;
                return;
            }
            var info = BuiltIn.FirstOrDefault(t => t.Id == id) ?? BuiltIn[0];
            SetPalette(new ResourceDictionary { Source = new Uri($"pack://application:,,,/Themes/Palettes/{info.Id}.xaml", UriKind.Absolute) });
            Current = info.Id;
        }

        /// <summary>Живое превью темы из редактора (без сохранения и без смены Current).</summary>
        public static void Preview(CustomTheme t) => SetPalette(Build(t));

        public static void SaveCustom(CustomTheme t)
        {
            t.Save();
            LoadCustom();
            DazzlePad.Core.SharedSettings.Publish(App.Settings);   // свои темы — тоже на другой компьютер
        }

        public static void DeleteCustom(string id)
        {
            _custom.FirstOrDefault(c => c.Id == id)?.Delete();
            LoadCustom();
            DazzlePad.Core.SharedSettings.Publish(App.Settings);
            if (Current == id) Apply("neon");
        }

        /// <summary>Своя тема, созданная на основе существующей (встроенной или своей).</summary>
        public static CustomTheme FromExisting(string id)
        {
            var c = _custom.FirstOrDefault(x => x.Id == id);
            if (c != null) return c.Clone();
            var b = BuiltIn.FirstOrDefault(t => t.Id == id) ?? BuiltIn[0];
            string muted = Application.Current?.TryFindResource("MutedColor") is Color mc && Current == b.Id
                ? $"#{mc.R:X2}{mc.G:X2}{mc.B:X2}"
                : PaletteBuilder.Mix(b.Text, b.Bg, 0.45);
            return new CustomTheme
            {
                Name = b.Name + " (моя)",
                Bg = b.Bg, Panel = b.Panel, PanelAlt = b.PanelAlt, Text = b.Text, Muted = muted, Accent = b.Accent, Accent2 = b.Accent2,
            };
        }

        static ResourceDictionary Build(CustomTheme t) => (ResourceDictionary)XamlReader.Parse(PaletteBuilder.BuildXaml(t));

        static bool SetPalette(ResourceDictionary pal)
        {
            try
            {
                var dicts = Application.Current.Resources.MergedDictionaries;
                if (dicts.Count > 0) dicts[0] = pal;
                else dicts.Insert(0, pal);
                Changed?.Invoke();
                return true;
            }
            catch { return false; }
        }

        public static Color C(string key) =>
            Application.Current?.TryFindResource(key) is Color c ? c : Colors.Magenta;

        public static SolidColorBrush B(string key, byte alpha = 255)
        {
            var c = C(key);
            var b = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
            b.Freeze();
            return b;
        }

        public static Color Parse(string hex)
        {
            try { return (Color)ColorConverter.ConvertFromString(hex); }
            catch { return Colors.Magenta; }
        }
    }
}
