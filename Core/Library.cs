using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using DazzlePad.Audio;

namespace DazzlePad.Core
{
    /// <summary>Сохранённая дорожка отката (для галочек в редакторе).</summary>
    public sealed class Stem
    {
        public string Key { get; set; } = "";
        public string Title { get; set; } = "";
        public string File { get; set; } = "";
        public bool On { get; set; }

        [JsonIgnore]
        public string FullPath => Path.IsPathRooted(File) ? File : Path.Combine(Paths.Lib, File);
    }

    public sealed class Sound
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string File { get; set; } = "";        // путь относительно data\ или абсолютный
        public string Category { get; set; } = "";
        public string Hotkey { get; set; } = "";
        public float Volume { get; set; } = 1f;
        public bool Loop { get; set; }
        public bool Favorite { get; set; }
        public double Duration { get; set; }
        public DateTime Added { get; set; }
        public string Credit { get; set; } = "";    // откуда звук (каталог, автор, лицензия)
        public List<Stem> Stems { get; set; } = new();  // дорожки отката по источникам (если есть)
        public DateTime Modified { get; set; }          // UTC: когда менялся (для синхронизации между компьютерами)
        public string Color { get; set; } = "";         // свой цвет плитки (#RRGGBB); пусто — цвет категории
        public string Cover { get; set; } = "";         // обложка: путь относительно папки библиотеки (covers\…)

        public long ReplayPos { get; set; }             // место среди откатов, если его двигали; 0 — по дате

        /// <summary>Откаты идут от большего к меньшему. Новый откат всегда свежее, поэтому встаёт сверху и при ручном порядке.</summary>
        [JsonIgnore]
        public long ReplayKey => ReplayPos != 0 ? ReplayPos : Added.Ticks;

        [JsonIgnore]
        public string FullPath => Path.IsPathRooted(File) ? File : Path.Combine(Paths.Lib, File);

        [JsonIgnore]
        public string CoverPath => Cover.Length == 0 ? "" : Path.IsPathRooted(Cover) ? Cover : Path.Combine(Paths.Lib, Cover);

        [JsonIgnore]
        public bool IsReplay => Category == Library.ReplayCategory;
    }

    public sealed class Library
    {
        public const string ReplayCategory = "Откаты";

        /// <summary>Содержимое library.json.</summary>
        public sealed class Store
        {
            public List<string> Categories { get; set; } = new();
            public List<Sound> Sounds { get; set; } = new();
            /// <summary>Удалённые звуки (id → когда, UTC) — чтобы удаление дошло до другого компьютера.</summary>
            public Dictionary<string, DateTime> Deleted { get; set; } = new();
            public Dictionary<string, DateTime> DeletedCategories { get; set; } = new();
            /// <summary>Значки категорий: эмодзи или «img:covers\cat-….png».</summary>
            public Dictionary<string, string> CategoryIcons { get; set; } = new();
            /// <summary>Свои цвета категорий (#RRGGBB); нет записи — цвет подбирается по названию.</summary>
            public Dictionary<string, string> CategoryColors { get; set; } = new();
            /// <summary>Когда последний раз меняли порядок звуков или список категорий (UTC).</summary>
            public DateTime OrderStamp { get; set; }
        }

        public List<Sound> Sounds { get; private set; } = new();
        public List<string> Categories { get; private set; } = new();
        public Dictionary<string, string> CategoryIcons { get; private set; } = new();
        public Dictionary<string, string> CategoryColors { get; private set; } = new();
        Dictionary<string, DateTime> _deleted = new();
        Dictionary<string, DateTime> _deletedCats = new();
        DateTime _orderStamp;

        // снимок последнего сохранённого состояния: по нему видно, что поменялось
        Dictionary<string, string> _snap = new();
        List<string> _snapOrder = new();
        List<string> _snapCats = new();
        string _snapIcons = "";
        string _lastWritten = "";

        public event Action? Changed;

        public Library() => Load();

        // ---------------- хранение
        void Load()
        {
            try
            {
                string text = System.IO.File.ReadAllText(Paths.LibraryFile);
                _lastWritten = text;
                var st = JsonSerializer.Deserialize<Store>(text, AppSettings.Json);
                if (st != null) Apply(st);
            }
            catch { /* первый запуск или повреждённый файл */ }

            if (!Categories.Contains(ReplayCategory)) Categories.Insert(0, ReplayCategory);
            foreach (var s in Sounds)
                if (s.Category.Length > 0 && !Categories.Contains(s.Category)) Categories.Add(s.Category);
            TakeSnapshot();
            ScanFolders();
        }

        void Apply(Store st)
        {
            Sounds = (st.Sounds ?? new()).Where(s => !string.IsNullOrEmpty(s.Id)).ToList();
            Categories = (st.Categories ?? new()).Where(c => !string.IsNullOrWhiteSpace(c)).Distinct().ToList();
            CategoryIcons = st.CategoryIcons ?? new();
            CategoryColors = st.CategoryColors ?? new();
            _deleted = st.Deleted ?? new();
            _deletedCats = st.DeletedCategories ?? new();
            _orderStamp = st.OrderStamp;
        }

        Store ToStore() => new()
        {
            Categories = Categories, Sounds = Sounds, CategoryIcons = CategoryIcons, CategoryColors = CategoryColors, Deleted = _deleted, DeletedCategories = _deletedCats, OrderStamp = _orderStamp,
        };

        static string Fingerprint(Sound s)
        {
            var m = s.Modified;
            s.Modified = default;
            string fp = JsonSerializer.Serialize(s, AppSettings.Json);
            s.Modified = m;
            return fp;
        }

        void TakeSnapshot()
        {
            _snap = Sounds.GroupBy(x => x.Id).ToDictionary(g => g.Key, g => Fingerprint(g.First()));
            _snapOrder = Sounds.Select(x => x.Id).ToList();
            _snapCats = Categories.ToList();
            _snapIcons = LooksKey();
        }

        static string IconsKey(Dictionary<string, string> d) =>
            string.Join("\n", d.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value));

        string LooksKey() => IconsKey(CategoryIcons) + "\n--\n" + IconsKey(CategoryColors);

        /// <summary>Отмечает время изменений с прошлого сохранения: правки звуков, удаления, порядок, категории.</summary>
        void Stamp()
        {
            var now = DateTime.UtcNow;
            foreach (var x in Sounds)
            {
                if (!_snap.TryGetValue(x.Id, out var old) || old != Fingerprint(x)) x.Modified = now;
                if (_deleted.TryGetValue(x.Id, out var when) && x.Modified > when) _deleted.Remove(x.Id);
            }
            var ids = new HashSet<string>(Sounds.Select(x => x.Id));
            foreach (var id in _snap.Keys) if (!ids.Contains(id)) _deleted[id] = now;
            foreach (var c in _snapCats) if (!Categories.Contains(c)) _deletedCats[c] = now;
            foreach (var c in Categories) _deletedCats.Remove(c);
            if (!Sounds.Select(x => x.Id).SequenceEqual(_snapOrder) || !Categories.SequenceEqual(_snapCats)
                || LooksKey() != _snapIcons) _orderStamp = now;
            // старые «надгробия» больше не нужны
            foreach (var k in _deleted.Where(kv => now - kv.Value > TimeSpan.FromDays(90)).Select(kv => kv.Key).ToList()) _deleted.Remove(k);
            TakeSnapshot();
        }

        /// <summary>
        /// Слияние двух версий библиотеки (этот компьютер и другой). Для каждого звука побеждает более свежая правка,
        /// удаление побеждает, если случилось позже правки. Порядок — от той версии, где его меняли позже.
        /// </summary>
        public static Store Merge(Store local, Store remote)
        {
            var deleted = new Dictionary<string, DateTime>(local.Deleted ?? new());
            foreach (var (k, v) in remote.Deleted ?? new()) if (!deleted.TryGetValue(k, out var d) || v > d) deleted[k] = v;
            var delCats = new Dictionary<string, DateTime>(local.DeletedCategories ?? new());
            foreach (var (k, v) in remote.DeletedCategories ?? new()) if (!delCats.TryGetValue(k, out var d) || v > d) delCats[k] = v;

            var L = (local.Sounds ?? new()).GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First());
            var R = (remote.Sounds ?? new()).GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First());
            bool remoteOrder = remote.OrderStamp > local.OrderStamp;
            var primary = remoteOrder ? remote : local;
            var secondary = remoteOrder ? local : remote;

            var result = new List<Sound>();
            var seen = new HashSet<string>();
            foreach (var src in new[] { primary.Sounds ?? new(), secondary.Sounds ?? new() })
                foreach (var x in src)
                {
                    if (!seen.Add(x.Id)) continue;
                    Sound pick = L.TryGetValue(x.Id, out var l) && R.TryGetValue(x.Id, out var r) ? (r.Modified > l.Modified ? r : l) : x;
                    if (deleted.TryGetValue(x.Id, out var when))
                    {
                        if (when >= pick.Modified) continue;
                        deleted.Remove(x.Id);   // после удаления на другом компьютере звук правили — возвращаем
                    }
                    result.Add(pick);
                }

            // один и тот же файл под двумя id (оба компьютера подхватили его сами) — оставляем более ранний
            var byFile = new Dictionary<string, Sound>(StringComparer.OrdinalIgnoreCase);
            var drop = new HashSet<Sound>();
            foreach (var x in result)
            {
                if (byFile.TryGetValue(x.File, out var other))
                {
                    var keep = other.Added < x.Added || (other.Added == x.Added && string.CompareOrdinal(other.Id, x.Id) <= 0) ? other : x;
                    var lose = keep == other ? x : other;
                    drop.Add(lose);
                    byFile[x.File] = keep;
                }
                else byFile[x.File] = x;
            }
            result = result.Where(x => !drop.Contains(x)).ToList();

            var cats = new List<string>();
            foreach (var (src, stamp) in new[] { (primary.Categories ?? new(), primary.OrderStamp), (secondary.Categories ?? new(), secondary.OrderStamp) })
                foreach (var c in src)
                {
                    if (cats.Contains(c)) continue;
                    if (delCats.TryGetValue(c, out var when) && when >= stamp) continue;
                    cats.Add(c);
                }
            foreach (var c in cats) delCats.Remove(c);

            // значки: из более свежей версии, недостающие — из другой
            Dictionary<string, string> Looks(Dictionary<string, string>? newer, Dictionary<string, string>? older)
            {
                var d = new Dictionary<string, string>();
                foreach (var (k, v) in older ?? new()) if (cats.Contains(k)) d[k] = v;
                foreach (var (k, v) in newer ?? new()) if (cats.Contains(k)) d[k] = v;
                return d;
            }
            var icons = Looks(primary.CategoryIcons, secondary.CategoryIcons);
            var colors = Looks(primary.CategoryColors, secondary.CategoryColors);

            return new Store
            {
                Sounds = result,
                Categories = cats,
                CategoryIcons = icons,
                CategoryColors = colors,
                Deleted = deleted,
                DeletedCategories = delCats,
                OrderStamp = local.OrderStamp > remote.OrderStamp ? local.OrderStamp : remote.OrderStamp,
            };
        }

        /// <summary>Файл библиотеки поменялся на диске (синхронизация принесла правки с другого компьютера) — сливаем.</summary>
        public bool SyncFromDisk()
        {
            bool changed = false;
            foreach (var file in LibraryFilesOnDisk())
            {
                string text;
                try { text = System.IO.File.ReadAllText(file); } catch { continue; }
                bool main = string.Equals(file, Paths.LibraryFile, StringComparison.OrdinalIgnoreCase);
                if (main && text == _lastWritten) continue;
                Store? remote;
                try { remote = JsonSerializer.Deserialize<Store>(text, AppSettings.Json); } catch { continue; }
                if (remote == null) continue;
                Stamp();   // свои несохранённые правки — с текущим временем
                var before = JsonSerializer.Serialize(ToStore(), AppSettings.Json);
                Apply(Merge(ToStore(), remote));
                if (!Categories.Contains(ReplayCategory)) Categories.Insert(0, ReplayCategory);
                foreach (var x in Sounds)
                    if (x.Category.Length > 0 && !Categories.Contains(x.Category)) Categories.Add(x.Category);
                TakeSnapshot();
                if (JsonSerializer.Serialize(ToStore(), AppSettings.Json) != before) changed = true;
                if (!main) { try { System.IO.File.Delete(file); } catch { } }   // копия-конфликт OneDrive — влита
            }
            Save();
            return changed;
        }

        /// <summary>library.json и копии-конфликты, которые создаёт облако (library-ИМЯ-ПК.json).</summary>
        static IEnumerable<string> LibraryFilesOnDisk()
        {
            var list = new List<string>();
            if (System.IO.File.Exists(Paths.LibraryFile)) list.Add(Paths.LibraryFile);
            try
            {
                foreach (var f in Directory.EnumerateFiles(Paths.Lib, "library*.json"))
                    if (!string.Equals(f, Paths.LibraryFile, StringComparison.OrdinalIgnoreCase)) list.Add(f);
            }
            catch { }
            return list;
        }

        /// <summary>Сливает библиотеку из одного файла в другой (при включении/выключении синхронизации).</summary>
        public static void MergeFiles(string fromFile, string intoFile)
        {
            Store Read(string f)
            {
                try { return JsonSerializer.Deserialize<Store>(System.IO.File.ReadAllText(f), AppSettings.Json) ?? new Store(); }
                catch { return new Store(); }
            }
            var merged = System.IO.File.Exists(intoFile) ? Merge(Read(intoFile), Read(fromFile)) : Read(fromFile);
            Directory.CreateDirectory(Path.GetDirectoryName(intoFile)!);
            string tmp = intoFile + ".tmp";
            System.IO.File.WriteAllText(tmp, JsonSerializer.Serialize(merged, AppSettings.Json));
            System.IO.File.Move(tmp, intoFile, overwrite: true);
        }

        /// <summary>Подхватываем файлы, которые положили в data\sounds (подпапки = категории) или data\replays руками.</summary>
        void ScanFolders()
        {
            var known = new HashSet<string>(Sounds.Select(s => Path.GetFullPath(s.FullPath)), StringComparer.OrdinalIgnoreCase);
            bool added = false;
            foreach (var (root, defCat) in new[] { (Paths.Sounds, ""), (Paths.Replays, ReplayCategory) })
            {
                if (!Directory.Exists(root)) continue;
                foreach (var f in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories).OrderBy(x => x))
                {
                    if (!Paths.AudioExts.Contains(Path.GetExtension(f)) || known.Contains(Path.GetFullPath(f))) continue;
                    string dir = Path.GetDirectoryName(f)!;
                    string cat = defCat.Length > 0 ? defCat
                        : string.Equals(Path.GetFullPath(dir), Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase) ? "" : new DirectoryInfo(dir).Name;
                    AddInternal(f, cat, copy: false);
                    added = true;
                }
            }
            if (added) Save();
        }

        public void Save()
        {
            try
            {
                Stamp();
                string text = JsonSerializer.Serialize(ToStore(), AppSettings.Json);
                if (text == _lastWritten && System.IO.File.Exists(Paths.LibraryFile)) return;
                string tmp = Paths.LibraryFile + ".tmp";
                System.IO.File.WriteAllText(tmp, text);
                System.IO.File.Move(tmp, Paths.LibraryFile, overwrite: true);
                _lastWritten = text;
            }
            catch { }
        }

        // ---------------- наблюдение за папкой (синхронизация)
        FileSystemWatcher? _watcher;
        System.Threading.Timer? _debounce, _poll;
        System.Threading.SynchronizationContext? _ui;

        /// <summary>Следить за папкой библиотеки: правки с другого компьютера подхватываются сами.</summary>
        public void StartWatching(System.Threading.SynchronizationContext ui)
        {
            _ui = ui;
            try
            {
                _watcher = new FileSystemWatcher(Paths.Lib)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.DirectoryName,
                };
                FileSystemEventHandler h = (_, e) => { if (!e.FullPath.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) Kick(); };
                _watcher.Changed += h;
                _watcher.Created += h;
                _watcher.Deleted += h;
                _watcher.Renamed += (_, _) => Kick();
                _watcher.EnableRaisingEvents = true;
            }
            catch { }
            _debounce = new System.Threading.Timer(_ => _ui?.Post(_ => FromDisk(), null), null, System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
            _poll = new System.Threading.Timer(_ => Kick(), null, 30000, 30000);   // запасной опрос: облако иногда молчит
        }

        void Kick() => _debounce?.Change(1500, System.Threading.Timeout.Infinite);

        /// <summary>В папке синхронизации что-то поменялось (на UI-потоке) — например, пришли общие настройки.</summary>
        public event Action? DiskChanged;

        void FromDisk()
        {
            SyncFromDisk();
            Changed?.Invoke();   // и обновить «файл не найден» у плиток, когда файл докачался
            DiskChanged?.Invoke();
        }

        public void Commit()
        {
            Save();
            Changed?.Invoke();
        }

        // ---------------- звуки
        static string Rel(string full)
        {
            string data = Path.GetFullPath(Paths.Lib);
            string f = Path.GetFullPath(full);
            return Paths.IsInside(f, data) ? Path.GetRelativePath(data, f) : f;
        }

        Sound AddInternal(string path, string category, bool copy, string? name = null, double? duration = null)
        {
            if (copy)
            {
                string dst = Paths.UniquePath(Paths.Sounds, Path.GetFileNameWithoutExtension(path), Path.GetExtension(path).ToLowerInvariant());
                System.IO.File.Copy(path, dst);
                path = dst;
            }
            var s = new Sound
            {
                Id = Guid.NewGuid().ToString("N")[..12],
                Name = name ?? Path.GetFileNameWithoutExtension(path),
                File = Rel(path),
                Category = category,
                Duration = duration ?? AudioLoader.GetDuration(path),
                Added = DateTime.Now,
            };
            Sounds.Add(s);
            if (category.Length > 0 && !Categories.Contains(category)) Categories.Add(category);
            return s;
        }

        public List<Sound> AddFiles(IEnumerable<string> paths, string category)
        {
            var result = new List<Sound>();
            foreach (var p in paths)
            {
                try
                {
                    if (Directory.Exists(p))
                    {
                        string cat = category.Length > 0 ? category : new DirectoryInfo(p).Name;
                        foreach (var f in Directory.EnumerateFiles(p, "*.*", SearchOption.AllDirectories).OrderBy(x => x))
                            if (Paths.AudioExts.Contains(Path.GetExtension(f))) result.Add(AddInternal(f, cat, copy: true));
                    }
                    else if (System.IO.File.Exists(p) && Paths.AudioExts.Contains(Path.GetExtension(p)))
                        result.Add(AddInternal(p, category, copy: true));
                }
                catch { /* пропускаем битые/недоступные файлы */ }
            }
            if (result.Count > 0) Commit();
            return result;
        }

        public Sound AddReplay(float[] mono, int sampleRate, string name, bool normalize, int maxKeep,
                               IReadOnlyList<StemAudio>? stems = null)
        {
            var a = (float[])mono.Clone();
            if (normalize && a.Length > 0)
            {
                float peak = 0;
                foreach (var v in a) peak = Math.Max(peak, Math.Abs(v));
                if (peak > 1e-3f)
                {
                    float g = 0.89f / peak; // пик -1 dBFS
                    for (int i = 0; i < a.Length; i++) a[i] *= g;
                }
            }
            string path = Paths.UniquePath(Paths.Replays, name, ".wav");
            AudioLoader.WriteWav16(path, a, sampleRate);
            var s = AddInternal(path, ReplayCategory, copy: false, name: Path.GetFileNameWithoutExtension(path),
                                duration: (double)a.Length / sampleRate);
            if (stems != null && stems.Count > 0) SaveStems(s, stems, sampleRate);
            PruneReplays(maxKeep, s.Id);
            Commit();
            return s;
        }

        void PruneReplays(int maxKeep, string keepId)
        {
            if (maxKeep <= 0) return;
            var reps = Sounds.Where(s => s.IsReplay && !s.Favorite && s.Hotkey.Length == 0 && s.Id != keepId)
                             .OrderBy(s => s.Added).ToList();
            int extra = reps.Count + 1 - maxKeep;
            for (int i = 0; i < extra && i < reps.Count; i++) RemoveInternal(reps[i], deleteFile: true);
        }

        void RemoveInternal(Sound s, bool deleteFile)
        {
            Sounds.Remove(s);
            if (deleteFile && Paths.IsInside(s.FullPath, Paths.Lib)) MoveToTrash(s.FullPath);
            if (deleteFile) DeleteStems(s);
            if (deleteFile) DeleteCoverFile(s.CoverPath);
        }

        /// <summary>Удалённый файл не пропадает сразу: 30 дней лежит в корзине PulsePad (data\trash).</summary>
        static void MoveToTrash(string file)
        {
            try
            {
                if (!System.IO.File.Exists(file)) return;
                string dir = Path.Combine(Paths.Trash, DateTime.Now.ToString("yyyy-MM-dd"));
                Directory.CreateDirectory(dir);
                string dst = Paths.UniquePath(dir, Path.GetFileNameWithoutExtension(file), Path.GetExtension(file));
                System.IO.File.Move(file, dst);
            }
            catch
            {
                try { System.IO.File.Delete(file); } catch { }
            }
        }

        public static void CleanTrash()
        {
            try
            {
                if (!Directory.Exists(Paths.Trash)) return;
                foreach (var d in Directory.GetDirectories(Paths.Trash))
                    if (DateTime.Now - Directory.GetCreationTime(d) > TimeSpan.FromDays(30))
                        try { Directory.Delete(d, true); } catch { }
            }
            catch { }
        }

        /// <summary>Сохраняет дорожки звука (по источникам) в data\stems\&lt;id&gt;\ и прописывает их в звук.</summary>
        public void SaveStems(Sound s, IReadOnlyList<StemAudio> stems, int sampleRate)
        {
            string dir = Path.Combine(Paths.Stems, s.Id);
            Directory.CreateDirectory(dir);
            var list = new List<Stem>();
            foreach (var st in stems)
            {
                string file = Path.Combine(dir, Paths.SafeFileName(st.Key.Replace(':', '_')) + ".wav");
                AudioLoader.WriteWav16(file, st.Data, sampleRate);
                list.Add(new Stem { Key = st.Key, Title = st.Title, File = Rel(file), On = st.On });
            }
            s.Stems = list;
        }

        public void DeleteStems(Sound s)
        {
            foreach (var dir in s.Stems.Select(x => Path.GetDirectoryName(x.FullPath)).Where(d => d != null).Distinct())
            {
                try { if (Paths.IsInside(dir!, Paths.Stems) && Directory.Exists(dir)) Directory.Delete(dir!, true); } catch { }
            }
            s.Stems = new List<Stem>();
        }

        /// <summary>Переставить звук перед/после другого (порядок плиток задаётся перетаскиванием).</summary>
        public bool Move(Sound s, Sound target, bool after)
        {
            if (ReferenceEquals(s, target) || !Sounds.Contains(s) || !Sounds.Contains(target)) return false;
            int from = Sounds.IndexOf(s);
            Sounds.RemoveAt(from);
            int i = Sounds.IndexOf(target) + (after ? 1 : 0);
            Sounds.Insert(i, s);
            if (Sounds.IndexOf(s) == from) return false;   // встал туда же, где был
            Commit();
            return true;
        }

        public void Remove(Sound s, bool deleteFile = true)
        {
            RemoveInternal(s, deleteFile);
            Commit();
        }

        public Sound? Get(string id) => Sounds.FirstOrDefault(s => s.Id == id);

        // ---------------- категории
        public void AddCategory(string name)
        {
            name = name.Trim();
            if (name.Length == 0 || Categories.Contains(name)) return;
            Categories.Add(name);
            Commit();
        }

        public void RenameCategory(string oldName, string newName)
        {
            newName = newName.Trim();
            if (newName.Length == 0 || oldName == ReplayCategory || Categories.Contains(newName)) return;
            Categories = Categories.Select(c => c == oldName ? newName : c).ToList();
            foreach (var s in Sounds) if (s.Category == oldName) s.Category = newName;
            if (CategoryIcons.Remove(oldName, out var icon)) CategoryIcons[newName] = icon;
            if (CategoryColors.Remove(oldName, out var color)) CategoryColors[newName] = color;
            Commit();
        }

        public void RemoveCategory(string name)
        {
            if (name == ReplayCategory) return;
            Categories.Remove(name);
            foreach (var s in Sounds) if (s.Category == name) s.Category = "";
            if (CategoryIcons.Remove(name, out var icon)) DeleteCoverFile(IconImage(icon));
            CategoryColors.Remove(name);
            Commit();
        }

        // ---------------- значки категорий и обложки
        public const string ImgPrefix = "img:";

        /// <summary>Путь к картинке значка или "" если значок — эмодзи.</summary>
        public static string IconImage(string icon) =>
            icon.StartsWith(ImgPrefix, StringComparison.Ordinal) ? Path.Combine(Paths.Lib, icon[ImgPrefix.Length..]) : "";

        public void SetCategoryIcon(string category, string icon)
        {
            if (CategoryIcons.TryGetValue(category, out var old) && old != icon) DeleteCoverFile(IconImage(old));
            if (icon.Length == 0) CategoryIcons.Remove(category);
            else CategoryIcons[category] = icon;
            Commit();
        }

        /// <summary>Значок и цвет одним сохранением. color пустой — вернуть цвет по умолчанию.</summary>
        public void SetCategoryLook(string category, string icon, string color)
        {
            if (color.Length == 0) CategoryColors.Remove(category);
            else CategoryColors[category] = color;
            SetCategoryIcon(category, icon);
        }

        /// <summary>Новый порядок своих категорий (перетаскивание в боковой панели); «Откаты» остаются на месте.</summary>
        public void SetCategoryOrder(IReadOnlyList<string> order)
        {
            var mine = order.Where(c => Categories.Contains(c) && c != ReplayCategory).Distinct().ToList();
            mine.AddRange(Categories.Where(c => c != ReplayCategory && !mine.Contains(c)));
            int i = 0;
            var next = Categories.Select(c => c == ReplayCategory ? c : mine[i++]).ToList();
            if (next.SequenceEqual(Categories)) return;
            Categories = next;
            Commit();
        }

        /// <summary>Место отката — число между соседями. Если между ними уже нет места, верхние чуть сдвигаются.</summary>
        void PlaceReplay(Sound s, Sound? neighbor, bool after)
        {
            var list = Sounds.Where(x => x.IsReplay && x.Favorite == s.Favorite && !ReferenceEquals(x, s)).OrderByDescending(x => x.ReplayKey).ToList();
            int at = neighbor == null ? -1 : list.IndexOf(neighbor);
            if (at < 0) return;
            if (after) at++;
            long below = at < list.Count ? list[at].ReplayKey : list[^1].ReplayKey - 2 * TimeSpan.TicksPerMinute;
            // выше верхнего — на миг новее него: следующий сохранённый откат всё равно встанет первым
            long above = at > 0 ? list[at - 1].ReplayKey : below + 2 * TimeSpan.TicksPerMillisecond;
            s.ReplayPos = below + Math.Max(1, (above - below) / 2);
            long floor = s.ReplayPos;
            for (int i = at - 1; i >= 0 && list[i].ReplayKey <= floor; i--) list[i].ReplayPos = ++floor;
        }

        /// <summary>Вернуть откатам порядок по дате.</summary>
        public void ResetReplayOrder()
        {
            foreach (var x in Sounds) x.ReplayPos = 0;
            Commit();
        }

        /// <summary>Переложить звук в категорию и поставить рядом с другим (neighbor = null — порядок не меняется).</summary>
        public void Place(Sound s, string category, Sound? neighbor, bool after)
        {
            if (!Sounds.Contains(s)) return;
            s.Category = category;
            if (category == ReplayCategory) { PlaceReplay(s, neighbor, after); Commit(); return; }
            s.ReplayPos = 0;
            if (neighbor != null && !ReferenceEquals(neighbor, s) && Sounds.Contains(neighbor))
            {
                Sounds.Remove(s);
                Sounds.Insert(Sounds.IndexOf(neighbor) + (after ? 1 : 0), s);
            }
            Commit();
        }

        /// <summary>Поставить обложку (файл уже в covers\). Старая уходит в корзину.</summary>
        public void SetCover(Sound s, string fullPath)
        {
            string old = s.CoverPath;
            s.Cover = fullPath.Length == 0 ? "" : Rel(fullPath);
            if (old.Length > 0 && !string.Equals(old, s.CoverPath, StringComparison.OrdinalIgnoreCase)) DeleteCoverFile(old);
            Commit();
        }

        static void DeleteCoverFile(string path)
        {
            if (path.Length > 0 && Paths.IsInside(path, Paths.Covers)) MoveToTrash(path);
        }
    }
}
