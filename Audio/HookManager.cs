using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using DazzlePad.Core;

namespace DazzlePad.Audio
{
    /// <summary>
    /// «Как Soundpad»: встраивает DazzleHook.dll в выбранные приложения (Discord, игры).
    /// Перехватчик внутри приложения подмешивает звуки PulsePad в то, что оно получает с микрофона.
    /// Раз в 2 секунды ищем запущенные процессы из списка и подключаемся к новым.
    /// </summary>
    public sealed class HookManager : IDisposable
    {
        public enum State { Waiting, Connected, NeedAdmin, Wow64, Failed }

        /// <summary>
        /// Игры и лаунчеры с античитом. Пока игра запускается, античит не любит, когда к ней подключаются —
        /// игра может не запуститься. Поэтому к ним подключаемся не сразу, а через GameDelaySec после запуска
        /// (как если бы PulsePad открыли уже после игры), и до этого их процесс вообще не трогаем.
        /// </summary>
        static readonly string[] AntiCheat =
        {
            "majestic", "gta5", "gtav", "playgtav", "ragemp", "altv", "fivem", "gta_sa", "samp", "crmp", "rodina", "arizona",
            "cs2", "csgo", "valorant", "vgc", "riotclient", "leagueclient", "league of legends", "fortnite", "easyanticheat", "eac",
            "battleye", "beservice", "r5apex", "pubg", "tslgame", "escapefromtarkov", "rainbowsix", "r6", "overwatch", "dota2",
            "warzone", "cod", "modernwarfare", "rust", "deadbydaylight", "apex", "faceit", "esea", "vanguard", "xigncode", "gameguard",
            "nprotect", "eft", "arena breakout", "deltaforce", "delta force", "thefinals", "marvelrivals", "warthunder", "aces",
        };

        public static bool IsAntiCheatGame(string processName)
        {
            string n = processName.ToLowerInvariant();
            if (n.EndsWith(".exe")) n = n[..^4];
            return AntiCheat.Any(a => n == a || (a.Length >= 5 && n.Contains(a)) || (a.Length == 4 && n.StartsWith(a)));
        }

        public sealed record AppStatus(string Name, State State, int Processes, string Detail);

        readonly AppSettings S;
        readonly object _lock = new();
        readonly Dictionary<int, (string name, State state, string detail, DateTime started)> _procs = new();
        Timer? _timer;
        string? _dll;
        public string LastError { get; private set; } = "";

        public HookManager(AppSettings s) { S = s; }

        public void Start()
        {
            if (_timer != null) return;
            OpenRoutes();
            _timer = new Timer(_ => Tick(), null, 300, 2000);
        }

        readonly Dictionary<int, DateTime> _retryAt = new();
        readonly Dictionary<int, DateTime> _firstSeen = new();
        bool _primed;   // первый обход после запуска PulsePad уже был

        public void Stop()
        {
            _timer?.Dispose();
            _timer = null;
        }

        public void Dispose() => Stop();

        // ------------------------------------------------------------------ куда играть: включение приложений на лету
        const uint RouteMagic = 0x54525A44;   // "DZRT", раскладка — dz::RouteTable в native/dzhook.h
        const int RouteMax = 1022, RouteSize = 4096;
        System.IO.MemoryMappedFiles.MemoryMappedFile? _routeMap;
        System.IO.MemoryMappedFiles.MemoryMappedViewAccessor? _routes;
        readonly Dictionary<int, string> _hooked = new();   // процессы, где модуль уже стоит (он не выгружается, пока приложение живо)

        void OpenRoutes()
        {
            if (_routes != null) return;
            try
            {
                _routeMap = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateOrOpen("Local\\DazzlePad.Route.v1", RouteSize);
                _routes = _routeMap.CreateViewAccessor(0, RouteSize);
                _routes.Write(4, 0u);
                _routes.Write(0, RouteMagic);
            }
            catch (Exception ex) { LastError = ex.Message; }
        }

        bool IsOff(string name) => S.HookAppsOff.Contains(name, StringComparer.OrdinalIgnoreCase);
        bool IsTarget(string name) => S.HookApps.Contains(name, StringComparer.OrdinalIgnoreCase) && !IsOff(name);

        /// <summary>Применить галочки «куда играть»: в снятые и убранные из списка приложения звук больше не идёт.</summary>
        public void ApplyRoutes()
        {
            lock (_lock)
            {
                if (_routes == null) return;
                var muted = _hooked.Where(p => !IsTarget(p.Value)).Select(p => p.Key).Take(RouteMax).ToList();
                // сначала список, потом длина: лишний процесс в конце старого списка безвреден
                for (int i = 0; i < muted.Count; i++) _routes.Write(8 + 4L * i, (uint)muted[i]);
                _routes.Write(4, (uint)muted.Count);
            }
        }

        static bool AlreadyHooked(int pid)
        {
            IntPtr mtx = OpenMutexW(SYNCHRONIZE, false, $"Local\\DazzleHook.v1.{pid}");
            if (mtx == IntPtr.Zero) return false;
            CloseHandle(mtx);
            return true;
        }

        static bool ProcessAlive(int pid)
        {
            try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
            catch (ArgumentException) { return false; }
            catch { return true; }   // нет прав спросить — значит, живой
        }

        public static string LogPath => Path.Combine(MicFeed.DefaultFolder, "hook.log");

        /// <summary>Сводка по каждому приложению из списка (для настроек).</summary>
        public List<AppStatus> Snapshot()
        {
            var res = new List<AppStatus>();
            lock (_lock)
            {
                foreach (var name in S.HookApps.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var mine = _procs.Values.Where(p => p.name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (mine.Count == 0) { res.Add(new AppStatus(name, State.Waiting, 0, "не запущено")); continue; }
                    // лучшее состояние среди процессов: в Discord их несколько, микрофон держит один
                    State best = mine.Any(p => p.state == State.Connected) ? State.Connected
                               : mine.Any(p => p.state == State.Waiting) ? State.Waiting
                               : mine.Any(p => p.state == State.NeedAdmin) ? State.NeedAdmin
                               : mine.Any(p => p.state == State.Wow64) ? State.Wow64 : State.Failed;
                    string detail = mine.FirstOrDefault(p => p.state == best).detail ?? "";
                    res.Add(new AppStatus(name, best, mine.Count(p => p.state == State.Connected), detail));
                }
            }
            return res;
        }

        public bool AnyConnected
        {
            get { lock (_lock) return _procs.Values.Any(p => p.state == State.Connected); }
        }

        void Tick()
        {
            try
            {
                var names = S.HookApps.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var alive = new HashSet<int>();
                foreach (var name in names)
                {
                    bool game = IsAntiCheatGame(name), off = IsOff(name);
                    Process[] ps;
                    try { ps = Process.GetProcessesByName(name); } catch { continue; }
                    foreach (var p in ps)
                    {
                        using (p)
                        {
                            int pid = p.Id;
                            alive.Add(pid);
                            DateTime started;
                            if (off)
                            {
                                // галочка снята: заново не подключаемся, а уже подключённый модуль замолчит через таблицу маршрутов
                                if (AlreadyHooked(pid)) lock (_lock) _hooked[pid] = name;
                                lock (_lock) _procs[pid] = (name, State.Waiting, "выключено, звуки сюда не идут", DateTime.MinValue);
                                continue;
                            }
                            if (game)
                            {
                                // время запуска сами не спрашиваем (это тоже открытие процесса) — считаем от того, как заметили
                                // игра уже шла, когда открыли PulsePad, — ждать незачем
                                lock (_lock)
                                    if (!_firstSeen.TryGetValue(pid, out started))
                                        _firstSeen[pid] = started = _primed ? DateTime.UtcNow : DateTime.UtcNow.AddSeconds(-Math.Max(0, S.HookGameDelaySec) - 1);
                                double left = Math.Max(0, S.HookGameDelaySec) - (DateTime.UtcNow - started).TotalSeconds;
                                if (left > 0)
                                {
                                    lock (_lock) _procs[pid] = (name, State.Waiting, $"игра запускается — подключусь через {Math.Ceiling(left):0} с, чтобы не мешать античиту", started);
                                    continue;
                                }
                            }
                            else
                                try { started = p.StartTime; } catch { started = DateTime.MinValue; }
                            lock (_lock)
                            {
                                // тот же процесс уже обработан (pid мог переиспользоваться — сверяем время запуска)
                                if (_procs.TryGetValue(pid, out var known) && known.started == started &&
                                    known.state is State.Connected or State.Wow64 or State.Failed) continue;
                                // нет прав — не долбим процесс каждые 2 с, пробуем раз в 30 с
                                if (known.state == State.NeedAdmin && known.started == started &&
                                    DateTime.UtcNow < (_retryAt.TryGetValue(pid, out var at) ? at : DateTime.MinValue)) continue;
                            }
                            var (state, detail) = Inject(pid);
                            lock (_lock)
                            {
                                _procs[pid] = (name, state, detail, started);
                                if (state == State.Connected) _hooked[pid] = name;
                                if (state == State.NeedAdmin) _retryAt[pid] = DateTime.UtcNow.AddSeconds(30);
                            }
                        }
                    }
                }
                lock (_lock)
                {
                    foreach (var pid in _procs.Keys.Where(k => !alive.Contains(k)).ToList()) _procs.Remove(pid);
                    foreach (var pid in _firstSeen.Keys.Where(k => !alive.Contains(k)).ToList()) _firstSeen.Remove(pid);
                }
                List<int> hooked;
                lock (_lock) hooked = _hooked.Keys.ToList();
                var dead = hooked.Where(p => !alive.Contains(p) && !ProcessAlive(p)).ToList();
                lock (_lock) foreach (var p in dead) _hooked.Remove(p);
                ApplyRoutes();
                _primed = true;
            }
            catch (Exception ex) { LastError = ex.Message; }
        }

        // ------------------------------------------------------------------ подключение к процессу
        (State, string) Inject(int pid)
        {
            if (pid == Environment.ProcessId) return (State.Failed, "это сам PulsePad");
            // уже подключены (например, PulsePad перезапускали)
            if (AlreadyHooked(pid)) return (State.Connected, "подключено");

            string dll;
            try { dll = EnsureDll(); }
            catch (Exception ex) { return (State.Failed, "нет DazzleHook.dll: " + ex.Message); }

            IntPtr h = OpenProcess(PROCESS_CREATE_THREAD | PROCESS_QUERY_INFORMATION | PROCESS_VM_OPERATION | PROCESS_VM_WRITE | PROCESS_VM_READ, false, pid);
            if (h == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                return err == 5
                    ? (State.NeedAdmin, "запущено от администратора — запустите PulsePad тоже от администратора")
                    : (State.Failed, new Win32Exception(err).Message);
            }
            IntPtr mem = IntPtr.Zero;
            try
            {
                if (IsWow64Process(h, out bool wow) && wow)
                    return (State.Wow64, "32-битное приложение — пока не поддерживается");

                byte[] path = Encoding.Unicode.GetBytes(dll + "\0");
                mem = VirtualAllocEx(h, IntPtr.Zero, (UIntPtr)path.Length, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
                if (mem == IntPtr.Zero) return (State.Failed, "VirtualAllocEx: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
                if (!WriteProcessMemory(h, mem, path, (UIntPtr)path.Length, out _))
                    return (State.Failed, "WriteProcessMemory: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
                IntPtr loadLib = GetProcAddress(GetModuleHandleW("kernel32.dll"), "LoadLibraryW");
                IntPtr th = CreateRemoteThread(h, IntPtr.Zero, UIntPtr.Zero, loadLib, mem, 0, out _);
                if (th == IntPtr.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    return err == 5 ? (State.NeedAdmin, "нет доступа — запустите PulsePad от администратора")
                                    : (State.Failed, "CreateRemoteThread: " + new Win32Exception(err).Message);
                }
                try
                {
                    if (WaitForSingleObject(th, 5000) != 0) return (State.Failed, "приложение не ответило");
                    GetExitCodeThread(th, out uint code);
                    if (code == 0) return (State.Failed, "приложение не дало загрузить модуль (защищённый процесс)");
                }
                finally { CloseHandle(th); }
                return (State.Connected, "подключено");
            }
            finally
            {
                if (mem != IntPtr.Zero) VirtualFreeEx(h, mem, UIntPtr.Zero, MEM_RELEASE);
                CloseHandle(h);
            }
        }

        /// <summary>
        /// Копия DLL из ресурсов в %LocalAppData%\PulsePad\hook\DazzleHook-&lt;хэш&gt;.dll.
        /// Имя с хэшем: загруженную в приложение DLL нельзя перезаписать, а новая версия ляжет рядом.
        /// </summary>
        string EnsureDll()
        {
            if (_dll != null && File.Exists(_dll)) return _dll;
            using var src = Assembly.GetExecutingAssembly().GetManifestResourceStream("DazzleHook.dll")
                            ?? throw new FileNotFoundException("ресурс DazzleHook.dll");
            using var ms = new MemoryStream();
            src.CopyTo(ms);
            byte[] bytes = ms.ToArray();
            string hash = Convert.ToHexString(SHA256.HashData(bytes))[..12].ToLowerInvariant();
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PulsePad", "hook");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"DazzleHook-{hash}.dll");
            if (!File.Exists(path) || new FileInfo(path).Length != bytes.Length)
            {
                string tmp = path + ".tmp";
                File.WriteAllBytes(tmp, bytes);
                File.Move(tmp, path, true);
            }
            // старые версии — удалить, если не заняты
            foreach (var old in Directory.GetFiles(dir, "DazzleHook-*.dll").Where(f => !f.Equals(path, StringComparison.OrdinalIgnoreCase)))
                try { File.Delete(old); } catch { }
            _dll = path;
            return path;
        }

        // ------------------------------------------------------------------ WinAPI
        const uint PROCESS_CREATE_THREAD = 0x0002, PROCESS_VM_OPERATION = 0x0008, PROCESS_VM_READ = 0x0010,
                   PROCESS_VM_WRITE = 0x0020, PROCESS_QUERY_INFORMATION = 0x0400, SYNCHRONIZE = 0x00100000;
        const uint MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, MEM_RELEASE = 0x8000, PAGE_READWRITE = 0x04;

        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool IsWow64Process(IntPtr h, out bool wow);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr VirtualAllocEx(IntPtr h, IntPtr addr, UIntPtr size, uint type, uint protect);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool VirtualFreeEx(IntPtr h, IntPtr addr, UIntPtr size, uint type);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, UIntPtr size, out UIntPtr written);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string name);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr mod, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr CreateRemoteThread(IntPtr h, IntPtr attr, UIntPtr stack, IntPtr start, IntPtr param, uint flags, out uint tid);
        [DllImport("kernel32.dll", SetLastError = true)] static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetExitCodeThread(IntPtr h, out uint code);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr OpenMutexW(uint access, bool inherit, string name);
    }
}
