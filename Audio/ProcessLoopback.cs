using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace DazzlePad.Audio
{
    /// <summary>
    /// Захват звука одного приложения (и его дочерних процессов) — как «Захват звука приложения» в OBS.
    /// Windows 10 версии 2004 (сборка 19041) и новее.
    /// </summary>
    public sealed class ProcessLoopbackCapture : IDisposable
    {
        public static readonly WaveFormat Format = new(48000, 16, 2);

        public int ProcessId { get; }
        public event Action<byte[], int>? DataAvailable;
        public event Action<Exception>? Failed;

        AudioClient? _client;
        AudioCaptureClient? _capture;
        EventWaitHandle? _event;
        Thread? _thread;
        volatile bool _running;

        readonly bool _exclude;

        /// <param name="exclude">true — наоборот: весь звук компьютера, КРОМЕ этого процесса.</param>
        public ProcessLoopbackCapture(int processId, bool exclude = false)
        {
            ProcessId = processId;
            _exclude = exclude;
        }

        // ---------------------------------------------------------------- COM
        [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IActivateAudioInterfaceCompletionHandler
        {
            void ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation);
        }

        [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IActivateAudioInterfaceAsyncOperation
        {
            void GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
        }

        [ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAgileObject { }

        [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = false)]
        static extern void ActivateAudioInterfaceAsync(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
            [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
            IntPtr activationParams,
            IActivateAudioInterfaceCompletionHandler completionHandler,
            out IActivateAudioInterfaceAsyncOperation activationOperation);

        sealed class Handler : IActivateAudioInterfaceCompletionHandler, IAgileObject
        {
            public readonly ManualResetEventSlim Done = new(false);
            public int Hr = -1;
            public object? Result;

            public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation op)
            {
                try
                {
                    op.GetActivateResult(out Hr, out var obj);
                    Result = obj;
                }
                catch (Exception ex) { Hr = ex.HResult; }
                finally { Done.Set(); }
            }
        }

        const string VirtualDevice = "VAD\\Process_Loopback";
        static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");

        /// <summary>Запуск. Вызывать не из UI-потока: ждёт активации до 5 секунд.</summary>
        public void Start()
        {
            // AUDIOCLIENT_ACTIVATION_PARAMS { ActivationType = PROCESS_LOOPBACK, TargetProcessId, Mode = INCLUDE_TREE | EXCLUDE_TREE }
            IntPtr prm = Marshal.AllocHGlobal(12);
            // PROPVARIANT { vt = VT_BLOB, blob = { cbSize, pBlobData } }
            int pvSize = IntPtr.Size == 8 ? 24 : 16;
            IntPtr pv = Marshal.AllocHGlobal(pvSize);
            var handler = new Handler();
            try
            {
                Marshal.WriteInt32(prm, 0, 1);
                Marshal.WriteInt32(prm, 4, ProcessId);
                Marshal.WriteInt32(prm, 8, _exclude ? 1 : 0);
                for (int i = 0; i < pvSize; i++) Marshal.WriteByte(pv, i, 0);
                Marshal.WriteInt16(pv, 0, 65);                         // VT_BLOB
                Marshal.WriteInt32(pv, 8, 12);                         // cbSize
                Marshal.WriteIntPtr(pv, IntPtr.Size == 8 ? 16 : 12, prm);

                ActivateAudioInterfaceAsync(VirtualDevice, IID_IAudioClient, pv, handler, out var op);
                if (!handler.Done.Wait(5000)) throw new TimeoutException("Windows не ответила на запрос захвата приложения");
                GC.KeepAlive(op);
                if (handler.Hr != 0) Marshal.ThrowExceptionForHR(handler.Hr);
            }
            finally
            {
                Marshal.FreeHGlobal(pv);
                Marshal.FreeHGlobal(prm);
            }

            var iac = (NAudio.CoreAudioApi.Interfaces.IAudioClient)handler.Result!;
            _client = new AudioClient(iac);
            _client.Initialize(AudioClientShareMode.Shared,
                AudioClientStreamFlags.Loopback | AudioClientStreamFlags.EventCallback |
                AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality,
                2_000_000, 0, Format, Guid.Empty);
            _event = new EventWaitHandle(false, EventResetMode.AutoReset);
            _client.SetEventHandle(_event.SafeWaitHandle.DangerousGetHandle());
            _capture = _client.AudioCaptureClient;
            _client.Start();
            _running = true;
            _thread = new Thread(Loop) { IsBackground = true, Name = $"PulsePad app capture {ProcessId}", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        void Loop()
        {
            int frameBytes = Format.BlockAlign;
            var buf = new byte[48000 * frameBytes];
            try
            {
                while (_running)
                {
                    _event!.WaitOne(100);
                    int packet = _capture!.GetNextPacketSize();
                    while (packet > 0 && _running)
                    {
                        IntPtr ptr = _capture.GetBuffer(out int frames, out var flags);
                        int bytes = frames * frameBytes;
                        if (buf.Length < bytes) buf = new byte[bytes * 2];
                        if ((flags & AudioClientBufferFlags.Silent) != 0) Array.Clear(buf, 0, bytes);
                        else Marshal.Copy(ptr, buf, 0, bytes);
                        _capture.ReleaseBuffer(frames);
                        DataAvailable?.Invoke(buf, bytes);
                        packet = _capture.GetNextPacketSize();
                    }
                }
            }
            catch (Exception ex)
            {
                if (_running) Failed?.Invoke(ex);
            }
        }

        public void Dispose()
        {
            _running = false;
            try { _thread?.Join(500); } catch { }
            try { _client?.Stop(); } catch { }
            try { _client?.Dispose(); } catch { }
            try { _event?.Dispose(); } catch { }
            _client = null;
        }
    }

    /// <summary>Поиск процессов: какие приложения сейчас играют звук, корневой процесс по имени.</summary>
    public static class AppFinder
    {
        public sealed record AppEntry(string Name, string Title, bool PlayingAudio);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PROCESSENTRY32W
        {
            public uint dwSize, cntUsage, th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID, cntThreads, th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W e);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W e);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        /// <summary>Снимок процессов: pid → (родитель, имя без .exe).</summary>
        static Dictionary<int, (int parent, string name)> Snapshot()
        {
            var res = new Dictionary<int, (int, string)>();
            IntPtr snap = CreateToolhelp32Snapshot(0x2, 0);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return res;
            try
            {
                var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
                if (Process32FirstW(snap, ref e))
                {
                    do res[(int)e.th32ProcessID] = ((int)e.th32ParentProcessID, Path.GetFileNameWithoutExtension(e.szExeFile));
                    while (Process32NextW(snap, ref e));
                }
            }
            finally { CloseHandle(snap); }
            return res;
        }

        /// <summary>Корневой процесс приложения (у Discord/Chrome много процессов — берём верхний, захват включает дочерние).</summary>
        public static int FindRootPid(string name)
        {
            var snap = Snapshot();
            int self = Environment.ProcessId;
            var matches = snap.Where(p => p.Key != self && string.Equals(p.Value.name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0) return 0;
            foreach (var m in matches)
            {
                int parent = m.Value.parent;
                if (!snap.TryGetValue(parent, out var pp) || !string.Equals(pp.name, name, StringComparison.OrdinalIgnoreCase))
                    return m.Key;
            }
            return matches[0].Key;
        }

        /// <summary>
        /// Приложения, которые прямо сейчас играют звук (активные звуковые сессии на всех устройствах вывода).
        /// Имена — из снимка процессов, сами процессы не открываем.
        /// </summary>
        public static List<string> AudioApps()
        {
            var res = new List<string>();
            var snap = Snapshot();
            int self = Environment.ProcessId;
            try
            {
                using var en = new MMDeviceEnumerator();
                foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    try
                    {
                        var sessions = dev.AudioSessionManager.Sessions;
                        for (int i = 0; i < sessions.Count; i++)
                        {
                            try
                            {
                                var ses = sessions[i];
                                if (ses.State != NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive) continue;
                                int pid = (int)ses.GetProcessID;
                                if (pid == 0 || pid == self || !snap.TryGetValue(pid, out var info)) continue;
                                // дочерний процесс (вкладка браузера, звук Discord) — пишем под именем приложения
                                string name = info.name;
                                if (name is "audiodg" or "System" or "svchost" || name.Equals("PulsePad", StringComparison.OrdinalIgnoreCase)) continue;
                                if (!res.Contains(name, StringComparer.OrdinalIgnoreCase)) res.Add(name);
                            }
                            catch { }
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return res;
        }

        public static bool IsAlive(int pid, string name)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                return !p.HasExited && string.Equals(p.ProcessName, name, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>Приложения для выбора: сначала те, что сейчас играют звук, потом остальные с окнами.</summary>
        public static List<AppEntry> ListApps()
        {
            var playing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var en = new MMDeviceEnumerator();
                foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    try
                    {
                        var sessions = dev.AudioSessionManager.Sessions;
                        for (int i = 0; i < sessions.Count; i++)
                        {
                            try
                            {
                                uint pid = sessions[i].GetProcessID;
                                if (pid == 0) continue;
                                using var p = Process.GetProcessById((int)pid);
                                playing.Add(p.ProcessName);
                            }
                            catch { }
                        }
                    }
                    catch { }
                }
            }
            catch { }

            var self = Process.GetCurrentProcess().ProcessName;
            var result = new Dictionary<string, AppEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    string name = p.ProcessName;
                    if (string.Equals(name, self, StringComparison.OrdinalIgnoreCase) || name is "Idle" or "System" or "audiodg") continue;
                    bool hasWindow = p.MainWindowHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(p.MainWindowTitle);
                    bool audio = playing.Contains(name);
                    if (!hasWindow && !audio) continue;
                    string title = Describe(p) ?? (hasWindow ? p.MainWindowTitle : name);
                    if (!result.TryGetValue(name, out var cur) || (cur.Title == name && title != name))
                        result[name] = new AppEntry(name, title, audio);
                }
                catch { }
                finally { p.Dispose(); }
            }
            return result.Values.OrderByDescending(a => a.PlayingAudio).ThenBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        static string? Describe(Process p)
        {
            try
            {
                var d = p.MainModule?.FileVersionInfo.FileDescription;
                return string.IsNullOrWhiteSpace(d) ? null : d.Trim();
            }
            catch { return null; }
        }
    }
}
