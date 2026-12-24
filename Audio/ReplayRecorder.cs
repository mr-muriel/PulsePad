using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using DazzlePad.Core;

namespace DazzlePad.Audio
{
    /// <summary>Что включить в откат: галочки «мой микрофон», «весь звук ПК» и отдельные приложения.</summary>
    public sealed record ReplayPick(bool Mic, bool System, IReadOnlyList<string> Apps)
    {
        public bool Any => Mic || System || Apps.Count > 0;
    }

    /// <summary>Auto — найдено само (играло звук), Heard — в буфере есть его звук.</summary>
    public sealed record AppSourceStatus(string Name, bool Running, float Peak, string Error, bool Auto = false, bool Heard = false);

    /// <summary>
    /// Буфер отката. Каждый источник пишется в свой кольцевой буфер в ОДНОМ общем такте
    /// (такт задаёт микрофон, а если его нет — внутренний таймер), поэтому все дорожки
    /// совпадают по времени и их можно свободно складывать галочками.
    /// </summary>
    public sealed class ReplayRecorder : IDisposable
    {
        const int SR = AudioEngine.SampleRate;

        sealed class Source
        {
            public string Name = "";
            public RingBuffer Ring = null!;
            public readonly Fifo Fifo = new(SR);
            public WaveFormat? Format;
            public LinearResampler? Resampler;
            public IDisposable? Capture;
            public int Pid;
            public bool Auto;                         // найдено само, а не добавлено руками
            public long LastSoundTicks;               // UTC, когда последний раз было слышно (не тишина)
            public float Peak;
            public string Error = "";
            float[] _mono = new float[4096];
            float[] _rs = new float[4096];

            public void Feed(byte[] b, int byteCount)
            {
                var wf = Format;
                var rsr = Resampler;
                if (wf == null || rsr == null) return;
                int ch = Math.Max(1, wf.Channels), bytes = wf.BitsPerSample / 8;
                if (bytes == 0) return;
                int frames = byteCount / (bytes * ch);
                if (_mono.Length < frames) _mono = new float[frames * 2];
                float peak = 0;
                for (int f = 0; f < frames; f++)
                {
                    float sum = 0;
                    for (int c = 0; c < ch; c++)
                    {
                        int o = (f * ch + c) * bytes;
                        sum += bytes switch
                        {
                            4 => BitConverter.ToSingle(b, o),
                            2 => (short)(b[o] | (b[o + 1] << 8)) / 32768f,
                            3 => ((b[o] << 8) | (b[o + 1] << 16) | (b[o + 2] << 24)) / 2147483648f,
                            _ => 0f,
                        };
                    }
                    float v = Math.Clamp(sum / ch, -1f, 1f);
                    _mono[f] = v;
                    float a = Math.Abs(v);
                    if (a > peak) peak = a;
                }
                int n = rsr.Process(_mono, frames, ref _rs);
                Fifo.Write(_rs, n);
                if (peak > Peak) Peak = peak;
                if (peak > 0.003f) LastSoundTicks = DateTime.UtcNow.Ticks;
            }
        }

        readonly AppSettings S;
        int _ringSec;
        public RingBuffer MicRing { get; private set; }
        Source? _sys;
        volatile Source[] _apps = Array.Empty<Source>();
        readonly object _sync = new();
        float[] _tmp = new float[4096];
        float[] _zeros = new float[4096];

        Thread? _clock;
        volatile bool _clockRun;
        bool _started;
        Timer? _watcher;
        MMDeviceEnumerator? _en;

        public List<string> Errors { get; } = new();
        public List<string> Warnings { get; } = new();
        public string SystemName { get; private set; } = "";
        public static bool AppCaptureSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);

        public event Action? SourcesChanged;
        public event Action? DeviceLost;

        public ReplayRecorder(AppSettings s)
        {
            S = s;
            _ringSec = S.ReplayBufferSec;
            MicRing = new RingBuffer(SR * _ringSec);
        }

        // ================================================================ запуск
        public void Start(bool micDriven)
        {
            Stop();
            Errors.Clear();
            Warnings.Clear();
            if (_ringSec != S.ReplayBufferSec)
            {
                _ringSec = S.ReplayBufferSec;
                MicRing = new RingBuffer(SR * _ringSec);
                if (_sys != null) _sys.Ring = new RingBuffer(SR * _ringSec);
                foreach (var a in _apps) a.Ring = new RingBuffer(SR * _ringSec);
            }
            _started = true;
            if (!micDriven) StartClock();
            StartSystem();
            if ((S.ReplayApps.Count > 0 || S.ReplayAutoApps) && !AppCaptureSupported)
                Warnings.Add("Захват отдельных приложений работает на Windows 10 версии 2004 и новее.");
            SyncApps();
            _watcher = new Timer(_ => { try { SyncApps(); } catch { } }, null, 2500, 2500);
        }

        public void Stop()
        {
            _started = false;
            _watcher?.Dispose();
            _watcher = null;
            StopClock();
            lock (_sync)
            {
                if (_sys?.Capture is WasapiLoopbackCapture c) { try { c.StopRecording(); } catch { } }
                try { _sys?.Capture?.Dispose(); } catch { }
                if (_sys != null) _sys.Capture = null;
                foreach (var a in _apps)
                {
                    try { a.Capture?.Dispose(); } catch { }
                    a.Capture = null;
                    a.Pid = 0;
                }
            }
            SystemName = "";
        }

        public void Dispose()
        {
            Stop();
            try { _en?.Dispose(); } catch { }
        }

        /// <summary>Если микрофон отвалился — такт переходит на внутренний таймер.</summary>
        public void SwitchToClock()
        {
            if (_started && !_clockRun) StartClock();
        }

        void StartClock()
        {
            _clockRun = true;
            _clock = new Thread(() =>
            {
                var sw = Stopwatch.StartNew();
                long done = 0;
                while (_clockRun)
                {
                    Thread.Sleep(10);
                    long due = (long)(sw.Elapsed.TotalSeconds * SR);
                    int n = (int)Math.Min(due - done, SR);
                    if (n <= 0) continue;
                    ClockTick(null, n);
                    done += n;
                }
            }) { IsBackground = true, Name = "PulsePad replay clock" };
            _clock.Start();
        }

        void StopClock()
        {
            _clockRun = false;
            try { _clock?.Join(300); } catch { }
            _clock = null;
        }

        // ---------------------------------------------------------------- весь звук ПК
        void StartSystem()
        {
            _sys ??= new Source { Name = "system", Ring = new RingBuffer(SR * _ringSec) };
            var src = _sys;
            if (!S.ReplayOwnSounds && AppCaptureSupported)
            {
                // «весь звук ПК» без звуков самого PulsePad: включённый мем не попадёт в следующий откат
                ProcessLoopbackCapture? own = null;
                try
                {
                    own = new ProcessLoopbackCapture(Environment.ProcessId, exclude: true);
                    var c = own;
                    src.Format = ProcessLoopbackCapture.Format;
                    src.Resampler = new LinearResampler(ProcessLoopbackCapture.Format.SampleRate, SR);
                    own.DataAvailable += (b, n) => src.Feed(b, n);
                    own.Failed += _ => { if (src.Capture == c) { src.Capture = null; DeviceLost?.Invoke(); } };
                    own.Start();
                    src.Capture = own;
                    SystemName = "Весь звук, кроме PulsePad";
                    return;
                }
                catch (Exception ex)
                {
                    try { own?.Dispose(); } catch { }
                    Warnings.Add("Не удалось исключить звуки PulsePad из записи, пишется весь звук ПК. (" + ex.Message + ")");
                }
            }
            try
            {
                _en ??= new MMDeviceEnumerator();
                MMDevice? dev = null;
                if (S.SystemDevice.Length > 0)
                {
                    foreach (var d in _en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                        if (d.FriendlyName == S.SystemDevice) { dev = d; break; }
                    if (dev == null) Warnings.Add($"Устройство «{S.SystemDevice}» не найдено — «весь звук ПК» пишется с устройства по умолчанию.");
                }
                dev ??= _en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                if (Devices.IsCable(dev.FriendlyName))
                    Warnings.Add("Устройство вывода по умолчанию в Windows — виртуальный кабель. Поставьте по умолчанию свои наушники, иначе «весь звук ПК» будет пустым.");

                var cap = new WasapiLoopbackCapture(dev);
                src.Format = cap.WaveFormat;
                src.Resampler = new LinearResampler(cap.WaveFormat.SampleRate, SR);
                cap.DataAvailable += (_, e) => src.Feed(e.Buffer, e.BytesRecorded);
                cap.RecordingStopped += (_, e) =>
                {
                    if (e.Exception != null && src.Capture == cap) { src.Capture = null; DeviceLost?.Invoke(); }
                };
                src.Capture = cap;
                cap.StartRecording();
                SystemName = dev.FriendlyName;
            }
            catch (Exception ex)
            {
                Errors.Add($"Весь звук ПК: {ex.Message}");
                try { src.Capture?.Dispose(); } catch { }
                src.Capture = null;
            }
        }

        /// <summary>Заново открыть «весь звук ПК» (поменялась галочка «Звуки PulsePad»). Буфер сохраняется. Не из UI-потока.</summary>
        public void RestartSystem()
        {
            lock (_sync)
            {
                if (!_started) return;
                var old = _sys?.Capture;
                if (_sys != null) _sys.Capture = null;
                if (old is WasapiLoopbackCapture c) { try { c.StopRecording(); } catch { } }
                try { old?.Dispose(); } catch { }
                StartSystem();
            }
        }

        // ---------------------------------------------------------------- приложения
        /// <summary>Следит за выбранными приложениями: запускает захват, когда приложение появилось,
        /// и перезапускает, если оно перезапустилось. Вызывается раз в 2.5 с.</summary>
        public void SyncApps()
        {
            bool changed = false;
            lock (_sync)
            {
                if (!_started) return;
                var manual = S.ReplayApps.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var wanted = manual.ToList();
                var old = _apps.ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
                var autoNow = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (S.ReplayAutoApps && AppCaptureSupported)
                {
                    // всё, что сейчас играет звук, — само на свою дорожку
                    foreach (var name in AppFinder.AudioApps())
                        if (!manual.Contains(name, StringComparer.OrdinalIgnoreCase) && !S.ReplayAutoIgnore.Contains(name, StringComparer.OrdinalIgnoreCase))
                            autoNow.Add(name);
                    // уже найденные держим, пока приложение живо или его звук ещё в буфере
                    long keep = DateTime.UtcNow.AddSeconds(-_ringSec - 5).Ticks;
                    foreach (var o in old.Values.Where(o => o.Auto && !manual.Contains(o.Name, StringComparer.OrdinalIgnoreCase)
                                                            && !S.ReplayAutoIgnore.Contains(o.Name, StringComparer.OrdinalIgnoreCase)))
                        if (autoNow.Contains(o.Name) || (o.Pid > 0 && AppFinder.IsAlive(o.Pid, o.Name)) || o.LastSoundTicks > keep)
                            autoNow.Add(o.Name);
                    foreach (var n in autoNow.Take(MaxAutoApps)) wanted.Add(n);
                }
                var list = new List<Source>();
                foreach (var name in wanted)
                {
                    bool isAuto = !manual.Contains(name, StringComparer.OrdinalIgnoreCase);
                    if (!old.TryGetValue(name, out var src))
                    {
                        src = new Source { Name = name, Ring = new RingBuffer(SR * _ringSec), LastSoundTicks = 0 };
                        changed = true;
                    }
                    if (src.Auto != isAuto) changed = true;
                    src.Auto = isAuto;
                    list.Add(src);
                    if (src.Capture != null && AppFinder.IsAlive(src.Pid, name)) continue;
                    if (src.Capture != null)
                    {
                        try { src.Capture.Dispose(); } catch { }
                        src.Capture = null;
                        src.Pid = 0;
                        changed = true;
                    }
                    if (!AppCaptureSupported) { src.Error = "нужна Windows 10 2004+"; continue; }
                    int pid = AppFinder.FindRootPid(name);
                    if (pid == 0) { src.Error = ""; if (src.Pid != 0) { src.Pid = 0; changed = true; } continue; }
                    try
                    {
                        var cap = new ProcessLoopbackCapture(pid);
                        src.Format = ProcessLoopbackCapture.Format;
                        src.Resampler = new LinearResampler(ProcessLoopbackCapture.Format.SampleRate, SR);
                        var s2 = src;
                        cap.DataAvailable += (b, n) => s2.Feed(b, n);
                        cap.Failed += _ => s2.Pid = -1;   // перезапустим на следующем круге
                        cap.Start();
                        src.Capture = cap;
                        src.Pid = pid;
                        src.Error = "";
                        changed = true;
                    }
                    catch (Exception ex)
                    {
                        src.Error = ex.Message;
                    }
                }
                foreach (var gone in old.Values.Where(o => !list.Contains(o)))
                {
                    try { gone.Capture?.Dispose(); } catch { }
                    changed = true;
                }
                _apps = list.ToArray();
            }
            if (changed) SourcesChanged?.Invoke();
        }

        // ================================================================ такт
        /// <summary>Пишет n сэмплов во все буферы сразу. Вызывается из потока микрофона (или таймера).</summary>
        public void ClockTick(float[]? mic, int n)
        {
            if (!S.ReplayEnabled || n <= 0) return;
            if (mic != null) MicRing.Write(mic, n);
            else
            {
                if (_zeros.Length < n) _zeros = new float[n * 2];
                MicRing.Write(_zeros, n);
            }
            if (_tmp.Length < n) _tmp = new float[n * 2];
            var sys = _sys;
            if (sys != null) Pump(sys, n);
            foreach (var a in _apps) Pump(a, n);
        }

        void Pump(Source s, int n)
        {
            s.Fifo.Read(_tmp, n, SR / 4, SR / 20);
            s.Ring.Write(_tmp, n);
        }

        // ================================================================ чтение
        const int MaxAutoApps = 16;

        public ReplayPick DefaultPick() => new(
            S.ReplayMic,
            S.ReplaySystem,
            _apps.Select(a => a.Name).Concat(S.ReplayApps).Distinct(StringComparer.OrdinalIgnoreCase)
                 .Where(a => !S.ReplayAppsOff.Contains(a, StringComparer.OrdinalIgnoreCase)).ToList());

        public double FilledSec => (double)MicRing.Filled / SR;
        public double CapacitySec => (double)MicRing.Capacity / SR;
        public bool SystemRunning => _sys?.Capture != null;

        /// <summary>Последние seconds секунд (null — весь буфер) из отмеченных источников, сведённые в моно.
        /// Если отмечен «весь звук ПК», отдельные приложения не добавляются (они уже внутри — иначе было бы эхо).</summary>
        public float[] Get(double? seconds, ReplayPick pick)
        {
            int n = seconds == null ? MicRing.Filled : (int)(seconds.Value * SR);
            var parts = new List<float[]>();
            if (pick.Mic) parts.Add(MicRing.Last(n));
            if (pick.System)
            {
                if (_sys != null) parts.Add(_sys.Ring.Last(n));
            }
            else
            {
                foreach (var name in pick.Apps)
                {
                    var src = _apps.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (src != null) parts.Add(src.Ring.Last(n));
                }
            }
            return MixAligned(parts);
        }

        /// <summary>Все дорожки по отдельности (мой микрофон, весь звук ПК, каждое приложение) — одинаковой длины,
        /// выровненные по «сейчас». On — отмечена ли дорожка галочкой.</summary>
        public List<StemAudio> GetStems(double? seconds, ReplayPick pick)
        {
            int n = seconds == null ? MicRing.Filled : Math.Min((int)(seconds.Value * SR), MicRing.Filled);
            var list = new List<StemAudio> { new("mic", StemMix.TitleFor("mic"), Pad(MicRing.Last(n), n), pick.Mic) };
            var sys = _sys;
            if (sys != null && sys.Ring.Filled > 0)
                list.Add(new StemAudio("system", StemMix.TitleFor("system"), Pad(sys.Ring.Last(n), n), pick.System));
            foreach (var a in _apps)
                if (a.Ring.Filled > 0)
                {
                    var data = Pad(a.Ring.Last(n), n);
                    // найденное само и молчавшее весь кусок — лишняя дорожка, не сохраняем
                    if (a.Auto && Peak(data) < 0.003f) continue;
                    list.Add(new StemAudio("app:" + a.Name, a.Name, data, pick.Apps.Contains(a.Name, StringComparer.OrdinalIgnoreCase)));
                }
            return list;
        }

        static float Peak(float[] a)
        {
            float p = 0;
            foreach (var v in a) { float x = Math.Abs(v); if (x > p) p = x; }
            return p;
        }

        static float[] Pad(float[] a, int n)
        {
            if (a.Length >= n) return a;
            var r = new float[n];
            Array.Copy(a, 0, r, n - a.Length, a.Length);
            return r;
        }

        /// <summary>Складывает буферы, выровненные по концу («сейчас»).</summary>
        public static float[] MixAligned(IReadOnlyList<float[]> parts)
        {
            if (parts.Count == 0) return Array.Empty<float>();
            if (parts.Count == 1) return parts[0];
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

        public float TakeSystemPeak()
        {
            var s = _sys;
            if (s == null) return 0;
            float p = s.Peak;
            s.Peak = 0;
            return p;
        }

        /// <summary>Состояние выбранных приложений (для галочек): запущено ли, уровень звука, ошибка.</summary>
        public List<AppSourceStatus> AppStatus(bool takePeaks = true)
        {
            var res = new List<AppSourceStatus>();
            var apps = _apps;
            var byName = apps.ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
            long heard = DateTime.UtcNow.AddSeconds(-_ringSec).Ticks;
            foreach (var name in S.ReplayApps)
            {
                if (byName.TryGetValue(name, out var s))
                {
                    res.Add(new AppSourceStatus(name, s.Capture != null, s.Peak, s.Error, false, s.LastSoundTicks > heard));
                    if (takePeaks) s.Peak = 0;
                }
                else res.Add(new AppSourceStatus(name, false, 0, ""));
            }
            foreach (var s in apps.Where(a => a.Auto))
            {
                res.Add(new AppSourceStatus(s.Name, s.Capture != null, s.Peak, s.Error, true, s.LastSoundTicks > heard));
                if (takePeaks) s.Peak = 0;
            }
            return res;
        }
    }
}
