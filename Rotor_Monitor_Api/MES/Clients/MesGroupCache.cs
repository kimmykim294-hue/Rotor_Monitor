using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.MES.Services;

// Only cache catalog lookups. Quota, duplicate checks and WO verification remain transactional.
public sealed class MesGroupCache(TimeProvider clock)
{
    private sealed record Snapshot(long Version, DateTimeOffset Until, string[] Names);
    private readonly Dictionary<string,Snapshot> entries = new();
    private long version;

    public void Invalidate()
    {
        lock (entries) { version++; entries.Clear(); }
    }

    public async Task<HashSet<string>> GetAsync(RotorMonitorDbContext db, string process, CancellationToken token)
    {
        long current;
        lock (entries)
        {
            current = version;
            if (entries.TryGetValue(process, out var snapshot) && snapshot.Version == version &&
                snapshot.Until > clock.GetUtcNow())
                return new(snapshot.Names, StringComparer.OrdinalIgnoreCase);
        }
        var names = await db.MesGroupCatalog.AsNoTracking()
            .Where(g => g.Status == "ACTIVE" && g.ProcessType == process)
            .Select(g => g.GroupName).ToArrayAsync(token);
        lock (entries)
        {
            if (current == version)
                entries[process] = new(current, clock.GetUtcNow().AddSeconds(30), names);
        }
        // The caller filters opposite F/R destinations in place.
        return new(names, StringComparer.OrdinalIgnoreCase);
    }
}
