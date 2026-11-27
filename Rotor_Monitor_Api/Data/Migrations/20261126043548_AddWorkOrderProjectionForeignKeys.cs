using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkOrderProjectionForeignKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                DECLARE missing_machines bigint; missing_work_orders bigint;
                BEGIN
                    SELECT count(*) INTO missing_machines FROM (
                        SELECT "MachineId" FROM work_order_group_machines
                        UNION ALL SELECT "MachineId" FROM work_order_production_scopes) x
                    LEFT JOIN machines m ON m."MachineId"=x."MachineId" WHERE m."Id" IS NULL;
                    SELECT count(*) INTO missing_work_orders FROM (
                        SELECT "WorkOrder" FROM work_order_groups UNION ALL SELECT "WorkOrder" FROM work_order_group_machines
                        UNION ALL SELECT "WorkOrder" FROM work_order_production_scopes) x
                    LEFT JOIN work_orders w ON w."WorkOrderNumber"=x."WorkOrder" WHERE w."Id" IS NULL;
                    IF missing_machines > 0 OR missing_work_orders > 0 THEN
                        RAISE EXCEPTION 'WO projection FK migration rejected orphans. Machines=%, work orders=%',
                            missing_machines, missing_work_orders;
                    END IF;
                END $$;
                """);
            migrationBuilder.AddColumn<long>(
                name: "MachineRefId",
                table: "work_order_production_scopes",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "WorkOrderRefId",
                table: "work_order_production_scopes",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "WorkOrderRefId",
                table: "work_order_groups",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "LastEventRefId",
                table: "work_order_group_machines",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MachineRefId",
                table: "work_order_group_machines",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "WorkOrderRefId",
                table: "work_order_group_machines",
                type: "bigint",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE work_order_groups g SET "WorkOrderRefId"=w."Id" FROM work_orders w WHERE w."WorkOrderNumber"=g."WorkOrder";
                UPDATE work_order_group_machines g SET "WorkOrderRefId"=w."Id", "MachineRefId"=m."Id",
                    "LastEventRefId"=(SELECT e."Id" FROM production_result_events e WHERE e."Id"=g."LastEventId")
                FROM work_orders w, machines m
                WHERE w."WorkOrderNumber"=g."WorkOrder" AND m."MachineId"=g."MachineId";
                UPDATE work_order_production_scopes s SET "WorkOrderRefId"=w."Id", "MachineRefId"=m."Id"
                FROM work_orders w, machines m WHERE w."WorkOrderNumber"=s."WorkOrder" AND m."MachineId"=s."MachineId";

                ALTER TABLE work_order_group_serials
                    ADD COLUMN "WorkOrderRefId" bigint,
                    ADD COLUMN "MachineRefId" bigint,
                    ADD COLUMN "EventRefId" bigint;
                UPDATE work_order_group_serials s SET "WorkOrderRefId"=w."Id", "MachineRefId"=m."Id",
                    "EventRefId"=(SELECT e."Id" FROM production_result_events e WHERE e."Id"=s."EventId")
                FROM work_orders w, machines m
                WHERE w."WorkOrderNumber"=s."WorkOrder" AND m."MachineId"=s."MachineId";
                CREATE INDEX ix_work_order_group_serials_refs ON work_order_group_serials
                    ("WorkOrderRefId", "MachineRefId", "EventRefId");
                ALTER TABLE work_order_group_serials
                    ADD CONSTRAINT fk_group_serials_work_order FOREIGN KEY ("WorkOrderRefId") REFERENCES work_orders ("Id") ON DELETE RESTRICT,
                    ADD CONSTRAINT fk_group_serials_machine FOREIGN KEY ("MachineRefId") REFERENCES machines ("Id") ON DELETE RESTRICT,
                    ADD CONSTRAINT fk_group_serials_event FOREIGN KEY ("EventRefId") REFERENCES production_result_events ("Id") ON DELETE CASCADE;

                CREATE FUNCTION project_work_order_group_refs() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    UPDATE work_order_groups SET "WorkOrderRefId"=NEW."WorkOrderRefId"
                    WHERE "WorkOrder"=NEW."WorkOrder" AND "ProcessType"=NEW."ProcessType" AND "GroupName"=upper(btrim(coalesce(NEW."GroupName",'')));
                    UPDATE work_order_group_machines SET "WorkOrderRefId"=NEW."WorkOrderRefId", "MachineRefId"=NEW."MachineRefId",
                        "LastEventRefId"=NEW."Id"
                    WHERE "WorkOrder"=NEW."WorkOrder" AND "ProcessType"=NEW."ProcessType"
                      AND "GroupName"=upper(btrim(coalesce(NEW."GroupName",''))) AND "MachineId"=NEW."MachineId";
                    UPDATE work_order_group_serials SET "WorkOrderRefId"=NEW."WorkOrderRefId", "MachineRefId"=NEW."MachineRefId", "EventRefId"=NEW."Id"
                    WHERE "WorkOrder"=NEW."WorkOrder" AND "ProcessType"=NEW."ProcessType"
                      AND "GroupName"=upper(btrim(coalesce(NEW."GroupName",''))) AND "SerialNumber"=NEW."SerialNumber";
                    RETURN NEW;
                END $$;
                CREATE TRIGGER project_group_refs_after_insert AFTER INSERT ON production_result_events
                    FOR EACH ROW EXECUTE FUNCTION project_work_order_group_refs();
                """);

            migrationBuilder.CreateIndex(
                name: "IX_work_order_production_scopes_MachineRefId",
                table: "work_order_production_scopes",
                column: "MachineRefId");

            migrationBuilder.CreateIndex(
                name: "IX_work_order_production_scopes_WorkOrderRefId_MachineRefId_Fi~",
                table: "work_order_production_scopes",
                columns: new[] { "WorkOrderRefId", "MachineRefId", "FirstResultAt", "LastResultAt" });

            migrationBuilder.CreateIndex(
                name: "IX_work_order_groups_WorkOrderRefId_ProcessType_GroupName",
                table: "work_order_groups",
                columns: new[] { "WorkOrderRefId", "ProcessType", "GroupName" });

            migrationBuilder.CreateIndex(
                name: "IX_work_order_group_machines_LastEventRefId",
                table: "work_order_group_machines",
                column: "LastEventRefId");

            migrationBuilder.CreateIndex(
                name: "IX_work_order_group_machines_MachineRefId",
                table: "work_order_group_machines",
                column: "MachineRefId");

            migrationBuilder.CreateIndex(
                name: "IX_work_order_group_machines_WorkOrderRefId_MachineRefId_Proce~",
                table: "work_order_group_machines",
                columns: new[] { "WorkOrderRefId", "MachineRefId", "ProcessType" });

            migrationBuilder.AddForeignKey(
                name: "FK_work_order_group_machines_machines_MachineRefId",
                table: "work_order_group_machines",
                column: "MachineRefId",
                principalTable: "machines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_work_order_group_machines_production_result_events_LastEven~",
                table: "work_order_group_machines",
                column: "LastEventRefId",
                principalTable: "production_result_events",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_work_order_group_machines_work_orders_WorkOrderRefId",
                table: "work_order_group_machines",
                column: "WorkOrderRefId",
                principalTable: "work_orders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_work_order_groups_work_orders_WorkOrderRefId",
                table: "work_order_groups",
                column: "WorkOrderRefId",
                principalTable: "work_orders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_work_order_production_scopes_machines_MachineRefId",
                table: "work_order_production_scopes",
                column: "MachineRefId",
                principalTable: "machines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_work_order_production_scopes_work_orders_WorkOrderRefId",
                table: "work_order_production_scopes",
                column: "WorkOrderRefId",
                principalTable: "work_orders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER project_group_refs_after_insert ON production_result_events;
                DROP FUNCTION project_work_order_group_refs();
                ALTER TABLE work_order_group_serials DROP CONSTRAINT fk_group_serials_event,
                    DROP CONSTRAINT fk_group_serials_machine, DROP CONSTRAINT fk_group_serials_work_order;
                DROP INDEX ix_work_order_group_serials_refs;
                ALTER TABLE work_order_group_serials DROP COLUMN "EventRefId", DROP COLUMN "MachineRefId", DROP COLUMN "WorkOrderRefId";
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_work_order_group_machines_machines_MachineRefId",
                table: "work_order_group_machines");

            migrationBuilder.DropForeignKey(
                name: "FK_work_order_group_machines_production_result_events_LastEven~",
                table: "work_order_group_machines");

            migrationBuilder.DropForeignKey(
                name: "FK_work_order_group_machines_work_orders_WorkOrderRefId",
                table: "work_order_group_machines");

            migrationBuilder.DropForeignKey(
                name: "FK_work_order_groups_work_orders_WorkOrderRefId",
                table: "work_order_groups");

            migrationBuilder.DropForeignKey(
                name: "FK_work_order_production_scopes_machines_MachineRefId",
                table: "work_order_production_scopes");

            migrationBuilder.DropForeignKey(
                name: "FK_work_order_production_scopes_work_orders_WorkOrderRefId",
                table: "work_order_production_scopes");

            migrationBuilder.DropIndex(
                name: "IX_work_order_production_scopes_MachineRefId",
                table: "work_order_production_scopes");

            migrationBuilder.DropIndex(
                name: "IX_work_order_production_scopes_WorkOrderRefId_MachineRefId_Fi~",
                table: "work_order_production_scopes");

            migrationBuilder.DropIndex(
                name: "IX_work_order_groups_WorkOrderRefId_ProcessType_GroupName",
                table: "work_order_groups");

            migrationBuilder.DropIndex(
                name: "IX_work_order_group_machines_LastEventRefId",
                table: "work_order_group_machines");

            migrationBuilder.DropIndex(
                name: "IX_work_order_group_machines_MachineRefId",
                table: "work_order_group_machines");

            migrationBuilder.DropIndex(
                name: "IX_work_order_group_machines_WorkOrderRefId_MachineRefId_Proce~",
                table: "work_order_group_machines");

            migrationBuilder.DropColumn(
                name: "MachineRefId",
                table: "work_order_production_scopes");

            migrationBuilder.DropColumn(
                name: "WorkOrderRefId",
                table: "work_order_production_scopes");

            migrationBuilder.DropColumn(
                name: "WorkOrderRefId",
                table: "work_order_groups");

            migrationBuilder.DropColumn(
                name: "LastEventRefId",
                table: "work_order_group_machines");

            migrationBuilder.DropColumn(
                name: "MachineRefId",
                table: "work_order_group_machines");

            migrationBuilder.DropColumn(
                name: "WorkOrderRefId",
                table: "work_order_group_machines");
        }
    }
}
