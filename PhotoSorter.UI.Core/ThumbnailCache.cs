namespace PhotoSorter.Workbench;

/// <summary>Bounded cache with shared in-flight decoding and independent caller cancellation.</summary>
public sealed class ThumbnailCache<TKey, TValue>(Func<TKey, TValue?> decode, int capacity = 256, int parallelism = 3,
    long byteBudget = long.MaxValue, Func<TValue, long>? sizeOf = null)
    where TKey : notnull where TValue : class
{
    private sealed class Flight
    {
        public readonly CancellationTokenSource Queued = new();
        public readonly TaskCompletionSource<TValue?> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Waiters;
        public bool Running;
    }

    private readonly SemaphoreSlim slots = new(Math.Max(1, parallelism));
    private readonly Dictionary<TKey, (TValue? Value, long Size)> cache = new();
    private readonly Queue<TKey> order = new();
    private readonly Dictionary<(TKey Key, bool Cache), Flight> pending = new();
    private readonly object gate = new();
    private long bytes;

    public async Task<TValue?> LoadAsync(TKey key, CancellationToken token, bool cacheResult = true)
    {
        token.ThrowIfCancellationRequested();
        var id = (key, cacheResult);
        Flight flight;
        lock (gate)
        {
            if (cacheResult && cache.TryGetValue(key, out var cached)) return cached.Value;
            if (!pending.TryGetValue(id, out flight!))
            {
                flight = new Flight();
                pending.Add(id, flight);
                _ = Task.Run(() => DecodeAsync(id, flight));
            }
            flight.Waiters++;
        }
        try { return await flight.Completion.Task.WaitAsync(token).ConfigureAwait(false); }
        finally
        {
            lock (gate)
            {
                if (--flight.Waiters == 0 && !flight.Running && pending.TryGetValue(id, out var current) && ReferenceEquals(current, flight))
                {
                    pending.Remove(id);
                    flight.Queued.Cancel();
                }
            }
        }
    }

    private async Task DecodeAsync((TKey Key, bool Cache) id, Flight flight)
    {
        bool acquired = false;
        try
        {
            await slots.WaitAsync(flight.Queued.Token).ConfigureAwait(false);
            acquired = true;
            lock (gate)
            {
                flight.Queued.Token.ThrowIfCancellationRequested();
                flight.Running = true;
            }
            TValue? value;
            try { value = decode(id.Key); }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException) { value = null; }
            lock (gate)
            {
                if (id.Cache && !cache.ContainsKey(id.Key))
                {
                    long size = value is null ? 0 : Math.Max(0, sizeOf?.Invoke(value) ?? 0);
                    if (size <= byteBudget)
                    {
                        while (order.Count > 0 && (order.Count >= Math.Max(1, capacity) || bytes > byteBudget - size))
                        {
                            var oldest = order.Dequeue();
                            bytes -= cache[oldest].Size;
                            cache.Remove(oldest);
                        }
                        cache.Add(id.Key, (value, size));
                        order.Enqueue(id.Key);
                        bytes += size;
                    }
                }
            }
            flight.Completion.TrySetResult(value);
        }
        catch (OperationCanceledException) { flight.Completion.TrySetCanceled(); }
        catch (Exception ex) { flight.Completion.TrySetException(ex); }
        finally
        {
            lock (gate)
            {
                if (pending.TryGetValue(id, out var current) && ReferenceEquals(current, flight)) pending.Remove(id);
                flight.Queued.Dispose();
            }
            if (acquired) slots.Release();
        }
    }
}
