using System;
using System.Collections.Generic;
using System.IO;

namespace DazzlePad.Core
{
    /// <summary>Где лежат данные. По умолчанию — папка data рядом с exe (портативно);
    /// если туда нельзя писать (например, Program Files) — %LOCALAPPDATA%\PulsePad.</summary>
    public static class Paths
    {
        /// <summary>Локальная папка этого компьютера: настройки, темы, инструменты, корзина.</summary>
        public static string Data { get; private set; } = "";
        /// <summary>Папка библиотеки: звуки, откаты, library.json. Совпадает с Data или лежит в облаке (синхронизация).</summary>
        public static string Lib { get; private set; } = "";
        public static bool Synced => !string.Equals(Path.GetFullPath(Lib), Path.GetFullPath(Data), StringComparison.OrdinalIgnoreCase);
        public static string Sounds => Path.Combine(Lib, "sounds");
        public static string Replays => Path.Combine(Lib, "replays");
        public static string Stems => Path.Combine(Lib, "stems");      // дорожки откатов (по источникам)
        public static string Covers => Path.Combine(Lib, "covers");    // обложки звуков и картинки-значки категорий
        public static string LibraryFile => Path.Combine(Lib, "library.json");
        public static string SettingsFile => Path.Combine(Data, "settings.json");
        public static string Trash => Path.Combine(Data, "trash");      // удалённые звуки (на 30 дней)
        public static string ErrorLog => Path.Combine(Data, "error.log");

        public static readonly HashSet<string> AudioExts = new(StringComparer.OrdinalIgnoreCase)
        {
            ".wav", ".mp3", ".ogg", ".flac", ".m4a", ".aac", ".wma", ".aif", ".aiff"
        };

        public const string FileFilter =
            "Аудио|*.wav;*.mp3;*.ogg;*.flac;*.m4a;*.aac;*.wma;*.aif;*.aiff|Все файлы|*.*";

        /// <summary>Файл-метка рядом с exe: программа поставлена установщиком — данные в %LOCALAPPDATA%\PulsePad.</summary>
        public const string InstalledMarker = "installed.flag";

        public static void Init()
        {
            string baseDir = AppContext.BaseDirectory;
            string portable = Path.Combine(baseDir, "data");
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            bool installed = File.Exists(Path.Combine(baseDir, InstalledMarker));
            // переносная версия — только если рядом уже есть папка data (старые сборки так и работали)
            Data = !installed && Directory.Exists(portable) && CanWrite(portable) ? portable : Path.Combine(local, "PulsePad");
            if (Data != portable && !Directory.Exists(Data))
            {
                // переезд со старых названий
                foreach (var oldName in new[] { "DazzlePad", "Pulsepad" })
                {
                    string old = Path.Combine(local, oldName);
                    if (string.Equals(old, Data, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(old)) continue;
                    if (!File.Exists(Path.Combine(old, "settings.json")) && !File.Exists(Path.Combine(old, "library.json"))) continue;
                    try { Directory.Move(old, Data); break; } catch { }
                }
            }
            Directory.CreateDirectory(Data);
            SetLibrary(null);
            FixAutostart();
        }

        /// <summary>Автозапуск старых версий (DazzlePad/Pulsepad) переводим на этот exe под новым именем.</summary>
        static void FixAutostart()
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                if (k == null) return;
                bool had = false;
                foreach (var oldName in new[] { "DazzlePad", "Pulsepad" })
                    if (k.GetValue(oldName) != null) { had = true; k.DeleteValue(oldName, false); }
                if (had || k.GetValue("PulsePad") is string cur && !cur.Contains(Environment.ProcessPath ?? "\0", StringComparison.OrdinalIgnoreCase))
                    k.SetValue("PulsePad", $"\"{Environment.ProcessPath}\"");
            }
            catch { }
        }

        /// <summary>Где лежит библиотека: null/"" — локально, иначе папка синхронизации (например, в OneDrive).</summary>
        public static void SetLibrary(string? folder)
        {
            Lib = string.IsNullOrWhiteSpace(folder) ? Data : folder;
            try
            {
                Directory.CreateDirectory(Sounds);
                Directory.CreateDirectory(Replays);
            }
            catch
            {
                Lib = Data;   // облачная папка недоступна — работаем локально
                Directory.CreateDirectory(Sounds);
                Directory.CreateDirectory(Replays);
            }
        }

        static bool CanWrite(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".write-test");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }

        public static bool IsInside(string path, string folder)
        {
            try
            {
                string p = Path.GetFullPath(path);
                string f = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                return p.StartsWith(f, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static string SafeFileName(string name)
        {
            var chars = new List<char>();
            foreach (char c in name)
                if (Array.IndexOf(Path.GetInvalidFileNameChars(), c) < 0 && c != ':' && c >= 32) chars.Add(c);
            string s = new string(chars.ToArray()).Trim(' ', '.');
            return string.IsNullOrEmpty(s) ? "sound" : s;
        }

        public static string UniquePath(string folder, string stem, string ext)
        {
            stem = SafeFileName(stem);
            string p = Path.Combine(folder, stem + ext);
            for (int i = 2; File.Exists(p); i++)
                p = Path.Combine(folder, $"{stem} ({i}){ext}");
            return p;
        }
    }
}
