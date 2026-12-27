using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace AirBridge.Services;

public static class ThumbnailHelper
{
    private const int MaxCacheEntries = 160;
    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, LinkedListNode<(string Key, BitmapSource? Value)>> CacheMap = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<(string Key, BitmapSource? Value)> CacheLru = new();
    private static readonly ConcurrentDictionary<string, byte> InFlightLoads = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsSupportedImage(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif" or ".webp" or ".ico";
    }

    /// <summary>
    /// Non-blocking cache lookup for UI thread list rendering.
    /// Returns true if already cached (even if decode previously failed / null).
    /// </summary>
    public static bool TryGetCachedThumbnail(string fullPath, out BitmapSource? thumbnail)
    {
        thumbnail = null;
        if (string.IsNullOrWhiteSpace(fullPath) || !IsSupportedImage(fullPath))
        {
            return true;
        }

        lock (CacheLock)
        {
            if (CacheMap.TryGetValue(fullPath, out var node))
            {
                CacheLru.Remove(node);
                CacheLru.AddFirst(node);
                thumbnail = node.Value.Value;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Decodes a thumbnail off the UI thread and invokes onDecoded when a valid bitmap becomes ready.
    /// Deduplicates concurrent requests for the same path.
    /// </summary>
    public static void WarmThumbnailAsync(string fullPath, Action onDecoded, int decodeWidth = 88)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !IsSupportedImage(fullPath)) return;
        if (TryGetCachedThumbnail(fullPath, out _)) return;
        if (!InFlightLoads.TryAdd(fullPath, 0)) return;

        _ = Task.Run(() =>
        {
            try
            {
                BitmapSource? bmp = DecodeThumbnailCore(fullPath, decodeWidth);
                PutCache(fullPath, bmp);
                if (bmp != null)
                {
                    onDecoded();
                }
            }
            finally
            {
                InFlightLoads.TryRemove(fullPath, out _);
            }
        });
    }

    public static BitmapSource? TryLoadThumbnail(string fullPath, int decodeWidth = 88)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !IsSupportedImage(fullPath))
        {
            return null;
        }

        if (TryGetCachedThumbnail(fullPath, out var cached))
        {
            return cached;
        }

        BitmapSource? bmp = DecodeThumbnailCore(fullPath, decodeWidth);
        PutCache(fullPath, bmp);
        return bmp;
    }

    private static BitmapSource? DecodeThumbnailCore(string fullPath, int decodeWidth)
    {
        try
        {
            if (!File.Exists(fullPath)) return null;
            var info = new FileInfo(fullPath);
            if (info.Length == 0 || info.Length > 40 * 1024 * 1024) return null;

            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = decodeWidth;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static void PutCache(string key, BitmapSource? value)
    {
        lock (CacheLock)
        {
            if (CacheMap.TryGetValue(key, out var existing))
            {
                CacheLru.Remove(existing);
                existing.Value = (key, value);
                CacheLru.AddFirst(existing);
                return;
            }

            var node = new LinkedListNode<(string Key, BitmapSource? Value)>((key, value));
            CacheLru.AddFirst(node);
            CacheMap[key] = node;

            while (CacheMap.Count > MaxCacheEntries && CacheLru.Last != null)
            {
                var oldest = CacheLru.Last;
                CacheLru.RemoveLast();
                CacheMap.Remove(oldest.Value.Key);
            }
        }
    }
}
