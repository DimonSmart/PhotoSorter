using PhotoSorter.Workbench;
using Xunit;

namespace PhotoSorter.UI.Tests;

public sealed class ThumbnailCacheTests
{
    [Fact]
    public async Task CacheReusesSuccessAndHandlesCorruptFiles()
    {
        int calls = 0;
        var cache = new ThumbnailCache<string, byte[]>(key =>
        {
            Interlocked.Increment(ref calls);
            return key == "bad" ? throw new IOException("Corrupt") : [1, 2, 3];
        });
        var photo = await cache.LoadAsync("photo", CancellationToken.None);
        Assert.NotNull(photo);
        Assert.Same(photo, await cache.LoadAsync("photo", CancellationToken.None));
        Assert.Null(await cache.LoadAsync("bad", CancellationToken.None));
        Assert.Null(await cache.LoadAsync("bad", CancellationToken.None));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task CancellingQueuedAndRunningRequestsDoesNotReturnStaleData()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var cache = new ThumbnailCache<string, byte[]>(key =>
        {
            Interlocked.Increment(ref calls);
            if (key == "old") { entered.TrySetResult(); release.Wait(TimeSpan.FromSeconds(10)); }
            return [42];
        }, parallelism: 1);
        using var oldToken = new CancellationTokenSource();
        using var queuedToken = new CancellationTokenSource();
        var old = cache.LoadAsync("old", oldToken.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var queued = cache.LoadAsync("queued", queuedToken.Token);
            queuedToken.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
            oldToken.Cancel();
        }
        finally { release.Set(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => old);
        Assert.NotNull(await cache.LoadAsync("new", CancellationToken.None));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task CacheIsBounded()
    {
        int calls = 0;
        var cache = new ThumbnailCache<int, object>(_ => { calls++; return new object(); }, capacity: 2);
        await cache.LoadAsync(1, CancellationToken.None);
        await cache.LoadAsync(2, CancellationToken.None);
        await cache.LoadAsync(3, CancellationToken.None);
        await cache.LoadAsync(1, CancellationToken.None);
        Assert.Equal(4, calls);
    }
}
