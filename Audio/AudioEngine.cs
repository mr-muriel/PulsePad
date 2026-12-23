using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using DazzlePad.Core;

namespace DazzlePad.Audio
{
    /// <summary>
    /// Аудиодвижок:
    ///  • микрофон  → в кабель (по желанию) и в буфер отката (он же задаёт такт откату);
    ///  • кабель    → голос + звуки (это слышат собеседники в Discord/игре);
    ///  • наушники  → только звуки (чтобы слышать их самому);
    ///  • откат     → <see cref="ReplayRecorder"/>: микрофон, весь звук ПК, отдельные приложения.
    /// </summary>
    public sealed class AudioEngine : IDisposable
    {
        public const int SampleRate = 48000;
        public const string PreviewKey = "__preview__";
        const long CacheLimitBytes = 700L * 1024 * 1024;

        readonly AppSettings S;

        readonly object _vlock = new();
        readonly List<Voice> _voices = new();

        WaveInEvent? _in;
        IWavePlayer? _cableOut, _monOut;
        public bool CableExclusive { get; private set; }

        public ReplayRecorder Replay { get; }
        Fifo _fifo = new(SampleRate);

        float[] _inTmp = new float[4096];
        readonly float[][] _mix = { new float[8192], new float[8192], new float[8192] };
        float[] _micTmp = new float[4096];

        // пиковые уровни для индикаторов (берутся и сбрасываются UI)
        float _peakIn, _peakCable, _peakMon;

        // кэш декодированного аудио (LRU)
        readonly object _cacheLock = new();
        readonly Dictionary<string, LinkedListNode<(string key, float[] data)>> _cache = new(StringComparer.OrdinalIgnoreCase);
        readonly LinkedList<(string key, float[] data)> _lru = new();
        long _cacheBytes;

        public List<string> Errors { get; } = new();
        public List<string> Warnings { get; } = new();
        public string MicName { get; private set; } = "";
        public string CableName { get; private set; } = "";
        public string MonitorName { get; private set; } = "";

        public event Action? DeviceLost;

        public AudioEngine(AppSettings settings)
        {
            S = settings;
            Replay = new ReplayRecorder(settings);
            Replay.DeviceLost += () => DeviceLost?.Invoke();
            Hooks = new HookManager(settings);
        }

        /// <summary>Встраивание в Discord/игры (режим «как Soundpad»).</summary>
        public HookManager Hooks { get; }

        public bool CableActive => _cableOut != null;
        public bool MonitorActive => _monOut != null;
        public bool MicActive => _in != null;
        public bool Recording => S.ReplayEnabled;

        // ================================================================ запуск
        public void Start()
        {
            Stop();
            Errors.Clear();
            Warnings.Clear();

            _fifo = new Fifo(SampleRate);

            var outs = Devices.Outputs();
            var ins = Devices.Inputs();

            // --- прямо в микрофоны (модуль, как у Soundpad) — кабель не нужен
            int? cable = null;
            if (InjectMode)
            {
                StartFeed();
                Hooks.Start();
                if (S.HookApps.Count == 0)
                    Warnings.Add("Не выбрано ни одного приложения: Настройки, раздел «Вывод звука», кнопка «Приложение».");
            }
            else
            {
            // --- виртуальный кабель
            if (S.CableDevice.Length > 0)
            {
                cable = Devices.Find(outs, S.CableDevice);
                if (cable == null) Warnings.Add($"Кабель «{S.CableDevice}» не найден — ищу VB-Cable автоматически.");
            }
            cable ??= outs.FirstOrDefault(d => Devices.IsCable(d.Name) || Devices.IsCable(d.Display))?.Index;

            if (cable == null)
                Warnings.Add("Виртуальный кабель не найден — собеседники не услышат звуки. Установите VB-Cable (бесплатно) и перезапустите программу.");
            else
            {
                var cableDev = outs.First(d => d.Index == cable.Value);
                // Эксклюзивный режим: поток в кабель идёт мимо общего микшера Windows, поэтому его не захватывает
                // «звук приложений» в демонстрации экрана Discord (иначе зрители слышат ваш сырой микрофон и своё эхо).
                if (S.CableExclusive) _cableOut = OpenExclusive(cableDev);
                _cableOut ??= OpenOut(cable.Value, Bus.Cable, "Виртуальный кабель");
                if (_cableOut != null) CableName = cableDev.Display;
            }
            }

            // --- наушники
            if (S.MonitorEnabled)
            {
                int? mon = Devices.Find(outs, S.MonitorDevice);
                if (mon == null)
                {
                    Warnings.Add($"Наушники «{S.MonitorDevice}» не найдены — использую устройство по умолчанию.");
                    mon = -1;
                }
                bool sameAsCable = cable != null && (mon == cable ||
                                   (mon == -1 && Devices.IsCable(Devices.DefaultOutputName())));
                if (sameAsCable)
                    Warnings.Add("Устройство вывода по умолчанию — это сам кабель. Выберите в настройках реальные наушники/колонки.");
                else
                {
                    _monOut = OpenOut(mon.Value, Bus.Monitor, "Наушники");
                    if (_monOut != null)
                        MonitorName = mon == -1 ? "По умолчанию" : outs.First(d => d.Index == mon.Value).Display;
                }
            }

            // --- микрофон
            if (ins.Count == 0)
                Warnings.Add("Микрофон не найден — в откат пишется только звук ПК и приложений.");
            else
            {
                int? mic = Devices.Find(ins, S.MicDevice);
                if (mic == null)
                {
                    Warnings.Add($"Микрофон «{S.MicDevice}» не найден — использую микрофон по умолчанию.");
                    mic = -1;
                }
                // Если микрофон Windows по умолчанию — сам кабель («сразу в микрофон» или так настроено),
                // слушать «по умолчанию» нельзя: звуки пошли бы по кругу. Берём настоящий микрофон.
                if (mic == -1 && (MicOverride.Active || MicOverride.IsCableCapture(Devices.DefaultCaptureName())))
                {
                    string saved = S.MicOverrideSavedName;
                    var real = (saved.Length > 0
                                   ? ins.FirstOrDefault(d => d.Display == saved || saved.StartsWith(d.Name, StringComparison.OrdinalIgnoreCase))
                                   : null)
                               ?? ins.FirstOrDefault(d => !MicOverride.IsCableCapture(d.Display) && !MicOverride.IsCableCapture(d.Name));
                    mic = real?.Index;
                    if (real == null) Warnings.Add("Не найден настоящий микрофон (кроме виртуального кабеля). Выберите его в настройках.");
                }
                else if (mic >= 0 && ins.First(d => d.Index == mic).Display is var picked && MicOverride.IsCableCapture(picked))
                {
                    Warnings.Add("В качестве микрофона выбран сам виртуальный кабель — звуки пойдут по кругу. Выберите настоящий микрофон.");
                }
                if (mic != null)
                try
                {
                    _in = new WaveInEvent
                    {
                        DeviceNumber = mic.Value,
                        WaveFormat = new WaveFormat(SampleRate, 16, 1),
                        BufferMilliseconds = 20,
                        NumberOfBuffers = 4,
                    };
                    _in.DataAvailable += OnMicData;
                    _in.RecordingStopped += (_, e) =>
                    {
                        if (e.Exception != null) { _in = null; Replay.SwitchToClock(); DeviceLost?.Invoke(); }
                    };
                    _in.StartRecording();
                    MicName = mic == -1 ? "По умолчанию" : ins.First(d => d.Index == mic.Value).Display;
                }
                catch (Exception ex)
                {
                    Errors.Add($"Микрофон: {ex.Message}");
                    try { _in?.Dispose(); } catch { }
                    _in = null;
                }
            }

            // --- откат: микрофон задаёт такт, плюс весь звук ПК и выбранные приложения
            Replay.Start(micDriven: _in != null);
            Errors.AddRange(Replay.Errors);
            Warnings.AddRange(Replay.Warnings);
        }

        IWavePlayer? OpenExclusive(AudioDevice dev)
        {
            CableExclusive = false;
            WasapiOut? w = null;
            try
            {
                using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                var mm = en.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active)
                           .FirstOrDefault(d => d.FriendlyName == dev.Display || d.FriendlyName.StartsWith(dev.Name, StringComparison.OrdinalIgnoreCase));
                if (mm == null) throw new InvalidOperationException("устройство не найдено в Core Audio");
                w = new WasapiOut(mm, NAudio.CoreAudioApi.AudioClientShareMode.Exclusive, true, Math.Clamp(S.LatencyMs / 2, 20, 60));
                w.Init(new SampleToWaveProvider16(new BusProvider(this, Bus.Cable)));
                w.PlaybackStopped += (_, e) =>
                {
                    if (e.Exception == null) return;
                    _cableOut = null;
                    lock (_vlock) foreach (var v in _voices) v.Kill(Bus.Cable);
                    DeviceLost?.Invoke();
                };
                w.Play();
                CableExclusive = true;
                return w;
            }
            catch (Exception ex)
            {
                try { w?.Dispose(); } catch { }
                Warnings.Add("Не удалось занять кабель в эксклюзивном режиме — эфир может попадать в звук демонстрации экрана Discord. " +
                             "Проверьте: Панель звука → CABLE Input → Свойства → Дополнительно → «Разрешить приложениям монопольный режим». (" + ex.Message + ")");
                return null;
            }
        }

        IWavePlayer? OpenOut(int device, Bus bus, string label)
        {
            WaveOutEvent? w = null;
            try
            {
                w = new WaveOutEvent { DeviceNumber = device, DesiredLatency = S.LatencyMs, NumberOfBuffers = 3 };
                w.Init(new SampleToWaveProvider16(new BusProvider(this, bus)));
                w.PlaybackStopped += (_, e) =>
                {
                    if (e.Exception == null) return;
                    if (bus == Bus.Cable) _cableOut = null; else _monOut = null;
                    lock (_vlock) foreach (var v in _voices) v.Kill(bus);
                    DeviceLost?.Invoke();
                };
                w.Play();
                return w;
            }
            catch (Exception ex)
            {
                Errors.Add($"{label}: {ex.Message}");
                try { w?.Dispose(); } catch { }
                return null;
            }
        }

        public void Stop()
        {
            StopFeed();
            Hooks.Stop();
            var i = _in; _in = null;
            Replay.Stop();
            var c = _cableOut; _cableOut = null;
            var m = _monOut; _monOut = null;
            try { i?.StopRecording(); i?.Dispose(); } catch { }
            try { c?.Stop(); c?.Dispose(); } catch { }
            try { m?.Stop(); m?.Dispose(); } catch { }
            lock (_vlock) _voices.Clear();
            MicName = CableName = MonitorName = "";
        }

        public void Dispose()
        {
            Stop();
            Replay.Dispose();
        }

        // ================================================================ потоки
        sealed class BusProvider : ISampleProvider
        {
            readonly AudioEngine _e;
            readonly Bus _bus;
            public BusProvider(AudioEngine e, Bus bus) { _e = e; _bus = bus; }
            public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 2);
            public int Read(float[] buffer, int offset, int count) => _e.Render(_bus, buffer, offset, count);
        }

        static void Ensure(ref float[] a, int n)
        {
            if (a.Length < n) a = new float[n * 2];
        }

        int Render(Bus bus, float[] buffer, int offset, int count)
        {
            try
            {
                int frames = count / 2;
                ref float[] mix = ref _mix[(int)bus];
                Ensure(ref mix, count);
                Array.Clear(mix, 0, count);

                Voice[] voices;
                lock (_vlock) voices = _voices.ToArray();
                bool active = false;
                foreach (var v in voices)
                    if (v.RenderAdd(bus, mix, frames) && !v.Stopping) active = true;
                lock (_vlock) _voices.RemoveAll(v => v.Finished);

                float peak = 0;
                if (bus == Bus.Inject)
                {
                    // прямо в микрофоны: только звуки (голос уже есть в самом микрофоне)
                    _injectActive = active;
                    float vol = S.ToOthersVolume;
                    for (int i = 0; i < count; i++)
                    {
                        float x = Math.Clamp(mix[i] * vol, -1f, 1f);
                        buffer[offset + i] = x;
                        float a = Math.Abs(x);
                        if (a > peak) peak = a;
                    }
                    if (peak > _peakCable) _peakCable = peak;
                }
                else if (bus == Bus.Cable)
                {
                    Ensure(ref _micTmp, frames);
                    _fifo.Read(_micTmp, frames, SampleRate / 10);
                    bool addMic = S.MicPassthrough && !(S.MuteMicWhilePlaying && active);
                    float vol = S.ToOthersVolume;
                    for (int i = 0; i < frames; i++)
                    {
                        float m = addMic ? _micTmp[i] : 0f;
                        float l = Math.Clamp(mix[2 * i] * vol + m, -1f, 1f);
                        float r = Math.Clamp(mix[2 * i + 1] * vol + m, -1f, 1f);
                        buffer[offset + 2 * i] = l;
                        buffer[offset + 2 * i + 1] = r;
                        float a = Math.Max(Math.Abs(l), Math.Abs(r));
                        if (a > peak) peak = a;
                    }
                    if (peak > _peakCable) _peakCable = peak;
                }
                else
                {
                    float vol = S.MonitorVolume;
                    for (int i = 0; i < count; i++)
                    {
                        float x = Math.Clamp(mix[i] * vol, -1f, 1f);
                        buffer[offset + i] = x;
                        float a = Math.Abs(x);
                        if (a > peak) peak = a;
                    }
                    if (peak > _peakMon) _peakMon = peak;
                }
                return count;
            }
            catch
            {
                Array.Clear(buffer, offset, count);
                return count;
            }
        }

        void OnMicData(object? sender, WaveInEventArgs e)
        {
            int n = e.BytesRecorded / 2;
            Ensure(ref _inTmp, n);
            float g = S.MicGain, peak = 0;
            var b = e.Buffer;
            for (int i = 0; i < n; i++)
            {
                short s = (short)(b[2 * i] | (b[2 * i + 1] << 8));
                float v = Math.Clamp(s / 32768f * g, -1f, 1f);
                _inTmp[i] = v;
                float a = Math.Abs(v);
                if (a > peak) peak = a;
            }
            Replay.ClockTick(_inTmp, n);
            if (_cableOut != null) _fifo.Write(_inTmp, n);
            if (peak > _peakIn) _peakIn = peak;
        }

        public (float mic, float cable, float monitor, float system) TakeLevels()
        {
            var r = (_peakIn, _peakCable, _peakMon, Replay.TakeSystemPeak());
            _peakIn = _peakCable = _peakMon = 0;
            return r;
        }

        // ================================================================ воспроизведение
        public float[] Load(string path)
        {
            lock (_cacheLock)
            {
                if (_cache.TryGetValue(path, out var node))
                {
                    _lru.Remove(node);
                    _lru.AddFirst(node);
                    return node.Value.data;
                }
            }
            var data = AudioLoader.Decode(path, SampleRate);
            lock (_cacheLock)
            {
                if (!_cache.ContainsKey(path))
                {
                    _cache[path] = _lru.AddFirst((path, data));
                    _cacheBytes += data.LongLength * 4;
                    while (_cacheBytes > CacheLimitBytes && _lru.Count > 1)
                    {
                        var last = _lru.Last!;
                        _lru.RemoveLast();
                        _cache.Remove(last.Value.key);
                        _cacheBytes -= last.Value.data.LongLength * 4;
                    }
                }
            }
            return data;
        }

        public void Forget(string path)
        {
            lock (_cacheLock)
            {
                if (_cache.TryGetValue(path, out var node))
                {
                    _lru.Remove(node);
                    _cache.Remove(path);
                    _cacheBytes -= node.Value.data.LongLength * 4;
                }
            }
        }

        /// <summary>Запускает звук. false — если нет ни одного активного выхода.</summary>
        public bool Play(string key, float[] stereo, float gain = 1f, bool loop = false, bool toCable = true, bool toMonitor = true)
        {
            bool c = toCable && _cableOut != null;
            bool inj = toCable && _feedRun;
            bool m = toMonitor && _monOut != null;
            if (!c && !m && !inj) return false;
            lock (_vlock) _voices.Add(new Voice(key, stereo, gain, loop, c, m, inj));
            return true;
        }

        // ================================================================ прямо в микрофоны (модуль APO)
        readonly MicFeed _feed = new();
        Thread? _feedThread;
        volatile bool _feedRun;
        volatile bool _injectActive;
        float[] _feedBuf = new float[9600 * 2];

        public bool InjectMode => S.OutputMode == "mic";
        /// <summary>Для тестов: другой путь к файлу связи.</summary>
        public static string? FeedPathOverride { get; set; }
        /// <summary>Связь с модулем открыта (файл связи есть).</summary>
        public bool InjectConnected => _feedRun && _feed.IsOpen;
        /// <summary>Модуль прямо сейчас обрабатывает звук хотя бы одного микрофона (кто-то его слушает).</summary>
        public bool InjectAlive => InjectConnected && _feed.ApoAlive;
        public int InjectStreams => _feed.ApoInstances;
        /// <summary>Приложение слушает микрофон, но открыло его ещё до подключения PulsePad — нужно перезайти в голосовой канал.</summary>
        public bool InjectStale => InjectConnected && !InjectAlive && _feed.ApoInstances > 0;
        public string InjectError => _feed.LastError;

        [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern int timeBeginPeriod(int ms);
        [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern int timeEndPeriod(int ms);

        void StartFeed()
        {
            _feedRun = true;
            _feedThread = new Thread(FeedLoop) { IsBackground = true, Name = "PulsePad mic feed", Priority = ThreadPriority.Highest };
            _feedThread.Start();
        }

        void StopFeed()
        {
            _feedRun = false;
            try { _feedThread?.Join(500); } catch { }
            _feedThread = null;
            _feed.Dispose();
        }

        void FeedLoop()
        {
            try { timeBeginPeriod(1); } catch { }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            long written = 0;
            while (_feedRun)
            {
                try
                {
                    if (!_feed.IsOpen)
                    {
                        if (!_feed.TryOpen(FeedPathOverride)) { Thread.Sleep(1000); continue; }
                        sw.Restart();
                        written = 0;
                    }
                    long due = (long)(sw.Elapsed.TotalSeconds * SampleRate);
                    if (due - written > SampleRate / 5) written = due - SampleRate / 50;   // поток притормозил — не догоняем рывком
                    int n = (int)Math.Min(due - written, 4800);
                    if (n > 0)
                    {
                        Render(Bus.Inject, _feedBuf, 0, n * 2);
                        lock (_vlock) _voices.RemoveAll(v => v.Finished);
                        _feed.Write(_feedBuf, n);
                        written += n;
                        _feed.SetMuteMic(!S.MicPassthrough || (S.MuteMicWhilePlaying && _injectActive));
                    }
                    else _feed.Touch();
                }
                catch { }
                Thread.Sleep(2);
            }
            try { timeEndPeriod(1); } catch { }
        }

        public void StopKey(string key)
        {
            lock (_vlock) foreach (var v in _voices) if (v.Key == key) v.Stopping = true;
        }

        public void StopAll()
        {
            lock (_vlock) foreach (var v in _voices) v.Stopping = true;
        }

        /// <summary>Пауза/продолжение звука (плеер).</summary>
        public void SetPaused(string key, bool paused)
        {
            lock (_vlock) foreach (var v in _voices) if (v.Key == key && !v.Stopping) v.Paused = paused;
        }

        public bool IsPaused(string key)
        {
            lock (_vlock) return _voices.Any(v => v.Key == key && v.Paused && !v.Stopping && !v.Finished);
        }

        /// <summary>Перемотать звук (0…1).</summary>
        public void Seek(string key, double fraction)
        {
            lock (_vlock) foreach (var v in _voices) if (v.Key == key && !v.Stopping) v.Seek(fraction);
        }

        public bool IsPlaying(string key)
        {
            lock (_vlock) return _voices.Any(v => v.Key == key && !v.Stopping && !v.Finished);
        }

        public Dictionary<string, double> ProgressMap()
        {
            var d = new Dictionary<string, double>();
            lock (_vlock)
                foreach (var v in _voices)
                    if (!v.Stopping && !v.Finished) d[v.Key] = v.Progress;
            return d;
        }

    }
}
