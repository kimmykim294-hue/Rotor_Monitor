using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261207140000_AddPlanningStagedPartTargets")]
public sealed class AddPlanningStagedPartTargets : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE planning_schedule_part_targets (
            planning_schedule_id bigint NOT NULL REFERENCES planning_schedules("Id") ON DELETE CASCADE,
            part_no varchar(100) NOT NULL,
            plan_qty integer NOT NULL CHECK (plan_qty >= 0),
            resolved_at timestamptz NOT NULL,
            PRIMARY KEY(planning_schedule_id,part_no)
        );
        ALTER TABLE planning_schedules DROP CONSTRAINT ck_planning_preparation_status;
        ALTER TABLE planning_schedules ADD CONSTRAINT ck_planning_preparation_status CHECK ("PreparationStatus" IN
            ('WAITING_TARGET','PARTS_READY','DISCOVERED','PREPARING','READY','AUTH_REQUIRED','RETRY_PENDING','NEEDS_REVIEW'));
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        UPDATE planning_schedules SET "PreparationStatus"='WAITING_TARGET' WHERE "PreparationStatus"='PARTS_READY';
        ALTER TABLE planning_schedules DROP CONSTRAINT ck_planning_preparation_status;
        ALTER TABLE planning_schedules ADD CONSTRAINT ck_planning_preparation_status CHECK ("PreparationStatus" IN
            ('WAITING_TARGET','DISCOVERED','PREPARING','READY','AUTH_REQUIRED','RETRY_PENDING','NEEDS_REVIEW'));
        DROP TABLE planning_schedule_part_targets;
        """);
}
