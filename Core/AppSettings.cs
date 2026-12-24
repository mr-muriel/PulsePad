using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace DazzlePad.Core
{
    public sealed class AppSettings
    {
        // ---- устройства (имена устройств WinMM; пусто = по умолчанию / автопоиск кабеля)
        public string MicDevice { get; set; } = "";
        public string CableDevice { get; set; } = "";
        public string MonitorDevice { get; set; } = "";
        public bool MonitorEnabled { get; set; } = true;
        public int LatencyMs { get; set; } = 60;
        public bool CableExclusive { get; set; } = true;
        public string OutputMode { get; set; } = "cable";   // cable — через VB-Cable; mic — прямо в микрофоны (модуль, как у Soundpad)
        public string ApoSlot { get; set; } = "efx";        // куда встраивается модуль: efx | mfx | sfx   // эфир мимо общего микшера: не попадает в демонстрацию экрана Discord

        // ---- микшер
        public bool MicPassthrough { get; set; } = true;
        public bool MicOverride { get; set; }                 // «сразу в микрофон»: кабель = микрофон Windows по умолчанию
        public string MicOverrideSavedId { get; set; } = "";  // прежний микрофон по умолчанию (вернуть при выходе)
        public string MicOverrideSavedName { get; set; } = "";
        public bool MuteMicWhilePlaying { get; set; }         // пока играет звук — мой голос в эфир не идёт
        public string LastVersion { get; set; } = "";         // для однократных действий после обновления
        public float MicGain { get; set; } = 1f;
        public float ToOthersVolume { get; set; } = 0.8f;
        public float MonitorVolume { get; set; } = 0.6f;

        // ---- откат голоса
        public bool ReplayEnabled { get; set; } = true;
        public int ReplayBufferSec { get; set; } = 120;
        // галочки «что попадает в откат»
        public bool ReplayMic { get; set; } = true;                  // мой микрофон
        public bool ReplaySystem { get; set; } = true;               // весь звук ПК
        public List<string> HookApps { get; set; } = new() { "Discord" };   // куда встраиваться в режиме «как Soundpad»
        public List<string> HookAppsOff { get; set; } = new();       // из HookApps: сейчас не играть (галочка «куда идёт звук» снята)
        public bool ReplayOwnSounds { get; set; } = true;            // звуки самого PulsePad попадают в «весь звук ПК»
        public List<string> ReplayApps { get; set; } = new();        // отслеживаемые приложения (имя процесса, напр. "Discord")
        public List<string> ReplayAppsOff { get; set; } = new();     // приложения, с которых галочка снята
        public string SystemDevice { get; set; } = "";               // откуда брать «весь звук ПК»; "" = по умолчанию
        public bool ReplayNormalize { get; set; } = true;
        public int QuickReplaySec { get; set; } = 15;
        public int MaxReplays { get; set; } = 50;          // 0 = без лимита
        public string GallerySort { get; set; } = "new";   // сортировка галереи откатов (как в NVIDIA App)

        // ---- каталог звуков
        public string CatalogTab { get; set; } = "mi";
        public string CatalogTarget { get; set; } = "";
        public string CatalogRegion { get; set; } = "ru";

        // ---- оформление
        public string Theme { get; set; } = "deck";

        // ---- поведение
        public string Retrigger { get; set; } = "restart";  // restart | overlap | toggle
        public bool CloseToTray { get; set; } = true;
        public bool StartMinimized { get; set; }
        public bool TrayHintShown { get; set; }

        // ---- глобальные горячие клавиши
        public string HkStopAll { get; set; } = "Ctrl+Alt+S";
        public string HkReplayDialog { get; set; } = "Ctrl+Alt+R";
        public string HkReplayQuick { get; set; } = "Ctrl+Alt+F10";
        public string HkReplayQuickPlay { get; set; } = "Ctrl+Alt+F9";
        public string HkToggleMic { get; set; } = "Ctrl+Alt+M";
        public string HkPlayerToggle { get; set; } = "";
        public string HkPlayerNext { get; set; } = "";
        public string HkPlayerPrev { get; set; } = "";
        public string HkShareLast { get; set; } = "";
        // плеер треков
        public string PlayerRepeat { get; set; } = "off";     // off | all | one
        public bool PlayerShuffle { get; set; }
        public bool PlayerAuto { get; set; } = true;          // сам включать следующий трек

        // ---- окно
        public double WindowWidth { get; set; } = 1260;
        public bool SideStdExpanded { get; set; } = true;
        public bool SideUserExpanded { get; set; } = true;
        public double WindowHeight { get; set; } = 800;
        public string ViewMode { get; set; } = "tiles";       // "tiles" | "list"
        public string SyncFolder { get; set; } = "";
        public bool SyncSettings { get; set; } = true;
        public bool ReplayAutoApps { get; set; } = true;
        // поверх игры (как в NVIDIA)
        public bool OverlayToasts { get; set; } = true;          // плашка в углу, когда окно PulsePad не на виду
        public string OverlayCorner { get; set; } = "tr";        // tl / tr / bl / br
        public string IndicatorMode { get; set; } = "game";      // game — только поверх полноэкранных окон, always, off
        public string IndicatorCorner { get; set; } = "tl";
        public string HkOverlay { get; set; } = "Alt+X";
        public string HkRadial { get; set; } = "Alt+C";  // круговое меню: держать клавишу, выбрать мышью, отпустить
        public string RadialDeck { get; set; } = "";     // какая категория была открыта в круговом меню
        public string HkGallery { get; set; } = "";      // каждое приложение со звуком — само на свою дорожку отката
        public List<string> ReplayAutoIgnore { get; set; } = new();   // эти не записывать отдельно
        public int HookGameDelaySec { get; set; } = 90;       // через сколько секунд после запуска игры с античитом подключаться       // синхронизировать и настройки (тема, хоткеи, откат, плеер…)
        public DateTime SharedStamp { get; set; }             // какую версию общих настроек уже взяли          // папка библиотеки в облаке (пусто — только этот компьютер)

        public static readonly JsonSerializerOptions Json = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        public static AppSettings Load()
        {
            AppSettings s;
            try { s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Paths.SettingsFile), Json) ?? new AppSettings(); }
            catch { s = new AppSettings(); }
            s.ReplayBufferSec = Math.Clamp(s.ReplayBufferSec, 15, 300);
            s.QuickReplaySec = Math.Clamp(s.QuickReplaySec, 2, 300);
            s.LatencyMs = Math.Clamp(s.LatencyMs, 20, 300);
            s.ReplayApps ??= new();
            s.HookApps ??= new() { "Discord" };
            s.ReplayAppsOff ??= new();
            s.Clamp();
            return s;
        }

        /// <summary>Привести значения в допустимые рамки (после загрузки или прихода с другого компьютера).</summary>
        public void Clamp()
        {
            ReplayBufferSec = Math.Clamp(ReplayBufferSec, 15, 300);
            QuickReplaySec = Math.Clamp(QuickReplaySec, 2, 300);
            LatencyMs = Math.Clamp(LatencyMs, 20, 300);
            ReplayApps ??= new();
            HookApps ??= new() { "Discord" };
            ReplayAppsOff ??= new();
            ReplayAutoIgnore ??= new();
            HookAppsOff ??= new();
        }

        /// <summary>Сохранить и, если включена синхронизация настроек, отправить общие настройки в облачную папку.</summary>
        public void Save()
        {
            SaveLocalOnly();
            SharedSettings.Publish(this);
        }

        public void SaveLocalOnly()
        {
            try { File.WriteAllText(Paths.SettingsFile, JsonSerializer.Serialize(this, Json)); }
            catch { /* не критично */ }
        }

        /// <summary>Копирует все значения в этот же объект (движок держит ссылку на него).</summary>
        public void CopyFrom(AppSettings other)
        {
            foreach (var p in typeof(AppSettings).GetProperties())
                if (p.CanRead && p.CanWrite) p.SetValue(this, p.GetValue(other));
        }

        public AppSettings Clone() =>
            JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, Json), Json)!;
    }
}
