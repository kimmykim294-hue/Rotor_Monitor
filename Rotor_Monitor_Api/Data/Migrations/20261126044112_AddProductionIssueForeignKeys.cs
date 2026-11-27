using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddProductionIssueForeignKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                DECLARE missing_machines bigint; missing_work_orders bigint;
                BEGIN
                    SELECT count(*) INTO missing_machines FROM production_issues i
                    LEFT JOIN machines m ON m."MachineId"=i."MachineId" WHERE m."Id" IS NULL;
                    SELECT count(*) INTO missing_work_orders FROM (
                        SELECT "WorkOrder" AS wo FROM production_issues
                        UNION ALL SELECT "CorrectionWorkOrder" FROM production_issues WHERE "CorrectionWorkOrder" IS NOT NULL
                        UNION ALL SELECT "WorkOrder" FROM production_issue_actions WHERE "WorkOrder" IS NOT NULL) x
                    LEFT JOIN work_orders w ON w."WorkOrderNumber"=x.wo WHERE w."Id" IS NULL;
                    IF missing_machines > 0 OR missing_work_orders > 0 THEN
                        RAISE EXCEPTION 'Production issue FK migration rejected orphans. Machines=%, work orders=%',
                            missing_machines, missing_work_orders;
                    END IF;
                END $$;
                """);
            migrationBuilder.AddColumn<long>(
                name: "CorrectionEventRefId",
                table: "production_issues",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "CorrectionWorkOrderRefId",
                table: "production_issues",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "LastEventRefId",
                table: "production_issues",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MachineRefId",
                table: "production_issues",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "WorkOrderRefId",
                table: "production_issues",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "EventRefId",
                table: "production_issue_actions",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "WorkOrderRefId",
                table: "production_issue_actions",
                type: "bigint",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE production_issues i SET "MachineRefId"=m."Id", "WorkOrderRefId"=w."Id",
                    "LastEventRefId"=(SELECT e."Id" FROM production_result_events e WHERE e."EventId"=i."LastEventId"),
                    "CorrectionEventRefId"=(SELECT e."Id" FROM production_result_events e WHERE e."EventId"=i."CorrectionEventId"),
                    "CorrectionWorkOrderRefId"=(SELECT cw."Id" FROM work_orders cw WHERE cw."WorkOrderNumber"=i."CorrectionWorkOrder")
                FROM machines m, work_orders w
                WHERE m."MachineId"=i."MachineId" AND w."WorkOrderNumber"=i."WorkOrder";
                UPDATE production_issue_actions a SET
                    "EventRefId"=(SELECT e."Id" FROM production_result_events e WHERE e."EventId"=a."EventId"),
                    "WorkOrderRefId"=(SELECT w."Id" FROM work_orders w WHERE w."WorkOrderNumber"=a."WorkOrder");
                """);

            migrationBuilder.CreateIndex(
                name: "IX_production_issues_CorrectionEventRefId",
                table: "production_issues",
                column: "CorrectionEventRefId");

            migrationBuilder.CreateIndex(
                name: "IX_production_issues_CorrectionWorkOrderRefId",
                table: "production_issues",
                column: "CorrectionWorkOrderRefId");

            migrationBuilder.CreateIndex(
                name: "IX_production_issues_LastEventRefId",
                table: "production_issues",
                column: "LastEventRefId");

            migrationBuilder.CreateIndex(
                name: "IX_production_issues_MachineRefId_WorkOrderRefId_LastSeenAt",
                table: "production_issues",
                columns: new[] { "MachineRefId", "WorkOrderRefId", "LastSeenAt" });

            migrationBuilder.CreateIndex(
                name: "IX_production_issues_WorkOrderRefId",
                table: "production_issues",
                column: "WorkOrderRefId");

            migrationBuilder.CreateIndex(
                name: "IX_production_issue_actions_EventRefId",
                table: "production_issue_actions",
                column: "EventRefId");

            migrationBuilder.CreateIndex(
                name: "IX_production_issue_actions_WorkOrderRefId",
                table: "production_issue_actions",
                column: "WorkOrderRefId");

            migrationBuilder.AddForeignKey(
                name: "FK_production_issue_actions_production_result_events_EventRefId",
                table: "production_issue_actions",
                column: "EventRefId",
                principalTable: "production_result_events",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_production_issue_actions_work_orders_WorkOrderRefId",
                table: "production_issue_actions",
                column: "WorkOrderRefId",
                principalTable: "work_orders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_production_issues_machines_MachineRefId",
                table: "production_issues",
                column: "MachineRefId",
                principalTable: "machines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_production_issues_production_result_events_CorrectionEventR~",
                table: "production_issues",
                column: "CorrectionEventRefId",
                principalTable: "production_result_events",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_production_issues_production_result_events_LastEventRefId",
                table: "production_issues",
                column: "LastEventRefId",
                principalTable: "production_result_events",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_production_issues_work_orders_CorrectionWorkOrderRefId",
                table: "production_issues",
                column: "CorrectionWorkOrderRefId",
                principalTable: "work_orders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_production_issues_work_orders_WorkOrderRefId",
                table: "production_issues",
                column: "WorkOrderRefId",
                principalTable: "work_orders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_production_issue_actions_production_result_events_EventRefId",
                table: "production_issue_actions");

            migrationBuilder.DropForeignKey(
                name: "FK_production_issue_actions_work_orders_WorkOrderRefId",
                table: "production_issue_actions");

            migrationBuilder.DropForeignKey(
                name: "FK_production_issues_machines_MachineRefId",
                table: "production_issues");

            migrationBuilder.DropForeignKey(
                name: "FK_production_issues_production_result_events_CorrectionEventR~",
                table: "production_issues");

            migrationBuilder.DropForeignKey(
                name: "FK_production_issues_production_result_events_LastEventRefId",
                table: "production_issues");

            migrationBuilder.DropForeignKey(
                name: "FK_production_issues_work_orders_CorrectionWorkOrderRefId",
                table: "production_issues");

            migrationBuilder.DropForeignKey(
                name: "FK_production_issues_work_orders_WorkOrderRefId",
                table: "production_issues");

            migrationBuilder.DropIndex(
                name: "IX_production_issues_CorrectionEventRefId",
                table: "production_issues");

            migrationBuilder.DropIndex(
                name: "IX_production_issues_CorrectionWorkOrderRefId",
                table: "production_issues");

            migrationBuilder.DropIndex(
                name: "IX_production_issues_LastEventRefId",
                table: "production_issues");

            migrationBuilder.DropIndex(
                name: "IX_production_issues_MachineRefId_WorkOrderRefId_LastSeenAt",
                table: "production_issues");

            migrationBuilder.DropIndex(
                name: "IX_production_issues_WorkOrderRefId",
                table: "production_issues");

            migrationBuilder.DropIndex(
                name: "IX_production_issue_actions_EventRefId",
                table: "production_issue_actions");

            migrationBuilder.DropIndex(
                name: "IX_production_issue_actions_WorkOrderRefId",
                table: "production_issue_actions");

            migrationBuilder.DropColumn(
                name: "CorrectionEventRefId",
                table: "production_issues");

            migrationBuilder.DropColumn(
                name: "CorrectionWorkOrderRefId",
                table: "production_issues");

            migrationBuilder.DropColumn(
                name: "LastEventRefId",
                table: "production_issues");

            migrationBuilder.DropColumn(
                name: "MachineRefId",
                table: "production_issues");

            migrationBuilder.DropColumn(
                name: "WorkOrderRefId",
                table: "production_issues");

            migrationBuilder.DropColumn(
                name: "EventRefId",
                table: "production_issue_actions");

            migrationBuilder.DropColumn(
                name: "WorkOrderRefId",
                table: "production_issue_actions");
        }
    }
}
