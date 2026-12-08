using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PulsePadSetup
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            bool silent = args.Any(a => a.Equals("/S", StringComparison.OrdinalIgnoreCase) || a.Equals("--silent", StringComparison.OrdinalIgnoreCase));
            bool noLaunch = args.Any(a => a.Equals("/nolaunch", StringComparison.OrdinalIgnoreCase));
            using (var mtx = new Mutex(false, "PulsePad.Setup.v1", out bool first))
            {
                if (!first)
                {
                    if (!silent) MessageBox.Show("Установщик PulsePad уже открыт.", "PulsePad", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 1;
                }
                if (silent)
                {
                    try
                    {
                        var opt = Installer.Defaults();
                        opt.Launch = !noLaunch;
                        Installer.Install(opt, (_, __) => { });
                        return 0;
                    }
                    catch (Exception ex)
                    {
                        try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "PulsePad-Setup.log"), ex.ToString()); } catch { }
                        return 2;
                    }
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new SetupForm());
                return 0;
            }
        }
    }

    // ============================================================== логика установки
    sealed class Options
    {
        public string Dir = "";
        public bool Desktop = true;
        public bool Autostart;
        public bool Launch = true;
        public string MigrateFrom;     // старая папка data (null — не переносить)
    }

    static class Installer
    {
        public const string AppName = "PulsePad";
        public const string Exe = "PulsePad.exe";
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PulsePad";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static readonly string[] OldNames = { "DazzlePad", "Pulsepad" };

        public static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        public static string DataDir => Path.Combine(Local, AppName);
        public static string Version => Assembly.GetExecutingAssembly().GetName().Version is Version v ? $"{v.Major}.{v.Minor}" + (v.Build > 0 ? "." + v.Build : "") : "";

        public static Options Defaults()
        {
            var o = new Options { Dir = ExistingDir() ?? Path.Combine(Local, "Programs", AppName) };
            o.Autostart = AutostartWas();
            o.Desktop = ExistingDir() == null || File.Exists(DesktopLnk(AppName));
            o.MigrateFrom = HasLibrary(DataDir) ? null : FindOldLibraries().FirstOrDefault();
            return o;
        }

        public static string ExistingDir()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey))
                    return k?.GetValue("InstallLocation") as string is string s && s.Length > 0 ? s : null;
            }
            catch { return null; }
        }

        static bool AutostartWas()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && new[] { AppName }.Concat(OldNames).Any(n => k.GetValue(n) != null);
            }
            catch { return false; }
        }

        public static bool HasLibrary(string dir) =>
            Directory.Exists(dir) && (File.Exists(Path.Combine(dir, "library.json")) || File.Exists(Path.Combine(dir, "settings.json")));

        /// <summary>Где лежат библиотеки старых версий (DazzlePad / сборки из папки dist), самые свежие первыми.</summary>
        public static List<string> FindOldLibraries()
        {
            var found = new List<string>();
            void Add(string d)
            {
                try
                {
                    if (string.IsNullOrEmpty(d)) return;
                    d = Path.GetFullPath(d).TrimEnd('\\');
                    if (!HasLibrary(d) || d.Equals(DataDir, StringComparison.OrdinalIgnoreCase)) return;
                    if (!found.Any(f => f.Equals(d, StringComparison.OrdinalIgnoreCase))) found.Add(d);
                }
                catch { }
            }
            void AddExe(string exe) { try { if (!string.IsNullOrEmpty(exe)) Add(Path.Combine(Path.GetDirectoryName(exe), "data")); } catch { } }

            // запущенные копии
            foreach (var n in new[] { AppName }.Concat(OldNames))
                foreach (var p in Process.GetProcessesByName(n))
                    try { AddExe(p.MainModule.FileName); } catch { }
            // автозапуск
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    if (k != null)
                        foreach (var n in new[] { AppName }.Concat(OldNames))
                            if (k.GetValue(n) is string cmd) AddExe(cmd.Trim().Trim('"').Split('"')[0]);
            }
            catch { }
            // рядом с установщиком (…\dist\data, …\data)
            string me = Path.GetDirectoryName(Application.ExecutablePath);
            Add(Path.Combine(me, "data"));
            Add(Path.Combine(me, "..", "dist", "data"));
            // папки проектов на рабочем столе, в документах, загрузках
            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            };
            foreach (var r in roots)
            {
                foreach (var d in SafeDirs(r))
                {
                    string name = Path.GetFileName(d).ToLowerInvariant();
                    if (name.Contains("dazzle") || name.Contains("pulse"))
                    {
                        Add(Path.Combine(d, "dist", "data"));
                        Add(Path.Combine(d, "data"));
                        foreach (var sub in SafeDirs(d)) { Add(Path.Combine(sub, "dist", "data")); Add(Path.Combine(sub, "data")); }
                    }
                }
            }
            // старые папки в AppData
            foreach (var n in OldNames) Add(Path.Combine(Local, n));
            return found.OrderByDescending(LastUsed).ToList();
        }

        static IEnumerable<string> SafeDirs(string d)
        {
            try { return Directory.Exists(d) ? Directory.GetDirectories(d) : new string[0]; } catch { return new string[0]; }
        }

        static DateTime LastUsed(string d)
        {
            DateTime t = DateTime.MinValue;
            foreach (var f in new[] { "library.json", "settings.json" })
                try { var w = File.GetLastWriteTimeUtc(Path.Combine(d, f)); if (w > t && File.Exists(Path.Combine(d, f))) t = w; } catch { }
            return t;
        }

        public static string Describe(string dir)
        {
            int n = 0;
            foreach (var s in new[] { "sounds", "replays" })
                try { n += Directory.Exists(Path.Combine(dir, s)) ? Directory.GetFiles(Path.Combine(dir, s), "*", SearchOption.AllDirectories).Length : 0; } catch { }
            return n > 0 ? $"{n} файл(ов) звуков и откатов" : "настройки";
        }

        static string DesktopLnk(string name) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), name + ".lnk");
        static string MenuLnk(string name) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), name + ".lnk");

        // ---------------------------------------------------------------- установка
        public static void Install(Options o, Action<string, double> report)
        {
            string dir = Path.GetFullPath(o.Dir.Trim());
            string exe = Path.Combine(dir, Exe);

            report("Закрываю запущенную программу…", 0.02);
            foreach (var n in new[] { AppName }.Concat(OldNames))
                foreach (var p in Process.GetProcessesByName(n))
                    try { p.Kill(); p.WaitForExit(5000); } catch { }
            Thread.Sleep(400);

            // файлы программы
            Directory.CreateDirectory(dir);
            var asm = Assembly.GetExecutingAssembly();
            var payload = asm.GetManifestResourceNames().Where(r => r.StartsWith("payload/")).ToList();
            if (payload.Count == 0) throw new InvalidOperationException("Внутри установщика нет файлов программы — пересоберите его через build.bat.");
            long total = payload.Sum(r => { using (var s = asm.GetManifestResourceStream(r)) return s.Length; }), done = 0;
            foreach (var r in payload)
            {
                string target = Path.Combine(dir, r.Substring("payload/".Length));
                string tmp = target + ".new";
                using (var src = asm.GetManifestResourceStream(r))
                using (var dst = File.Create(tmp))
                {
                    var buf = new byte[1 << 20];
                    int read;
                    while ((read = src.Read(buf, 0, buf.Length)) > 0)
                    {
                        dst.Write(buf, 0, read);
                        done += read;
                        report("Копирую PulsePad…", 0.05 + 0.45 * done / Math.Max(1, total));
                    }
                }
                Retry(() => { if (File.Exists(target)) File.Delete(target); File.Move(tmp, target); });
            }
            File.WriteAllText(Path.Combine(dir, "installed.flag"), "Поставлено установщиком. Данные — в %LOCALAPPDATA%\\PulsePad.");

            // библиотека старой версии
            if (!string.IsNullOrEmpty(o.MigrateFrom) && HasLibrary(o.MigrateFrom) && !HasLibrary(DataDir))
                Migrate(o.MigrateFrom, report);

            report("Ярлыки и регистрация…", 0.95);
            foreach (var n in OldNames)
            {
                try { File.Delete(DesktopLnk(n)); } catch { }
                try { File.Delete(MenuLnk(n)); } catch { }
            }
            Shortcut(MenuLnk(AppName), exe);
            if (o.Desktop) Shortcut(DesktopLnk(AppName), exe);
            else try { File.Delete(DesktopLnk(AppName)); } catch { }

            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                foreach (var n in OldNames) k.DeleteValue(n, false);
                if (o.Autostart) k.SetValue(AppName, $"\"{exe}\"");
                else k.DeleteValue(AppName, false);
            }
            using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", AppName);
                k.SetValue("DisplayVersion", Version);
                k.SetValue("Publisher", AppName);
                k.SetValue("DisplayIcon", exe + ",0");
                k.SetValue("InstallLocation", dir);
                k.SetValue("UninstallString", $"\"{exe}\" --uninstall");
                k.SetValue("QuietUninstallString", $"\"{exe}\" --uninstall");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                try { k.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024), RegistryValueKind.DWord); } catch { }
            }

            report("Готово", 1);
            if (o.Launch)
                try { Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = dir, UseShellExecute = true }); } catch { }
        }

        static void Migrate(string from, Action<string, double> report)
        {
            string to = DataDir;
            // старая папка в AppData — просто переименовать
            if (Path.GetDirectoryName(from).Equals(Local, StringComparison.OrdinalIgnoreCase) && !Directory.Exists(to))
            {
                try { Directory.Move(from, to); return; } catch { }
            }
            var files = Directory.GetFiles(from, "*", SearchOption.AllDirectories);
            long total = files.Sum(f => { try { return new FileInfo(f).Length; } catch { return 0L; } }), done = 0;
            foreach (var f in files)
            {
                string rel = f.Substring(from.Length).TrimStart('\\');
                string dst = Path.Combine(to, rel);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    File.Copy(f, dst, true);
                }
                catch { }
                try { done += new FileInfo(f).Length; } catch { }
                report("Переношу библиотеку: " + rel, 0.5 + 0.43 * done / Math.Max(1, total));
            }
            // абсолютные пути на старую папку → на новую
            foreach (var j in new[] { "library.json", "settings.json" })
            {
                string p = Path.Combine(to, j);
                if (!File.Exists(p)) continue;
                try
                {
                    string s = File.ReadAllText(p);
                    string a = from.Replace("\\", "\\\\"), b = to.Replace("\\", "\\\\");
                    int i;
                    while ((i = s.IndexOf(a, StringComparison.OrdinalIgnoreCase)) >= 0) s = s.Substring(0, i) + b + s.Substring(i + a.Length);
                    File.WriteAllText(p, s);
                }
                catch { }
            }
        }

        static void Shortcut(string lnk, string exe)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(lnk));
                var t = Type.GetTypeFromProgID("WScript.Shell");
                object sh = Activator.CreateInstance(t);
                object l = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
                var lt = l.GetType();
                lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, l, new object[] { exe });
                lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, l, new object[] { Path.GetDirectoryName(exe) });
                lt.InvokeMember("IconLocation", BindingFlags.SetProperty, null, l, new object[] { exe + ",0" });
                lt.InvokeMember("Description", BindingFlags.SetProperty, null, l, new object[] { "PulsePad — саундборд с мгновенным повтором" });
                lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, l, null);
            }
            catch { }
        }

        static void Retry(Action a)
        {
            for (int i = 0; ; i++)
            {
                try { a(); return; }
                catch (IOException) when (i < 20) { Thread.Sleep(250); }
                catch (UnauthorizedAccessException) when (i < 20) { Thread.Sleep(250); }
            }
        }
    }

    // ============================================================== окно
    /// <summary>Полоса прогресса в цвет программы (стандартная — зелёная и не слушается тёмной темы).</summary>
    sealed class Bar : Control
    {
        double _v;
        public double Value { get => _v; set { _v = Math.Max(0, Math.Min(1, value)); Invalidate(); } }
        public Bar() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(SetupForm.Panel);
            int w = (int)(Width * _v);
            if (w > 0) using (var b = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, Math.Max(1, Width), Height), SetupForm.Accent, SetupForm.Accent2, 0f))
                e.Graphics.FillRectangle(b, 0, 0, w, Height);
        }
    }

    sealed class SetupForm : Form
    {
        public static readonly Color Bg = Color.FromArgb(17, 19, 25), Footer = Color.FromArgb(24, 27, 35), Panel = Color.FromArgb(34, 38, 48),
                                     Line = Color.FromArgb(56, 61, 75), Text0 = Color.FromArgb(236, 239, 245), Muted = Color.FromArgb(146, 152, 168),
                                     Accent = Color.FromArgb(46, 140, 255), Accent2 = Color.FromArgb(80, 205, 255);

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        readonly Options _o = Installer.Defaults();
        readonly TextBox _dir = new TextBox();
        readonly CheckBox _desk = new CheckBox(), _auto = new CheckBox(), _launch = new CheckBox(), _mig = new CheckBox();
        readonly Label _migPath = new Label(), _status = new Label(), _progTitle = new Label();
        readonly Bar _bar = new Bar();
        readonly Button _install = new Button(), _cancel = new Button(), _browse = new Button(), _migPick = new Button();
        readonly Panel _opts = new Panel { Dock = DockStyle.Fill }, _prog = new Panel { Dock = DockStyle.Fill, Visible = false };
        bool _busy, _done;

        public SetupForm()
        {
            Text = "Установка PulsePad " + Installer.Version;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 10f);
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(600, 520);
            BackColor = Bg;
            ForeColor = Text0;

            // ---- шапка
            var head = new Panel { Dock = DockStyle.Top, Height = 96, BackColor = Bg };
            var logo1 = new Label { Text = "PULSE", Font = new Font("Segoe UI Black", 20f), ForeColor = Color.White, AutoSize = true, Location = new Point(30, 22) };
            var logo2 = new Label { Text = "PAD", Font = new Font("Segoe UI Black", 20f), ForeColor = Accent2, AutoSize = true };
            head.Controls.Add(logo1);
            head.Controls.Add(logo2);
            head.Layout += (s, e) => logo2.Location = new Point(logo1.Right - 6, logo1.Top);
            head.Controls.Add(new Label { Text = "Саундборд с мгновенным повтором голоса  ·  версия " + Installer.Version, ForeColor = Muted, AutoSize = true, Location = new Point(32, 62) });

            // ---- страница настроек
            int x = 30, w = 540, y = 6;
            _opts.Controls.Add(Caption("ПАПКА ПРОГРАММЫ", x, y)); y += 24;
            _dir.Text = _o.Dir;
            _dir.SetBounds(x, y + 2, w - 116, 28);
            Style(_dir);
            Style(_browse, "Обзор…");
            _browse.SetBounds(x + w - 106, y, 106, 32);
            _browse.Click += (s, e) =>
            {
                using (var d = new FolderBrowserDialog { Description = "Куда поставить PulsePad", SelectedPath = _dir.Text })
                    if (d.ShowDialog(this) == DialogResult.OK)
                        _dir.Text = d.SelectedPath.EndsWith("PulsePad", StringComparison.OrdinalIgnoreCase) ? d.SelectedPath : Path.Combine(d.SelectedPath, "PulsePad");
            };
            _opts.Controls.Add(_dir);
            _opts.Controls.Add(_browse);
            y += 54;

            _opts.Controls.Add(Caption("БИБЛИОТЕКА ЗВУКОВ", x, y)); y += 24;
            Style(_mig, "Перенести звуки, откаты и настройки из старой версии");
            _mig.SetBounds(x, y, w - 116, 26);
            _opts.Controls.Add(_mig);
            Style(_migPick, "Другая…");
            _migPick.SetBounds(x + w - 106, y - 3, 106, 32);
            _migPick.Click += (s, e) => PickLibrary();
            _opts.Controls.Add(_migPick);
            y += 30;
            _migPath.SetBounds(x + 22, y, w - 22, 42);
            _migPath.ForeColor = Muted;
            _migPath.AutoEllipsis = true;
            _opts.Controls.Add(_migPath);
            ShowMigration();
            y += 58;

            _opts.Controls.Add(Caption("ДОПОЛНИТЕЛЬНО", x, y)); y += 24;
            Style(_desk, "Ярлык на рабочем столе"); _desk.Checked = _o.Desktop; _desk.SetBounds(x, y, w, 26); _opts.Controls.Add(_desk); y += 30;
            Style(_auto, "Запускать вместе с Windows"); _auto.Checked = _o.Autostart; _auto.SetBounds(x, y, w, 26); _opts.Controls.Add(_auto); y += 30;
            Style(_launch, "Открыть PulsePad после установки"); _launch.Checked = true; _launch.SetBounds(x, y, w, 26); _opts.Controls.Add(_launch);

            // ---- страница прогресса
            _progTitle.Text = "Устанавливаю PulsePad…";
            _progTitle.Font = new Font("Segoe UI Semibold", 14f);
            _progTitle.SetBounds(x, 60, w, 34);
            _bar.SetBounds(x, 110, w, 8);
            _status.SetBounds(x, 130, w, 48);
            _status.ForeColor = Muted;
            _status.AutoEllipsis = true;
            _prog.Controls.Add(_progTitle);
            _prog.Controls.Add(_bar);
            _prog.Controls.Add(_status);

            // ---- низ с кнопками
            var foot = new Panel { Dock = DockStyle.Bottom, Height = 76, BackColor = Footer };
            foot.Paint += (s, e) => { using (var pen = new Pen(Line)) e.Graphics.DrawLine(pen, 0, 0, foot.Width, 0); };
            Style(_install, Installer.ExistingDir() != null ? "Обновить" : "Установить", primary: true);
            _install.SetBounds(600 - 30 - 160, 18, 160, 40);
            _install.Click += (s, e) => { if (_done) Close(); else Start(); };
            Style(_cancel, "Отмена");
            _cancel.SetBounds(_install.Left - 12 - 120, 18, 120, 40);
            _cancel.Click += (s, e) => Close();
            foot.Controls.Add(_install);
            foot.Controls.Add(_cancel);

            Controls.Add(_opts);
            Controls.Add(_prog);
            Controls.Add(foot);
            Controls.Add(head);
            AcceptButton = _install;
            FormClosing += (s, e) => { if (_busy) e.Cancel = true; };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // тёмный заголовок окна (Windows 10 20H1+ / 11)
            int on = 1;
            try { if (DwmSetWindowAttribute(Handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(Handle, 19, ref on, 4); } catch { }
            int cap = Bg.R | Bg.G << 8 | Bg.B << 16;
            try { DwmSetWindowAttribute(Handle, 35, ref cap, 4); } catch { }   // цвет заголовка (Windows 11)
        }

        void PickLibrary()
        {
            using (var d = new FolderBrowserDialog { Description = "Папка старой версии (или её папка data с library.json)" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string p = d.SelectedPath;
                if (!Installer.HasLibrary(p) && Installer.HasLibrary(Path.Combine(p, "data"))) p = Path.Combine(p, "data");
                if (!Installer.HasLibrary(p) && Installer.HasLibrary(Path.Combine(p, "dist", "data"))) p = Path.Combine(p, "dist", "data");
                if (!Installer.HasLibrary(p)) { MessageBox.Show(this, "В этой папке нет библиотеки PulsePad / DazzlePad (library.json).", "PulsePad"); return; }
                _o.MigrateFrom = p;
                ShowMigration();
            }
        }

        void ShowMigration()
        {
            if (Installer.HasLibrary(Installer.DataDir))
            {
                _mig.Checked = false; _mig.Visible = false; _migPick.Visible = false;
                _migPath.Left = _mig.Left;
                _migPath.Top = _mig.Top;
                _migPath.Text = "Библиотека уже на месте, её не тронем:\n" + Installer.DataDir;
            }
            else if (_o.MigrateFrom != null)
            {
                _mig.Visible = true; _mig.Checked = true;
                _migPath.Text = _o.MigrateFrom + "\n" + Installer.Describe(_o.MigrateFrom);
            }
            else
            {
                _mig.Visible = true; _mig.Checked = false; _mig.Enabled = false;
                _migPath.Text = "Старая библиотека не найдена — начнёте с чистой.\nЕсли она есть, нажмите «Другая…» и укажите папку.";
            }
        }

        void Start()
        {
            if (string.IsNullOrWhiteSpace(_dir.Text)) return;
            _o.Dir = _dir.Text;
            _o.Desktop = _desk.Checked;
            _o.Autostart = _auto.Checked;
            _o.Launch = _launch.Checked;
            if (!_mig.Checked) _o.MigrateFrom = null;
            _busy = true;
            _opts.Visible = false;
            _prog.Visible = true;
            _install.Visible = false;
            _cancel.Visible = false;
            var t = new Thread(() =>
            {
                string err = null;
                try
                {
                    Installer.Install(_o, (text, p) => BeginInvoke(new Action(() => { _status.Text = text; _bar.Value = p; })));
                }
                catch (Exception ex) { err = ex.Message; }
                BeginInvoke(new Action(() =>
                {
                    _busy = false;
                    if (err != null)
                    {
                        _progTitle.Text = "Не получилось установить";
                        _status.Text = err;
                        _status.ForeColor = Color.FromArgb(255, 120, 120);
                        _install.Text = "Повторить";
                        _install.Visible = true;
                        _cancel.Visible = true;
                        _opts.Visible = true;
                        _prog.Visible = false;
                        MessageBox.Show(this, err, "PulsePad", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }
                    if (_o.Launch) { Close(); return; }
                    _done = true;
                    _progTitle.Text = "PulsePad установлен";
                    _status.Text = "Ярлык — в «Пуске»" + (_o.Desktop ? " и на рабочем столе" : "") + ".\nУдалить можно в «Параметры → Приложения».";
                    _install.Text = "Готово";
                    _install.Visible = true;
                }));
            }) { IsBackground = true };
            t.Start();
        }

        static Label Caption(string text, int x, int y) =>
            new Label { Text = text, ForeColor = Muted, Font = new Font("Segoe UI Semibold", 8.5f), AutoSize = true, Location = new Point(x, y) };

        static void Style(TextBox t)
        {
            t.BackColor = Panel;
            t.ForeColor = Text0;
            t.BorderStyle = BorderStyle.FixedSingle;
        }

        static void Style(CheckBox c, string text)
        {
            c.Text = text;
            c.ForeColor = Text0;
            c.FlatStyle = FlatStyle.Flat;
            c.FlatAppearance.BorderColor = Line;
            c.FlatAppearance.CheckedBackColor = Accent;
            c.Cursor = Cursors.Hand;
        }

        static void Style(Button b, string text, bool primary = false)
        {
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.BackColor = primary ? Accent : Panel;
            b.ForeColor = Color.White;
            b.FlatAppearance.BorderSize = primary ? 0 : 1;
            b.FlatAppearance.BorderColor = Line;
            b.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(76, 160, 255) : Color.FromArgb(46, 51, 64);
            b.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(30, 115, 220) : Color.FromArgb(40, 44, 56);
            b.Cursor = Cursors.Hand;
            b.UseVisualStyleBackColor = false;
            if (primary) b.Font = new Font("Segoe UI Semibold", 10.5f);
        }
    }
}
