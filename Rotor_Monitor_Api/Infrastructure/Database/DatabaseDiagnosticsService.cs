using RotorMonitor.Api.Production.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Options;

namespace RotorMonitor.Api.Infrastructure.Services;

public sealed record DatabaseAlert(string Code, string Severity, string Message, long? Value = null);

public sealed class DatabaseDiagnosticsService(
    RotorMonitorDbContext db,
    IOptions<DatabaseMonitoringOptions> monitoring)
{
    public async Task CaptureStorageSnapshotAsync(CancellationToken token)
    {
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO database_storage_snapshots
                (captured_hour,database_bytes,table_bytes,index_bytes,estimated_rows)
            SELECT date_trunc('hour',now()),pg_database_size(current_database()),
                   COALESCE(sum(pg_relation_size(relid)),0)::bigint,
                   COALESCE(sum(pg_indexes_size(relid)),0)::bigint,
                   COALESCE(sum(n_live_tup),0)::bigint
            FROM pg_stat_user_tables
            ON CONFLICT (captured_hour) DO UPDATE SET
                database_bytes=EXCLUDED.database_bytes,table_bytes=EXCLUDED.table_bytes,
                index_bytes=EXCLUDED.index_bytes,estimated_rows=EXCLUDED.estimated_rows;
            INSERT INTO database_table_storage_current
                (table_name,captured_at,estimated_rows,estimated_dead_rows,table_bytes,index_bytes,total_bytes,
                 last_autovacuum_at,last_autoanalyze_at)
            SELECT relname,now(),n_live_tup::bigint,n_dead_tup::bigint,pg_relation_size(relid),
                   pg_indexes_size(relid),pg_total_relation_size(relid),last_autovacuum,last_autoanalyze
            FROM pg_stat_user_tables
            WHERE relname NOT IN ('database_storage_snapshots','database_table_storage_current')
            ON CONFLICT (table_name) DO UPDATE SET
                captured_at=EXCLUDED.captured_at,estimated_rows=EXCLUDED.estimated_rows,
                estimated_dead_rows=EXCLUDED.estimated_dead_rows,table_bytes=EXCLUDED.table_bytes,
                index_bytes=EXCLUDED.index_bytes,total_bytes=EXCLUDED.total_bytes,
                last_autovacuum_at=EXCLUDED.last_autovacuum_at,last_autoanalyze_at=EXCLUDED.last_autoanalyze_at;
            DELETE FROM database_table_storage_current c WHERE NOT EXISTS
                (SELECT 1 FROM pg_stat_user_tables s WHERE s.relname=c.table_name);
            DELETE FROM database_storage_snapshots WHERE captured_hour < now()-interval '180 days';
            """, token);
    }

    public async Task<object> GetStorageAsync(int page, int pageSize, string? sort, CancellationToken token)
    {
        if (page < 1 || pageSize is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(page), "Page must be at least 1 and page size must be between 1 and 100.");
        var normalizedSort = sort?.ToLowerInvariant() is "rows" or "dead-rows" or "name" ? sort.ToLowerInvariant() : "size";
        var summary = await db.Database.SqlQuery<StorageSummaryRow>($"""
            SELECT current_database() AS "Name",COALESCE(s.database_bytes,0) AS "DatabaseBytes",
                COALESCE(t.table_bytes,0) AS "TableBytes",COALESCE(t.index_bytes,0) AS "IndexBytes",
                COALESCE(t.estimated_rows,0) AS "EstimatedRows",COALESCE(t.estimated_dead_rows,0) AS "EstimatedDeadRows",
                COALESCE(t.table_count,0)::integer AS "TableCount",s.captured_hour AS "CapturedAt"
            FROM (SELECT 1) seed
            LEFT JOIN LATERAL (SELECT captured_hour,database_bytes FROM database_storage_snapshots
                ORDER BY captured_hour DESC LIMIT 1) s ON true
            LEFT JOIN LATERAL (SELECT sum(table_bytes)::bigint table_bytes,sum(index_bytes)::bigint index_bytes,
                sum(estimated_rows)::bigint estimated_rows,sum(estimated_dead_rows)::bigint estimated_dead_rows,
                count(*)::integer table_count FROM database_table_storage_current) t ON true
            """).SingleAsync(token);
        var total = summary.TableCount;
        var rows = await db.Database.SqlQuery<RelationMonitorRow>($"""
            SELECT table_name AS "Name",estimated_rows AS "EstimatedRows",estimated_dead_rows AS "EstimatedDeadRows",
                table_bytes AS "TableBytes",index_bytes AS "IndexBytes",total_bytes AS "TotalBytes",
                last_autovacuum_at AS "LastAutovacuumAt",last_autoanalyze_at AS "LastAutoanalyzeAt"
            FROM database_table_storage_current
            ORDER BY CASE WHEN {normalizedSort}='rows' THEN estimated_rows END DESC,
                CASE WHEN {normalizedSort}='dead-rows' THEN estimated_dead_rows END DESC,
                CASE WHEN {normalizedSort}='name' THEN table_name END ASC,
                CASE WHEN {normalizedSort}='size' THEN total_bytes END DESC,table_name
            OFFSET {(page - 1) * pageSize} LIMIT {pageSize}
            """).ToArrayAsync(token);
        var history = await db.Database.SqlQuery<StorageSnapshotRow>($"""
            SELECT captured_hour AS "CapturedAt",database_bytes AS "DatabaseBytes",
                table_bytes AS "TableBytes",index_bytes AS "IndexBytes",estimated_rows AS "EstimatedRows"
            FROM database_storage_snapshots WHERE captured_hour >= now()-interval '30 days'
            ORDER BY captured_hour
            """).ToArrayAsync(token);
        var current = history.LastOrDefault();
        var day = history.LastOrDefault(x => x.CapturedAt <= DateTimeOffset.UtcNow.AddHours(-24));
        var week = history.LastOrDefault(x => x.CapturedAt <= DateTimeOffset.UtcNow.AddDays(-7));
        static long? Delta(StorageSnapshotRow? latest, StorageSnapshotRow? older) =>
            latest is null || older is null ? null : latest.DatabaseBytes - older.DatabaseBytes;
        var totalPages = total == 0 ? 0 : (int)Math.Ceiling(total / (double)pageSize);
        return new
        {
            generatedAt = DateTimeOffset.UtcNow, snapshotAt = summary.CapturedAt,
            database = new { summary.Name, summary.DatabaseBytes, displaySize = FormatBytes(summary.DatabaseBytes),
                summary.TableBytes, tableSize = FormatBytes(summary.TableBytes), summary.IndexBytes,
                indexSize = FormatBytes(summary.IndexBytes), summary.EstimatedRows, summary.EstimatedDeadRows, summary.TableCount },
            growth = new { bytes24Hours = Delta(current, day), bytes7Days = Delta(current, week),
                display24Hours = FormatDelta(Delta(current, day)), display7Days = FormatDelta(Delta(current, week)),
                collectingSince = history.FirstOrDefault()?.CapturedAt },
            history,
            tables = rows.Select(x => new { x.Name,
                x.EstimatedRows,x.EstimatedDeadRows,x.TableBytes,tableSize=FormatBytes(x.TableBytes),
                x.IndexBytes,indexSize=FormatBytes(x.IndexBytes),x.TotalBytes,totalSize=FormatBytes(x.TotalBytes),
                x.LastAutovacuumAt,x.LastAutoanalyzeAt }),
            pagination = new { page,pageSize,totalItems=total,totalPages,hasPreviousPage=page>1,hasNextPage=page<totalPages }
        };
    }
    public async Task<object> GetAsync(CancellationToken token)
    {
        var database = await db.Database.SqlQuery<DatabaseSizeRow>($"""
            SELECT current_database() AS "Name", pg_database_size(current_database()) AS "Bytes"
            """).SingleAsync(token);
        var relations = await db.Database.SqlQuery<RelationSizeRow>($"""
            SELECT c.relname AS "Name",
                   pg_relation_size(c.oid) AS "TableBytes",
                   pg_indexes_size(c.oid) AS "IndexBytes",
                   pg_total_relation_size(c.oid) AS "TotalBytes",
                   COALESCE(s.n_live_tup,0)::bigint AS "EstimatedRows",
                   COALESCE(s.n_dead_tup,0)::bigint AS "EstimatedDeadRows"
            FROM pg_class c
            JOIN pg_namespace n ON n.oid=c.relnamespace
            LEFT JOIN pg_stat_user_tables s ON s.relid=c.oid
            WHERE n.nspname='public' AND c.relkind IN ('r','p')
            ORDER BY pg_total_relation_size(c.oid) DESC
            """).ToListAsync(token);
        var delivery = await db.Database.SqlQuery<DeliveryQueueRow>($"""
            SELECT mes_delivery_state_name(state) AS "State", count(*)::bigint AS "Count",
                   min(received_at) AS "OldestAt"
            FROM mes_delivery
            WHERE state IN (mes_delivery_state_code('QUEUED'),mes_delivery_state_code('WAITING_PROFILE'),
                mes_delivery_state_code('SENDING'),mes_delivery_state_code('VERIFYING_GROUP'),
                mes_delivery_state_code('GROUP_NOT_FOUND'),mes_delivery_state_code('SEND_FAILED'),
                mes_delivery_state_code('SENT_PENDING_PROFILE'))
            GROUP BY state ORDER BY count(*) DESC
            """).ToListAsync(token);
        var pendingMigrations = (await db.Database.GetPendingMigrationsAsync(token)).ToArray();
        var alerts = await GetAlertsAsync(token);
        return new
        {
            generatedAt = DateTimeOffset.UtcNow,
            database = new { database.Name, database.Bytes, displaySize = FormatBytes(database.Bytes) },
            schema = new { current = !pendingMigrations.Any(), pendingMigrations },
            health = new { status = alerts.Count == 0 ? "healthy" : "warning", alerts },
            mesDelivery = new
            {
                pending = delivery.Sum(x => x.Count),
                oldestAt = delivery.Where(x => x.OldestAt.HasValue).Select(x => x.OldestAt).DefaultIfEmpty().Min(),
                states = delivery
            },
            tables = relations.Select(x => new
            {
                x.Name, x.EstimatedRows, x.EstimatedDeadRows,
                x.TableBytes, tableSize = FormatBytes(x.TableBytes),
                x.IndexBytes, indexSize = FormatBytes(x.IndexBytes),
                x.TotalBytes, totalSize = FormatBytes(x.TotalBytes)
            })
        };
    }

    public async Task<IReadOnlyList<DatabaseAlert>> GetAlertsAsync(CancellationToken token)
    {
        var threshold = monitoring.Value;
        var state = await db.Database.SqlQuery<MonitoringStateRow>($"""
            SELECT pg_database_size(current_database()) AS "DatabaseBytes",
              COALESCE((SELECT max(100.0*n_dead_tup/GREATEST(n_live_tup+n_dead_tup,1))
                        FROM pg_stat_user_tables WHERE n_dead_tup >= 1000),0)::double precision AS "MaximumDeadTuplePercent",
              (SELECT min(received_at) FROM mes_delivery
               WHERE state IN (mes_delivery_state_code('QUEUED'),mes_delivery_state_code('WAITING_PROFILE'),
                 mes_delivery_state_code('SENDING'),mes_delivery_state_code('VERIFYING_GROUP'),
                 mes_delivery_state_code('GROUP_NOT_FOUND'),mes_delivery_state_code('SEND_FAILED'),
                 mes_delivery_state_code('SENT_PENDING_PROFILE'))) AS "OldestMesQueueAt",
              (SELECT min(first_result_at) FROM work_order_part_targets
               WHERE lookup_status={(short)PartTargetLookupStatus.Pending}) AS "OldestTargetPendingAt",
              (SELECT min("PurgeAfter") FROM work_order_process_summaries
               WHERE "Status"={WorkOrderStatusValueConverter.ToCode("COMPLETED")} AND "PurgeAfter" < now()) AS "OldestRetentionDueAt",
              (SELECT min("LastSyncedAt") FROM planning_schedules
               WHERE "PreparationStatus" IN ('AUTH_REQUIRED','RETRY_PENDING','NEEDS_REVIEW')
                 AND "DpsStartDate" >= now()
                 AND "DpsStartDate" <= now()+interval '3 days') AS "OldestPlanningProblemAt"
              ,(SELECT min("LastSyncedAt") FROM planning_schedules
                WHERE "PreparationStatus" IN ('WAITING_TARGET','PARTS_READY','DISCOVERED','PREPARING')
                  AND "DpsStartDate" >= now()
                  AND "DpsStartDate" <= now()+interval '6 hours'
                  AND "LastSyncedAt" < now()-interval '2 hours') AS "OldestPlanningTargetMissingAt"
            """).SingleAsync(token);
        var now = DateTimeOffset.UtcNow;
        var alerts = new List<DatabaseAlert>();
        var sizeLimit = threshold.DatabaseSizeWarningGb * 1024L * 1024 * 1024;
        if (state.DatabaseBytes >= sizeLimit)
            alerts.Add(new("DATABASE_SIZE", "WARNING",
                $"Database size is {FormatBytes(state.DatabaseBytes)}; configured warning is {threshold.DatabaseSizeWarningGb} GB.", state.DatabaseBytes));
        if (state.MaximumDeadTuplePercent >= threshold.DeadTupleRatioWarningPercent)
            alerts.Add(new("TABLE_BLOAT", "WARNING",
                $"Maximum dead-tuple ratio is {state.MaximumDeadTuplePercent:0.##}%; check autovacuum and index/table bloat."));
        AddAgeAlert(alerts, "MES_QUEUE_DELAY", state.OldestMesQueueAt, threshold.MesQueueOldestWarningMinutes,
            "Oldest unsent MES delivery");
        AddAgeAlert(alerts, "TARGET_LOOKUP_DELAY", state.OldestTargetPendingAt, threshold.TargetPendingWarningMinutes,
            "Oldest pending Part target lookup");
        AddAgeAlert(alerts, "RETENTION_OVERDUE", state.OldestRetentionDueAt, threshold.RetentionOverdueWarningMinutes,
            "Oldest overdue retention item");
        AddAgeAlert(alerts, "PLANNING_PREPARATION", state.OldestPlanningProblemAt, threshold.TargetPendingWarningMinutes,
            "Upcoming WO preparation problem");
        AddAgeAlert(alerts, "PLANNING_TARGET_MISSING", state.OldestPlanningTargetMissingAt, 120,
            "WO starting within six hours is still waiting for detail preparation");
        return alerts;

        void AddAgeAlert(List<DatabaseAlert> destination, string code, DateTimeOffset? at, int minutes, string label)
        {
            if (at is null || now - at < TimeSpan.FromMinutes(minutes)) return;
            destination.Add(new(code, "WARNING", $"{label} has been waiting for {(int)(now - at.Value).TotalMinutes} minutes."));
        }
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)Math.Max(0, bytes);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return $"{value:0.##} {units[unit]}";
    }

    private static string? FormatDelta(long? bytes) => bytes is null ? null : $"{(bytes >= 0 ? "+" : "-")}{FormatBytes(Math.Abs(bytes.Value))}";

    private sealed record DatabaseSizeRow(string Name, long Bytes);
    private sealed record RelationSizeRow(string Name, long TableBytes, long IndexBytes, long TotalBytes,
        long EstimatedRows, long EstimatedDeadRows);
    private sealed record DeliveryQueueRow(string State, long Count, DateTimeOffset? OldestAt);
    private sealed record MonitoringStateRow(long DatabaseBytes, double MaximumDeadTuplePercent,
        DateTimeOffset? OldestMesQueueAt, DateTimeOffset? OldestTargetPendingAt,
        DateTimeOffset? OldestRetentionDueAt, DateTimeOffset? OldestPlanningProblemAt,
        DateTimeOffset? OldestPlanningTargetMissingAt);
    private sealed record StorageSummaryRow(string Name,long DatabaseBytes,long TableBytes,long IndexBytes,
        long EstimatedRows,long EstimatedDeadRows,int TableCount,DateTimeOffset? CapturedAt);
    private sealed record RelationMonitorRow(string Name,long EstimatedRows,long EstimatedDeadRows,long TableBytes,
        long IndexBytes,long TotalBytes,DateTimeOffset? LastAutovacuumAt,DateTimeOffset? LastAutoanalyzeAt);
    private sealed record StorageSnapshotRow(DateTimeOffset CapturedAt,long DatabaseBytes,long TableBytes,long IndexBytes,long EstimatedRows);
}
