using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using DazzlePad.Audio;
using DazzlePad.Core;
using DazzlePad.Input;
using DazzlePad.Views;

namespace DazzlePad
{
    public partial class App : Application
    {
        public static AppSettings Settings { get; private set; } = null!;
        public static Library Library { get; private set; } = null!;
        public static AudioEngine Audio { get; private set; } = null!;
        public static GlobalKeyboard? Keyboard { get; private set; }

        Mutex? _mutex;

        [DllImport("shell32.dll")]
        static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        /// <summary>После обновления: Windows кэширует значки программ — просим её перечитать, чтобы на панели задач была новая иконка.</summary>
        static void RefreshIconCacheOnce(AppSettings s)
        {
            string ver = typeof(App).Assembly.GetName().Version?.ToString() ?? "";
            if (s.LastVersion == ver) return;
            // 5.1: новый стиль «Дека». Меняем только у тех, кто сидел на прежней теме по умолчанию, и один раз
            if (Version.TryParse(s.LastVersion, out var was) && was < new Version(5, 1) && s.Theme == "neon")
                s.Theme = "deck";
            s.LastVersion = ver;
            s.Save();
            try { SHChangeNotify(0x08000000 /*SHCNE_ASSOCCHANGED*/, 0x1000 /*SHCNF_FLUSH*/, IntPtr.Zero, IntPtr.Zero); } catch { }
            try
            {
                string tool = Path.Combine(Environment.SystemDirectory, "ie4uinit.exe");
                if (File.Exists(tool))
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(tool, "-show") { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
            }
            catch { }
        }

        [DllImport("shell32.dll", SetLastError = true)]
        static extern int SetCurrentProcessExplicitAppUserModelID([MarshalAs(UnmanagedType.LPWStr)] string id);

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            ThemeManager.Apply(null);   // палитра нужна и окнам до загрузки настроек («уже запущен», удаление)

            // второй процесс с правами администратора: настройка модуля микрофонов (без окон)
            if (e.Args.Length > 0 && e.Args[0] == "--apo")
            {
                int code = ApoInstaller.RunFromCommandLine(e.Args);
                Shutdown(code);
                return;
            }

            // удаление из «Приложения → Установленные приложения»
            if (e.Args.Length > 0 && e.Args[0] == "--uninstall")
            {
                Uninstaller.Run();
                Shutdown();
                return;
            }

            // после перезапуска (смена папки синхронизации) ждём, пока старая копия закроется
            bool restarted = e.Args.Contains("--restarted");
            _mutex = new Mutex(false, "PulsePad.SingleInstance.v1");
            bool first;
            try { first = _mutex.WaitOne(restarted ? 8000 : 0); }
            catch (AbandonedMutexException) { first = true; }
            if (!first) _mutex = null;
            if (!first)
            {
                Dlg.Show("PulsePad уже запущен — ищите значок в трее возле часов.", "PulsePad",
                                MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            DispatcherUnhandledException += OnUnhandled;
            try { SetCurrentProcessExplicitAppUserModelID("PulsePad.Soundboard"); } catch { }

            // меньше пауз от сборщика мусора — поток звука в Discord не заикается
            try { System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency; } catch { }
            Paths.Init();
            CatalogView.CleanTemp();
            Settings = AppSettings.Load();
            Paths.SetLibrary(Settings.SyncFolder);
            // общие настройки с другого компьютера (тема, хоткеи, откат…) — до запуска звука и окна
            try { SharedSettings.Pull(Settings, out _); } catch { }
            Library.CleanTrash();
            RefreshIconCacheOnce(Settings);
            ThemeManager.LoadCustom();
            ThemeManager.Apply(Settings.Theme);
            Library = new Library();
            if (Paths.Synced) Library.StartWatching(new DispatcherSynchronizationContext(Dispatcher));
            try { SharedSettings.Publish(Settings); } catch { }
            MicOverride.OnStartup(Settings);
            Audio = new AudioEngine(Settings);
            Audio.Start();

            Keyboard = new GlobalKeyboard();
            Keyboard.Start();

            var win = new DazzlePad.Views.MainWindow();
            MainWindow = win;
            if (Settings.StartMinimized && win.HasTray) win.StartHidden();
            else win.Show();

            if (!string.IsNullOrWhiteSpace(Settings.SyncFolder) && !Paths.Synced)
                Dispatcher.BeginInvoke(new Action(() => Dlg.Show(
                    $"Папка синхронизации недоступна:\n{Settings.SyncFolder}\n\nPulsePad пока работает с библиотекой на этом компьютере. Проверьте, что OneDrive запущен, и перезапустите PulsePad.",
                    "Синхронизация", MessageBoxButton.OK, MessageBoxImage.Warning)));
        }

        /// <summary>Перезапустить PulsePad (после смены папки библиотеки).</summary>
        public static void Restart()
        {
            _restart = true;
            Current.Shutdown();
        }
        static bool _restart;

        void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            try { File.AppendAllText(Paths.ErrorLog, $"[{DateTime.Now:u}] {e.Exception}\n\n"); } catch { }
            Dlg.Show("Что-то пошло не так:\n\n" + e.Exception.Message + "\n\nПодробности в data\\error.log",
                            "PulsePad", MessageBoxButton.OK, MessageBoxImage.Warning);
            e.Handled = true;
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { Keyboard?.Dispose(); } catch { }
            try { Audio?.Dispose(); } catch { }
            try { if (Settings != null && MicOverride.Active) MicOverride.Restore(Settings); } catch { }
            try { Settings?.Save(); Library?.Save(); } catch { }
            try { _mutex?.ReleaseMutex(); } catch { }
            if (_restart)
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--restarted") { UseShellExecute = false }); } catch { }
            base.OnExit(e);
        }
    }
}
