using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class RemoveUnusedProductionIngestionMetadata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_production_result_events_MachineRefId_SourceLogId",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "InlineCkbmId",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "ItemLogId",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "JigIdsJson",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "KpidCkbmId",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "LogDataFilePath",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "PointInspection",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "SourceLogId",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "SubProgram",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "SubProgramVersion",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "TestItemFilePath",
                table: "production_result_events");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "InlineCkbmId",
                table: "production_result_events",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ItemLogId",
                table: "production_result_events",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "JigIdsJson",
                table: "production_result_events",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'[]'::jsonb");

            migrationBuilder.AddColumn<string>(
                name: "KpidCkbmId",
                table: "production_result_events",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LogDataFilePath",
                table: "production_result_events",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PointInspection",
                table: "production_result_events",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceLogId",
                table: "production_result_events",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SubProgram",
                table: "production_result_events",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SubProgramVersion",
                table: "production_result_events",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TestItemFilePath",
                table: "production_result_events",
                type: "text",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_production_result_events_MachineRefId_SourceLogId",
                table: "production_result_events",
                columns: new[] { "MachineRefId", "SourceLogId" },
                unique: true,
                filter: "\"SourceLogId\" IS NOT NULL");
        }
    }
}
