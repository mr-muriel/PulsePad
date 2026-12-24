using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using DazzlePad.Audio;
using DazzlePad.Controls;
using DazzlePad.Core;

namespace DazzlePad.Views
{
    public partial class ReplayWindow : Window
    {
        readonly MainWindow _main;
        float[] _audio = Array.Empty<float>();
        List<StemAudio> _stems = new();   // все дорожки буфера (для сохранения — чтобы потом редактировать галочками)
        int _preset;
        bool _settingPreset, _building, _forceClose;
        int _tickCount;
        readonly Dictionary<string, Ellipse> _appDots = new(StringComparer.OrdinalIgnoreCase);
        const int Sr = AudioEngine.SampleRate;

        static AppSettings S => App.Settings;
        static ReplayRecorder Rec => App.Audio.Replay;

        public ReplayWindow(MainWindow main)
        {
            _main = main;
            InitializeComponent();
            _preset = S.QuickReplaySec;
            Wave.SelectionChanged += UpdateSelText;
            Wave.UserEdited += () =>
            {
                _settingPreset = true;
                foreach (var rb in Presets.Children.OfType<RadioButton>()) rb.IsChecked = false;
                _settingPreset = false;
            };
            Closing += OnClosing;
            PreviewKeyDown += OnKey;
            Rec.SourcesChanged += () => Dispatcher.BeginInvoke(new Action(() => { if (IsVisible) BuildSources(); }));
        }

        public void OpenFresh()
        {
            BuildSources();
            Snapshot();
            NameBox.Text = $"Откат {DateTime.Now:HH.mm.ss}";
            if (!IsVisible) Show();
            Activate();
            Topmost = false;
            Topmost = true;
            Focus();
        }

        // ------------------------------------------------ галочки источников
        void BuildSources()
        {
            _building = true;
            Sources.Children.Clear();
            _appDots.Clear();

            Sources.Children.Add(Chip("mic", Ui.Label("mic", "Мой микрофон"), S.ReplayMic, true,
                App.Audio.MicActive ? "Ваш голос" : "Микрофон не подключён — будет тишина"));
            Sources.Children.Add(Chip("system", Ui.Label("volume-2", "Весь звук ПК"), S.ReplaySystem, true,
                "Всё, что играет в наушниках: друзья в Discord, игра, видео, звуки PulsePad"));

            Sources.Children.Add(RoutingPanel.OwnSoundsChip(() => { BuildSources(); _main.RefreshReplayInfo(); }));

            // свои приложения + найденные сами (те, что играли звук за время буфера)
            foreach (var st in Rec.AppStatus(takePeaks: false).Where(a => !a.Auto || a.Heard))
            {
                string app = st.Name;
                var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
                SetDot(dot, st.Running);
                _appDots[app] = dot;
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(dot);
                content.Children.Add(new TextBlock { Text = app, VerticalAlignment = VerticalAlignment.Center });

                string tip = S.ReplaySystem
                    ? "Уже входит во «Весь звук ПК». Снимите ту галочку, чтобы выбрать отдельные приложения (дорожка сохранится в любом случае — её можно включить потом в редакторе)."
                    : st.Auto ? "Найдено само: это приложение играло звук. Правый клик — не записывать его отдельно."
                    : st.Running ? "Запущено — звук пишется"
                    : !string.IsNullOrEmpty(st.Error) ? "Не удалось подключиться: " + st.Error
                    : "Не запущено — звук начнёт писаться, как только приложение откроется";
                var chip = Chip("app:" + app, content, !S.ReplayAppsOff.Contains(app, StringComparer.OrdinalIgnoreCase), !S.ReplaySystem, tip);
                bool auto = st.Auto;
                chip.MouseRightButtonUp += (_, e) => { AppMenu(app, chip, auto); e.Handled = true; };
                Sources.Children.Add(chip);
            }

            var add = new Button { Content = Ui.Label("plus", "Приложение"), Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(12, 0, 12, 0), ToolTip = "Писать в откат звук отдельной программы (Discord, игра…)" };
            add.SetResourceReference(StyleProperty, "GhostBtn");
            add.Click += (_, _) => AddApps();
            Sources.Children.Add(add);
            _building = false;
        }

        static void SetDot(Ellipse dot, bool running) =>
            dot.SetResourceReference(Shape.FillProperty, running ? "Accent2Brush" : "MutedBrush");

        CheckBox Chip(string tag, object content, bool isChecked, bool enabled, string tip)
        {
            var cb = new CheckBox { Content = content, Tag = tag, IsChecked = isChecked, IsEnabled = enabled, ToolTip = tip };
            cb.SetResourceReference(StyleProperty, "CheckChip");
            ToolTipService.SetShowOnDisabled(cb, true);
            cb.Checked += Source_Toggled;
            cb.Unchecked += Source_Toggled;
            return cb;
        }

        void Source_Toggled(object sender, RoutedEventArgs e)
        {
            if (_building || sender is not CheckBox cb) return;
            bool on = cb.IsChecked == true;
            string tag = cb.Tag?.ToString() ?? "";
            if (tag == "mic") S.ReplayMic = on;
            else if (tag == "system") S.ReplaySystem = on;
            else if (tag.StartsWith("app:"))
            {
                string app = tag.Substring(4);
                S.ReplayAppsOff.RemoveAll(a => string.Equals(a, app, StringComparison.OrdinalIgnoreCase));
                if (!on) S.ReplayAppsOff.Add(app);
            }
            S.Save();

            // сохраняем выделение («последние N с» или ручное)
            double len = Wave.SelEnd - Wave.SelStart, back = Wave.Duration - Wave.SelEnd;
            bool wasPreset = Presets.Children.OfType<RadioButton>().Any(r => r.IsChecked == true);
            if (tag == "system") BuildSources();   // включить/выключить галочки приложений
            Snapshot();
            if (!wasPreset && len > 0 && Wave.Duration > 0)
            {
                double end = Math.Max(0, Wave.Duration - back);
                Wave.SetSelection(Math.Max(0, end - len), end, user: true);
            }
            _main.RefreshReplayInfo();
        }

        void AddApps()
        {
            var picked = AppPicker.Pick(this, S.ReplayApps);
            if (picked == null || picked.Count == 0) return;
            foreach (var p in picked)
                if (!S.ReplayApps.Contains(p, StringComparer.OrdinalIgnoreCase)) S.ReplayApps.Add(p);
            if (S.ReplaySystem)
            {
                // чтобы выбранные приложения реально сработали, «весь звук ПК» снимаем
                S.ReplaySystem = false;
                _main.Notify("«Весь звук ПК» выключен — теперь пишутся только выбранные приложения");
            }
            S.Save();
            BuildSources();
            Task.Run(() => { try { Rec.SyncApps(); } catch { } });
            HintText.Text = "Приложение подключится за пару секунд. Звук пишется с этого момента.";
        }

        void AppMenu(string app, FrameworkElement target, bool auto)
        {
            var m = new ContextMenu();
            if (auto)
            {
                var pin = new MenuItem { Header = Ui.Label("pin", $"Всегда писать «{app}»") };
                pin.Click += (_, _) =>
                {
                    if (!S.ReplayApps.Contains(app, StringComparer.OrdinalIgnoreCase)) S.ReplayApps.Add(app);
                    S.Save();
                    BuildSources();
                    Task.Run(() => { try { Rec.SyncApps(); } catch { } });
                };
                var ign = new MenuItem { Header = Ui.Label("ban", $"Не записывать «{app}» отдельно") };
                ign.Click += (_, _) =>
                {
                    if (!S.ReplayAutoIgnore.Contains(app, StringComparer.OrdinalIgnoreCase)) S.ReplayAutoIgnore.Add(app);
                    S.ReplayAppsOff.RemoveAll(a => string.Equals(a, app, StringComparison.OrdinalIgnoreCase));
                    S.Save();
                    Task.Run(() => { try { Rec.SyncApps(); } catch { } });
                    BuildSources();
                    Snapshot();
                };
                m.Items.Add(pin);
                m.Items.Add(ign);
                m.PlacementTarget = target;
                m.IsOpen = true;
                return;
            }
            var mi = new MenuItem { Header = Ui.Label("trash-2", $"Убрать «{app}» из списка") };
            mi.Click += (_, _) =>
            {
                S.ReplayApps.RemoveAll(a => string.Equals(a, app, StringComparison.OrdinalIgnoreCase));
                S.ReplayAppsOff.RemoveAll(a => string.Equals(a, app, StringComparison.OrdinalIgnoreCase));
                S.Save();
                BuildSources();
                Task.Run(() => { try { Rec.SyncApps(); } catch { } });
                Snapshot();
            };
            m.Items.Add(mi);
            m.PlacementTarget = target;
            m.IsOpen = true;
        }

        // ------------------------------------------------ буфер
        void Snapshot()
        {
            App.Audio.StopKey(AudioEngine.PreviewKey);
            var pick = Rec.DefaultPick();
            _stems = Rec.GetStems(null, pick);
            _audio = pick.Any ? StemMix.Mix(_stems, x => x.On) : Array.Empty<float>();
            Wave.EmptyText = pick.Any ? "Буфер пока пуст — скажите что-нибудь или включите звук" : "Отметьте хотя бы одну галочку выше";
            Wave.SetAudio(_audio, Sr);
            ApplyPreset(_preset, check: true);
            SubText.Text = $"В буфере {MainWindow.Fmt(Wave.Duration)} из {MainWindow.Fmt(Rec.CapacitySec)}, {MainWindow.DescribePick(pick)}";
        }

        void ApplyPreset(int sec, bool check)
        {
            double d = Wave.Duration;
            if (sec <= 0 || sec >= d) Wave.SetSelection(0, d);
            else Wave.SetSelection(d - sec, d);
            if (check)
            {
                _settingPreset = true;
                foreach (var rb in Presets.Children.OfType<RadioButton>())
                    rb.IsChecked = int.TryParse(rb.Tag?.ToString(), out int t) && t == sec;
                _settingPreset = false;
            }
        }

        void Preset_Checked(object sender, RoutedEventArgs e)
        {
            if (_settingPreset || sender is not RadioButton rb) return;
            if (!int.TryParse(rb.Tag?.ToString(), out int sec)) return;
            _preset = sec;
            ApplyPreset(sec, check: false);
        }

        void UpdateSelText()
        {
            SelText.Text = Wave.Duration <= 0 ? "" :
                $"Выбрано {Wave.SelEnd - Wave.SelStart:0.0} с: от {Rel(Wave.SelStart)} до {Rel(Wave.SelEnd)}";
        }

        string Rel(double t)
        {
            double back = Wave.Duration - t;
            return back < 0.05 ? "сейчас" : $"-{back:0.0} с";
        }

        float[] Selected()
        {
            int a = Math.Clamp((int)(Wave.SelStart * Sr), 0, _audio.Length);
            int b = Math.Clamp((int)(Wave.SelEnd * Sr), a, _audio.Length);
            var res = new float[b - a];
            Array.Copy(_audio, a, res, 0, res.Length);
            return res;
        }

        // ------------------------------------------------ прослушивание
        void Preview_Click(object sender, RoutedEventArgs e) => TogglePreview();

        void TogglePreview()
        {
            if (App.Audio.IsPlaying(AudioEngine.PreviewKey))
            {
                App.Audio.StopKey(AudioEngine.PreviewKey);
                return;
            }
            var sel = Selected();
            if (sel.Length == 0) return;
            float gain = 1f;
            if (S.ReplayNormalize)
            {
                float peak = sel.Max(v => Math.Abs(v));
                if (peak > 1e-3f) gain = 0.89f / peak;
            }
            bool ok = App.Audio.Play(AudioEngine.PreviewKey, AudioLoader.MonoToStereo(sel, gain), 1f, false, toCable: false, toMonitor: true);
            if (!ok) HintText.Text = "Наушники не подключены — прослушивание недоступно";
        }

        /// <summary>Вызывается таймером главного окна ~30 раз в секунду.</summary>
        public void Tick(Dictionary<string, double> progress)
        {
            if (!IsVisible) return;
            if (progress.TryGetValue(AudioEngine.PreviewKey, out double p))
            {
                Wave.Playhead = Wave.SelStart + p * (Wave.SelEnd - Wave.SelStart);
                Ui.SetLabel(PreviewBtn, "stop-fill", "Стоп");
            }
            else
            {
                Wave.Playhead = double.NaN;
                Ui.SetLabel(PreviewBtn, "play-fill", "Прослушать");
            }
            Wave.InvalidateVisual();

            if (++_tickCount % 15 == 0)   // раз в полсекунды — точки «приложение запущено»
                foreach (var st in Rec.AppStatus(takePeaks: false))
                    if (_appDots.TryGetValue(st.Name, out var dot)) SetDot(dot, st.Running);
        }

        // ------------------------------------------------ сохранение
        void Save_Click(object sender, RoutedEventArgs e) => Save(false);
        void SavePlay_Click(object sender, RoutedEventArgs e) => Save(true);

        async void Share_Click(object sender, RoutedEventArgs e)
        {
            var sel = Selected();
            if (sel.Length < Sr * 0.2)
            {
                HintText.Text = "Слишком короткий фрагмент — выделите хотя бы 0.2 с";
                return;
            }
            string name = string.IsNullOrWhiteSpace(NameBox.Text) ? $"Откат {DateTime.Now:HH.mm.ss}" : NameBox.Text.Trim();
            bool norm = App.Settings.ReplayNormalize;
            HintText.Text = "Готовлю mp3…";
            var path = await ShareHelper.ToClipboard(name, () => AudioLoader.MonoToStereo(norm ? StemMix.Normalize(sel) : sel));
            HintText.Text = ShareHelper.Describe(path);
            _main.Notify(ShareHelper.Describe(path));
        }

        void Save(bool play)
        {
            var sel = Selected();
            if (sel.Length < Sr * 0.2)
            {
                HintText.Text = "Слишком короткий фрагмент — выделите хотя бы 0.2 с";
                return;
            }
            App.Audio.StopKey(AudioEngine.PreviewKey);
            string name = string.IsNullOrWhiteSpace(NameBox.Text) ? $"Откат {DateTime.Now:HH.mm.ss}" : NameBox.Text.Trim();
            // дорожки того же куска — в редакторе можно будет включать/выключать источники
            int a = Math.Clamp((int)(Wave.SelStart * Sr), 0, _audio.Length);
            int b = Math.Clamp((int)(Wave.SelEnd * Sr), a, _audio.Length);
            var stems = _stems.Where(st => st.Data.Length == _audio.Length)
                              .Select(st => st with { Data = StemMix.Slice(st.Data, a, b, Sr) }).ToList();
            var snd = _main.SaveReplay(sel, name, stems);
            if (play) _main.PlaySound(snd);
            _main.Notify($"Сохранено: {snd.Name}{(play ? " — играет" : "")}");
            Hide();
        }

        // ------------------------------------------------ окно
        void Refresh_Click(object sender, RoutedEventArgs e) => Snapshot();
        void Close_Click(object sender, RoutedEventArgs e) => CloseSoft();

        void CloseSoft()
        {
            App.Audio.StopKey(AudioEngine.PreviewKey);
            Hide();
        }

        public void ForceClose()
        {
            _forceClose = true;
            Close();
        }

        void OnClosing(object? sender, CancelEventArgs e)
        {
            if (_forceClose) return;
            e.Cancel = true;
            CloseSoft();
        }

        void Header_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            bool inText = NameBox.IsKeyboardFocused;
            switch (e.Key)
            {
                case Key.Escape:
                    CloseSoft();
                    e.Handled = true;
                    break;
                case Key.Enter:
                    Save(true);
                    e.Handled = true;
                    break;
                case Key.Space when !inText:
                    TogglePreview();
                    e.Handled = true;
                    break;
                case >= Key.D1 and <= Key.D7 when !inText:
                    var rbs = Presets.Children.OfType<RadioButton>().ToList();
                    int i = e.Key - Key.D1;
                    if (i < rbs.Count) rbs[i].IsChecked = true;
                    e.Handled = true;
                    break;
            }
        }
    }
}
