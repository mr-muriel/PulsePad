using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DazzlePad.Core
{
    /// <summary>Своя тема: 7 основных цветов, остальное выводится автоматически.</summary>
    public sealed class CustomTheme
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "Моя тема";
        public string Bg { get; set; } = "#0A0C11";
        public string Panel { get; set; } = "#11141C";
        public string PanelAlt { get; set; } = "#171B26";
        public string Text { get; set; } = "#E8EAF2";
        public string Muted { get; set; } = "#8A90A6";
        public string Accent { get; set; } = "#8B5CF6";
        public string Accent2 { get; set; } = "#22D3EE";

        public CustomTheme Clone() => (CustomTheme)MemberwiseClone();

        // ---------------- хранение в data\themes\*.json
        public static string Folder => Path.Combine(Paths.Data, "themes");

        public static List<CustomTheme> LoadAll()
        {
            var res = new List<CustomTheme>();
            try
            {
                if (!Directory.Exists(Folder)) return res;
                foreach (var f in Directory.EnumerateFiles(Folder, "*.json").OrderBy(f => File.GetCreationTime(f)))
                {
                    try
                    {
                        var t = JsonSerializer.Deserialize<CustomTheme>(File.ReadAllText(f), AppSettings.Json);
                        if (t != null && t.Id.Length > 0) res.Add(t.Sanitized());
                    }
                    catch { }
                }
            }
            catch { }
            return res;
        }

        public void Save()
        {
            Directory.CreateDirectory(Folder);
            if (Id.Length == 0) Id = "custom-" + Guid.NewGuid().ToString("N")[..8];
            File.WriteAllText(Path.Combine(Folder, Id + ".json"), JsonSerializer.Serialize(Sanitized(), AppSettings.Json));
        }

        public void Delete()
        {
            try { File.Delete(Path.Combine(Folder, Id + ".json")); } catch { }
        }

        public CustomTheme Sanitized()
        {
            var c = Clone();
            c.Bg = PaletteBuilder.Norm(Bg, "#0A0C11");
            c.Panel = PaletteBuilder.Norm(Panel, "#11141C");
            c.PanelAlt = PaletteBuilder.Norm(PanelAlt, "#171B26");
            c.Text = PaletteBuilder.Norm(Text, "#E8EAF2");
            c.Muted = PaletteBuilder.Norm(Muted, "#8A90A6");
            c.Accent = PaletteBuilder.Norm(Accent, "#8B5CF6");
            c.Accent2 = PaletteBuilder.Norm(Accent2, "#22D3EE");
            c.Name = string.IsNullOrWhiteSpace(Name) ? "Моя тема" : Name.Trim();
            return c;
        }
    }

    /// <summary>
    /// Генератор палитры (тот же набор ключей, что у встроенных тем в Themes/Palettes).
    /// Выдаёт XAML ResourceDictionary строкой — её загружает ThemeManager.
    /// </summary>
    public static class PaletteBuilder
    {
        // ---------------- цвета
        public static (int r, int g, int b) Rgb(string hex)
        {
            hex = hex.Trim().TrimStart('#');
            if (hex.Length == 8) hex = hex.Substring(2);
            if (hex.Length == 3) hex = string.Concat(hex.Select(c => $"{c}{c}"));
            return (int.Parse(hex[..2], NumberStyles.HexNumber), int.Parse(hex.Substring(2, 2), NumberStyles.HexNumber), int.Parse(hex.Substring(4, 2), NumberStyles.HexNumber));
        }

        public static string Hex((double r, double g, double b) c, int? alpha = null)
        {
            static int Cl(double v) => (int)Math.Max(0, Math.Min(255, Math.Round(v, MidpointRounding.ToEven)));
            string s = $"{Cl(c.r):X2}{Cl(c.g):X2}{Cl(c.b):X2}";
            return alpha.HasValue ? $"#{alpha.Value:X2}{s}" : $"#{s}";
        }

        public static string Norm(string? hex, string fallback)
        {
            try
            {
                var c = Rgb(hex ?? "");
                return Hex((c.r, c.g, c.b));
            }
            catch { return fallback; }
        }

        public static string Mix(string a, string b, double t)
        {
            var x = Rgb(a);
            var y = Rgb(b);
            return Hex((x.r + (y.r - x.r) * t, x.g + (y.g - x.g) * t, x.b + (y.b - x.b) * t));
        }

        public static string Alpha(string c, int a)
        {
            var x = Rgb(c);
            return Hex((x.r, x.g, x.b), a);
        }

        /// <summary>Относительная яркость 0..1.</summary>
        public static double Luminance(string hex)
        {
            var (r, g, b) = Rgb(hex);
            static double L(int v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            return 0.2126 * L(r) + 0.7152 * L(g) + 0.0722 * L(b);
        }

        // ---------------- своя тема → полная палитра
        public static string BuildXaml(CustomTheme t)
        {
            t = t.Sanitized();
            bool dark = Luminance(t.Bg) < 0.35;
            string hover = Mix(t.PanelAlt, t.Text, dark ? 0.06 : 0.05);
            string line = Mix(t.PanelAlt, t.Text, dark ? 0.11 : 0.09);
            string danger = dark ? "#FF4D6D" : "#E11D48";
            string warn = dark ? "#FFB547" : "#D97706";
            double accLum = (Luminance(t.Accent) + Luminance(t.Accent2)) / 2;
            string on = accLum > 0.55 ? "#111113" : "#FFFFFF";
            return BuildXaml(t.Name, dark, t.Bg, t.Panel, t.PanelAlt, hover, line, t.Text, t.Muted, t.Accent, t.Accent2, danger, warn, on);
        }

        /// <summary>Полная палитра. Логика совпадает с генератором встроенных тем.</summary>
        public static string BuildXaml(string name, bool dark, string bg, string pn, string alt, string hov, string line,
                                       string text, string muted, string acc, string acc2, string dan, string warn, string on)
        {
            bg = Norm(bg, "#000000"); pn = Norm(pn, "#000000"); alt = Norm(alt, "#000000"); hov = Norm(hov, "#000000");
            line = Norm(line, "#000000"); text = Norm(text, "#FFFFFF"); muted = Norm(muted, "#888888"); acc = Norm(acc, "#8B5CF6");
            acc2 = Norm(acc2, "#22D3EE"); dan = Norm(dan, "#FF4D6D"); warn = Norm(warn, "#FFB547"); on = Norm(on, "#FFFFFF");

            string ov = dark ? "#16FFFFFF" : "#0C000000";
            string ovs = dark ? "#28FFFFFF" : "#18000000";
            string soft = dark ? "#14FFFFFF" : "#0E000000";
            string th = dark ? "#2EFFFFFF" : "#30000000";
            string thh = dark ? "#55FFFFFF" : "#55000000";
            string track = dark ? Mix(line, text, 0.03) : Mix(line, text, 0.06);
            string wave = dark ? Mix(bg, pn, 0.5) : alt;
            string bannerText = dark ? Mix(warn, "#FFFFFF", 0.45) : Mix(warn, "#000000", 0.35);
            string dangerText = dark ? Mix(dan, "#FFFFFF", 0.4) : dan;
            string glowOp = dark ? "0.55" : "0.35";
            string fav = dark ? "#FFC857" : "#E0A100";
            string esc = System.Security.SecurityElement.Escape(name) ?? "";

            var x = new System.Text.StringBuilder();
            x.Append("<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">\n");
            x.Append($"<!-- Тема «{esc}» -->\n");
            void C(string k, string v) => x.Append($"<Color x:Key=\"{k}\">{v}</Color>\n");
            void B(string k, string v) => x.Append($"<SolidColorBrush x:Key=\"{k}\" Color=\"{v}\"/>\n");
            C("BgColor", bg); C("PanelColor", pn); C("PanelAltColor", alt); C("HoverColor", hov); C("LineColor", line);
            C("TextColor", text); C("MutedColor", muted); C("AccentColor", acc); C("Accent2Color", acc2); C("DangerColor", dan);
            C("WarnColor", warn); C("OnAccentColor", on); C("TrackColor", track); C("WaveBgColor", wave);
            B("BgBrush", bg); B("PanelBrush", pn); B("PanelAltBrush", alt); B("HoverBrush", hov); B("LineBrush", line);
            B("TextBrush", text); B("MutedBrush", muted); B("AccentBrush", acc); B("Accent2Brush", acc2); B("DangerBrush", dan);
            B("WarnBrush", warn); B("OnAccentBrush", on); B("FavBrush", fav);
            B("OverlayBrush", ov); B("OverlayStrongBrush", ovs); B("SoftBrush", soft); B("TrackBrush", track); B("KnobBrush", muted);
            B("ThumbBrush", th); B("ThumbHoverBrush", thh); B("SelectedItemBrush", Alpha(acc, 0x22)); B("DialogBorderBrush", Alpha(acc, 0x66));
            B("CardTintBorderBrush", Alpha(acc, 0x40)); B("ToastBrush", Alpha(alt, 0xF2)); B("ScrimBrush", Alpha(bg, 0xD9)); B("WaveBgBrush", wave);
            B("BannerBgBrush", Alpha(warn, 0x1C)); B("BannerBorderBrush", Alpha(warn, 0x60)); B("BannerTextBrush", bannerText);
            B("DangerSoftBrush", Alpha(dan, 0x2A)); B("DangerSoftBorderBrush", Alpha(dan, 0x60)); B("DangerTextBrush", dangerText);
            x.Append($"<LinearGradientBrush x:Key=\"AccentGradient\" StartPoint=\"0,0\" EndPoint=\"1,1\"><GradientStop Color=\"{acc}\" Offset=\"0\"/><GradientStop Color=\"{acc2}\" Offset=\"1\"/></LinearGradientBrush>\n");
            x.Append($"<LinearGradientBrush x:Key=\"AccentGradientH\" StartPoint=\"0,0.5\" EndPoint=\"1,0.5\"><GradientStop Color=\"{acc}\" Offset=\"0\"/><GradientStop Color=\"{acc2}\" Offset=\"1\"/></LinearGradientBrush>\n");
            x.Append($"<LinearGradientBrush x:Key=\"CardTintBrush\" StartPoint=\"0,0\" EndPoint=\"1,1\"><GradientStop Color=\"{Alpha(acc, 0x26)}\" Offset=\"0\"/><GradientStop Color=\"{Alpha(acc2, 0x0C)}\" Offset=\"1\"/></LinearGradientBrush>\n");
            x.Append($"<DropShadowEffect x:Key=\"GlowEffect\" Color=\"{acc}\" BlurRadius=\"18\" ShadowDepth=\"0\" Opacity=\"{glowOp}\"/>\n");
            x.Append($"<DropShadowEffect x:Key=\"TileGlowEffect\" Color=\"{acc}\" BlurRadius=\"18\" ShadowDepth=\"0\" Opacity=\"0.9\"/>\n");
            x.Append("</ResourceDictionary>");
            return x.ToString();
        }
    }
}
