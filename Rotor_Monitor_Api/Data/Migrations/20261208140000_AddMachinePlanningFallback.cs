using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261208140000_AddMachinePlanningFallback")]
public sealed class AddMachinePlanningFallback : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE planning_schedules ADD COLUMN "SourceType" varchar(30) NOT NULL DEFAULT 'PLANNING';
        ALTER TABLE planning_schedules ADD CONSTRAINT ck_planning_schedule_source_type
            CHECK ("SourceType" IN ('PLANNING','MACHINE_FALLBACK'));
        CREATE INDEX "IX_planning_schedules_SourceType_PreparationStatus"
            ON planning_schedules("SourceType","PreparationStatus","NextRetryAt");
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP INDEX "IX_planning_schedules_SourceType_PreparationStatus";
        ALTER TABLE planning_schedules DROP CONSTRAINT ck_planning_schedule_source_type;
        ALTER TABLE planning_schedules DROP COLUMN "SourceType";
        """);
}
