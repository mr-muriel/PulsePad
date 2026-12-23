using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using DazzlePad.Audio;
using DazzlePad.Controls;
using DazzlePad.Core;

namespace DazzlePad.Views
{
    /// <summary>
    /// Редактор звука: вырезать, оставить кусок, копировать/вставить (в том числе между звуками), склеить с другим звуком,
    /// пауза, тишина, громкость, нарастание/затухание, задом наперёд, нормализация, отмена/повтор.
    /// У откатов — ещё галочки источников (мой микрофон / весь звук ПК / приложения): правки идут по всем дорожкам сразу.
    /// </summary>
    public static class AudioEditor
    {
        const string PreviewKey = "__edit__";
        /// <summary>Буфер обмена редактора — живёт между окнами: скопировали в одном звуке, вставили в другой.</summary>
        static AudioDoc.Clip? _clipboard;

        public static async void Show(MainWindow owner, Sound s, bool appendOnOpen = false)
        {
            int sr = AudioEngine.SampleRate;
            AudioDoc doc;
            try
            {
                doc = await Task.Run(() =>
                {
                    if (s.Stems.Count > 0)
                    {
                        try
                        {
                            var stems = s.Stems.Where(x => File.Exists(x.FullPath))
                                .Select(x => new StemAudio(x.Key, x.Title, AudioLoader.StereoToMono(AudioLoader.Decode(x.FullPath, sr)), x.On)).ToList();
                            if (stems.Count > 0 && stems.Select(x => x.Data.Length).Distinct().Count() == 1) return new AudioDoc(stems, sr);
                        }
                        catch { }
                    }
                    return new AudioDoc(App.Audio.Load(s.FullPath), sr);
                });
            }
            catch (Exception ex)
            {
                owner.Notify("Не удалось открыть: " + ex.Message);
                return;
            }
            new Session(owner, s, doc, appendOnOpen).Run();
        }

        sealed class Session
        {
            readonly MainWindow _owner;
            readonly Sound _s;
            readonly AudioDoc _doc;
            readonly bool _appendOnOpen;
            readonly int _sr;
            bool _sourcesChanged;
            Window _w = null!;
            readonly WaveformView _wave = new() { Height = 220, AbsoluteRuler = true, EditorMode = true };
            readonly TextBlock _info = new() { Margin = new Thickness(2, 10, 0, 0), FontSize = 13, TextWrapping = TextWrapping.Wrap };
            readonly TextBlock _status = new() { Margin = new Thickness(2, 4, 0, 0), FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
            readonly WrapPanel _sources = new();
            readonly Border _sourcesBox = new();
            readonly Button _play = new() { Content = Ui.Label("play-fill", "Слушать"), ToolTip = "Только вам, в эфир не уходит (Пробел)" };
            readonly CheckBox _keepCopy = new() { Content = "Сохранить как новый звук (оригинал оставить)", Margin = new Thickness(0, 12, 0, 0) };
            readonly List<(Button b, Func<bool> enabled)> _needs = new();
            Button _undo = null!, _redo = null!, _reset = null!;
            double _playFrom, _playLen;

            public Session(MainWindow owner, Sound s, AudioDoc doc, bool appendOnOpen)
            {
                _owner = owner;
                _s = s;
                _doc = doc;
                _appendOnOpen = appendOnOpen;
                _sr = doc.SampleRate;
            }

            bool Sel => _wave.HasSelection;
            (double a, double b) Range() => Sel ? (_wave.SelStart, _wave.SelEnd) : (0, _doc.Duration);
            static string F(double t) => TimeSpan.FromSeconds(Math.Max(0, t)).ToString(@"m\:ss\.ff");

            public void Run()
            {
                var title = new TextBlock { Text = $"Редактор — «{_s.Name}»", TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 18 };
                title.SetResourceReference(FrameworkElement.StyleProperty, "H2");
                var hint = new TextBlock
                {
                    Text = "Щелчок — поставить курсор, протянуть мышью — выделить кусок (Shift+щелчок — от курсора). "
                         + "Кнопки работают с выделенным куском; громкость и эффекты без выделения — со всем звуком.",
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 12),
                };
                hint.SetResourceReference(FrameworkElement.StyleProperty, "Muted");

                // ---- источники (у откатов)
                _sourcesBox.Child = _sources;
                _sourcesBox.CornerRadius = new CornerRadius(10);
                _sourcesBox.Padding = new Thickness(14, 8, 10, 0);
                _sourcesBox.Margin = new Thickness(0, 0, 0, 12);
                _sourcesBox.SetResourceReference(Border.BackgroundProperty, "PanelAltBrush");
                _sourcesBox.Visibility = _doc.Stems ? Visibility.Visible : Visibility.Collapsed;
                BuildChips();

                // ---- панель инструментов
                var tools = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
                void Group(string caption, params Button[] buttons)
                {
                    var g = new StackPanel { Margin = new Thickness(0, 0, 18, 6) };
                    var c = new TextBlock { Text = caption, Margin = new Thickness(2, 0, 0, 4) };
                    c.SetResourceReference(FrameworkElement.StyleProperty, "Caps");
                    g.Children.Add(c);
                    var row = new StackPanel { Orientation = Orientation.Horizontal };
                    foreach (var b in buttons) row.Children.Add(b);
                    g.Children.Add(row);
                    tools.Children.Add(g);
                }
                Group("Правка",
                    Tool(Ui.Label("scissors", "Вырезать"), "Убрать выделенный кусок, остальное склеить (Delete). С Ctrl+X — ещё и скопировать", () => Cut(false), () => Sel),
                    Tool(Ui.Label("crop", "Оставить"), "Оставить только выделенное — как обрезка", Crop, () => Sel),
                    Tool(Ui.Ico("clipboard"), "Копировать выделенное (Ctrl+C) — можно вставить и в другой звук", Copy, () => Sel),
                    Tool(Ui.Ico("clipboard-paste"), "Вставить скопированное в курсор (Ctrl+V); если есть выделение — заменить его", Paste, () => _clipboard != null),
                    Tool(Ui.Ico("volume-x"), "Заглушить выделенное (тишина, длина не меняется)", Silence, () => Sel));
                var pause = Tool(Ui.Label("pause-fill", "Пауза", 14, 8, tail: "chevron-down"), "Вставить тишину в курсор", () => { }, () => true);
                pause.Click += (_, _) => PauseMenu(pause);
                Group("Склейка",
                    Tool(Ui.Label("plus", "Вставить звук…"), "Вставить другой звук из библиотеки или с диска в курсор (или вместо выделения)", () => InsertSound(false), () => true),
                    Tool(Ui.Label("skip-forward", "Добавить в конец…"), "Приклеить другой звук в конец", () => InsertSound(true), () => true),
                    pause);
                Group("Звук",
                    Tool(Ui.Label("volume-2", "+3 дБ"), "Громче", () => Effect(d => d.Gain(Range().a, Range().b, 3), "громче на 3 дБ"), () => true),
                    Tool(Ui.Label("volume-1", "−3 дБ"), "Тише", () => Effect(d => d.Gain(Range().a, Range().b, -3), "тише на 3 дБ"), () => true),
                    Tool(Ui.Ico("gauge"), "Нормализовать: поднять громкость до максимума без искажений", () => Effect(d => d.Normalize(Range().a, Range().b), "нормализовано"), () => true),
                    Tool(Ui.Ico("trending-up"), "Плавное нарастание (выделенный кусок или весь звук)", () => Effect(d => d.FadeIn(Range().a, Range().b), "нарастание"), () => true),
                    Tool(Ui.Ico("trending-down"), "Плавное затухание", () => Effect(d => d.FadeOut(Range().a, Range().b), "затухание"), () => true),
                    Tool(Ui.Ico("move-horizontal"), "Задом наперёд", () => Effect(d => d.Reverse(Range().a, Range().b), "задом наперёд"), () => true));
                _undo = Tool(Ui.Ico("undo-2"), "Отменить (Ctrl+Z)", () => History(_doc.Undo), () => _doc.CanUndo);
                _redo = Tool(Ui.Ico("redo-2"), "Вернуть (Ctrl+Y)", () => History(_doc.Redo), () => _doc.CanRedo);
                _reset = Tool(Ui.Ico("rotate-ccw"), "Вернуть всё как было при открытии", () => { _doc.ResetAll(); _wave.Marks.Clear(); Refresh(0); }, () => _doc.CanUndo);
                Group("История", _undo, _redo, _reset);

                // ---- масштаб
                Button ZBtn(object text, string tip, Action act)
                {
                    var zb = new Button { Content = text, ToolTip = tip, Padding = new Thickness(9, 0, 9, 0), Margin = new Thickness(0, 0, 4, 0), MinWidth = 34, Focusable = false };
                    zb.SetResourceReference(FrameworkElement.StyleProperty, "GhostBtn");
                    zb.Click += (_, _) => act();
                    return zb;
                }
                var zoomText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 12, 0), FontSize = 12.5, FontWeight = FontWeights.SemiBold };
                zoomText.SetResourceReference(TextBlock.ForegroundProperty, "Accent2Brush");
                var zoomHint = new TextBlock { Text = "Колесо мыши — масштаб, Shift+колесо — прокрутка", VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
                zoomHint.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                var zoomBar = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
                zoomBar.Children.Add(ZBtn(Ui.Ico("minus"), "Отдалить", _wave.ZoomOut));
                zoomBar.Children.Add(ZBtn(Ui.Ico("plus"), "Приблизить", _wave.ZoomIn));
                zoomBar.Children.Add(ZBtn(Ui.Label("maximize-2", "К выделению"), "Растянуть выделенный кусок на всю ширину", () => { if (Sel) _wave.ZoomToSelection(); }));
                zoomBar.Children.Add(ZBtn("Весь звук", "Показать звук целиком", _wave.ZoomAll));
                zoomBar.Children.Add(zoomText);
                zoomBar.Children.Add(zoomHint);
                _wave.ViewChanged += () => zoomText.Text = _wave.Zoom > 1.01 ? $"×{_wave.Zoom:0.#}" : "";

                _wave.SetAudio(AudioLoader.StereoToMono(_doc.MixStereo()), _sr);
                _wave.SetCursor(0);
                _wave.SelectionChanged += UpdateUi;
                _wave.UserEdited += () => App.Audio.StopKey(PreviewKey);
                _info.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                _status.SetResourceReference(TextBlock.ForegroundProperty, "Accent2Brush");

                // ---- кнопки внизу
                _play.Focusable = false;
                _play.Click += (_, _) => TogglePlay();
                var cancel = new Button { Content = "Закрыть", Focusable = false };
                cancel.SetResourceReference(FrameworkElement.StyleProperty, "GhostBtn");
                cancel.Click += (_, _) => _w.Close();
                var ok = new Button { Content = "Сохранить", Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(22, 0, 22, 0), Focusable = false };
                ok.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryBtn");
                ok.Click += (_, _) => Save();
                var buttons = new DockPanel { Margin = new Thickness(0, 16, 0, 0), LastChildFill = false };
                DockPanel.SetDock(ok, Dock.Right);
                DockPanel.SetDock(cancel, Dock.Right);
                buttons.Children.Add(_play);
                buttons.Children.Add(ok);
                buttons.Children.Add(cancel);

                var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
                foreach (var el in new UIElement[] { title, hint, _sourcesBox, tools, _wave, zoomBar, _info, _status, _keepCopy, buttons }) panel.Children.Add(el);
                var root = new Border { Child = panel };
                root.SetResourceReference(FrameworkElement.StyleProperty, "DialogRoot");

                _w = new Window
                {
                    Owner = _owner, Width = 1080, SizeToContent = SizeToContent.Height, WindowStyle = WindowStyle.None, AllowsTransparency = true,
                    Background = System.Windows.Media.Brushes.Transparent, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = root, Title = "Редактор",
                };
                _w.SetResourceReference(Control.ForegroundProperty, "TextBrush");
                _w.SetResourceReference(Control.FontFamilyProperty, "UiFont");
                _w.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is Border or StackPanel or TextBlock) try { _w.DragMove(); } catch { } };
                _w.PreviewKeyDown += OnKey;
                _w.Closing += (_, e) =>
                {
                    if (_w.DialogResult == true || (!_doc.Dirty && !_sourcesChanged)) return;
                    if (!Dlg.Confirm(_w, "Правки не сохранены. Закрыть без сохранения?", "Закрыть редактор?", "Закрыть", danger: true)) e.Cancel = true;
                };

                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
                timer.Tick += (_, _) =>
                {
                    var pm = App.Audio.ProgressMap();
                    if (pm.TryGetValue(PreviewKey, out double p))
                    {
                        _wave.Playhead = _playFrom + p * _playLen;
                        Ui.SetLabel(_play, "stop-fill", "Стоп");
                    }
                    else
                    {
                        _wave.Playhead = double.NaN;
                        Ui.SetLabel(_play, "play-fill", "Слушать");
                    }
                    _wave.InvalidateVisual();
                };
                timer.Start();
                _w.Closed += (_, _) => { timer.Stop(); App.Audio.StopKey(PreviewKey); };
                if (_appendOnOpen) _w.Loaded += (_, _) => _w.Dispatcher.BeginInvoke(new Action(() => InsertSound(true)), DispatcherPriority.Background);
                UpdateUi();
                _w.ShowDialog();
            }

            Button Tool(object text, string tip, Action act, Func<bool> enabled)
            {
                var b = new Button { Content = text, ToolTip = tip, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 4, 0), MinWidth = 36, Focusable = false };
                b.SetResourceReference(FrameworkElement.StyleProperty, "ToolBtn");
                ToolTipService.SetShowOnDisabled(b, true);
                b.Click += (_, _) => act();
                _needs.Add((b, enabled));
                return b;
            }

            // ================================================================ источники
            void BuildChips()
            {
                _sources.Children.Clear();
                if (!_doc.Stems) return;
                var lbl = new TextBlock { Text = "Что слышно:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 8), FontSize = 13 };
                lbl.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                _sources.Children.Add(lbl);
                var chips = new List<(AudioDoc.Track t, CheckBox cb)>();
                void Gray()
                {
                    bool sys = _doc.Tracks.Any(t => t.Key == "system" && t.On);
                    foreach (var (t, cb) in chips)
                    {
                        cb.IsEnabled = !(sys && StemMix.IsApp(t.Key));
                        cb.ToolTip = cb.IsEnabled ? null : "Уже входит во «Весь звук ПК». Снимите ту галочку, чтобы выбрать отдельные приложения.";
                    }
                }
                foreach (var t in _doc.Tracks)
                {
                    var cb = new CheckBox { Content = Ui.Label(StemMix.IconFor(t.Key), StemMix.Clean(t.Title)), IsChecked = t.On, Focusable = false };
                    cb.SetResourceReference(FrameworkElement.StyleProperty, "CheckChip");
                    ToolTipService.SetShowOnDisabled(cb, true);
                    var track = t;
                    RoutedEventHandler h = (_, _) =>
                    {
                        track.On = cb.IsChecked == true;
                        _sourcesChanged = true;
                        Gray();
                        Refresh(null);
                    };
                    cb.Checked += h;
                    cb.Unchecked += h;
                    chips.Add((t, cb));
                    _sources.Children.Add(cb);
                }
                Gray();
            }

            // ================================================================ правки
            /// <summary>Перерисовать после правки. select — что выделить (null — оставить как было).</summary>
            void Refresh((double a, double b)? select, double? cursor = null)
            {
                App.Audio.StopKey(PreviewKey);
                double s0 = _wave.SelStart, e0 = _wave.SelEnd, c0 = _wave.CursorPos;
                bool had = _wave.HasSelection;
                int trackCount = _sources.Children.Count;
                _wave.ReplaceAudio(AudioLoader.StereoToMono(_doc.MixStereo()), _sr);
                if (select.HasValue && select.Value.b - select.Value.a >= WaveformView.MinSel) _wave.SetSelection(select.Value.a, select.Value.b);
                else if (cursor is double c) _wave.SetCursor(c);
                else if (had) _wave.SetSelection(s0, e0);
                else _wave.SetCursor(c0);
                if (_doc.Stems && trackCount != _doc.Tracks.Count + 1) BuildChips();
                UpdateUi();
            }

            void Refresh(double cursor) => Refresh(null, cursor);

            void Say(string text) => _status.Text = text;

            void Effect(Func<AudioDoc, bool> op, string what)
            {
                bool whole = !Sel;
                if (!op(_doc)) { Say("Здесь нечего менять."); return; }
                _wave.Marks.Clear();
                Refresh(null);
                Say("" + what + (whole ? " (весь звук)" : ""));
            }

            void Cut(bool toClipboard)
            {
                if (!Sel) return;
                var (a, b) = Range();
                if (toClipboard) _clipboard = _doc.Copy(a, b);
                if (!_doc.Delete(a, b)) { Say("Весь звук вырезать нельзя — что-то должно остаться."); return; }
                _wave.Marks.Clear();
                _wave.Marks.Add(a);
                Refresh(a);
                Say($"Вырезано {F(b - a)}" + (toClipboard ? " и скопировано" : ""));
            }

            void Crop()
            {
                if (!Sel) return;
                var (a, b) = Range();
                if (!_doc.Crop(a, b)) return;
                _wave.Marks.Clear();
                Refresh(0);
                Say($"Оставлено {F(b - a)}");
            }

            void Copy()
            {
                if (!Sel) return;
                var (a, b) = Range();
                _clipboard = _doc.Copy(a, b);
                Say($"Скопировано {F(b - a)} — вставьте сюда или в другой звук (Ctrl+V)");
                UpdateUi();
            }

            void Silence()
            {
                if (!Sel) return;
                Effect(d => d.Silence(Range().a, Range().b), "заглушено");
            }

            void Paste()
            {
                if (_clipboard == null) return;
                PutClip(_clipboard, atEnd: false, "вставлено");
            }

            /// <summary>Вставить кусок в курсор (вместо выделения, если оно есть) или в конец.</summary>
            void PutClip(AudioDoc.Clip clip, bool atEnd, string what)
            {
                double at;
                if (atEnd) at = _doc.Duration;
                else if (Sel)
                {
                    var (a, b) = Range();
                    if (b - a < _doc.Duration - 1e-6) _doc.Delete(a, b);
                    else { _doc.Silence(a, b); _doc.Crop(0, WaveformView.MinSel); }   // заменить весь звук: оставляем крошку и вставляем перед ней
                    at = a;
                }
                else at = _wave.CursorPos;
                at = Math.Clamp(at, 0, _doc.Duration);
                if (!_doc.Insert(at, clip, what)) return;
                double len = clip.Frames / (double)_sr;
                _wave.Marks.Clear();
                if (at > 0) _wave.Marks.Add(at);
                if (at + len < _doc.Duration - 1e-6) _wave.Marks.Add(at + len);
                Refresh((at, at + len));
                Say($"Вставлено, {what}: {F(len)}" + (_doc.Stems && clip.PerTrack == null ? " — на дорожку «Вставки»" : ""));
            }

            async void InsertSound(bool atEnd)
            {
                var pick = SoundPicker.Pick(_w, atEnd ? "Что приклеить в конец?" : "Какой звук вставить?", _s.Id);
                if (pick == null) return;
                Say("Открываю «" + pick.Name + "»…");
                float[] stereo;
                try
                {
                    string path = pick.Path;
                    stereo = await Task.Run(() => pick.Sound != null ? App.Audio.Load(path) : AudioLoader.Decode(path, _sr));
                }
                catch (Exception ex) { Say("Не удалось открыть: " + ex.Message); return; }
                if (stereo.Length < 2) { Say("Этот звук пустой."); return; }
                // громкость того звука — как он звучит в библиотеке
                float vol = pick.Sound?.Volume ?? 1f;
                if (Math.Abs(vol - 1f) > 0.001f) { stereo = (float[])stereo.Clone(); for (int i = 0; i < stereo.Length; i++) stereo[i] = Math.Clamp(stereo[i] * vol, -1f, 1f); }
                PutClip(new AudioDoc.Clip { Stereo = stereo }, atEnd, atEnd ? "приклеено «" + pick.Name + "»" : "вставлено «" + pick.Name + "»");
            }

            void PauseMenu(Button anchor)
            {
                var m = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
                foreach (var sec in new[] { 0.25, 0.5, 1, 2, 5 })
                {
                    var mi = new MenuItem { Header = sec < 1 ? $"{sec * 1000:0} мс" : $"{sec:0} с" };
                    double d = sec;
                    mi.Click += (_, _) =>
                    {
                        double at = Sel ? _wave.SelStart : _wave.CursorPos;
                        if (!_doc.InsertSilence(at, d)) return;
                        _wave.Marks.Clear();
                        Refresh((at, at + d));
                        Say($"Пауза {F(d)}");
                    };
                    m.Items.Add(mi);
                }
                m.IsOpen = true;
            }

            void History(Func<bool> op)
            {
                if (!op()) return;
                _wave.Marks.Clear();
                Refresh(null, Math.Min(_wave.CursorPos, _doc.Duration));
                Say("");
            }

            void UpdateUi()
            {
                foreach (var (b, en) in _needs) b.IsEnabled = en();
                _undo.ToolTip = _doc.UndoWhat is string u ? $"Отменить: {u} (Ctrl+Z)" : "Отменить (Ctrl+Z)";
                _redo.ToolTip = _doc.RedoWhat is string r ? $"Вернуть: {r} (Ctrl+Y)" : "Вернуть (Ctrl+Y)";
                string len = "длина " + F(_doc.Duration) + (Math.Abs(_doc.Duration - _s.Duration) > 0.01 ? $" (было {F(_s.Duration)})" : "");
                _info.Text = Sel
                    ? $"Выделено с {F(_wave.SelStart)} по {F(_wave.SelEnd)} — {F(_wave.SelEnd - _wave.SelStart)}, {len}"
                    : $"Курсор {F(_wave.CursorPos)}, {len}" + (_clipboard != null ? $", в буфере {F(_clipboard.Frames / (double)_sr)}" : "");
            }

            // ================================================================ прослушивание
            void TogglePlay()
            {
                if (App.Audio.IsPlaying(PreviewKey)) { App.Audio.StopKey(PreviewKey); return; }
                var mix = _doc.MixStereo();
                double a = Sel ? _wave.SelStart : _wave.CursorPos;
                double b = Sel ? _wave.SelEnd : _doc.Duration;
                if (b - a < 0.02) { a = 0; b = _doc.Duration; }   // курсор в самом конце — слушаем сначала
                _playFrom = a;
                _playLen = b - a;
                var part = AudioLoader.TrimStereo(mix, _sr, a, b);
                if (!App.Audio.Play(PreviewKey, part, _s.Volume, false, toCable: false, toMonitor: true))
                    Say("Наушники не подключены — прослушать нельзя.");
            }

            void OnKey(object sender, KeyEventArgs e)
            {
                bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
                bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                switch (e.Key)
                {
                    case Key.Space: TogglePlay(); break;
                    case Key.Delete:
                    case Key.Back: Cut(false); break;
                    case Key.X when ctrl: Cut(true); break;
                    case Key.C when ctrl: Copy(); break;
                    case Key.V when ctrl: Paste(); break;
                    case Key.A when ctrl: _wave.SetSelection(0, _doc.Duration); break;
                    case Key.Z when ctrl && shift:
                    case Key.Y when ctrl: History(_doc.Redo); break;
                    case Key.Z when ctrl: History(_doc.Undo); break;
                    case Key.S when ctrl: Save(); break;
                    case Key.Home: _wave.SetCursor(0); break;
                    case Key.End: _wave.SetCursor(_doc.Duration); break;
                    case Key.Left: _wave.SetCursor(_wave.CursorPos - (shift ? 1 : 0.1)); break;
                    case Key.Right: _wave.SetCursor(_wave.CursorPos + (shift ? 1 : 0.1)); break;
                    case Key.Escape:
                        if (Sel) _wave.SetCursor(_wave.SelStart);
                        else _w.Close();
                        break;
                    default: return;
                }
                e.Handled = true;
            }

            // ================================================================ сохранение
            void Save()
            {
                if (!_doc.AnyAudible) { Say("Отметьте хотя бы один источник."); return; }
                bool asNew = _keepCopy.IsChecked == true;
                if (!_doc.Dirty && !_sourcesChanged && !asNew) { _w.DialogResult = true; return; }
                try
                {
                    var mix = _doc.MixStereo();
                    if (_doc.Stems && App.Settings.ReplayNormalize) mix = StemMix.Normalize(mix);
                    string folder = Paths.IsInside(_s.FullPath, Paths.Lib) ? Path.GetDirectoryName(_s.FullPath)! : Paths.Sounds;
                    string newName = asNew ? _s.Name + " (монтаж)" : _s.Name;
                    string newPath = Paths.UniquePath(folder, newName, ".wav");
                    AudioLoader.WriteWavStereo16(newPath, mix, _sr);
                    App.Audio.StopKey(_s.Id);
                    if (asNew)
                    {
                        var added = App.Library.AddFiles(new[] { newPath }, _s.Category);
                        if (added.Count > 0)
                        {
                            var n = added[0];
                            n.Name = newName;
                            n.Volume = _s.Volume;
                            n.Credit = _s.Credit;
                            n.Color = _s.Color;
                            if (_s.Cover.Length > 0 && File.Exists(_s.CoverPath))
                                try
                                {
                                    string cp = Paths.UniquePath(Paths.Covers, "cover-" + n.Id, Path.GetExtension(_s.CoverPath));
                                    File.Copy(_s.CoverPath, cp);
                                    n.Cover = Path.GetRelativePath(Paths.Lib, cp);
                                }
                                catch { }
                            if (_doc.Stems) App.Library.SaveStems(n, _doc.AsStems(), _sr);
                        }
                        try { File.Delete(newPath); } catch { }   // AddFiles сделал копию
                    }
                    else
                    {
                        string old = _s.FullPath;
                        App.Audio.Forget(old);
                        _s.File = Path.GetRelativePath(Paths.Lib, newPath);
                        _s.Duration = mix.Length / 2.0 / _sr;
                        if (_doc.Stems) App.Library.SaveStems(_s, _doc.AsStems(), _sr);
                        if (Paths.IsInside(old, Paths.Lib) && !string.Equals(old, newPath, StringComparison.OrdinalIgnoreCase))
                            try { File.Delete(old); } catch { }
                    }
                    App.Library.Commit();
                    _owner.Notify($"Сохранено: {F(mix.Length / 2.0 / _sr)}");
                    _w.DialogResult = true;
                }
                catch (Exception ex) { Say("Не удалось сохранить: " + ex.Message); }
            }
        }
    }
}
