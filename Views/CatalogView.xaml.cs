using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DazzlePad.Audio;
using DazzlePad.Controls;
using DazzlePad.Core;

namespace DazzlePad.Views
{
    public sealed class CatalogRowVM : Observable
    {
        public CatalogItem Item { get; }
        public CatalogRowVM(CatalogItem item) { Item = item; }

        public string Title => Item.Title;
        public string Meta
        {
            get
            {
                var parts = new List<string>();
                if (Item.Duration > 0) parts.Add(TimeSpan.FromSeconds(Item.Duration).ToString(Item.Duration >= 3600 ? @"h\:mm\:ss" : @"m\:ss"));
                parts.Add(Item.Source switch
                {
                    "myinstants" => "MyInstants",
                    "youtube" => "YouTube",
                    "soundcloud" => "SoundCloud",
                    "spotify" => "Spotify",
                    _ => Item.Author,
                });
                if (Item.ViaYtDlp && Item.Author.Length > 0) parts.Add(Item.Author);
                return string.Join(", ", parts);
            }
        }

        bool _playing, _loading, _added, _adding;
        public bool IsPlaying { get => _playing; set { if (Set(ref _playing, value)) Raise(nameof(PlayKind)); } }
        public bool IsLoading { get => _loading; set { if (Set(ref _loading, value)) Raise(nameof(PlayKind)); } }
        public bool Added { get => _added; set { if (Set(ref _added, value)) { Raise(nameof(AddText)); Raise(nameof(CanAdd)); } } }
        public bool Adding { get => _adding; set { if (Set(ref _adding, value)) { Raise(nameof(AddText)); Raise(nameof(CanAdd)); } } }
        public string PlayKind => _loading ? "ellipsis" : _playing ? "stop-fill" : "play-fill";

        string _note = "";
        public string Note { get => _note; set { if (Set(ref _note, value)) Raise(nameof(HasNote)); } }
        public bool HasNote => _note.Length > 0;
        public object AddText => _added ? Ui.Label("check", "Добавлено") : _adding ? "Скачиваю…" : Ui.Label("plus", "В библиотеку");
        public bool CanAdd => !_added && !_adding;
    }

    /// <summary>Каталог звуков: MyInstants, музыка (YouTube/SoundCloud/Spotify) и «по ссылке».</summary>
    public partial class CatalogView : UserControl
    {
        const string PreviewKey = "__catalog__";
        const string NoCategory = "Без категории";
        const string NewCategory = "Новая категория…";

        MainWindow? _main;
        string _mode = "mi";
        string _lastQuery = "";
        bool _trending;
        int _page = 1;
        bool _loaded, _buildingTargets;
        CancellationTokenSource? _cts;
        CatalogRowVM? _playingRow;
        readonly ObservableCollection<CatalogRowVM> _rows = new();
        readonly Dictionary<string, string> _files = new();   // url → скачанный временный файл
        IProgress<string>? _progress;

        static AppSettings S => App.Settings;

        public CatalogView()
        {
            InitializeComponent();
            Results.ItemsSource = _rows;
            _progress = new Progress<string>(t => Status.Text = t);
        }

        public void Init(MainWindow main)
        {
            _main = main;
            App.Library.Changed += () => Dispatcher.BeginInvoke(new Action(BuildTargets));
            BuildTargets();
            var first = Tabs.Children.OfType<RadioButton>().FirstOrDefault(r => (string)r.Tag == S.CatalogTab)
                        ?? Tabs.Children.OfType<RadioButton>().First();
            first.IsChecked = true;
        }

        /// <summary>Вызывается при открытии каталога.</summary>
        public void Activate()
        {
            if (!_loaded && _mode == "mi") _ = LoadTrending();
            _loaded = true;
            (_mode == "link" ? LinkBox : QueryBox).Focus();
        }

        // ------------------------------------------------ куда добавлять
        void BuildTargets()
        {
            _buildingTargets = true;
            var list = new List<string> { NoCategory };
            list.AddRange(App.Library.Categories.Where(c => c != Library.ReplayCategory));
            list.Add(NewCategory);
            TargetCombo.ItemsSource = list;
            TargetCombo.SelectedItem = list.Contains(S.CatalogTarget) && S.CatalogTarget != NewCategory ? S.CatalogTarget : NoCategory;
            _buildingTargets = false;
        }

        void Target_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_buildingTargets || TargetCombo.SelectedItem is not string t) return;
            if (t == NewCategory)
            {
                var name = InputDialog.Ask(Window.GetWindow(this), "Новая категория", "Куда добавлять звуки из каталога", "");
                if (!string.IsNullOrWhiteSpace(name))
                {
                    S.CatalogTarget = name.Trim();
                    App.Library.AddCategory(S.CatalogTarget);
                }
                BuildTargets();
                return;
            }
            S.CatalogTarget = t;
            S.Save();
        }

        string TargetCategory => TargetCombo.SelectedItem is string t && t != NoCategory && t != NewCategory ? t : "";

        // ------------------------------------------------ вкладки
        void Tab_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is not RadioButton rb) return;
            _mode = (string)rb.Tag;
            S.CatalogTab = _mode;
            S.Save();
            _cts?.Cancel();
            _rows.Clear();
            MoreBtn.Visibility = Visibility.Collapsed;
            Credits.Visibility = Visibility.Collapsed;
            SearchRow.Visibility = _mode == "link" ? Visibility.Collapsed : Visibility.Visible;
            LinkRow.Visibility = _mode == "link" ? Visibility.Visible : Visibility.Collapsed;
            TrendBtn.Visibility = _mode == "mi" ? Visibility.Visible : Visibility.Collapsed;
            QueryBox.Tag = _mode == "music"
                ? "Исполнитель и песня — или ссылка YouTube / SoundCloud / Spotify"
                : "Что найти? Например: bruh, airhorn, vine boom, смех…";
            Status.Text = _mode switch
            {
                "mi" => "Мемные звуки с MyInstants. Найдите что-нибудь или откройте «В тренде».",
                "music" => YtDlp.Installed
                    ? "Поиск по YouTube. Можно вставить ссылку YouTube, SoundCloud или Spotify."
                    : "Поиск по YouTube и ссылки YouTube / SoundCloud / Spotify. При первом поиске PulsePad скачает загрузчик yt-dlp (~18 МБ).",
                _ => "Работает почти с любым сайтом со звуками и с музыкой: YouTube, SoundCloud, Spotify.",
            };
            if (_mode == "music")
                Credits.Text = "Длинный трек можно обрезать после добавления: правый клик по звуку → «Редактор».";
            if (_mode == "mi" && _loaded) _ = LoadTrending();
        }

        // ------------------------------------------------ поиск
        void Query_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { _ = DoSearch(1); e.Handled = true; }
        }

        void Search_Click(object sender, RoutedEventArgs e) => _ = DoSearch(1);
        void Trend_Click(object sender, RoutedEventArgs e) => _ = LoadTrending();
        void More_Click(object sender, RoutedEventArgs e) => _ = _trending ? LoadTrending(_page + 1) : DoSearch(_page + 1);

        CancellationToken NewToken()
        {
            _cts?.Cancel();
            _cts = new CancellationTokenSource();
            return _cts.Token;
        }

        async Task LoadTrending(int page = 1)
        {
            if (_mode != "mi") return;
            var ct = NewToken();
            _trending = true;
            _page = page;
            if (page == 1) _rows.Clear();
            Status.Text = "Загружаю популярное…";
            MoreBtn.Visibility = Visibility.Collapsed;
            try
            {
                var items = await SoundCatalog.MyInstantsTrending(S.CatalogRegion, page, ct);
                if (ct.IsCancellationRequested) return;
                Show(items, page, more: items.Count >= 20);
                Status.Text = items.Count == 0 && page == 1 ? "Ничего не загрузилось — попробуйте поиск." : "Популярное на MyInstants";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!ct.IsCancellationRequested) Status.Text = "" + ex.Message; }
        }

        async Task DoSearch(int page)
        {
            string q = QueryBox.Text.Trim();
            if (q.Length == 0) { QueryBox.Focus(); return; }
            var ct = NewToken();
            _trending = false;
            _lastQuery = q;
            _page = page;
            if (page == 1) _rows.Clear();
            Status.Text = "Ищу…";
            MoreBtn.Visibility = Visibility.Collapsed;
            try
            {
                List<CatalogItem> items;
                bool more;
                if (_mode == "music")
                {
                    if (Uri.TryCreate(q, UriKind.Absolute, out _))
                    {
                        var found = await ResolveAny(q, ct);
                        if (ct.IsCancellationRequested) return;
                        _rows.Insert(0, new CatalogRowVM(found) { Added = AlreadyInLibrary(found) });
                        Status.Text = "Нашёл! Послушайте и нажмите «В библиотеку».";
                        return;
                    }
                    Status.Text = "Ищу на YouTube…";
                    items = await YtDlp.SearchYouTube(q, 15 * page, ct, _progress);
                    items = items.Skip(15 * (page - 1)).ToList();
                    more = items.Count >= 15 && page < 4;
                }
                else
                {
                    items = await SoundCatalog.MyInstantsSearch(q, page, ct);
                    more = items.Count >= 20;
                }
                if (ct.IsCancellationRequested) return;
                Show(items, page, more);
                Status.Text = _rows.Count == 0 ? $"По запросу «{q}» ничего не нашлось." : $"Найдено по запросу «{q}»: {_rows.Count}{(more ? "+" : "")}";
                if (_mode == "music" && _rows.Count > 0) Credits.Visibility = Visibility.Visible;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!ct.IsCancellationRequested) Status.Text = "" + ex.Message; }
        }

        void Show(List<CatalogItem> items, int page, bool more)
        {
            var have = new HashSet<string>(_rows.Select(r => r.Item.AudioUrl));
            foreach (var it in items)
                if (have.Add(it.AudioUrl)) _rows.Add(new CatalogRowVM(it) { Added = AlreadyInLibrary(it) });
            MoreBtn.Visibility = more && items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (page == 1) ResultsScroll.ScrollToTop();
        }

        static bool AlreadyInLibrary(CatalogItem it) =>
            App.Library.Sounds.Any(s => s.Credit.Length > 0 && s.Credit.Contains(it.AudioUrl, StringComparison.OrdinalIgnoreCase));

        // ------------------------------------------------ по ссылке
        void Link_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { _ = ResolveLink(); e.Handled = true; }
        }

        void Link_Click(object sender, RoutedEventArgs e) => _ = ResolveLink();

        async Task ResolveLink()
        {
            string url = LinkBox.Text.Trim();
            if (url.Length == 0) { LinkBox.Focus(); return; }
            var ct = NewToken();
            Status.Text = "Ищу звук по ссылке…";
            try
            {
                var item = await ResolveAny(url, ct);
                if (ct.IsCancellationRequested) return;
                _rows.Insert(0, new CatalogRowVM(item) { Added = AlreadyInLibrary(item) });
                Status.Text = "Нашёл! Послушайте и нажмите «В библиотеку».";
                LinkBox.SelectAll();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!ct.IsCancellationRequested) Status.Text = "" + ex.Message; }
        }

        /// <summary>Любая ссылка: музыка (YouTube/SoundCloud/Spotify) — через yt-dlp, остальное — поиск аудио на странице.</summary>
        async Task<CatalogItem> ResolveAny(string url, CancellationToken ct)
        {
            if (YtDlp.IsSpotify(url)) return await SoundCatalog.ResolveSpotify(url, ct, _progress);
            if (YtDlp.IsMusicLink(url))
            {
                Status.Text = "Смотрю ссылку…";
                return await YtDlp.Info(url, ct, _progress);
            }
            return await SoundCatalog.ResolveLink(url, ct);
        }

        // ------------------------------------------------ прослушивание и добавление
        async Task<string> Fetch(CatalogItem it, CatalogRowVM? row = null)
        {
            if (_files.TryGetValue(it.AudioUrl, out var f) && File.Exists(f)) return f;
            if (it.ViaYtDlp)
            {
                if (row != null) row.Note = "Скачиваю трек…";
                try { f = await YtDlp.DownloadAudio(it.PageUrl, CancellationToken.None, _progress); }
                finally { if (row != null) row.Note = ""; }
                // имя файла — как название трека (для библиотеки)
                string named = Paths.UniquePath(Path.GetDirectoryName(f)!, it.Title.Length > 80 ? it.Title[..80] : it.Title, Path.GetExtension(f));
                File.Move(f, named);
                f = named;
            }
            else f = await SoundCatalog.Download(it);
            _files[it.AudioUrl] = f;
            return f;
        }

        async void Play_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not CatalogRowVM row) return;
            if (row.IsPlaying)
            {
                App.Audio.StopKey(PreviewKey);
                row.IsPlaying = false;
                return;
            }
            App.Audio.StopKey(PreviewKey);
            if (_playingRow != null) _playingRow.IsPlaying = false;
            row.IsLoading = true;
            try
            {
                string file = await Fetch(row.Item, row);
                var data = await Task.Run(() => App.Audio.Load(file));
                if (row.Item.ViaYtDlp) Status.Text = "";
                // прослушивание — только вам, в эфир не уходит
                bool ok = App.Audio.Play(PreviewKey, data, 1f, false, toCable: false, toMonitor: true);
                if (ok) { row.IsPlaying = true; _playingRow = row; }
                else Status.Text = "Наушники не подключены (Настройки → «Слышать звуки в наушниках»), прослушать нельзя.";
            }
            catch (Exception ex) { Status.Text = "" + ex.Message; }
            finally { row.IsLoading = false; }
        }

        async void Add_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not CatalogRowVM row || !row.CanAdd) return;
            row.Adding = true;
            try
            {
                string file = await Fetch(row.Item, row);
                string cat = TargetCategory;
                var added = App.Library.AddFiles(new[] { file }, cat);
                if (added.Count == 0) throw new CatalogException("Файл не похож на звук");
                var s = added[0];
                s.Name = row.Item.Title;
                s.Credit = $"{row.Item.Credit} · {row.Item.AudioUrl}";
                App.Library.Commit();
                row.Added = true;
                _main?.Notify($"«{s.Name}» добавлен в {(cat.Length > 0 ? $"«{cat}»" : "библиотеку")}");
                // обложка трека — в фоне, не получилось — ну и ладно
                if (row.Item.Thumb.Length > 0)
                    _ = CoverHelper.Fetch(s, row.Item.Thumb, youtube: row.Item.Thumb.Contains("ytimg.com", StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex) { Status.Text = "" + ex.Message; }
            finally { row.Adding = false; }
        }

        /// <summary>Вызывается таймером главного окна.</summary>
        public void Tick(Dictionary<string, double> progress)
        {
            if (_playingRow != null && !progress.ContainsKey(PreviewKey))
            {
                _playingRow.IsPlaying = false;
                _playingRow = null;
            }
        }

        /// <summary>Убрать временные файлы прошлых запусков.</summary>
        public static void CleanTemp()
        {
            try
            {
                var dir = Path.Combine(Path.GetTempPath(), "PulsePad");
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch { }
        }
    }
}
