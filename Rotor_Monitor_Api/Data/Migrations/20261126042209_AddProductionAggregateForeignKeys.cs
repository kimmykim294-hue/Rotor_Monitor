using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddProductionAggregateForeignKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                DECLARE missing_machines bigint; missing_work_orders bigint;
                BEGIN
                    SELECT count(*) INTO missing_machines FROM (
                        SELECT "MachineId" FROM production_hourly_summaries UNION ALL
                        SELECT "MachineId" FROM production_daily_summaries UNION ALL
                        SELECT "MachineId" FROM machine_production_runs) x
                    LEFT JOIN machines m ON m."MachineId"=x."MachineId" WHERE m."Id" IS NULL;
                    SELECT count(*) INTO missing_work_orders FROM (
                        SELECT "WorkOrder" FROM production_hourly_summaries UNION ALL
                        SELECT "WorkOrder" FROM production_daily_summaries UNION ALL
                        SELECT "WorkOrder" FROM machine_production_runs) x
                    LEFT JOIN work_orders w ON w."WorkOrderNumber"=x."WorkOrder" WHERE w."Id" IS NULL;
                    IF missing_machines > 0 OR missing_work_orders > 0 THEN
                        RAISE EXCEPTION 'Aggregate FK migration rejected orphans. Machines=%, work orders=%',
                            missing_machines, missing_work_orders;
                    END IF;
                END $$;
                """);
            migrationBuilder.AddColumn<long>(
                name: "MachineRefId",
                table: "production_hourly_summaries",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "WorkOrderRefId",
                table: "production_hourly_summaries",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MachineRefId",
                table: "production_daily_summaries",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "WorkOrderRefId",
                table: "production_daily_summaries",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MachineRefId",
                table: "machine_production_runs",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "WorkOrderRefId",
                table: "machine_production_runs",
                type: "bigint",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE production_hourly_summaries s SET "MachineRefId"=m."Id", "WorkOrderRefId"=w."Id"
                FROM machines m, work_orders w WHERE m."MachineId"=s."MachineId" AND w."WorkOrderNumber"=s."WorkOrder";
                UPDATE production_daily_summaries s SET "MachineRefId"=m."Id", "WorkOrderRefId"=w."Id"
                FROM machines m, work_orders w WHERE m."MachineId"=s."MachineId" AND w."WorkOrderNumber"=s."WorkOrder";
                UPDATE machine_production_runs r SET "MachineRefId"=m."Id", "WorkOrderRefId"=w."Id"
                FROM machines m, work_orders w WHERE m."MachineId"=r."MachineId" AND w."WorkOrderNumber"=r."WorkOrder";
                """);

            migrationBuilder.CreateIndex(
                name: "IX_production_hourly_summaries_MachineRefId_WorkOrderRefId_Buc~",
                table: "production_hourly_summaries",
                columns: new[] { "MachineRefId", "WorkOrderRefId", "BucketStart" });

            migrationBuilder.CreateIndex(
                name: "IX_production_hourly_summaries_WorkOrderRefId",
                table: "production_hourly_summaries",
                column: "WorkOrderRefId");

            migrationBuilder.CreateIndex(
                name: "IX_production_daily_summaries_MachineRefId_WorkOrderRefId_Prod~",
                table: "production_daily_summaries",
                columns: new[] { "MachineRefId", "WorkOrderRefId", "ProductionDate" });

            migrationBuilder.CreateIndex(
                name: "IX_production_daily_summaries_WorkOrderRefId",
                table: "production_daily_summaries",
                column: "WorkOrderRefId");

            migrationBuilder.CreateIndex(
                name: "IX_machine_production_runs_MachineRefId_WorkOrderRefId_Started~",
                table: "machine_production_runs",
                columns: new[] { "MachineRefId", "WorkOrderRefId", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_machine_production_runs_WorkOrderRefId",
                table: "machine_production_runs",
                column: "WorkOrderRefId");

            migrationBuilder.AddForeignKey(
                name: "FK_machine_production_runs_machines_MachineRefId",
                table: "machine_production_runs",
                column: "MachineRefId",
                principalTable: "machines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_machine_production_runs_work_orders_WorkOrderRefId",
                table: "machine_production_runs",
                column: "WorkOrderRefId",
                principalTable: "work_orders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_production_daily_summaries_machines_MachineRefId",
                table: "production_daily_summaries",
                column: "MachineRefId",
                principalTable: "machines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_production_daily_summaries_work_orders_WorkOrderRefId",
                table: "production_daily_summaries",
                column: "WorkOrderRefId",
                principalTable: "work_orders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_production_hourly_summaries_machines_MachineRefId",
                table: "production_hourly_summaries",
                column: "MachineRefId",
                principalTable: "machines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_production_hourly_summaries_work_orders_WorkOrderRefId",
                table: "production_hourly_summaries",
                column: "WorkOrderRefId",
                principalTable: "work_orders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_machine_production_runs_machines_MachineRefId",
                table: "machine_production_runs");

            migrationBuilder.DropForeignKey(
                name: "FK_machine_production_runs_work_orders_WorkOrderRefId",
                table: "machine_production_runs");

            migrationBuilder.DropForeignKey(
                name: "FK_production_daily_summaries_machines_MachineRefId",
                table: "production_daily_summaries");

            migrationBuilder.DropForeignKey(
                name: "FK_production_daily_summaries_work_orders_WorkOrderRefId",
                table: "production_daily_summaries");

            migrationBuilder.DropForeignKey(
                name: "FK_production_hourly_summaries_machines_MachineRefId",
                table: "production_hourly_summaries");

            migrationBuilder.DropForeignKey(
                name: "FK_production_hourly_summaries_work_orders_WorkOrderRefId",
                table: "production_hourly_summaries");

            migrationBuilder.DropIndex(
                name: "IX_production_hourly_summaries_MachineRefId_WorkOrderRefId_Buc~",
                table: "production_hourly_summaries");

            migrationBuilder.DropIndex(
                name: "IX_production_hourly_summaries_WorkOrderRefId",
                table: "production_hourly_summaries");

            migrationBuilder.DropIndex(
                name: "IX_production_daily_summaries_MachineRefId_WorkOrderRefId_Prod~",
                table: "production_daily_summaries");

            migrationBuilder.DropIndex(
                name: "IX_production_daily_summaries_WorkOrderRefId",
                table: "production_daily_summaries");

            migrationBuilder.DropIndex(
                name: "IX_machine_production_runs_MachineRefId_WorkOrderRefId_Started~",
                table: "machine_production_runs");

            migrationBuilder.DropIndex(
                name: "IX_machine_production_runs_WorkOrderRefId",
                table: "machine_production_runs");

            migrationBuilder.DropColumn(
                name: "MachineRefId",
                table: "production_hourly_summaries");

            migrationBuilder.DropColumn(
                name: "WorkOrderRefId",
                table: "production_hourly_summaries");

            migrationBuilder.DropColumn(
                name: "MachineRefId",
                table: "production_daily_summaries");

            migrationBuilder.DropColumn(
                name: "WorkOrderRefId",
                table: "production_daily_summaries");

            migrationBuilder.DropColumn(
                name: "MachineRefId",
                table: "machine_production_runs");

            migrationBuilder.DropColumn(
                name: "WorkOrderRefId",
                table: "machine_production_runs");
        }
    }
}
