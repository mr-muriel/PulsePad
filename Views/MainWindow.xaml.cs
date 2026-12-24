using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DazzlePad.Audio;
using DazzlePad.Controls;
using DazzlePad.Core;
using DazzlePad.Input;

namespace DazzlePad.Views
{
    public partial class MainWindow : Window
    {
        readonly ObservableCollection<TileVM> _tiles = new();
        readonly Dictionary<string, TileVM> _tileById = new();
        readonly DispatcherTimer _timer;
        Dictionary<Hotkey, List<string>> _bindings = new();
        string _category = CategoryItem.All;
        bool _quitting, _rebuildingCats, _initDone;
        ReplayWindow? _replay;
        System.Windows.Forms.NotifyIcon? _tray;

        static AppSettings S => App.Settings;
        static Library Lib => App.Library;
        static AudioEngine Audio => App.Audio;

        // действия глобальных хоткеев
        public static readonly (string id, string title)[] GlobalActions =
        {
            ("replay", "Открыть окно отката"),
            ("quickplay", "Быстрый откат и сразу включить"),
            ("quick", "Быстрый откат (только сохранить)"),
            ("stop", "Остановить все звуки"),
            ("mic", "Голос в эфир: вкл/выкл"),
            ("ptoggle", "Плеер: пауза / продолжить"),
            ("pnext", "Плеер: следующий трек"),
            ("pprev", "Плеер: предыдущий трек"),
            ("share", "Последний откат в чат (mp3)"),
            ("overlay", "Оверлей поверх игры"),
            ("gallery", "Галерея откатов"),
            ("radial", "Круговое меню (держать)"),
        };

        public static string GetActionHotkey(AppSettings s, string id) => id switch
        {
            "replay" => s.HkReplayDialog,
            "quickplay" => s.HkReplayQuickPlay,
            "quick" => s.HkReplayQuick,
            "stop" => s.HkStopAll,
            "mic" => s.HkToggleMic,
            "ptoggle" => s.HkPlayerToggle,
            "pnext" => s.HkPlayerNext,
            "pprev" => s.HkPlayerPrev,
            "share" => s.HkShareLast,
            "overlay" => s.HkOverlay,
            "gallery" => s.HkGallery,
            "radial" => s.HkRadial,
            _ => "",
        };

        public static void SetActionHotkey(AppSettings s, string id, string v)
        {
            switch (id)
            {
                case "replay": s.HkReplayDialog = v; break;
                case "quickplay": s.HkReplayQuickPlay = v; break;
                case "quick": s.HkReplayQuick = v; break;
                case "stop": s.HkStopAll = v; break;
                case "mic": s.HkToggleMic = v; break;
                case "ptoggle": s.HkPlayerToggle = v; break;
                case "pnext": s.HkPlayerNext = v; break;
                case "pprev": s.HkPlayerPrev = v; break;
                case "share": s.HkShareLast = v; break;
                case "overlay": s.HkOverlay = v; break;
                case "gallery": s.HkGallery = v; break;
                case "radial": s.HkRadial = v; break;
            }
        }

        public bool HasTray => _tray != null;

        public MainWindow()
        {
            InitializeComponent();
            Width = S.WindowWidth;
            Height = S.WindowHeight;
            Tiles.ItemsSource = _tiles;
            ApplyViewMode();
            if (S.ViewMode == "list") ViewList.IsChecked = true; else ViewTiles.IsChecked = true;

            PassCheck.IsChecked = S.MicPassthrough;
            MuteCheck.IsChecked = S.MuteMicWhilePlaying;
            MicOvCheck.IsChecked = MicOverride.Active;
            MicOvCheck.Visibility = Audio.InjectMode ? Visibility.Collapsed : Visibility.Visible;
            UserGroup.IsExpanded = S.SideUserExpanded;
            OthersVol.Value = S.ToOthersVolume;
            MonVol.Value = S.MonitorVolume;
            UpdateVolTexts();

            Lib.Changed += () => { Rebuild(); RebindHotkeys(); };
            Lib.DiskChanged += ApplySharedSettings;
            ThemeManager.Changed += () => Dispatcher.BeginInvoke(new Action(Rebuild));
            if (App.Keyboard != null) App.Keyboard.Pressed += OnGlobalKey;
            Audio.DeviceLost += () => Dispatcher.BeginInvoke(new Action(() =>
            {
                Notify("Аудиоустройство отключилось — проверьте настройки");
                RefreshBanner();
            }));

            DragEnter += OnDragEnter;
            DragOver += OnDragOver;
            DragLeave += (_, _) => DropOverlay.Visibility = Visibility.Collapsed;
            Drop += OnDrop;
            StateChanged += (_, _) => UpdateMaxState();
            Closing += OnClosing;
            PreviewKeyDown += OnLocalKey;

            // клавиша кругового меню по умолчанию не должна отбирать сочетание у звука, назначенного раньше
            if (S.HkRadial.Length > 0 && HotkeyOwner(S.HkRadial, null, "radial") != null) S.HkRadial = "";

            CreateTray();
            Catalog.Init(this);
            Tape.Capture += sec => QuickReplay(false, sec);
            Rebuild();
            RebindHotkeys();
            RefreshBanner();
            PreloadHotkeySounds();

            _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
            _timer.Tick += (_, _) => Tick();
            _timer.Start();
            _initDone = true;
        }

        // ================================================================ окно
        void UpdateMaxState()
        {
            Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
            Ui.SetIcon(MaxBtn, WindowState == WindowState.Maximized ? "copy" : "square");
            MaxBtn.ToolTip = WindowState == WindowState.Maximized ? "Восстановить размер" : "Развернуть";
        }

        void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        void Max_Click(object sender, RoutedEventArgs e) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        void Close_Click(object sender, RoutedEventArgs e) => Close();

        void OnClosing(object? sender, CancelEventArgs e)
        {
            if (WindowState == WindowState.Normal)
            {
                S.WindowWidth = Width;
                S.WindowHeight = Height;
            }
            if (!_quitting && S.CloseToTray && _tray != null)
            {
                e.Cancel = true;
                Hide();
                if (!S.TrayHintShown)
                {
                    S.TrayHintShown = true;
                    S.Save();
                    _tray.ShowBalloonTip(3000, "PulsePad работает в фоне",
                        "Горячие клавиши и откат голоса продолжают работать. Выход — правый клик по значку.",
                        System.Windows.Forms.ToolTipIcon.Info);
                }
                return;
            }
            Quit();
        }

        public void StartHidden()
        {
            // окно не показываем, работаем из трея
        }

        public void ShowFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Topmost = true;
            Topmost = false;
        }

        void Quit()
        {
            if (_quitting && _tray == null) return;
            _quitting = true;
            _timer?.Stop();
            S.Save();
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
                _tray = null;
            }
            _replay?.ForceClose();
            Overlay.CloseAll();
            Application.Current.Shutdown();
        }

        void CreateTray()
        {
            try
            {
                var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/pulsepad.ico"))?.Stream;
                var icon = stream != null ? new System.Drawing.Icon(stream) : System.Drawing.SystemIcons.Application;
                var menu = new System.Windows.Forms.ContextMenuStrip();
                menu.Items.Add("Открыть PulsePad", null, (_, _) => ShowFromTray());
                menu.Items.Add("Откат голоса", null, (_, _) => OpenReplay());
                menu.Items.Add("Остановить всё", null, (_, _) => Audio.StopAll());
                menu.Items.Add("Галерея откатов", null, (_, _) => OpenGallery());
                menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
                menu.Items.Add("Выход", null, (_, _) => Quit());
                _tray = new System.Windows.Forms.NotifyIcon
                {
                    Icon = icon,
                    Text = "PulsePad",
                    Visible = true,
                    ContextMenuStrip = menu,
                };
                _tray.MouseClick += (_, e) =>
                {
                    if (e.Button == System.Windows.Forms.MouseButtons.Left) ShowFromTray();
                };
            }
            catch
            {
                _tray = null;
            }
        }

        // ================================================================ уведомления
        public void Notify(string text)
        {
            if (IsVisible && IsActive)
            {
                ToastText.Text = text;
                var sb = new Storyboard();
                var a = new DoubleAnimationUsingKeyFrames();
                a.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(150))));
                a.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2400))));
                a.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2800))));
                Storyboard.SetTarget(a, Toast);
                Storyboard.SetTargetProperty(a, new PropertyPath(OpacityProperty));
                sb.Children.Add(a);
                sb.Begin();
            }
            else if (S.OverlayToasts)
            {
                // окно не на виду (играем) — плашка в углу экрана, как у NVIDIA
                Overlay.Toast(text, "", "info");
            }
            else
            {
                _tray?.ShowBalloonTip(2000, "PulsePad", text, System.Windows.Forms.ToolTipIcon.None);
            }
        }

        public void RefreshBanner()
        {
            var msgs = new List<string>();
            msgs.AddRange(Audio.Errors);
            msgs.AddRange(Audio.Warnings);
            if (App.Keyboard == null || !App.Keyboard.IsRunning)
                msgs.Add("Глобальные горячие клавиши не работают: не удалось поставить хук клавиатуры.");
            Banner.Visibility = msgs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            BannerText.Text = string.Join("\n", msgs);
            ReplayHkText.Text = BuildReplayHint();
        }

        static string BuildReplayHint()
        {
            var parts = new List<string>();
            string d = Hotkey.Pretty(S.HkReplayDialog);
            string q = Hotkey.Pretty(S.HkReplayQuickPlay);
            if (d.Length > 0) parts.Add($"{d}: окно отката");
            if (q.Length > 0) parts.Add($"{q}: последние {S.QuickReplaySec} с сразу в эфир");
            return string.Join("     ", parts);
        }

        // ================================================================ список
        public void Rebuild()
        {
            // категории: «стандартные» и «мои» — два сворачиваемых раздела
            _rebuildingCats = true;
            var std = new List<CategoryItem>
            {
                new() { Key = CategoryItem.All, Title = "Все звуки", IconKind = "music", Count = Lib.Sounds.Count, IconBrush = (Brush)FindResource("AccentBrush") },
                new() { Key = Library.ReplayCategory, Title = Library.ReplayCategory, IconKind = "history", Count = Lib.Sounds.Count(s => s.IsReplay), IconBrush = (Brush)FindResource("Accent2Brush") },
            };
            var mine = Lib.Categories.Where(c => c != Library.ReplayCategory)
                .Select(c =>
                {
                    string icon = Lib.CategoryIcons.TryGetValue(c, out var ic) ? ic : "";
                    string img = Library.IconImage(icon);
                    var look = CategoryLook.Of(c);
                    return new CategoryItem
                    {
                        Key = c, Title = c, Count = Lib.Sounds.Count(s => s.Category == c),
                        Icon = look.Emoji, IconKind = look.Kind, IconBrush = look.Brush,
                        IconImage = img.Length > 0 ? CoverHelper.Load(img, 48) : null,
                    };
                })
                .ToList();
            var items = std.Concat(mine).ToList();
            bool catalog = _category == CatalogKey;
            if (!catalog && !items.Any(i => i.Key == _category)) _category = CategoryItem.All;
            StdList.ItemsSource = std;
            SyncCategories(mine);
            StdList.SelectedItem = std.FirstOrDefault(i => i.Key == _category);
            UserList.SelectedItem = mine.FirstOrDefault(i => i.Key == _category);
            UserHeader.Text = "Мои категории";
            UserEmpty.Visibility = mine.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (mine.Any(m => m.Key == _category)) UserGroup.IsExpanded = true;
            _rebuildingCats = false;

            // каталог звуков вместо плиток
            if (catalog) CatalogBtn.SetResourceReference(BackgroundProperty, "SelectedItemBrush");
            else CatalogBtn.ClearValue(BackgroundProperty);
            Catalog.Visibility = catalog ? Visibility.Visible : Visibility.Collapsed;
            Scroll.Visibility = catalog ? Visibility.Collapsed : Visibility.Visible;
            ViewSwitch.Visibility = catalog ? Visibility.Collapsed : Visibility.Visible;
            SearchBox.Visibility = catalog ? Visibility.Hidden : Visibility.Visible;
            if (catalog)
            {
                _tiles.Clear();
                _tileById.Clear();
                EmptyState.Visibility = Visibility.Collapsed;
                TitleText.Text = "Каталог звуков";
                CountText.Text = "MyInstants, музыка и любые ссылки";
                return;
            }

            // плитки
            string q = SearchBox.Text.Trim();
            IEnumerable<Sound> list = _category switch
            {
                CategoryItem.All => Lib.Sounds,
                _ => Lib.Sounds.Where(s => s.Category == _category),
            };
            if (q.Length > 0) list = list.Where(s => s.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
            // избранное — всегда первыми (★ на плитке); дальше — порядок, который вы задали перетаскиванием
            list = _category == Library.ReplayCategory
                ? list.OrderByDescending(s => s.Favorite).ThenByDescending(s => s.ReplayKey)   // по дате, пока не переставили руками
                : list.OrderByDescending(s => s.Favorite);   // OrderBy устойчивый: внутри групп порядок библиотеки
            var arr = list.ToList();
            KeepDragged(arr);

            SyncTiles(arr);

            var cur = items.First(i => i.Key == _category);
            TitleText.Text = cur.Title;
            CountText.Text = q.Length > 0 ? $"найдено: {arr.Count}" : Plural(arr.Count);
            EmptyState.Visibility = arr.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (q.Length > 0) { EmptyTitle.Text = "Ничего не нашлось"; EmptyHint.Text = "Попробуйте другой запрос."; }
            else if (_category == Library.ReplayCategory)
            {
                EmptyTitle.Text = "Откатов пока нет";
                EmptyHint.Text = $"Щёлкните по ленте сверху или нажмите {Hotkey.Pretty(S.HkReplayQuickPlay)}: последние секунды сохранятся сюда.";
            }
            else { EmptyTitle.Text = "Здесь пока пусто"; EmptyHint.Text = "Перетащите аудиофайлы или папку в окно либо нажмите «Добавить звуки»."; }
        }

        static string Plural(int n)
        {
            int m10 = n % 10, m100 = n % 100;
            string w = m10 == 1 && m100 != 11 ? "звук" : m10 >= 2 && m10 <= 4 && (m100 < 10 || m100 >= 20) ? "звука" : "звуков";
            return $"{n} {w}";
        }

        const string CatalogKey = "\u0001catalog";

        void Catalog_Click(object sender, RoutedEventArgs e)
        {
            OpenCategory(CatalogKey);
        }

        void CatList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_rebuildingCats || sender is not ListBox lb || lb.SelectedItem is not CategoryItem c) return;
            OpenCategory(c.Key);
        }

        /// <summary>Разделы сверху вниз, как в боковой панели.</summary>
        List<string> CategoryOrder()
        {
            var l = new List<string> { CategoryItem.All, Library.ReplayCategory, CatalogKey };
            l.AddRange(Lib.Categories.Where(c => c != Library.ReplayCategory));
            return l;
        }

        /// <summary>Перейти в раздел: новые пэды въезжают с той стороны, куда двигались по списку.</summary>
        void OpenCategory(string key)
        {
            if (key == _category) return;
            var order = CategoryOrder();
            int dir = order.IndexOf(key) >= order.IndexOf(_category) ? 1 : -1;
            _category = key;
            Rebuild();
            if (key == CatalogKey) { Catalog.Activate(); return; }
            Scroll.ScrollToTop();
            if (TilePanel.MotionOff) return;
            var t = new TranslateTransform();
            Tiles.RenderTransform = t;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(22 * dir, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            Tiles.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        }

        void StepCategory(int d)
        {
            var order = CategoryOrder();
            OpenCategory(order[(order.IndexOf(_category) + d + order.Count) % order.Count]);
        }

        readonly ObservableCollection<CategoryItem> _cats = new();

        void SyncCategories(List<CategoryItem> mine)
        {
            if (UserList.ItemsSource != _cats) UserList.ItemsSource = _cats;
            while (_cats.Count > mine.Count) _cats.RemoveAt(_cats.Count - 1);
            for (int i = 0; i < mine.Count; i++)
                if (i == _cats.Count) _cats.Add(mine[i]);
                else if (!_cats[i].LooksLike(mine[i])) _cats[i] = mine[i];
                else mine[i] = _cats[i];   // не поменялось — оставляем прежний элемент, чтобы панель не мигала
        }

        /// <summary>Привести пэды к новому списку: оставшиеся переезжают на место, а не создаются заново.</summary>
        void SyncTiles(List<Sound> arr)
        {
            var next = arr.Select(s => _tileById.TryGetValue(s.Id, out var vm) && ReferenceEquals(vm.Sound, s) ? vm : new TileVM(s)).ToList();
            int kept = next.Count(vm => _tileById.TryGetValue(vm.Id, out var old) && old == vm);
            if (kept * 2 < Math.Max(_tiles.Count, next.Count))
            {
                _tiles.Clear();
                foreach (var vm in next) _tiles.Add(vm);
            }
            else
            {
                var stay = new HashSet<TileVM>(next);
                for (int i = _tiles.Count - 1; i >= 0; i--) if (!stay.Contains(_tiles[i])) _tiles.RemoveAt(i);
                for (int i = 0; i < next.Count; i++)
                {
                    if (i < _tiles.Count && _tiles[i] == next[i]) continue;
                    int from = _tiles.IndexOf(next[i]);
                    if (from >= 0) _tiles.Move(from, i); else _tiles.Insert(i, next[i]);
                }
                foreach (var vm in _tiles) vm.Refresh();
            }
            _tileById.Clear();
            foreach (var vm in _tiles) _tileById[vm.Id] = vm;
        }

        void Group_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_initDone) return;
            S.SideUserExpanded = UserGroup.IsExpanded;
            S.Save();
        }

        void Search_Changed(object sender, TextChangedEventArgs e)
        {
            if (_initDone) Rebuild();
        }

        string CurrentUserCategory =>
            _category == CategoryItem.All || _category == Library.ReplayCategory || _category == CatalogKey ? "" : _category;

        // ================================================================ воспроизведение
        public async void PlaySound(Sound s, bool monitorOnly = false)
        {
            if (!File.Exists(s.FullPath))
            {
                Notify($"Файл не найден: {s.Name}");
                return;
            }
            bool fromPlayer = _fromPlayer;
            if (!monitorOnly && Audio.IsPlaying(s.Id))
            {
                if (S.Retrigger == "toggle") { Audio.StopKey(s.Id); return; }
                if (S.Retrigger == "restart") Audio.StopKey(s.Id);
            }
            float[] data;
            try { data = await Task.Run(() => Audio.Load(s.FullPath)); }
            catch (Exception ex)
            {
                Notify($"Не удалось открыть «{s.Name}»: {ex.Message}");
                return;
            }
            bool ok = Audio.Play(s.Id, data, s.Volume, s.Loop, toCable: !monitorOnly, toMonitor: true);
            if (ok && !monitorOnly && IsTrack(s)) OnTrackStarted(s, fromPlayer);
            if (!ok) Notify(monitorOnly ? "Наушники не подключены — проверьте настройки" : "Нет активных устройств вывода — проверьте настройки");
        }

        public async void ShareSound(Sound s)
        {
            if (!File.Exists(s.FullPath)) { Notify($"Файл не найден: {s.Name}"); return; }
            Notify($"Готовлю mp3 «{s.Name}»…");
            try { Notify(ShareHelper.Describe(await ShareHelper.SoundToClipboard(s))); }
            catch (Exception ex) { Notify("Не получилось: " + ex.Message); }
        }

        void PreloadHotkeySounds()
        {
            var paths = Lib.Sounds.Where(s => s.Hotkey.Length > 0).Select(s => s.FullPath).ToList();
            Task.Run(() =>
            {
                foreach (var p in paths)
                {
                    try { if (File.Exists(p)) Audio.Load(p); } catch { }
                }
            });
        }

        void Tile_LeftUp(object sender, MouseButtonEventArgs e)
        {
            bool ours = _pressVm != null;
            ReleasePress();
            if (!ours || (sender as FrameworkElement)?.DataContext is not TileVM vm) return;
            if (Audio.IsPlaying(vm.Id) && S.Retrigger != "overlap") Audio.StopKey(vm.Id);
            else PlaySound(vm.Sound);
        }

        void Tile_RightUp(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not TileVM vm) return;
            var s = vm.Sound;
            var m = new ContextMenu();

            bool playing = Audio.IsPlaying(s.Id);
            m.Items.Add(Item(playing ? Ui.Label("stop-fill", "Остановить") : Ui.Label("play-fill", "Воспроизвести"), () => { if (playing) Audio.StopKey(s.Id); else PlaySound(s); }));
            m.Items.Add(Item(Ui.Label("headphones", "Прослушать только себе"), () => PlaySound(s, monitorOnly: true)));
            m.Items.Add(new Separator());
            m.Items.Add(Item(s.Hotkey.Length > 0 ? Ui.Label("keyboard", $"Горячая клавиша: {Hotkey.Pretty(s.Hotkey)}…") : Ui.Label("keyboard", "Назначить горячую клавишу…"), () => AssignHotkey(s)));
            if (s.Hotkey.Length > 0)
                m.Items.Add(Item(Ui.Label("delete", "Убрать горячую клавишу"), () => { s.Hotkey = ""; Lib.Commit(); Notify($"Горячая клавиша снята с «{s.Name}»"); }));
            m.Items.Add(Item(Ui.Label("pencil", "Изменить…"), () => EditSound(s)));
            m.Items.Add(Item(s.Stems.Count > 0 ? Ui.Label("sliders-horizontal", "Редактор (монтаж, источники)…") : Ui.Label("sliders-horizontal", "Редактор (обрезать, вырезать, склеить)…"), () => AudioEditor.Show(this, s)));
            m.Items.Add(Item(Ui.Label("link", "Склеить с другим звуком…"), () => AudioEditor.Show(this, s, appendOnOpen: true)));
            m.Items.Add(Item(Ui.Label("send", "В чат (mp3 в буфер обмена)"), () => ShareSound(s)));
            var look = new MenuItem { Header = Ui.Label("palette", "Оформление") };
            look.Items.Add(Item(Ui.Label("palette", "Цвет…"), () => LookPickers.PickColor(this, s)));
            look.Items.Add(new Separator());
            look.Items.Add(Item(Ui.Label("image", "Обложка из файла…"), () => LookPickers.PickCoverFile(this, s)));
            look.Items.Add(Item(Ui.Label("clipboard", "Обложка из буфера обмена"), () => LookPickers.CoverFromClipboard(this, s)));
            if (s.Cover.Length > 0) look.Items.Add(Item(Ui.Label("x", "Убрать обложку"), () => LookPickers.RemoveCover(s)));
            m.Items.Add(look);
            m.Items.Add(Item(s.Favorite ? Ui.Label("star", "Убрать из избранного") : Ui.Label("star-fill", "В избранное (наверх)"), () =>
            {
                s.Favorite = !s.Favorite;
                Lib.Commit();
                Notify(s.Favorite ? $"«{s.Name}» в избранном — теперь он сверху" : $"«{s.Name}» больше не в избранном");
            }));
            var loop = Item(Ui.Label("infinity", "Зациклить"), () => { s.Loop = !s.Loop; Lib.Commit(); });
            loop.IsChecked = s.Loop;
            m.Items.Add(loop);

            var move = new MenuItem { Header = Ui.Label("corner-down-right", "Переместить в") };
            if (s.Category.Length > 0) move.Items.Add(Item("Без категории", () => { s.Category = ""; Lib.Commit(); }));
            foreach (var c in Lib.Categories.Where(c => c != s.Category))
            {
                string cat = c;
                move.Items.Add(Item(cat, () => { s.Category = cat; Lib.Commit(); }));
            }
            move.Items.Add(new Separator());
            move.Items.Add(Item(Ui.Label("plus", "Новая категория…"), () =>
            {
                var name = InputDialog.Ask(this, "Новая категория", "Название категории", "");
                if (!string.IsNullOrWhiteSpace(name)) { s.Category = name.Trim(); Lib.Commit(); }
            }));
            m.Items.Add(move);
            if (CanReorder)
            {
                var place = new MenuItem { Header = Ui.Label("arrow-up-down", "Порядок") };
                void Shift(string title, Func<int, int, int> to) => place.Items.Add(Item(title, () => ShiftTile(vm, to)));
                Shift("В начало", (_, _) => 0);
                Shift("Раньше на одно место", (i, _) => i - 1);
                Shift("Позже на одно место", (i, _) => i + 1);
                Shift("В конец", (_, n) => n - 1);
                if (_category == Library.ReplayCategory && Lib.Sounds.Any(x => x.ReplayPos != 0))
                {
                    place.Items.Add(new Separator());
                    place.Items.Add(Item("Вернуть все откаты по дате", Lib.ResetReplayOrder));
                }
                m.Items.Add(place);
            }

            m.Items.Add(new Separator());
            m.Items.Add(Item(Ui.Label("folder-open", "Показать в папке"), () => ShowInFolder(s.FullPath)));
            m.Items.Add(Item(Ui.Label("trash-2", "Удалить"), () => DeleteSound(s)));
            m.PlacementTarget = (UIElement)sender;
            m.IsOpen = true;
            e.Handled = true;
        }

        static MenuItem Item(object header, Action a)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => a();
            return mi;
        }

        void EditSound(Sound s)
        {
            var dlg = new SoundEditWindow(s) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                Audio.Forget(s.FullPath);
                Lib.Commit();
            }
        }

        void DeleteSound(Sound s)
        {
            if (!Dlg.Confirm(this, $"«{s.Name}» пропадёт из библиотеки, файл в папке библиотеки тоже удалится.",
                             "Удалить звук?", "Удалить", danger: true)) return;
            Audio.StopKey(s.Id);
            Audio.Forget(s.FullPath);
            Lib.Remove(s, deleteFile: true);
        }

        static void ShowInFolder(string path)
        {
            try
            {
                if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
                else Process.Start("explorer.exe", $"\"{Path.GetDirectoryName(path)}\"");
            }
            catch { }
        }

        void AssignHotkey(Sound s)
        {
            var combo = HotkeyDialog.Ask(this, $"Горячая клавиша для «{s.Name}»", s.Hotkey);
            if (combo == null) return;   // отмена
            if (combo.Length > 0)
            {
                var owner = HotkeyOwner(combo, s.Id, null);
                if (owner != null)
                {
                    var r = Dlg.Show(this, $"{Hotkey.Pretty(combo)} уже занято: {owner}.\nПереназначить на «{s.Name}»?",
                                            "Горячая клавиша", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (r != MessageBoxResult.Yes) return;
                    ReleaseHotkey(combo, s.Id, null);
                    S.Save();
                }
            }
            s.Hotkey = combo;
            Lib.Commit();
            if (combo.Length > 0)
            {
                Notify($"{Hotkey.Pretty(combo)} теперь включает «{s.Name}»");
                try { Task.Run(() => Audio.Load(s.FullPath)); } catch { }
            }
        }

        // ================================================================ вид: плитки / список
        /// <summary>С другого компьютера пришли общие настройки — применяем на лету.</summary>
        public void ApplySharedSettings()
        {
            List<string> changed;
            bool themes;
            try { changed = SharedSettings.Pull(S, out themes); } catch { return; }
            if (changed.Count == 0 && !themes) return;
            if (themes) ThemeManager.LoadCustom();
            if (changed.Contains(nameof(AppSettings.Theme)) || themes) ThemeManager.Apply(S.Theme);
            RebindHotkeys();
            MuteCheck.IsChecked = S.MuteMicWhilePlaying;
            if (S.ViewMode == "list") ViewList.IsChecked = true; else ViewTiles.IsChecked = true;
            ApplyViewMode();
            UserGroup.IsExpanded = S.SideUserExpanded;
            UpdatePlayerButtons();
            Audio.Hooks.ApplyRoutes();
            if (changed.Contains(nameof(AppSettings.ReplayBufferSec)) || changed.Contains(nameof(AppSettings.ReplayOwnSounds))) App.Audio.Start();
            else System.Threading.Tasks.Task.Run(() => { try { App.Audio.Replay.SyncApps(); } catch { } });
            Rebuild();
            Notify("Настройки обновлены с другого компьютера");
        }

        void ApplyViewMode()
        {
            bool list = S.ViewMode == "list";
            Tiles.ItemTemplate = (DataTemplate)FindResource(list ? "RowTemplate" : "TileTemplate");
            Tiles.ItemsPanel = (ItemsPanelTemplate)FindResource(list ? "ListPanel" : "TilesPanel");
        }

        void ViewMode_Checked(object sender, RoutedEventArgs e)
        {
            string mode = ViewList.IsChecked == true ? "list" : "tiles";
            if (mode == S.ViewMode) return;
            S.ViewMode = mode;
            S.Save();
            ApplyViewMode();
        }

        // ================================================================ откат
        void OpenReplay_Click(object sender, RoutedEventArgs e) => OpenReplay();

        public void OpenReplay()
        {
            if (!Audio.Recording)
            {
                Notify("Буфер отката выключен в настройках");
                return;
            }
            _replay ??= new ReplayWindow(this);
            _replay.OpenFresh();
        }

        public void QuickReplay(bool play) => QuickReplay(play, null);

        public void QuickReplay(bool play, double? seconds)
        {
            if (!Audio.Recording)
            {
                Notify("Буфер отката выключен в настройках");
                return;
            }
            var pick = Audio.Replay.DefaultPick();
            if (!pick.Any)
            {
                Notify("Не отмечено ни одной галочки «что откатывать» — откройте окно отката");
                return;
            }
            var stems = Audio.Replay.GetStems(seconds ?? S.QuickReplaySec, pick);
            var audio = StemMix.Mix(stems, x => x.On);
            if (audio.Length < AudioEngine.SampleRate * 0.3)
            {
                Notify("В буфере пока пусто");
                return;
            }
            var snd = SaveReplay(audio, $"Откат {DateTime.Now:HH.mm.ss}", stems.Where(x => x.Data.Length == audio.Length).ToList());
            if (play) PlaySound(snd);
            double len = audio.Length / (double)AudioEngine.SampleRate;
            if (IsVisible && IsActive) Notify($"Сохранено: {snd.Name} ({len:0} с){(play ? " — играет" : "")}");
            else Overlay.Toast(play ? "Откат сохранён и играет" : "Откат сохранён",
                               $"{Fmt(len)}, {DescribePick(pick)}" + (stems.Count(x => x.Key.StartsWith("app:")) is int n && n > 0 ? $", дорожек приложений: {n}" : ""));
        }

        public Sound SaveReplay(float[] mono, string name, IReadOnlyList<StemAudio>? stems = null) =>
            Lib.AddReplay(mono, AudioEngine.SampleRate, name, S.ReplayNormalize, S.MaxReplays, stems);

        // ================================================================ горячие клавиши
        public void RebindHotkeys()
        {
            var map = new Dictionary<Hotkey, List<string>>();
            void Add(string combo, string action)
            {
                var hk = Hotkey.Parse(combo);
                if (hk == null) return;
                if (!map.TryGetValue(hk.Value, out var l)) map[hk.Value] = l = new List<string>();
                l.Add(action);
            }
            foreach (var (id, _) in GlobalActions) Add(GetActionHotkey(S, id), id);
            foreach (var s in Lib.Sounds) Add(s.Hotkey, "sound:" + s.Id);
            _bindings = map;
            ReplayHkText.Text = BuildReplayHint();
            RadialBtn.ToolTip = "Круговое меню: быстро выбрать звук движением мыши" + (Hotkey.Pretty(S.HkRadial) is { Length: > 0 } r ? $"\nВ игре держите {r}, наведите и отпустите" : "");
        }

        /// <summary>Кто уже использует это сочетание (кроме указанного звука/действия).</summary>
        public static string? HotkeyOwner(string combo, string? exceptSoundId, string? exceptAction, AppSettings? settings = null)
        {
            var hk = Hotkey.Parse(combo);
            if (hk == null) return null;
            settings ??= S;
            foreach (var (id, title) in GlobalActions)
                if (id != exceptAction && Hotkey.Parse(GetActionHotkey(settings, id)) == hk) return $"действие «{title}»";
            foreach (var s in Lib.Sounds)
                if (s.Id != exceptSoundId && Hotkey.Parse(s.Hotkey) == hk) return $"звук «{s.Name}»";
            return null;
        }

        /// <summary>Снимает сочетание со всех, кроме указанного звука/действия.</summary>
        public static void ReleaseHotkey(string combo, string? exceptSoundId, string? exceptAction, AppSettings? settings = null)
        {
            var hk = Hotkey.Parse(combo);
            if (hk == null) return;
            settings ??= S;
            foreach (var (id, _) in GlobalActions)
                if (id != exceptAction && Hotkey.Parse(GetActionHotkey(settings, id)) == hk) SetActionHotkey(settings, id, "");
            foreach (var s in Lib.Sounds)
                if (s.Id != exceptSoundId && Hotkey.Parse(s.Hotkey) == hk) s.Hotkey = "";
        }

        void OnGlobalKey(Hotkey hk)
        {
            if (!_bindings.TryGetValue(hk, out var actions)) return;
            // не мешаем печатать в собственных полях ввода
            if (IsActive && hk.Mods == ModifierKeys.None && System.Windows.Input.Keyboard.FocusedElement is TextBox) return;
            if (_replay != null && _replay.IsActive && hk.Mods == ModifierKeys.None) return;

            foreach (var a in actions)
            {
                switch (a)
                {
                    case "stop": Audio.StopAll(); break;
                    case "replay": OpenReplay(); break;
                    case "quick": QuickReplay(false); break;
                    case "quickplay": QuickReplay(true); break;
                    case "overlay": Overlay.TogglePanel(this); break;
                    case "gallery": OpenGallery(); break;
                    case "radial": RadialMenu.Open(this, hk); break;
                    case "ptoggle": PlayerToggle(); break;
                    case "pnext": PlayerNext(false); break;
                    case "pprev": PlayerPrev(); break;
                    case "share":
                        var last = Lib.Sounds.Where(x => x.IsReplay).OrderByDescending(x => x.Added).FirstOrDefault();
                        if (last != null) ShareSound(last); else Notify("Откатов пока нет");
                        break;
                    case "mic":
                        S.MicPassthrough = !S.MicPassthrough;
                        PassCheck.IsChecked = S.MicPassthrough;
                        S.Save();
                        Notify(S.MicPassthrough ? "Голос в эфире" : "Голос выключен");
                        break;
                    default:
                        if (a.StartsWith("sound:"))
                        {
                            var s = Lib.Get(a.Substring(6));
                            if (s != null) PlaySound(s);
                        }
                        break;
                }
            }
        }

        void OnLocalKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && Dragging)
            {
                CancelDrag();
                e.Handled = true;
            }
            else if (e.Key == Key.Tab && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                StepCategory(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && SearchBox.IsKeyboardFocused)
            {
                SearchBox.Text = "";
                Tiles.Focus();
            }
        }

        // ================================================================ таймер
        bool _staleHinted;

        void Tick()
        {
            var (mic, cable, mon, sys) = Audio.TakeLevels();
            var prog = Audio.ProgressMap();
            PlayerTick(prog);   // до проверки «окно скрыто»: следующий трек должен включаться и из трея

            // Discord включил микрофон ещё до того, как PulsePad подключился, — подсказать один раз
            bool stale = Audio.InjectStale && prog.Count > 0;
            if (stale && !_staleHinted)
            {
                _staleHinted = true;
                Notify("Discord включил микрофон до PulsePad — выйдите из голосового канала и зайдите снова, тогда звуки пойдут");
            }
            else if (Audio.InjectAlive) _staleHinted = false;
            _replay?.Tick(prog);
            Tape.Push(S.ReplayMic ? mic : 0, sys, Audio.Recording, Audio.Replay.FilledSec, Audio.Replay.CapacitySec);
            if (Catalog.Visibility == Visibility.Visible) Catalog.Tick(prog);
            if (!IsVisible || WindowState == WindowState.Minimized) return;

            MicMeter.Push(mic);
            OutMeter.Push(Audio.CableActive || Audio.InjectConnected ? cable : mon);
            SysMeter.Push(sys);

            foreach (var vm in _tiles)
            {
                if (prog.TryGetValue(vm.Id, out double p))
                {
                    vm.IsPlaying = true;
                    vm.Progress = p;
                }
                else if (vm.IsPlaying)
                {
                    vm.IsPlaying = false;
                    vm.Progress = 0;
                }
            }

            var names = prog.Keys.Where(k => !k.StartsWith("__") && k != _track).Select(k => Lib.Get(k)?.Name).Where(n => n != null).ToList();
            NowPlaying.Text = names.Count == 0 ? "" : "Ещё играет: " + string.Join(", ", names);
            NowPlaying.Visibility = names.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

            double filled = Audio.Replay.FilledSec, cap = Audio.Replay.CapacitySec;
            bool rec = Audio.Recording;
            if (++_slowTick % 15 == 0 || _recInfo.Length == 0) _recInfo = DescribePick(Audio.Replay.DefaultPick());
            if (_slowTick % 15 == 7) { try { Overlay.UpdateIndicator(); } catch { } }
            RecText.Text = rec ? "Идёт запись" : "Откат выключен";
            BufferText.Text = rec ? $"{Fmt(filled)} из {Fmt(cap)}, {_recInfo}" : "";
            RecDot.Fill = rec ? (Brush)FindResource("DangerBrush") : (Brush)FindResource("MutedBrush");
        }

        int _slowTick;
        string _recInfo = "";

        public void RefreshReplayInfo() => _recInfo = "";

        /// <summary>«микрофон + звук ПК», «микрофон + Discord, cs2»…</summary>
        public static string DescribePick(ReplayPick p)
        {
            var parts = new List<string>();
            if (p.Mic) parts.Add("микрофон");
            if (p.System) parts.Add("весь звук ПК");
            else parts.AddRange(p.Apps);
            return parts.Count == 0 ? "ничего не отмечено" : string.Join(" + ", parts);
        }

        public static string Fmt(double sec)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, sec));
            return t.ToString(@"m\:ss");
        }

        // ================================================================ панели и кнопки
        void PassCheck_Click(object sender, RoutedEventArgs e) { S.MicPassthrough = PassCheck.IsChecked == true; S.Save(); }
        void MuteCheck_Click(object sender, RoutedEventArgs e) { S.MuteMicWhilePlaying = MuteCheck.IsChecked == true; S.Save(); }

        public void SetVoice(bool on) { S.MicPassthrough = on; PassCheck.IsChecked = on; S.Save(); }
        public void SetMuteWhilePlaying(bool on) { S.MuteMicWhilePlaying = on; MuteCheck.IsChecked = on; S.Save(); }

        GalleryWindow? _gallery;

        public void OpenGallery()
        {
            if (_gallery == null || !_gallery.IsLoaded) { _gallery = new GalleryWindow(this); _gallery.Closed += (_, _) => _gallery = null; }
            ShowFromTray();
            _gallery.Show();
            _gallery.Activate();
        }

        void Gallery_Click(object sender, RoutedEventArgs e) => OpenGallery();

        void MicOv_Click(object sender, RoutedEventArgs e) => SetMicOverride(MicOvCheck.IsChecked == true);

        /// <summary>«Сразу в микрофон»: кабель становится микрофоном Windows по умолчанию (и обратно).</summary>
        public void SetMicOverride(bool on)
        {
            if (on)
            {
                if (!MicOverride.Enable(S))
                {
                    MicOvCheck.IsChecked = false;
                    Notify("Не получилось: " + MicOverride.LastError);
                    return;
                }
                S.MicOverride = true;
                Notify("Кабель теперь микрофон Windows — Discord и игры слышат звуки сразу");
            }
            else
            {
                MicOverride.Restore(S);
                S.MicOverride = false;
                Notify("Прежний микрофон Windows возвращён");
            }
            MicOvCheck.IsChecked = MicOverride.Active;
            S.Save();
            Audio.Start();   // заново выбрать настоящий микрофон, чтобы звук не пошёл по кругу
            RefreshBanner();
        }

        void OthersVol_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!IsInitialized || OthersVolText == null) return;
            S.ToOthersVolume = (float)OthersVol.Value;
            UpdateVolTexts();
        }

        void MonVol_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!IsInitialized || MonVolText == null) return;
            S.MonitorVolume = (float)MonVol.Value;
            UpdateVolTexts();
        }

        void UpdateVolTexts()
        {
            if (OthersVolText != null) OthersVolText.Text = $"{OthersVol.Value * 100:0}%";
            if (MonVolText != null) MonVolText.Text = $"{MonVol.Value * 100:0}%";
        }

        void StopAll_Click(object sender, RoutedEventArgs e) => Audio.StopAll();

        void Add_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Multiselect = true,
                Filter = Paths.FileFilter,
                Title = "Добавить звуки",
            };
            if (dlg.ShowDialog(this) == true) ImportFiles(dlg.FileNames);
        }

        void ImportFiles(IEnumerable<string> paths)
        {
            var added = Lib.AddFiles(paths, CurrentUserCategory);
            Notify(added.Count > 0 ? $"Добавлено: {Plural(added.Count)}" : "Не нашлось поддерживаемых аудиофайлов");
        }

        void Radial_Click(object sender, RoutedEventArgs e) => RadialMenu.Open(this, null);

        System.Windows.Controls.Primitives.Popup? _routePopup;

        void Route_Click(object sender, RoutedEventArgs e)
        {
            var panel = new RoutingPanel(this, stacked: true) { Width = 440 };
            var card = new Border { Child = panel, CornerRadius = new CornerRadius(14), Padding = new Thickness(20, 18, 14, 12), BorderThickness = new Thickness(1) };
            card.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "DialogBorderBrush");
            card.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextBrush");
            _routePopup = new System.Windows.Controls.Primitives.Popup
            {
                Child = card, PlacementTarget = RouteBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, VerticalOffset = 8,
                StaysOpen = false, AllowsTransparency = true, IsOpen = true,
            };
        }

        void Capture_Click(object sender, RoutedEventArgs e) =>
            QuickReplay(false, double.Parse((string)((FrameworkElement)sender).Tag));

        void Settings_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SettingsWindow { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                PassCheck.IsChecked = S.MicPassthrough;
                MuteCheck.IsChecked = S.MuteMicWhilePlaying;
                MicOvCheck.IsChecked = MicOverride.Active;
                MicOvCheck.Visibility = Audio.InjectMode ? Visibility.Collapsed : Visibility.Visible;
                RebindHotkeys();
                RefreshBanner();
                Lib.Commit();   // хоткеи звуков могли освободиться при разрешении конфликтов
            }
        }

        void AddCategory_Click(object sender, RoutedEventArgs e)
        {
            var name = InputDialog.Ask(this, "Новая категория", "Название категории", "");
            if (string.IsNullOrWhiteSpace(name)) return;
            Lib.AddCategory(name);
            _category = name.Trim();
            Rebuild();
        }

        void CatList_RightUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is not ListBox lb) return;
            var item = (e.OriginalSource as DependencyObject) is { } d ? ItemsControl.ContainerFromElement(lb, d) as ListBoxItem : null;
            if (item?.DataContext is not CategoryItem c || !c.IsUser) return;
            var m = new ContextMenu();
            m.Items.Add(Item(Ui.Label("pencil", "Переименовать…"), () =>
            {
                var name = InputDialog.Ask(this, "Переименовать категорию", "Новое название", c.Key);
                if (string.IsNullOrWhiteSpace(name) || name.Trim() == c.Key) return;
                if (_category == c.Key) _category = name.Trim();
                Lib.RenameCategory(c.Key, name);
            }));
            m.Items.Add(Item(Ui.Label("palette", "Значок и цвет…"), () => LookPickers.PickCategoryIcon(this, c.Key)));
            int at = _cats.IndexOf(c);
            void MoveCat(string title, int to)
            {
                var mi = Item(title, () => { var l = _cats.Select(x => x.Key).ToList(); l.RemoveAt(at); l.Insert(to, c.Key); Lib.SetCategoryOrder(l); });
                mi.IsEnabled = to >= 0 && to < _cats.Count;
                m.Items.Add(mi);
            }
            MoveCat("Выше", at - 1);
            MoveCat("Ниже", at + 1);
            m.Items.Add(Item(Ui.Label("trash-2", "Удалить категорию"), () =>
            {
                if (Dlg.Confirm(this, "Сами звуки останутся в библиотеке, просто без категории.", $"Удалить категорию «{c.Key}»?", "Удалить", danger: true))
                    Lib.RemoveCategory(c.Key);
            }));
            m.PlacementTarget = item;
            m.IsOpen = true;
            e.Handled = true;
        }

        // ================================================================ drag & drop
        static string[]? DroppedFiles(DragEventArgs e) =>
            e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;

        void OnDragEnter(object sender, DragEventArgs e)
        {
            if (DroppedFiles(e) == null) return;
            string cat = CurrentUserCategory;
            DropText.Text = cat.Length > 0 ? $"Отпустите, чтобы добавить в «{cat}»" : "Отпустите, чтобы добавить звуки";
            DropOverlay.Visibility = Visibility.Visible;
        }

        void OnDragOver(object sender, DragEventArgs e)
        {
            e.Effects = DroppedFiles(e) != null ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        void OnDrop(object sender, DragEventArgs e)
        {
            DropOverlay.Visibility = Visibility.Collapsed;
            var files = DroppedFiles(e);
            if (files != null) ImportFiles(files);
        }
    }
}
