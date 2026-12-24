using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using DazzlePad.Audio;
using DazzlePad.Controls;
using DazzlePad.Core;

namespace DazzlePad.Views
{
    /// <summary>
    /// Два независимых списка рядом: «Куда идут звуки» (в чей микрофон подмешиваем) и «Что пишется в откат» (чей звук записываем).
    /// Одно и то же приложение может стоять в обоих, и галочки друг на друга не влияют.
    /// </summary>
    public sealed class RoutingPanel : Grid
    {
        readonly MainWindow _main;
        readonly WrapPanel _out = new(), _rec = new();
        readonly TextBlock _outNote = Note(), _recNote = Note();
        static AppSettings S => App.Settings;
        static ReplayRecorder Rec => App.Audio.Replay;

        public RoutingPanel(MainWindow main, bool stacked)
        {
            _main = main;
            var left = Section("send", "Куда идут звуки", _out, _outNote);
            var right = Section("history", "Что пишется в откат", _rec, _recNote);
            if (stacked)
            {
                RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                SetRow(right, 1);
                right.Margin = new Thickness(0, 18, 0, 0);
            }
            else
            {
                ColumnDefinitions.Add(new ColumnDefinition());
                ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
                ColumnDefinitions.Add(new ColumnDefinition());
                SetColumn(right, 2);
            }
            Children.Add(left);
            Children.Add(right);
            Build();
        }

        static TextBlock Note()
        {
            var t = new TextBlock { FontSize = 12.5, LineHeight = 18, TextWrapping = TextWrapping.Wrap };
            t.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            return t;
        }

        static StackPanel Section(string icon, string title, WrapPanel chips, TextBlock note)
        {
            var head = Ui.Label(icon, title, 17, 9);
            ((TextBlock)head.Children[1]).FontSize = 15.5;
            ((TextBlock)head.Children[1]).FontWeight = FontWeights.SemiBold;
            head.Margin = new Thickness(0, 0, 0, 10);
            var sp = new StackPanel();
            sp.Children.Add(head);
            sp.Children.Add(chips);
            sp.Children.Add(note);
            return sp;
        }

        public void Build()
        {
            BuildOut();
            BuildRec();
        }

        CheckBox Chip(string icon, string text, bool on, bool enabled, string? tip, Action<bool> set)
        {
            var cb = new CheckBox { Content = Ui.Label(icon, text), IsChecked = on, IsEnabled = enabled, ToolTip = tip, Margin = new Thickness(0, 0, 6, 8) };
            cb.SetResourceReference(StyleProperty, "CheckChip");
            ToolTipService.SetShowOnDisabled(cb, true);
            cb.Click += (_, _) => { set(cb.IsChecked == true); S.Save(); _main.RefreshReplayInfo(); Build(); };
            return cb;
        }

        // ---------------------------------------------------------------- куда играть
        void BuildOut()
        {
            _out.Children.Clear();
            if (!App.Audio.InjectMode)
            {
                _outNote.Text = "Сейчас звуки идут через виртуальный кабель: их слышат во всех программах, где микрофоном выбран CABLE Output. "
                    + "Выбирать приложения по одному можно в режиме «В приложения»: Настройки, «Вывод звука».";
                return;
            }
            var states = App.Audio.Hooks.Snapshot().ToDictionary(x => x.Name, StringComparer.OrdinalIgnoreCase);
            var apps = S.HookApps.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var app in apps)
            {
                bool on = !S.HookAppsOff.Contains(app, StringComparer.OrdinalIgnoreCase);
                string tip = !on ? "Звуки сюда не идут" : states.TryGetValue(app, out var st) ? st.Detail : "";
                _out.Children.Add(Chip("app-window", app, on, true, tip.Length > 0 ? char.ToUpper(tip[0]) + tip[1..] : null, v => SetTarget(app, v)));
            }
            _outNote.Text = apps.Count == 0
                ? "Приложений пока нет. Добавьте Discord или игру: Настройки, «Вывод звука»."
                : apps.All(a => S.HookAppsOff.Contains(a, StringComparer.OrdinalIgnoreCase))
                    ? "Всё снято: звуки слышите только вы."
                    : "В микрофон отмеченных приложений. На запись отката не влияет.";
        }

        static void SetTarget(string app, bool on)
        {
            // список меняем целиком: его в это же время читает поток, который следит за приложениями
            var off = S.HookAppsOff.Where(a => !string.Equals(a, app, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!on) off.Add(app);
            S.HookAppsOff = off;
            App.Audio.Hooks.ApplyRoutes();
        }

        // ---------------------------------------------------------------- что писать
        void BuildRec()
        {
            _rec.Children.Clear();
            _rec.Children.Add(Chip("mic", "Мой микрофон", S.ReplayMic, true, null, v => S.ReplayMic = v));
            _rec.Children.Add(Chip("volume-2", "Весь звук ПК", S.ReplaySystem, true, "Всё, что играет в наушниках", v => S.ReplaySystem = v));
            _rec.Children.Add(OwnSoundsChip(() => { _main.RefreshReplayInfo(); Build(); }));
            foreach (var st in Rec.AppStatus(takePeaks: false).Where(a => !a.Auto || a.Heard))
            {
                string app = st.Name;
                _rec.Children.Add(Chip("app-window", app, !S.ReplayAppsOff.Contains(app, StringComparer.OrdinalIgnoreCase), !S.ReplaySystem,
                    S.ReplaySystem ? "Уже входит во «Весь звук ПК». Своя дорожка тоже сохраняется, её можно выключить потом в редакторе" : null,
                    v => { S.ReplayAppsOff.RemoveAll(a => string.Equals(a, app, StringComparison.OrdinalIgnoreCase)); if (!v) S.ReplayAppsOff.Add(app); }));
            }
            _recNote.Text = "Чей звук попадёт в сохранённый откат. На то, куда играют звуки, не влияет.";
        }

        /// <summary>«Звуки PulsePad»: попадают ли включённые вами звуки в «весь звук ПК».</summary>
        public static CheckBox OwnSoundsChip(Action after)
        {
            bool ok = S.ReplaySystem && ReplayRecorder.AppCaptureSupported;
            var cb = new CheckBox
            {
                Content = Ui.Label("music", "Звуки PulsePad"), IsChecked = S.ReplaySystem && S.ReplayOwnSounds, IsEnabled = ok, Margin = new Thickness(0, 0, 6, 8),
                ToolTip = !S.ReplaySystem ? "Без «Всего звука ПК» звуки PulsePad в откат не пишутся"
                        : !ReplayRecorder.AppCaptureSupported ? "Отделить их умеет Windows 10 версии 2004 и новее"
                        : "Снимите, чтобы включённые вами мемы не попадали в откат",
            };
            cb.SetResourceReference(StyleProperty, "CheckChip");
            ToolTipService.SetShowOnDisabled(cb, true);
            cb.Click += (_, _) =>
            {
                S.ReplayOwnSounds = cb.IsChecked == true;
                S.Save();
                Task.Run(() => { try { Rec.RestartSystem(); } catch { } });
                after();
            };
            return cb;
        }
    }
}
