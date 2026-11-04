using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
#pragma warning disable CS0162

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class SplitBalanceResultDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TABLE balance_result_details (
                    "ProductionResultEventId" bigint PRIMARY KEY REFERENCES production_result_events("Id") ON DELETE CASCADE,
                    "P1_mass" numeric NULL, "P1_Phase" numeric NULL,
                    "P2_mass" numeric NULL, "P2_Phase" numeric NULL,
                    "ST_mass" numeric NULL, "ST_Phase" numeric NULL,
                    "Vib1" numeric NULL, "Vib_p1" numeric NULL,
                    "Vib2" numeric NULL, "Vib_p2" numeric NULL,
                    "RPM_Ref" numeric NULL, "RPM_Max" numeric NULL, "RPM_Min" numeric NULL
                );
                INSERT INTO balance_result_details
                    ("ProductionResultEventId", "P1_mass", "P1_Phase", "P2_mass", "P2_Phase",
                     "ST_mass", "ST_Phase", "Vib1", "Vib_p1", "Vib2", "Vib_p2", "RPM_Ref", "RPM_Max", "RPM_Min")
                SELECT "Id", "P1_mass", "P1_Phase", "P2_mass", "P2_Phase",
                       "ST_mass", "ST_Phase", "Vib1", "Vib_p1", "Vib2", "Vib_p2", "RPM_Ref", "RPM_Max", "RPM_Min"
                FROM production_result_events
                WHERE "ProcessType" = 'ACTIVE_BALANCE';
                ALTER TABLE production_result_events
                    DROP COLUMN "P1_mass", DROP COLUMN "P1_Phase", DROP COLUMN "P2_mass", DROP COLUMN "P2_Phase",
                    DROP COLUMN "ST_mass", DROP COLUMN "ST_Phase", DROP COLUMN "Vib1", DROP COLUMN "Vib_p1",
                    DROP COLUMN "Vib2", DROP COLUMN "Vib_p2", DROP COLUMN "RPM_Ref", DROP COLUMN "RPM_Max", DROP COLUMN "RPM_Min";
                """);
            return;
            migrationBuilder.DropColumn(
                name: "P1_Phase",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "P1_mass",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "P2_Phase",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "P2_mass",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "RPM_Max",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "RPM_Min",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "RPM_Ref",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "ST_Phase",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "ST_mass",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "Vib1",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "Vib2",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "Vib_p1",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "Vib_p2",
                table: "production_result_events");

            migrationBuilder.CreateTable(
                name: "balance_result_details",
                columns: table => new
                {
                    ProductionResultEventId = table.Column<long>(type: "bigint", nullable: false),
                    P1_mass = table.Column<decimal>(type: "numeric", nullable: true),
                    P1_Phase = table.Column<decimal>(type: "numeric", nullable: true),
                    P2_mass = table.Column<decimal>(type: "numeric", nullable: true),
                    P2_Phase = table.Column<decimal>(type: "numeric", nullable: true),
                    ST_mass = table.Column<decimal>(type: "numeric", nullable: true),
                    ST_Phase = table.Column<decimal>(type: "numeric", nullable: true),
                    Vib1 = table.Column<decimal>(type: "numeric", nullable: true),
                    Vib_p1 = table.Column<decimal>(type: "numeric", nullable: true),
                    Vib2 = table.Column<decimal>(type: "numeric", nullable: true),
                    Vib_p2 = table.Column<decimal>(type: "numeric", nullable: true),
                    RPM_Ref = table.Column<decimal>(type: "numeric", nullable: true),
                    RPM_Max = table.Column<decimal>(type: "numeric", nullable: true),
                    RPM_Min = table.Column<decimal>(type: "numeric", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_balance_result_details", x => x.ProductionResultEventId);
                    table.ForeignKey(
                        name: "FK_balance_result_details_production_result_events_ProductionR~",
                        column: x => x.ProductionResultEventId,
                        principalTable: "production_result_events",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE production_result_events
                    ADD COLUMN "P1_mass" numeric NULL, ADD COLUMN "P1_Phase" numeric NULL,
                    ADD COLUMN "P2_mass" numeric NULL, ADD COLUMN "P2_Phase" numeric NULL,
                    ADD COLUMN "ST_mass" numeric NULL, ADD COLUMN "ST_Phase" numeric NULL,
                    ADD COLUMN "Vib1" numeric NULL, ADD COLUMN "Vib_p1" numeric NULL,
                    ADD COLUMN "Vib2" numeric NULL, ADD COLUMN "Vib_p2" numeric NULL,
                    ADD COLUMN "RPM_Ref" numeric NULL, ADD COLUMN "RPM_Max" numeric NULL, ADD COLUMN "RPM_Min" numeric NULL;
                UPDATE production_result_events AS e SET
                    "P1_mass"=d."P1_mass", "P1_Phase"=d."P1_Phase", "P2_mass"=d."P2_mass", "P2_Phase"=d."P2_Phase",
                    "ST_mass"=d."ST_mass", "ST_Phase"=d."ST_Phase", "Vib1"=d."Vib1", "Vib_p1"=d."Vib_p1",
                    "Vib2"=d."Vib2", "Vib_p2"=d."Vib_p2", "RPM_Ref"=d."RPM_Ref", "RPM_Max"=d."RPM_Max", "RPM_Min"=d."RPM_Min"
                FROM balance_result_details AS d WHERE e."Id"=d."ProductionResultEventId";
                DROP TABLE balance_result_details;
                """);
            return;
            migrationBuilder.DropTable(
                name: "balance_result_details");

            migrationBuilder.AddColumn<decimal>(
                name: "P1_Phase",
                table: "production_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "P1_mass",
                table: "production_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "P2_Phase",
                table: "production_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "P2_mass",
                table: "production_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RPM_Max",
                table: "production_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RPM_Min",
                table: "production_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RPM_Ref",
                table: "production_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ST_Phase",
                table: "production_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ST_mass",
                table: "production_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Vib1",
                table: "production_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Vib2",
                table: "production_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Vib_p1",
                table: "production_result_events",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Vib_p2",
                table: "production_result_events",
                type: "numeric",
                nullable: true);
        }
    }
}
