using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DazzlePad.Core
{
    /// <summary>
    /// Музыка с YouTube / SoundCloud (и Spotify через поиск на YouTube) — через yt-dlp.
    /// yt-dlp.exe скачивается с официального GitHub при первом использовании в data\tools.
    /// </summary>
    public static class YtDlp
    {
        const string DownloadUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
        public static string ToolPath => Path.Combine(Paths.Data, "tools", "yt-dlp.exe");
        public static bool Installed => File.Exists(ToolPath);

        static readonly SemaphoreSlim InstallLock = new(1, 1);
        static bool _updatedThisSession;

        /// <summary>Хосты, которые обрабатывает yt-dlp.</summary>
        public static bool IsMusicLink(string url) =>
            Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) &&
            (u.Host.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith("youtu.be", StringComparison.OrdinalIgnoreCase)
             || u.Host.EndsWith("soundcloud.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith("spotify.com", StringComparison.OrdinalIgnoreCase)
             || u.Host.EndsWith("vk.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith("bandcamp.com", StringComparison.OrdinalIgnoreCase));

        public static bool IsSpotify(string url) =>
            Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) && u.Host.EndsWith("spotify.com", StringComparison.OrdinalIgnoreCase);

        // ---------------------------------------------------------------- установка
        public static async Task EnsureInstalled(IProgress<string>? progress, CancellationToken ct = default)
        {
            if (Installed) return;
            await InstallLock.WaitAsync(ct);
            try
            {
                if (Installed) return;
                Directory.CreateDirectory(Path.GetDirectoryName(ToolPath)!);
                string part = ToolPath + ".part";
                progress?.Report("Скачиваю загрузчик музыки yt-dlp (один раз, ~18 МБ)…");
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("PulsePad");
                using var r = await http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!r.IsSuccessStatusCode) throw new CatalogException($"Не удалось скачать yt-dlp: ошибка {(int)r.StatusCode}");
                long? total = r.Content.Headers.ContentLength;
                await using (var src = await r.Content.ReadAsStreamAsync(ct))
                await using (var dst = File.Create(part))
                {
                    var buf = new byte[81920];
                    long done = 0;
                    int n, lastPct = -1;
                    while ((n = await src.ReadAsync(buf, ct)) > 0)
                    {
                        await dst.WriteAsync(buf.AsMemory(0, n), ct);
                        done += n;
                        if (total > 0)
                        {
                            int pct = (int)(done * 100 / total.Value);
                            if (pct != lastPct && pct % 5 == 0) { lastPct = pct; progress?.Report($"Скачиваю загрузчик музыки yt-dlp… {pct}%"); }
                        }
                    }
                }
                if (new FileInfo(part).Length < 1_000_000) throw new CatalogException("yt-dlp скачался не полностью — попробуйте ещё раз");
                File.Move(part, ToolPath, overwrite: true);
                _updatedThisSession = true;
            }
            catch (HttpRequestException ex) { throw new CatalogException("Нет доступа к GitHub, чтобы скачать yt-dlp: " + ex.Message, ex); }
            finally { InstallLock.Release(); }
        }

        // ---------------------------------------------------------------- запуск
        static async Task<(int code, string stdout, string stderr)> Run(IEnumerable<string> args, CancellationToken ct)
        {
            var psi = new ProcessStartInfo(ToolPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            using var p = new Process { StartInfo = psi };
            p.Start();
            using var reg = ct.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch { } });
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync(ct);
            return (p.ExitCode, await outTask, await errTask);
        }

        /// <summary>Запуск с одной автоматической попыткой обновить yt-dlp, если YouTube поменял что-то у себя.</summary>
        static async Task<string> RunChecked(List<string> args, CancellationToken ct, IProgress<string>? progress = null)
        {
            await EnsureInstalled(progress, ct);
            var (code, so, se) = await Run(args, ct);
            if (code != 0 && !_updatedThisSession && !ct.IsCancellationRequested)
            {
                _updatedThisSession = true;
                progress?.Report("Обновляю yt-dlp…");
                await Run(new[] { "-U" }, ct);
                (code, so, se) = await Run(args, ct);
            }
            if (code != 0) throw new CatalogException(FriendlyError(se));
            return so;
        }

        public static string FriendlyError(string stderr)
        {
            string e = stderr ?? "";
            if (e.Contains("Sign in to confirm your age", StringComparison.OrdinalIgnoreCase)) return "YouTube просит подтвердить возраст — этот ролик скачать нельзя.";
            if (e.Contains("Sign in to confirm", StringComparison.OrdinalIgnoreCase)) return "YouTube временно требует вход (защита от ботов). Попробуйте позже или другую ссылку.";
            if (e.Contains("Private video", StringComparison.OrdinalIgnoreCase)) return "Это приватное видео.";
            if (e.Contains("Video unavailable", StringComparison.OrdinalIgnoreCase) || e.Contains("not available", StringComparison.OrdinalIgnoreCase)) return "Видео/трек недоступен.";
            if (e.Contains("File is larger than max-filesize", StringComparison.OrdinalIgnoreCase)) return "Слишком длинный трек (больше 80 МБ).";
            if (e.Contains("Unsupported URL", StringComparison.OrdinalIgnoreCase)) return "Эта ссылка не поддерживается.";
            var last = e.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase)) ?? e.Trim();
            if (last.Length > 220) last = last[..220] + "…";
            return last.Length == 0 ? "yt-dlp завершился с ошибкой" : last;
        }

        // ---------------------------------------------------------------- поиск и ссылки
        public static async Task<List<CatalogItem>> SearchYouTube(string query, int count, CancellationToken ct, IProgress<string>? progress = null)
        {
            var json = await RunChecked(new List<string> { "--flat-playlist", "-J", "--no-warnings", "--encoding", "utf-8", $"ytsearch{count}:{query}" }, ct, progress);
            return ParseSearch(json);
        }

        public static List<CatalogItem> ParseSearch(string json)
        {
            var res = new List<CatalogItem>();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("entries", out var entries)) return res;
            foreach (var e in entries.EnumerateArray())
            {
                string id = Str(e, "id");
                if (id.Length == 0) continue;
                string url = Str(e, "url");
                if (!url.StartsWith("http")) url = "https://www.youtube.com/watch?v=" + id;
                string title = Str(e, "title");
                if (title is "[Private video]" or "[Deleted video]") continue;
                string author = Str(e, "channel");
                if (author.Length == 0) author = Str(e, "uploader");
                res.Add(new CatalogItem("youtube", id, title, url, Num(e, "duration"), author, "", url, YouTubeThumb(id)));
            }
            return res;
        }

        /// <summary>Информация о ссылке (YouTube / SoundCloud / …) без скачивания.</summary>
        public static async Task<CatalogItem> Info(string url, CancellationToken ct, IProgress<string>? progress = null)
        {
            var json = await RunChecked(new List<string> { "-J", "--no-playlist", "--no-warnings", "--encoding", "utf-8", url.Trim() }, ct, progress);
            return ParseInfo(json, url);
        }

        public static CatalogItem ParseInfo(string json, string url)
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string extractor = Str(r, "extractor_key").ToLowerInvariant();
            string source = extractor.Contains("soundcloud") ? "soundcloud" : extractor.Contains("youtube") ? "youtube" : "music";
            string title = Str(r, "track");
            string artist = Str(r, "artist");
            if (title.Length == 0) title = Str(r, "title");
            else if (artist.Length > 0) title = $"{artist} — {title}";
            string author = Str(r, "uploader");
            if (author.Length == 0) author = Str(r, "channel");
            string page = Str(r, "webpage_url");
            if (page.Length == 0) page = url.Trim();
            string thumb = source == "youtube" ? YouTubeThumb(Str(r, "id")) : BestThumb(r);
            return new CatalogItem(source, Str(r, "id"), title, page, Num(r, "duration"), author, "", page, thumb);
        }

        /// <summary>Обложка YouTube в jpg (всегда есть; webp Windows открывает не везде).</summary>
        public static string YouTubeThumb(string id) => id.Length == 0 ? "" : $"https://i.ytimg.com/vi/{id}/hqdefault.jpg";

        /// <summary>Самая крупная картинка jpg/png из «thumbnails», иначе «thumbnail».</summary>
        static string BestThumb(JsonElement r)
        {
            string best = "";
            double bestW = -1;
            if (r.TryGetProperty("thumbnails", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var t in arr.EnumerateArray())
                {
                    string u = Str(t, "url");
                    if (u.Length == 0 || u.Contains(".webp", StringComparison.OrdinalIgnoreCase)) continue;
                    double w = Num(t, "width");
                    if (w > 1200) continue;   // огромные не нужны
                    if (w >= bestW) { bestW = w; best = u; }
                }
            if (best.Length == 0) best = Str(r, "thumbnail");
            return best;
        }

        /// <summary>Скачивает только звук. Возвращает путь к файлу (m4a/mp3 — их понимает PulsePad).</summary>
        public static async Task<string> DownloadAudio(string url, CancellationToken ct, IProgress<string>? progress = null)
        {
            string dir = Path.Combine(Path.GetTempPath(), "PulsePad", "music");
            Directory.CreateDirectory(dir);
            var args = new List<string>
            {
                "-f", "bestaudio[ext=m4a]/bestaudio[ext=mp3]/bestaudio[acodec^=mp4a]/bestaudio[ext=ogg]/bestaudio",
                "--no-playlist", "--no-part", "--no-mtime", "--no-warnings", "--encoding", "utf-8",
                "--max-filesize", "80M",
                "-o", Path.Combine(dir, "%(id)s.%(ext)s"),
                "-O", "after_move:filepath",
                url.Trim(),
            };
            var so = await RunChecked(args, ct, progress);
            string? path = so.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0 && File.Exists(l));
            if (path == null) throw new CatalogException("yt-dlp не сообщил, куда сохранил файл");
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is not (".m4a" or ".mp3" or ".ogg" or ".aac" or ".wav" or ".flac" or ".mp4"))
                throw new CatalogException($"Пришёл формат {ext}, который PulsePad не умеет открывать. Попробуйте другую ссылку.");
            if (ext == ".mp4")
            {
                string m4a = Path.ChangeExtension(path, ".m4a");
                File.Move(path, m4a, overwrite: true);
                path = m4a;
            }
            return path;
        }

        static string Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        static double Num(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    }
}
