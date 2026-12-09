using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261205160000_StorePartTargetLookupStatusAsSmallint")]
public sealed class StorePartTargetLookupStatusAsSmallint : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        DROP INDEX ix_part_targets_pending;
        ALTER TABLE work_order_part_targets ALTER COLUMN lookup_status DROP DEFAULT;
        ALTER TABLE work_order_part_targets ALTER COLUMN lookup_status TYPE smallint USING
            CASE lookup_status WHEN 'PENDING' THEN 1 WHEN 'READY' THEN 2 WHEN 'NEEDS_REVIEW' THEN 3 END;
        ALTER TABLE work_order_part_targets ALTER COLUMN lookup_status SET DEFAULT 1;
        ALTER TABLE work_order_part_targets ADD CONSTRAINT ck_part_target_lookup_status CHECK (lookup_status IN (1,2,3));
        CREATE INDEX ix_part_targets_pending ON work_order_part_targets (first_result_at) WHERE lookup_status=1;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP INDEX ix_part_targets_pending;
        ALTER TABLE work_order_part_targets DROP CONSTRAINT ck_part_target_lookup_status;
        ALTER TABLE work_order_part_targets ALTER COLUMN lookup_status DROP DEFAULT;
        ALTER TABLE work_order_part_targets ALTER COLUMN lookup_status TYPE text USING
            CASE lookup_status WHEN 1 THEN 'PENDING' WHEN 2 THEN 'READY' WHEN 3 THEN 'NEEDS_REVIEW' END;
        ALTER TABLE work_order_part_targets ALTER COLUMN lookup_status SET DEFAULT 'PENDING';
        CREATE INDEX ix_part_targets_pending ON work_order_part_targets (first_result_at) WHERE lookup_status='PENDING';
        """);
}
