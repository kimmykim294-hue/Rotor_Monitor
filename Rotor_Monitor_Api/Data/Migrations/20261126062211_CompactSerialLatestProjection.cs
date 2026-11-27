using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class CompactSerialLatestProjection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_serial_latest_results_machines_MachineRefId",
                table: "serial_latest_results");

            migrationBuilder.DropIndex(
                name: "IX_serial_latest_results_MachineId_ResultAt",
                table: "serial_latest_results");

            migrationBuilder.DropIndex(
                name: "IX_serial_latest_results_MachineRefId_ResultAt",
                table: "serial_latest_results");

            migrationBuilder.DropColumn(
                name: "AttemptNo",
                table: "serial_latest_results");

            migrationBuilder.DropColumn(
                name: "MachineId",
                table: "serial_latest_results");

            migrationBuilder.DropColumn(
                name: "MachineRefId",
                table: "serial_latest_results");

            migrationBuilder.DropColumn(
                name: "Result",
                table: "serial_latest_results");

            migrationBuilder.DropColumn(
                name: "ResultAt",
                table: "serial_latest_results");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AttemptNo",
                table: "serial_latest_results",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "MachineId",
                table: "serial_latest_results",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "MachineRefId",
                table: "serial_latest_results",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<short>(
                name: "Result",
                table: "serial_latest_results",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ResultAt",
                table: "serial_latest_results",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.Sql("""
                UPDATE serial_latest_results latest SET
                  "AttemptNo"=event."AttemptNo", "MachineId"=event."MachineId",
                  "MachineRefId"=event."MachineRefId", "Result"=event."Result", "ResultAt"=event."ResultAt"
                FROM production_result_events event WHERE event."Id"=latest."ProductionResultEventId";
                ALTER TABLE serial_latest_results ADD CONSTRAINT ck_serial_latest_results_result CHECK ("Result" BETWEEN 1 AND 3);
                """);

            migrationBuilder.CreateIndex(
                name: "IX_serial_latest_results_MachineId_ResultAt",
                table: "serial_latest_results",
                columns: new[] { "MachineId", "ResultAt" });

            migrationBuilder.CreateIndex(
                name: "IX_serial_latest_results_MachineRefId_ResultAt",
                table: "serial_latest_results",
                columns: new[] { "MachineRefId", "ResultAt" });

            migrationBuilder.AddForeignKey(
                name: "FK_serial_latest_results_machines_MachineRefId",
                table: "serial_latest_results",
                column: "MachineRefId",
                principalTable: "machines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
