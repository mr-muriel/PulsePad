using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using DazzlePad.Audio;
using DazzlePad.Controls;
using DazzlePad.Core;

namespace DazzlePad.Views
{
    public partial class SettingsWindow : Window
    {
        readonly AppSettings _s;
        readonly string _themeAtOpen;
        bool _saved;
        const string DefaultSysDev = "По умолчанию (как в Windows)";
        readonly Dictionary<string, HotkeyBox> _hk = new();
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "PulsePad";

        public SettingsWindow()
        {
            InitializeComponent();
            Nav.SelectedIndex = 0;
            _s = App.Settings.Clone();
            _themeAtOpen = ThemeManager.Current;
            BuildThemePicker();
            Closed += (_, _) => { if (!_saved && ThemeManager.Current != _themeAtOpen) ThemeManager.Apply(_themeAtOpen); };

            // --- устройства
            var ins = Devices.Inputs();
            var outs = Devices.Outputs();
            var def = new AudioDevice(-1, "", "По умолчанию (как в Windows)");
            var auto = new AudioDevice(-1, "", "Авто — найти VB-Cable");
            MicCombo.ItemsSource = new[] { def }.Concat(ins).ToList();
            CableCombo.ItemsSource = new[] { auto }.Concat(outs).ToList();
            MonCombo.ItemsSource = new[] { def }.Concat(outs).ToList();
            Select(MicCombo, _s.MicDevice);
            Select(CableCombo, _s.CableDevice);
            Select(MonCombo, _s.MonitorDevice);
            MonEnabled.IsChecked = _s.MonitorEnabled;
            MicOvBox.IsChecked = MicOverride.Active;
            ExclusiveBox.IsChecked = _s.CableExclusive;
            GainSlider.Value = _s.MicGain;
            LatencyCombo.ItemsSource = new Dictionary<int, string>
            {
                [30] = "30 мс — минимальная (может трещать)",
                [60] = "60 мс — рекомендуется",
                [100] = "100 мс — стабильная",
                [160] = "160 мс — для слабых ПК",
            };
            LatencyCombo.SelectedValue = new[] { 30, 60, 100, 160 }.OrderBy(v => Math.Abs(v - _s.LatencyMs)).First();

            // --- откат
            ReplayEnabled.IsChecked = _s.ReplayEnabled;
            BufSlider.Value = _s.ReplayBufferSec;
            QuickSlider.Value = _s.QuickReplaySec;
            PickMic.IsChecked = _s.ReplayMic;
            PickSys.IsChecked = _s.ReplaySystem;
            PickOwn.IsChecked = _s.ReplayOwnSounds;
            BuildApps();
            var sysDevs = new List<string> { DefaultSysDev };
            sysDevs.AddRange(Devices.RenderEndpoints().Where(n => !Devices.IsCable(n)));
            if (_s.SystemDevice.Length > 0 && !sysDevs.Contains(_s.SystemDevice)) sysDevs.Add(_s.SystemDevice);
            SysDevCombo.ItemsSource = sysDevs;
            SysDevCombo.SelectedItem = _s.SystemDevice.Length > 0 ? _s.SystemDevice : DefaultSysDev;
            NormalizeBox.IsChecked = _s.ReplayNormalize;
            SyncSettingsBox.IsChecked = _s.SyncSettings;
            AutoAppsBox.IsChecked = _s.ReplayAutoApps;
            OverlayToastBox.IsChecked = _s.OverlayToasts;
            var corners = new[] { ("tl", "arrow-up-left", "Слева сверху"), ("tr", "arrow-up-right", "Справа сверху"), ("bl", "arrow-down-left", "Слева снизу"), ("br", "arrow-down-right", "Справа снизу") };
            OverlayChips(ToastCornerPanel, corners, _s.OverlayCorner, v => _s.OverlayCorner = v);
            OverlayChips(IndicatorModePanel, new[] { ("game", "", "Только поверх игр (на весь экран)"), ("always", "", "Всегда"), ("off", "", "Не показывать") }, _s.IndicatorMode, v => _s.IndicatorMode = v);
            OverlayChips(IndicatorCornerPanel, corners, _s.IndicatorCorner, v => _s.IndicatorCorner = v);
            BuildIgnore();
            MaxSlider.Value = _s.MaxReplays;

            // --- хоткеи
            int row = 0;
            foreach (var (id, title) in MainWindow.GlobalActions)
            {
                HotkeyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var label = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 12, 12, 0) };
                var box = new HotkeyBox { Value = MainWindow.GetActionHotkey(_s, id), Margin = new Thickness(0, 12, 0, 0) };
                Grid.SetRow(label, row);
                Grid.SetRow(box, row);
                Grid.SetColumn(box, 1);
                HotkeyGrid.Children.Add(label);
                HotkeyGrid.Children.Add(box);
                _hk[id] = box;
                row++;
            }

            // --- поведение
            RetriggerCombo.ItemsSource = new Dictionary<string, string>
            {
                ["restart"] = "Начать сначала",
                ["toggle"] = "Остановить",
                ["overlap"] = "Наложить ещё одну копию",
            };
            RetriggerCombo.SelectedValue = _s.Retrigger;
            TrayBox.IsChecked = _s.CloseToTray;
            MinimizedBox.IsChecked = _s.StartMinimized;
            AutostartBox.IsChecked = IsAutostart();

            // --- куда выводить
            if (_s.OutputMode == "mic") OutMic.IsChecked = true; else OutCable.IsChecked = true;
            BuildHookList();
            UpdateSyncStatus();
            _statusTimer.Tick += (_, _) => UpdateHookStatus();
            _statusTimer.Start();
            Closed += (_, _) => _statusTimer.Stop();

            UpdateTexts();
        }

        // ------------------------------------------------ разделы
        void Nav_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (Sections == null) return;
            for (int i = 0; i < Sections.Children.Count; i++)
                Sections.Children[i].Visibility = i == Nav.SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
            Body.ScrollToTop();
        }

        // ------------------------------------------------ «в приложения» (встраивание, как у Soundpad)
        readonly System.Windows.Threading.DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(1) };
        readonly Dictionary<string, TextBlock> _hookStates = new(StringComparer.OrdinalIgnoreCase);
        bool _busy;
        DateTime _oldApoCheckAt = DateTime.MinValue;

        void OutMode_Checked(object sender, RoutedEventArgs e)
        {
            bool mic = OutMic.IsChecked == true;
            MicModePanel.Visibility = mic ? Visibility.Visible : Visibility.Collapsed;
            CableModeHint.Visibility = mic ? Visibility.Collapsed : Visibility.Visible;
            CablePanel.Visibility = mic ? Visibility.Collapsed : Visibility.Visible;
            CablePanel2.Visibility = mic ? Visibility.Collapsed : Visibility.Visible;
            UpdateHookStatus();
        }

        void BuildHookList()
        {
            HookList.Children.Clear();
            _hookStates.Clear();
            if (_s.HookApps.Count == 0)
            {
                var none = new TextBlock { Text = "Пусто — добавьте Discord или игру кнопкой «Приложение».", Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
                none.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                HookList.Children.Add(none);
            }
            foreach (var app in _s.HookApps.ToList())
            {
                var name = new TextBlock { Text = app, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
                var state = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
                state.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(name);
                info.Children.Add(state);
                var del = new Button { Content = Ui.Ico("x"), ToolTip = "Убрать из списка", Padding = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                del.SetResourceReference(FrameworkElement.StyleProperty, "GhostBtn");
                string a = app;
                del.Click += (_, _) => { _s.HookApps.RemoveAll(x => x.Equals(a, StringComparison.OrdinalIgnoreCase)); _s.HookAppsOff.RemoveAll(x => x.Equals(a, StringComparison.OrdinalIgnoreCase)); BuildHookList(); };
                var on = new CheckBox { IsChecked = !_s.HookAppsOff.Contains(app, StringComparer.OrdinalIgnoreCase), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), ToolTip = "Играть звуки в это приложение" };
                on.Click += (_, _) => { _s.HookAppsOff.RemoveAll(x => x.Equals(a, StringComparison.OrdinalIgnoreCase)); if (on.IsChecked != true) _s.HookAppsOff.Add(a); };
                var row = new DockPanel { Margin = new Thickness(8, 6, 4, 6) };
                DockPanel.SetDock(del, Dock.Right);
                row.Children.Add(del);
                row.Children.Add(on);
                row.Children.Add(info);
                HookList.Children.Add(row);
                _hookStates[app] = state;
            }
            UpdateHookStatus();
        }

        void AddHookApp_Click(object sender, RoutedEventArgs e)
        {
            var picked = AppPicker.Pick(this, _s.HookApps,
                "В микрофон отмеченных программ PulsePad будет подмешивать звуки — например, Discord или игра с голосовым чатом. Программа должна быть запущена, чтобы попасть в список.");
            if (picked == null) return;
            var games = picked.Where(x => HookManager.IsAntiCheatGame(x) && !_s.HookApps.Contains(x, StringComparer.OrdinalIgnoreCase)).ToList();
            if (games.Count > 0 && !Dlg.Confirm(this,
                    string.Join(", ", games) + " — похоже на игру с античитом.\n\n"
                    + $"Чтобы игра спокойно запустилась, PulsePad подключится к ней не сразу, а через {_s.HookGameDelaySec} с после запуска — как если бы вы открыли PulsePad уже после игры.\n\n"
                    + "Учтите: античит может счесть это посторонней программой. Если боитесь за аккаунт — используйте режим «Через виртуальный кабель».",
                    "Игра с античитом", "Добавить"))
                picked = picked.Except(games).ToList();
            foreach (var p in picked)
                if (!_s.HookApps.Contains(p, StringComparer.OrdinalIgnoreCase)) _s.HookApps.Add(p);
            BuildHookList();
        }

        void UpdateHookStatus()
        {
            if (_busy) return;
            if (DateTime.UtcNow >= _oldApoCheckAt)   // реестр читаем не чаще раза в 5 с
            {
                _oldApoCheckAt = DateTime.UtcNow.AddSeconds(5);
                bool oldApo = ApoInstaller.DllInstalled || ApoInstaller.ListMics().Any(m => m.Configured);
                OldApoPanel.Visibility = oldApo ? Visibility.Visible : Visibility.Collapsed;
            }

            bool saved = App.Settings.OutputMode == "mic" && OutMic.IsChecked == true;
            var snap = App.Audio.Hooks.Snapshot().ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var (app, tb) in _hookStates)
            {
                string text; string brush = "MutedBrush";
                if (_s.HookAppsOff.Contains(app, StringComparer.OrdinalIgnoreCase)) text = "выключено: звуки сюда не идут";
                else if (!saved || !snap.TryGetValue(app, out var st)) text = "начнёт работать после «Сохранить»";
                else switch (st.State)
                {
                    case HookManager.State.Connected: text = "подключено"; brush = "Accent2Brush"; break;
                    case HookManager.State.Waiting: text = st.Detail.Length > 0 && st.Detail != "не запущено" ? st.Detail : "ждём запуска приложения"; break;
                    default: text = st.Detail; brush = "WarnBrush"; break;
                }
                tb.Text = text;
                tb.SetResourceReference(TextBlock.ForegroundProperty, brush);
            }

            string status; string sbrush;
            if (OutMic.IsChecked != true) { status = ""; sbrush = "MutedBrush"; }
            else if (!saved) { status = "нажмите «Сохранить», чтобы включить"; sbrush = "WarnBrush"; }
            else if (_s.HookApps.Count == 0) { status = "добавьте хотя бы одно приложение"; sbrush = "WarnBrush"; }
            else if (App.Audio.InjectStale) { status = "приложение включило микрофон ещё до PulsePad — перезайдите в голосовой канал (выйти и зайти снова)"; sbrush = "WarnBrush"; }
            else if (App.Audio.InjectAlive) { status = "работает — приложение слушает микрофон, звуки уходят"; sbrush = "Accent2Brush"; }
            else if (App.Audio.Hooks.AnyConnected) { status = "подключено. Звуки пойдут, как только приложение включит микрофон (зайдите в голосовой канал)"; sbrush = "Accent2Brush"; }
            else if (!App.Audio.InjectConnected) { status = "нет связи: " + App.Audio.InjectError; sbrush = "WarnBrush"; }
            else { status = "ждём, пока вы запустите приложение из списка"; sbrush = "MutedBrush"; }
            ApoStatus.Text = status;
            ApoStatus.SetResourceReference(TextBlock.ForegroundProperty, sbrush);
        }

        async void RemoveApo_Click(object sender, RoutedEventArgs e)
        {
            if (Dlg.Show(this, "Убрать старый модуль PulsePad из всех микрофонов Windows и вернуть их настройки как было?\n\nПонадобятся права администратора, звук Windows на секунду пропадёт.",
                                "Микрофоны", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _busy = true;
            RemoveApoBtn.IsEnabled = false;
            ApoStatus.Text = "подтвердите запрос администратора Windows…";
            ApoStatus.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
            var res = await ApoInstaller.RunElevatedAsync("remove", new List<string>(), "efx");
            _busy = false;
            _oldApoCheckAt = DateTime.MinValue;
            RemoveApoBtn.IsEnabled = true;
            App.Audio.Start();   // аудиослужба перезапускалась — заново открываем устройства
            UpdateHookStatus();
            if (!res.Ok)
                Dlg.Show(this, res.Message + "\n\nПодробности: " + System.IO.Path.Combine(MicFeed.DefaultFolder, "install.log"),
                                "Не получилось", MessageBoxButton.OK, MessageBoxImage.Warning);
            else
                Dlg.Show(this, "Старый модуль удалён, микрофоны как были.\n\nЕсли идёт звонок в Discord — выйдите из Discord через трей и откройте снова: после перезапуска звука Windows он сам микрофон не находит.",
                                "Готово", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        // ------------------------------------------------ синхронизация через OneDrive
        void UpdateSyncStatus()
        {
            string od = SyncManager.SuggestOneDrive() ?? "";
            if (Paths.Synced)
            {
                SyncStatus.Text = "включена — " + Paths.Lib;
                SyncStatus.SetResourceReference(TextBlock.ForegroundProperty, "Accent2Brush");
            }
            else if (!string.IsNullOrWhiteSpace(App.Settings.SyncFolder))
            {
                SyncStatus.Text = "папка недоступна: " + App.Settings.SyncFolder + " (OneDrive запущен?)";
                SyncStatus.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
            }
            else
            {
                SyncStatus.Text = "выключена — библиотека только на этом компьютере";
                SyncStatus.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            }
            SyncOneDriveBtn.Visibility = od.Length > 0 && !string.Equals(od, Paths.Lib, StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible : Visibility.Collapsed;
            SyncOneDriveBtn.ToolTip = od;
            SyncOffBtn.Visibility = Paths.Synced || !string.IsNullOrWhiteSpace(App.Settings.SyncFolder) ? Visibility.Visible : Visibility.Collapsed;
        }

        void SyncOneDrive_Click(object sender, RoutedEventArgs e)
        {
            var od = SyncManager.SuggestOneDrive();
            if (od == null)
            {
                Dlg.Show(this, "OneDrive на этом компьютере не найден. Войдите в OneDrive (значок облака у часов) или выберите папку вручную.",
                         "Синхронизация", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            SwitchLibrary(od);
        }

        void SyncPick_Click(object sender, RoutedEventArgs e)
        {
            using var dlg = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Папка библиотеки PulsePad (в OneDrive, Google Drive, Яндекс Диске…) — одна и та же на обоих компьютерах",
                UseDescriptionForTitle = true,
                SelectedPath = SyncManager.SuggestOneDrive() ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            };
            if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
            SwitchLibrary(dlg.SelectedPath);
        }

        void SyncOff_Click(object sender, RoutedEventArgs e)
        {
            if (!Dlg.Confirm(this, "Библиотека скопируется на этот компьютер и дальше будет храниться только здесь. В облачной папке файлы останутся.",
                             "Выключить синхронизацию?", "Выключить")) return;
            SwitchLibrary(null);
        }

        /// <summary>Перенос библиотеки в папку (null — обратно на компьютер), слияние с тем, что там уже есть, перезапуск.</summary>
        void SwitchLibrary(string? folder)
        {
            if (folder != null)
            {
                bool other = System.IO.File.Exists(System.IO.Path.Combine(folder, "library.json"));
                string text = other
                    ? $"В папке уже есть библиотека PulsePad (видимо, с другого компьютера):\n{folder}\n\nЗвуки этого компьютера добавятся к ней, ничего не пропадёт. Потом PulsePad перезапустится."
                    : $"Библиотека этого компьютера скопируется в папку:\n{folder}\n\nПотом включите синхронизацию на втором компьютере с той же папкой. PulsePad перезапустится.";
                if (!Dlg.Confirm(this, text, "Включить синхронизацию?", "Включить")) return;
            }
            App.Audio.StopAll();
            App.Library.Save();
            Mouse.OverrideCursor = Cursors.Wait;
            SyncManager.Result res;
            try { res = SyncManager.Switch(folder); }
            finally { Mouse.OverrideCursor = null; }
            if (!res.Ok)
            {
                Dlg.Show(this, res.Message, "Не получилось", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            App.Settings.SyncFolder = folder ?? "";
            _s.SyncFolder = App.Settings.SyncFolder;
            App.Settings.Save();
            Dlg.Show(this, (res.Copied > 0 ? $"Скопировано файлов: {res.Copied}. " : "") + "PulsePad перезапустится с новой папкой библиотеки.",
                     "Готово", MessageBoxButton.OK, MessageBoxImage.Information);
            App.Restart();
        }

        void ApoLog_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                System.IO.Directory.CreateDirectory(MicFeed.DefaultFolder);
                Process.Start("explorer.exe", $"\"{MicFeed.DefaultFolder}\"");
            }
            catch { }
        }

        // ------------------------------------------------ приложения для отката
        void BuildApps()
        {
            AppsPanel.Children.Clear();
            bool sys = PickSys.IsChecked == true;
            foreach (var app in _s.ReplayApps.ToList())
            {
                string name = app;
                var cb = new CheckBox
                {
                    Content = name,
                    IsChecked = !_s.ReplayAppsOff.Contains(name, StringComparer.OrdinalIgnoreCase),
                    IsEnabled = !sys,
                    ToolTip = sys ? "Уже входит во «Весь звук ПК»" : "Правый клик — убрать из списка",
                };
                cb.SetResourceReference(StyleProperty, "CheckChip");
                ToolTipService.SetShowOnDisabled(cb, true);
                cb.Checked += (_, _) => _s.ReplayAppsOff.RemoveAll(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
                cb.Unchecked += (_, _) => { if (!_s.ReplayAppsOff.Contains(name, StringComparer.OrdinalIgnoreCase)) _s.ReplayAppsOff.Add(name); };
                cb.MouseRightButtonUp += (_, e) =>
                {
                    var m = new ContextMenu();
                    var mi = new MenuItem { Header = Ui.Label("trash-2", $"Убрать «{name}»") };
                    mi.Click += (_, _) =>
                    {
                        _s.ReplayApps.RemoveAll(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
                        _s.ReplayAppsOff.RemoveAll(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
                        BuildApps();
                    };
                    m.Items.Add(mi);
                    m.PlacementTarget = cb;
                    m.IsOpen = true;
                    e.Handled = true;
                };
                AppsPanel.Children.Add(cb);
            }
            AppsHint.Text = _s.ReplayApps.Count == 0
                ? "Например, только Discord или только игра. Добавьте приложение — и его звук будет писаться отдельно."
                : sys ? "Сейчас отмечен «Весь звук ПК» — он уже включает все приложения. Снимите его, чтобы писать только выбранные."
                      : "Пишутся только отмеченные приложения. Правый клик по приложению — убрать из списка.";
        }

        void PickSys_Click(object sender, RoutedEventArgs e) => BuildApps();

        void OverlayChips(WrapPanel panel, (string id, string icon, string label)[] items, string current, Action<string> set)
        {
            panel.Children.Clear();
            string group = Guid.NewGuid().ToString("N");
            foreach (var (id, icon, label) in items)
            {
                var rb = new RadioButton { Content = icon.Length > 0 ? Ui.Label(icon, label) : label, GroupName = group, IsChecked = id == current, Margin = new Thickness(0, 0, 4, 4) };
                rb.SetResourceReference(StyleProperty, "Chip");
                string v = id;
                rb.Checked += (_, _) => set(v);
                panel.Children.Add(rb);
            }
        }

        void AutoApps_Click(object sender, RoutedEventArgs e) { _s.ReplayAutoApps = AutoAppsBox.IsChecked == true; BuildIgnore(); }

        /// <summary>Приложения, которые попросили не записывать отдельно (✕ — снова записывать).</summary>
        void BuildIgnore()
        {
            IgnorePanel.Children.Clear();
            IgnorePanel.Visibility = _s.ReplayAutoApps && _s.ReplayAutoIgnore.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (IgnorePanel.Visibility != Visibility.Visible) return;
            var l = new TextBlock { Text = "Не записывать отдельно:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 6), FontSize = 12 };
            l.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            IgnorePanel.Children.Add(l);
            foreach (var app in _s.ReplayAutoIgnore.ToList())
            {
                var b = new Button { Content = Ui.Label("x", app, 13, 6), Padding = new Thickness(8, 0, 8, 0), MinHeight = 28, Margin = new Thickness(0, 0, 6, 6), ToolTip = "Снова записывать отдельно" };
                b.SetResourceReference(StyleProperty, "GhostBtn");
                string a = app;
                b.Click += (_, _) => { _s.ReplayAutoIgnore.RemoveAll(x => string.Equals(x, a, StringComparison.OrdinalIgnoreCase)); BuildIgnore(); };
                IgnorePanel.Children.Add(b);
            }
        }

        void AddApp_Click(object sender, RoutedEventArgs e)
        {
            var picked = AppPicker.Pick(this, _s.ReplayApps);
            if (picked == null || picked.Count == 0) return;
            foreach (var p in picked)
                if (!_s.ReplayApps.Contains(p, StringComparer.OrdinalIgnoreCase)) _s.ReplayApps.Add(p);
            PickSys.IsChecked = false;   // иначе приложения не будут писаться отдельно
            BuildApps();
        }

        // ------------------------------------------------ темы
        readonly List<Border> _themeCards = new();

        void BuildThemePicker()
        {
            ThemePanel.Children.Clear();
            _themeCards.Clear();
            foreach (var t in ThemeManager.All)
            {
                var bg = new SolidColorBrush(ThemeManager.Parse(t.Bg));
                var panel = new SolidColorBrush(ThemeManager.Parse(t.Panel));
                var alt = new SolidColorBrush(ThemeManager.Parse(t.PanelAlt));
                var acc = new SolidColorBrush(ThemeManager.Parse(t.Accent));
                var acc2 = new SolidColorBrush(ThemeManager.Parse(t.Accent2));

                // мини-превью: боковая панель, лента и пэды
                var preview = new Grid { Height = 62, Margin = new Thickness(0, 0, 0, 7) };
                preview.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
                preview.ColumnDefinitions.Add(new ColumnDefinition());
                var side = new Border { Background = panel, CornerRadius = new CornerRadius(6, 0, 0, 6) };
                var body = new Border { Background = bg, CornerRadius = new CornerRadius(0, 6, 6, 0), Padding = new Thickness(7) };
                Grid.SetColumn(body, 1);
                var tape = new StackPanel { Orientation = Orientation.Horizontal, Height = 20, Margin = new Thickness(0, 0, 0, 7) };
                foreach (var (up, down) in new[] { (3, 2), (8, 4), (5, 8), (9, 6), (4, 3), (7, 9), (10, 5), (3, 7), (6, 4), (9, 3), (5, 6), (8, 8), (4, 2) })
                {
                    var bar = new Grid { Width = 4, Margin = new Thickness(0, 0, 2, 0) };
                    bar.Children.Add(new Border { Background = acc, Height = up, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 10) });
                    bar.Children.Add(new Border { Background = acc2, Height = down, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 11, 0, 0) });
                    tape.Children.Add(bar);
                }
                var pads = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Height = 21, Margin = new Thickness(0, 0, -4, 0) };
                for (int i = 0; i < 3; i++)
                    pads.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = i == 1 ? acc : alt, Margin = new Thickness(0, 0, 4, 0) });
                var bodyStack = new StackPanel();
                bodyStack.Children.Add(tape);
                bodyStack.Children.Add(pads);
                body.Child = bodyStack;
                preview.Children.Add(side);
                preview.Children.Add(body);

                var name = new TextBlock { Text = t.Name, FontWeight = FontWeights.SemiBold, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                var stack = new StackPanel();
                stack.Children.Add(preview);
                if (t.IsCustom)
                {
                    // своя тема: изменить / удалить
                    var row = new DockPanel();
                    var del = MiniBtn(Ui.Ico("trash-2"), "Удалить тему", () =>
                    {
                        if (!Dlg.Confirm(this, "Тему нельзя будет вернуть.", $"Удалить тему «{t.Name}»?", "Удалить", danger: true)) return;
                        bool wasPicked = _s.Theme == t.Id;
                        ThemeManager.DeleteCustom(t.Id);
                        if (wasPicked) { _s.Theme = "neon"; ThemeManager.Apply("neon"); }
                        BuildThemePicker();
                    });
                    var ed = MiniBtn(Ui.Ico("pencil"), "Изменить тему", () => EditTheme(t.Id));
                    DockPanel.SetDock(del, Dock.Right);
                    DockPanel.SetDock(ed, Dock.Right);
                    row.Children.Add(del);
                    row.Children.Add(ed);
                    row.Children.Add(name);
                    stack.Children.Add(row);
                }
                else stack.Children.Add(name);

                var card = new Border
                {
                    Width = 136,
                    Padding = new Thickness(8),
                    Margin = new Thickness(0, 0, 10, 10),
                    CornerRadius = new CornerRadius(10),
                    BorderThickness = new Thickness(2),
                    Cursor = Cursors.Hand,
                    Tag = t.Id,
                    Child = stack,
                };
                card.SetResourceReference(Border.BackgroundProperty, "PanelAltBrush");
                card.MouseLeftButtonUp += (_, _) => PickTheme(t.Id);
                _themeCards.Add(card);
                ThemePanel.Children.Add(card);
            }
            // «+ своя тема»
            var plus = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var big = Ui.Ico("plus", 24).Tint("AccentBrush");
            big.Margin = new Thickness(0, 0, 0, 6);
            plus.Children.Add(big);
            plus.Children.Add(new TextBlock { Text = "Своя тема", FontWeight = FontWeights.SemiBold, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center });
            var add = new Border
            {
                Width = 136, MinHeight = 105, Padding = new Thickness(8), Margin = new Thickness(0, 0, 10, 10),
                CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(2), Cursor = Cursors.Hand, Child = plus,
                ToolTip = "Создать тему на основе текущей",
            };
            add.SetResourceReference(Border.BackgroundProperty, "PanelAltBrush");
            add.MouseLeftButtonUp += (_, _) => EditTheme(null);
            ThemePanel.Children.Add(add);
            HighlightTheme(_s.Theme);
        }

        Button MiniBtn(object glyph, string tip, Action a)
        {
            var b = new Button { Content = glyph, ToolTip = tip, Padding = new Thickness(5, 0, 5, 0), MinHeight = 24, Margin = new Thickness(2, -4, 0, -4) };
            b.SetResourceReference(StyleProperty, "GhostBtn");
            b.Click += (_, e) => { e.Handled = true; a(); };
            b.PreviewMouseLeftButtonUp += (_, e) => e.Handled = false;
            return b;
        }

        void EditTheme(string? id)
        {
            var w = new ThemeEditorWindow(id) { Owner = this };
            if (w.ShowDialog() == true)
            {
                _s.Theme = w.SavedId;
                BuildThemePicker();
            }
        }

        void PickTheme(string id)
        {
            _s.Theme = id;
            ThemeManager.Apply(id);
            HighlightTheme(id);
        }

        void HighlightTheme(string id)
        {
            foreach (var c in _themeCards)
            {
                if ((string)c.Tag == id) c.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
                else c.BorderBrush = Brushes.Transparent;
            }
        }

        static void Select(ComboBox cb, string name)
        {
            var items = (List<AudioDevice>)cb.ItemsSource;
            cb.SelectedItem = string.IsNullOrEmpty(name)
                ? items[0]
                : items.FirstOrDefault(d => d.Index >= 0 && (d.Name == name || d.Display == name)) ?? items[0];
        }

        static string Picked(ComboBox cb) => (cb.SelectedItem as AudioDevice) is { Index: >= 0 } d ? d.Name : "";

        void Any_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateTexts();

        void UpdateTexts()
        {
            if (GainText == null || BufText == null || QuickText == null || MaxText == null) return;
            if (GainSlider == null || BufSlider == null || QuickSlider == null || MaxSlider == null) return;
            GainText.Text = $"{GainSlider.Value * 100:0}%";
            BufText.Text = $"{BufSlider.Value:0} с  (~{BufSlider.Value * 48000 * 4 * 2 / 1024 / 1024:0} МБ памяти)";
            QuickText.Text = $"{QuickSlider.Value:0} с";
            MaxText.Text = MaxSlider.Value <= 0 ? "без ограничения" : $"{MaxSlider.Value:0}";
        }

        void Drag_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        void VbCable_Click(object sender, RoutedEventArgs e) => OpenUrl("https://vb-audio.com/Cable/");

        void OpenData_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start("explorer.exe", $"\"{Paths.Lib}\""); } catch { }
        }

        static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }

        static bool IsAutostart()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(RunKey);
                return k?.GetValue(RunName) != null;
            }
            catch { return false; }
        }

        static void SetAutostart(bool on)
        {
            try
            {
                using var k = Registry.CurrentUser.CreateSubKey(RunKey);
                if (on) k.SetValue(RunName, $"\"{Environment.ProcessPath}\"");
                else k.DeleteValue(RunName, false);
                k.DeleteValue("Pulsepad", false);   // старые названия
                k.DeleteValue("DazzlePad", false);
            }
            catch { }
        }

        void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

        void Save_Click(object sender, RoutedEventArgs e)
        {
            // хоткеи + конфликты
            foreach (var (id, _) in MainWindow.GlobalActions) MainWindow.SetActionHotkey(_s, id, _hk[id].Value);
            foreach (var (id, _) in MainWindow.GlobalActions)
            {
                string combo = MainWindow.GetActionHotkey(_s, id);
                if (combo.Length == 0) continue;
                var owner = MainWindow.HotkeyOwner(combo, null, id, _s);
                if (owner == null) continue;
                var r = Dlg.Show(this, $"{Input.Hotkey.Pretty(combo)} уже занято: {owner}.\nПереназначить?",
                                        "Горячие клавиши", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (r == MessageBoxResult.Cancel) return;
                if (r == MessageBoxResult.Yes) MainWindow.ReleaseHotkey(combo, null, id, _s);
                else MainWindow.SetActionHotkey(_s, id, "");
            }

            _s.MicDevice = Picked(MicCombo);
            _s.CableDevice = Picked(CableCombo);
            _s.MonitorDevice = Picked(MonCombo);
            _s.MonitorEnabled = MonEnabled.IsChecked == true;
            bool wantOverride = MicOvBox.IsChecked == true;
            _s.CableExclusive = ExclusiveBox.IsChecked == true;
            _s.OutputMode = OutMic.IsChecked == true ? "mic" : "cable";
            if (_s.OutputMode == "mic") wantOverride = false;   // в режиме «в приложения» подмена микрофона Windows не нужна
            _s.MicGain = (float)GainSlider.Value;
            if (LatencyCombo.SelectedValue is int lat) _s.LatencyMs = lat;

            _s.ReplayEnabled = ReplayEnabled.IsChecked == true;
            _s.ReplayBufferSec = (int)BufSlider.Value;
            _s.QuickReplaySec = (int)QuickSlider.Value;
            _s.ReplayMic = PickMic.IsChecked == true;
            _s.ReplaySystem = PickSys.IsChecked == true;
            _s.ReplayOwnSounds = PickOwn.IsChecked == true;
            _s.SystemDevice = SysDevCombo.SelectedItem is string sd && sd != DefaultSysDev ? sd : "";
            _s.ReplayNormalize = NormalizeBox.IsChecked == true;
            _s.SyncSettings = SyncSettingsBox.IsChecked == true;
            _s.OverlayToasts = OverlayToastBox.IsChecked == true;
            _s.MaxReplays = (int)MaxSlider.Value;

            _s.Retrigger = RetriggerCombo.SelectedValue as string ?? "restart";
            _s.CloseToTray = TrayBox.IsChecked == true;
            _s.StartMinimized = MinimizedBox.IsChecked == true;
            SetAutostart(AutostartBox.IsChecked == true);

            var old = App.Settings;
            bool restart = old.MicDevice != _s.MicDevice || old.CableDevice != _s.CableDevice || old.MonitorDevice != _s.MonitorDevice
                        || old.MonitorEnabled != _s.MonitorEnabled || old.LatencyMs != _s.LatencyMs || old.ReplayBufferSec != _s.ReplayBufferSec
                        || old.SystemDevice != _s.SystemDevice || old.CableExclusive != _s.CableExclusive
                        || old.OutputMode != _s.OutputMode || old.ReplayOwnSounds != _s.ReplayOwnSounds;

            // живые значения из нижней панели главного окна не затираем
            _s.ToOthersVolume = old.ToOthersVolume;
            _s.MonitorVolume = old.MonitorVolume;
            _s.MicPassthrough = old.MicPassthrough;
            _s.MuteMicWhilePlaying = old.MuteMicWhilePlaying;
            _s.WindowWidth = old.WindowWidth;
            _s.WindowHeight = old.WindowHeight;
            _s.MicOverride = old.MicOverride;
            _s.MicOverrideSavedId = old.MicOverrideSavedId;
            _s.MicOverrideSavedName = old.MicOverrideSavedName;

            _s.Theme = ThemeManager.Current;
            old.CopyFrom(_s);
            old.Save();
            App.Audio.Hooks.ApplyRoutes();
            _saved = true;
            if (wantOverride != MicOverride.Active && Owner is MainWindow mw) mw.SetMicOverride(wantOverride);
            else if (restart) App.Audio.Start();
            else System.Threading.Tasks.Task.Run(() => { try { App.Audio.Replay.SyncApps(); } catch { } });
            DialogResult = true;
        }
    }
}
