using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261219160000_ManualOrderClosure")]
public sealed class ManualOrderClosure : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        SET LOCAL lock_timeout='3s';
        ALTER TABLE mes_delivery DROP CONSTRAINT ck_mes_delivery_state, ADD CONSTRAINT ck_mes_delivery_state CHECK(state BETWEEN 1 AND 16);
        ALTER TABLE mes_delivery_history DROP CONSTRAINT ck_mes_delivery_history_state, ADD CONSTRAINT ck_mes_delivery_history_state CHECK(state BETWEEN 1 AND 16);
        CREATE OR REPLACE FUNCTION mes_delivery_state_code(text) RETURNS smallint LANGUAGE sql IMMUTABLE STRICT
        AS $$ SELECT (CASE $1 WHEN 'QUEUED' THEN 1 WHEN 'WAITING_PROFILE' THEN 2 WHEN 'SENDING' THEN 3 WHEN 'VERIFYING_GROUP' THEN 4 WHEN 'GROUP_NOT_FOUND' THEN 5 WHEN 'SEND_FAILED' THEN 6 WHEN 'SENT_PENDING_PROFILE' THEN 7 WHEN 'SENT' THEN 8 WHEN 'WO_FULL' THEN 9 WHEN 'NEEDS_REVIEW' THEN 10 WHEN 'UNVERIFIED' THEN 11 WHEN 'EXCLUDED_NG' THEN 12 WHEN 'MES_FULL' THEN 13 WHEN 'MES_CLOSED' THEN 14 WHEN 'RECOVERED' THEN 15 WHEN 'MANUAL_CANCELLED' THEN 16 END)::smallint $$;
        CREATE OR REPLACE FUNCTION mes_delivery_state_name(smallint) RETURNS text LANGUAGE sql IMMUTABLE STRICT
        AS $$ SELECT CASE $1 WHEN 1 THEN 'QUEUED' WHEN 2 THEN 'WAITING_PROFILE' WHEN 3 THEN 'SENDING' WHEN 4 THEN 'VERIFYING_GROUP' WHEN 5 THEN 'GROUP_NOT_FOUND' WHEN 6 THEN 'SEND_FAILED' WHEN 7 THEN 'SENT_PENDING_PROFILE' WHEN 8 THEN 'SENT' WHEN 9 THEN 'WO_FULL' WHEN 10 THEN 'NEEDS_REVIEW' WHEN 11 THEN 'UNVERIFIED' WHEN 12 THEN 'EXCLUDED_NG' WHEN 13 THEN 'MES_FULL' WHEN 14 THEN 'MES_CLOSED' WHEN 15 THEN 'RECOVERED' WHEN 16 THEN 'MANUAL_CANCELLED' END $$;
        -- A cancelled delivery cannot be claimed again, including by a stale retry.
        CREATE FUNCTION prevent_cancelled_delivery_retry() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN RETURN NULL; END $$;
        CREATE TRIGGER prevent_cancelled_delivery_retry BEFORE UPDATE ON mes_delivery
            FOR EACH ROW WHEN (OLD.state=16) EXECUTE FUNCTION prevent_cancelled_delivery_retry();
        -- Optional local test-mode installations protect old test results from updates.
        -- Only allow the terminal cancellation transition for those rows.
        DO $$
        BEGIN
          IF EXISTS(SELECT FROM pg_trigger WHERE tgrelid='mes_delivery'::regclass AND tgname='protect_mes_test_result') THEN
            CREATE OR REPLACE TRIGGER protect_mes_test_result BEFORE UPDATE ON mes_delivery
              FOR EACH ROW WHEN (OLD.test_excluded AND NEW.state<>16) EXECUTE FUNCTION protect_mes_test_result();
          END IF;
        END $$;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DO $$
        BEGIN
          IF EXISTS(SELECT FROM mes_delivery WHERE state=16) OR EXISTS(SELECT FROM mes_delivery_history WHERE state=16)
          THEN RAISE EXCEPTION 'Manual cancellation history must be preserved.'; END IF;
          IF EXISTS(SELECT FROM pg_trigger WHERE tgrelid='mes_delivery'::regclass AND tgname='protect_mes_test_result') THEN
            CREATE OR REPLACE TRIGGER protect_mes_test_result BEFORE UPDATE ON mes_delivery
              FOR EACH ROW WHEN (OLD.test_excluded) EXECUTE FUNCTION protect_mes_test_result();
          END IF;
        END $$;
        DROP TRIGGER prevent_cancelled_delivery_retry ON mes_delivery;
        DROP FUNCTION prevent_cancelled_delivery_retry();
        ALTER TABLE mes_delivery DROP CONSTRAINT ck_mes_delivery_state, ADD CONSTRAINT ck_mes_delivery_state CHECK(state BETWEEN 1 AND 15);
        ALTER TABLE mes_delivery_history DROP CONSTRAINT ck_mes_delivery_history_state, ADD CONSTRAINT ck_mes_delivery_history_state CHECK(state BETWEEN 1 AND 15);
        CREATE OR REPLACE FUNCTION mes_delivery_state_code(text) RETURNS smallint LANGUAGE sql IMMUTABLE STRICT
        AS $$ SELECT (CASE $1 WHEN 'QUEUED' THEN 1 WHEN 'WAITING_PROFILE' THEN 2 WHEN 'SENDING' THEN 3 WHEN 'VERIFYING_GROUP' THEN 4 WHEN 'GROUP_NOT_FOUND' THEN 5 WHEN 'SEND_FAILED' THEN 6 WHEN 'SENT_PENDING_PROFILE' THEN 7 WHEN 'SENT' THEN 8 WHEN 'WO_FULL' THEN 9 WHEN 'NEEDS_REVIEW' THEN 10 WHEN 'UNVERIFIED' THEN 11 WHEN 'EXCLUDED_NG' THEN 12 WHEN 'MES_FULL' THEN 13 WHEN 'MES_CLOSED' THEN 14 WHEN 'RECOVERED' THEN 15 END)::smallint $$;
        CREATE OR REPLACE FUNCTION mes_delivery_state_name(smallint) RETURNS text LANGUAGE sql IMMUTABLE STRICT
        AS $$ SELECT CASE $1 WHEN 1 THEN 'QUEUED' WHEN 2 THEN 'WAITING_PROFILE' WHEN 3 THEN 'SENDING' WHEN 4 THEN 'VERIFYING_GROUP' WHEN 5 THEN 'GROUP_NOT_FOUND' WHEN 6 THEN 'SEND_FAILED' WHEN 7 THEN 'SENT_PENDING_PROFILE' WHEN 8 THEN 'SENT' WHEN 9 THEN 'WO_FULL' WHEN 10 THEN 'NEEDS_REVIEW' WHEN 11 THEN 'UNVERIFIED' WHEN 12 THEN 'EXCLUDED_NG' WHEN 13 THEN 'MES_FULL' WHEN 14 THEN 'MES_CLOSED' WHEN 15 THEN 'RECOVERED' END $$;
        """);
}