using System;

namespace DazzlePad.Audio
{
    /// <summary>Кольцевой буфер «последние N секунд» (моно float). Сердце отката голоса.</summary>
    public sealed class RingBuffer
    {
        readonly float[] _buf;
        int _w;
        readonly object _lock = new();

        public int Capacity { get; }
        public int Filled { get; private set; }

        public RingBuffer(int capacity)
        {
            Capacity = Math.Max(1, capacity);
            _buf = new float[Capacity];
        }

        public void Write(float[] src, int count)
        {
            if (count <= 0) return;
            lock (_lock)
            {
                int offset = 0;
                if (count >= Capacity)
                {
                    offset = count - Capacity;
                    count = Capacity;
                }
                int first = Math.Min(count, Capacity - _w);
                Array.Copy(src, offset, _buf, _w, first);
                if (count > first) Array.Copy(src, offset + first, _buf, 0, count - first);
                _w = (_w + count) % Capacity;
                Filled = Math.Min(Capacity, Filled + count);
            }
        }

        /// <summary>Последние n сэмплов (или меньше, если столько ещё не записано).</summary>
        public float[] Last(int n)
        {
            lock (_lock)
            {
                n = Math.Clamp(n, 0, Filled);
                var res = new float[n];
                if (n == 0) return res;
                int start = ((_w - n) % Capacity + Capacity) % Capacity;
                int first = Math.Min(n, Capacity - start);
                Array.Copy(_buf, start, res, 0, first);
                if (n > first) Array.Copy(_buf, 0, res, first, n - first);
                return res;
            }
        }

        public void Clear()
        {
            lock (_lock) { _w = 0; Filled = 0; }
        }
    }

    /// <summary>Очередь «микрофон → кабель». Устройства идут от разных часов,
    /// поэтому очередь сама ждёт накопления и сбрасывает лишнюю задержку.</summary>
    public sealed class Fifo
    {
        readonly float[] _buf;
        int _r, _count;
        readonly object _lock = new();
        public int Capacity { get; }

        public Fifo(int capacity)
        {
            Capacity = capacity;
            _buf = new float[capacity];
        }

        public void Write(float[] src, int n)
        {
            if (n <= 0) return;
            lock (_lock)
            {
                int offset = 0;
                if (n >= Capacity) { offset = n - Capacity; n = Capacity; }
                int overflow = _count + n - Capacity;
                if (overflow > 0)
                {
                    _r = (_r + overflow) % Capacity;
                    _count -= overflow;
                }
                int w = (_r + _count) % Capacity;
                int first = Math.Min(n, Capacity - w);
                Array.Copy(src, offset, _buf, w, first);
                if (n > first) Array.Copy(src, offset + first, _buf, 0, n - first);
                _count += n;
            }
        }

        bool _primed;

        /// <summary>Читает ровно n сэмплов в dst. Если данных мало — отдаёт тишину, не разрывая поток.
        /// prebuffer — сколько запаса накопить после опустошения, прежде чем снова читать (сглаживает рывки).</summary>
        public void Read(float[] dst, int n, int maxLatency, int prebuffer = 0)
        {
            lock (_lock)
            {
                if (_count < n || (!_primed && _count < n + prebuffer))
                {
                    if (_count < n) _primed = false;
                    Array.Clear(dst, 0, n);
                    return;
                }
                _primed = true;
                if (_count > n + maxLatency)
                {
                    int skip = _count - (n + maxLatency / 2);
                    _r = (_r + skip) % Capacity;
                    _count -= skip;
                }
                int first = Math.Min(n, Capacity - _r);
                Array.Copy(_buf, _r, dst, 0, first);
                if (n > first) Array.Copy(_buf, 0, dst, first, n - first);
                _r = (_r + n) % Capacity;
                _count -= n;
            }
        }
    }

    /// <summary>Потоковый линейный ресемплер (моно) — для звука компьютера, если устройство не на 48 кГц.</summary>
    public sealed class LinearResampler
    {
        readonly double _step;   // входных сэмплов на один выходной
        double _pos;             // позиция следующего выходного сэмпла относительно начала блока (-1..)
        float _last;
        public bool Passthrough { get; }

        public LinearResampler(int srIn, int srOut)
        {
            _step = (double)srIn / srOut;
            Passthrough = srIn == srOut;
        }

        /// <summary>Возвращает число выходных сэмплов в output.</summary>
        public int Process(float[] input, int n, ref float[] output)
        {
            if (n <= 0) return 0;
            if (Passthrough)
            {
                if (output.Length < n) output = new float[n * 2];
                Array.Copy(input, output, n);
                return n;
            }
            int max = (int)((n - _pos) / _step) + 4;
            if (output.Length < max) output = new float[max * 2];
            int o = 0;
            double t = _pos;
            while (t < n - 1)
            {
                int i = (int)Math.Floor(t);
                float a = i < 0 ? _last : input[i];
                float b = input[i + 1];
                output[o++] = a + (b - a) * (float)(t - i);
                t += _step;
            }
            _pos = t - n;
            _last = input[n - 1];
            return o;
        }
    }

    public enum Bus { Cable = 0, Monitor = 1, Inject = 2 }   // Inject — прямо в микрофоны (модуль APO)

    /// <summary>Один играющий звук. Позиция ведётся отдельно для каждого выхода,
    /// потому что кабель и наушники тикают от разных часов.</summary>
    public sealed class Voice
    {
        public string Key { get; }
        public float[] Data { get; }        // стерео, чередующиеся L R
        public long Frames { get; }
        public float Gain { get; }
        public bool Loop { get; }
        public volatile bool Stopping;
        /// <summary>Пауза (плеер): позиция стоит, звука нет.</summary>
        public volatile bool Paused;

        readonly bool[] _uses = new bool[3];
        readonly bool[] _done = new bool[3];
        readonly long[] _pos = new long[3];

        public Voice(string key, float[] stereo, float gain, bool loop, bool cable, bool monitor, bool inject = false)
        {
            Key = key;
            Data = stereo;
            Frames = stereo.Length / 2;
            Gain = gain;
            Loop = loop;
            _uses[0] = cable;
            _uses[1] = monitor;
            _uses[2] = inject;
            _done[0] = !cable;
            _done[1] = !monitor;
            _done[2] = !inject;
        }

        public bool Finished => _done[0] && _done[1] && _done[2];

        /// <summary>Перемотка (0…1) — на всех выходах сразу.</summary>
        public void Seek(double fraction)
        {
            long p = (long)(Math.Clamp(fraction, 0, 0.999) * Frames);
            for (int b = 0; b < 3; b++) if (_uses[b] && !_done[b]) _pos[b] = p;
        }

        public void Kill(Bus bus) => _done[(int)bus] = true;

        public double Progress
        {
            get
            {
                if (Frames == 0) return 0;
                int b = _uses[0] ? 0 : _uses[2] ? 2 : 1;
                long p = Loop ? _pos[b] % Frames : Math.Min(_pos[b], Frames);
                return (double)p / Frames;
            }
        }

        /// <summary>Добавляет свой кусок в микс. Возвращает true, если что-то прозвучало.</summary>
        public bool RenderAdd(Bus bus, float[] mix, int frames)
        {
            int b = (int)bus;
            if (_done[b]) return false;
            if (Paused && !Stopping) return false;
            if (Frames == 0) { _done[b] = true; return false; }

            long p = _pos[b];
            bool fade = Stopping;
            float g = Gain;
            for (int i = 0; i < frames; i++)
            {
                long fi = p + i;
                if (Loop) fi %= Frames;
                else if (fi >= Frames) break;
                float gi = fade ? g * (1f - (float)i / frames) : g;
                mix[2 * i] += Data[2 * fi] * gi;
                mix[2 * i + 1] += Data[2 * fi + 1] * gi;
            }
            if (Loop) _pos[b] = (p + frames) % Frames;
            else
            {
                _pos[b] = p + frames;
                if (_pos[b] >= Frames) _done[b] = true;
            }
            if (fade) _done[b] = true;   // мягкое затухание за один блок — без щелчка
            return true;
        }
    }
}
