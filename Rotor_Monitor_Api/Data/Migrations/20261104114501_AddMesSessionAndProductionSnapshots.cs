using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMesSessionAndProductionSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "MesGroupName",
                table: "work_order_process_summaries",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MesPassQty",
                table: "work_order_process_summaries",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MesSyncError",
                table: "work_order_process_summaries",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "MesSyncedAt",
                table: "work_order_process_summaries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "mes_session_leases",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SessionKeyHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ProtectedSession = table.Column<string>(type: "text", nullable: false),
                    EmployeeId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Plant = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastUsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RevokedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_mes_session_leases", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_mes_session_leases_ExpiresAt_RevokedAt",
                table: "mes_session_leases",
                columns: new[] { "ExpiresAt", "RevokedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_mes_session_leases_SessionKeyHash",
                table: "mes_session_leases",
                column: "SessionKeyHash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "mes_session_leases");

            migrationBuilder.DropColumn(
                name: "MesGroupName",
                table: "work_order_process_summaries");

            migrationBuilder.DropColumn(
                name: "MesPassQty",
                table: "work_order_process_summaries");

            migrationBuilder.DropColumn(
                name: "MesSyncError",
                table: "work_order_process_summaries");

            migrationBuilder.DropColumn(
                name: "MesSyncedAt",
                table: "work_order_process_summaries");
        }
    }
}
