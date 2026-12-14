using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261214150000_AddMesAttemptBaseline")]
public sealed class AddMesAttemptBaseline : Migration
{
    protected override void Up(MigrationBuilder migration) =>
        migration.Sql("ALTER TABLE mes_wo_attempt ADD COLUMN before_quantity integer;");

    protected override void Down(MigrationBuilder migration) =>
        migration.Sql("ALTER TABLE mes_wo_attempt DROP COLUMN before_quantity;");
}
