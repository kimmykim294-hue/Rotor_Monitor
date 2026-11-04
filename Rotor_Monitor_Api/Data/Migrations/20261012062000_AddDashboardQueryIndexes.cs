using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261012062000_AddDashboardQueryIndexes")]
public sealed class AddDashboardQueryIndexes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_balance_result_events_ResultAt",
            table: "balance_result_events",
            column: "ResultAt");

        migrationBuilder.CreateIndex(
            name: "IX_balance_result_events_Result_ResultAt",
            table: "balance_result_events",
            columns: new[] { "Result", "ResultAt" });

        migrationBuilder.CreateIndex(
            name: "IX_balance_result_events_Shift_ResultAt",
            table: "balance_result_events",
            columns: new[] { "Shift", "ResultAt" });

        migrationBuilder.CreateIndex(
            name: "IX_balance_result_events_SerialNumber",
            table: "balance_result_events",
            column: "SerialNumber");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: "IX_balance_result_events_ResultAt", table: "balance_result_events");
        migrationBuilder.DropIndex(name: "IX_balance_result_events_Result_ResultAt", table: "balance_result_events");
        migrationBuilder.DropIndex(name: "IX_balance_result_events_Shift_ResultAt", table: "balance_result_events");
        migrationBuilder.DropIndex(name: "IX_balance_result_events_SerialNumber", table: "balance_result_events");
    }
}
