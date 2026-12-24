using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DazzlePad.Core
{
    /// <summary>
    /// Общие настройки в папке синхронизации (settings-shared.json): тема и свои темы, горячие клавиши, откат,
    /// плеер, вид библиотеки и т. п. Устройства (микрофон, наушники, кабель, режим вывода, задержка, громкости)
    /// у каждого компьютера свои — их здесь нет. Побеждает более поздняя правка.
    /// </summary>
    public static class SharedSettings
    {
        public static readonly string[] Keys =
        {
            nameof(AppSettings.Theme), nameof(AppSettings.Retrigger), nameof(AppSettings.MuteMicWhilePlaying),
            nameof(AppSettings.ReplayEnabled), nameof(AppSettings.ReplayBufferSec), nameof(AppSettings.ReplayMic), nameof(AppSettings.ReplaySystem),
            nameof(AppSettings.ReplayApps), nameof(AppSettings.ReplayAppsOff), nameof(AppSettings.ReplayAutoApps), nameof(AppSettings.ReplayAutoIgnore), nameof(AppSettings.HookApps), nameof(AppSettings.HookAppsOff), nameof(AppSettings.ReplayOwnSounds), nameof(AppSettings.HookGameDelaySec), nameof(AppSettings.ReplayNormalize),
            nameof(AppSettings.QuickReplaySec), nameof(AppSettings.MaxReplays),
            nameof(AppSettings.CatalogTab), nameof(AppSettings.CatalogTarget), nameof(AppSettings.CatalogRegion),
            nameof(AppSettings.HkStopAll), nameof(AppSettings.HkReplayDialog), nameof(AppSettings.HkReplayQuick), nameof(AppSettings.HkReplayQuickPlay),
            nameof(AppSettings.HkToggleMic), nameof(AppSettings.HkPlayerToggle), nameof(AppSettings.HkPlayerNext), nameof(AppSettings.HkPlayerPrev),
            nameof(AppSettings.HkShareLast), nameof(AppSettings.HkOverlay), nameof(AppSettings.HkGallery), nameof(AppSettings.HkRadial),
            nameof(AppSettings.OverlayToasts), nameof(AppSettings.OverlayCorner), nameof(AppSettings.IndicatorMode), nameof(AppSettings.IndicatorCorner),
            nameof(AppSettings.PlayerRepeat), nameof(AppSettings.PlayerShuffle), nameof(AppSettings.PlayerAuto),
            nameof(AppSettings.ViewMode), nameof(AppSettings.SideStdExpanded), nameof(AppSettings.SideUserExpanded),
            nameof(AppSettings.CloseToTray),
        };

        public sealed class File
        {
            public DateTime Modified { get; set; }
            public string Computer { get; set; } = "";
            public Dictionary<string, JsonElement> Values { get; set; } = new();
            public List<CustomTheme> Themes { get; set; } = new();
        }

        public static string FilePath => Path.Combine(Paths.Lib, "settings-shared.json");
        static readonly object Lock = new();
        static string _lastContent = "";
        [ThreadStatic] static bool _applying;

        static bool Enabled(AppSettings s) => Paths.Synced && s.SyncSettings;

        static string Content(Dictionary<string, JsonElement> values, List<CustomTheme> themes) =>
            JsonSerializer.Serialize(values.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(kv => kv.Key, kv => kv.Value), AppSettings.Json)
            + JsonSerializer.Serialize(themes.OrderBy(t => t.Id, StringComparer.Ordinal).Select(t => t.Sanitized()), AppSettings.Json);

        static Dictionary<string, JsonElement> Collect(AppSettings s)
        {
            var d = new Dictionary<string, JsonElement>();
            foreach (var k in Keys)
            {
                var p = typeof(AppSettings).GetProperty(k);
                if (p == null) continue;
                d[k] = JsonSerializer.SerializeToElement(p.GetValue(s), p.PropertyType, AppSettings.Json);
            }
            return d;
        }

        static File? Read()
        {
            try
            {
                if (!System.IO.File.Exists(FilePath)) return null;
                return JsonSerializer.Deserialize<File>(System.IO.File.ReadAllText(FilePath), AppSettings.Json);
            }
            catch { return null; }
        }

        /// <summary>Записать свои настройки в общий файл, если они изменились (вызывается при каждом сохранении настроек).</summary>
        public static void Publish(AppSettings s)
        {
            if (_applying || !Enabled(s)) return;
            lock (Lock)
            {
                try
                {
                    var values = Collect(s);
                    var themes = CustomTheme.LoadAll();
                    string content = Content(values, themes);
                    if (content == _lastContent) return;
                    var cur = Read();
                    if (cur != null && Content(cur.Values, cur.Themes ?? new()) == content) { _lastContent = content; return; }
                    // в облаке более свежая версия с другого компьютера, которую мы ещё не взяли — не затираем её
                    if (cur != null && cur.Modified > s.SharedStamp && cur.Computer != Environment.MachineName) return;
                    var f = new File { Modified = DateTime.UtcNow, Computer = Environment.MachineName, Values = values, Themes = themes };
                    string tmp = FilePath + ".tmp";
                    System.IO.File.WriteAllText(tmp, JsonSerializer.Serialize(f, AppSettings.Json));
                    System.IO.File.Move(tmp, FilePath, overwrite: true);
                    _lastContent = content;
                    s.SharedStamp = f.Modified;
                    s.SaveLocalOnly();
                }
                catch { }
            }
        }

        /// <summary>
        /// Взять настройки из общего файла, если там правка новее нашей. Возвращает имена изменившихся настроек
        /// (пусто — ничего не поменялось); themesChanged — пришли новые/изменённые свои темы.
        /// </summary>
        public static List<string> Pull(AppSettings s, out bool themesChanged)
        {
            themesChanged = false;
            var changed = new List<string>();
            if (!Enabled(s)) return changed;
            lock (Lock)
            {
                var f = Read();
                if (f == null || f.Modified <= s.SharedStamp) return changed;
                _applying = true;
                try
                {
                    foreach (var (k, v) in f.Values)
                    {
                        if (!Keys.Contains(k)) continue;
                        var p = typeof(AppSettings).GetProperty(k);
                        if (p == null || !p.CanWrite) continue;
                        try
                        {
                            var val = v.Deserialize(p.PropertyType, AppSettings.Json);
                            var old = JsonSerializer.Serialize(p.GetValue(s), p.PropertyType, AppSettings.Json);
                            if (old == JsonSerializer.Serialize(val, p.PropertyType, AppSettings.Json)) continue;
                            p.SetValue(s, val);
                            changed.Add(k);
                        }
                        catch { }
                    }
                    var local = CustomTheme.LoadAll().ToDictionary(t => t.Id);
                    foreach (var t in f.Themes ?? new())
                    {
                        if (string.IsNullOrEmpty(t.Id)) continue;
                        if (local.TryGetValue(t.Id, out var have) &&
                            JsonSerializer.Serialize(have.Sanitized(), AppSettings.Json) == JsonSerializer.Serialize(t.Sanitized(), AppSettings.Json)) continue;
                        try { t.Sanitized().Save(); themesChanged = true; } catch { }
                    }
                    s.SharedStamp = f.Modified;
                    s.Clamp();
                    s.SaveLocalOnly();
                    _lastContent = Content(Collect(s), CustomTheme.LoadAll());
                }
                finally { _applying = false; }
            }
            return changed;
        }
    }
}
