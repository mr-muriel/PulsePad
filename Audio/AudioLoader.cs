using System;
using System.Collections.Generic;
using System.IO;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace DazzlePad.Audio
{
    /// <summary>Открытие/декодирование/запись аудиофайлов.</summary>
    public static class AudioLoader
    {
        static WaveStream Open(string path)
        {
#if !CORECHECK
            if (path.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase))
                return new NAudio.Vorbis.VorbisWaveReader(path);
#endif
            // wav / mp3 / aiff напрямую, остальное (m4a, aac, wma, flac) — через Media Foundation Windows
            return new AudioFileReader(path);
        }

        public static double GetDuration(string path)
        {
            try
            {
                using var r = Open(path);
                return r.TotalTime.TotalSeconds;
            }
            catch { return 0; }
        }

        /// <summary>Декодирует файл в стерео float с нужной частотой.</summary>
        public static float[] Decode(string path, int sampleRate)
        {
            using var reader = Open(path);
            ISampleProvider sp = (ISampleProvider)reader;

            int ch = sp.WaveFormat.Channels;
            if (ch == 1)
            {
                sp = new MonoToStereoSampleProvider(sp);
            }
            else if (ch > 2)
            {
                var mux = new MultiplexingSampleProvider(new[] { sp }, 2);
                mux.ConnectInputToOutput(0, 0);
                mux.ConnectInputToOutput(1, 1);
                sp = mux;
            }
            if (sp.WaveFormat.SampleRate != sampleRate)
                sp = new WdlResamplingSampleProvider(sp, sampleRate);

            long estimate = (long)(reader.TotalTime.TotalSeconds * sampleRate * 2) + 4096;
            var list = new List<float>((int)Math.Clamp(estimate, 4096, int.MaxValue / 2));
            var buf = new float[sampleRate * 2];
            int n;
            while ((n = sp.Read(buf, 0, buf.Length)) > 0)
            {
                for (int i = 0; i < n; i++) list.Add(buf[i]);
            }
            if (list.Count % 2 == 1) list.Add(0);
            return list.ToArray();
        }

        public static void WriteWav16(string path, float[] mono, int sampleRate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var w = new WaveFileWriter(path, new WaveFormat(sampleRate, 16, 1));
            var bytes = new byte[mono.Length * 2];
            for (int i = 0; i < mono.Length; i++)
            {
                short s = (short)Math.Round(Math.Clamp(mono[i], -1f, 1f) * 32767f);
                bytes[2 * i] = (byte)(s & 0xFF);
                bytes[2 * i + 1] = (byte)((s >> 8) & 0xFF);
            }
            w.Write(bytes, 0, bytes.Length);
        }

        public static void WriteWavStereo16(string path, float[] stereo, int sampleRate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var w = new WaveFileWriter(path, new WaveFormat(sampleRate, 16, 2));
            var bytes = new byte[stereo.Length * 2];
            for (int i = 0; i < stereo.Length; i++)
            {
                short s = (short)Math.Round(Math.Clamp(stereo[i], -1f, 1f) * 32767f);
                bytes[2 * i] = (byte)(s & 0xFF);
                bytes[2 * i + 1] = (byte)((s >> 8) & 0xFF);
            }
            w.Write(bytes, 0, bytes.Length);
        }

        /// <summary>Вырезает [start, end) в секундах из стерео-буфера, с мягкими краями 10 мс (без щелчков).</summary>
        public static float[] TrimStereo(float[] stereo, int sampleRate, double start, double end)
        {
            long frames = stereo.Length / 2;
            long a = Math.Clamp((long)(start * sampleRate), 0, frames);
            long b = Math.Clamp((long)(end * sampleRate), a, frames);
            var res = new float[(b - a) * 2];
            Array.Copy(stereo, a * 2, res, 0, res.Length);
            int fade = (int)Math.Min(sampleRate / 100, (b - a) / 2);
            long n = b - a;
            for (int i = 0; i < fade; i++)
            {
                float g = (float)i / fade;
                res[2 * i] *= g; res[2 * i + 1] *= g;
                res[2 * (n - 1 - i)] *= g; res[2 * (n - 1 - i) + 1] *= g;
            }
            return res;
        }

        public static float[] StereoToMono(float[] stereo)
        {
            var m = new float[stereo.Length / 2];
            for (int i = 0; i < m.Length; i++) m[i] = (stereo[2 * i] + stereo[2 * i + 1]) * 0.5f;
            return m;
        }

        public static float[] MonoToStereo(float[] mono, float gain = 1f)
        {
            var st = new float[mono.Length * 2];
            for (int i = 0; i < mono.Length; i++)
            {
                st[2 * i] = mono[i] * gain;
                st[2 * i + 1] = mono[i] * gain;
            }
            return st;
        }
    }
}
