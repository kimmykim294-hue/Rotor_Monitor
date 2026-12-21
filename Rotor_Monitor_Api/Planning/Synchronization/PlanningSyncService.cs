using RotorMonitor.Api.MES.Services;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Planning.Services;

public sealed class PlanningSyncService(
    RotorMonitorDbContext db,
    PlanningApiClient client,
    PlanningPreparationService preparation,
    MesSessionStore sessions,
    TimeProvider clock,
    ILogger<PlanningSyncService> logger)
{
    private readonly Guid owner = Guid.NewGuid();
    internal sealed record Pending(string Type, string Slot, DateTimeOffset Start, DateTimeOffset End);
    internal Task<Pending[]> InterruptedAsync(CancellationToken token) =>
        db.Database.SqlQuery<Pending>($"""
            SELECT sync_type AS "Type",slot_key AS "Slot",from_date AS "Start",to_date AS "End"
            FROM planning_sync_runs WHERE status='RUNNING'
                AND COALESCE(heartbeat_at,started_at)<{clock.GetUtcNow().AddMinutes(-10)}
            ORDER BY started_at LIMIT 2
            """).ToArrayAsync(token);

    public async Task<bool> RunAsync(string syncType, string slotKey,
        DateTimeOffset from, DateTimeOffset to, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(syncType);
        ArgumentException.ThrowIfNullOrWhiteSpace(slotKey);
        if (syncType.Length > 20) throw new ArgumentOutOfRangeException(nameof(syncType), "Sync type cannot exceed 20 characters.");
        if (slotKey.Length > 40) throw new ArgumentOutOfRangeException(nameof(slotKey), "Slot key cannot exceed 40 characters.");
        if (to <= from) throw new ArgumentOutOfRangeException(nameof(to), "Planning end time must be later than start time.");
        long? runId = null;
        try
        {
            runId = await ClaimAsync(syncType, slotKey, from, to, token);
            if (runId is null) return false;
            // Planning owns only these production families. Existing recommendations
            // outside the managed lines are intentionally removed; production WOs are
            // preserved because machines remain authoritative.
            await db.Database.ExecuteSqlRawAsync("""
                DELETE FROM planning_schedules WHERE "SourceType"='PLANNING' AND "LineCode" !~* '^(AMF|AHF|STF)'
                """, token);
            var session = await sessions.GetLatestActiveAsync(token);
            if (session?.AccessToken is null)
            {
                await FinishAsync(runId.Value, "AUTH_REQUIRED", 0, 0,
                    "A current user login token is required for planning synchronization.", token);
                return false;
            }
            var pulse = DateTimeOffset.MinValue;
            async Task RenewAsync(CancellationToken ct)
            {
                if (clock.GetUtcNow() < pulse) return;
                if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE planning_sync_runs SET heartbeat_at={clock.GetUtcNow()}
                    WHERE id={runId.Value} AND owner_id={owner} AND status='RUNNING'
                    """, ct) != 1) throw new InvalidOperationException("Planning run ownership changed.");
                pulse = clock.GetUtcNow().AddSeconds(30);
            }
            var schedules = await client.GetSchedulesAsync(from, to, session.AccessToken, token, RenewAsync);
            var prepared = 0;
            foreach (var schedule in schedules)
            {
                token.ThrowIfCancellationRequested();
                await RenewAsync(token);
                if (await preparation.DiscoverAsync(schedule, token)) prepared++;
                db.ChangeTracker.Clear();
            }
            await FinishAsync(runId.Value, "SUCCEEDED", schedules.Length, prepared, null, token);
            logger.LogInformation("Planning {SyncType} sync {SlotKey} completed: {Schedules} schedules, {Prepared} prepared.",
                syncType, slotKey, schedules.Length, prepared);
            return true;
        }
        catch (MesArchiveException exception) when (exception.StatusCode is 401 or 403)
        {
            if (runId.HasValue) await FinishAsync(runId.Value, "AUTH_REQUIRED", 0, 0, exception.Message, CancellationToken.None);
            logger.LogWarning("Planning {SyncType} sync requires a new login token: {Message}", syncType, exception.Message);
            return false;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (runId.HasValue) await FinishAsync(runId.Value, "FAILED", 0, 0, "Planning synchronization was cancelled.", CancellationToken.None);
            throw;
        }
        catch (Exception exception)
        {
            if (runId.HasValue) await FinishAsync(runId.Value, "FAILED", 0, 0, RootCause(exception), CancellationToken.None);
            logger.LogError(exception, "Planning {SyncType} sync {SlotKey} failed.", syncType, slotKey);
            return false;
        }
    }

    private async Task<long?> ClaimAsync(string type, string slot, DateTimeOffset from,
        DateTimeOffset to, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        var rows = await db.Database.SqlQuery<long>($"""
            INSERT INTO planning_sync_runs(sync_type,slot_key,from_date,to_date,status,started_at,owner_id,heartbeat_at)
            VALUES ({type},{slot},{from},{to},'RUNNING',{now},{owner},{now})
            ON CONFLICT(sync_type,slot_key) DO UPDATE SET status='RUNNING',started_at=EXCLUDED.started_at,
                owner_id=EXCLUDED.owner_id,heartbeat_at=EXCLUDED.heartbeat_at,completed_at=NULL,error=NULL,from_date=EXCLUDED.from_date,to_date=EXCLUDED.to_date
            WHERE planning_sync_runs.status IN ('FAILED','AUTH_REQUIRED')
              AND planning_sync_runs.started_at < {now.AddMinutes(-5)}
               OR (planning_sync_runs.status='RUNNING' AND COALESCE(planning_sync_runs.heartbeat_at,planning_sync_runs.started_at)<{now.AddMinutes(-10)})
            RETURNING id AS "Value"
            """).ToListAsync(token);
        return rows.SingleOrDefault() is var id && id > 0 ? id : null;
    }

    private Task FinishAsync(long id, string status, int schedules, int prepared,
        string? error, CancellationToken token) => db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE planning_sync_runs SET status={status},completed_at={clock.GetUtcNow()},
                schedule_count={schedules},prepared_count={prepared},error={error}
            WHERE id={id} AND owner_id={owner} AND status='RUNNING'
            """, token);

    private static string RootCause(Exception exception)
    {
        var messages = new List<string>();
        for (var current = exception; current != null && messages.Count < 4; current = current.InnerException!)
            if (!string.IsNullOrWhiteSpace(current.Message) && !messages.Contains(current.Message))
                messages.Add(current.Message.Trim());
        var result = string.Join(" | ", messages);
        return result.Length <= 2000 ? result : result[..2000];
    }
}
