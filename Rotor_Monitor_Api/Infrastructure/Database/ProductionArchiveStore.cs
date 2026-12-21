using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Endpoints;
using RotorMonitor.Api.Monitoring.Services;

namespace RotorMonitor.Api.Infrastructure.Services;

// Chunk zero is the manifest. It and all detail chunks become visible in the same
// transaction as ARCHIVED. A missing manifest is valid only for legacy archives.
internal static class ProductionArchiveStore
{
    internal sealed record Header(int Chunks, int Count, JsonElement Yield, JsonElement Gav, JsonElement Ang,
        Dictionary<string,int> Parts, Dictionary<string,int[]> Machines);
    private sealed record Block(int Version, int Size, int Rows, byte[] Hash, byte[] Payload);
    internal sealed record Item(JsonElement Data, double? Cycle, string? Delivery)
    {
        public JsonElement Event => Data[0];
        public string Machine => Data[4].GetString()!;
        public string Result => Event.GetProperty("Result").GetInt32() switch
        { 1 => "PASS", 2 => "FAIL", 3 => "NG", _ => throw new InvalidDataException() };
        public object?[] Export(string wo)
        {
            var e=Event;
            var b=Data[1];
            decimal? Measure(string key) => b.ValueKind==JsonValueKind.Object &&
                b.TryGetProperty(key,out var value) && value.ValueKind==JsonValueKind.Number ? value.GetDecimal() : null;
            var extension=e.GetProperty("extension_no");
            return [
                e.GetProperty("ResultAt").GetDateTimeOffset().ToOffset(TimeSpan.FromHours(7))
                    .ToString("yyyy-MM-dd HH:mm:ss",System.Globalization.CultureInfo.InvariantCulture),
                e.GetProperty("OperatorId").GetString(),e.GetProperty("SerialNumber").GetString(),Part,wo,
                Data[6].GetString(),ProductionShiftValueConverter.FromCode(e.GetProperty("Shift").GetInt16()),
                e.GetProperty("CycleTimeSeconds").Deserialize<decimal?>(),Cycle,Result=="NG"?"TEST FAIL":Result,
                Measure("P1_mass"),Measure("P1_Phase"),Measure("P2_mass"),Measure("P2_Phase"),
                Measure("ST_mass"),Measure("ST_Phase"),Measure("RPM_Ref"),Measure("RPM_Max"),Measure("RPM_Min"),
                Measure("Gav"),Measure("Ang"),extension.ValueKind==JsonValueKind.Number?"OVERPRODUCTION":"NORMAL",
                extension.Deserialize<int?>(),Delivery
            ];
        }
        public string? Part => Event.GetProperty("PartNo").GetString();
    }
    private sealed record Source(long Id, string Body);
    private static readonly JsonSerializerOptions Format = new() { IgnoreReadOnlyProperties = true };
    private static readonly SemaphoreSlim Reads = new(4);
    internal static async Task<T> ReadAsync<T>(RotorMonitorDbContext db,long id,int number,CancellationToken ct)
    {
        await Reads.WaitAsync(ct);
        try
        {
            var block = await db.Database.SqlQuery<Block>($"""
                SELECT format_version::int AS "Version", raw_size AS "Size", row_count AS "Rows",
                    checksum AS "Hash",payload AS "Payload"
                FROM production_archive_chunks WHERE summary_id={id} AND chunk_no={number}
                """).SingleAsync(ct);
            if (block.Version != 1 || block.Size is < 1 or > 67108864)
                throw new InvalidDataException("Unsupported archive block.");
            var bytes = new byte[block.Size];
            if (!BrotliDecoder.TryDecompress(block.Payload,bytes,out var length) || length != bytes.Length ||
                !SHA256.HashData(bytes).AsSpan().SequenceEqual(block.Hash))
                throw new InvalidDataException("Archive integrity check failed.");
            var value = JsonSerializer.Deserialize<T>(bytes,Format);
            if (value is null || value is Item[] rows && rows.Length != block.Rows)
                throw new InvalidDataException("Invalid archive row count.");
            return value;
        }
        finally { Reads.Release(); }
    }

    private static async Task WriteAsync<T>(RotorMonitorDbContext db,long id,int number,T value,int count,CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value,Format);
        if (bytes.Length > 67108864) throw new InvalidDataException("Archive block exceeds 64 MiB.");
        var hash = SHA256.HashData(bytes);
        using var output = new MemoryStream();
        using (var compressor = new BrotliStream(output,CompressionLevel.Optimal,true))
            compressor.Write(bytes);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO production_archive_chunks(summary_id,chunk_no,row_count,raw_size,checksum,payload)
            VALUES ({id},{number},{count},{bytes.Length},{hash},{output.ToArray()})
            """,ct);
        var restored = await ReadAsync<T>(db,id,number,ct);
        if (!bytes.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(restored,Format)))
            throw new InvalidDataException("Archive round trip failed.");
    }

    internal static async Task<long?> FindAsync(RotorMonitorDbContext db,string wo,string process,CancellationToken ct)
    {
        var code = ProductionProcessValueConverter.ToCode(process);
        return await db.Database.SqlQuery<long?>($"""
            SELECT s."Id" AS "Value" FROM work_orders w
            JOIN work_order_process_summaries s ON s."WorkOrderRefId"=w."Id"
            WHERE w."WorkOrderNumber"={wo} AND s."ProcessType"={code} AND s."Status"=3
              AND s.archive_chunks IS NOT NULL
            """).SingleOrDefaultAsync(ct);
    }

    private sealed record Checkpoint(int? Chunks,int Next);

    // The cursor advances in the deletion transaction. Never delete a replacement event
    // or continue a partially verified archive after a crash.
    internal static async Task<long[]?> NextIdsAsync(RotorMonitorDbContext db,WorkOrderProcessSummary summary,
        int limit,CancellationToken ct)
    {
        var cursor=await db.Database.SqlQuery<Checkpoint>($"""
            SELECT archive_chunks AS "Chunks",archive_next AS "Next" FROM work_order_process_summaries
            WHERE "Id"={summary.Id} FOR UPDATE
            """).SingleAsync(ct);
        if (cursor.Chunks is null) return null;
        var header=await ReadAsync<Header>(db,summary.Id,0,ct);
        if (header.Chunks!=cursor.Chunks || cursor.Next>header.Chunks+1)
            throw new InvalidDataException("Missing archive manifest or invalid checkpoint.");
        if (cursor.Next>header.Chunks) return [];
        var rows=await ReadAsync<Item[]>(db,summary.Id,cursor.Next,ct);
        var ids=rows.Select(x=>x.Event.GetProperty("Id").GetInt64()).ToArray();
        var remaining=await db.ProductionResultEvents.AsNoTracking()
            .Where(x=>ids.Contains(x.Id) && x.WorkOrderRefId==summary.WorkOrderRefId &&
                x.ProcessType==summary.ProcessType && x.Disposition=="PRODUCTION")
            .OrderBy(x=>x.Id).Select(x=>x.Id).Take(limit+1).ToArrayAsync(ct);
        if (remaining.Length<=limit)
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE work_order_process_summaries SET archive_next=archive_next+1 WHERE \"Id\"={summary.Id}",ct);
        return remaining.Take(limit).ToArray();
    }

    internal static async Task CaptureAsync(RotorMonitorDbContext db, WorkOrderProcessSummary summary,
        string wo, int chunkSize, CancellationToken ct)
    {
        var code = ProductionProcessValueConverter.ToCode(summary.ProcessType);
        var projections = await WorkOrderEndpoints.CaptureYieldAsync(db,wo,summary.ProcessType,ct);
        var parts = new Dictionary<string,int>();
        var machines = new Dictionary<string,List<int>>();
        int number=0, count=0, pass=0, fail=0, ng=0, latest=0;
        long cursor=0;
        var at=DateTimeOffset.MinValue;
        while (true)
        {
            var rows = await db.Database.SqlQuery<Source>($"""
                SELECT e."Id",json_build_array(e,b,s,g,m."MachineId",m."MachineName",w."Model")::text AS "Body"
                FROM (SELECT * FROM production_result_events
                      WHERE "WorkOrderRefId"={summary.WorkOrderRefId} AND "ProcessType"={code} AND "Disposition"=1
                        AND ("ResultAt","Id")>({at},{cursor})
                      ORDER BY "ResultAt","Id" LIMIT {chunkSize}) e
                JOIN machines m ON m."Id"=e."MachineRefId"
                JOIN work_orders w ON w."Id"=e."WorkOrderRefId"
                LEFT JOIN balance_result_details b ON b."ProductionResultEventId"=e."Id"
                LEFT JOIN serial_latest_results s ON s."ProductionResultEventId"=e."Id"
                LEFT JOIN work_order_group_serials g ON g."EventRefId"=e."Id"
                ORDER BY e."ResultAt",e."Id"
                """).ToListAsync(ct);
            if (rows.Count==0) break;
            number++;
            var ids=rows.Select(x=>x.Id).ToArray();
            var cycles=(await OperatorCycleTimes.ReadResultsAsync(db,ids,ct)).ToDictionary(x=>x.Id!.Value,x=>x.ActiveSeconds);
            var delivery=await ResultQueryService.ReadDeliveryStatusesAsync(db,ids,ct);
            var items=rows.Select(x=>new Item(JsonSerializer.Deserialize<JsonElement>(x.Body),
                cycles.GetValueOrDefault(x.Id),delivery.GetValueOrDefault(x.Id)?.State)).ToArray();
            foreach (var item in items)
            {
                var part=item.Part?.Trim() ?? "";
                parts[part]=parts.GetValueOrDefault(part)+1;
                if (!machines.TryGetValue(item.Machine,out var indexes)) machines[item.Machine]=indexes=[];
                if (indexes.Count==0 || indexes[^1]!=number) indexes.Add(number);
                if (item.Data[2].ValueKind != JsonValueKind.Null) latest++;
                switch (item.Event.GetProperty("Result").GetInt32())
                {
                    case 1: pass++; break;
                    case 2: fail++; break;
                    case 3: ng++; break;
                    default: throw new InvalidDataException("Unknown production result.");
                }
            }
            foreach (var item in items) _ = item.Export(wo); // Fail closed on incompatible source columns.
            await WriteAsync(db,summary.Id,number,items,items.Length,ct);
            count+=items.Length;
            cursor=ids[^1];
            at=items[^1].Event.GetProperty("ResultAt").GetDateTimeOffset().ToUniversalTime();
            if (rows.Count<chunkSize) break;
        }
        if (pass!=summary.PassAttemptQty || fail!=summary.FailAttemptQty || ng!=summary.TestFailAttemptQty ||
            latest!=summary.CurrentPassQty+summary.CurrentFailQty+summary.CurrentTestFailQty)
            throw new InvalidDataException("Archive disagrees with production totals.");
        var header=new Header(number,count,projections.Yield,projections.Gav,projections.Ang,parts,
            machines.ToDictionary(x=>x.Key,x=>x.Value.ToArray()));
        await WriteAsync(db,summary.Id,0,header,0,ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE work_order_process_summaries SET archive_chunks={number} WHERE \"Id\"={summary.Id}",ct);
    }
}
