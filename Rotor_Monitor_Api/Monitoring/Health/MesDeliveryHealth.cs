using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Monitoring.Services;

public static class MesDeliveryHealth
{
    public sealed record Counts(long WaitingYield, long Unverified, long LineLocked, long NotOpen, long Paused, long WaitingUnlock,
        long Incoming, long Sent, DateTimeOffset? OldestDue);

    public static Task<Counts> ReadAsync(RotorMonitorDbContext db, DateTimeOffset now, CancellationToken token)
    {
        var start = now.AddMinutes(-5);
        var hour = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero);
        return db.Database.SqlQuery<Counts>($"""
            SELECT
              (SELECT count(*) FROM mes_delivery WHERE state=4) AS "WaitingYield",
              (SELECT count(*) FROM mes_delivery d WHERE d.state=11
                 AND NOT EXISTS (SELECT FROM mes_failure_visibility h
                     WHERE h.result_id=d.result_id AND h.restored_at IS NULL)) AS "Unverified",
              (SELECT count(DISTINCT wo) FROM active_mes_holds WHERE hold_state='LINE_LOCKED') AS "LineLocked",
              (SELECT count(DISTINCT wo) FROM active_mes_holds WHERE hold_state='WO_NOT_OPEN') AS "NotOpen",
              (SELECT count(DISTINCT wo) FROM active_mes_holds WHERE hold_state='WO_PAUSED') AS "Paused",
              (SELECT count(DISTINCT wo) FROM active_mes_holds WHERE hold_state='WAITING_MES_UNLOCK') AS "WaitingUnlock",
              (SELECT count(*) FROM mes_delivery WHERE state<>12 AND received_at>={start} AND received_at<={now}) AS "Incoming",
              (SELECT count(*) FROM mes_delivery WHERE state=8 AND updated_at>={start} AND updated_at<={now}) AS "Sent",
              (SELECT min(mes_next_hour(received_at)) FROM mes_delivery d
                 WHERE state IN (1,2,3,4,7) AND received_at<{hour}
                   AND (next_retry_at IS NULL OR next_retry_at<={now})
                   AND NOT EXISTS (SELECT FROM mes_delivery_locks l
                     WHERE l.wo=d.wo AND l.process=d.process AND l.next_retry_at>{now})) AS "OldestDue"
            """).SingleAsync(token);
    }

    public static double? DiskUsed(string directory)
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(directory)!);
            return drive.IsReady && drive.TotalSize > 0
                ? Math.Round(100d * (drive.TotalSize - drive.AvailableFreeSpace) / drive.TotalSize, 1) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { return null; }
    }
}
