using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261219093000_RecoveredMesRoute")]
public sealed class RecoveredMesRoute : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        SET LOCAL lock_timeout='3s';
        ALTER TABLE mes_delivery DROP CONSTRAINT ck_mes_delivery_state, ADD CONSTRAINT ck_mes_delivery_state CHECK(state BETWEEN 1 AND 15) NOT VALID;
        ALTER TABLE mes_delivery_history DROP CONSTRAINT ck_mes_delivery_history_state, ADD CONSTRAINT ck_mes_delivery_history_state CHECK(state BETWEEN 1 AND 15) NOT VALID;
        CREATE OR REPLACE FUNCTION mes_delivery_state_code(text) RETURNS smallint LANGUAGE sql IMMUTABLE STRICT
        AS $$ SELECT (CASE $1 WHEN 'QUEUED' THEN 1 WHEN 'WAITING_PROFILE' THEN 2 WHEN 'SENDING' THEN 3 WHEN 'VERIFYING_GROUP' THEN 4 WHEN 'GROUP_NOT_FOUND' THEN 5 WHEN 'SEND_FAILED' THEN 6 WHEN 'SENT_PENDING_PROFILE' THEN 7 WHEN 'SENT' THEN 8 WHEN 'WO_FULL' THEN 9 WHEN 'NEEDS_REVIEW' THEN 10 WHEN 'UNVERIFIED' THEN 11 WHEN 'EXCLUDED_NG' THEN 12 WHEN 'MES_FULL' THEN 13 WHEN 'MES_CLOSED' THEN 14 WHEN 'RECOVERED' THEN 15 END)::smallint $$;
        CREATE OR REPLACE FUNCTION mes_delivery_state_name(smallint) RETURNS text LANGUAGE sql IMMUTABLE STRICT
        AS $$ SELECT CASE $1 WHEN 1 THEN 'QUEUED' WHEN 2 THEN 'WAITING_PROFILE' WHEN 3 THEN 'SENDING' WHEN 4 THEN 'VERIFYING_GROUP' WHEN 5 THEN 'GROUP_NOT_FOUND' WHEN 6 THEN 'SEND_FAILED' WHEN 7 THEN 'SENT_PENDING_PROFILE' WHEN 8 THEN 'SENT' WHEN 9 THEN 'WO_FULL' WHEN 10 THEN 'NEEDS_REVIEW' WHEN 11 THEN 'UNVERIFIED' WHEN 12 THEN 'EXCLUDED_NG' WHEN 13 THEN 'MES_FULL' WHEN 14 THEN 'MES_CLOSED' WHEN 15 THEN 'RECOVERED' END $$;
        CREATE FUNCTION mes_finish_recovered_route(probe bigint) RETURNS void LANGUAGE sql AS $fn$
            UPDATE mes_delivery original SET state=15,updated_at=now(),next_retry_at=NULL,
                detail='Route recovered via ' || e."SerialNumber" || ' at ' || r.group_name ||
                       '. Original serial held without resend. No additional SENT quantity.'
            FROM mes_delivery child
            JOIN production_result_events e ON e."Id"=child.result_id
            JOIN mes_wo_attempt a ON a.result_id=child.result_id AND a.state=mes_attempt_state_code('ACCEPTED')
            JOIN mes_wo_route r ON r.id=a.route_id AND r.verified AND NOT r.rejected
            JOIN mes_wo_plan p ON p.id=r.plan_id
            WHERE original.state=11 AND child.state=8 AND child.result_id=probe
              AND original.destination->>'ReviewProbeId'=child.result_id::text
              AND original.wo=child.wo AND original.process=child.process AND original.result=1 AND child.result=1
              AND original.destination->>'Line'=p.line AND child.destination->>'Line'=p.line
              AND child.destination->>'Group'=r.group_name AND child.destination->>'Station'=r.station
              AND original.destination->>'Group'<>r.group_name AND a.before_quantity IS NOT NULL
              AND EXISTS (SELECT FROM mes_wo_attempt old_attempt JOIN mes_wo_route old_route ON old_route.id=old_attempt.route_id
                  WHERE old_attempt.result_id=original.result_id AND old_route.plan_id=p.id
                    AND old_attempt.state=mes_attempt_state_code('UNKNOWN') AND old_attempt.http_status=200);
        $fn$;
        CREATE FUNCTION mes_after_route_probe() RETURNS trigger LANGUAGE plpgsql AS $fn$
        BEGIN
            IF EXISTS (SELECT FROM mes_delivery d WHERE d.state=11 AND d.wo=NEW.wo
                AND d.process=NEW.process AND d.destination->>'ReviewProbeId'=NEW.result_id::text) THEN
                PERFORM mes_finish_recovered_route(NEW.result_id);
            END IF;
            RETURN NEW;
        END $fn$;
        CREATE TRIGGER mes_route_probe_sent AFTER UPDATE OF state ON mes_delivery
            FOR EACH ROW WHEN (NEW.state=8 AND OLD.state<>8) EXECUTE FUNCTION mes_after_route_probe();
        SELECT mes_finish_recovered_route((destination->>'ReviewProbeId')::bigint)
            FROM mes_delivery WHERE state=11 AND destination->>'ReviewProbeId' ~ '^[0-9]+$';
        ALTER TABLE mes_delivery VALIDATE CONSTRAINT ck_mes_delivery_state;
        ALTER TABLE mes_delivery_history VALIDATE CONSTRAINT ck_mes_delivery_history_state;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP TRIGGER mes_route_probe_sent ON mes_delivery;
        DROP FUNCTION mes_after_route_probe();
        DROP FUNCTION mes_finish_recovered_route(bigint);
        UPDATE mes_delivery SET state=11 WHERE state=15;
        UPDATE mes_delivery_history SET state=11 WHERE state=15;
        ALTER TABLE mes_delivery DROP CONSTRAINT ck_mes_delivery_state, ADD CONSTRAINT ck_mes_delivery_state CHECK(state BETWEEN 1 AND 14);
        ALTER TABLE mes_delivery_history DROP CONSTRAINT ck_mes_delivery_history_state, ADD CONSTRAINT ck_mes_delivery_history_state CHECK(state BETWEEN 1 AND 14);
        CREATE OR REPLACE FUNCTION mes_delivery_state_code(text) RETURNS smallint LANGUAGE sql IMMUTABLE STRICT
        AS $$ SELECT (CASE $1 WHEN 'QUEUED' THEN 1 WHEN 'WAITING_PROFILE' THEN 2 WHEN 'SENDING' THEN 3 WHEN 'VERIFYING_GROUP' THEN 4 WHEN 'GROUP_NOT_FOUND' THEN 5 WHEN 'SEND_FAILED' THEN 6 WHEN 'SENT_PENDING_PROFILE' THEN 7 WHEN 'SENT' THEN 8 WHEN 'WO_FULL' THEN 9 WHEN 'NEEDS_REVIEW' THEN 10 WHEN 'UNVERIFIED' THEN 11 WHEN 'EXCLUDED_NG' THEN 12 WHEN 'MES_FULL' THEN 13 WHEN 'MES_CLOSED' THEN 14 END)::smallint $$;
        CREATE OR REPLACE FUNCTION mes_delivery_state_name(smallint) RETURNS text LANGUAGE sql IMMUTABLE STRICT
        AS $$ SELECT CASE $1 WHEN 1 THEN 'QUEUED' WHEN 2 THEN 'WAITING_PROFILE' WHEN 3 THEN 'SENDING' WHEN 4 THEN 'VERIFYING_GROUP' WHEN 5 THEN 'GROUP_NOT_FOUND' WHEN 6 THEN 'SEND_FAILED' WHEN 7 THEN 'SENT_PENDING_PROFILE' WHEN 8 THEN 'SENT' WHEN 9 THEN 'WO_FULL' WHEN 10 THEN 'NEEDS_REVIEW' WHEN 11 THEN 'UNVERIFIED' WHEN 12 THEN 'EXCLUDED_NG' WHEN 13 THEN 'MES_FULL' WHEN 14 THEN 'MES_CLOSED' END $$;
        """);
}
