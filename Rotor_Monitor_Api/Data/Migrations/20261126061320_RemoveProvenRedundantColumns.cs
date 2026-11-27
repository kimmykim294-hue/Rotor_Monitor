using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class RemoveProvenRedundantColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            SuspendProjection(migrationBuilder);
            migrationBuilder.DropColumn(
                name: "ActualQty",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "CurrentFailQty",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "CurrentPassQty",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "CurrentTestFailQty",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "FailAttemptQty",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "PassAttemptQty",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "TestFailAttemptQty",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "MachineName",
                table: "work_order_group_machines");

            migrationBuilder.DropColumn(
                name: "SentAt",
                table: "production_result_events");

            CreateProjection(migrationBuilder, includeMachineName: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            SuspendProjection(migrationBuilder);
            migrationBuilder.AddColumn<int>(
                name: "ActualQty",
                table: "work_orders",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "CurrentFailQty",
                table: "work_orders",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "CurrentPassQty",
                table: "work_orders",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "CurrentTestFailQty",
                table: "work_orders",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "FailAttemptQty",
                table: "work_orders",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "PassAttemptQty",
                table: "work_orders",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "TestFailAttemptQty",
                table: "work_orders",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "MachineName",
                table: "work_order_group_machines",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SentAt",
                table: "production_result_events",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            CreateProjection(migrationBuilder, includeMachineName: true);
        }

        private static void SuspendProjection(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            CREATE TEMP TABLE saved_group_refs_function ("Definition" text NOT NULL) ON COMMIT DROP;
            INSERT INTO saved_group_refs_function SELECT pg_get_functiondef('project_work_order_group_refs()'::regprocedure);
            DROP TRIGGER project_group_after_insert ON production_result_events;
            DROP TRIGGER project_group_refs_after_insert ON production_result_events;
            DROP FUNCTION trigger_work_order_group();
            DROP FUNCTION project_work_order_group(production_result_events);
            DROP FUNCTION project_work_order_group_refs();
            """);

        private static void CreateProjection(MigrationBuilder migrationBuilder, bool includeMachineName)
        {
            var machineColumns = includeMachineName ? ", \"MachineName\"" : "";
            var machineValues = includeMachineName ? ", e.\"MachineName\"" : "";
            var machineUpdate = includeMachineName ? "\"MachineName\"=EXCLUDED.\"MachineName\", " : "";
            migrationBuilder.Sql($$"""
                CREATE FUNCTION project_work_order_group(e production_result_events) RETURNS void LANGUAGE plpgsql AS $fn$
                DECLARE g text := upper(btrim(coalesce(e."GroupName", ''))); previous work_order_group_serials%ROWTYPE;
                BEGIN
                  IF e."Disposition" <> 1 THEN RETURN; END IF;
                  PERFORM pg_advisory_xact_lock(741903, hashtext(e."WorkOrder"));
                  INSERT INTO work_order_groups ("WorkOrder","ProcessType","GroupName","WorkOrderRefId") VALUES (e."WorkOrder",e."ProcessType",g,e."WorkOrderRefId")
                    ON CONFLICT ("WorkOrder","ProcessType","GroupName") DO UPDATE SET "WorkOrderRefId"=EXCLUDED."WorkOrderRefId";
                  INSERT INTO work_order_group_machines ("WorkOrder","ProcessType","GroupName","MachineId"{{machineColumns}},"LastEventId","PassQty","WorkOrderRefId","MachineRefId","LastEventRefId")
                    VALUES (e."WorkOrder",e."ProcessType",g,e."MachineId"{{machineValues}},e."Id",0,e."WorkOrderRefId",e."MachineRefId",e."Id")
                    ON CONFLICT ("WorkOrder","ProcessType","GroupName","MachineId") DO UPDATE SET {{machineUpdate}}"LastEventId"=EXCLUDED."LastEventId","WorkOrderRefId"=EXCLUDED."WorkOrderRefId","MachineRefId"=EXCLUDED."MachineRefId","LastEventRefId"=EXCLUDED."LastEventRefId"
                    WHERE work_order_group_machines."LastEventId" < EXCLUDED."LastEventId";
                  SELECT * INTO previous FROM work_order_group_serials WHERE "WorkOrder"=e."WorkOrder" AND "ProcessType"=e."ProcessType" AND "GroupName"=g AND "SerialNumber"=e."SerialNumber" FOR UPDATE;
                  IF FOUND AND previous."EventId" >= e."Id" THEN RETURN; END IF;
                  IF previous."Result"=1 THEN UPDATE work_order_group_machines SET "PassQty"="PassQty"-1 WHERE "WorkOrder"=e."WorkOrder" AND "ProcessType"=e."ProcessType" AND "GroupName"=g AND "MachineId"=previous."MachineId"; END IF;
                  IF e."Result"=1 THEN UPDATE work_order_group_machines SET "PassQty"="PassQty"+1 WHERE "WorkOrder"=e."WorkOrder" AND "ProcessType"=e."ProcessType" AND "GroupName"=g AND "MachineId"=e."MachineId"; END IF;
                  INSERT INTO work_order_group_serials ("WorkOrder","ProcessType","GroupName","SerialNumber","EventId","MachineId","Result","WorkOrderRefId","MachineRefId","EventRefId") VALUES (e."WorkOrder",e."ProcessType",g,e."SerialNumber",e."Id",e."MachineId",e."Result",e."WorkOrderRefId",e."MachineRefId",e."Id")
                    ON CONFLICT ("WorkOrder","ProcessType","GroupName","SerialNumber") DO UPDATE SET "EventId"=EXCLUDED."EventId","MachineId"=EXCLUDED."MachineId","Result"=EXCLUDED."Result","WorkOrderRefId"=EXCLUDED."WorkOrderRefId","MachineRefId"=EXCLUDED."MachineRefId","EventRefId"=EXCLUDED."EventRefId";
                END $fn$;
                CREATE FUNCTION trigger_work_order_group() RETURNS trigger LANGUAGE plpgsql AS $fn$ BEGIN PERFORM project_work_order_group(NEW); RETURN NEW; END $fn$;
                DO $$ BEGIN EXECUTE (SELECT "Definition" FROM saved_group_refs_function); END $$;
                CREATE TRIGGER project_group_after_insert AFTER INSERT ON production_result_events FOR EACH ROW EXECUTE FUNCTION trigger_work_order_group();
                CREATE TRIGGER project_group_refs_after_insert AFTER INSERT ON production_result_events FOR EACH ROW EXECUTE FUNCTION project_work_order_group_refs();
                """);
        }
    }
}
