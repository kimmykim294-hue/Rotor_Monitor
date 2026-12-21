namespace RotorMonitor.Api.Infrastructure.Services;

// Fixed stripes avoid both unbounded key retention and removal races with waiters.
public static class BoundedKeyedLock
{
    private static readonly SemaphoreSlim[] Stripes = Enumerable.Range(0,256).Select(_=>new SemaphoreSlim(1,1)).ToArray();
    private static readonly SemaphoreSlim[] CacheStripes = Enumerable.Range(0,64).Select(_=>new SemaphoreSlim(1,1)).ToArray();
    public static SemaphoreSlim For(string key) => Stripes[(uint)StringComparer.Ordinal.GetHashCode(key) % (uint)Stripes.Length];
    public static SemaphoreSlim ForCache(string key) => CacheStripes[(uint)StringComparer.Ordinal.GetHashCode(key) % (uint)CacheStripes.Length];
}
