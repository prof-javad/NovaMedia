using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace Lumina;

/// <summary>The visibility and lock-free image converters the templates need, as ready-made static instances.</summary>
public static class Conv
{
    sealed class Fn(Func<object?, Visibility> f) : IValueConverter
    {
        public object Convert(object? value, Type t, object? p, CultureInfo c) => f(value);
        public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
    }

    sealed class ImageLoader : IValueConverter
    {
        // Decoding a poster takes a few milliseconds on the UI thread, and every Refresh (a rescan calls it more than once) asks for all of them
        // again. Remember the decoded images so a rescan does not decode the whole Home page once more. A changed file (new size or time)
        // misses the cache, so replaced artwork still shows up.
        readonly object _gate = new();
        readonly Dictionary<(string Path, int MaxWidth, long Size, long Ticks), BitmapImage?> _cache = new();
        readonly Queue<(string Path, int MaxWidth, long Size, long Ticks)> _order = new();
        const int MaxEntries = 220;

        public object? Convert(object? value, Type t, object? p, CultureInfo c)
        {
            if (value is not string path || string.IsNullOrWhiteSpace(path)) return null;
            int maxWidth = p is int i ? i : (p is string s && int.TryParse(s, out var parsed) ? parsed : 0);
            FileInfo fi;
            try { fi = new FileInfo(path); if (!fi.Exists) return null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
            var key = (path, maxWidth, fi.Length, fi.LastWriteTimeUtc.Ticks);
            lock (_gate) if (_cache.TryGetValue(key, out var cached)) return cached;
            var loaded = Load(path, maxWidth);
            lock (_gate)
            {
                if (!_cache.ContainsKey(key))
                {
                    _cache[key] = loaded;
                    _order.Enqueue(key);
                    while (_cache.Count > MaxEntries && _order.Count > 0) _cache.Remove(_order.Dequeue());
                }
            }
            return loaded;
        }

        static BitmapImage? Load(string path, int maxWidth)
        {
            try
            {
                byte[] bytes;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var ms = new MemoryStream((int)Math.Min(fs.Length, int.MaxValue)))
                {
                    fs.CopyTo(ms);
                    bytes = ms.ToArray();
                }
                if (bytes.Length == 0) return null;

                int decodeW = 0;
                if (maxWidth > 0)
                {
                    try
                    {
                        using var hm = new MemoryStream(bytes, writable: false);
                        var dec = BitmapDecoder.Create(hm, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                        if (dec.Frames.Count > 0 && dec.Frames[0].PixelWidth > maxWidth) decodeW = maxWidth;
                    }
                    catch (Exception e) when (e is IOException or NotSupportedException) { }
                }

                var img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                if (decodeW > 0) img.DecodePixelWidth = decodeW;
                using var stream = new MemoryStream(bytes, writable: false);
                img.StreamSource = stream;
                img.EndInit();
                img.Freeze();
                return img;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return null;
            }
        }

        public object? ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>Loads an image without keeping an OS file lock, optionally downscaling wide artwork to save GPU memory.</summary>
    public static readonly IValueConverter SharedImage = new ImageLoader();

    /// <summary>null or empty string hides.</summary>
    public static readonly IValueConverter NullToCollapsed =
        new Fn(v => v is null or "" ? Visibility.Collapsed : Visibility.Visible);

    public static readonly IValueConverter BoolToVisible =
        new Fn(v => v is true ? Visibility.Visible : Visibility.Collapsed);

    /// <summary>Numbers above zero show; zero or less hides (progress bars with nothing to show).</summary>
    public static readonly IValueConverter PositiveToVisible =
        new Fn(v => v is double d && d > 0 ? Visibility.Visible : Visibility.Collapsed);
}
