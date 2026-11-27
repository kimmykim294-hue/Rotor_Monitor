using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddYieldProjectionForeignKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                DECLARE missing_machines bigint; missing_work_orders bigint; missing_events bigint;
                BEGIN
                    SELECT count(*) INTO missing_machines FROM serial_latest_results l
                    LEFT JOIN machines m ON m."MachineId" = l."MachineId" WHERE m."Id" IS NULL;
                    SELECT count(*) INTO missing_work_orders FROM (
                        SELECT "WorkOrder" FROM serial_latest_results
                        UNION ALL SELECT "WorkOrder" FROM work_order_process_summaries) x
                    LEFT JOIN work_orders w ON w."WorkOrderNumber" = x."WorkOrder" WHERE w."Id" IS NULL;
                    SELECT count(*) INTO missing_events FROM serial_latest_results l
                    LEFT JOIN production_result_events e ON e."Id" = l."ProductionResultEventId" WHERE e."Id" IS NULL;
                    IF missing_machines > 0 OR missing_work_orders > 0 OR missing_events > 0 THEN
                        RAISE EXCEPTION 'Yield FK migration rejected orphans. Machines=%, work orders=%, events=%',
                            missing_machines, missing_work_orders, missing_events;
                    END IF;
                END $$;
                """);
            migrationBuilder.AddColumn<long>(
                name: "WorkOrderRefId",
                table: "work_order_process_summaries",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MachineRefId",
                table: "serial_latest_results",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "WorkOrderRefId",
                table: "serial_latest_results",
                type: "bigint",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE serial_latest_results l SET
                    "MachineRefId" = m."Id", "WorkOrderRefId" = w."Id"
                FROM machines m, work_orders w
                WHERE m."MachineId" = l."MachineId" AND w."WorkOrderNumber" = l."WorkOrder";
                UPDATE work_order_process_summaries s SET "WorkOrderRefId" = w."Id"
                FROM work_orders w WHERE w."WorkOrderNumber" = s."WorkOrder";
                """);

            migrationBuilder.CreateIndex(
                name: "IX_work_order_process_summaries_WorkOrderRefId_ProcessType_Ope~",
                table: "work_order_process_summaries",
                columns: new[] { "WorkOrderRefId", "ProcessType", "OperationCode" });

            migrationBuilder.CreateIndex(
                name: "IX_serial_latest_results_MachineRefId_ResultAt",
                table: "serial_latest_results",
                columns: new[] { "MachineRefId", "ResultAt" });

            migrationBuilder.CreateIndex(
                name: "IX_serial_latest_results_ProductionResultEventId",
                table: "serial_latest_results",
                column: "ProductionResultEventId");

            migrationBuilder.CreateIndex(
                name: "IX_serial_latest_results_WorkOrderRefId_ProcessType_OperationC~",
                table: "serial_latest_results",
                columns: new[] { "WorkOrderRefId", "ProcessType", "OperationCode" });

            migrationBuilder.AddForeignKey(
                name: "FK_serial_latest_results_machines_MachineRefId",
                table: "serial_latest_results",
                column: "MachineRefId",
                principalTable: "machines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_serial_latest_results_production_result_events_ProductionRe~",
                table: "serial_latest_results",
                column: "ProductionResultEventId",
                principalTable: "production_result_events",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_serial_latest_results_work_orders_WorkOrderRefId",
                table: "serial_latest_results",
                column: "WorkOrderRefId",
                principalTable: "work_orders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_work_order_process_summaries_work_orders_WorkOrderRefId",
                table: "work_order_process_summaries",
                column: "WorkOrderRefId",
                principalTable: "work_orders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_serial_latest_results_machines_MachineRefId",
                table: "serial_latest_results");

            migrationBuilder.DropForeignKey(
                name: "FK_serial_latest_results_production_result_events_ProductionRe~",
                table: "serial_latest_results");

            migrationBuilder.DropForeignKey(
                name: "FK_serial_latest_results_work_orders_WorkOrderRefId",
                table: "serial_latest_results");

            migrationBuilder.DropForeignKey(
                name: "FK_work_order_process_summaries_work_orders_WorkOrderRefId",
                table: "work_order_process_summaries");

            migrationBuilder.DropIndex(
                name: "IX_work_order_process_summaries_WorkOrderRefId_ProcessType_Ope~",
                table: "work_order_process_summaries");

            migrationBuilder.DropIndex(
                name: "IX_serial_latest_results_MachineRefId_ResultAt",
                table: "serial_latest_results");

            migrationBuilder.DropIndex(
                name: "IX_serial_latest_results_ProductionResultEventId",
                table: "serial_latest_results");

            migrationBuilder.DropIndex(
                name: "IX_serial_latest_results_WorkOrderRefId_ProcessType_OperationC~",
                table: "serial_latest_results");

            migrationBuilder.DropColumn(
                name: "WorkOrderRefId",
                table: "work_order_process_summaries");

            migrationBuilder.DropColumn(
                name: "MachineRefId",
                table: "serial_latest_results");

            migrationBuilder.DropColumn(
                name: "WorkOrderRefId",
                table: "serial_latest_results");
        }
    }
}
