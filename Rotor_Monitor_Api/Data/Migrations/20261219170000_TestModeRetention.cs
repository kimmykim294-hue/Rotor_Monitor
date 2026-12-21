using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261219170000_TestModeRetention")]
public sealed class TestModeRetention : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        SET LOCAL lock_timeout='3s';
        ALTER TABLE mes_delivery ADD COLUMN IF NOT EXISTS test_excluded boolean NOT NULL DEFAULT false;
        CREATE OR REPLACE FUNCTION mes_test_exempt(d mes_delivery) RETURNS boolean LANGUAGE sql STABLE AS 'SELECT
          d.state=10 AND d.attempts=0 AND (d.test_excluded OR
          (d.wo LIKE ''SIM-%'' AND COALESCE(d.detail=''SIMULATION - MES disabled'',false)))';
        CREATE OR REPLACE FUNCTION mes_retention_start(order_id bigint, proc smallint, completed timestamptz)
        RETURNS timestamptz LANGUAGE sql STABLE STRICT AS $$
          SELECT greatest(completed, (SELECT max(d.updated_at) FROM mes_delivery d
              WHERE d.wo=w."WorkOrderNumber" AND d.process=proc AND d.state IN (8,13,14)))
          FROM work_orders w WHERE w."Id"=order_id
            AND NOT EXISTS (SELECT FROM mes_delivery_locks l WHERE l.wo=w."WorkOrderNumber" AND l.process=proc)
            AND NOT EXISTS (SELECT FROM mes_delivery d WHERE d.wo=w."WorkOrderNumber" AND d.process=proc
                AND NOT mes_test_exempt(d) AND d.state NOT IN (mes_delivery_state_code('SENT'),mes_delivery_state_code('EXCLUDED_NG'),13,14))
            AND NOT EXISTS (SELECT FROM production_result_events e
                WHERE e."WorkOrderRefId"=order_id AND e."ProcessType"=proc AND e."Disposition"=1
                AND NOT EXISTS (SELECT FROM mes_delivery d WHERE d.result_id=e."Id"
                    AND d.wo=w."WorkOrderNumber" AND d.process=proc
                    AND (mes_test_exempt(d) OR d.state IN (8,13,14) OR
                        (d.result=3 AND d.state=mes_delivery_state_code('EXCLUDED_NG')))))
        $$;

        CREATE OR REPLACE FUNCTION mes_confirmation_received() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            DELETE FROM mes_delivery_locks WHERE wo=NEW.wo AND process=NEW.process AND probe_result_id=NEW.result_id;
            IF NOT EXISTS (SELECT FROM mes_delivery d WHERE wo=NEW.wo AND process=NEW.process AND NOT mes_test_exempt(d)
                AND state NOT IN (mes_delivery_state_code('SENT'),mes_delivery_state_code('EXCLUDED_NG'),13,14)) THEN
                UPDATE work_order_process_summaries s SET "PurgeAfter"=
                    mes_retention_start(s."WorkOrderRefId",s."ProcessType",s."CompletedAt")+s.mes_retention_delay
                FROM work_orders w WHERE w."WorkOrderNumber"=NEW.wo AND s."WorkOrderRefId"=w."Id"
                    AND s."ProcessType"=NEW.process AND s."Status"=2 AND s.mes_retention_delay IS NOT NULL;
            END IF;
            RETURN NEW;
        END $$;
        WITH ready AS MATERIALIZED (
          SELECT s."Id",mes_retention_start(s."WorkOrderRefId",s."ProcessType",s."CompletedAt")
            + greatest(s.mes_retention_delay,interval '2160 hours') AS due
          FROM work_order_process_summaries s JOIN work_orders w ON w."Id"=s."WorkOrderRefId"
          WHERE s."Status"=2 AND s."PurgeAfter" IS NULL AND s.mes_retention_delay IS NOT NULL
            AND EXISTS (SELECT FROM mes_delivery d WHERE d.wo=w."WorkOrderNumber"
                        AND d.process=s."ProcessType" AND mes_test_exempt(d))
        )
        UPDATE work_order_process_summaries s SET "PurgeAfter"=r.due FROM ready r
        WHERE s."Id"=r."Id" AND r.due IS NOT NULL AND s."PurgeAfter" IS NULL AND s."Status"=2;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        CREATE OR REPLACE FUNCTION mes_retention_start(order_id bigint, proc smallint, completed timestamptz)
        RETURNS timestamptz LANGUAGE sql STABLE STRICT AS $$
          SELECT greatest(completed, (SELECT max(d.updated_at) FROM mes_delivery d
              WHERE d.wo=w."WorkOrderNumber" AND d.process=proc AND d.state IN (8,13,14)))
          FROM work_orders w WHERE w."Id"=order_id
            AND NOT EXISTS (SELECT FROM mes_delivery_locks l WHERE l.wo=w."WorkOrderNumber" AND l.process=proc)
            AND NOT EXISTS (SELECT FROM mes_delivery d WHERE d.wo=w."WorkOrderNumber" AND d.process=proc
                AND d.state NOT IN (mes_delivery_state_code('SENT'),mes_delivery_state_code('EXCLUDED_NG'),13,14))
            AND NOT EXISTS (SELECT FROM production_result_events e
                WHERE e."WorkOrderRefId"=order_id AND e."ProcessType"=proc AND e."Disposition"=1
                AND NOT EXISTS (SELECT FROM mes_delivery d WHERE d.result_id=e."Id"
                    AND d.wo=w."WorkOrderNumber" AND d.process=proc
                    AND (d.state IN (8,13,14) OR
                        (d.result=3 AND d.state=mes_delivery_state_code('EXCLUDED_NG')))))
        $$;

        CREATE OR REPLACE FUNCTION mes_confirmation_received() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            DELETE FROM mes_delivery_locks WHERE wo=NEW.wo AND process=NEW.process AND probe_result_id=NEW.result_id;
            IF NOT EXISTS (SELECT FROM mes_delivery WHERE wo=NEW.wo AND process=NEW.process
                AND state NOT IN (mes_delivery_state_code('SENT'),mes_delivery_state_code('EXCLUDED_NG'),13,14)) THEN
                UPDATE work_order_process_summaries s SET "PurgeAfter"=
                    mes_retention_start(s."WorkOrderRefId",s."ProcessType",s."CompletedAt")+s.mes_retention_delay
                FROM work_orders w WHERE w."WorkOrderNumber"=NEW.wo AND s."WorkOrderRefId"=w."Id"
                    AND s."ProcessType"=NEW.process AND s."Status"=2 AND s.mes_retention_delay IS NOT NULL;
            END IF;
            RETURN NEW;
        END $$;
        UPDATE work_order_process_summaries s SET "PurgeAfter"=NULL
        WHERE s."Status"=2 AND s.mes_retention_delay IS NOT NULL
          AND mes_retention_start(s."WorkOrderRefId",s."ProcessType",s."CompletedAt") IS NULL;
        DROP FUNCTION mes_test_exempt(mes_delivery);
        """);
}
