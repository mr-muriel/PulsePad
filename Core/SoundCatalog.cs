using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DazzlePad.Core
{
    /// <summary>Звук из каталога.</summary>
    public sealed record CatalogItem(
        string Source,      // "myinstants" | "youtube" | "soundcloud" | "spotify" | "music" | "link"
        string Id,
        string Title,
        string AudioUrl,
        double Duration,    // 0 — неизвестно
        string Author,
        string License,
        string PageUrl,
        string Thumb = "")  // картинка-обложка (если у источника есть)
    {
        /// <summary>Скачивается через yt-dlp (YouTube, SoundCloud, Spotify→YouTube…).</summary>
        public bool ViaYtDlp => Source is "youtube" or "soundcloud" or "spotify" or "music";

        public string Credit => Source switch
        {
            "myinstants" => "MyInstants",
            "youtube" => "YouTube · " + Author,
            "soundcloud" => "SoundCloud · " + Author,
            "spotify" => "Spotify → YouTube",
            _ => PageUrl,
        };
    }

    public sealed class CatalogException : Exception
    {
        public CatalogException(string msg, Exception? inner = null) : base(msg, inner) { }
    }

    /// <summary>Поиск и скачивание звуков: MyInstants (мемы), музыка (через yt-dlp), любая ссылка.</summary>
    public static class SoundCatalog
    {
        static readonly HttpClient Http = CreateClient();

        static HttpClient CreateClient()
        {
            var h = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All, AllowAutoRedirect = true };
            var c = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(25) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
            c.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ru-RU,ru;q=0.9,en;q=0.8");
            return c;
        }

        const string MiBase = "https://www.myinstants.com";
        static readonly string[] AudioExt = { ".mp3", ".ogg", ".wav", ".m4a", ".aac", ".flac", ".opus", ".wma" };
        const long MaxDownload = 40L * 1024 * 1024;

        /// <summary>Скачать картинку (обложку). null — не вышло; обложка не обязательна.</summary>
        public static async Task<byte[]?> GetImage(string url, CancellationToken ct = default)
        {
            try
            {
                using var r = await Http.GetAsync(url, ct);
                if (!r.IsSuccessStatusCode) return null;
                var b = await r.Content.ReadAsByteArrayAsync(ct);
                return b.Length is > 200 and < 15_000_000 ? b : null;
            }
            catch { return null; }
        }

        static async Task<string> GetText(string url, CancellationToken ct)
        {
            HttpResponseMessage r;
            try { r = await Http.GetAsync(url, ct); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new CatalogException("Сайт не ответил вовремя"); }
            catch (HttpRequestException ex) { throw new CatalogException("Нет соединения с сайтом: " + ex.Message, ex); }
            using (r)
            {
                string body = await r.Content.ReadAsStringAsync(ct);
                if (r.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.ServiceUnavailable && body.Contains("challenge", StringComparison.OrdinalIgnoreCase))
                    throw new CatalogException("Сайт включил защиту от ботов. Откройте звук в браузере и добавьте его через «По ссылке».");
                if (!r.IsSuccessStatusCode) throw new CatalogException($"Сайт ответил ошибкой {(int)r.StatusCode}");
                return body;
            }
        }

        // ================================================================ MyInstants
        public static async Task<List<CatalogItem>> MyInstantsSearch(string query, int page, CancellationToken ct = default)
        {
            string url = $"{MiBase}/en/search/?name={Uri.EscapeDataString(query)}" + (page > 1 ? $"&page={page}" : "");
            var items = ParseMyInstants(await GetText(url, ct));
            return items;
        }

        public static async Task<List<CatalogItem>> MyInstantsTrending(string region, int page, CancellationToken ct = default)
        {
            string url = $"{MiBase}/en/index/{region}/" + (page > 1 ? $"?page={page}" : "");
            var items = ParseMyInstants(await GetText(url, ct));
            if (items.Count == 0 && region != "us" && page == 1)
                items = ParseMyInstants(await GetText($"{MiBase}/en/index/us/", ct));
            return items;
        }

        static readonly Regex InstantBlock = new("<div[^>]*\\bclass=\"(?:[^\"]*\\s)?instant(?:\\s[^\"]*)?\"", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex SoundPath = new(@"(?:https?://(?:www\.)?myinstants\.com)?(/media/sounds/[^'""\s)<>]+?\.(?:mp3|ogg|wav|m4a))", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex InstantLink = new(@"<a[^>]+href=""((?:https?://(?:www\.)?myinstants\.com)?/[a-z]{2}(?:-[a-z]{2})?/instant/[^""]+)""[^>]*>\s*(.*?)\s*</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
        static readonly Regex PlayTitle = new(@"title=""(?:Play|Воспроизвести)\s+(.+?)(?:\s+sound)?""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex Tags = new("<[^>]+>", RegexOptions.Compiled);

        /// <summary>Разбирает страницу MyInstants: каждый блок «instant» — путь к mp3 и ссылка с названием.</summary>
        public static List<CatalogItem> ParseMyInstants(string html)
        {
            var res = new List<CatalogItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var starts = InstantBlock.Matches(html).Select(m => m.Index).ToList();
            var blocks = new List<string>();
            for (int i = 0; i < starts.Count; i++)
                blocks.Add(html.Substring(starts[i], (i + 1 < starts.Count ? starts[i + 1] : Math.Min(html.Length, starts[i] + 4000)) - starts[i]));
            if (blocks.Count == 0) blocks.Add(html);   // вёрстка поменялась — ищем по всей странице

            foreach (var block in blocks)
            {
                var sounds = SoundPath.Matches(block);
                var links = InstantLink.Matches(block);
                for (int i = 0; i < sounds.Count; i++)
                {
                    string path = sounds[i].Groups[1].Value;
                    if (!seen.Add(path)) continue;
                    string title = "", page = "";
                    if (i < links.Count)
                    {
                        title = Clean(links[i].Groups[2].Value);
                        page = Abs(links[i].Groups[1].Value);
                    }
                    if (title.Length == 0)
                    {
                        var pt = PlayTitle.Match(block);
                        title = pt.Success ? Clean(pt.Groups[1].Value) : TitleFromFile(path);
                    }
                    res.Add(new CatalogItem("myinstants", path, title, MiBase + path, 0, "", "", page));
                }
            }
            return res;
        }

        static string Abs(string href) => href.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? href : MiBase + href;

        static string Clean(string s) => WebUtility.HtmlDecode(Tags.Replace(s, "")).Trim();

        static string TitleFromFile(string path)
        {
            string n = Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(path.Split('?')[0]));
            n = Regex.Replace(n, @"[_\-]+", " ").Trim();
            var stripped = Regex.Replace(n, @"\s\d+$", "");   // хвостовые номера-идентификаторы (vine_boom_26614)
            if (stripped.Length >= 3) n = stripped;
            return n.Length == 0 ? "Звук" : char.ToUpper(n[0]) + n.Substring(1);
        }

        // ================================================================ Spotify → YouTube
        /// <summary>Мета-тег по property/name, в любом порядке атрибутов.</summary>
        public static string Meta(string html, string key)
        {
            var k = Regex.Escape(key);
            var m = Regex.Match(html, $@"<meta[^>]+(?:property|name)=""{k}""[^>]*\scontent=""([^""]*)""", RegexOptions.IgnoreCase);
            if (!m.Success) m = Regex.Match(html, $@"<meta[^>]+content=""([^""]*)""[^>]*\s(?:property|name)=""{k}""", RegexOptions.IgnoreCase);
            return m.Success ? Clean(m.Groups[1].Value) : "";
        }

        /// <summary>Страница трека Spotify → (название, исполнитель).</summary>
        public static (string title, string artist)? ParseSpotify(string html)
        {
            string title = Meta(html, "og:title");
            string artist = Meta(html, "music:musician_description");
            if (artist.Length == 0)
            {
                // og:description: «Исполнитель · Альбом · Song · 1987»
                var d = Meta(html, "og:description");
                var parts = d.Split('·').Select(x => x.Trim()).ToList();
                if (parts.Count >= 2) artist = parts[0];
            }
            var t = HtmlTitle.Match(html);
            if (t.Success && (title.Length == 0 || artist.Length == 0))
            {
                // «Song - Song, Lyrics, and Music Video by Artist | Spotify»
                var tm = Regex.Match(Clean(t.Groups[1].Value), @"^(.*?)\s+-\s+(?:song|сингл|песня|single).*?\s(?:by|исполнитель)\s+(.*?)\s*\|\s*Spotify", RegexOptions.IgnoreCase);
                if (tm.Success)
                {
                    if (title.Length == 0) title = tm.Groups[1].Value.Trim();
                    if (artist.Length == 0) artist = tm.Groups[2].Value.Trim();
                }
            }
            if (title.Length == 0) return null;
            return (title, artist);
        }

        /// <summary>Страница-плеер Spotify (open.spotify.com/embed/track/…) → (название, исполнители). Там данные лежат в JSON.</summary>
        public static (string title, string artist)? ParseSpotifyEmbed(string html)
        {
            static string Unjson(string raw)
            {
                try { return System.Text.Json.JsonSerializer.Deserialize<string>("\"" + raw + "\"") ?? raw; } catch { return raw; }
            }
            string title = "";
            var tm = Regex.Match(html, @"""type""\s*:\s*""track""\s*,\s*""name""\s*:\s*""((?:[^""\\]|\\.)*)""");
            if (!tm.Success) tm = Regex.Match(html, @"""name""\s*:\s*""((?:[^""\\]|\\.)*)""\s*,\s*""uri""\s*:\s*""spotify:track:");
            if (tm.Success) title = Unjson(tm.Groups[1].Value).Trim();
            var names = new List<string>();
            var am = Regex.Match(html, @"""artists""\s*:\s*\[(.*?)\]", RegexOptions.Singleline);
            if (am.Success)
                foreach (Match n in Regex.Matches(am.Groups[1].Value, @"""name""\s*:\s*""((?:[^""\\]|\\.)*)"""))
                {
                    string v = Unjson(n.Groups[1].Value).Trim();
                    if (v.Length > 0 && !names.Contains(v)) names.Add(v);
                }
            if (title.Length == 0)
            {
                var fromPage = ParseSpotify(html);
                if (fromPage != null) return names.Count > 0 ? (fromPage.Value.title, string.Join(", ", names)) : fromPage;
                return null;
            }
            return (title, string.Join(", ", names));
        }

        /// <summary>Официальный oEmbed Spotify → только название трека (без исполнителя).</summary>
        public static string ParseSpotifyOEmbed(string json)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                return doc.RootElement.TryGetProperty("title", out var t) ? (t.GetString() ?? "").Trim() : "";
            }
            catch { return ""; }
        }

        public static async Task<CatalogItem> ResolveSpotify(string url, CancellationToken ct, IProgress<string>? progress = null)
        {
            var u = new Uri(url.Trim());
            var idm = Regex.Match(u.AbsolutePath, @"/track/([A-Za-z0-9]+)");
            if (!idm.Success)
                throw new CatalogException("Из Spotify можно добавить отдельный трек (ссылка вида open.spotify.com/track/…), не альбом и не плейлист.");
            string id = idm.Groups[1].Value;
            progress?.Report("Смотрю трек на Spotify…");
            // Spotify часто отдаёт программам «пустую» страницу — пробуем по очереди: страница трека, плеер-вставка, oEmbed
            (string title, string artist)? parsed = null;
            try { parsed = ParseSpotify(await GetText($"https://open.spotify.com/track/{id}", ct)); } catch (CatalogException) { }
            if (parsed == null || parsed.Value.artist.Length == 0)
            {
                try
                {
                    var e = ParseSpotifyEmbed(await GetText($"https://open.spotify.com/embed/track/{id}", ct));
                    if (e != null && (parsed == null || e.Value.artist.Length > 0)) parsed = e;
                }
                catch (CatalogException) { }
            }
            if (parsed == null)
            {
                try
                {
                    string t = ParseSpotifyOEmbed(await GetText($"https://open.spotify.com/oembed?url=https://open.spotify.com/track/{id}", ct));
                    if (t.Length > 0) parsed = (t, "");
                }
                catch (CatalogException) { }
            }
            if (parsed == null)
                throw new CatalogException("Spotify не отдал название трека. Найдите песню во вкладке «Музыка» по названию — она скачается с YouTube.");
            var (title, artist) = parsed.Value;
            string query = artist.Length > 0 ? $"{artist} - {title}" : title;
            // Spotify отдаёт музыку только под защитой — берём тот же трек с YouTube
            progress?.Report($"Ищу «{query}» на YouTube…");
            var found = await YtDlp.SearchYouTube(query, 3, ct, progress);
            var best = found.FirstOrDefault(f => f.Duration is > 30 and < 1200) ?? found.FirstOrDefault();
            if (best == null) throw new CatalogException($"Не нашёл «{query}» на YouTube");
            string nice = artist.Length > 0 ? $"{artist} — {title}" : title;
            // обложка альбома из Spotify лучше кадра с YouTube
            string thumb = "";
            try { thumb = ParseOEmbedThumb(await GetText($"https://open.spotify.com/oembed?url=https://open.spotify.com/track/{id}", ct)); }
            catch (CatalogException) { }
            return best with { Source = "spotify", Title = nice, Author = "найдено на YouTube: " + best.Author, Thumb = thumb.Length > 0 ? thumb : best.Thumb };
        }

        /// <summary>oEmbed → thumbnail_url.</summary>
        public static string ParseOEmbedThumb(string json)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                return doc.RootElement.TryGetProperty("thumbnail_url", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.String ? t.GetString() ?? "" : "";
            }
            catch { return ""; }
        }

        // ================================================================ по ссылке
        /// <summary>Ссылка на файл или на страницу со звуком → прямой адрес аудио и название.</summary>
        public static async Task<CatalogItem> ResolveLink(string url, CancellationToken ct = default)
        {
            url = url.Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
                throw new CatalogException("Это не похоже на ссылку (нужно http:// или https://)");
            if (AudioExt.Any(e => uri.AbsolutePath.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
                return new CatalogItem("link", url, TitleFromFile(uri.AbsolutePath), url, 0, uri.Host, "", url);

            string html = await GetText(url, ct);
            var found = FindAudioInPage(html, uri);
            if (found == null) throw new CatalogException("На странице не нашлось аудиофайла. Попробуйте прямую ссылку на .mp3");
            return new CatalogItem("link", found.Value.audio, found.Value.title, found.Value.audio, 0, uri.Host, "", url);
        }

        static readonly Regex MetaAudio = new(@"<meta[^>]+(?:property|name)=""(?:og:audio(?::url|:secure_url)?|twitter:player:stream)""[^>]+content=""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex MetaAudio2 = new(@"<meta[^>]+content=""([^""]+)""[^>]+(?:property|name)=""og:audio(?::url|:secure_url)?""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex AnyAudio = new(@"((?:https?:)?//[^'""\s<>()]+?\.(?:mp3|ogg|wav|m4a|aac|opus)(?:\?[^'""\s<>()]*)?|/[^'""\s<>()]+?\.(?:mp3|ogg|wav|m4a|aac|opus)(?:\?[^'""\s<>()]*)?)(?=['""\s)<>])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex OgTitle = new(@"<meta[^>]+property=""og:title""[^>]+content=""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex HtmlTitle = new(@"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

        public static (string audio, string title)? FindAudioInPage(string html, Uri baseUri)
        {
            string? raw = null;
            var m = MetaAudio.Match(html);
            if (!m.Success) m = MetaAudio2.Match(html);
            if (m.Success) raw = m.Groups[1].Value;
            if (raw == null)
            {
                // сначала типичные для саундбордов места: href/src/onclick с аудио
                var all = AnyAudio.Matches(html).Select(x => x.Groups[1].Value).ToList();
                raw = all.FirstOrDefault(a => a.Contains("/sounds/", StringComparison.OrdinalIgnoreCase)) ?? all.FirstOrDefault();
            }
            if (raw == null) return null;
            raw = WebUtility.HtmlDecode(raw);
            if (raw.StartsWith("//")) raw = baseUri.Scheme + ":" + raw;
            var abs = new Uri(baseUri, raw).ToString();

            string title = "";
            var t = OgTitle.Match(html);
            if (t.Success) title = Clean(t.Groups[1].Value);
            if (title.Length == 0)
            {
                var ht = HtmlTitle.Match(html);
                if (ht.Success) title = Clean(ht.Groups[1].Value);
            }
            title = Regex.Replace(title, @"\s*[-|–—]\s*(Instant Sound Effect Button|Myinstants|101 ?Soundboards|Soundboard).*$", "", RegexOptions.IgnoreCase).Trim();
            if (title.Length == 0) title = TitleFromFile(new Uri(abs).AbsolutePath);
            return (abs, title);
        }

        // ================================================================ скачивание
        /// <summary>Скачивает звук во временную папку; имя файла = название (для библиотеки).</summary>
        public static async Task<string> Download(CatalogItem item, CancellationToken ct = default)
        {
            string dir = Path.Combine(Path.GetTempPath(), "PulsePad");
            Directory.CreateDirectory(dir);
            string ext = Path.GetExtension(new Uri(item.AudioUrl).AbsolutePath).ToLowerInvariant();
            if (!AudioExt.Contains(ext)) ext = ".mp3";
            string file = Paths.UniquePath(dir, item.Title.Length > 80 ? item.Title[..80] : item.Title, ext);

            HttpResponseMessage r;
            try { r = await Http.GetAsync(item.AudioUrl, HttpCompletionOption.ResponseHeadersRead, ct); }
            catch (HttpRequestException ex) { throw new CatalogException("Не удалось скачать: " + ex.Message, ex); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new CatalogException("Скачивание заняло слишком долго"); }
            using (r)
            {
                if (!r.IsSuccessStatusCode) throw new CatalogException($"Не удалось скачать: ошибка {(int)r.StatusCode}");
                if (r.Content.Headers.ContentLength > MaxDownload) throw new CatalogException("Файл слишком большой (больше 40 МБ)");
                var type = r.Content.Headers.ContentType?.MediaType ?? "";
                if (type.StartsWith("text/html")) throw new CatalogException("По ссылке оказалась страница, а не аудиофайл");
                await using var src = await r.Content.ReadAsStreamAsync(ct);
                await using var dst = File.Create(file);
                var buf = new byte[81920];
                long total = 0;
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    total += n;
                    if (total > MaxDownload) throw new CatalogException("Файл слишком большой (больше 40 МБ)");
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                }
            }
            return file;
        }
    }
}
