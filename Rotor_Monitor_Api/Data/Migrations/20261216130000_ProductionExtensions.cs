using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261216130000_ProductionExtensions")]
public sealed class ProductionExtensions : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE work_order_part_progress
            ADD COLUMN additional_qty integer NOT NULL DEFAULT 0 CHECK(additional_qty>=0),
            ADD COLUMN extension_count integer NOT NULL DEFAULT 0 CHECK(extension_count>=0);
        CREATE TABLE work_order_production_extensions (
            work_order_id bigint NOT NULL, process smallint NOT NULL, part_no text NOT NULL,
            extension_no integer NOT NULL CHECK(extension_no>0),
            original_target integer NOT NULL CHECK(original_target>0),
            additional_qty integer NOT NULL CHECK(additional_qty>0),
            allowed_qty integer NOT NULL CHECK(allowed_qty>original_target),
            approved_by_type text NOT NULL CHECK(approved_by_type IN ('MACHINE','ADMIN')),
            approved_by text NOT NULL, approved_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            reason text, request_id uuid NOT NULL UNIQUE,
            PRIMARY KEY(work_order_id,process,part_no,extension_no),
            FOREIGN KEY(work_order_id,process,part_no) REFERENCES work_order_part_progress ON DELETE CASCADE,
            CHECK (approved_by_type='ADMIN' OR extension_no=1)
        );
        ALTER TABLE production_result_events ADD COLUMN extension_no integer CHECK(extension_no>0);
        ALTER TABLE mes_wo_route ADD COLUMN stop_reason text CHECK(stop_reason IN ('MES_FULL','MES_CLOSED')),
            ADD COLUMN stopped_at timestamptz, ADD COLUMN stop_response text;
        CREATE INDEX ix_mes_stopped_group ON mes_wo_route(plan_id,group_name) WHERE stop_reason IS NOT NULL;
        ALTER TABLE mes_delivery DROP CONSTRAINT ck_mes_delivery_state, ADD CONSTRAINT ck_mes_delivery_state CHECK(state BETWEEN 1 AND 14);
        ALTER TABLE mes_delivery_history DROP CONSTRAINT ck_mes_delivery_history_state, ADD CONSTRAINT ck_mes_delivery_history_state CHECK(state BETWEEN 1 AND 14);
        CREATE OR REPLACE FUNCTION mes_delivery_state_code(text) RETURNS smallint LANGUAGE sql IMMUTABLE STRICT
        AS $$ SELECT (CASE $1 WHEN 'QUEUED' THEN 1 WHEN 'WAITING_PROFILE' THEN 2 WHEN 'SENDING' THEN 3 WHEN 'VERIFYING_GROUP' THEN 4 WHEN 'GROUP_NOT_FOUND' THEN 5 WHEN 'SEND_FAILED' THEN 6 WHEN 'SENT_PENDING_PROFILE' THEN 7 WHEN 'SENT' THEN 8 WHEN 'WO_FULL' THEN 9 WHEN 'NEEDS_REVIEW' THEN 10 WHEN 'UNVERIFIED' THEN 11 WHEN 'EXCLUDED_NG' THEN 12 WHEN 'MES_FULL' THEN 13 WHEN 'MES_CLOSED' THEN 14 END)::smallint $$;
        CREATE OR REPLACE FUNCTION mes_delivery_state_name(smallint) RETURNS text LANGUAGE sql IMMUTABLE STRICT
        AS $$ SELECT CASE $1 WHEN 1 THEN 'QUEUED' WHEN 2 THEN 'WAITING_PROFILE' WHEN 3 THEN 'SENDING' WHEN 4 THEN 'VERIFYING_GROUP' WHEN 5 THEN 'GROUP_NOT_FOUND' WHEN 6 THEN 'SEND_FAILED' WHEN 7 THEN 'SENT_PENDING_PROFILE' WHEN 8 THEN 'SENT' WHEN 9 THEN 'WO_FULL' WHEN 10 THEN 'NEEDS_REVIEW' WHEN 11 THEN 'UNVERIFIED' WHEN 12 THEN 'EXCLUDED_NG' WHEN 13 THEN 'MES_FULL' WHEN 14 THEN 'MES_CLOSED' END $$;
        DROP TRIGGER mes_delivery_confirmed ON mes_delivery;
        DROP INDEX ix_delivery_outstanding;
        CREATE INDEX ix_delivery_outstanding ON mes_delivery(wo,process,result_id)
          WHERE state NOT IN (mes_delivery_state_code('SENT'),mes_delivery_state_code('EXCLUDED_NG'),13,14);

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
        CREATE TRIGGER mes_delivery_confirmed AFTER UPDATE OF state ON mes_delivery
            FOR EACH ROW WHEN (NEW.state IN (8,13,14) AND OLD.state IS DISTINCT FROM NEW.state)
            EXECUTE FUNCTION mes_confirmation_received();
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DO $$ BEGIN
            IF EXISTS(SELECT FROM work_order_production_extensions) OR EXISTS(SELECT FROM mes_wo_route WHERE stop_reason IS NOT NULL)
                THEN RAISE EXCEPTION 'Extension or MES stop history exists. Preserve it before downgrade.'; END IF;
        END $$;
        ALTER TABLE mes_delivery DROP CONSTRAINT ck_mes_delivery_state, ADD CONSTRAINT ck_mes_delivery_state CHECK(state BETWEEN 1 AND 12);
        ALTER TABLE mes_delivery_history DROP CONSTRAINT ck_mes_delivery_history_state, ADD CONSTRAINT ck_mes_delivery_history_state CHECK(state BETWEEN 1 AND 12);
        CREATE OR REPLACE FUNCTION mes_delivery_state_code(text) RETURNS smallint LANGUAGE sql IMMUTABLE STRICT
        AS $$ SELECT (CASE $1 WHEN 'QUEUED' THEN 1 WHEN 'WAITING_PROFILE' THEN 2 WHEN 'SENDING' THEN 3 WHEN 'VERIFYING_GROUP' THEN 4 WHEN 'GROUP_NOT_FOUND' THEN 5 WHEN 'SEND_FAILED' THEN 6 WHEN 'SENT_PENDING_PROFILE' THEN 7 WHEN 'SENT' THEN 8 WHEN 'WO_FULL' THEN 9 WHEN 'NEEDS_REVIEW' THEN 10 WHEN 'UNVERIFIED' THEN 11 WHEN 'EXCLUDED_NG' THEN 12 END)::smallint $$;
        CREATE OR REPLACE FUNCTION mes_delivery_state_name(smallint) RETURNS text LANGUAGE sql IMMUTABLE STRICT
        AS $$ SELECT CASE $1 WHEN 1 THEN 'QUEUED' WHEN 2 THEN 'WAITING_PROFILE' WHEN 3 THEN 'SENDING' WHEN 4 THEN 'VERIFYING_GROUP' WHEN 5 THEN 'GROUP_NOT_FOUND' WHEN 6 THEN 'SEND_FAILED' WHEN 7 THEN 'SENT_PENDING_PROFILE' WHEN 8 THEN 'SENT' WHEN 9 THEN 'WO_FULL' WHEN 10 THEN 'NEEDS_REVIEW' WHEN 11 THEN 'UNVERIFIED' WHEN 12 THEN 'EXCLUDED_NG' END $$;
        DROP TRIGGER mes_delivery_confirmed ON mes_delivery;
        DROP INDEX ix_delivery_outstanding;
        CREATE INDEX ix_delivery_outstanding ON mes_delivery(wo,process,result_id)
          WHERE state NOT IN (mes_delivery_state_code('SENT'),mes_delivery_state_code('EXCLUDED_NG'));

        CREATE OR REPLACE FUNCTION mes_retention_start(order_id bigint, proc smallint, completed timestamptz)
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

        CREATE OR REPLACE FUNCTION mes_confirmation_received() RETURNS trigger LANGUAGE plpgsql AS $$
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
        ALTER TABLE mes_wo_route DROP COLUMN stop_reason, DROP COLUMN stopped_at, DROP COLUMN stop_response;
        ALTER TABLE production_result_events DROP COLUMN extension_no;
        DROP TABLE work_order_production_extensions;
        ALTER TABLE work_order_part_progress DROP COLUMN additional_qty, DROP COLUMN extension_count;
        """);
}
