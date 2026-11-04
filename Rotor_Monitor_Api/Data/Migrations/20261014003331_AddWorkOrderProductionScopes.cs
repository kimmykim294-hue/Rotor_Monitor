using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkOrderProductionScopes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "work_order_production_scopes",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    WorkOrder = table.Column<string>(type: "text", nullable: false),
                    GroupName = table.Column<string>(type: "text", nullable: false),
                    StationName = table.Column<string>(type: "text", nullable: false),
                    LineName = table.Column<string>(type: "text", nullable: false),
                    MachineId = table.Column<string>(type: "text", nullable: false),
                    FirstResultAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastResultAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResultCount = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_work_order_production_scopes", x => x.Id);
                });

            // Preserve the production scope of existing raw results before retention removes them.
            migrationBuilder.Sql("""
                INSERT INTO work_order_production_scopes
                    ("WorkOrder", "GroupName", "StationName", "LineName", "MachineId",
                     "FirstResultAt", "LastResultAt", "ResultCount", "UpdatedAt")
                SELECT "WorkOrder", COALESCE("GroupName", ''), COALESCE("StationName", ''),
                       COALESCE("LineName", ''), "MachineId", MIN("ResultAt"), MAX("ResultAt"),
                       COUNT(*), MAX("ReceivedAt")
                FROM balance_result_events
                GROUP BY "WorkOrder", COALESCE("GroupName", ''), COALESCE("StationName", ''),
                         COALESCE("LineName", ''), "MachineId";

                INSERT INTO work_order_production_scopes
                    ("WorkOrder", "GroupName", "StationName", "LineName", "MachineId",
                     "FirstResultAt", "LastResultAt", "ResultCount", "UpdatedAt")
                SELECT history."WorkOrder", history."GroupName", history."StationName",
                       history."LineName", history."MachineId", history."FirstResultAt",
                       history."LastResultAt", history."ResultCount", history."UpdatedAt"
                FROM (
                    SELECT r."WorkOrder", COALESCE(m."GroupName", '') AS "GroupName",
                           COALESCE(m."StationName", '') AS "StationName",
                           COALESCE(m."LineName", '') AS "LineName", r."MachineId",
                           MIN(r."StartedAt") AS "FirstResultAt",
                           MAX(r."LastResultAt") AS "LastResultAt",
                           SUM(r."PassAttempts" + r."FailAttempts")::bigint AS "ResultCount",
                           MAX(r."UpdatedAt") AS "UpdatedAt"
                    FROM machine_production_runs r
                    INNER JOIN machines m ON m."MachineId" = r."MachineId"
                    GROUP BY r."WorkOrder", COALESCE(m."GroupName", ''),
                             COALESCE(m."StationName", ''), COALESCE(m."LineName", ''), r."MachineId"
                ) history
                WHERE NOT EXISTS (
                    SELECT 1 FROM work_order_production_scopes s
                    WHERE s."WorkOrder" = history."WorkOrder"
                      AND s."GroupName" = history."GroupName"
                      AND s."StationName" = history."StationName"
                      AND s."LineName" = history."LineName"
                      AND s."MachineId" = history."MachineId"
                );
                """);

            migrationBuilder.CreateIndex(
                name: "IX_work_order_production_scopes_WorkOrder_FirstResultAt_LastRe~",
                table: "work_order_production_scopes",
                columns: new[] { "WorkOrder", "FirstResultAt", "LastResultAt" });

            migrationBuilder.CreateIndex(
                name: "IX_work_order_production_scopes_WorkOrder_GroupName_StationNam~",
                table: "work_order_production_scopes",
                columns: new[] { "WorkOrder", "GroupName", "StationName", "LineName", "MachineId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "work_order_production_scopes");
        }
    }
}
