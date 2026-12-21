using RotorMonitor.Api.Monitoring.Services;
﻿using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;

using System.Text.Json;

internal static class RankingCheck
{
    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.Parse("2026-12-01T01:00:00+07:00").ToUniversalTime();
    }

    public static async Task RunAsync()
    {
        await using var db = new RotorMonitorDbContext(new DbContextOptionsBuilder<RotorMonitorDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("ConnectionStrings__RotorMonitor")).Options);
        await db.Database.OpenConnectionAsync();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TEMP TABLE ranking_rounds (LIKE public.ranking_rounds INCLUDING ALL);
            CREATE TEMP TABLE monthly_rankings (LIKE public.monthly_rankings INCLUDING ALL);
            CREATE TEMP TABLE production_daily_summaries ("ProductionDate" date, "ProcessType" smallint);
            CREATE TEMP VIEW production_daily_fallback AS SELECT * FROM production_daily_summaries;
            CREATE TEMP TABLE operator_hourly_summaries ("BucketStart" timestamptz, "ProcessType" smallint,
                "OperatorId" text, "Output" int, "PassAttempts" int, "MaterialFailAttempts" int, "TestFailAttempts" int);
            INSERT INTO operator_hourly_summaries VALUES
              ('2026-11-01 00:00+07',1,'A',8,8,1,0),
              ('2026-11-30 23:00+07',1,'B',8,8,0,0),
              ('2026-11-30 23:00+07',1,'UNASSIGNED',20,20,0,0),
              ('2026-11-10 00:00+07',2,'C',99,99,0,0),
              ('2026-12-01 00:00+07',1,'D',99,99,0,0);
            CREATE TEMP TABLE production_hourly_summaries AS SELECT "BucketStart","ProcessType",
                "Output","PassAttempts","MaterialFailAttempts" AS "FailAttempts","TestFailAttempts" FROM operator_hourly_summaries;
            """);
        var service = new MonthlyRankingService(db, new Clock(), Options.Create(new TimeOptions()));
        var process = ProductionProcesses.ActiveBalance;
        var month = new DateOnly(2026,11,1);
        static void Check(bool ok) { if (!ok) throw new Exception("Ranking assertion failed"); }
        Check(await service.CloseAsync(process,month,null,null,default));
        Check(!await service.CloseAsync(process,month,null,null,default));
        Check(!await service.CloseAsync(process,month.AddMonths(1),null,null,default));
        Check(await service.CloseAsync(ProductionProcesses.AutoInsertMagnetRubber,month,null,null,default));
        var items = JsonSerializer.SerializeToElement(await service.ReadAsync(process,2026,4,false,default)).GetProperty("entries");
        Check(items.GetArrayLength()==2 && items[0].GetProperty("OperatorId").GetString()=="B");
        Check(await service.CloseAsync(process,month,"tester","correction",default));
        Check((await service.AuditAsync(process,month,default)).Count==2);
        var summary = JsonSerializer.SerializeToElement(await service.ReadAsync(process,2026,1,true,default));
        Check(summary.GetArrayLength()==1 && summary[0].GetProperty("months").GetInt32()==1);
        await db.Database.ExecuteSqlRawAsync("UPDATE pg_temp.production_hourly_summaries SET \"Output\"=0");
        Check(!await service.CloseAsync(process,month,"tester","incomplete",default));
        Console.WriteLine("Monthly ranking checks passed");
    }
}
