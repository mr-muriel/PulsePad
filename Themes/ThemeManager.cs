using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using DazzlePad.Core;

namespace DazzlePad
{
    public sealed record ThemeInfo(string Id, string Name, string Bg, string Panel, string PanelAlt, string Text, string Muted, string Accent, string Accent2, bool IsCustom = false);

    /// <summary>Темы оформления: встроенные (таблица BuiltIn) и свои (data\themes); полную палитру из них строит PaletteBuilder. Меняются на лету.</summary>
    public static class ThemeManager
    {
        public static readonly ThemeInfo[] BuiltIn =
        {
            // «Дека»: по мотивам звукового приложения Bop из коллекции Open UI — ночная сине-серая дека, небо и коралл
            new("deck", "Дека", "#18212A", "#222D3A", "#313E52", "#EDF2F8", "#9FADC1", "#6CC6E8", "#F5849B"),
            new("neon", "Пульс", "#1D2127", "#252A31", "#2F353E", "#EDF0F3", "#99A3AF", "#8AB4FF", "#6FD6C0"),
            new("cyber", "Киберпанк", "#1B1720", "#241F2B", "#2F2938", "#F1ECF7", "#A79DB4", "#FF5C8A", "#F5DE4B"),
            new("aurora", "Аврора", "#16211F", "#1D2B28", "#273834", "#E9F2F0", "#95A9A3", "#4FD1A1", "#7CC7F2"),
            new("sunset", "Закат", "#241A1B", "#2E2223", "#3B2D2E", "#F7ECE9", "#B5A09C", "#FF9466", "#F2C14E"),
            new("crimson", "Багровая", "#211819", "#2B1F21", "#38292B", "#F6EBEB", "#B39EA0", "#F0566E", "#F0A868"),
            new("ocean", "Океан", "#14202E", "#1B2A3B", "#25374B", "#E8EFF7", "#92A5BA", "#4FB0FF", "#58D5C9"),
            new("graphite", "Графит", "#1E1E20", "#28282B", "#343438", "#EFEFF0", "#A0A0A6", "#EDEDEF", "#B4B4BC"),
            new("light", "Светлая", "#DDE2EA", "#FFFFFF", "#EEF1F6", "#1B2230", "#5A6677", "#2F62D9", "#0B7F70"),
            new("sakura", "Сакура", "#231A21", "#2E222B", "#3B2D38", "#F8ECF3", "#B59FAE", "#F58BB8", "#B9A2F5"),
            new("mint", "Мята", "#1A2422", "#222F2C", "#2D3D39", "#EAF4F1", "#98ABA5", "#8EE3C8", "#D3E27A"),
            new("amber", "Янтарь", "#211C14", "#2B251B", "#393125", "#F6EFE2", "#B0A48F", "#F5B841", "#F08A6B"),
            new("midnight", "Полночь", "#171833", "#1F2142", "#2A2C54", "#EAEAFB", "#9C9DC4", "#9A92FF", "#F28AC0"),
            new("forest", "Лес", "#1A2018", "#232B20", "#2F392B", "#EEF2EA", "#9FAB98", "#A6CF5A", "#E6C452"),
            new("vampire", "Вампир", "#1F1C29", "#292536", "#353045", "#F1EFF8", "#A69FB9", "#C0A2FF", "#7FE0A0"),
            new("ice", "Лёд", "#D3E0E9", "#FFFFFF", "#EAF1F6", "#15232E", "#506473", "#0B72B5", "#0A7D70"),
        };

        static List<CustomTheme> _custom = new();
        public static IReadOnlyList<CustomTheme> Custom => _custom;

        public static IEnumerable<ThemeInfo> All =>
            BuiltIn.Concat(_custom.Select(c => new ThemeInfo(c.Id, c.Name, c.Bg, c.Panel, c.PanelAlt, c.Text, c.Muted, c.Accent, c.Accent2, true)));

        public static string Current { get; private set; } = "deck";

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
            SetPalette(Build(Plain(info)));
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
            if (Current == id) Apply("deck");
        }

        /// <summary>Своя тема, созданная на основе существующей (встроенной или своей).</summary>
        public static CustomTheme FromExisting(string id)
        {
            var c = _custom.FirstOrDefault(x => x.Id == id);
            if (c != null) return c.Clone();
            var b = BuiltIn.FirstOrDefault(t => t.Id == id) ?? BuiltIn[0];
            var t = Plain(b);
            t.Name = b.Name + " (моя)";
            return t;
        }

        static CustomTheme Plain(ThemeInfo b) => new()
        {
            Name = b.Name, Bg = b.Bg, Panel = b.Panel, PanelAlt = b.PanelAlt, Text = b.Text, Muted = b.Muted, Accent = b.Accent, Accent2 = b.Accent2,
        };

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
