using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Win32;
using DazzlePad.Core;

namespace DazzlePad.Audio
{
    /// <summary>
    /// Установка модуля «напрямую в микрофон» (как у Soundpad): кладёт native/DazzleApo.dll в Program Files,
    /// регистрирует его и прописывает в отмеченные записывающие устройства. Всё с резервной копией и откатом.
    /// Методы Apply/Remove работают ТОЛЬКО в процессе с правами администратора (DazzlePad.exe --apo …).
    /// </summary>
    public static class ApoInstaller
    {
        public const string Clsid = "{C270D633-A3FB-4072-B04B-6B4EF8B10A3F}";
        const string ApoInterface = "{FD7F2B29-24D0-4B5C-B177-592C39F9CA10}";       // IAudioProcessingObject
        const string Fx = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d}";                 // PKEY_FX_*
        const string FxModes = "{d3993a3f-99c2-4402-b5ec-a92a0367664b}";            // PKEY_*FX_ProcessingModes_Supported_For_Streaming
        const string DisableSysFx = "{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5";     // PKEY_AudioEndpoint_Disable_SysFx
        const string KsNodeTypeAny = "{00000000-0000-0000-0000-000000000000}";
        const string CaptureRoot = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture";

        static readonly string[] Modes =
        {
            "{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}", // DEFAULT
            "{9E90EA20-B493-4FD1-A1A8-7E1361A956CF}", // RAW
            "{98951333-B9CD-48B1-A0A3-FF40682D73F7}", // COMMUNICATIONS
            "{FC1CFC9B-B9D6-4CFA-B5E0-4BB2166878B2}", // SPEECH
            "{4780004E-7133-41D8-8C74-660DADD2C0EE}", // MEDIA
            "{B26FEB0D-EC94-477C-9494-D1AB8E753F6E}", // MOVIE
            "{9CF2A70B-F377-403B-BD6B-360863E0355C}", // NOTIFICATION
        };

        /// <summary>Куда встраиваться: efx — один раз на устройство (рекомендуется), mfx/sfx — запасные варианты.</summary>
        public static readonly (string id, string title)[] Slots =
        {
            ("efx", "EFX — эффект устройства (рекомендуется)"),
            ("mfx", "MFX — эффект режима (если EFX не сработал)"),
            ("sfx", "SFX — эффект потока (крайний случай)"),
        };

        static int SlotIndex(string slot) => slot switch { "sfx" => 5, "mfx" => 6, _ => 7 };

        public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "DazzlePad");
        public static string DllPath => Path.Combine(InstallDir, "DazzleApo.dll");
        static string BackupPath => Path.Combine(MicFeed.DefaultFolder, "apo-backup.json");
        public static string LogPath => Path.Combine(MicFeed.DefaultFolder, "apo.log");

        // =================================================================== состояние (без прав администратора)
        public sealed record MicInfo(string Guid, string Name, bool Configured);

        static string GuidOf(string endpointId)
        {
            int i = endpointId.LastIndexOf("}.", StringComparison.Ordinal);
            return i >= 0 ? endpointId[(i + 2)..] : endpointId;
        }

        /// <summary>Активные микрофоны (кроме виртуальных кабелей) и стоит ли на них модуль.</summary>
        public static List<MicInfo> ListMics()
        {
            var res = new List<MicInfo>();
            try
            {
                using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                foreach (var d in en.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Capture, NAudio.CoreAudioApi.DeviceState.Active))
                {
                    string name;
                    try { name = d.FriendlyName; } catch { continue; }
                    if (MicOverride.IsCableCapture(name)) continue;
                    string guid = GuidOf(d.ID);
                    res.Add(new MicInfo(guid, name, IsConfigured(guid)));
                }
            }
            catch { }
            return res;
        }

        public static bool IsConfigured(string guid)
        {
            try
            {
                using var fx = Registry.LocalMachine.OpenSubKey($@"{CaptureRoot}\{guid}\FxProperties");
                if (fx == null) return false;
                foreach (var n in fx.GetValueNames())
                {
                    if (!n.StartsWith(Fx, StringComparison.OrdinalIgnoreCase)) continue;
                    var v = fx.GetValue(n);
                    if (v is string s && s.Equals(Clsid, StringComparison.OrdinalIgnoreCase)) return true;
                    if (v is string[] arr && arr.Any(x => x.Equals(Clsid, StringComparison.OrdinalIgnoreCase))) return true;
                }
            }
            catch { }
            return false;
        }

        public static bool DllInstalled => File.Exists(DllPath);

        /// <summary>Модуль стоит ровно в этом слоте (а не в другом).</summary>
        static bool IsConfiguredIn(string guid, string slot)
        {
            try
            {
                using var fx = Registry.LocalMachine.OpenSubKey($@"{CaptureRoot}\{guid}\FxProperties");
                if (fx == null) return false;
                int idx = SlotIndex(slot);
                bool Has(string n) => fx.GetValue(n) switch
                {
                    string v => v.Equals(Clsid, StringComparison.OrdinalIgnoreCase),
                    string[] arr => arr.Any(x => x.Equals(Clsid, StringComparison.OrdinalIgnoreCase)),
                    _ => false,
                };
                if (!Has($"{Fx},{idx}") && !Has($"{Fx},{idx + 8}")) return false;
                foreach (int other in new[] { 5, 6, 7 }.Where(i => i != idx))
                    if (Has($"{Fx},{other}") || Has($"{Fx},{other + 8}")) return false;
                return true;
            }
            catch { return false; }
        }

        static bool ComRegistered()
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Classes\CLSID\{Clsid}\InprocServer32");
                return k?.GetValue("") is string path && path.Equals(DllPath, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>
        /// Всё уже настроено ровно так: та же DLL, те же микрофоны, тот же слот.
        /// Тогда ничего не трогаем — и главное, не перезапускаем аудиослужбу Windows
        /// (её перезапуск обрывает звук демонстрации экрана в Discord до перезапуска стрима).
        /// </summary>
        public static bool AlreadyApplied(IEnumerable<string> selected, string slot)
        {
            try
            {
                var want = new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase);
                if (want.Count == 0 || !DllUpToDate() || !ComRegistered()) return false;
                using var root = Registry.LocalMachine.OpenSubKey(CaptureRoot);
                foreach (var guid in root?.GetSubKeyNames() ?? Array.Empty<string>())
                {
                    if (want.Contains(guid)) { if (!IsConfiguredIn(guid, slot)) return false; }
                    else if (IsConfigured(guid)) return false;
                }
                return true;
            }
            catch { return false; }
        }

        /// <summary>Установленная DLL совпадает с той, что внутри этой версии DazzlePad.</summary>
        public static bool DllUpToDate()
        {
            try
            {
                if (!File.Exists(DllPath)) return false;
                using var res = EmbeddedDll();
                if (res == null) return true;
                using var ms = new MemoryStream();
                res.CopyTo(ms);
                return ms.ToArray().AsSpan().SequenceEqual(File.ReadAllBytes(DllPath));
            }
            catch { return true; }
        }

        static Stream? EmbeddedDll() => Assembly.GetExecutingAssembly().GetManifestResourceStream("DazzleApo.dll");

        // =================================================================== запуск с правами администратора
        public sealed class Result
        {
            public bool Ok { get; set; }
            public string Message { get; set; } = "";
            public List<string> Log { get; set; } = new();
            /// <summary>Аудиослужба Windows перезапускалась — звук в уже идущих стримах/звонках мог пропасть.</summary>
            public bool Restarted { get; set; }
        }

        /// <summary>Из обычного DazzlePad: спросить права (UAC) и выполнить действие во втором процессе.</summary>
        public static async Task<Result> RunElevatedAsync(string action, IEnumerable<string> guids, string slot)
        {
            string resultFile = Path.Combine(Path.GetTempPath(), $"dazzlepad-apo-{Guid.NewGuid():N}.json");
            var psi = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                Arguments = $"--apo {action} --slot {slot} --ids \"{string.Join(";", guids)}\" --result \"{resultFile}\"",
            };
            try
            {
                using var p = Process.Start(psi);
                if (p == null) return new Result { Message = "Не удалось запустить установку" };
                await p.WaitForExitAsync();
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return new Result { Message = "Отменено: для настройки микрофонов нужны права администратора." };
            }
            catch (Exception ex)
            {
                return new Result { Message = "Не удалось запустить установку: " + ex.Message };
            }
            try
            {
                var r = JsonSerializer.Deserialize<Result>(await File.ReadAllTextAsync(resultFile)) ?? new Result { Message = "Пустой ответ установщика" };
                File.Delete(resultFile);
                return r;
            }
            catch { return new Result { Message = "Установщик не вернул результат" }; }
        }

        /// <summary>Точка входа второго процесса: DazzlePad.exe --apo apply|remove --slot efx --ids "g1;g2" --result file</summary>
        public static int RunFromCommandLine(string[] args)
        {
            string Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : ""; }
            string action = args.Length > 1 ? args[1] : "";
            string slot = Arg("--slot");
            var ids = Arg("--ids").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            string resultFile = Arg("--result");
            var result = new Result();
            try
            {
                if (action == "apply") result.Restarted = Apply(ids, slot, result.Log);
                else if (action == "remove") { RemoveAll(result.Log); result.Restarted = true; }
                else throw new ArgumentException("неизвестное действие " + action);
                result.Ok = true;
                result.Message = action == "apply" ? "Готово" : "Модуль удалён, микрофоны возвращены как было";
            }
            catch (Exception ex)
            {
                result.Ok = false;
                result.Message = ex.Message;
                result.Log.Add("ОШИБКА: " + ex);
                try { StartAudio(result.Log); } catch { }
            }
            try { if (resultFile.Length > 0) File.WriteAllText(resultFile, JsonSerializer.Serialize(result)); } catch { }
            try { File.AppendAllLines(Path.Combine(MicFeed.DefaultFolder, "install.log"), new[] { $"=== {DateTime.Now:u} {action} {slot} [{string.Join(";", ids)}] ok={result.Ok}" }.Concat(result.Log)); } catch { }
            return result.Ok ? 0 : 1;
        }

        // =================================================================== установка
        static bool Apply(List<string> selected, string slot, List<string> log)
        {
            if (AlreadyApplied(selected, slot))
            {
                log.Add("всё уже настроено — аудиослужба не перезапускалась");
                return false;
            }
            EnablePrivileges(log);
            StopAudio(log);
            InstallFiles(log);
            RegisterCom(log);
            var backup = LoadBackup();
            using (var root = Registry.LocalMachine.OpenSubKey(CaptureRoot))
            {
                foreach (var guid in root?.GetSubKeyNames() ?? Array.Empty<string>())
                {
                    bool want = selected.Contains(guid, StringComparer.OrdinalIgnoreCase);
                    if (want) Configure(guid, slot, backup, log);
                    else if (IsConfigured(guid)) Unconfigure(guid, backup, log);
                }
            }
            SaveBackup(backup);
            StartAudio(log);
            return true;
        }

        static void RemoveAll(List<string> log)
        {
            EnablePrivileges(log);
            StopAudio(log);
            var backup = LoadBackup();
            using (var root = Registry.LocalMachine.OpenSubKey(CaptureRoot))
                foreach (var guid in root?.GetSubKeyNames() ?? Array.Empty<string>())
                    if (IsConfigured(guid) || backup.ContainsKey(guid)) Unconfigure(guid, backup, log);
            SaveBackup(backup);
            try { Registry.LocalMachine.DeleteSubKeyTree($@"SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\{Clsid}", false); } catch (Exception ex) { log.Add("APO reg: " + ex.Message); }
            try { Registry.LocalMachine.DeleteSubKeyTree($@"SOFTWARE\Classes\CLSID\{Clsid}", false); } catch (Exception ex) { log.Add("COM reg: " + ex.Message); }
            try { if (File.Exists(DllPath)) File.Delete(DllPath); } catch (Exception ex) { log.Add("dll: " + ex.Message); }
            log.Add("модуль удалён");
            StartAudio(log);
        }

        static void InstallFiles(List<string> log)
        {
            Directory.CreateDirectory(InstallDir);
            using (var src = EmbeddedDll() ?? throw new InvalidOperationException("В сборке DazzlePad нет DazzleApo.dll"))
            using (var dst = File.Create(DllPath))
                src.CopyTo(dst);
            log.Add("DLL: " + DllPath);

            // папка и файл связи: модуль в аудиослужбе (LOCAL SERVICE) должен читать/писать, DazzlePad — тоже
            Directory.CreateDirectory(MicFeed.DefaultFolder);
            var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
            var localService = new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null);
            var allPackages = new SecurityIdentifier("S-1-15-2-1");
            var dirInfo = new DirectoryInfo(MicFeed.DefaultFolder);
            var ds = dirInfo.GetAccessControl();
            foreach (var sid in new[] { everyone, localService, allPackages })
                ds.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.Modify | FileSystemRights.Synchronize,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            dirInfo.SetAccessControl(ds);

            string feed = MicFeed.DefaultPath;
            using (var fs = new FileStream(feed, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
                if (fs.Length < MicFeed.FileSize) fs.SetLength(MicFeed.FileSize);
            var fi = new FileInfo(feed);
            var fsec = fi.GetAccessControl();
            foreach (var sid in new[] { everyone, localService, allPackages })
                fsec.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.Modify | FileSystemRights.Synchronize, AccessControlType.Allow));
            fi.SetAccessControl(fsec);
            log.Add("файл связи: " + feed);
        }

        static void RegisterCom(List<string> log)
        {
            using (var k = Registry.LocalMachine.CreateSubKey($@"SOFTWARE\Classes\CLSID\{Clsid}"))
            {
                k.SetValue("", "DazzlePad Mic Feed");
                using var ip = k.CreateSubKey("InprocServer32");
                ip.SetValue("", DllPath);
                ip.SetValue("ThreadingModel", "Both");
            }
            using (var a = Registry.LocalMachine.CreateSubKey($@"SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\{Clsid}"))
            {
                a.SetValue("FriendlyName", "DazzlePad Mic Feed");
                a.SetValue("Copyright", "DazzlePad");
                a.SetValue("MajorVersion", 1, RegistryValueKind.DWord);
                a.SetValue("MinorVersion", 0, RegistryValueKind.DWord);
                a.SetValue("Flags", 0x0F, RegistryValueKind.DWord);
                a.SetValue("MinInputConnections", 1, RegistryValueKind.DWord);
                a.SetValue("MaxInputConnections", 1, RegistryValueKind.DWord);
                a.SetValue("MinOutputConnections", 1, RegistryValueKind.DWord);
                a.SetValue("MaxOutputConnections", 1, RegistryValueKind.DWord);
                a.SetValue("MaxInstances", unchecked((int)0xFFFFFFFF), RegistryValueKind.DWord);
                a.SetValue("NumAPOInterfaces", 1, RegistryValueKind.DWord);
                a.SetValue("APOInterface0", ApoInterface);
            }
            log.Add("модуль зарегистрирован " + Clsid);
        }

        // ---------------------------------------------------- одно устройство
        sealed class SavedValue
        {
            public string Key { get; set; } = "";       // "fx" | "props"
            public string Name { get; set; } = "";
            public bool Existed { get; set; }
            public string Kind { get; set; } = "";
            public string? Str { get; set; }
            public string[]? Multi { get; set; }
            public int? DWord { get; set; }
            public string? Binary { get; set; }
        }

        static SavedValue Snapshot(RegistryKey? k, string key, string name)
        {
            var sv = new SavedValue { Key = key, Name = name };
            if (k == null || !k.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase)) return sv;
            sv.Existed = true;
            var kind = k.GetValueKind(name);
            sv.Kind = kind.ToString();
            var v = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            switch (kind)
            {
                case RegistryValueKind.String:
                case RegistryValueKind.ExpandString: sv.Str = v as string; break;
                case RegistryValueKind.MultiString: sv.Multi = v as string[]; break;
                case RegistryValueKind.DWord: sv.DWord = v is int i ? i : 0; break;
                case RegistryValueKind.Binary: sv.Binary = v is byte[] b ? Convert.ToBase64String(b) : null; break;
            }
            return sv;
        }

        static void Restore(RegistryKey k, SavedValue sv)
        {
            if (!sv.Existed) { k.DeleteValue(sv.Name, false); return; }
            switch (sv.Kind)
            {
                case nameof(RegistryValueKind.String): k.SetValue(sv.Name, sv.Str ?? "", RegistryValueKind.String); break;
                case nameof(RegistryValueKind.ExpandString): k.SetValue(sv.Name, sv.Str ?? "", RegistryValueKind.ExpandString); break;
                case nameof(RegistryValueKind.MultiString): k.SetValue(sv.Name, sv.Multi ?? Array.Empty<string>(), RegistryValueKind.MultiString); break;
                case nameof(RegistryValueKind.DWord): k.SetValue(sv.Name, sv.DWord ?? 0, RegistryValueKind.DWord); break;
                case nameof(RegistryValueKind.Binary): k.SetValue(sv.Name, Convert.FromBase64String(sv.Binary ?? ""), RegistryValueKind.Binary); break;
            }
        }

        static void Configure(string guid, string slot, Dictionary<string, List<SavedValue>> backup, List<string> log)
        {
            string dev = $@"{CaptureRoot}\{guid}";
            TakeControl(dev, log);
            TakeControl(dev + @"\FxProperties", log);
            TakeControl(dev + @"\Properties", log);

            int idx = SlotIndex(slot);
            string slotName = $"{Fx},{idx}";
            string compositeName = $"{Fx},{idx + 8}";        // 13/14/15 — составной список (Windows 11)
            string modesName = $"{FxModes},{idx}";
            string assocName = $"{Fx},0";

            using var fx = Registry.LocalMachine.CreateSubKey(dev + @"\FxProperties", true);
            using var props = Registry.LocalMachine.OpenSubKey(dev + @"\Properties", true);

            if (!backup.ContainsKey(guid))
            {
                var list = new List<SavedValue>();
                foreach (int i in new[] { 5, 6, 7 })
                {
                    list.Add(Snapshot(fx, "fx", $"{Fx},{i}"));
                    list.Add(Snapshot(fx, "fx", $"{Fx},{i + 8}"));
                    list.Add(Snapshot(fx, "fx", $"{FxModes},{i}"));
                }
                list.Add(Snapshot(fx, "fx", assocName));
                list.Add(Snapshot(props, "props", DisableSysFx));
                backup[guid] = list;
            }

            // если на этом устройстве ещё стоит наш модуль в другом слоте — убираем, чтобы не подмешивать дважды
            foreach (int i in new[] { 5, 6, 7 })
            {
                if (i == idx) continue;
                RemoveOurs(fx, $"{Fx},{i}");
                RemoveOurs(fx, $"{Fx},{i + 8}");
            }

            if (fx.GetValue(compositeName) is string[] comp)
            {
                // Windows 11 со списком эффектов: добавляемся, фирменные эффекты остаются
                if (!comp.Contains(Clsid, StringComparer.OrdinalIgnoreCase))
                    fx.SetValue(compositeName, comp.Append(Clsid).ToArray(), RegistryValueKind.MultiString);
                log.Add($"{guid}: добавлен в составной список {compositeName}");
            }
            else
            {
                if (fx.GetValue(slotName) is string old && old.Length > 0 && !old.Equals(Clsid, StringComparison.OrdinalIgnoreCase))
                    log.Add($"{guid}: заменён эффект производителя {old} (вернётся при удалении)");
                fx.SetValue(slotName, Clsid, RegistryValueKind.String);
                log.Add($"{guid}: {slotName} = DazzlePad");
            }

            var modes = (fx.GetValue(modesName) as string[] ?? Array.Empty<string>()).ToList();
            foreach (var m in Modes) if (!modes.Contains(m, StringComparer.OrdinalIgnoreCase)) modes.Add(m);
            fx.SetValue(modesName, modes.ToArray(), RegistryValueKind.MultiString);

            if (fx.GetValue(assocName) == null) fx.SetValue(assocName, KsNodeTypeAny, RegistryValueKind.String);

            // «Отключить все звуковые эффекты» должно быть выключено, иначе Windows не загрузит модуль
            if (props != null && props.GetValueNames().Contains(DisableSysFx, StringComparer.OrdinalIgnoreCase))
            {
                if (props.GetValueKind(DisableSysFx) == RegistryValueKind.DWord && (props.GetValue(DisableSysFx) as int? ?? 0) != 0)
                {
                    props.SetValue(DisableSysFx, 0, RegistryValueKind.DWord);
                    log.Add($"{guid}: включены звуковые эффекты устройства");
                }
            }
        }

        static void RemoveOurs(RegistryKey fx, string name)
        {
            var v = fx.GetValue(name);
            if (v is string s && s.Equals(Clsid, StringComparison.OrdinalIgnoreCase)) fx.DeleteValue(name, false);
            else if (v is string[] arr && arr.Contains(Clsid, StringComparer.OrdinalIgnoreCase))
                fx.SetValue(name, arr.Where(x => !x.Equals(Clsid, StringComparison.OrdinalIgnoreCase)).ToArray(), RegistryValueKind.MultiString);
        }

        static void Unconfigure(string guid, Dictionary<string, List<SavedValue>> backup, List<string> log)
        {
            string dev = $@"{CaptureRoot}\{guid}";
            TakeControl(dev + @"\FxProperties", log);
            TakeControl(dev + @"\Properties", log);
            using var fx = Registry.LocalMachine.OpenSubKey(dev + @"\FxProperties", true);
            using var props = Registry.LocalMachine.OpenSubKey(dev + @"\Properties", true);
            if (backup.TryGetValue(guid, out var saved))
            {
                foreach (var sv in saved)
                {
                    var k = sv.Key == "props" ? props : fx;
                    if (k != null) Restore(k, sv);
                }
                backup.Remove(guid);
                log.Add($"{guid}: восстановлены прежние настройки");
            }
            else if (fx != null)
            {
                foreach (int i in new[] { 5, 6, 7 }) { RemoveOurs(fx, $"{Fx},{i}"); RemoveOurs(fx, $"{Fx},{i + 8}"); }
                log.Add($"{guid}: модуль убран");
            }
        }

        // ---------------------------------------------------- права на ключи реестра
        static void TakeControl(string subPath, List<string> log)
        {
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(subPath, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.TakeOwnership))
                {
                    if (k == null) return;
                    var sec = new RegistrySecurity();
                    sec.SetOwner(admins);
                    k.SetAccessControl(sec);
                }
                using (var k = Registry.LocalMachine.OpenSubKey(subPath, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.ChangePermissions | RegistryRights.ReadPermissions))
                {
                    if (k == null) return;
                    var sec = k.GetAccessControl();
                    sec.AddAccessRule(new RegistryAccessRule(admins, RegistryRights.FullControl, InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
                    k.SetAccessControl(sec);
                }
            }
            catch (Exception ex) { log.Add($"права на {subPath}: {ex.Message}"); }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct LUID { public uint Low; public int High; }
        [StructLayout(LayoutKind.Sequential)]
        struct TOKEN_PRIVILEGES { public int Count; public LUID Luid; public int Attributes; }
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool LookupPrivilegeValue(string? system, string name, out LUID luid);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES newState, int len, IntPtr prev, IntPtr retLen);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        static void EnablePrivileges(List<string> log)
        {
            if (!OpenProcessToken(Process.GetCurrentProcess().Handle, 0x0020 | 0x0008, out var token)) { log.Add("OpenProcessToken failed"); return; }
            try
            {
                foreach (var name in new[] { "SeTakeOwnershipPrivilege", "SeRestorePrivilege", "SeBackupPrivilege" })
                {
                    if (!LookupPrivilegeValue(null, name, out var luid)) continue;
                    var tp = new TOKEN_PRIVILEGES { Count = 1, Luid = luid, Attributes = 2 };
                    AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
                }
            }
            finally { CloseHandle(token); }
        }

        // ---------------------------------------------------- аудиослужба
        static void RunCmd(string exe, string args, List<string> log)
        {
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi)!;
            p.WaitForExit(30000);
            log.Add($"{exe} {args} → {(p.HasExited ? p.ExitCode.ToString() : "timeout")}");
        }

        static void StopAudio(List<string> log) => RunCmd("net.exe", "stop audiosrv /y", log);
        static void StartAudio(List<string> log) => RunCmd("net.exe", "start audiosrv", log);

        // ---------------------------------------------------- резервная копия
        static Dictionary<string, List<SavedValue>> LoadBackup()
        {
            try { return JsonSerializer.Deserialize<Dictionary<string, List<SavedValue>>>(File.ReadAllText(BackupPath)) ?? new(); }
            catch { return new(); }
        }

        static void SaveBackup(Dictionary<string, List<SavedValue>> b)
        {
            Directory.CreateDirectory(MicFeed.DefaultFolder);
            File.WriteAllText(BackupPath, JsonSerializer.Serialize(b, new JsonSerializerOptions { WriteIndented = true }));
        }
    }
}
