using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261207120000_StagePlanningWithoutTarget")]
public sealed class StagePlanningWithoutTarget : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE planning_schedules
            ADD COLUMN "WorkOrderNumber" varchar(100),
            ADD COLUMN "Model" varchar(200),
            ADD COLUMN "TargetQtySnapshot" integer NOT NULL DEFAULT 0;
        UPDATE planning_schedules p SET "WorkOrderNumber"=w."WorkOrderNumber","Model"=w."Model",
            "TargetQtySnapshot"=w."TargetQty" FROM work_orders w WHERE w."Id"=p."WorkOrderRefId";
        ALTER TABLE planning_schedules
            ALTER COLUMN "WorkOrderNumber" SET NOT NULL,
            ALTER COLUMN "Model" SET NOT NULL,
            ALTER COLUMN "WorkOrderRefId" DROP NOT NULL;
        CREATE UNIQUE INDEX "IX_planning_schedules_WorkOrderNumber" ON planning_schedules("WorkOrderNumber");
        ALTER TABLE planning_schedules DROP CONSTRAINT ck_planning_preparation_status;
        ALTER TABLE planning_schedules ADD CONSTRAINT ck_planning_preparation_status CHECK ("PreparationStatus" IN
            ('WAITING_TARGET','DISCOVERED','PREPARING','READY','AUTH_REQUIRED','RETRY_PENDING','NEEDS_REVIEW'));
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DELETE FROM planning_schedules WHERE "WorkOrderRefId" IS NULL;
        DROP INDEX "IX_planning_schedules_WorkOrderNumber";
        ALTER TABLE planning_schedules DROP CONSTRAINT ck_planning_preparation_status;
        ALTER TABLE planning_schedules ADD CONSTRAINT ck_planning_preparation_status CHECK ("PreparationStatus" IN
            ('DISCOVERED','PREPARING','READY','AUTH_REQUIRED','RETRY_PENDING','NEEDS_REVIEW'));
        ALTER TABLE planning_schedules ALTER COLUMN "WorkOrderRefId" SET NOT NULL;
        ALTER TABLE planning_schedules DROP COLUMN "WorkOrderNumber",DROP COLUMN "Model",DROP COLUMN "TargetQtySnapshot";
        """);
}
