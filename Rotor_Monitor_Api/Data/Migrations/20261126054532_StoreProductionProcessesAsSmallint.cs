using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class StoreProductionProcessesAsSmallint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(PreflightAndSuspendProjection);
            foreach (var table in ProcessTables)
                migrationBuilder.Sql($$"""ALTER TABLE {{table}} ALTER COLUMN "ProcessType" TYPE smallint USING CASE "ProcessType" WHEN 'ACTIVE_BALANCE' THEN 1 WHEN 'AUTO_INSERT_MAGNET_RUBBER' THEN 2 END; ALTER TABLE {{table}} ADD CONSTRAINT ck_{{table}}_process_type CHECK ("ProcessType" BETWEEN 1 AND 2);""");
            migrationBuilder.Sql("""
                ALTER TABLE machine_process_changes ALTER COLUMN "PreviousProcessType" TYPE smallint USING CASE "PreviousProcessType" WHEN 'ACTIVE_BALANCE' THEN 1 WHEN 'AUTO_INSERT_MAGNET_RUBBER' THEN 2 END;
                ALTER TABLE machine_process_changes ADD CONSTRAINT ck_machine_process_changes_previous_process_type CHECK ("PreviousProcessType" BETWEEN 1 AND 2);
                ALTER TABLE machines ALTER COLUMN "ProcessType" SET DEFAULT 1;
                """);
            ResumeProjection(migrationBuilder);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(SuspendProjection);
            migrationBuilder.Sql("ALTER TABLE machines ALTER COLUMN \"ProcessType\" DROP DEFAULT;");
            foreach (var table in ProcessTables)
                migrationBuilder.Sql($$"""ALTER TABLE {{table}} DROP CONSTRAINT ck_{{table}}_process_type; ALTER TABLE {{table}} ALTER COLUMN "ProcessType" TYPE text USING CASE "ProcessType" WHEN 1 THEN 'ACTIVE_BALANCE' WHEN 2 THEN 'AUTO_INSERT_MAGNET_RUBBER' END;""");
            migrationBuilder.Sql("""
                ALTER TABLE machine_process_changes DROP CONSTRAINT ck_machine_process_changes_previous_process_type;
                ALTER TABLE machine_process_changes ALTER COLUMN "PreviousProcessType" TYPE text USING CASE "PreviousProcessType" WHEN 1 THEN 'ACTIVE_BALANCE' WHEN 2 THEN 'AUTO_INSERT_MAGNET_RUBBER' END;
                ALTER TABLE machines ALTER COLUMN "ProcessType" TYPE varchar(50);
                ALTER TABLE machines ALTER COLUMN "ProcessType" SET DEFAULT 'ACTIVE_BALANCE';
                """);
            ResumeProjection(migrationBuilder);
        }

        private static readonly string[] ProcessTables = ["work_order_process_summaries", "work_order_groups", "work_order_group_machines", "work_order_group_serials", "serial_latest_results", "production_result_events", "production_issues", "production_hourly_summaries", "production_daily_summaries", "machines", "machine_status_events", "machine_status_spans", "machine_production_runs", "machine_process_states", "machine_process_changes", "machine_activity_events"];

        private const string SuspendProjection = """
            CREATE TEMP TABLE saved_process_functions ("Name" text PRIMARY KEY, "Definition" text NOT NULL) ON COMMIT DROP;
            INSERT INTO saved_process_functions VALUES ('group', pg_get_functiondef('project_work_order_group(production_result_events)'::regprocedure)), ('refs', pg_get_functiondef('project_work_order_group_refs()'::regprocedure));
            DROP TRIGGER project_group_after_insert ON production_result_events; DROP TRIGGER project_group_refs_after_insert ON production_result_events;
            DROP FUNCTION trigger_work_order_group(); DROP FUNCTION project_work_order_group(production_result_events); DROP FUNCTION project_work_order_group_refs();
            """;

        private const string PreflightAndSuspendProjection = """
            UPDATE machine_production_runs run SET "ProcessType"=COALESCE(
              (SELECT event."ProcessType" FROM production_result_events event
               WHERE event."MachineId"=run."MachineId" AND event."WorkOrder"=run."WorkOrder"
                 AND event."ResultAt">=run."StartedAt" AND (run."EndedAt" IS NULL OR event."ResultAt"<=run."EndedAt")
               ORDER BY event."ResultAt" DESC,event."Id" DESC LIMIT 1),
              (SELECT machine."ProcessType" FROM machines machine WHERE machine."MachineId"=run."MachineId"),
              'ACTIVE_BALANCE')
            WHERE run."ProcessType" IS NULL OR btrim(run."ProcessType")='';
            UPDATE machine_activity_events activity SET "ProcessType"=COALESCE(
              (SELECT event."ProcessType" FROM production_result_events event WHERE event."EventId"=activity."SourceResultEventId" LIMIT 1),
              (SELECT machine."ProcessType" FROM machines machine WHERE machine."MachineId"=activity."MachineId"),
              'ACTIVE_BALANCE')
            WHERE activity."ProcessType" IS NULL OR btrim(activity."ProcessType")='';
            UPDATE machine_status_events item SET "ProcessType"=COALESCE(
              (SELECT machine."ProcessType" FROM machines machine WHERE machine."MachineId"=item."MachineId"),'ACTIVE_BALANCE')
            WHERE item."ProcessType" IS NULL OR btrim(item."ProcessType")='';
            UPDATE machine_status_spans item SET "ProcessType"=COALESCE(
              (SELECT machine."ProcessType" FROM machines machine WHERE machine."MachineId"=item."MachineId"),'ACTIVE_BALANCE')
            WHERE item."ProcessType" IS NULL OR btrim(item."ProcessType")='';
            UPDATE machine_process_states item SET "ProcessType"=COALESCE(
              (SELECT machine."ProcessType" FROM machines machine WHERE machine."MachineId"=item."MachineId"),'ACTIVE_BALANCE')
            WHERE item."ProcessType" IS NULL OR btrim(item."ProcessType")='';
            UPDATE machine_process_changes item SET "ProcessType"=COALESCE(
              (SELECT machine."ProcessType" FROM machines machine WHERE machine."MachineId"=item."MachineId"),'ACTIVE_BALANCE')
            WHERE item."ProcessType" IS NULL OR btrim(item."ProcessType")='';
            UPDATE machine_process_changes SET "PreviousProcessType"="ProcessType"
            WHERE "PreviousProcessType" IS NULL OR btrim("PreviousProcessType")='';
            DO $$ DECLARE t text; c bigint; BEGIN
              FOREACH t IN ARRAY ARRAY['work_order_process_summaries','work_order_groups','work_order_group_machines','work_order_group_serials','serial_latest_results','production_result_events','production_issues','production_hourly_summaries','production_daily_summaries','machines','machine_status_events','machine_status_spans','machine_production_runs','machine_process_states','machine_process_changes','machine_activity_events'] LOOP
                EXECUTE format('SELECT count(*) FROM %I WHERE "ProcessType" IS NOT NULL AND "ProcessType" NOT IN (''ACTIVE_BALANCE'',''AUTO_INSERT_MAGNET_RUBBER'')', t) INTO c;
                IF c > 0 THEN RAISE EXCEPTION 'Process migration rejected % unknown values in %', c, t; END IF;
              END LOOP;
              IF EXISTS (SELECT 1 FROM machine_process_changes WHERE "PreviousProcessType" NOT IN ('ACTIVE_BALANCE','AUTO_INSERT_MAGNET_RUBBER')) THEN RAISE EXCEPTION 'Process migration rejected unknown previous process values'; END IF;
            END $$;
            DO $$ DECLARE t text; BEGIN
              FOREACH t IN ARRAY ARRAY['work_order_process_summaries','work_order_groups','work_order_group_machines','work_order_group_serials','serial_latest_results','production_result_events','production_issues','production_hourly_summaries','production_daily_summaries','machines','machine_status_events','machine_status_spans','machine_production_runs','machine_process_states','machine_process_changes','machine_activity_events'] LOOP
                EXECUTE format('ALTER TABLE %I ALTER COLUMN "ProcessType" DROP DEFAULT', t);
              END LOOP;
            END $$;
            """ + SuspendProjection;

        private static void ResumeProjection(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            DO $$ BEGIN EXECUTE (SELECT "Definition" FROM saved_process_functions WHERE "Name"='group'); EXECUTE (SELECT "Definition" FROM saved_process_functions WHERE "Name"='refs'); END $$;
            CREATE FUNCTION trigger_work_order_group() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN PERFORM project_work_order_group(NEW); RETURN NEW; END $$;
            CREATE TRIGGER project_group_after_insert AFTER INSERT ON production_result_events FOR EACH ROW EXECUTE FUNCTION trigger_work_order_group();
            CREATE TRIGGER project_group_refs_after_insert AFTER INSERT ON production_result_events FOR EACH ROW EXECUTE FUNCTION project_work_order_group_refs();
            """);
    }
}
