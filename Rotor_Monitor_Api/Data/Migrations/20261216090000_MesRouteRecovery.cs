using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261216090000_MesRouteRecovery")]
public sealed class MesRouteRecovery : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE mes_route_recovery (
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            result_id bigint NOT NULL, actor text NOT NULL, reason text NOT NULL,
            draft jsonb NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
            confirmed_at timestamptz, queued integer
        );
        CREATE INDEX ix_recovery_result ON mes_route_recovery(result_id,id DESC);
        ALTER TABLE mes_wo_attempt ADD COLUMN recovery_id bigint REFERENCES mes_route_recovery(id);
        CREATE UNIQUE INDEX ix_recovery_trial ON mes_wo_attempt(recovery_id) WHERE recovery_id IS NOT NULL;

        -- Only terminal routing errors are eligible. Unknown errors stay under review.
        CREATE VIEW mes_fixable_route AS
        SELECT d.result_id,d.wo,d.process,d.updated_at,
               CASE WHEN d.detail LIKE 'Route trial rejected:%' THEN
                   (SELECT r.reason FROM mes_route_recovery r WHERE r.result_id=d.result_id ORDER BY r.id DESC LIMIT 1)
                   ELSE d.detail END AS detail,e."PartNo" AS part,
               e."LineName" AS line,e."SerialNumber" AS barcode
        FROM mes_delivery d JOIN production_result_events e ON e."Id"=d.result_id
        WHERE d.state=mes_delivery_state_code('NEEDS_REVIEW') AND d.next_retry_at IS NULL
          AND d.result IN (1,2) AND e."Disposition"=1
          AND btrim(e."PartNo")<>'' AND btrim(e."LineName")<>''
          AND (d.detail LIKE 'No active catalog group with a usable station on %'
            OR d.detail='No eligible destination remains in the saved delivery plan.'
            OR d.detail='No confirmed destination with remaining quota. Review line groups and retry; no successful quantity was counted.'
            OR d.detail LIKE 'Route trial rejected:%')
          AND NOT EXISTS (SELECT FROM mes_failure_visibility h WHERE h.result_id=d.result_id AND h.restored_at IS NULL)
          AND NOT EXISTS (SELECT FROM mes_wo_attempt a WHERE a.result_id=d.result_id AND
            (a.state<>mes_attempt_state_code('REJECTED') OR a.response ILIKE '%MO IS NOT INLINE OR CLOSED%'));
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP VIEW mes_fixable_route;
        ALTER TABLE mes_wo_attempt DROP COLUMN recovery_id;
        DROP TABLE mes_route_recovery;
        """);
}
