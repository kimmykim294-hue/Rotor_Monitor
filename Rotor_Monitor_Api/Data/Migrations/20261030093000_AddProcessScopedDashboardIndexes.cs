using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261030093000_AddProcessScopedDashboardIndexes")]
public sealed class AddProcessScopedDashboardIndexes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_machines_ProcessType_MachineId",
            table: "machines",
            columns: new[] { "ProcessType", "MachineId" });

        migrationBuilder.CreateIndex(
            name: "IX_machine_states_CurrentWorkOrder_MachineId",
            table: "machine_states",
            columns: new[] { "CurrentWorkOrder", "MachineId" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_machines_ProcessType_MachineId",
            table: "machines");

        migrationBuilder.DropIndex(
            name: "IX_machine_states_CurrentWorkOrder_MachineId",
            table: "machine_states");
    }
}
