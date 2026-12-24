using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using DazzlePad.Audio;
using DazzlePad.Controls;
using DazzlePad.Core;

namespace DazzlePad.Views
{
    /// <summary>Фильтры оверлея: категория, дата, длительность, источник, избранное, клавиша. Действуют вместе.</summary>
    public sealed class SoundFilter
    {
        public string Category = Library.ReplayCategory;   // "" — все, "*none" — без категории
        public string Date = "", Length = "", Source = "";
        public bool Favorite, Hotkey;

        public static readonly (string id, string title)[] Dates =
            { ("", "За всё время"), ("today", "Сегодня"), ("yesterday", "Вчера"), ("week", "За неделю"), ("month", "За месяц") };
        public static readonly (string id, string title)[] Lengths =
            { ("", "Любая длина"), ("s", "До 5 секунд"), ("m", "5–30 секунд"), ("l", "Дольше 30 секунд") };

        public bool Active => Date.Length > 0 || Length.Length > 0 || Source.Length > 0 || Favorite || Hotkey;

        public void Reset() { Date = Length = Source = ""; Favorite = Hotkey = false; }

        public bool InCategory(Sound s) => Category switch { "" => true, "*none" => s.Category.Length == 0, _ => s.Category == Category };

        public IEnumerable<Sound> Apply(IEnumerable<Sound> all, string search)
        {
            var q = search.Trim();
            var today = DateTime.Today;
            return all.Where(s => InCategory(s)
                && (q.Length == 0 || s.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                && Date switch
                {
                    "today" => s.Added.Date == today,
                    "yesterday" => s.Added.Date == today.AddDays(-1),
                    "week" => s.Added > DateTime.Now.AddDays(-7),
                    "month" => s.Added > DateTime.Now.AddMonths(-1),
                    _ => true,
                }
                && Length switch { "s" => s.Duration < 5, "m" => s.Duration is >= 5 and <= 30, "l" => s.Duration > 30, _ => true }
                && (Source.Length == 0 || s.Stems.Any(x => string.Equals(x.Title, Source, StringComparison.OrdinalIgnoreCase)))
                && (!Favorite || s.Favorite) && (!Hotkey || s.Hotkey.Length > 0));
        }
    }

    /// <summary>Общее для галереи откатов (окно и оверлей): фильтры, сортировка как в NVIDIA App, миниатюра волны.</summary>
    public static class ReplayGallery
    {
        public static readonly (string id, string title)[] Filters =
            { ("all", "Все"), ("today", "Сегодня"), ("week", "Неделя"), ("fav", "Избранные") };

        public static readonly (string id, string title)[] Sorts =
        {
            ("new", "Сначала новые"), ("old", "Сначала старые"), ("name", "По названию (А–Я)"),
            ("long", "Сначала длинные"), ("short", "Сначала короткие"), ("fav", "Избранные сверху"),
        };

        public static string SortTitle(string id) => Sorts.FirstOrDefault(x => x.id == id).title ?? Sorts[0].title;

        /// <summary>По дате сортировка — тогда и группы по дням («Сегодня», «Вчера», …).</summary>
        public static bool ByDate(string sort) => sort is "new" or "old" or "";

        public static List<Sound> Query(string filter, string sort, string search)
        {
            IEnumerable<Sound> all = App.Library.Sounds.Where(s => s.IsReplay);
            var q = (search ?? "").Trim();
            if (q.Length > 0) all = all.Where(s => s.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
            all = filter switch
            {
                "today" => all.Where(s => s.Added.Date == DateTime.Today),
                "week" => all.Where(s => s.Added > DateTime.Now.AddDays(-7)),
                "fav" => all.Where(s => s.Favorite),
                _ => all,
            };
            return Sort(all, sort).ToList();
        }

        public static IEnumerable<Sound> Sort(IEnumerable<Sound> all, string sort) => sort switch
            {
                "old" => all.OrderBy(s => s.Added),
                "name" => all.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ThenByDescending(s => s.Added),
                "long" => all.OrderByDescending(s => s.Duration).ThenByDescending(s => s.Added),
                "short" => all.OrderBy(s => s.Duration).ThenByDescending(s => s.Added),
                "fav" => all.OrderByDescending(s => s.Favorite).ThenByDescending(s => s.Added),
                _ => all.OrderByDescending(s => s.Added),
            };

        public static string DayLabel(DateTime d) =>
            d == DateTime.Today ? "Сегодня" : d == DateTime.Today.AddDays(-1) ? "Вчера" : d.ToString("d MMMM, dddd");

        // ---------------------------------------------------------------- миниатюра волны
        const int Bins = 72;
        static readonly ConcurrentDictionary<string, Task<float[]>> Peaks = new();   // путь|время файла → волна
        static readonly SemaphoreSlim Slots = new(2);                                // не больше двух файлов сразу: рядом играет звук

        /// <summary>Волна отката; каждый файл читается один раз, сколько бы раз галерея ни перестраивалась.</summary>
        public static MiniWave Wave(Sound s, double height)
        {
            var view = new MiniWave { Height = height };
            string path = s.FullPath, key;
            try { key = path + "|" + File.GetLastWriteTimeUtc(path).Ticks; }
            catch { return view; }
            var task = Peaks.GetOrAdd(key, _ => Task.Run(() => Read(path)));
            if (task.IsCompletedSuccessfully) view.Peaks = task.Result;
            else task.ContinueWith(t => view.Dispatcher.BeginInvoke(new Action(() => view.Peaks = t.Result)), TaskContinuationOptions.OnlyOnRanToCompletion);
            return view;
        }

        static float[] Read(string path)
        {
            Slots.Wait();
            try
            {
                var mono = AudioLoader.StereoToMono(AudioLoader.Decode(path, AudioEngine.SampleRate));
                var p = new float[Bins];
                int per = Math.Max(1, mono.Length / Bins);
                for (int i = 0; i < Bins; i++)
                    for (int j = i * per; j < Math.Min(mono.Length, (i + 1) * per); j++) p[i] = Math.Max(p[i], Math.Abs(mono[j]));
                return p;
            }
            catch { return Array.Empty<float>(); }
            finally { Slots.Release(); }
        }

        // ---------------------------------------------------------------- общие куски разметки
        public static Button IconButton(string kind, string tip, Action act)
        {
            var b = new Button { Content = Ui.Ico(kind, 17), ToolTip = tip };
            b.SetResourceReference(FrameworkElement.StyleProperty, "IconBtn");
            b.Click += (_, _) => act();
            return b;
        }

        /// <summary>Кнопка «в избранное»: у избранных звезда закрашена.</summary>
        public static Button StarButton(Sound s)
        {
            var b = IconButton(s.Favorite ? "star-fill" : "star", s.Favorite ? "Убрать из избранного" : "В избранное: не удалится по лимиту",
                               () => { s.Favorite = !s.Favorite; App.Library.Commit(); });
            if (s.Favorite) b.SetResourceReference(Control.ForegroundProperty, "FavBrush");
            return b;
        }

        /// <summary>Кнопка «в эфир» — единственная цветная в ряду.</summary>
        public static Button AirButton(Action act)
        {
            var b = IconButton("radio", "Включить в эфир", act);
            b.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
            return b;
        }

        public static Button SortButton(Func<string> current, Action<string> set)
        {
            var b = new Button { Padding = new Thickness(10, 0, 10, 0) };
            b.SetResourceReference(FrameworkElement.StyleProperty, "GhostBtn");
            void Show() => b.Content = Ui.Label("arrow-up-down", SortTitle(current()), 16, 8, tail: "chevron-down");
            Show();
            b.Click += (_, _) =>
            {
                var m = new ContextMenu { PlacementTarget = b, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
                foreach (var (id, t) in Sorts)
                {
                    var mi = new MenuItem { Header = t, IsCheckable = true, IsChecked = id == current() };
                    string v = id;
                    mi.Click += (_, _) => { set(v); Show(); };
                    m.Items.Add(mi);
                }
                m.IsOpen = true;
            };
            return b;
        }
    }
}
