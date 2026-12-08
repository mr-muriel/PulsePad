using System;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using DazzlePad.Audio;
using DazzlePad.Core;
using NAudio.MediaFoundation;
using NAudio.Wave;

namespace DazzlePad.Views
{
    /// <summary>
    /// «В чат»: звук или откат превращается в mp3 и кладётся в буфер обмена как файл —
    /// в Discord (Telegram, браузере) просто Ctrl+V, и файл прикрепится.
    /// </summary>
    public static class ShareHelper
    {
        static string Folder => Path.Combine(Path.GetTempPath(), "PulsePad-share");
        public const long DiscordFreeLimit = 10L * 1024 * 1024;

        /// <summary>Сделать mp3 из звука библиотеки (или куска стерео 48 кГц) и положить в буфер. Возвращает путь или null.</summary>
        public static async Task<string?> ToClipboard(string name, Func<float[]> getStereo48k)
        {
            Clean();
            Directory.CreateDirectory(Folder);
            string stem = Paths.SafeFileName(string.IsNullOrWhiteSpace(name) ? "PulsePad" : name);
            if (stem.Length > 60) stem = stem[..60];
            string path = await Task.Run(() =>
            {
                var stereo = getStereo48k();
                string wav = Paths.UniquePath(Folder, stem, ".wav");
                AudioLoader.WriteWavStereo16(wav, stereo, AudioEngine.SampleRate);
                string mp3 = Path.ChangeExtension(wav, ".mp3");
                try
                {
                    MediaFoundationApi.Startup();
                    using (var reader = new WaveFileReader(wav))
                        MediaFoundationEncoder.EncodeToMp3(reader, mp3, 192000);
                    if (new FileInfo(mp3).Length > 0)
                    {
                        try { File.Delete(wav); } catch { }
                        return mp3;
                    }
                }
                catch { /* нет кодека MP3 (Windows N без Media Feature Pack) — отдадим WAV */ }
                try { File.Delete(mp3); } catch { }
                return wav;
            });
            var list = new StringCollection { path };
            for (int i = 0; i < 3; i++)   // буфер обмена бывает занят другой программой
            {
                try { Clipboard.SetFileDropList(list); return path; }
                catch { await Task.Delay(150); }
            }
            return null;
        }

        public static Task<string?> SoundToClipboard(Sound s) =>
            ToClipboard(s.Name, () => AudioLoader.Decode(s.FullPath, AudioEngine.SampleRate));

        /// <summary>Сообщение для пользователя после копирования.</summary>
        public static string Describe(string? path)
        {
            if (path == null) return "Не удалось положить файл в буфер обмена — попробуйте ещё раз";
            long size = new FileInfo(path).Length;
            string kind = path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ? "mp3" : "WAV";
            string mb = (size / 1048576.0).ToString("0.0");
            return size > DiscordFreeLimit
                ? $"📋 {kind} ({mb} МБ) в буфере — Ctrl+V в чат. Больше 10 МБ: без Nitro Discord может не принять, обрежьте кусок"
                : $"📋 {kind} ({mb} МБ) в буфере — вставьте в чат Discord: Ctrl+V";
        }

        static void Clean()
        {
            try
            {
                if (!Directory.Exists(Folder)) return;
                foreach (var f in Directory.GetFiles(Folder).Where(f => DateTime.Now - File.GetCreationTime(f) > TimeSpan.FromDays(1)))
                    try { File.Delete(f); } catch { }
            }
            catch { }
        }
    }
}
