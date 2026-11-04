using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMachineProductionHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CurrentOperatorId",
                table: "machine_states",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "machine_production_runs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MachineId = table.Column<string>(type: "text", nullable: false),
                    WorkOrder = table.Column<string>(type: "text", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EndedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastResultAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CurrentOperatorId = table.Column<string>(type: "text", nullable: true),
                    PassAttempts = table.Column<int>(type: "integer", nullable: false),
                    FailAttempts = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_machine_production_runs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "machine_production_run_operators",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MachineProductionRunId = table.Column<long>(type: "bigint", nullable: false),
                    OperatorId = table.Column<string>(type: "text", nullable: false),
                    FirstSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResultCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_machine_production_run_operators", x => x.Id);
                    table.ForeignKey(
                        name: "FK_machine_production_run_operators_machine_production_runs_Ma~",
                        column: x => x.MachineProductionRunId,
                        principalTable: "machine_production_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_machine_production_run_operators_MachineProductionRunId_Ope~",
                table: "machine_production_run_operators",
                columns: new[] { "MachineProductionRunId", "OperatorId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_machine_production_runs_MachineId_EndedAt",
                table: "machine_production_runs",
                columns: new[] { "MachineId", "EndedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_machine_production_runs_MachineId_StartedAt",
                table: "machine_production_runs",
                columns: new[] { "MachineId", "StartedAt" });

            migrationBuilder.Sql("""
                UPDATE machine_states AS state
                SET "CurrentOperatorId" = latest."OperatorId"
                FROM (
                    SELECT DISTINCT ON ("MachineId") "MachineId", "OperatorId"
                    FROM balance_result_events
                    WHERE "OperatorId" IS NOT NULL
                    ORDER BY "MachineId", "ResultAt" DESC, "Id" DESC
                ) AS latest
                WHERE state."MachineId" = latest."MachineId";

                INSERT INTO machine_production_runs
                    ("MachineId", "WorkOrder", "StartedAt", "EndedAt", "LastResultAt",
                     "CurrentOperatorId", "PassAttempts", "FailAttempts", "UpdatedAt")
                SELECT events."MachineId", events."WorkOrder", MIN(events."ResultAt"),
                       CASE WHEN state."CurrentWorkOrder" = events."WorkOrder" THEN NULL
                            ELSE MAX(events."ResultAt") END,
                       MAX(events."ResultAt"),
                       (ARRAY_AGG(events."OperatorId" ORDER BY events."ResultAt" DESC, events."Id" DESC)
                           FILTER (WHERE events."OperatorId" IS NOT NULL))[1],
                       COUNT(*) FILTER (WHERE events."Result" = 'PASS'),
                       COUNT(*) FILTER (WHERE events."Result" = 'FAIL'),
                       NOW()
                FROM balance_result_events AS events
                LEFT JOIN machine_states AS state ON state."MachineId" = events."MachineId"
                GROUP BY events."MachineId", events."WorkOrder", state."CurrentWorkOrder";

                INSERT INTO machine_production_run_operators
                    ("MachineProductionRunId", "OperatorId", "FirstSeenAt", "LastSeenAt", "ResultCount")
                SELECT run."Id", events."OperatorId", MIN(events."ResultAt"),
                       MAX(events."ResultAt"), COUNT(*)
                FROM machine_production_runs AS run
                JOIN balance_result_events AS events
                  ON events."MachineId" = run."MachineId" AND events."WorkOrder" = run."WorkOrder"
                WHERE events."OperatorId" IS NOT NULL
                GROUP BY run."Id", events."OperatorId";
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "machine_production_run_operators");

            migrationBuilder.DropTable(
                name: "machine_production_runs");

            migrationBuilder.DropColumn(
                name: "CurrentOperatorId",
                table: "machine_states");
        }
    }
}
