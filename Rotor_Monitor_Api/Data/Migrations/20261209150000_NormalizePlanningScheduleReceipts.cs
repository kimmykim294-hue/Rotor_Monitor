using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261209150000_NormalizePlanningScheduleReceipts")]
public sealed class NormalizePlanningScheduleReceipts : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE planning_schedule_receipts
            ADD COLUMN IF NOT EXISTS "WorkOrderRefId" bigint NULL,
            ADD COLUMN IF NOT EXISTS "RevisionFingerprint" bytea NULL;

        UPDATE planning_schedule_receipts r
        SET "WorkOrderRefId"=w."Id"
        FROM work_orders w
        WHERE r."WorkOrderRefId" IS NULL AND w."WorkOrderNumber"=r."WorkOrderNumber";

        DO $block$
        DECLARE outcome_type text;
        BEGIN
            SELECT data_type INTO outcome_type FROM information_schema.columns
            WHERE table_schema='public' AND table_name='planning_schedule_receipts' AND column_name='Outcome';
            IF outcome_type <> 'smallint' THEN
                ALTER TABLE planning_schedule_receipts ALTER COLUMN "Outcome" TYPE smallint USING
                    CASE "Outcome"::text
                        WHEN 'CONSUMED' THEN 1
                        WHEN 'EXPIRED_UNUSED' THEN 2
                        WHEN 'EXPIRED_INCOMPLETE' THEN 3
                        ELSE 2
                    END;
            END IF;
        END $block$;

        -- Existing receipts predate revision fingerprints. A deterministic 32-byte
        -- tombstone is sufficient: SourceUpdatedAt still prevents an unchanged sync
        -- from reopening the schedule, while a later real revision replaces it.
        UPDATE planning_schedule_receipts
        SET "RevisionFingerprint"=decode(md5("SourceScheduleId"::text || ':' || "SourceUpdatedAt"::text) ||
            md5("WorkOrderNumber" || ':' || "SourceUpdatedAt"::text),'hex')
        WHERE "RevisionFingerprint" IS NULL;
        ALTER TABLE planning_schedule_receipts ALTER COLUMN "RevisionFingerprint" SET NOT NULL;

        DO $block$
        BEGIN
            IF NOT EXISTS (SELECT 1 FROM pg_constraint
                WHERE conname='FK_planning_schedule_receipts_work_orders_WorkOrderRefId') THEN
                ALTER TABLE planning_schedule_receipts ADD CONSTRAINT
                    "FK_planning_schedule_receipts_work_orders_WorkOrderRefId"
                    FOREIGN KEY ("WorkOrderRefId") REFERENCES work_orders("Id") ON DELETE SET NULL;
            END IF;
        END $block$;
        CREATE INDEX IF NOT EXISTS "IX_planning_schedule_receipts_WorkOrderRefId"
            ON planning_schedule_receipts("WorkOrderRefId");

        ALTER TABLE planning_schedule_receipts
            DROP COLUMN IF EXISTS "Model",
            DROP COLUMN IF EXISTS "LineCode",
            DROP COLUMN IF EXISTS "RouteCode",
            DROP COLUMN IF EXISTS "DpsStartDate";
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE planning_schedule_receipts
            ADD COLUMN IF NOT EXISTS "Model" varchar(200) NOT NULL DEFAULT '',
            ADD COLUMN IF NOT EXISTS "LineCode" varchar(100) NOT NULL DEFAULT '',
            ADD COLUMN IF NOT EXISTS "RouteCode" varchar(100) NULL,
            ADD COLUMN IF NOT EXISTS "DpsStartDate" timestamptz NOT NULL DEFAULT '-infinity';
        ALTER TABLE planning_schedule_receipts DROP CONSTRAINT IF EXISTS
            "FK_planning_schedule_receipts_work_orders_WorkOrderRefId";
        DROP INDEX IF EXISTS "IX_planning_schedule_receipts_WorkOrderRefId";
        ALTER TABLE planning_schedule_receipts DROP COLUMN IF EXISTS "WorkOrderRefId";
        ALTER TABLE planning_schedule_receipts DROP COLUMN IF EXISTS "RevisionFingerprint";
        ALTER TABLE planning_schedule_receipts ALTER COLUMN "Outcome" TYPE varchar(30) USING
            CASE "Outcome" WHEN 1 THEN 'CONSUMED' WHEN 2 THEN 'EXPIRED_UNUSED'
                WHEN 3 THEN 'EXPIRED_INCOMPLETE' ELSE 'EXPIRED_UNUSED' END;
        """);
}
