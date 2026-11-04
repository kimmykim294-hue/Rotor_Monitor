using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMachineActivityTimeline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "machine_activity_events",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MachineId = table.Column<string>(type: "text", nullable: false),
                    EventType = table.Column<string>(type: "text", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    WorkOrder = table.Column<string>(type: "text", nullable: true),
                    PreviousWorkOrder = table.Column<string>(type: "text", nullable: true),
                    OperatorId = table.Column<string>(type: "text", nullable: true),
                    PreviousOperatorId = table.Column<string>(type: "text", nullable: true),
                    SourceResultEventId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_machine_activity_events", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_machine_activity_events_MachineId_OccurredAt_Id",
                table: "machine_activity_events",
                columns: new[] { "MachineId", "OccurredAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_machine_activity_events_SourceResultEventId_EventType",
                table: "machine_activity_events",
                columns: new[] { "SourceResultEventId", "EventType" },
                unique: true);

            migrationBuilder.Sql("""
                INSERT INTO machine_activity_events
                    ("MachineId", "EventType", "OccurredAt", "WorkOrder",
                     "PreviousWorkOrder", "OperatorId", "PreviousOperatorId",
                     "SourceResultEventId", "CreatedAt")
                SELECT "MachineId",
                       CASE WHEN "PreviousWorkOrder" IS NULL
                            THEN 'WORK_ORDER_STARTED' ELSE 'WORK_ORDER_CHANGED' END,
                       "StartedAt", "WorkOrder", "PreviousWorkOrder",
                       "CurrentOperatorId", NULL, NULL, CURRENT_TIMESTAMP
                FROM (
                    SELECT r.*,
                           LAG(r."WorkOrder") OVER
                               (PARTITION BY r."MachineId" ORDER BY r."StartedAt", r."Id")
                               AS "PreviousWorkOrder"
                    FROM machine_production_runs r
                ) runs;

                INSERT INTO machine_activity_events
                    ("MachineId", "EventType", "OccurredAt", "WorkOrder",
                     "PreviousWorkOrder", "OperatorId", "PreviousOperatorId",
                     "SourceResultEventId", "CreatedAt")
                SELECT "MachineId",
                       CASE WHEN "PreviousOperatorId" IS NULL
                            THEN 'OPERATOR_STARTED' ELSE 'OPERATOR_CHANGED' END,
                       "FirstSeenAt", "WorkOrder", NULL,
                       "OperatorId", "PreviousOperatorId", NULL, CURRENT_TIMESTAMP
                FROM (
                    SELECT r."MachineId", r."WorkOrder", o."OperatorId", o."FirstSeenAt",
                           LAG(o."OperatorId") OVER
                               (PARTITION BY r."MachineId" ORDER BY o."FirstSeenAt", o."Id")
                               AS "PreviousOperatorId"
                    FROM machine_production_run_operators o
                    JOIN machine_production_runs r ON r."Id" = o."MachineProductionRunId"
                ) operators;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "machine_activity_events");
        }
    }
}
