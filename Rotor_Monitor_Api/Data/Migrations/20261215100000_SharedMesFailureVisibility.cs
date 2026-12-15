using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261215100000_SharedMesFailureVisibility")]
public sealed class SharedMesFailureVisibility : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE mes_failure_visibility (
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            result_id bigint NOT NULL REFERENCES mes_delivery(result_id) ON DELETE CASCADE,
            hidden_at timestamptz NOT NULL DEFAULT now(),
            hidden_by text NOT NULL,
            restored_at timestamptz,
            restored_by text
        );
        CREATE UNIQUE INDEX ix_mes_hidden_failure ON mes_failure_visibility(result_id) WHERE restored_at IS NULL;
        CREATE INDEX ix_mes_visibility_history ON mes_failure_visibility(result_id);
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("DROP TABLE mes_failure_visibility;");
}
