using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Circularity.Engine;

namespace Circularity;

/// <summary>
/// Renders small PDF page thumbnails on a background thread through PDFium, prioritizing visible
/// pages first, capping cached bitmaps with an LRU limit, and cancelling cleanly when closed.
/// </summary>
internal sealed class PageThumbnailLoader : IDisposable
{
    private const int DefaultCacheCapacity = 120;

    private readonly PdfiumDocument _document;
    private readonly int _maxSide;
    private readonly int _cacheCapacity;
    private readonly Action<int, BitmapSource> _onRendered;
    private readonly object _gate = new();
    private readonly Dictionary<int, LinkedListNode<(int SourceIndex, BitmapSource Bitmap)>> _cache = new();
    private readonly LinkedList<(int SourceIndex, BitmapSource Bitmap)> _lru = new();
    private readonly HashSet<int> _unreadable = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Task _worker;

    private int[] _prioritizedIndices = Array.Empty<int>();
    private bool _disposed;

    public PageThumbnailLoader(
        PdfiumDocument document,
        int maxSide,
        Action<int, BitmapSource> onRendered,
        int cacheCapacity = DefaultCacheCapacity)
    {
        _document = document;
        _maxSide = Math.Clamp(maxSide, 80, 400);
        _cacheCapacity = Math.Max(16, cacheCapacity);
        _onRendered = onRendered;
        _worker = Task.Run(WorkerLoop);
    }

    /// <summary>Returns a cached thumbnail if available (promoting it in the LRU), or null while pending.</summary>
    public BitmapSource? TryGet(int sourceIndex)
    {
        lock (_gate)
        {
            if (!_cache.TryGetValue(sourceIndex, out var node))
                return null;
            _lru.Remove(node);
            _lru.AddFirst(node);
            return node.Value.Bitmap;
        }
    }

    /// <summary>True when every source index in the current priority list has already been rendered.</summary>
    public bool ArePrioritizedLoaded
    {
        get
        {
            lock (_gate)
            {
                foreach (int index in _prioritizedIndices)
                {
                    if (!_cache.ContainsKey(index) && !_unreadable.Contains(index))
                        return false;
                }
                return true;
            }
        }
    }

    /// <summary>Updates which source pages should be rendered first (typically visible rows plus a 1-row buffer).</summary>
    public void SetPriority(IReadOnlyList<int> sourceIndices)
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            var copy = new int[sourceIndices.Count];
            for (int i = 0; i < sourceIndices.Count; i++)
                copy[i] = sourceIndices[i];
            _prioritizedIndices = copy;
        }
        try
        {
            _wake.Set();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void WorkerLoop()
    {
        var token = _cts.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                int nextIndex = NextPendingIndex();
                if (nextIndex < 0)
                {
                    WaitHandle.WaitAny(new[] { _wake, token.WaitHandle });
                    continue;
                }

                BitmapSource bitmap;
                try
                {
                    bitmap = _document.RenderPage(nextIndex, scale: 1.0, maxSide: _maxSide);
                }
                catch (Exception ex) when (ex is InvalidOperationException or OutOfMemoryException or ObjectDisposedException)
                {
                    Log.Write($"Couldn't render thumbnail for page {nextIndex + 1}: {ex.Message}");
                    // Skipped from now on, so one bad page doesn't hold up the pages after it.
                    lock (_gate)
                        _unreadable.Add(nextIndex);
                    continue;
                }

                if (token.IsCancellationRequested)
                    break;

                Store(nextIndex, bitmap);
                _onRendered(nextIndex, bitmap);
            }
        }
        finally
        {
            _document.Dispose();
        }
    }

    private int NextPendingIndex()
    {
        lock (_gate)
        {
            foreach (int index in _prioritizedIndices)
            {
                if (!_cache.ContainsKey(index) && !_unreadable.Contains(index))
                    return index;
            }
            return -1;
        }
    }

    private void Store(int sourceIndex, BitmapSource bitmap)
    {
        lock (_gate)
        {
            if (_cache.TryGetValue(sourceIndex, out var existing))
            {
                _lru.Remove(existing);
                _cache.Remove(sourceIndex);
            }

            var node = new LinkedListNode<(int, BitmapSource)>((sourceIndex, bitmap));
            _lru.AddFirst(node);
            _cache[sourceIndex] = node;

            while (_cache.Count > _cacheCapacity && _lru.Last is { } oldest)
            {
                _lru.RemoveLast();
                _cache.Remove(oldest.Value.SourceIndex);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
        }
        _cts.Cancel();
        try
        {
            _wake.Set();
        }
        catch (ObjectDisposedException)
        {
        }
        try
        {
            _worker.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }
        _wake.Dispose();
        _cts.Dispose();
    }
}
