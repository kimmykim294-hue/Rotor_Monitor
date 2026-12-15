using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class RemoveVibrationMeasurements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Vib1",
                table: "balance_result_details");

            migrationBuilder.DropColumn(
                name: "Vib2",
                table: "balance_result_details");

            migrationBuilder.DropColumn(
                name: "Vib_p1",
                table: "balance_result_details");

            migrationBuilder.DropColumn(
                name: "Vib_p2",
                table: "balance_result_details");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "Vib1",
                table: "balance_result_details",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Vib2",
                table: "balance_result_details",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Vib_p1",
                table: "balance_result_details",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Vib_p2",
                table: "balance_result_details",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);
        }
    }
}
