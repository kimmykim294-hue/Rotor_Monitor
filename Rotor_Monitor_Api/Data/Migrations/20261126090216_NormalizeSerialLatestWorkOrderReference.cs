using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class NormalizeSerialLatestWorkOrderReference : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM serial_latest_results s
                        LEFT JOIN work_orders w ON w."Id"=s."WorkOrderRefId"
                        LEFT JOIN production_result_events e ON e."Id"=s."ProductionResultEventId"
                        WHERE w."WorkOrderNumber" IS DISTINCT FROM s."WorkOrder"
                           OR e."Id" IS NULL
                           OR e."WorkOrderRefId" IS DISTINCT FROM s."WorkOrderRefId"
                           OR e."SerialNumber" IS DISTINCT FROM s."SerialNumber"
                           OR e."ProcessType" IS DISTINCT FROM s."ProcessType"
                           OR e."OperationCode" IS DISTINCT FROM s."OperationCode"
                    ) THEN
                        RAISE EXCEPTION 'Latest-result dimensions do not match their referenced production event.';
                    END IF;
                END $$;
                DROP INDEX IF EXISTS "IX_serial_latest_results_ProcessType_OperationCode_WorkOrder_S~";
                """);

            migrationBuilder.DropColumn(
                name: "WorkOrder",
                table: "serial_latest_results");

            migrationBuilder.CreateIndex(
                name: "IX_serial_latest_results_ProcessType_OperationCode_WorkOrderRe~",
                table: "serial_latest_results",
                columns: new[] { "ProcessType", "OperationCode", "WorkOrderRefId", "SerialNumber" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_serial_latest_results_ProcessType_OperationCode_WorkOrderRe~",
                table: "serial_latest_results");

            migrationBuilder.AddColumn<string>(
                name: "WorkOrder",
                table: "serial_latest_results",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.Sql("""
                UPDATE serial_latest_results s SET "WorkOrder"=w."WorkOrderNumber"
                FROM work_orders w WHERE w."Id"=s."WorkOrderRefId";
                """);

            migrationBuilder.CreateIndex(
                name: "IX_serial_latest_results_ProcessType_OperationCode_WorkOrder_S~",
                table: "serial_latest_results",
                columns: new[] { "ProcessType", "OperationCode", "WorkOrder", "SerialNumber" },
                unique: true);
        }
    }
}
