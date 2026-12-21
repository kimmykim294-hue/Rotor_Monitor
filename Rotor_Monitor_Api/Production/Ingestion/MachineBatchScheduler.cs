namespace RotorMonitor.Api.Production.Services;

public static class MachineBatchScheduler
{
    // Preserve input order within one machine while bounding parallel machines.
    public static Task RunAsync<T>(IReadOnlyList<T> items, Func<T, string> machineKey,
        int parallelism, Func<int, CancellationToken, Task> accept, CancellationToken token) =>
        Parallel.ForEachAsync(Enumerable.Range(0, items.Count).GroupBy(i => machineKey(items[i])),
            new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = token },
            async (indices, ct) =>
            {
                foreach (var index in indices)
                {
                    ct.ThrowIfCancellationRequested();
                    await accept(index, ct);
                }
            });
}
