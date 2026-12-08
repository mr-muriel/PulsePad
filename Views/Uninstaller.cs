using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace DazzlePad.Views
{
    /// <summary>Удаление программы, поставленной установщиком (PulsePad.exe --uninstall).</summary>
    public static class Uninstaller
    {
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PulsePad";

        public static void Run()
        {
            string dir = AppContext.BaseDirectory.TrimEnd('\\');
            if (!Dlg.Confirm(null, "Удалить PulsePad с этого компьютера?", "Удаление PulsePad", "Удалить", danger: true)) return;

            string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PulsePad");
            bool wipeData = Directory.Exists(data) && Dlg.Confirm(null,
                "Удалить и библиотеку — все звуки, откаты и настройки?\n\nЕсли оставить, они подхватятся при следующей установке.\n" + data,
                "Удаление PulsePad", "Удалить всё", danger: true, no: "Оставить звуки");

            // другие копии программы закрываем
            foreach (var p in Process.GetProcessesByName("PulsePad").Where(p => p.Id != Environment.ProcessId))
                try { p.Kill(); p.WaitForExit(3000); } catch { }

            foreach (var lnk in new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "PulsePad.lnk"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "PulsePad.lnk"),
            })
                try { File.Delete(lnk); } catch { }

            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
            try
            {
                using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                run?.DeleteValue("PulsePad", false);
            }
            catch { }
            try { Directory.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PulsePad", "hook"), true); } catch { }
            if (wipeData) try { Directory.Delete(data, true); } catch { }

            // сам exe запущен — папку удалит cmd, когда процесс закроется
            if (File.Exists(Path.Combine(dir, Core.Paths.InstalledMarker)))
            {
                try
                {
                    Process.Start(new ProcessStartInfo("cmd.exe",
                        $"/c ping 127.0.0.1 -n 3 >nul & rmdir /s /q \"{dir}\"")
                    { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
                }
                catch { }
            }
            Dlg.Show("PulsePad удалён." + (wipeData ? "" : "\nЗвуки и откаты остались в " + data), "Удаление PulsePad");
        }
    }
}
