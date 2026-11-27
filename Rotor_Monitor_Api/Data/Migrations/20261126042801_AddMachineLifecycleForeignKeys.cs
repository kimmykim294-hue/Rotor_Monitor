using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMachineLifecycleForeignKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                DECLARE missing_machines bigint; missing_work_orders bigint;
                BEGIN
                    SELECT count(*) INTO missing_machines FROM (
                        SELECT "MachineId" FROM machine_status_events UNION ALL SELECT "MachineId" FROM machine_states
                        UNION ALL SELECT "MachineId" FROM machine_process_states UNION ALL SELECT "MachineId" FROM machine_process_changes
                        UNION ALL SELECT "MachineId" FROM machine_activity_events) x
                    LEFT JOIN machines m ON m."MachineId"=x."MachineId" WHERE m."Id" IS NULL;
                    SELECT count(*) INTO missing_work_orders FROM (
                        SELECT "CurrentWorkOrder" AS wo FROM machine_states WHERE "CurrentWorkOrder" IS NOT NULL
                        UNION ALL SELECT "CurrentWorkOrder" FROM machine_process_states WHERE "CurrentWorkOrder" IS NOT NULL
                        UNION ALL SELECT "WorkOrder" FROM machine_activity_events WHERE "WorkOrder" IS NOT NULL
                        UNION ALL SELECT "PreviousWorkOrder" FROM machine_activity_events WHERE "PreviousWorkOrder" IS NOT NULL) x
                    LEFT JOIN work_orders w ON w."WorkOrderNumber"=x.wo WHERE w."Id" IS NULL;
                    -- Source result history may already have expired under retention. Its numeric
                    -- pointer is intentionally nullable/SET NULL while the activity audit remains.
                    IF missing_machines > 0 OR missing_work_orders > 0 THEN
                        RAISE EXCEPTION 'Machine lifecycle FK migration rejected orphans. Machines=%, work orders=%',
                            missing_machines, missing_work_orders;
                    END IF;
                END $$;
                """);
            migrationBuilder.AddColumn<long>(
                name: "MachineRefId",
                table: "machine_status_events",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "CurrentWorkOrderRefId",
                table: "machine_states",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MachineRefId",
                table: "machine_states",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "CurrentWorkOrderRefId",
                table: "machine_process_states",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MachineRefId",
                table: "machine_process_states",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MachineRefId",
                table: "machine_process_changes",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MachineRefId",
                table: "machine_activity_events",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "PreviousWorkOrderRefId",
                table: "machine_activity_events",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SourceResultEventRefId",
                table: "machine_activity_events",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "WorkOrderRefId",
                table: "machine_activity_events",
                type: "bigint",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE machine_status_events x SET "MachineRefId"=m."Id" FROM machines m WHERE m."MachineId"=x."MachineId";
                UPDATE machine_states x SET "MachineRefId"=m."Id" FROM machines m WHERE m."MachineId"=x."MachineId";
                UPDATE machine_process_states x SET "MachineRefId"=m."Id" FROM machines m WHERE m."MachineId"=x."MachineId";
                UPDATE machine_process_changes x SET "MachineRefId"=m."Id" FROM machines m WHERE m."MachineId"=x."MachineId";
                UPDATE machine_activity_events x SET "MachineRefId"=m."Id" FROM machines m WHERE m."MachineId"=x."MachineId";
                UPDATE machine_states x SET "CurrentWorkOrderRefId"=w."Id" FROM work_orders w WHERE w."WorkOrderNumber"=x."CurrentWorkOrder";
                UPDATE machine_process_states x SET "CurrentWorkOrderRefId"=w."Id" FROM work_orders w WHERE w."WorkOrderNumber"=x."CurrentWorkOrder";
                UPDATE machine_activity_events x SET "WorkOrderRefId"=w."Id" FROM work_orders w WHERE w."WorkOrderNumber"=x."WorkOrder";
                UPDATE machine_activity_events x SET "PreviousWorkOrderRefId"=w."Id" FROM work_orders w WHERE w."WorkOrderNumber"=x."PreviousWorkOrder";
                UPDATE machine_activity_events x SET "SourceResultEventRefId"=e."Id" FROM production_result_events e WHERE e."EventId"=x."SourceResultEventId";
                """);

            migrationBuilder.CreateIndex(
                name: "IX_machine_status_events_MachineRefId",
                table: "machine_status_events",
                column: "MachineRefId");

            migrationBuilder.CreateIndex(
                name: "IX_machine_states_CurrentWorkOrderRefId",
                table: "machine_states",
                column: "CurrentWorkOrderRefId");

            migrationBuilder.CreateIndex(
                name: "IX_machine_states_MachineRefId",
                table: "machine_states",
                column: "MachineRefId");

            migrationBuilder.CreateIndex(
                name: "IX_machine_process_states_CurrentWorkOrderRefId",
                table: "machine_process_states",
                column: "CurrentWorkOrderRefId");

            migrationBuilder.CreateIndex(
                name: "IX_machine_process_states_MachineRefId_ProcessType",
                table: "machine_process_states",
                columns: new[] { "MachineRefId", "ProcessType" });

            migrationBuilder.CreateIndex(
                name: "IX_machine_process_changes_MachineRefId",
                table: "machine_process_changes",
                column: "MachineRefId");

            migrationBuilder.CreateIndex(
                name: "IX_machine_activity_events_MachineRefId",
                table: "machine_activity_events",
                column: "MachineRefId");

            migrationBuilder.CreateIndex(
                name: "IX_machine_activity_events_PreviousWorkOrderRefId",
                table: "machine_activity_events",
                column: "PreviousWorkOrderRefId");

            migrationBuilder.CreateIndex(
                name: "IX_machine_activity_events_SourceResultEventRefId",
                table: "machine_activity_events",
                column: "SourceResultEventRefId");

            migrationBuilder.CreateIndex(
                name: "IX_machine_activity_events_WorkOrderRefId",
                table: "machine_activity_events",
                column: "WorkOrderRefId");

            migrationBuilder.AddForeignKey(
                name: "FK_machine_activity_events_machines_MachineRefId",
                table: "machine_activity_events",
                column: "MachineRefId",
                principalTable: "machines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_machine_activity_events_production_result_events_SourceResu~",
                table: "machine_activity_events",
                column: "SourceResultEventRefId",
                principalTable: "production_result_events",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_machine_activity_events_work_orders_PreviousWorkOrderRefId",
                table: "machine_activity_events",
                column: "PreviousWorkOrderRefId",
                principalTable: "work_orders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_machine_activity_events_work_orders_WorkOrderRefId",
                table: "machine_activity_events",
                column: "WorkOrderRefId",
                principalTable: "work_orders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_machine_process_changes_machines_MachineRefId",
                table: "machine_process_changes",
                column: "MachineRefId",
                principalTable: "machines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_machine_process_states_machines_MachineRefId",
                table: "machine_process_states",
                column: "MachineRefId",
                principalTable: "machines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_machine_process_states_work_orders_CurrentWorkOrderRefId",
                table: "machine_process_states",
                column: "CurrentWorkOrderRefId",
                principalTable: "work_orders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_machine_states_machines_MachineRefId",
                table: "machine_states",
                column: "MachineRefId",
                principalTable: "machines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_machine_states_work_orders_CurrentWorkOrderRefId",
                table: "machine_states",
                column: "CurrentWorkOrderRefId",
                principalTable: "work_orders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_machine_status_events_machines_MachineRefId",
                table: "machine_status_events",
                column: "MachineRefId",
                principalTable: "machines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_machine_activity_events_machines_MachineRefId",
                table: "machine_activity_events");

            migrationBuilder.DropForeignKey(
                name: "FK_machine_activity_events_production_result_events_SourceResu~",
                table: "machine_activity_events");

            migrationBuilder.DropForeignKey(
                name: "FK_machine_activity_events_work_orders_PreviousWorkOrderRefId",
                table: "machine_activity_events");

            migrationBuilder.DropForeignKey(
                name: "FK_machine_activity_events_work_orders_WorkOrderRefId",
                table: "machine_activity_events");

            migrationBuilder.DropForeignKey(
                name: "FK_machine_process_changes_machines_MachineRefId",
                table: "machine_process_changes");

            migrationBuilder.DropForeignKey(
                name: "FK_machine_process_states_machines_MachineRefId",
                table: "machine_process_states");

            migrationBuilder.DropForeignKey(
                name: "FK_machine_process_states_work_orders_CurrentWorkOrderRefId",
                table: "machine_process_states");

            migrationBuilder.DropForeignKey(
                name: "FK_machine_states_machines_MachineRefId",
                table: "machine_states");

            migrationBuilder.DropForeignKey(
                name: "FK_machine_states_work_orders_CurrentWorkOrderRefId",
                table: "machine_states");

            migrationBuilder.DropForeignKey(
                name: "FK_machine_status_events_machines_MachineRefId",
                table: "machine_status_events");

            migrationBuilder.DropIndex(
                name: "IX_machine_status_events_MachineRefId",
                table: "machine_status_events");

            migrationBuilder.DropIndex(
                name: "IX_machine_states_CurrentWorkOrderRefId",
                table: "machine_states");

            migrationBuilder.DropIndex(
                name: "IX_machine_states_MachineRefId",
                table: "machine_states");

            migrationBuilder.DropIndex(
                name: "IX_machine_process_states_CurrentWorkOrderRefId",
                table: "machine_process_states");

            migrationBuilder.DropIndex(
                name: "IX_machine_process_states_MachineRefId_ProcessType",
                table: "machine_process_states");

            migrationBuilder.DropIndex(
                name: "IX_machine_process_changes_MachineRefId",
                table: "machine_process_changes");

            migrationBuilder.DropIndex(
                name: "IX_machine_activity_events_MachineRefId",
                table: "machine_activity_events");

            migrationBuilder.DropIndex(
                name: "IX_machine_activity_events_PreviousWorkOrderRefId",
                table: "machine_activity_events");

            migrationBuilder.DropIndex(
                name: "IX_machine_activity_events_SourceResultEventRefId",
                table: "machine_activity_events");

            migrationBuilder.DropIndex(
                name: "IX_machine_activity_events_WorkOrderRefId",
                table: "machine_activity_events");

            migrationBuilder.DropColumn(
                name: "MachineRefId",
                table: "machine_status_events");

            migrationBuilder.DropColumn(
                name: "CurrentWorkOrderRefId",
                table: "machine_states");

            migrationBuilder.DropColumn(
                name: "MachineRefId",
                table: "machine_states");

            migrationBuilder.DropColumn(
                name: "CurrentWorkOrderRefId",
                table: "machine_process_states");

            migrationBuilder.DropColumn(
                name: "MachineRefId",
                table: "machine_process_states");

            migrationBuilder.DropColumn(
                name: "MachineRefId",
                table: "machine_process_changes");

            migrationBuilder.DropColumn(
                name: "MachineRefId",
                table: "machine_activity_events");

            migrationBuilder.DropColumn(
                name: "PreviousWorkOrderRefId",
                table: "machine_activity_events");

            migrationBuilder.DropColumn(
                name: "SourceResultEventRefId",
                table: "machine_activity_events");

            migrationBuilder.DropColumn(
                name: "WorkOrderRefId",
                table: "machine_activity_events");
        }
    }
}
