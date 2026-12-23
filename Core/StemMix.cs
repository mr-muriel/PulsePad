using System;
using System.Collections.Generic;
using System.Linq;

namespace DazzlePad.Core
{
    /// <summary>Одна дорожка отката: мой микрофон / весь звук ПК / отдельное приложение.</summary>
    public sealed record StemAudio(string Key, string Title, float[] Data, bool On);

    /// <summary>Сведение дорожек по галочкам (те же правила, что в окне отката).</summary>
    public static class StemMix
    {
        public static bool IsApp(string key) => key.StartsWith("app:", StringComparison.Ordinal);

        public static string TitleFor(string key) => key switch
        {
            "mic" => "Мой микрофон",
            "system" => "Весь звук ПК",
            _ => IsApp(key) ? key.Substring(4) : key,
        };

        public static string IconFor(string key) =>
            key == "mic" ? "mic" : key == "system" ? "volume-2" : key == AudioDoc.InsertKey ? "puzzle" : "app-window";

        /// <summary>Название дорожки без эмодзи: в откатах из версий до 5.0 он записан прямо в название.</summary>
        public static string Clean(string title)
        {
            int i = title.IndexOf("  ", StringComparison.Ordinal);
            return i is > 0 and <= 3 ? title[(i + 2)..].Trim() : title;
        }

        /// <summary>Если отмечен «весь звук ПК», отдельные приложения не добавляются — они уже внутри (иначе эхо).</summary>
        public static bool Effective(IReadOnlyList<StemAudio> stems, StemAudio s, Func<StemAudio, bool> on)
        {
            if (!on(s)) return false;
            bool sys = stems.Any(x => x.Key == "system" && on(x));
            return !(sys && IsApp(s.Key));
        }

        /// <summary>Сводит включённые дорожки в моно; дорожки выравниваются по концу.</summary>
        public static float[] Mix(IReadOnlyList<StemAudio> stems, Func<StemAudio, bool> on)
        {
            var parts = stems.Where(s => Effective(stems, s, on)).Select(s => s.Data).ToList();
            if (parts.Count == 0) return Array.Empty<float>();
            int len = parts.Max(p => p.Length);
            var res = new float[len];
            foreach (var p in parts)
            {
                int o = len - p.Length;
                for (int i = 0; i < p.Length; i++) res[o + i] += p[i];
            }
            for (int i = 0; i < len; i++) res[i] = Math.Clamp(res[i], -1f, 1f);
            return res;
        }

        public static float[] Normalize(float[] a)
        {
            var r = (float[])a.Clone();
            float peak = 0;
            foreach (var v in r) peak = Math.Max(peak, Math.Abs(v));
            if (peak > 1e-3f)
            {
                float g = 0.89f / peak;   // пик -1 dBFS
                for (int i = 0; i < r.Length; i++) r[i] *= g;
            }
            return r;
        }

        /// <summary>Кусок [from, to) — с мягкими краями 10 мс, чтобы не щёлкало.</summary>
        public static float[] Slice(float[] a, int from, int to, int sampleRate)
        {
            from = Math.Clamp(from, 0, a.Length);
            to = Math.Clamp(to, from, a.Length);
            var r = new float[to - from];
            Array.Copy(a, from, r, 0, r.Length);
            int fade = Math.Min(sampleRate / 100, r.Length / 2);
            for (int i = 0; i < fade; i++)
            {
                float g = (float)i / fade;
                r[i] *= g;
                r[r.Length - 1 - i] *= g;
            }
            return r;
        }
    }
}
