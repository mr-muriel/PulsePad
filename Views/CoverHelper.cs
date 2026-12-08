using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DazzlePad.Core;

namespace DazzlePad.Views
{
    /// <summary>Обложки и картинки-значки: обрезка в квадрат, уменьшение, сохранение в covers\, кэш для плиток.</summary>
    public static class CoverHelper
    {
        public const string ImageFilter = "Картинки|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp;*.jfif|Все файлы|*.*";

        /// <summary>
        /// Картинка → квадрат size×size jpg/png в covers\. letterbox — у кадров YouTube сверху и снизу чёрные полосы (4:3 → 16:9).
        /// Возвращает полный путь или null, если картинку не удалось прочитать.
        /// </summary>
        public static string? Save(byte[] data, string stem, bool letterbox = false, int size = 320, bool png = false)
        {
            try
            {
                var src = Decode(data);
                if (src == null) return null;
                int w = src.PixelWidth, h = src.PixelHeight;
                var rect = new Int32Rect(0, 0, w, h);
                if (letterbox && w * 3 == h * 4)   // 4:3 с полосами → середина 16:9
                {
                    int ch = w * 9 / 16;
                    rect = new Int32Rect(0, (h - ch) / 2, w, ch);
                }
                // квадрат по центру
                int side = Math.Min(rect.Width, rect.Height);
                rect = new Int32Rect(rect.X + (rect.Width - side) / 2, rect.Y + (rect.Height - side) / 2, side, side);
                BitmapSource img = new CroppedBitmap(src, rect);
                if (side > size)
                {
                    double k = (double)size / side;
                    img = new TransformedBitmap(img, new ScaleTransform(k, k));
                }
                Directory.CreateDirectory(Paths.Covers);
                string path = Paths.UniquePath(Paths.Covers, Paths.SafeFileName(stem), png ? ".png" : ".jpg");
                BitmapEncoder enc = png ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = 88 };
                enc.Frames.Add(BitmapFrame.Create(img));
                using (var fs = File.Create(path)) enc.Save(fs);
                return path;
            }
            catch { return null; }
        }

        public static string? SaveFile(string file, string stem, int size = 320, bool png = false)
        {
            try { return Save(File.ReadAllBytes(file), stem, false, size, png); }
            catch { return null; }
        }

        static BitmapSource? Decode(byte[] data)
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(data);
            bmp.EndInit();
            bmp.Freeze();
            // приводим к обычному формату (у некоторых png/gif — палитра, Jpeg-кодер её не любит)
            if (bmp.Format != PixelFormats.Bgra32 && bmp.Format != PixelFormats.Bgr32)
            {
                var conv = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
                conv.Freeze();
                return conv;
            }
            return bmp;
        }

        /// <summary>Скачать обложку для звука (тихо: не вышло — значит без обложки).</summary>
        public static async Task<bool> Fetch(Sound s, string url, bool youtube)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            var data = await SoundCatalog.GetImage(url);
            if (data == null) return false;
            var path = Save(data, "cover-" + s.Id, letterbox: youtube);
            if (path == null) return false;
            App.Library.SetCover(s, path);
            return true;
        }

        // ---------------------------------------------------------------- кэш для плиток
        static readonly ConcurrentDictionary<string, (DateTime stamp, ImageSource img)> Cache = new(StringComparer.OrdinalIgnoreCase);

        public static ImageSource? Load(string path, int decode = 240)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists) return null;
                string key = path + "|" + decode;
                if (Cache.TryGetValue(key, out var c) && c.stamp == fi.LastWriteTimeUtc) return c.img;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;   // файл не держим — его можно заменить или удалить
                bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                bmp.DecodePixelWidth = decode;
                bmp.UriSource = new Uri(path);
                bmp.EndInit();
                bmp.Freeze();
                Cache[key] = (fi.LastWriteTimeUtc, bmp);
                return bmp;
            }
            catch { return null; }
        }

        public static void Forget(string path)
        {
            foreach (var k in Cache.Keys)
                if (k.StartsWith(path + "|", StringComparison.OrdinalIgnoreCase)) Cache.TryRemove(k, out _);
        }
    }
}
