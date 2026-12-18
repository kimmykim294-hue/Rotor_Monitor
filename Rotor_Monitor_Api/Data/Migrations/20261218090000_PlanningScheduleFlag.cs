using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261218090000_PlanningScheduleFlag")]
public sealed class PlanningScheduleFlag : Migration
{
    protected override void Up(MigrationBuilder migration)
    {
        migration.Sql("""ALTER TABLE planning_schedules ADD COLUMN "Flag" smallint;""");
        SetStatuses(migration, true);
    }

    protected override void Down(MigrationBuilder migration)
    {
        migration.Sql("""
            UPDATE planning_schedules SET "PreparationStatus"='NEEDS_REVIEW' WHERE "PreparationStatus"='CLOSED';
            ALTER TABLE planning_schedules DROP COLUMN "Flag";
            """);
        SetStatuses(migration, false);
    }

    private static void SetStatuses(MigrationBuilder migration, bool includeClosed)
    {
        var closed = includeClosed ? ",'CLOSED'" : "";
        migration.Sql($"""
            ALTER TABLE planning_schedules DROP CONSTRAINT ck_planning_preparation_status;
            ALTER TABLE planning_schedules ADD CONSTRAINT ck_planning_preparation_status
                CHECK ("PreparationStatus" IN ('WAITING_TARGET','PARTS_READY','DISCOVERED','PREPARING',
                    'READY','OVERDUE_WAITING','AUTH_REQUIRED','RETRY_PENDING','NEEDS_REVIEW',
                    'WORK_NOT_OPENED','EXPIRED_UNUSED'{closed}));
            """);
    }
}
