using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261221090000_ProductionArchive")]
public sealed class ProductionArchive : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        SET LOCAL lock_timeout='3s';
        DO $$ BEGIN
          IF NOT pg_try_advisory_xact_lock(741906,1) OR EXISTS (
              SELECT FROM work_order_process_summaries WHERE "Status"=3 AND "DetailRetentionCompletedAt" IS NULL
          ) THEN RAISE EXCEPTION 'Finish existing retention batches before migrating'; END IF;
        END $$;
        ALTER TABLE work_order_process_summaries ADD COLUMN archive_chunks integer,
            ADD COLUMN archive_next integer NOT NULL DEFAULT 1;
        UPDATE work_order_process_summaries SET mes_retention_delay=NULL,
            "PurgeAfter"=(("CompletedAt" AT TIME ZONE 'Asia/Bangkok')+interval '2 months') AT TIME ZONE 'Asia/Bangkok'
        WHERE "Status"=2 AND "CompletedAt" IS NOT NULL;
        CREATE TABLE production_archive_chunks (
            summary_id bigint NOT NULL REFERENCES work_order_process_summaries("Id") ON DELETE CASCADE,
            chunk_no integer NOT NULL CHECK(chunk_no >= 0),
            row_count integer NOT NULL CHECK(row_count BETWEEN 0 AND 1000),
            raw_size integer NOT NULL CHECK(raw_size BETWEEN 1 AND 67108864),
            format_version smallint NOT NULL DEFAULT 1,
            checksum bytea NOT NULL CHECK(octet_length(checksum)=32),
            payload bytea NOT NULL,
            PRIMARY KEY(summary_id,chunk_no)
        );
        ALTER TABLE production_archive_chunks ALTER COLUMN payload SET STORAGE EXTERNAL;
        -- Older API instances must not run their destructive daily-only archive during rollout.
        CREATE FUNCTION guard_production_archive() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF NEW."Status"=2 AND NEW."CompletedAt" IS NOT NULL THEN
            NEW.mes_retention_delay := NULL;
            NEW."PurgeAfter" := ((NEW."CompletedAt" AT TIME ZONE 'Asia/Bangkok')+interval '2 months') AT TIME ZONE 'Asia/Bangkok';
          ELSIF NEW."Status"=3 AND OLD."Status"=2 AND NEW.archive_chunks IS NULL THEN
            RAISE EXCEPTION 'Cannot archive a completed process without verified chunks';
          END IF;
          RETURN NEW;
        END $$;
        CREATE TRIGGER require_production_archive BEFORE UPDATE OF "Status","CompletedAt","PurgeAfter"
          ON work_order_process_summaries FOR EACH ROW EXECUTE FUNCTION guard_production_archive();
        CREATE INDEX ix_archive_completed ON work_order_process_summaries ("CompletedAt","Id") WHERE "Status"=2;

        -- Only legacy daily rows, or days with no retained hourly projection, contribute to rollups.
        CREATE VIEW production_daily_fallback AS
        SELECT d.* FROM production_daily_summaries d
        WHERE NOT EXISTS (
            SELECT FROM production_hourly_summaries h
            WHERE h."WorkOrderRefId"=d."WorkOrderRefId" AND h."ProcessType"=d."ProcessType"
              AND h."MachineRefId"=d."MachineRefId"
              AND h."BucketStart">=(d."ProductionDate"::timestamp AT TIME ZONE 'Asia/Bangkok')
              AND h."BucketStart"<((d."ProductionDate"+1)::timestamp AT TIME ZONE 'Asia/Bangkok')
        );
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DO $$ BEGIN
          IF EXISTS(SELECT FROM production_archive_chunks) THEN
            RAISE EXCEPTION 'Restore archived detail before rolling back the archive schema';
          END IF;
        END $$;
        DROP TRIGGER require_production_archive ON work_order_process_summaries;
        DROP FUNCTION guard_production_archive();
        DROP VIEW production_daily_fallback;
        DROP INDEX ix_archive_completed;
        DROP TABLE production_archive_chunks;
        ALTER TABLE work_order_process_summaries DROP COLUMN archive_chunks, DROP COLUMN archive_next;
        """);
}
