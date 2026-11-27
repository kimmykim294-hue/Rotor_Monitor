using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class EnforceRequiredForeignKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ DECLARE missing bigint; BEGIN
                  SELECT count(*) INTO missing FROM (
                    SELECT "MachineRefId" AS v FROM production_result_events UNION ALL SELECT "WorkOrderRefId" FROM production_result_events
                    UNION ALL SELECT "MachineRefId" FROM serial_latest_results UNION ALL SELECT "WorkOrderRefId" FROM serial_latest_results
                    UNION ALL SELECT "WorkOrderRefId" FROM work_order_process_summaries UNION ALL SELECT "WorkOrderRefId" FROM work_order_groups
                    UNION ALL SELECT "MachineRefId" FROM work_order_group_machines UNION ALL SELECT "WorkOrderRefId" FROM work_order_group_machines
                    UNION ALL SELECT "MachineRefId" FROM work_order_production_scopes UNION ALL SELECT "WorkOrderRefId" FROM work_order_production_scopes
                    UNION ALL SELECT "MachineRefId" FROM production_hourly_summaries UNION ALL SELECT "WorkOrderRefId" FROM production_hourly_summaries
                    UNION ALL SELECT "MachineRefId" FROM production_daily_summaries UNION ALL SELECT "WorkOrderRefId" FROM production_daily_summaries
                    UNION ALL SELECT "MachineRefId" FROM machine_production_runs UNION ALL SELECT "WorkOrderRefId" FROM machine_production_runs
                    UNION ALL SELECT "MachineRefId" FROM machine_states UNION ALL SELECT "MachineRefId" FROM machine_process_states
                    UNION ALL SELECT "MachineRefId" FROM machine_process_changes UNION ALL SELECT "MachineRefId" FROM machine_status_events
                    UNION ALL SELECT "MachineRefId" FROM machine_activity_events UNION ALL SELECT "WorkOrderRefId" FROM machine_activity_events
                    UNION ALL SELECT "MachineRefId" FROM production_issues UNION ALL SELECT "WorkOrderRefId" FROM production_issues
                    UNION ALL SELECT "MachineRefId" FROM work_order_group_serials UNION ALL SELECT "WorkOrderRefId" FROM work_order_group_serials
                    UNION ALL SELECT "EventRefId" FROM work_order_group_serials
                  ) required_refs WHERE v IS NULL;
                  IF missing > 0 THEN RAISE EXCEPTION 'Required-FK contract rejected % null references', missing; END IF;
                END $$;
                """);

            migrationBuilder.Sql("""
                DROP TRIGGER project_group_after_insert ON production_result_events;
                DROP FUNCTION trigger_work_order_group();
                DROP FUNCTION project_work_order_group(production_result_events);
                CREATE FUNCTION project_work_order_group(e production_result_events) RETURNS void LANGUAGE plpgsql AS $fn$
                DECLARE g text := upper(btrim(coalesce(e."GroupName", ''))); previous work_order_group_serials%ROWTYPE;
                BEGIN
                  IF e."Disposition" <> 1 THEN RETURN; END IF;
                  PERFORM pg_advisory_xact_lock(741903, hashtext(e."WorkOrder"));
                  INSERT INTO work_order_groups ("WorkOrder","ProcessType","GroupName","WorkOrderRefId") VALUES (e."WorkOrder",e."ProcessType",g,e."WorkOrderRefId")
                    ON CONFLICT ("WorkOrder","ProcessType","GroupName") DO UPDATE SET "WorkOrderRefId"=EXCLUDED."WorkOrderRefId";
                  INSERT INTO work_order_group_machines ("WorkOrder","ProcessType","GroupName","MachineId","MachineName","LastEventId","PassQty","WorkOrderRefId","MachineRefId","LastEventRefId")
                    VALUES (e."WorkOrder",e."ProcessType",g,e."MachineId",e."MachineName",e."Id",0,e."WorkOrderRefId",e."MachineRefId",e."Id")
                    ON CONFLICT ("WorkOrder","ProcessType","GroupName","MachineId") DO UPDATE SET "MachineName"=EXCLUDED."MachineName","LastEventId"=EXCLUDED."LastEventId","WorkOrderRefId"=EXCLUDED."WorkOrderRefId","MachineRefId"=EXCLUDED."MachineRefId","LastEventRefId"=EXCLUDED."LastEventRefId"
                    WHERE work_order_group_machines."LastEventId" < EXCLUDED."LastEventId";
                  SELECT * INTO previous FROM work_order_group_serials WHERE "WorkOrder"=e."WorkOrder" AND "ProcessType"=e."ProcessType" AND "GroupName"=g AND "SerialNumber"=e."SerialNumber" FOR UPDATE;
                  IF FOUND AND previous."EventId" >= e."Id" THEN RETURN; END IF;
                  IF previous."Result"=1 THEN UPDATE work_order_group_machines SET "PassQty"="PassQty"-1 WHERE "WorkOrder"=e."WorkOrder" AND "ProcessType"=e."ProcessType" AND "GroupName"=g AND "MachineId"=previous."MachineId"; END IF;
                  IF e."Result"=1 THEN UPDATE work_order_group_machines SET "PassQty"="PassQty"+1 WHERE "WorkOrder"=e."WorkOrder" AND "ProcessType"=e."ProcessType" AND "GroupName"=g AND "MachineId"=e."MachineId"; END IF;
                  INSERT INTO work_order_group_serials ("WorkOrder","ProcessType","GroupName","SerialNumber","EventId","MachineId","Result","WorkOrderRefId","MachineRefId","EventRefId") VALUES (e."WorkOrder",e."ProcessType",g,e."SerialNumber",e."Id",e."MachineId",e."Result",e."WorkOrderRefId",e."MachineRefId",e."Id")
                    ON CONFLICT ("WorkOrder","ProcessType","GroupName","SerialNumber") DO UPDATE SET "EventId"=EXCLUDED."EventId","MachineId"=EXCLUDED."MachineId","Result"=EXCLUDED."Result","WorkOrderRefId"=EXCLUDED."WorkOrderRefId","MachineRefId"=EXCLUDED."MachineRefId","EventRefId"=EXCLUDED."EventRefId";
                END $fn$;
                CREATE FUNCTION trigger_work_order_group() RETURNS trigger LANGUAGE plpgsql AS $fn$ BEGIN PERFORM project_work_order_group(NEW); RETURN NEW; END $fn$;
                CREATE TRIGGER project_group_after_insert AFTER INSERT ON production_result_events FOR EACH ROW EXECUTE FUNCTION trigger_work_order_group();
                ALTER TABLE work_order_group_serials ALTER COLUMN "MachineRefId" SET NOT NULL, ALTER COLUMN "WorkOrderRefId" SET NOT NULL, ALTER COLUMN "EventRefId" SET NOT NULL;
                """);
            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "work_order_production_scopes",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "work_order_production_scopes",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "work_order_process_summaries",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "work_order_groups",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "work_order_group_machines",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "work_order_group_machines",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "serial_latest_results",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "serial_latest_results",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "production_result_events",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "production_result_events",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "production_issues",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "production_issues",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "production_hourly_summaries",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "production_hourly_summaries",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "production_daily_summaries",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "production_daily_summaries",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "machine_status_events",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "machine_states",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "machine_production_runs",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "machine_production_runs",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "machine_process_states",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "machine_process_changes",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "machine_activity_events",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "machine_activity_events",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE work_order_group_serials ALTER COLUMN \"MachineRefId\" DROP NOT NULL, ALTER COLUMN \"WorkOrderRefId\" DROP NOT NULL, ALTER COLUMN \"EventRefId\" DROP NOT NULL;");
            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "work_order_production_scopes",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "work_order_production_scopes",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "work_order_process_summaries",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "work_order_groups",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "work_order_group_machines",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "work_order_group_machines",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "serial_latest_results",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "serial_latest_results",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "production_result_events",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "production_result_events",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "production_issues",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "production_issues",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "production_hourly_summaries",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "production_hourly_summaries",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "production_daily_summaries",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "production_daily_summaries",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "machine_status_events",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "machine_states",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "machine_production_runs",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "machine_production_runs",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "machine_process_states",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "machine_process_changes",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "WorkOrderRefId",
                table: "machine_activity_events",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "MachineRefId",
                table: "machine_activity_events",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");
        }
    }
}
