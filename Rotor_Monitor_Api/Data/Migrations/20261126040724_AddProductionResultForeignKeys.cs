using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddProductionResultForeignKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Historical result ingestion predates the machine master. Recover a missing
            // master from the newest reported snapshot instead of deleting valid history.
            migrationBuilder.Sql("""
                WITH missing AS (
                    SELECT DISTINCT ON (e."MachineId")
                        e."MachineId",
                        COALESCE(NULLIF(btrim(e."MachineName"), ''), e."MachineId") AS "MachineName",
                        e."ProcessType", e."GroupName", e."LineName", e."StationName", e."MacAddress",
                        min(e."ReceivedAt") OVER (PARTITION BY e."MachineId") AS "FirstSeenAt",
                        max(e."ReceivedAt") OVER (PARTITION BY e."MachineId") AS "LastSeenAt"
                    FROM production_result_events e
                    LEFT JOIN machines m ON m."MachineId"=e."MachineId"
                    WHERE m."Id" IS NULL
                    ORDER BY e."MachineId", e."ReceivedAt" DESC, e."Id" DESC
                )
                INSERT INTO machines
                    ("MachineId","MachineName","ProcessType","ProcessChangedAt","LastProcessHeartbeatAt",
                     "CalibrationRequestCount","AlarmCount","MaintenanceCount",
                     "GroupName","LineName","StationName","MacAddress","IsActive","RegistrationSource",
                     "FirstSeenAt","LastSeenAt","CreatedAt","UpdatedAt")
                SELECT "MachineId","MachineName","ProcessType","LastSeenAt",NULL,
                       0,0,0,"GroupName","LineName","StationName","MacAddress",true,'PRODUCTION_RESULT',
                       "FirstSeenAt","LastSeenAt","FirstSeenAt","LastSeenAt"
                FROM missing
                ON CONFLICT ("MachineId") DO NOTHING;
                """);

            migrationBuilder.Sql("""
                DO $$
                DECLARE missing_machines bigint; missing_work_orders bigint;
                BEGIN
                    SELECT count(*) INTO missing_machines
                    FROM production_result_events e
                    LEFT JOIN machines m ON m."MachineId" = e."MachineId"
                    WHERE m."Id" IS NULL;

                    SELECT count(*) INTO missing_work_orders
                    FROM production_result_events e
                    LEFT JOIN work_orders w ON w."WorkOrderNumber" = e."WorkOrder"
                    WHERE w."Id" IS NULL;

                    IF missing_machines > 0 OR missing_work_orders > 0 THEN
                        RAISE EXCEPTION
                            'Production-result FK migration rejected orphan rows. Missing machines=%, missing work orders=%',
                            missing_machines, missing_work_orders;
                    END IF;
                END $$;
                """);

            migrationBuilder.AddColumn<long>(
                name: "MachineRefId",
                table: "production_result_events",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "WorkOrderRefId",
                table: "production_result_events",
                type: "bigint",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE production_result_events e
                SET "MachineRefId" = m."Id", "WorkOrderRefId" = w."Id"
                FROM machines m, work_orders w
                WHERE m."MachineId" = e."MachineId"
                  AND w."WorkOrderNumber" = e."WorkOrder";
                """);

            migrationBuilder.CreateIndex(
                name: "IX_production_result_events_MachineRefId_ResultAt_Id",
                table: "production_result_events",
                columns: new[] { "MachineRefId", "ResultAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_production_result_events_WorkOrderRefId_ProcessType_ResultA~",
                table: "production_result_events",
                columns: new[] { "WorkOrderRefId", "ProcessType", "ResultAt", "Id" });

            migrationBuilder.AddForeignKey(
                name: "FK_production_result_events_machines_MachineRefId",
                table: "production_result_events",
                column: "MachineRefId",
                principalTable: "machines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_production_result_events_work_orders_WorkOrderRefId",
                table: "production_result_events",
                column: "WorkOrderRefId",
                principalTable: "work_orders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_production_result_events_machines_MachineRefId",
                table: "production_result_events");

            migrationBuilder.DropForeignKey(
                name: "FK_production_result_events_work_orders_WorkOrderRefId",
                table: "production_result_events");

            migrationBuilder.DropIndex(
                name: "IX_production_result_events_MachineRefId_ResultAt_Id",
                table: "production_result_events");

            migrationBuilder.DropIndex(
                name: "IX_production_result_events_WorkOrderRefId_ProcessType_ResultA~",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "MachineRefId",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "WorkOrderRefId",
                table: "production_result_events");
        }
    }
}
