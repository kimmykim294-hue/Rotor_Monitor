using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class NormalizeProductionDailySummaryReferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM production_daily_summaries d
                        LEFT JOIN machines m ON m."Id"=d."MachineRefId"
                        LEFT JOIN work_orders w ON w."Id"=d."WorkOrderRefId"
                        WHERE m."MachineId" IS DISTINCT FROM d."MachineId"
                           OR w."WorkOrderNumber" IS DISTINCT FROM d."WorkOrder"
                    ) THEN
                        RAISE EXCEPTION 'Daily summary references do not match legacy machine/WO values.';
                    END IF;
                END $$;
                """);
            migrationBuilder.Sql("""
                DROP INDEX IF EXISTS "IX_production_daily_summaries_ProductionDate_MachineId_WorkOrd~";
                DROP INDEX IF EXISTS "IX_production_daily_summaries_Date_Machine_WorkOrder_Process_Op";
                """);

            migrationBuilder.DropColumn(
                name: "MachineId",
                table: "production_daily_summaries");

            migrationBuilder.DropColumn(
                name: "WorkOrder",
                table: "production_daily_summaries");

            migrationBuilder.CreateIndex(
                name: "IX_production_daily_summaries_ProductionDate_MachineRefId_Work~",
                table: "production_daily_summaries",
                columns: new[] { "ProductionDate", "MachineRefId", "WorkOrderRefId", "ProcessType", "OperationCode" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_production_daily_summaries_ProductionDate_MachineRefId_Work~",
                table: "production_daily_summaries");

            migrationBuilder.AddColumn<string>(
                name: "MachineId",
                table: "production_daily_summaries",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "WorkOrder",
                table: "production_daily_summaries",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.Sql("""
                UPDATE production_daily_summaries d
                SET "MachineId"=(SELECT m."MachineId" FROM machines m WHERE m."Id"=d."MachineRefId"),
                    "WorkOrder"=(SELECT w."WorkOrderNumber" FROM work_orders w WHERE w."Id"=d."WorkOrderRefId");
                """);

            migrationBuilder.CreateIndex(
                name: "IX_production_daily_summaries_ProductionDate_MachineId_WorkOrd~",
                table: "production_daily_summaries",
                columns: new[] { "ProductionDate", "MachineId", "WorkOrder", "ProcessType", "OperationCode" },
                unique: true);
        }
    }
}
