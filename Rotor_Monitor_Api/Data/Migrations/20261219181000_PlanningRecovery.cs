using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261219181000_PlanningRecovery")]
public sealed class PlanningRecovery : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        SET LOCAL lock_timeout='3s';
        ALTER TABLE planning_sync_runs ADD COLUMN owner_id uuid, ADD COLUMN heartbeat_at timestamptz;
        CREATE VIEW active_mes_holds AS
        SELECT l.*, CASE WHEN l.last_response NOT ILIKE '%MO IS NOT INLINE OR CLOSED%' THEN 'LINE_LOCKED'
                         WHEN p."Flag"=4 THEN 'WO_PAUSED'
                         WHEN p."Flag"=1 THEN 'WO_NOT_OPEN'
                         ELSE 'WAITING_MES_UNLOCK' END AS hold_state
        FROM mes_delivery_locks l
        LEFT JOIN LATERAL (
            SELECT "Flag" FROM planning_schedules WHERE "WorkOrderNumber"=l.wo
            ORDER BY "SourceUpdatedAt" DESC NULLS LAST, "Id" DESC LIMIT 1
        ) p ON true
        WHERE EXISTS(SELECT FROM mes_delivery d WHERE d.wo=l.wo AND d.process=l.process
            AND d.state IN (1,2,3,4,7));
        CREATE INDEX ix_planning_running ON planning_sync_runs (heartbeat_at) WHERE status='RUNNING';
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP VIEW active_mes_holds;
        DROP INDEX ix_planning_running;
        ALTER TABLE planning_sync_runs DROP COLUMN heartbeat_at, DROP COLUMN owner_id;
        """);
}
