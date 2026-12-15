using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261214160000_AddMesVerificationChecks")]
public sealed class AddMesVerificationChecks : Migration
{
    protected override void Up(MigrationBuilder migration) =>
        migration.Sql("ALTER TABLE mes_wo_attempt ADD COLUMN verification_checks integer NOT NULL DEFAULT 0;");

    protected override void Down(MigrationBuilder migration) =>
        migration.Sql("ALTER TABLE mes_wo_attempt DROP COLUMN verification_checks;");
}
