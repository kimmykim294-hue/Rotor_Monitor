using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddProductionDailySummaries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "production_daily_summaries",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ProductionDate = table.Column<DateTime>(type: "date", nullable: false),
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
                    table.PrimaryKey("PK_production_daily_summaries", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_production_daily_summaries_ProductionDate",
                table: "production_daily_summaries",
                column: "ProductionDate");

            migrationBuilder.CreateIndex(
                name: "IX_production_daily_summaries_ProductionDate_MachineId_WorkOrd~",
                table: "production_daily_summaries",
                columns: new[] { "ProductionDate", "MachineId", "WorkOrder" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "production_daily_summaries");
        }
    }
}
