namespace RotorMonitor.Api.Data;

internal static class WorkOrderGroupProjectionSql
{
    internal const string Create = """
        LOCK TABLE production_result_events IN SHARE ROW EXCLUSIVE MODE;
        CREATE TABLE work_order_group_serials (
          "WorkOrder" text NOT NULL, "ProcessType" text NOT NULL, "GroupName" text NOT NULL,
          "SerialNumber" text NOT NULL, "EventId" bigint NOT NULL, "MachineId" text NOT NULL, "Result" text NOT NULL,
          PRIMARY KEY ("WorkOrder", "ProcessType", "GroupName", "SerialNumber")
        );
        CREATE TABLE work_order_group_backfill (
          "Id" integer PRIMARY KEY, "LastId" bigint NOT NULL, "TargetId" bigint NOT NULL
        );
        INSERT INTO work_order_group_backfill VALUES (1, 0, COALESCE((SELECT max("Id") FROM production_result_events), 0));

        CREATE FUNCTION project_work_order_group(e production_result_events) RETURNS void LANGUAGE plpgsql AS $$
        DECLARE
          g text := upper(btrim(coalesce(e."GroupName", '')));
          previous work_order_group_serials%ROWTYPE;
        BEGIN
          IF e."Disposition" <> 'PRODUCTION' THEN RETURN; END IF;
          PERFORM pg_advisory_xact_lock(741903, hashtext(e."WorkOrder"));
          INSERT INTO work_order_groups ("WorkOrder", "ProcessType", "GroupName")
            VALUES (e."WorkOrder", e."ProcessType", g) ON CONFLICT DO NOTHING;
          INSERT INTO work_order_group_machines
            ("WorkOrder", "ProcessType", "GroupName", "MachineId", "MachineName", "LastEventId", "PassQty")
            VALUES (e."WorkOrder", e."ProcessType", g, e."MachineId", e."MachineName", e."Id", 0)
            ON CONFLICT ("WorkOrder", "ProcessType", "GroupName", "MachineId") DO UPDATE
              SET "MachineName" = EXCLUDED."MachineName", "LastEventId" = EXCLUDED."LastEventId"
              WHERE work_order_group_machines."LastEventId" < EXCLUDED."LastEventId";
          SELECT * INTO previous FROM work_order_group_serials
            WHERE "WorkOrder" = e."WorkOrder" AND "ProcessType" = e."ProcessType"
              AND "GroupName" = g AND "SerialNumber" = e."SerialNumber" FOR UPDATE;
          IF FOUND AND previous."EventId" >= e."Id" THEN RETURN; END IF;
          IF previous."Result" = 'PASS' THEN
            UPDATE work_order_group_machines SET "PassQty" = "PassQty" - 1
              WHERE "WorkOrder" = e."WorkOrder" AND "ProcessType" = e."ProcessType"
                AND "GroupName" = g AND "MachineId" = previous."MachineId";
          END IF;
          IF e."Result" = 'PASS' THEN
            UPDATE work_order_group_machines SET "PassQty" = "PassQty" + 1
              WHERE "WorkOrder" = e."WorkOrder" AND "ProcessType" = e."ProcessType"
                AND "GroupName" = g AND "MachineId" = e."MachineId";
          END IF;
          INSERT INTO work_order_group_serials VALUES
            (e."WorkOrder", e."ProcessType", g, e."SerialNumber", e."Id", e."MachineId", e."Result")
            ON CONFLICT ("WorkOrder", "ProcessType", "GroupName", "SerialNumber") DO UPDATE SET
              "EventId" = EXCLUDED."EventId", "MachineId" = EXCLUDED."MachineId", "Result" = EXCLUDED."Result";
        END $$;
        CREATE FUNCTION trigger_work_order_group() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN PERFORM project_work_order_group(NEW); RETURN NEW; END $$;
        CREATE TRIGGER project_group_after_insert AFTER INSERT ON production_result_events
          FOR EACH ROW EXECUTE FUNCTION trigger_work_order_group();
        """;

    internal const string Drop = """
        DROP TRIGGER project_group_after_insert ON production_result_events;
        DROP FUNCTION trigger_work_order_group();
        DROP FUNCTION project_work_order_group(production_result_events);
        DROP TABLE work_order_group_serials;
        DROP TABLE work_order_group_backfill;
        """;
}
