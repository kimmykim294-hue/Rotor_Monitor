using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

static class Fixture
{
    public static async Task SeedHistoryAsync(string connection)
    {
        await using var sql=new NpgsqlConnection(connection);await sql.OpenAsync();
        await using var command=new NpgsqlCommand("""
            CREATE TABLE IF NOT EXISTS load_history_fixture_ready (id int PRIMARY KEY);
            DO $history$ BEGIN
              IF EXISTS(SELECT 1 FROM load_history_fixture_ready) THEN RETURN; END IF;
              INSERT INTO work_orders ("Id","WorkOrderNumber","Model","TargetQty","Status","CompletedAt","PurgeAfter","CreatedAt","UpdatedAt")
              SELECT 100000+h,'HISTORY-'||h,'LOAD_MODEL',3500,3,now()-(100+h%300)*interval '1 day',
                now()-(10+h%300)*interval '1 day',now(),now() FROM generate_series(1,7500) h;
              INSERT INTO work_order_process_summaries ("WorkOrderRefId","ProcessType","OperationCode",
                "CurrentPassQty","CurrentFailQty","CurrentTestFailQty","PassAttemptQty","FailAttemptQty","TestFailAttemptQty",
                "Status","CompletedAt","PurgeAfter","DetailRetentionStartedAt","DetailRetentionCompletedAt","FirstResultAt","LastResultAt","UpdatedAt")
              SELECT w."Id",p,CASE p WHEN 1 THEN 'ACTIVE_BALANCE' ELSE 'AUTO_INSERT_MAGNET_RUBBER' END,
                2975,350,175,2975,350,175,3,w."CompletedAt",w."PurgeAfter",w."PurgeAfter",w."PurgeAfter",
                w."CompletedAt"-interval '4 hours',w."CompletedAt",now()
              FROM work_orders w CROSS JOIN generate_series(1,2) p WHERE w."Id" BETWEEN 100001 AND 107500;
              INSERT INTO work_order_groups ("WorkOrderRefId","ProcessType","GroupName","MesPassQty","MesSyncedAt")
              SELECT "WorkOrderRefId","ProcessType",CASE "ProcessType" WHEN 1 THEN 'BALANCING' ELSE 'MAGNET_ASSY' END,2975,"CompletedAt"
              FROM work_order_process_summaries WHERE "WorkOrderRefId" BETWEEN 100001 AND 107500;
              CREATE TEMP TABLE history_pieces ON COMMIT DROP AS
                SELECT s."WorkOrderRefId",s."ProcessType",s."OperationCode",s."CompletedAt",n,
                  ((s."ProcessType"-1)*50+(s."WorkOrderRefId"*4+n)%50+1) AS machine,
                  CASE WHEN n<3 THEN 744 ELSE 743 END AS pass,
                  CASE WHEN n<2 THEN 87 ELSE 88 END AS fail,
                  CASE WHEN n=2 THEN 43 ELSE 44 END AS ng,
                  CASE s."ProcessType" WHEN 1 THEN 'BALANCING' ELSE 'MAGNET_ASSY' END AS grp
                FROM work_order_process_summaries s CROSS JOIN generate_series(0,3) n
                WHERE s."WorkOrderRefId" BETWEEN 100001 AND 107500;
              INSERT INTO work_order_group_machines ("WorkOrderRefId","ProcessType","GroupName","MachineRefId","LastEventId","PassQty")
              SELECT "WorkOrderRefId","ProcessType",grp,machine,0,pass FROM history_pieces;
              INSERT INTO production_daily_summaries ("ProductionDate","MachineRefId","WorkOrderRefId","ProcessType","OperationCode",
                "PassAttempts","FailAttempts","TestFailAttempts","Output","CycleTimeTotalSeconds","CycleTimeSamples","RpmTotal","RpmSamples","UpdatedAt")
              SELECT ("CompletedAt" AT TIME ZONE 'Asia/Bangkok')::date,machine,"WorkOrderRefId","ProcessType","OperationCode",
                pass,fail,ng,pass,10500,875,CASE "ProcessType" WHEN 1 THEN 1312500 ELSE 0 END,
                CASE "ProcessType" WHEN 1 THEN 875 ELSE 0 END,now() FROM history_pieces;
              INSERT INTO work_order_production_scopes ("WorkOrderRefId","GroupName","StationName","LineName","MachineRefId","FirstResultAt","LastResultAt","ResultCount","UpdatedAt")
              SELECT "WorkOrderRefId",grp,'ST-'||machine,'LOAD_LINE',machine,"CompletedAt"-interval '4 hours',"CompletedAt",875,now() FROM history_pieces;
              INSERT INTO machine_production_runs ("MachineRefId","WorkOrderRefId","ProcessType","StartedAt","EndedAt","LastResultAt","PassAttempts","FailAttempts","TestFailAttempts")
              SELECT machine,"WorkOrderRefId","ProcessType","CompletedAt"-interval '4 hours',"CompletedAt","CompletedAt",pass,fail,ng FROM history_pieces;
              INSERT INTO machine_production_run_operators ("MachineProductionRunId","OperatorId","FirstSeenAt","LastSeenAt","ResultCount")
              SELECT "Id",'8660001',"StartedAt","LastResultAt",875 FROM machine_production_runs WHERE "WorkOrderRefId" BETWEEN 100001 AND 107500;
              INSERT INTO machine_activity_events ("MachineRefId","ProcessType","EventType","OccurredAt","WorkOrderRefId","OperatorId","CreatedAt")
              SELECT machine,"ProcessType",1,"CompletedAt"-interval '4 hours',"WorkOrderRefId",'8660001',"CompletedAt" FROM history_pieces;
              INSERT INTO load_history_fixture_ready VALUES(1);
            END $history$;
            """,sql){CommandTimeout=300};
        await command.ExecuteNonQueryAsync();
        Console.WriteLine("Historical fixture ready: 7,500 archived WOs, 60,000 daily rows plus groups, scopes, runs, operators and activities; includes one-year-expired and retained history.");
    }

    public static async Task RearmAsync(string connection)
    {
        var target=new NpgsqlConnectionStringBuilder(connection);
        if(target.Host!="127.0.0.1" || target.Port!=55441 || !target.Database!.StartsWith("rotor_retention_load_"))
            throw new InvalidOperationException("Refusing fixture mutation outside the isolated cluster.");
        await using var sql=new NpgsqlConnection(connection);await sql.OpenAsync();
        // Move a second independent, still-unarchived synthetic cohort past the
        // cutoff. This provides actual deletion work for the shared-WO comparison.
        await using var command=new NpgsqlCommand("""
            BEGIN;
            CREATE TEMP TABLE load_rearm AS
              SELECT "Id",now()-interval '100 days'-"CompletedAt" AS delta
              FROM work_orders WHERE "Id" BETWEEN 21 AND 40 AND "Status"=2;
            UPDATE production_result_events e SET "ResultAt"=e."ResultAt"+t.delta,"ReceivedAt"=e."ReceivedAt"+t.delta
              FROM load_rearm t WHERE e."WorkOrderRefId"=t."Id";
            UPDATE work_order_production_scopes s SET "FirstResultAt"=s."FirstResultAt"+t.delta,"LastResultAt"=s."LastResultAt"+t.delta
              FROM load_rearm t WHERE s."WorkOrderRefId"=t."Id";
            UPDATE work_order_process_summaries s SET "FirstResultAt"=s."FirstResultAt"+t.delta,"LastResultAt"=s."LastResultAt"+t.delta,
              "CompletedAt"=s."CompletedAt"+t.delta,"PurgeAfter"=s."PurgeAfter"+t.delta
              FROM load_rearm t WHERE s."WorkOrderRefId"=t."Id" AND s."Status"=2;
            UPDATE work_orders w SET "CompletedAt"=w."CompletedAt"+t.delta,"PurgeAfter"=w."PurgeAfter"+t.delta
              FROM load_rearm t WHERE w."Id"=t."Id";
            DELETE FROM production_hourly_summaries WHERE "WorkOrderRefId" IN (SELECT "Id" FROM load_rearm);
            INSERT INTO production_hourly_summaries ("BucketStart","MachineRefId","WorkOrderRefId","ProcessType","OperationCode",
              "PassAttempts","FailAttempts","TestFailAttempts","Output","CycleTimeTotalSeconds","CycleTimeSamples","RpmTotal","RpmSamples","UpdatedAt")
            SELECT date_trunc('hour',"ResultAt"),"MachineRefId","WorkOrderRefId","ProcessType","OperationCode",
              count(*) FILTER(WHERE "Result"=1),count(*) FILTER(WHERE "Result"=2),count(*) FILTER(WHERE "Result"=3),
              count(*) FILTER(WHERE "Result"=1),count(*)*12,count(*),CASE "ProcessType" WHEN 1 THEN count(*)*1500 ELSE 0 END,
              CASE "ProcessType" WHEN 1 THEN count(*) ELSE 0 END,now()
            FROM production_result_events WHERE "WorkOrderRefId" IN (SELECT "Id" FROM load_rearm) GROUP BY 1,2,3,4,5;
            COMMIT;
            """,sql){CommandTimeout=300};
        await command.ExecuteNonQueryAsync();
        Console.WriteLine("Rearmed synthetic WO 21–40; shared scenario uses 100 machines on 13 WOs, including both processes.");
    }

    public static async Task SeedAsync(string connection,int rows,Func<RotorMonitorDbContext> factory)
    {
        await using var sql=new NpgsqlConnection(connection);await sql.OpenAsync();
        async Task Run(string text){await using var cmd=new NpgsqlCommand(text,sql){CommandTimeout=600};await cmd.ExecuteNonQueryAsync();}
        async Task<long> Scalar(string text){await using var cmd=new NpgsqlCommand(text,sql){CommandTimeout=600};return Convert.ToInt64(await cmd.ExecuteScalarAsync());}
        await Run("CREATE TABLE IF NOT EXISTS load_fixture_state (id int PRIMARY KEY,ready bool NOT NULL); INSERT INTO load_fixture_state VALUES (1,false) ON CONFLICT DO NOTHING");
        if(await Scalar("SELECT CASE WHEN ready THEN 1 ELSE 0 END FROM load_fixture_state WHERE id=1")==1){Console.WriteLine("Fixture already prepared.");return;}
        var now=DateTimeOffset.UtcNow;var watch=Stopwatch.StartNew();
        await using(var db=factory())
        {
            if(!await db.Machines.AnyAsync())
            {
                db.Machines.AddRange(Enumerable.Range(1,100).Select(m=>new Machine{Id=m,MachineId=$"02B100{m:X6}",
                    MacAddress=$"02B100{m:X6}",MachineName=$"MC-{m}",ProcessType=m<=50?ProductionProcesses.ActiveBalance:ProductionProcesses.AutoInsertMagnetRubber,
                    IsActive=true,CreatedAt=now,UpdatedAt=now,FirstSeenAt=now,LastSeenAt=now}));
                for(var w=1;w<=(rows+6999)/7000;w++)db.WorkOrders.Add(new(){Id=w,WorkOrderNumber="LOAD-"+w,Model="LOAD_MODEL",TargetQty=3500,
                    Status="COMPLETED",CompletedAt=now.AddDays(w<=20?-100:-(1+w%89)),PurgeAfter=now.AddDays(w<=20?-10:89-w%89),CreatedAt=now,UpdatedAt=now});
                foreach(var m in Enumerable.Range(1,100))db.WorkOrders.Add(new(){Id=1000000+m,WorkOrderNumber="LIVE-"+m,Model="LOAD_MODEL",TargetQty=10000000,CreatedAt=now,UpdatedAt=now});
                await db.SaveChangesAsync();
            }
        }
        // Offline bulk preparation only; retain every PK. Restore the exact original
        // secondary indexes and all triggers before running any application workload.
        await Run("""
            CREATE TABLE IF NOT EXISTS load_fixture_indexes AS
              SELECT c.relname AS name,pg_get_indexdef(i.indexrelid) AS definition
              FROM pg_index i JOIN pg_class c ON c.oid=i.indexrelid JOIN pg_class t ON t.oid=i.indrelid
              WHERE t.relname IN ('production_result_events','serial_latest_results','work_order_group_serials','balance_result_details')
                AND NOT i.indisprimary AND NOT EXISTS(SELECT 1 FROM pg_constraint k WHERE k.conindid=i.indexrelid AND k.contype IN ('p','u'));
            """);
        var definitions=new List<(string name,string sql)>();
        await using(var cmd=new NpgsqlCommand("SELECT name,definition FROM load_fixture_indexes",sql))
        await using(var reader=await cmd.ExecuteReaderAsync())while(await reader.ReadAsync())definitions.Add((reader.GetString(0),reader.GetString(1)));
        foreach(var index in definitions)await Run("DROP INDEX IF EXISTS \""+index.name.Replace("\"","\"\"")+"\"");
        await Run("SET session_replication_role=replica");
        try
        {
            var start=await Scalar("SELECT coalesce(max(\"Id\"),0) FROM production_result_events");
            for(var offset=start;offset<rows;offset+=250000)
            {
                var end=Math.Min(rows,offset+250000);
                await Run($$"""
                    INSERT INTO production_result_events
                      ("Id","EventId","SchemaVersion","ProcessType","OperationCode","ResultAt","ReceivedAt","MachineRefId",
                       "GroupName","LineName","StationName","OperatorId","WorkOrderRefId","SerialNumber","AttemptNo","Result",
                       "Disposition","CycleTimeSeconds","PartNo","PartName","JigIdsJson","SourceLogId","Shift")
                    SELECT g,md5('LOAD-EVENT-'||g)::uuid,1,p,
                      CASE p WHEN 1 THEN 'ACTIVE_BALANCE' ELSE 'AUTO_INSERT_MAGNET_RUBBER' END,
                      w."CompletedAt"-interval '4 hours'+(g%3500)*interval '1 second',
                      w."CompletedAt"-interval '4 hours'+(g%3500)*interval '1 second',m,
                      CASE p WHEN 1 THEN 'BALANCING' ELSE 'MAGNET_ASSY' END,'LOAD_LINE','ST-'||m,'8660001',wo,
                      'LOAD-SN-'||wo||'-'||(g%3500),1,CASE WHEN g%20=0 THEN 3 WHEN g%20<3 THEN 2 ELSE 1 END,
                      1,12,'PART-LOAD','Synthetic production part','[]'::jsonb,'SEED-'||g,1
                    FROM (SELECT g,((g-1)/3500%2+1)::smallint AS p,((g-1)/7000+1) AS wo,
                      (((g-1)/3500%2)*50+(((g-1)/7000*4+g%4)%50)+1) AS m
                      FROM generate_series({{offset+1}}::bigint,{{end}}::bigint) g) s
                    JOIN work_orders w ON w."Id"=s.wo;
                    """);
                Console.WriteLine($"SEED raw {end:N0}/{rows:N0}, elapsed {watch.Elapsed.TotalSeconds:F1}s");
            }
            foreach(var step in new[]{
                ("measurements", """
                  INSERT INTO balance_result_details ("ProductionResultEventId","RPM_Ref","P1_mass","P1_Phase","P2_mass","P2_Phase")
                  SELECT "Id",1500,0.12,180,0.15,90 FROM production_result_events WHERE "ProcessType"=1 ON CONFLICT DO NOTHING
                  """),
                ("serial_latest", """
                  INSERT INTO serial_latest_results ("WorkOrderRefId","SerialNumber","ProcessType","OperationCode","ProductionResultEventId")
                  SELECT "WorkOrderRefId","SerialNumber","ProcessType","OperationCode","Id" FROM production_result_events
                  WHERE NOT EXISTS(SELECT 1 FROM serial_latest_results) 
                  """),
                ("group_serials", """
                  INSERT INTO work_order_group_serials ("WorkOrderRefId","ProcessType","GroupName","SerialNumber","EventRefId","MachineRefId","Result")
                  SELECT "WorkOrderRefId","ProcessType","GroupName","SerialNumber","Id","MachineRefId","Result"
                  FROM production_result_events ON CONFLICT DO NOTHING
                  """),
                ("groups", """
                  INSERT INTO work_order_groups ("WorkOrderRefId","ProcessType","GroupName","MesPassQty","MesSyncedAt")
                  SELECT "WorkOrderRefId","ProcessType","GroupName",count(*) FILTER(WHERE "Result"=1),max("ResultAt")
                  FROM production_result_events GROUP BY 1,2,3 ON CONFLICT DO NOTHING;
                  INSERT INTO work_order_group_machines ("WorkOrderRefId","ProcessType","GroupName","MachineRefId","LastEventId","LastEventRefId","PassQty")
                  SELECT "WorkOrderRefId","ProcessType","GroupName","MachineRefId",max("Id"),max("Id"),count(*) FILTER(WHERE "Result"=1)
                  FROM production_result_events GROUP BY 1,2,3,4 ON CONFLICT DO NOTHING;
                  """),
                ("hourly", """
                  INSERT INTO production_hourly_summaries ("BucketStart","MachineRefId","WorkOrderRefId","ProcessType","OperationCode",
                    "PassAttempts","FailAttempts","TestFailAttempts","Output","CycleTimeTotalSeconds","CycleTimeSamples","RpmTotal","RpmSamples","UpdatedAt")
                  SELECT date_trunc('hour',"ResultAt"),"MachineRefId","WorkOrderRefId","ProcessType","OperationCode",
                    count(*) FILTER(WHERE "Result"=1),count(*) FILTER(WHERE "Result"=2),count(*) FILTER(WHERE "Result"=3),
                    count(*) FILTER(WHERE "Result"=1),count(*)*12,count(*),CASE "ProcessType" WHEN 1 THEN count(*)*1500 ELSE 0 END,
                    CASE "ProcessType" WHEN 1 THEN count(*) ELSE 0 END,max("ResultAt")
                  FROM production_result_events GROUP BY 1,2,3,4,5 ON CONFLICT DO NOTHING
                  """),
                ("process_summaries", """
                  INSERT INTO work_order_process_summaries ("WorkOrderRefId","ProcessType","OperationCode",
                    "CurrentPassQty","CurrentFailQty","CurrentTestFailQty","PassAttemptQty","FailAttemptQty","TestFailAttemptQty",
                    "Status","CompletedAt","PurgeAfter","FirstResultAt","LastResultAt","UpdatedAt")
                  SELECT e."WorkOrderRefId",e."ProcessType",e."OperationCode",count(*) FILTER(WHERE "Result"=1),count(*) FILTER(WHERE "Result"=2),
                    count(*) FILTER(WHERE "Result"=3),count(*) FILTER(WHERE "Result"=1),count(*) FILTER(WHERE "Result"=2),count(*) FILTER(WHERE "Result"=3),
                    2,max(w."CompletedAt"),max(w."PurgeAfter"),min("ResultAt"),max("ResultAt"),now()
                  FROM production_result_events e JOIN work_orders w ON w."Id"=e."WorkOrderRefId" GROUP BY 1,2,3 ON CONFLICT DO NOTHING
                  """),
                ("production_scopes", """
                  INSERT INTO work_order_production_scopes ("WorkOrderRefId","GroupName","StationName","LineName","MachineRefId","FirstResultAt","LastResultAt","ResultCount","UpdatedAt")
                  SELECT "WorkOrderRefId","GroupName","StationName","LineName","MachineRefId",min("ResultAt"),max("ResultAt"),count(*),now()
                  FROM production_result_events GROUP BY 1,2,3,4,5 ON CONFLICT DO NOTHING;
                  UPDATE work_order_group_backfill SET "LastId"=(SELECT max("Id") FROM production_result_events),"TargetId"=(SELECT max("Id") FROM production_result_events) WHERE "Id"=1;
                  SELECT setval(pg_get_serial_sequence('production_result_events','Id'),1000000000000);
                  SELECT setval(pg_get_serial_sequence('machines','Id'),100);
                  SELECT setval(pg_get_serial_sequence('work_orders','Id'),2000000);
                  """)})
            {Console.WriteLine("SEED "+step.Item1);await Run(step.Item2);}
        }
        finally{await Run("SET session_replication_role=origin");}
        foreach(var index in definitions)
        {
            Console.WriteLine("INDEX "+index.name);
            await Run(index.sql.Replace("CREATE UNIQUE INDEX ","CREATE UNIQUE INDEX IF NOT EXISTS ").Replace("CREATE INDEX ","CREATE INDEX IF NOT EXISTS "));
        }
        await Run("ANALYZE");
        var events=await Scalar("SELECT count(*) FROM production_result_events");
        var latest=await Scalar("SELECT count(*) FROM serial_latest_results");
        var serials=await Scalar("SELECT count(*) FROM work_order_group_serials");
        var invalid=await Scalar("""
            SELECT count(*) FROM production_result_events e LEFT JOIN machines m ON m."Id"=e."MachineRefId"
            LEFT JOIN work_orders w ON w."Id"=e."WorkOrderRefId" WHERE m."Id" IS NULL OR w."Id" IS NULL
            """);
        if(events!=rows || latest!=rows || serials!=rows || invalid!=0)throw new Exception($"Fixture validation failed: {events}/{latest}/{serials}, invalidFK={invalid}");
        await Run("UPDATE load_fixture_state SET ready=true WHERE id=1");
        Console.WriteLine($"SEED COMPLETE: {rows:N0} actual rows in each event/serial table, {watch.Elapsed.TotalSeconds:F1}s; original indexes/triggers restored.");
    }
}
