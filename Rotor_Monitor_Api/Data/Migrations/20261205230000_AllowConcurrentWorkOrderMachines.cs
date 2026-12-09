using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261205230000_AllowConcurrentWorkOrderMachines")]
public sealed class AllowConcurrentWorkOrderMachines : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(NormalizeWorkOrderProjectionReferences.ReferenceProjectionSql);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
        NormalizeWorkOrderProjectionReferences.ReferenceProjectionSql.Replace(
            "INSERT INTO work_order_groups",
            "PERFORM pg_advisory_xact_lock(741903, hashtext(work_order_number));\n            INSERT INTO work_order_groups",
            StringComparison.Ordinal));
}
