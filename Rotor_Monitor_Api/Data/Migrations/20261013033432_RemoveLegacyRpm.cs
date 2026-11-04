using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class RemoveLegacyRpm : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE balance_result_events
                SET "RPM_Ref" = "Rpm"
                WHERE "RPM_Ref" IS NULL AND "Rpm" IS NOT NULL;
                """);

            migrationBuilder.DropColumn(
                name: "Rpm",
                table: "balance_result_events");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "Rpm",
                table: "balance_result_events",
                type: "numeric",
                nullable: true);
        }
    }
}
