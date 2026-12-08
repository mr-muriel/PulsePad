using System;
using System.Collections.Generic;
using System.Linq;
using DazzlePad.Audio;

namespace DazzlePad.Core
{
    /// <summary>
    /// Звук, открытый в редакторе. Обычный звук — одна стереодорожка; откат — несколько моно-дорожек по источникам
    /// (мой микрофон / весь звук ПК / приложения), все одной длины. Любая правка применяется ко всем дорожкам сразу,
    /// поэтому источники можно включать/выключать и после монтажа. Есть отмена и повтор.
    /// </summary>
    public sealed class AudioDoc
    {
        public sealed class Track
        {
            public string Key = "", Title = "";
            public float[] Data = Array.Empty<float>();
            public bool On = true;
        }

        /// <summary>Кусок для «Копировать / Вставить» и для вставки другого звука.</summary>
        public sealed class Clip
        {
            public float[] Stereo = Array.Empty<float>();
            public Dictionary<string, float[]>? PerTrack;   // если скопировано из отката — по дорожкам
            public int Frames => Stereo.Length / 2;
        }

        public const string InsertKey = "ins";
        public const string InsertTitle = "🧩  Вставки";

        public int SampleRate { get; }
        /// <summary>true — дорожки моно (откат по источникам), false — одна стереодорожка.</summary>
        public bool Stems { get; }
        public List<Track> Tracks { get; private set; }

        int Ch => Stems ? 1 : 2;
        public int Frames => Tracks.Count == 0 ? 0 : Tracks[0].Data.Length / Ch;
        public double Duration => Frames / (double)SampleRate;

        public AudioDoc(float[] stereo, int sampleRate)
        {
            SampleRate = sampleRate;
            Stems = false;
            Tracks = new List<Track> { new Track { Key = "main", Title = "Звук", Data = stereo.Length % 2 == 0 ? stereo : stereo[..^1] } };
        }

        public AudioDoc(IEnumerable<StemAudio> stems, int sampleRate)
        {
            SampleRate = sampleRate;
            Stems = true;
            Tracks = stems.Select(s => new Track { Key = s.Key, Title = s.Title, Data = s.Data, On = s.On }).ToList();
            if (Tracks.Count == 0) throw new ArgumentException("нет дорожек");
            int n = Tracks.Max(t => t.Data.Length);
            foreach (var t in Tracks) if (t.Data.Length < n) t.Data = PadStart(t.Data, n);   // выравниваем по концу, как StemMix
        }

        static float[] PadStart(float[] a, int n)
        {
            var r = new float[n];
            Array.Copy(a, 0, r, n - a.Length, a.Length);
            return r;
        }

        public int F(double t) => (int)Math.Clamp(Math.Round(t * SampleRate), 0, Frames);

        public IReadOnlyList<StemAudio> AsStems() => Tracks.Select(t => new StemAudio(t.Key, t.Title, t.Data, t.On)).ToList();

        /// <summary>То, что слышно: обычный звук как есть; откат — сумма включённых дорожек (правило против эха).</summary>
        public float[] MixStereo()
        {
            if (!Stems) return Tracks[0].Data;
            var m = StemMix.Mix(AsStems(), x => x.On);
            if (m.Length == 0) m = new float[Frames];
            return AudioLoader.MonoToStereo(m);
        }

        public bool AnyAudible => !Stems || AsStems().Any(s => StemMix.Effective(AsStems(), s, x => x.On));

        // ================================================================ отмена / повтор
        sealed record Snap(List<Track> Tracks, List<float[]> Data, string What);
        readonly List<Snap> _undo = new();
        readonly List<Snap> _redo = new();
        const int MaxUndo = 40;
        const long MaxUndoFloats = 160_000_000;   // ~640 МБ — дальше старые шаги забываем

        public bool CanUndo => _undo.Count > 0;
        public bool CanRedo => _redo.Count > 0;
        public bool Dirty { get; private set; }
        public string? UndoWhat => _undo.Count > 0 ? _undo[^1].What : null;
        public string? RedoWhat => _redo.Count > 0 ? _redo[^1].What : null;

        Snap Take(string what) => new(Tracks.ToList(), Tracks.Select(t => t.Data).ToList(), what);

        void Restore(Snap s)
        {
            Tracks = s.Tracks.ToList();
            for (int i = 0; i < Tracks.Count; i++) Tracks[i].Data = s.Data[i];
        }

        void Push(string what)
        {
            _undo.Add(Take(what));
            _redo.Clear();
            Dirty = true;
            while (_undo.Count > MaxUndo || (_undo.Count > 1 && _undo.Sum(s => s.Data.Sum(d => (long)d.Length)) > MaxUndoFloats)) _undo.RemoveAt(0);
        }

        public bool Undo()
        {
            if (_undo.Count == 0) return false;
            var s = _undo[^1];
            _undo.RemoveAt(_undo.Count - 1);
            _redo.Add(Take(s.What));
            Restore(s);
            Dirty = true;
            return true;
        }

        public bool Redo()
        {
            if (_redo.Count == 0) return false;
            var s = _redo[^1];
            _redo.RemoveAt(_redo.Count - 1);
            _undo.Add(Take(s.What));
            Restore(s);
            Dirty = true;
            return true;
        }

        public void ResetAll()
        {
            if (_undo.Count == 0) return;
            var first = _undo[0];
            _undo.Clear();
            _redo.Clear();
            Restore(first);
            Dirty = false;
        }

        // ================================================================ правки (время в секундах)
        int Fade => Math.Max(1, SampleRate * 4 / 1000);   // 4 мс — чтобы стыки не щёлкали

        void ForEach(Func<float[], float[]> op)
        {
            foreach (var t in Tracks) t.Data = op(t.Data);
        }

        /// <summary>Вырезать кусок, остальное склеить.</summary>
        public bool Delete(double a, double b)
        {
            int fa = F(Math.Min(a, b)), fb = F(Math.Max(a, b));
            if (fb - fa < 1 || fb - fa >= Frames) return false;
            Push("вырезать");
            int ch = Ch, fade = Fade;
            ForEach(d =>
            {
                var r = new float[d.Length - (fb - fa) * ch];
                Array.Copy(d, 0, r, 0, fa * ch);
                Array.Copy(d, fb * ch, r, fa * ch, d.Length - fb * ch);
                Ramp(r, fa - fade, fa, false, ch);   // хвост левой части гаснет
                Ramp(r, fa, fa + fade, true, ch);    // начало правой нарастает
                return r;
            });
            return true;
        }

        /// <summary>Оставить только кусок.</summary>
        public bool Crop(double a, double b)
        {
            int fa = F(Math.Min(a, b)), fb = F(Math.Max(a, b));
            if (fb - fa < 1 || (fa == 0 && fb == Frames)) return false;
            Push("оставить выделенное");
            int ch = Ch, fade = Fade;
            ForEach(d =>
            {
                var r = d[(fa * ch)..(fb * ch)];
                int n = r.Length / ch;
                if (fa > 0) Ramp(r, 0, Math.Min(fade, n), true, ch);
                if (fb < Frames) Ramp(r, Math.Max(0, n - fade), n, false, ch);
                return r;
            });
            return true;
        }

        public bool Silence(double a, double b) => Apply(a, b, "тишина", (d, fa, fb, ch) =>
        {
            int fade = Math.Min(Fade, (fb - fa) / 2);
            Ramp(d, fa, fa + fade, false, ch);
            Array.Clear(d, (fa + fade) * ch, (fb - fa - 2 * fade) * ch);
            Ramp(d, fb - fade, fb, true, ch);
        });

        /// <summary>Громкость куска в дБ (края сглажены).</summary>
        public bool Gain(double a, double b, double db) => Apply(a, b, db > 0 ? "громче" : "тише", (d, fa, fb, ch) =>
        {
            float g = (float)Math.Pow(10, db / 20);
            int fade = Math.Min(Fade * 2, (fb - fa) / 2);
            for (int f = fa; f < fb; f++)
            {
                float k = g;
                if (f - fa < fade) k = 1 + (g - 1) * (f - fa) / (float)fade;
                else if (fb - 1 - f < fade) k = 1 + (g - 1) * (fb - 1 - f) / (float)fade;
                for (int c = 0; c < ch; c++)
                {
                    int i = f * ch + c;
                    d[i] = Math.Clamp(d[i] * k, -1f, 1f);
                }
            }
        });

        public bool FadeIn(double a, double b) => Apply(a, b, "нарастание", (d, fa, fb, ch) => Curve(d, fa, fb, ch, true));
        public bool FadeOut(double a, double b) => Apply(a, b, "затухание", (d, fa, fb, ch) => Curve(d, fa, fb, ch, false));

        public bool Reverse(double a, double b) => Apply(a, b, "задом наперёд", (d, fa, fb, ch) =>
        {
            for (int i = fa, j = fb - 1; i < j; i++, j--)
                for (int c = 0; c < ch; c++) (d[i * ch + c], d[j * ch + c]) = (d[j * ch + c], d[i * ch + c]);
            int fade = Math.Min(Fade, (fb - fa) / 2);
            if (fa > 0) Ramp(d, fa, fa + fade, true, ch);
            if (fb < d.Length / ch) Ramp(d, fb - fade, fb, false, ch);
        });

        /// <summary>Поднять громкость куска так, чтобы пик того, что слышно, стал −1 дБ.</summary>
        public bool Normalize(double a, double b)
        {
            int fa = F(Math.Min(a, b)), fb = F(Math.Max(a, b));
            if (fb - fa < 1) return false;
            var mix = MixStereo();
            float peak = 0;
            for (int i = fa * 2; i < fb * 2 && i < mix.Length; i++) peak = Math.Max(peak, Math.Abs(mix[i]));
            if (peak < 1e-4f) return false;
            double db = 20 * Math.Log10(0.89 / peak);
            if (Math.Abs(db) < 0.05) return false;
            return Gain(a, b, db);
        }

        bool Apply(double a, double b, string what, Action<float[], int, int, int> op)
        {
            int fa = F(Math.Min(a, b)), fb = F(Math.Max(a, b));
            if (fb - fa < 1) return false;
            Push(what);
            int ch = Ch;
            ForEach(d =>
            {
                var r = (float[])d.Clone();
                op(r, fa, fb, ch);
                return r;
            });
            return true;
        }

        public Clip Copy(double a, double b)
        {
            int fa = F(Math.Min(a, b)), fb = F(Math.Max(a, b));
            var mix = MixStereo();
            var clip = new Clip { Stereo = mix[(fa * 2)..(fb * 2)] };
            if (Stems) clip.PerTrack = Tracks.ToDictionary(t => t.Key, t => t.Data[fa..fb]);
            return clip;
        }

        /// <summary>
        /// Вставить кусок в момент at. Если кусок скопирован из этого же отката — каждая дорожка получает своё;
        /// чужой звук в откате ложится на отдельную дорожку «Вставки» (остальные в этом месте молчат).
        /// </summary>
        public bool Insert(double at, Clip clip, string what = "вставить")
        {
            int n = clip.Frames;
            if (n < 1) return false;
            Push(what);
            int fa = F(at), fade = Fade;
            if (!Stems)
            {
                var t = Tracks[0];
                t.Data = Splice(t.Data, fa, Edge(clip.Stereo, 2, fa > 0, fa < Frames), 2, fade);
                return true;
            }
            bool own = clip.PerTrack != null && Tracks.All(t => clip.PerTrack.ContainsKey(t.Key));
            if (!own && clip.Stereo.Length > 0 && !Tracks.Any(t => t.Key == InsertKey))
                Tracks.Add(new Track { Key = InsertKey, Title = InsertTitle, Data = new float[Frames], On = true });
            var mono = own ? null : AudioLoader.StereoToMono(clip.Stereo);
            foreach (var t in Tracks)
            {
                float[] piece = own ? clip.PerTrack![t.Key]
                              : t.Key == InsertKey ? mono! : new float[n];
                if (piece.Length != n) Array.Resize(ref piece, n);
                t.Data = Splice(t.Data, fa, Edge(piece, 1, fa > 0, true), 1, fade);
            }
            return true;
        }

        public bool InsertSilence(double at, double seconds) =>
            Insert(at, new Clip { Stereo = new float[(int)(seconds * SampleRate) * 2] }, "пауза");

        static float[] Splice(float[] d, int at, float[] piece, int ch, int fade)
        {
            var r = new float[d.Length + piece.Length];
            Array.Copy(d, 0, r, 0, at * ch);
            Array.Copy(piece, 0, r, at * ch, piece.Length);
            Array.Copy(d, at * ch, r, at * ch + piece.Length, d.Length - at * ch);
            // мягкий стык со следующей частью
            int after = at + piece.Length / ch;
            if (after < r.Length / ch && at > 0) { Ramp(r, at - Math.Min(fade, at), at, false, ch); }
            if (after < r.Length / ch) Ramp(r, after, Math.Min(r.Length / ch, after + fade), true, ch);
            return r;
        }

        /// <summary>Копия куска со сглаженными краями (только там, где он с чем-то стыкуется).</summary>
        float[] Edge(float[] piece, int ch, bool start, bool end)
        {
            var r = (float[])piece.Clone();
            int n = r.Length / ch, fade = Math.Min(Fade, n / 2);
            if (start) Ramp(r, 0, fade, true, ch);
            if (end) Ramp(r, n - fade, n, false, ch);
            return r;
        }

        static void Ramp(float[] d, int from, int to, bool up, int ch)
        {
            int frames = d.Length / ch;
            from = Math.Clamp(from, 0, frames);
            to = Math.Clamp(to, from, frames);
            int len = to - from;
            if (len <= 0) return;
            for (int f = from; f < to; f++)
            {
                float g = (f - from + 0.5f) / len;
                if (!up) g = 1 - g;
                for (int c = 0; c < ch; c++) d[f * ch + c] *= g;
            }
        }

        static void Curve(float[] d, int fa, int fb, int ch, bool up)
        {
            int len = fb - fa;
            for (int f = fa; f < fb; f++)
            {
                double x = (f - fa + 0.5) / len;
                float g = (float)(up ? x * x : (1 - x) * (1 - x));   // квадратичная — на слух ровнее линейной
                for (int c = 0; c < ch; c++) d[f * ch + c] *= g;
            }
        }
    }
}
