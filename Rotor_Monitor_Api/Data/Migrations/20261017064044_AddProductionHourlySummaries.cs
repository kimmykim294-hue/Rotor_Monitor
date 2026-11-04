using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddProductionHourlySummaries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "production_hourly_summaries",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    BucketStart = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    MachineId = table.Column<string>(type: "text", nullable: false),
                    WorkOrder = table.Column<string>(type: "text", nullable: false),
                    PassAttempts = table.Column<int>(type: "integer", nullable: false),
                    FailAttempts = table.Column<int>(type: "integer", nullable: false),
                    Output = table.Column<int>(type: "integer", nullable: false),
                    CycleTimeTotalSeconds = table.Column<decimal>(type: "numeric", nullable: false),
                    CycleTimeSamples = table.Column<int>(type: "integer", nullable: false),
                    RpmTotal = table.Column<decimal>(type: "numeric", nullable: false),
                    RpmSamples = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_production_hourly_summaries", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_production_hourly_summaries_BucketStart",
                table: "production_hourly_summaries",
                column: "BucketStart");

            migrationBuilder.CreateIndex(
                name: "IX_production_hourly_summaries_BucketStart_MachineId_WorkOrder",
                table: "production_hourly_summaries",
                columns: new[] { "BucketStart", "MachineId", "WorkOrder" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_production_hourly_summaries_MachineId_BucketStart",
                table: "production_hourly_summaries",
                columns: new[] { "MachineId", "BucketStart" });

            migrationBuilder.Sql("""
                INSERT INTO production_hourly_summaries
                    ("BucketStart", "MachineId", "WorkOrder", "PassAttempts", "FailAttempts",
                     "Output", "CycleTimeTotalSeconds", "CycleTimeSamples", "RpmTotal", "RpmSamples", "UpdatedAt")
                SELECT
                    date_trunc('hour', "ResultAt" AT TIME ZONE 'Asia/Bangkok') AT TIME ZONE 'Asia/Bangkok',
                    "MachineId", "WorkOrder",
                    COUNT(*) FILTER (WHERE "Result" = 'PASS')::integer,
                    COUNT(*) FILTER (WHERE "Result" = 'FAIL')::integer,
                    0, COALESCE(SUM("CycleTimeSeconds"), 0), COUNT("CycleTimeSeconds")::integer,
                    COALESCE(SUM("RPM_Ref"), 0), COUNT("RPM_Ref")::integer, NOW()
                FROM balance_result_events
                GROUP BY 1, "MachineId", "WorkOrder";

                INSERT INTO production_hourly_summaries
                    ("BucketStart", "MachineId", "WorkOrder", "PassAttempts", "FailAttempts",
                     "Output", "CycleTimeTotalSeconds", "CycleTimeSamples", "RpmTotal", "RpmSamples", "UpdatedAt")
                SELECT
                    date_trunc('hour', "ResultAt" AT TIME ZONE 'Asia/Bangkok') AT TIME ZONE 'Asia/Bangkok',
                    "MachineId", "WorkOrder", 0, 0, COUNT(*)::integer, 0, 0, 0, 0, NOW()
                FROM serial_latest_results
                WHERE "Result" = 'PASS'
                GROUP BY 1, "MachineId", "WorkOrder"
                ON CONFLICT ("BucketStart", "MachineId", "WorkOrder") DO UPDATE
                SET "Output" = EXCLUDED."Output";
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "production_hourly_summaries");

        }
    }
}
