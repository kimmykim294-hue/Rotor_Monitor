using System;
using Npgsql;
await using var c=new NpgsqlConnection(Environment.GetEnvironmentVariable("ConnectionStrings__RotorMonitor"));
await c.OpenAsync();
await using var tx=await c.BeginTransactionAsync();
await new NpgsqlCommand("SET TRANSACTION READ ONLY",c).ExecuteNonQueryAsync();
await using var r=await new NpgsqlCommand("""
SELECT w."WorkOrderNumber",a."MachineRefId",a."Status",now()-a."LastProductionSentAt",
string_agg(e."Status"::text || '@'||to_char(e."ReceivedAt" AT TIME ZONE 'Asia/Bangkok','HH24:MI:SS'),', ' ORDER BY e."ReceivedAt" DESC)
FROM machine_states a JOIN work_orders w ON w."Id"=a."CurrentWorkOrderRefId"
LEFT JOIN LATERAL (SELECT * FROM machine_status_events ev WHERE ev."MachineRefId"=a."MachineRefId" AND ev."ReceivedAt">now()-interval '10 minutes' ORDER BY ev."ReceivedAt" DESC LIMIT 8) e ON true
WHERE a."LastProductionSentAt">now()-interval '30 minutes'
GROUP BY 1,2,3,4
""",c).ExecuteReaderAsync();
while(await r.ReadAsync()){var v=new object[r.FieldCount];r.GetValues(v);Console.WriteLine(string.Join(" | ",v));}

