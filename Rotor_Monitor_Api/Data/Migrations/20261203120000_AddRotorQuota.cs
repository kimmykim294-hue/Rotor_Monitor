using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261203120000_AddRotorQuota")]
public sealed class AddRotorQuota : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE rotor_quota (
            wo text PRIMARY KEY, plan integer NOT NULL CHECK(plan > 0),
            front_plan integer NOT NULL CHECK(front_plan > 0), rear_plan integer NOT NULL CHECK(rear_plan > 0),
            verified_by text NOT NULL, verified_at timestamptz NOT NULL DEFAULT now()
        );
        CREATE TABLE rotor_quota_piece (
            wo text NOT NULL REFERENCES rotor_quota(wo), barcode text NOT NULL,
            side text NOT NULL CHECK(side IN ('F','R')),
            state text NOT NULL CHECK(state IN ('history','reserved','accepted','unknown','full')),
            PRIMARY KEY (wo, barcode)
        );
        """);
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE rotor_quota_piece; DROP TABLE rotor_quota;");
}
