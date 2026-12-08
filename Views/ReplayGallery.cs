using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Shapes;
using System.Windows.Threading;
using DazzlePad.Audio;
using DazzlePad.Core;

namespace DazzlePad.Views
{
    /// <summary>Общее для галереи откатов (окно и оверлей): фильтры, сортировка как в NVIDIA App, миниатюра волны.</summary>
    public static class ReplayGallery
    {
        public static readonly (string id, string title)[] Filters =
            { ("all", "Все"), ("today", "Сегодня"), ("week", "Неделя"), ("fav", "★ Избранные") };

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
            return (sort switch
            {
                "old" => all.OrderBy(s => s.Added),
                "name" => all.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ThenByDescending(s => s.Added),
                "long" => all.OrderByDescending(s => s.Duration).ThenByDescending(s => s.Added),
                "short" => all.OrderBy(s => s.Duration).ThenByDescending(s => s.Added),
                "fav" => all.OrderByDescending(s => s.Favorite).ThenByDescending(s => s.Added),
                _ => all.OrderByDescending(s => s.Added),
            }).ToList();
        }

        public static string DayLabel(DateTime d) =>
            d == DateTime.Today ? "СЕГОДНЯ" : d == DateTime.Today.AddDays(-1) ? "ВЧЕРА" : d.ToString("d MMMM, dddd").ToUpperInvariant();

        // ---------------------------------------------------------------- миниатюра волны
        static readonly ConcurrentDictionary<string, float[]> Peaks = new();   // путь|время → волна

        public static void LoadWave(Sound s, Canvas c, Dispatcher ui)
        {
            string key;
            try { key = s.FullPath + "|" + File.GetLastWriteTimeUtc(s.FullPath).Ticks; }
            catch { return; }
            if (Peaks.TryGetValue(key, out var pk)) { DrawWave(c, pk); return; }
            string path = s.FullPath;
            Task.Run(() =>
            {
                try
                {
                    var mono = AudioLoader.StereoToMono(AudioLoader.Decode(path, AudioEngine.SampleRate));
                    const int bins = 60;
                    var p = new float[bins];
                    int per = Math.Max(1, mono.Length / bins);
                    for (int i = 0; i < bins; i++)
                    {
                        float m = 0;
                        for (int j = i * per; j < Math.Min(mono.Length, (i + 1) * per); j++) m = Math.Max(m, Math.Abs(mono[j]));
                        p[i] = m;
                    }
                    Peaks[key] = p;
                    ui.BeginInvoke(new Action(() => DrawWave(c, p)));
                }
                catch { }
            });
        }

        public static void DrawWave(Canvas c, float[] p)
        {
            c.Children.Clear();
            double w = c.Width / p.Length, h = c.Height;
            for (int i = 0; i < p.Length; i++)
            {
                double bh = Math.Max(2, Math.Sqrt(Math.Min(1, p[i])) * (h - 4));
                var r = new Rectangle { Width = Math.Max(1, w - 1), Height = bh, RadiusX = 1, RadiusY = 1 };
                r.SetResourceReference(Shape.FillProperty, "AccentBrush");
                Canvas.SetLeft(r, i * w);
                Canvas.SetTop(r, (h - bh) / 2);
                c.Children.Add(r);
            }
        }
    }
}
