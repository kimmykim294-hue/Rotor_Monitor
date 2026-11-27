using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddTestFailProductionResults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CurrentTestFailQty",
                table: "work_orders",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "TestFailAttemptQty",
                table: "work_orders",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "TestFailAttempts",
                table: "work_order_shift_summaries",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "CurrentTestFailQty",
                table: "work_order_process_summaries",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "TestFailAttemptQty",
                table: "work_order_process_summaries",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "TestFailAttempts",
                table: "production_hourly_summaries",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "TestFailAttempts",
                table: "production_daily_summaries",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "TestFailAttempts",
                table: "machine_production_runs",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CurrentTestFailQty",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "TestFailAttemptQty",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "TestFailAttempts",
                table: "work_order_shift_summaries");

            migrationBuilder.DropColumn(
                name: "CurrentTestFailQty",
                table: "work_order_process_summaries");

            migrationBuilder.DropColumn(
                name: "TestFailAttemptQty",
                table: "work_order_process_summaries");

            migrationBuilder.DropColumn(
                name: "TestFailAttempts",
                table: "production_hourly_summaries");

            migrationBuilder.DropColumn(
                name: "TestFailAttempts",
                table: "production_daily_summaries");

            migrationBuilder.DropColumn(
                name: "TestFailAttempts",
                table: "machine_production_runs");
        }
    }
}
