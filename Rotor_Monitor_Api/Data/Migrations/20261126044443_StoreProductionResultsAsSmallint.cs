using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class StoreProductionResultsAsSmallint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM production_result_events WHERE "Result" NOT IN ('PASS','FAIL','NG'))
                       OR EXISTS (SELECT 1 FROM serial_latest_results WHERE "Result" NOT IN ('PASS','FAIL','NG'))
                       OR EXISTS (SELECT 1 FROM work_order_group_serials WHERE "Result" NOT IN ('PASS','FAIL','NG')) THEN
                        RAISE EXCEPTION 'Production-result smallint migration rejected unknown values';
                    END IF;
                END $$;
                DROP TRIGGER project_group_after_insert ON production_result_events;
                DROP FUNCTION trigger_work_order_group();
                DROP FUNCTION project_work_order_group(production_result_events);
                ALTER TABLE production_result_events ALTER COLUMN "Result" TYPE smallint USING
                    CASE "Result" WHEN 'PASS' THEN 1 WHEN 'FAIL' THEN 2 WHEN 'NG' THEN 3 END;
                ALTER TABLE serial_latest_results ALTER COLUMN "Result" TYPE smallint USING
                    CASE "Result" WHEN 'PASS' THEN 1 WHEN 'FAIL' THEN 2 WHEN 'NG' THEN 3 END;
                ALTER TABLE work_order_group_serials ALTER COLUMN "Result" TYPE smallint USING
                    CASE "Result" WHEN 'PASS' THEN 1 WHEN 'FAIL' THEN 2 WHEN 'NG' THEN 3 END;
                ALTER TABLE production_result_events ADD CONSTRAINT ck_production_result_events_result CHECK ("Result" BETWEEN 1 AND 3);
                ALTER TABLE serial_latest_results ADD CONSTRAINT ck_serial_latest_results_result CHECK ("Result" BETWEEN 1 AND 3);
                ALTER TABLE work_order_group_serials ADD CONSTRAINT ck_work_order_group_serials_result CHECK ("Result" BETWEEN 1 AND 3);
                """);
            CreateProjectionFunction(migrationBuilder, passLiteral: "1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER project_group_after_insert ON production_result_events;
                DROP FUNCTION trigger_work_order_group();
                DROP FUNCTION project_work_order_group(production_result_events);
                ALTER TABLE production_result_events DROP CONSTRAINT ck_production_result_events_result;
                ALTER TABLE serial_latest_results DROP CONSTRAINT ck_serial_latest_results_result;
                ALTER TABLE work_order_group_serials DROP CONSTRAINT ck_work_order_group_serials_result;
                ALTER TABLE production_result_events ALTER COLUMN "Result" TYPE text USING
                    CASE "Result" WHEN 1 THEN 'PASS' WHEN 2 THEN 'FAIL' WHEN 3 THEN 'NG' END;
                ALTER TABLE serial_latest_results ALTER COLUMN "Result" TYPE text USING
                    CASE "Result" WHEN 1 THEN 'PASS' WHEN 2 THEN 'FAIL' WHEN 3 THEN 'NG' END;
                ALTER TABLE work_order_group_serials ALTER COLUMN "Result" TYPE text USING
                    CASE "Result" WHEN 1 THEN 'PASS' WHEN 2 THEN 'FAIL' WHEN 3 THEN 'NG' END;
                """);
            CreateProjectionFunction(migrationBuilder, passLiteral: "'PASS'");
        }

        private static void CreateProjectionFunction(MigrationBuilder migrationBuilder, string passLiteral) =>
            migrationBuilder.Sql($$"""
                CREATE FUNCTION project_work_order_group(e production_result_events) RETURNS void LANGUAGE plpgsql AS $fn$
                DECLARE g text := upper(btrim(coalesce(e."GroupName", ''))); previous work_order_group_serials%ROWTYPE;
                BEGIN
                  IF e."Disposition" <> 'PRODUCTION' THEN RETURN; END IF;
                  PERFORM pg_advisory_xact_lock(741903, hashtext(e."WorkOrder"));
                  INSERT INTO work_order_groups ("WorkOrder", "ProcessType", "GroupName")
                    VALUES (e."WorkOrder", e."ProcessType", g) ON CONFLICT DO NOTHING;
                  INSERT INTO work_order_group_machines
                    ("WorkOrder", "ProcessType", "GroupName", "MachineId", "MachineName", "LastEventId", "PassQty")
                    VALUES (e."WorkOrder", e."ProcessType", g, e."MachineId", e."MachineName", e."Id", 0)
                    ON CONFLICT ("WorkOrder", "ProcessType", "GroupName", "MachineId") DO UPDATE
                      SET "MachineName"=EXCLUDED."MachineName", "LastEventId"=EXCLUDED."LastEventId"
                      WHERE work_order_group_machines."LastEventId" < EXCLUDED."LastEventId";
                  SELECT * INTO previous FROM work_order_group_serials
                    WHERE "WorkOrder"=e."WorkOrder" AND "ProcessType"=e."ProcessType" AND "GroupName"=g
                      AND "SerialNumber"=e."SerialNumber" FOR UPDATE;
                  IF FOUND AND previous."EventId" >= e."Id" THEN RETURN; END IF;
                  IF previous."Result" = {{passLiteral}} THEN
                    UPDATE work_order_group_machines SET "PassQty"="PassQty"-1
                    WHERE "WorkOrder"=e."WorkOrder" AND "ProcessType"=e."ProcessType" AND "GroupName"=g AND "MachineId"=previous."MachineId";
                  END IF;
                  IF e."Result" = {{passLiteral}} THEN
                    UPDATE work_order_group_machines SET "PassQty"="PassQty"+1
                    WHERE "WorkOrder"=e."WorkOrder" AND "ProcessType"=e."ProcessType" AND "GroupName"=g AND "MachineId"=e."MachineId";
                  END IF;
                  INSERT INTO work_order_group_serials ("WorkOrder","ProcessType","GroupName","SerialNumber","EventId","MachineId","Result")
                    VALUES (e."WorkOrder",e."ProcessType",g,e."SerialNumber",e."Id",e."MachineId",e."Result")
                    ON CONFLICT ("WorkOrder","ProcessType","GroupName","SerialNumber") DO UPDATE SET
                      "EventId"=EXCLUDED."EventId", "MachineId"=EXCLUDED."MachineId", "Result"=EXCLUDED."Result";
                END $fn$;
                CREATE FUNCTION trigger_work_order_group() RETURNS trigger LANGUAGE plpgsql AS $fn$
                BEGIN PERFORM project_work_order_group(NEW); RETURN NEW; END $fn$;
                CREATE TRIGGER project_group_after_insert AFTER INSERT ON production_result_events
                  FOR EACH ROW EXECUTE FUNCTION trigger_work_order_group();
                """);
    }
}
