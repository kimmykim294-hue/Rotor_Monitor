using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261112000200_IndexMachineStatusTrackingStart")]
public class IndexMachineStatusTrackingStart : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE INDEX ix_status_spans_tracking_start ON machine_status_spans ("MachineId","ProcessType","StartAt");
        """);
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("DROP INDEX ix_status_spans_tracking_start;");
}
