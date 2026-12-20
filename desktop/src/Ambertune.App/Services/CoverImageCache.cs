using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ambertune.Core;
using Ambertune.Core.Covers;

namespace Ambertune.App.Services;

/// <summary>
/// Decodes cover images at display size off the UI thread and keeps recently used ones in memory (LRU with a byte
/// budget), so scrolling through thousands of songs or hundreds of albums stays smooth without unbounded memory.
/// </summary>
public static class CoverImageCache
{
    private const long BudgetBytes = 96L * 1024 * 1024;
    private static readonly object Gate = new();
    private static readonly Dictionary<(string Id, int Size), LinkedListNode<Entry>> Map = new();
    private static readonly LinkedList<Entry> Lru = new();
    private static CoverStore? _store;
    private static long _usedBytes;

    /// <summary>The profile's covers (again after a profile switch: the other profile's pictures are let go).</summary>
    public static void Initialize(CoverStore store)
    {
        lock (Gate)
        {
            _store = store;
            Map.Clear();
            Lru.Clear();
            _usedBytes = 0;
        }
    }

    /// <summary>Where the cover files are (also read by the cover glow).</summary>
    internal static CoverStore? Store => _store;

    public static bool TryGet(string coverId, int pixelSize, out ImageSource? image)
    {
        lock (Gate)
        {
            if (Map.TryGetValue((coverId, Bucket(pixelSize)), out var node))
            {
                Lru.Remove(node);
                Lru.AddFirst(node);
                image = node.Value.Image;
                return true;
            }
        }

        image = null;
        return false;
    }

    public static Task<ImageSource?> LoadAsync(string coverId, int pixelSize)
    {
        var key = (coverId, Bucket(pixelSize));
        return Task.Run(() =>
        {
            var image = Decode(coverId, key.Item2);
            Add(key, image);
            return image;
        });
    }

    /// <summary>Drops all cached sizes of a cover (call after the image file changed).</summary>
    public static void Invalidate(string coverId)
    {
        lock (Gate)
        {
            foreach (var key in Map.Keys.Where(k => k.Id == coverId).ToList())
            {
                Remove(Map[key]);
            }
        }
    }

    // Round up to a few sizes so nearby sizes share one decoded bitmap.
    private static int Bucket(int pixels) => pixels <= 64 ? 64 : pixels <= 128 ? 128 : pixels <= 256 ? 256 : 512;

    private static void Add((string Id, int Size) key, ImageSource? image)
    {
        var bytes = image is BitmapSource bitmap ? (long)bitmap.PixelWidth * bitmap.PixelHeight * 4 : 0;
        lock (Gate)
        {
            if (Map.TryGetValue(key, out var existing))
            {
                Remove(existing);
            }

            Map[key] = Lru.AddFirst(new Entry(key, image, bytes));
            _usedBytes += bytes;
            while (_usedBytes > BudgetBytes && Lru.Last is { } last && last != Lru.First)
            {
                Remove(last);
            }
        }
    }

    private static void Remove(LinkedListNode<Entry> node)
    {
        Lru.Remove(node);
        Map.Remove(node.Value.Key);
        _usedBytes -= node.Value.Bytes;
    }

    private static ImageSource? Decode(string coverId, int size)
    {
        var path = _store?.GetPath(coverId);
        if (path is null || !File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.DecodePixelWidth = size;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze(); // frozen bitmaps can cross from this worker thread to the UI thread
            return bitmap;
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not decode cover image '{path}': {ex.Message}");
            return null;
        }
    }

    private sealed record Entry((string Id, int Size) Key, ImageSource? Image, long Bytes);
}
