using System;
using System.IO;

namespace DazzlePad.Core
{
    /// <summary>
    /// Синхронизация библиотеки между компьютерами через облачную папку (OneDrive и т. п.):
    /// звуки, откаты, категории, избранное, порядок и хоткеи лежат в общей папке, облако возит файлы само.
    /// Настройки устройств (микрофоны, наушники, режим вывода, тема) остаются у каждого компьютера свои.
    /// </summary>
    public static class SyncManager
    {
        /// <summary>Папка OneDrive этого компьютера (если OneDrive включён) + \PulsePad.</summary>
        public static string? SuggestOneDrive()
        {
            foreach (var v in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
            {
                string? od = Environment.GetEnvironmentVariable(v);
                if (!string.IsNullOrWhiteSpace(od) && Directory.Exists(od)) return Path.Combine(od, "PulsePad");
            }
            string guess = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OneDrive");
            return Directory.Exists(guess) ? Path.Combine(guess, "PulsePad") : null;
        }

        public sealed record Result(bool Ok, string Message, int Copied, int Skipped, bool HadLibrary);

        /// <summary>
        /// Переносит библиотеку из текущей папки в новую (null — обратно в локальную) и сливает с тем, что там уже лежит
        /// (например, библиотека другого компьютера). Файлы копируются, исходные не удаляются.
        /// </summary>
        public static Result Switch(string? newRoot)
        {
            string src = Paths.Lib;
            string dst = string.IsNullOrWhiteSpace(newRoot) ? Paths.Data : newRoot!;
            if (string.Equals(Path.GetFullPath(src).TrimEnd('\\', '/'), Path.GetFullPath(dst).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                return new Result(true, "Уже здесь", 0, 0, File.Exists(Path.Combine(dst, "library.json")));
            if (Paths.IsInside(dst, Paths.Data) && !string.Equals(Path.GetFullPath(dst), Path.GetFullPath(Paths.Data), StringComparison.OrdinalIgnoreCase))
                return new Result(false, "Папку синхронизации нельзя класть внутрь папки данных PulsePad.", 0, 0, false);
            try
            {
                Directory.CreateDirectory(dst);
                bool had = File.Exists(Path.Combine(dst, "library.json"));
                int copied = 0, skipped = 0;
                foreach (var sub in new[] { "sounds", "replays", "stems", "covers" })
                    CopyTree(Path.Combine(src, sub), Path.Combine(dst, sub), ref copied, ref skipped);
                string from = Path.Combine(src, "library.json");
                if (File.Exists(from)) Library.MergeFiles(from, Path.Combine(dst, "library.json"));
                return new Result(true, "", copied, skipped, had);
            }
            catch (Exception ex)
            {
                return new Result(false, ex.Message, 0, 0, false);
            }
        }

        /// <summary>Копирует недостающие файлы. Если файл с тем же путём уже есть — оставляем тот, что в папке назначения.</summary>
        static void CopyTree(string from, string to, ref int copied, ref int skipped)
        {
            if (!Directory.Exists(from)) return;
            foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(from, f);
                string target = Path.Combine(to, rel);
                if (File.Exists(target)) { skipped++; continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(f, target);
                copied++;
            }
        }
    }
}
