using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class UseMachineReferenceAsStateKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_machine_states",
                table: "machine_states");

            migrationBuilder.DropIndex(
                name: "IX_machine_states_MachineRefId",
                table: "machine_states");

            migrationBuilder.DropColumn(
                name: "Id",
                table: "machine_states");

            migrationBuilder.AddPrimaryKey(
                name: "PK_machine_states",
                table: "machine_states",
                column: "MachineRefId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_machine_states",
                table: "machine_states");

            migrationBuilder.AddColumn<long>(
                name: "Id",
                table: "machine_states",
                type: "bigint",
                nullable: false,
                defaultValue: 0L)
                .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn);

            migrationBuilder.AddPrimaryKey(
                name: "PK_machine_states",
                table: "machine_states",
                column: "Id");

            migrationBuilder.CreateIndex(
                name: "IX_machine_states_MachineRefId",
                table: "machine_states",
                column: "MachineRefId");
        }
    }
}
