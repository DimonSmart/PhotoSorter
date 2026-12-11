namespace PhotoSorter.Workbench;

/// <summary>Bounded, in-memory cache; the decoder always runs off the caller's UI thread.</summary>
public sealed class ThumbnailCache<TKey, TValue>(Func<TKey, TValue?> decode, int capacity = 256, int parallelism = 3)
    where TKey : notnull where TValue : class
{
    private readonly SemaphoreSlim slots = new(Math.Max(1, parallelism));
    private readonly Dictionary<TKey, TValue?> cache = new();
    private readonly Queue<TKey> order = new();
    private readonly object gate = new();

    public async Task<TValue?> LoadAsync(TKey key, CancellationToken token, bool cacheResult = true)
    {
        token.ThrowIfCancellationRequested();
        lock (gate)
            if (cacheResult && cache.TryGetValue(key, out var cached)) return cached;
        await slots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            lock (gate)
                if (cacheResult && cache.TryGetValue(key, out var cached)) return cached;
            TValue? value;
            try { value = await Task.Run(() => decode(key), token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException) { value = null; }
            token.ThrowIfCancellationRequested();
            if (cacheResult)
                lock (gate)
                {
                    if (!cache.ContainsKey(key))
                    {
                        cache.Add(key, value);
                        order.Enqueue(key);
                        while (order.Count > Math.Max(1, capacity)) cache.Remove(order.Dequeue());
                    }
                }
            return value;
        }
        finally { slots.Release(); }
    }
}
