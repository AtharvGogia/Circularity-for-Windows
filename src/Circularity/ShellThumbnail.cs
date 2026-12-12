using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Circularity;

/// <summary>
/// Loads Windows shell thumbnails via <c>IShellItemImageFactory::GetImage</c> on a dedicated
/// background STA thread, converts them to frozen <see cref="BitmapSource"/> instances, and keeps
/// a small cache keyed by path, last-write time and pixel size.
/// </summary>
internal static class ShellThumbnail
{
    private const int MaxCacheEntries = 24;
    private const int SIIGBF_BIGGERSIZEOK = 0x00000001;
    private const int SIIGBF_THUMBNAILONLY = 0x00000008;
    private static readonly Guid IShellItemImageFactoryGuid = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");

    private readonly record struct CacheKey(string Path, long LastWriteUtcTicks, int PixelSize);
    private sealed record Request(string Path, CacheKey Key, CancellationToken Token, TaskCompletionSource<BitmapSource?> Completion);

    private static readonly object CacheLock = new();
    private static readonly Dictionary<CacheKey, BitmapSource> Cache = new();
    private static readonly LinkedList<CacheKey> CacheOrder = new();

    private static readonly BlockingCollection<Request> Queue = new();
    private static int _workerStarted;

    /// <summary>Returns a previously loaded thumbnail immediately if the file hasn't changed.</summary>
    public static bool TryGetCached(string? path, int pixelSize, out BitmapSource? thumbnail)
    {
        thumbnail = null;
        if (!TryMakeKey(path, pixelSize, out var key))
            return false;

        lock (CacheLock)
            return Cache.TryGetValue(key, out thumbnail);
    }

    /// <summary>
    /// Fetches a shell thumbnail asynchronously on a background STA thread. Returns null when the file
    /// doesn't exist, has no shell thumbnail, fails to load, or the request is cancelled.
    /// </summary>
    public static Task<BitmapSource?> LoadAsync(string? path, int pixelSize, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested || !TryMakeKey(path, pixelSize, out var key))
            return Task.FromResult<BitmapSource?>(null);

        lock (CacheLock)
        {
            if (Cache.TryGetValue(key, out var cached))
                return Task.FromResult<BitmapSource?>(cached);
        }

        EnsureWorker();
        var tcs = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Queue.Add(new Request(path!, key, cancellationToken, tcs));
        return tcs.Task;
    }

    private static bool TryMakeKey(string? path, int pixelSize, out CacheKey key)
    {
        key = default;
        if (string.IsNullOrWhiteSpace(path) || pixelSize <= 0)
            return false;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                return false;
            key = new CacheKey(info.FullName.ToUpperInvariant(), info.LastWriteTimeUtc.Ticks, pixelSize);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void EnsureWorker()
    {
        if (Interlocked.CompareExchange(ref _workerStarted, 1, 0) != 0)
            return;

        var thread = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "Circularity.ShellThumbnail",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private static void WorkerLoop()
    {
        foreach (var request in Queue.GetConsumingEnumerable())
        {
            if (request.Token.IsCancellationRequested)
            {
                request.Completion.TrySetResult(null);
                continue;
            }

            BitmapSource? bitmap = null;
            try
            {
                bitmap = Extract(request.Path, request.Key.PixelSize);
                if (bitmap != null)
                    Remember(request.Key, bitmap);
            }
            catch (Exception)
            {
                bitmap = null;
            }
            request.Completion.TrySetResult(request.Token.IsCancellationRequested ? null : bitmap);
        }
    }

    private static BitmapSource? Extract(string path, int pixelSize)
    {
        IShellItemImageFactory? factory = null;
        IntPtr hBitmap = IntPtr.Zero;
        try
        {
            int hr = SHCreateItemFromParsingName(path, IntPtr.Zero, in IShellItemImageFactoryGuid, out factory);
            if (hr != 0 || factory == null)
                return null;

            hr = factory.GetImage(new SIZE { cx = pixelSize, cy = pixelSize },
                SIIGBF_THUMBNAILONLY | SIIGBF_BIGGERSIZEOK, out hBitmap);
            if (hr != 0 || hBitmap == IntPtr.Zero)
                return null;

            var source = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero)
                DeleteObject(hBitmap);
            if (factory != null)
                Marshal.ReleaseComObject(factory);
        }
    }

    private static void Remember(CacheKey key, BitmapSource bitmap)
    {
        lock (CacheLock)
        {
            if (Cache.ContainsKey(key))
                return;
            if (Cache.Count >= MaxCacheEntries && CacheOrder.First is { } oldest)
            {
                CacheOrder.RemoveFirst();
                Cache.Remove(oldest.Value);
            }
            Cache[key] = bitmap;
            CacheOrder.AddLast(key);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int cx;
        public int cy;
    }

    [ComImport]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        IntPtr pbc,
        in Guid riid,
        out IShellItemImageFactory ppv);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);
}
