using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261216140000_MonthlyRanking")]
public sealed class MonthlyRanking : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE ranking_rounds (
            id integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            month_start date NOT NULL CHECK (extract(day FROM month_start) = 1),
            process smallint NOT NULL CHECK (process IN (1,2)),
            revision integer NOT NULL CHECK (revision > 0),
            finalized_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            actor text NOT NULL,
            reason varchar(500) NOT NULL,
            UNIQUE(process, month_start, revision)
        );
        CREATE TABLE monthly_rankings (
            round_id integer NOT NULL REFERENCES ranking_rounds(id) ON DELETE RESTRICT,
            place integer NOT NULL CHECK (place > 0),
            output integer NOT NULL CHECK (output >= 0),
            pass_attempts integer NOT NULL CHECK (pass_attempts >= 0),
            material_fail integer NOT NULL CHECK (material_fail >= 0),
            test_fail integer NOT NULL CHECK (test_fail >= 0),
            operator_id varchar(100) NOT NULL,
            PRIMARY KEY(round_id, place),
            UNIQUE(round_id, operator_id)
        );
        """);

    protected override void Down(MigrationBuilder migration) =>
        migration.Sql("DROP TABLE monthly_rankings; DROP TABLE ranking_rounds;");
}
