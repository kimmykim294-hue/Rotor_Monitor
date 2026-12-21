using Microsoft.Extensions.Caching.Memory;

namespace RotorMonitor.Api.Monitoring.Services;

public sealed class HistoricalDashboardCache : IDisposable
{
    private readonly MemoryCache entries = new(new MemoryCacheOptions { SizeLimit = 256 });
    private readonly SemaphoreSlim[] locks = Enumerable.Range(0, 64)
        .Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public async Task<T> GetAsync<T>(object key, Func<CancellationToken, Task<T>> load, CancellationToken token)
    {
        if (entries.TryGetValue<T>(key, out var cached)) return cached!;
        var gate = locks[(uint)key.GetHashCode() % (uint)locks.Length];
        await gate.WaitAsync(token);
        try
        {
            if (entries.TryGetValue<T>(key, out cached)) return cached!;
            var result = await load(token);
            if (result is not null)
                entries.Set(key, result, new MemoryCacheEntryOptions
                {
                    Size = 1,
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(10)
                });
            return result;
        }
        finally { gate.Release(); }
    }

    public void Dispose()
    {
        entries.Dispose();
        foreach (var gate in locks) gate.Dispose();
    }
}
