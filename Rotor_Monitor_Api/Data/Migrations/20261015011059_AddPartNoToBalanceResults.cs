using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPartNoToBalanceResults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PartNo",
                table: "balance_result_events",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PartNo",
                table: "balance_result_events");
        }
    }
}
