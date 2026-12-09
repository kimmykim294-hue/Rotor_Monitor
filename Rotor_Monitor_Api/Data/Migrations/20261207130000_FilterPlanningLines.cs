using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261207130000_FilterPlanningLines")]
public sealed class FilterPlanningLines : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        DELETE FROM planning_schedules WHERE "LineCode" !~* '^(AMF|AHF|STF)';
        """);

    protected override void Down(MigrationBuilder migration) { }
}
