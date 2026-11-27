using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class NormalizeMachineStatusReferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM machine_status_events e
                        LEFT JOIN machines m ON m."Id" = e."MachineRefId"
                        WHERE m."MachineId" IS DISTINCT FROM e."MachineId"
                    ) THEN
                        RAISE EXCEPTION 'Status event machine references do not match legacy values.';
                    END IF;
                END $$;
                -- Recover historical heartbeat identities before enforcing the relationship.
                -- Keep them inactive; no live state or heartbeat is fabricated.
                WITH missing AS (
                    SELECT s."MachineId", min(s."StartAt") AS first_at, max(s."EndAt") AS last_at,
                        (array_agg(s."ProcessType" ORDER BY s."StartAt" DESC, s."Id" DESC))[1] AS process_type
                    FROM machine_status_spans s
                    WHERE NOT EXISTS (SELECT 1 FROM machines m WHERE m."MachineId" = s."MachineId")
                    GROUP BY s."MachineId"
                )
                INSERT INTO machines
                    ("MachineId","MachineName","ProcessType","CalibrationRequestCount","AlarmCount",
                     "MaintenanceCount","MacAddress","IsActive","RegistrationSource",
                     "FirstSeenAt","LastSeenAt","CreatedAt","UpdatedAt")
                SELECT "MachineId", "MachineId", process_type, 0, 0, 0,
                    CASE WHEN "MachineId" ~ '^[0-9A-Fa-f]{12}$' THEN "MachineId" ELSE NULL END,
                    false, 3, first_at, last_at, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP
                FROM missing
                ON CONFLICT ("MachineId") DO NOTHING;
                ALTER TABLE machine_status_spans ADD COLUMN "MachineRefId" bigint;
                UPDATE machine_status_spans s SET "MachineRefId" = m."Id"
                FROM machines m WHERE m."MachineId" = s."MachineId";
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM machine_status_spans WHERE "MachineRefId" IS NULL) THEN
                        RAISE EXCEPTION 'Status spans reference missing machines; migration aborted.';
                    END IF;
                END $$;
                ALTER TABLE machine_status_spans ALTER COLUMN "MachineRefId" SET NOT NULL;
                ALTER TABLE machine_status_spans ADD CONSTRAINT "FK_machine_status_spans_machines_MachineRefId"
                    FOREIGN KEY ("MachineRefId") REFERENCES machines ("Id") ON DELETE RESTRICT;
                DROP INDEX ix_status_spans_machine_end;
                DROP INDEX ix_status_spans_tracking_start;
                ALTER TABLE machine_status_spans DROP COLUMN "MachineId";
                CREATE INDEX ix_status_spans_machine_end ON machine_status_spans ("MachineRefId", "EndAt");
                CREATE INDEX ix_status_spans_tracking_start ON machine_status_spans ("MachineRefId", "ProcessType", "StartAt");
                """);
            migrationBuilder.DropIndex(
                name: "IX_machine_status_events_MachineId_Status_OccurredAt",
                table: "machine_status_events");

            migrationBuilder.DropIndex(
                name: "IX_machine_status_events_MachineRefId",
                table: "machine_status_events");

            migrationBuilder.DropColumn(
                name: "MachineId",
                table: "machine_status_events");

            migrationBuilder.CreateIndex(
                name: "IX_machine_status_events_MachineRefId_Status_OccurredAt",
                table: "machine_status_events",
                columns: new[] { "MachineRefId", "Status", "OccurredAt" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE machine_status_spans ADD COLUMN "MachineId" text;
                UPDATE machine_status_spans s SET "MachineId" = m."MachineId"
                FROM machines m WHERE m."Id" = s."MachineRefId";
                ALTER TABLE machine_status_spans ALTER COLUMN "MachineId" SET NOT NULL;
                DROP INDEX ix_status_spans_machine_end;
                DROP INDEX ix_status_spans_tracking_start;
                ALTER TABLE machine_status_spans DROP CONSTRAINT "FK_machine_status_spans_machines_MachineRefId";
                ALTER TABLE machine_status_spans DROP COLUMN "MachineRefId";
                CREATE INDEX ix_status_spans_machine_end ON machine_status_spans ("MachineId", "EndAt");
                CREATE INDEX ix_status_spans_tracking_start ON machine_status_spans ("MachineId", "ProcessType", "StartAt");
                """);
            migrationBuilder.DropIndex(
                name: "IX_machine_status_events_MachineRefId_Status_OccurredAt",
                table: "machine_status_events");

            migrationBuilder.AddColumn<string>(
                name: "MachineId",
                table: "machine_status_events",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.Sql("""
                UPDATE machine_status_events e SET "MachineId" = m."MachineId"
                FROM machines m WHERE m."Id" = e."MachineRefId";
                """);

            migrationBuilder.CreateIndex(
                name: "IX_machine_status_events_MachineId_Status_OccurredAt",
                table: "machine_status_events",
                columns: new[] { "MachineId", "Status", "OccurredAt" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_machine_status_events_MachineRefId",
                table: "machine_status_events",
                column: "MachineRefId");
        }
    }
}
