using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReplaceBalanceMeasurements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MeasurementsJson",
                table: "balance_result_events");

            migrationBuilder.AddColumn<decimal>(
                name: "P1_Phase",
                table: "balance_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "P1_mass",
                table: "balance_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "P2_Phase",
                table: "balance_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "P2_mass",
                table: "balance_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RPM_Max",
                table: "balance_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RPM_Min",
                table: "balance_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RPM_Ref",
                table: "balance_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ST_Phase",
                table: "balance_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ST_mass",
                table: "balance_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Vib1",
                table: "balance_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Vib2",
                table: "balance_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Vib_p1",
                table: "balance_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Vib_p2",
                table: "balance_result_events",
                type: "numeric",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "P1_Phase",
                table: "balance_result_events");

            migrationBuilder.DropColumn(
                name: "P1_mass",
                table: "balance_result_events");

            migrationBuilder.DropColumn(
                name: "P2_Phase",
                table: "balance_result_events");

            migrationBuilder.DropColumn(
                name: "P2_mass",
                table: "balance_result_events");

            migrationBuilder.DropColumn(
                name: "RPM_Max",
                table: "balance_result_events");

            migrationBuilder.DropColumn(
                name: "RPM_Min",
                table: "balance_result_events");

            migrationBuilder.DropColumn(
                name: "RPM_Ref",
                table: "balance_result_events");

            migrationBuilder.DropColumn(
                name: "ST_Phase",
                table: "balance_result_events");

            migrationBuilder.DropColumn(
                name: "ST_mass",
                table: "balance_result_events");

            migrationBuilder.DropColumn(
                name: "Vib1",
                table: "balance_result_events");

            migrationBuilder.DropColumn(
                name: "Vib2",
                table: "balance_result_events");

            migrationBuilder.DropColumn(
                name: "Vib_p1",
                table: "balance_result_events");

            migrationBuilder.DropColumn(
                name: "Vib_p2",
                table: "balance_result_events");

            migrationBuilder.AddColumn<string>(
                name: "MeasurementsJson",
                table: "balance_result_events",
                type: "jsonb",
                nullable: false,
                defaultValue: "");
        }
    }
}
