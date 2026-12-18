using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261216110000_MesDeliveryLocks")]
public sealed class MesDeliveryLocks : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE mes_delivery_locks (
            wo text NOT NULL REFERENCES work_orders("WorkOrderNumber"),
            process smallint NOT NULL CHECK (process IN (1,2)),
            locked_at timestamptz NOT NULL,
            last_attempt_at timestamptz NOT NULL,
            next_retry_at timestamptz NOT NULL,
            retry_count bigint NOT NULL,
            last_response text NOT NULL,
            probe_result_id bigint,
            PRIMARY KEY (wo,process)
        );

        -- Bangkok observes whole UTC hours. Always advance, even at exactly hh:00.
        CREATE FUNCTION mes_next_hour(timestamptz) RETURNS timestamptz
        LANGUAGE sql IMMUTABLE STRICT AS $$
            SELECT date_trunc('hour', $1, 'UTC') + interval '1 hour'
        $$;

        CREATE INDEX ix_delivery_outstanding ON mes_delivery(wo,process,result_id)
          WHERE state NOT IN (mes_delivery_state_code('SENT'),mes_delivery_state_code('EXCLUDED_NG'));

        CREATE FUNCTION mes_retention_start(order_id bigint, proc smallint, completed timestamptz)
        RETURNS timestamptz LANGUAGE sql STABLE STRICT AS $$
          SELECT greatest(completed, (SELECT max(d.updated_at) FROM mes_delivery d
              WHERE d.wo=w."WorkOrderNumber" AND d.process=proc AND d.state=mes_delivery_state_code('SENT')))
          FROM work_orders w WHERE w."Id"=order_id
            AND NOT EXISTS (SELECT FROM mes_delivery_locks l WHERE l.wo=w."WorkOrderNumber" AND l.process=proc)
            AND NOT EXISTS (SELECT FROM mes_delivery d WHERE d.wo=w."WorkOrderNumber" AND d.process=proc
                AND d.state NOT IN (mes_delivery_state_code('SENT'),mes_delivery_state_code('EXCLUDED_NG')))
            AND NOT EXISTS (SELECT FROM production_result_events e
                WHERE e."WorkOrderRefId"=order_id AND e."ProcessType"=proc AND e."Disposition"=1
                AND NOT EXISTS (SELECT FROM mes_delivery d WHERE d.result_id=e."Id"
                    AND d.wo=w."WorkOrderNumber" AND d.process=proc
                    AND (d.state=mes_delivery_state_code('SENT') OR
                        (d.result=3 AND d.state=mes_delivery_state_code('EXCLUDED_NG')))))
        $$;

        -- Preserve the configured delay when the last confirmation is outstanding.
        ALTER TABLE work_order_process_summaries ADD COLUMN mes_retention_delay interval;
        UPDATE work_order_process_summaries SET mes_retention_delay=greatest(interval '90 days',"PurgeAfter"-"CompletedAt"),
            "PurgeAfter"=mes_retention_start("WorkOrderRefId","ProcessType","CompletedAt")
                + greatest(interval '90 days',"PurgeAfter"-"CompletedAt")
            WHERE "Status"=2 AND "CompletedAt" IS NOT NULL;

        CREATE FUNCTION mes_confirmation_received() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            DELETE FROM mes_delivery_locks WHERE wo=NEW.wo AND process=NEW.process AND probe_result_id=NEW.result_id;
            IF NOT EXISTS (SELECT FROM mes_delivery WHERE wo=NEW.wo AND process=NEW.process
                AND state NOT IN (mes_delivery_state_code('SENT'),mes_delivery_state_code('EXCLUDED_NG'))) THEN
                UPDATE work_order_process_summaries s SET "PurgeAfter"=
                    mes_retention_start(s."WorkOrderRefId",s."ProcessType",s."CompletedAt")+s.mes_retention_delay
                FROM work_orders w WHERE w."WorkOrderNumber"=NEW.wo AND s."WorkOrderRefId"=w."Id"
                    AND s."ProcessType"=NEW.process AND s."Status"=2 AND s.mes_retention_delay IS NOT NULL;
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER mes_delivery_confirmed AFTER UPDATE OF state ON mes_delivery
            FOR EACH ROW WHEN (NEW.state=mes_delivery_state_code('SENT') AND OLD.state IS DISTINCT FROM NEW.state)
            EXECUTE FUNCTION mes_confirmation_received();
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP TRIGGER mes_delivery_confirmed ON mes_delivery;
        DROP FUNCTION mes_confirmation_received();
        DROP FUNCTION mes_retention_start(bigint,smallint,timestamptz);
        ALTER TABLE work_order_process_summaries DROP COLUMN mes_retention_delay;
        DROP INDEX ix_delivery_outstanding;
        DROP FUNCTION mes_next_hour(timestamptz);
        DROP TABLE mes_delivery_locks;
        """);
}
