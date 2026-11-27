using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class NormalizeProductionHourlySummaryReferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM production_hourly_summaries h
                        LEFT JOIN machines m ON m."Id"=h."MachineRefId"
                        LEFT JOIN work_orders w ON w."Id"=h."WorkOrderRefId"
                        WHERE m."MachineId" IS DISTINCT FROM h."MachineId"
                           OR w."WorkOrderNumber" IS DISTINCT FROM h."WorkOrder"
                    ) THEN
                        RAISE EXCEPTION 'Hourly summary references do not match legacy machine/WO values.';
                    END IF;
                END $$;
                DROP INDEX IF EXISTS "IX_production_hourly_summaries_BucketStart_MachineId_WorkOrder~";
                DROP INDEX IF EXISTS "IX_production_hourly_summaries_MachineId_BucketStart";
                """);

            migrationBuilder.DropColumn(
                name: "MachineId",
                table: "production_hourly_summaries");

            migrationBuilder.DropColumn(
                name: "WorkOrder",
                table: "production_hourly_summaries");

            migrationBuilder.CreateIndex(
                name: "IX_production_hourly_summaries_BucketStart_MachineRefId_WorkOr~",
                table: "production_hourly_summaries",
                columns: new[] { "BucketStart", "MachineRefId", "WorkOrderRefId", "ProcessType", "OperationCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_production_hourly_summaries_MachineRefId_BucketStart",
                table: "production_hourly_summaries",
                columns: new[] { "MachineRefId", "BucketStart" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_production_hourly_summaries_BucketStart_MachineRefId_WorkOr~",
                table: "production_hourly_summaries");

            migrationBuilder.DropIndex(
                name: "IX_production_hourly_summaries_MachineRefId_BucketStart",
                table: "production_hourly_summaries");

            migrationBuilder.AddColumn<string>(
                name: "MachineId",
                table: "production_hourly_summaries",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "WorkOrder",
                table: "production_hourly_summaries",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.Sql("""
                UPDATE production_hourly_summaries h
                SET "MachineId"=(SELECT m."MachineId" FROM machines m WHERE m."Id"=h."MachineRefId"),
                    "WorkOrder"=(SELECT w."WorkOrderNumber" FROM work_orders w WHERE w."Id"=h."WorkOrderRefId");
                """);

            migrationBuilder.CreateIndex(
                name: "IX_production_hourly_summaries_BucketStart_MachineId_WorkOrder~",
                table: "production_hourly_summaries",
                columns: new[] { "BucketStart", "MachineId", "WorkOrder", "ProcessType", "OperationCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_production_hourly_summaries_MachineId_BucketStart",
                table: "production_hourly_summaries",
                columns: new[] { "MachineId", "BucketStart" });
        }
    }
}
