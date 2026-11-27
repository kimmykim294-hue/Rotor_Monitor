using Microsoft.EntityFrameworkCore.Migrations;

namespace Rotor_Monitor_Api.Data.Migrations;

public partial class NormalizeWorkOrderProjectionReferences
{
    private const string ReferenceProjectionSql = """
        CREATE OR REPLACE FUNCTION public.project_work_order_group(e production_result_events)
        RETURNS void LANGUAGE plpgsql AS $fn$
        DECLARE g text := upper(btrim(coalesce(e."GroupName",'')));
                work_order_number text;
                previous work_order_group_serials%ROWTYPE;
        BEGIN
            IF e."Disposition" <> 1 THEN RETURN; END IF;
            SELECT "WorkOrderNumber" INTO STRICT work_order_number FROM work_orders WHERE "Id"=e."WorkOrderRefId";
            PERFORM pg_advisory_xact_lock(741903, hashtext(work_order_number));
            INSERT INTO work_order_groups ("WorkOrderRefId","ProcessType","GroupName")
            VALUES (e."WorkOrderRefId",e."ProcessType",g)
            ON CONFLICT ("WorkOrderRefId","ProcessType","GroupName") DO NOTHING;

            INSERT INTO work_order_group_machines
                ("WorkOrderRefId","ProcessType","GroupName","MachineRefId","LastEventId","LastEventRefId","PassQty")
            VALUES (e."WorkOrderRefId",e."ProcessType",g,e."MachineRefId",e."Id",e."Id",0)
            ON CONFLICT ("WorkOrderRefId","ProcessType","GroupName","MachineRefId") DO UPDATE
            SET "LastEventId"=EXCLUDED."LastEventId","LastEventRefId"=EXCLUDED."LastEventRefId"
            WHERE work_order_group_machines."LastEventId" < EXCLUDED."LastEventId";

            SELECT * INTO previous FROM work_order_group_serials
            WHERE "WorkOrderRefId"=e."WorkOrderRefId" AND "ProcessType"=e."ProcessType"
              AND "GroupName"=g AND "SerialNumber"=e."SerialNumber" FOR UPDATE;
            IF FOUND AND previous."EventRefId" >= e."Id" THEN RETURN; END IF;

            IF previous."Result"=1 THEN
                UPDATE work_order_group_machines SET "PassQty"="PassQty"-1
                WHERE "WorkOrderRefId"=e."WorkOrderRefId" AND "ProcessType"=e."ProcessType"
                  AND "GroupName"=g AND "MachineRefId"=previous."MachineRefId";
            END IF;
            IF e."Result"=1 THEN
                UPDATE work_order_group_machines SET "PassQty"="PassQty"+1
                WHERE "WorkOrderRefId"=e."WorkOrderRefId" AND "ProcessType"=e."ProcessType"
                  AND "GroupName"=g AND "MachineRefId"=e."MachineRefId";
            END IF;

            INSERT INTO work_order_group_serials
                ("WorkOrderRefId","ProcessType","GroupName","SerialNumber","EventRefId","MachineRefId","Result")
            VALUES (e."WorkOrderRefId",e."ProcessType",g,e."SerialNumber",e."Id",e."MachineRefId",e."Result")
            ON CONFLICT ("WorkOrderRefId","ProcessType","GroupName","SerialNumber") DO UPDATE
            SET "EventRefId"=EXCLUDED."EventRefId","MachineRefId"=EXCLUDED."MachineRefId","Result"=EXCLUDED."Result";
        END $fn$;
        """;

    private const string LegacyProjectionSql = """
        CREATE OR REPLACE FUNCTION public.project_work_order_group(e production_result_events)
         RETURNS void
         LANGUAGE plpgsql
        AS $function$
        DECLARE normalized_work_order text; normalized_machine_id text; g text := upper(btrim(coalesce(e."GroupName", ''))); previous work_order_group_serials%ROWTYPE;
        BEGIN
          SELECT "WorkOrderNumber" INTO STRICT normalized_work_order FROM work_orders WHERE "Id"=e."WorkOrderRefId";
          SELECT "MachineId" INTO STRICT normalized_machine_id FROM machines WHERE "Id"=e."MachineRefId";
          IF e."Disposition" <> 1 THEN RETURN; END IF;
          PERFORM pg_advisory_xact_lock(741903, hashtext(normalized_work_order));
          INSERT INTO work_order_groups ("WorkOrder","ProcessType","GroupName","WorkOrderRefId") VALUES (normalized_work_order,e."ProcessType",g,e."WorkOrderRefId")
            ON CONFLICT ("WorkOrder","ProcessType","GroupName") DO UPDATE SET "WorkOrderRefId"=EXCLUDED."WorkOrderRefId";
          INSERT INTO work_order_group_machines ("WorkOrder","ProcessType","GroupName","MachineId","LastEventId","PassQty","WorkOrderRefId","MachineRefId","LastEventRefId")
            VALUES (normalized_work_order,e."ProcessType",g,normalized_machine_id,e."Id",0,e."WorkOrderRefId",e."MachineRefId",e."Id")
            ON CONFLICT ("WorkOrder","ProcessType","GroupName","MachineId") DO UPDATE SET "LastEventId"=EXCLUDED."LastEventId","WorkOrderRefId"=EXCLUDED."WorkOrderRefId","MachineRefId"=EXCLUDED."MachineRefId","LastEventRefId"=EXCLUDED."LastEventRefId"
            WHERE work_order_group_machines."LastEventId" < EXCLUDED."LastEventId";
          SELECT * INTO previous FROM work_order_group_serials WHERE "WorkOrder"=normalized_work_order AND "ProcessType"=e."ProcessType" AND "GroupName"=g AND "SerialNumber"=e."SerialNumber" FOR UPDATE;
          IF FOUND AND previous."EventId" >= e."Id" THEN RETURN; END IF;
          IF previous."Result"=1 THEN UPDATE work_order_group_machines SET "PassQty"="PassQty"-1 WHERE "WorkOrder"=normalized_work_order AND "ProcessType"=e."ProcessType" AND "GroupName"=g AND "MachineId"=previous."MachineId"; END IF;
          IF e."Result"=1 THEN UPDATE work_order_group_machines SET "PassQty"="PassQty"+1 WHERE "WorkOrder"=normalized_work_order AND "ProcessType"=e."ProcessType" AND "GroupName"=g AND "MachineId"=normalized_machine_id; END IF;
          INSERT INTO work_order_group_serials ("WorkOrder","ProcessType","GroupName","SerialNumber","EventId","MachineId","Result","WorkOrderRefId","MachineRefId","EventRefId") VALUES (normalized_work_order,e."ProcessType",g,e."SerialNumber",e."Id",normalized_machine_id,e."Result",e."WorkOrderRefId",e."MachineRefId",e."Id")
            ON CONFLICT ("WorkOrder","ProcessType","GroupName","SerialNumber") DO UPDATE SET "EventId"=EXCLUDED."EventId","MachineId"=EXCLUDED."MachineId","Result"=EXCLUDED."Result","WorkOrderRefId"=EXCLUDED."WorkOrderRefId","MachineRefId"=EXCLUDED."MachineRefId","EventRefId"=EXCLUDED."EventRefId";
        END $function$;
        
        CREATE OR REPLACE FUNCTION public.project_work_order_group_refs()
         RETURNS trigger
         LANGUAGE plpgsql
        AS $function$
        DECLARE normalized_work_order text; normalized_machine_id text;
        BEGIN
          SELECT "WorkOrderNumber" INTO STRICT normalized_work_order FROM work_orders WHERE "Id"=NEW."WorkOrderRefId";
          SELECT "MachineId" INTO STRICT normalized_machine_id FROM machines WHERE "Id"=NEW."MachineRefId";
            UPDATE work_order_groups SET "WorkOrderRefId"=NEW."WorkOrderRefId"
            WHERE "WorkOrder"=normalized_work_order AND "ProcessType"=NEW."ProcessType" AND "GroupName"=upper(btrim(coalesce(NEW."GroupName",'')));
            UPDATE work_order_group_machines SET "WorkOrderRefId"=NEW."WorkOrderRefId", "MachineRefId"=NEW."MachineRefId",
                "LastEventRefId"=NEW."Id"
            WHERE "WorkOrder"=normalized_work_order AND "ProcessType"=NEW."ProcessType"
              AND "GroupName"=upper(btrim(coalesce(NEW."GroupName",''))) AND "MachineId"=normalized_machine_id;
            UPDATE work_order_group_serials SET "WorkOrderRefId"=NEW."WorkOrderRefId", "MachineRefId"=NEW."MachineRefId", "EventRefId"=NEW."Id"
            WHERE "WorkOrder"=normalized_work_order AND "ProcessType"=NEW."ProcessType"
              AND "GroupName"=upper(btrim(coalesce(NEW."GroupName",''))) AND "SerialNumber"=NEW."SerialNumber";
            RETURN NEW;
        END $function$;
        """;

    private static void ValidateLegacyReferences(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            DECLARE t text; invalid boolean;
            BEGIN
                FOREACH t IN ARRAY ARRAY['work_order_groups','work_order_group_machines','work_order_group_serials',
                    'work_order_process_summaries','work_order_production_scopes']
                LOOP
                    EXECUTE format('SELECT EXISTS (SELECT 1 FROM %I p LEFT JOIN work_orders w ON w."Id"=p."WorkOrderRefId" WHERE w."WorkOrderNumber" IS DISTINCT FROM p."WorkOrder")',t) INTO invalid;
                    IF invalid THEN RAISE EXCEPTION 'WO reference mismatch in %',t; END IF;
                END LOOP;
                FOREACH t IN ARRAY ARRAY['work_order_group_machines','work_order_group_serials','work_order_production_scopes']
                LOOP
                    EXECUTE format('SELECT EXISTS (SELECT 1 FROM %I p LEFT JOIN machines m ON m."Id"=p."MachineRefId" WHERE m."MachineId" IS DISTINCT FROM p."MachineId")',t) INTO invalid;
                    IF invalid THEN RAISE EXCEPTION 'Machine reference mismatch in %',t; END IF;
                END LOOP;
                IF EXISTS (SELECT 1 FROM work_order_group_serials WHERE "EventId" IS DISTINCT FROM "EventRefId") THEN
                    RAISE EXCEPTION 'Group serial event sequence differs from its reference.';
                END IF;
            END $$;
            DROP TRIGGER IF EXISTS project_group_refs_after_insert ON production_result_events;
            DROP FUNCTION IF EXISTS project_work_order_group_refs();
            ALTER TABLE work_order_group_serials DROP CONSTRAINT work_order_group_serials_pkey;
            ALTER TABLE work_order_group_serials DROP COLUMN "WorkOrder", DROP COLUMN "MachineId", DROP COLUMN "EventId";
            ALTER TABLE work_order_group_serials ADD CONSTRAINT work_order_group_serials_pkey
                PRIMARY KEY ("WorkOrderRefId","ProcessType","GroupName","SerialNumber");
            """);
    }

    private static void RestoreLegacyReferences(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            DECLARE t text;
            BEGIN
                FOREACH t IN ARRAY ARRAY['work_order_groups','work_order_group_machines',
                    'work_order_process_summaries','work_order_production_scopes']
                LOOP
                    EXECUTE format('UPDATE %I p SET "WorkOrder"=w."WorkOrderNumber" FROM work_orders w WHERE w."Id"=p."WorkOrderRefId"',t);
                END LOOP;
                FOREACH t IN ARRAY ARRAY['work_order_group_machines','work_order_production_scopes']
                LOOP
                    EXECUTE format('UPDATE %I p SET "MachineId"=m."MachineId" FROM machines m WHERE m."Id"=p."MachineRefId"',t);
                END LOOP;
            END $$;
            ALTER TABLE work_order_group_serials DROP CONSTRAINT work_order_group_serials_pkey;
            ALTER TABLE work_order_group_serials ADD COLUMN "WorkOrder" text,
                ADD COLUMN "MachineId" text, ADD COLUMN "EventId" bigint;
            UPDATE work_order_group_serials s SET "WorkOrder"=w."WorkOrderNumber",
                "MachineId"=m."MachineId", "EventId"=s."EventRefId"
            FROM work_orders w, machines m WHERE w."Id"=s."WorkOrderRefId" AND m."Id"=s."MachineRefId";
            ALTER TABLE work_order_group_serials ALTER COLUMN "WorkOrder" SET NOT NULL,
                ALTER COLUMN "MachineId" SET NOT NULL, ALTER COLUMN "EventId" SET NOT NULL;
            ALTER TABLE work_order_group_serials ADD CONSTRAINT work_order_group_serials_pkey
                PRIMARY KEY ("WorkOrder","ProcessType","GroupName","SerialNumber");
            """);
    }
}

