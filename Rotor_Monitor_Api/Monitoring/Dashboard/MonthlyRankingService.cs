using RotorMonitor.Api.Production.Services;
﻿using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;
using static RotorMonitor.Api.Monitoring.Services.OperatorPerformanceService;

namespace RotorMonitor.Api.Monitoring.Services;

public sealed record RankingEntry(int Month, int Rank, string OperatorId, int Output);
public sealed record RankingRound(DateOnly Month, int Revision, DateTimeOffset FinalizedAt, string Actor, string Reason);

public sealed class MonthlyRankingService(RotorMonitorDbContext db, TimeProvider clock,
    IOptions<TimeOptions> time, IOptions<RetentionOptions> retention)
{
    private readonly TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(time.Value.PlantTimeZoneId);
    private DateTime LocalNow => TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime;
    private DateTimeOffset Start(DateOnly date) =>
        TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), zone);
    private static DateOnly First(DateTime date) => new(date.Year, date.Month, 1);

    // Refuse to reconstruct a month whose first day may already have been purged.
    public IEnumerable<DateOnly> DueMonths()
    {
        var now = LocalNow;
        var cutoff = DateOnly.FromDateTime(now.AddDays(-retention.Value.CompletedWorkOrderDays));
        for (var d = First(now.AddHours(-1)).AddMonths(-1); d >= cutoff; d = d.AddMonths(-1))
            yield return d;
    }

    public async Task<bool> CloseAsync(string process, DateOnly month, string? actor, string? reason,
        CancellationToken ct)
    {
        if (!DueMonths().Contains(month)) return false;
        var code = ProductionProcessValueConverter.ToCode(process);
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var key = month.Year * 10000 + month.Month * 100 + code;
        if (!await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock(73451,{key}) AS \"Value\"")
                .SingleAsync(ct)) return false;
        var revision = await db.Database.SqlQuery<int>($"""
            SELECT coalesce(max(revision),0) AS "Value" FROM ranking_rounds
            WHERE process={code} AND month_start={month}
            """).SingleAsync(ct);
        if (revision > 0 && actor is null) return false;

        var next = month.AddMonths(1);
        var from = Start(month);
        var to = Start(next);
        var firstDay = month.ToDateTime(TimeOnly.MinValue);
        var nextDay = next.ToDateTime(TimeOnly.MinValue);
        if (await db.ProductionDailySummaries.AnyAsync(x => x.ProcessType == process &&
            x.ProductionDate >= firstDay && x.ProductionDate < nextDay, ct)) return false;

        var rows = await db.OperatorHourlySummaries.AsNoTracking().Where(x => x.ProcessType == process &&
            x.BucketStart >= from && x.BucketStart < to).GroupBy(x => x.OperatorId)
            .Select(g => new AggregateRow(g.Key, g.Sum(x => x.PassAttempts), g.Sum(x => x.MaterialFailAttempts),
                g.Sum(x => x.TestFailAttempts), g.Sum(x => x.Output), 0, 0)).ToListAsync(ct);
        var totals = await db.ProductionHourlySummaries.Where(x => x.ProcessType == process &&
            x.BucketStart >= from && x.BucketStart < to).GroupBy(x => x.ProcessType)
            .Select(g => new { Pass = g.Sum(x => x.PassAttempts), Fail = g.Sum(x => x.FailAttempts),
                Test = g.Sum(x => x.TestFailAttempts), Output = g.Sum(x => x.Output) }).SingleOrDefaultAsync(ct);
        if (totals is null || totals.Pass != rows.Sum(x => x.Pass) || totals.Fail != rows.Sum(x => x.MaterialFail)
            || totals.Test != rows.Sum(x => x.TestFail) || totals.Output != rows.Sum(x => x.Output)) return false;

        var ranked = OrderRanking(rows.Where(x => x.OperatorId != OperatorHourlySummaryService.UnassignedOperator)).ToArray();
        if (ranked.Length == 0) return false;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH inserted AS (
                INSERT INTO ranking_rounds(month_start,process,revision,actor,reason)
                VALUES ({month},{code},{revision+1},{actor ?? "worker"},{reason ?? "Monthly close"})
                RETURNING id
            )
            INSERT INTO monthly_rankings(round_id,place,operator_id,output,pass_attempts,material_fail,test_fail)
            SELECT id,ord::int,op,output,pass,fail,test FROM inserted CROSS JOIN
              unnest({ranked.Select(x=>x.OperatorId).ToArray()}, {ranked.Select(x=>x.Output).ToArray()},
                     {ranked.Select(x=>x.Pass).ToArray()}, {ranked.Select(x=>x.MaterialFail).ToArray()},
                     {ranked.Select(x=>x.TestFail).ToArray()})
              WITH ORDINALITY AS results(op,output,pass,fail,test,ord)
            """,ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<List<RankingRound>> AuditAsync(string process, DateOnly month, CancellationToken ct) =>
        await db.Database.SqlQuery<RankingRound>($"""
            SELECT month_start AS "Month",revision AS "Revision",finalized_at AS "FinalizedAt",
                   actor AS "Actor",reason AS "Reason" FROM ranking_rounds
            WHERE process={ProductionProcessValueConverter.ToCode(process)} AND month_start={month}
            ORDER BY revision DESC
            """).ToListAsync(ct);

    public async Task<object> ReadAsync(string process, int year, int top, bool summary, CancellationToken ct)
    {
        var code = ProductionProcessValueConverter.ToCode(process);
        var start = new DateOnly(year,1,1);
        var entries = await db.Database.SqlQuery<RankingEntry>($"""
            SELECT extract(month FROM r.month_start)::int AS "Month", m.place AS "Rank",
                   m.operator_id AS "OperatorId",m.output AS "Output"
            FROM (SELECT DISTINCT ON (month_start) id,month_start FROM ranking_rounds
                  WHERE process={code} AND month_start >= {start} AND month_start < {start.AddYears(1)}
                  ORDER BY month_start,revision DESC) r
            JOIN monthly_rankings m ON m.round_id=r.id AND m.place <= {top}
            ORDER BY r.month_start,m.place
            """).ToListAsync(ct);
        if (summary) return entries.GroupBy(x=>x.OperatorId).Select(g=>new {
            operatorId=g.Key, months=g.Count(), counts=Enumerable.Range(1,top).Select(i=>g.Count(x=>x.Rank==i))
        }).OrderByDescending(x=>x.months).ThenBy(x=>x.operatorId);
        var current = First(LocalNow);
        return new { year, processType=process, current, from=Start(current), to=clock.GetUtcNow(),
            pending=DueMonths().Where(d=>d.Year==year && !entries.Any(e=>e.Month==d.Month)).Select(d=>d.Month),
            entries };
    }
}
