using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261218160000_MesFlowHealth")]
public sealed class MesFlowHealth : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        -- Block delivery mutations during the initial snapshot, while allowing readers.
        LOCK TABLE mes_delivery,mes_wo_attempt IN SHARE ROW EXCLUSIVE MODE;
        CREATE INDEX ix_mes_work_ready ON mes_delivery(wo,process,received_at,result_id)
            WHERE state IN (1,2,3,4,5,6,7,10);
        CREATE INDEX ix_mes_sent_recent ON mes_delivery(updated_at) WHERE state=8;
        CREATE INDEX ix_mes_incoming_recent ON mes_delivery(received_at) WHERE state<>12;
        CREATE INDEX ix_mes_unverified ON mes_delivery(updated_at) WHERE state=11;

        -- A piece can appear in both the delivery and the current attempt.
        -- Use one entry per result and group, plus one total (empty group).
        CREATE VIEW mes_usage_source AS
        SELECT d.result_id,d.wo,d.process,
            CASE WHEN e."Id" IS NULL THEN h.part ELSE e."PartNo" END AS part,g.group_name
        FROM mes_delivery d
        LEFT JOIN production_result_events e ON e."Id"=d.result_id
        LEFT JOIN mes_delivery_history h ON e."Id" IS NULL AND h.result_id=d.result_id AND h.barcode IS NOT NULL
        CROSS JOIN LATERAL (
            SELECT ''::text AS group_name UNION ALL
            SELECT item->>'Group' FROM jsonb_array_elements(CASE WHEN jsonb_typeof(d.destination)='array'
                THEN d.destination ELSE jsonb_build_array(d.destination) END) item
        ) g WHERE d.state=8 AND g.group_name IS NOT NULL
        UNION ALL
        SELECT a.result_id,w."WorkOrderNumber",p.process,p.part,g.group_name
        FROM mes_wo_attempt a JOIN mes_wo_route r ON r.id=a.route_id
        JOIN mes_wo_plan p ON p.id=r.plan_id JOIN work_orders w ON w."Id"=p.work_order_id
        CROSS JOIN LATERAL (VALUES (''::text),(r.group_name)) g(group_name)
        WHERE a.state<>mes_attempt_state_code('REJECTED');

        CREATE TABLE mes_usage_entry (
            result_id bigint NOT NULL, wo text NOT NULL, process smallint NOT NULL,
            part text NOT NULL, group_name text NOT NULL,
            PRIMARY KEY(result_id,wo,process,part,group_name));
        CREATE TABLE mes_usage_count (
            wo text NOT NULL, process smallint NOT NULL, part text NOT NULL, group_name text NOT NULL,
            qty bigint NOT NULL CHECK(qty>=0), PRIMARY KEY(wo,process,part,group_name));
        INSERT INTO mes_usage_entry SELECT DISTINCT * FROM mes_usage_source WHERE part IS NOT NULL;
        INSERT INTO mes_usage_count SELECT wo,process,part,group_name,count(*) FROM mes_usage_entry GROUP BY 1,2,3,4;

        CREATE FUNCTION mes_count_entry() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF TG_OP='DELETE' THEN
                UPDATE mes_usage_count SET qty=qty-1 WHERE wo=OLD.wo AND process=OLD.process
                    AND part=OLD.part AND group_name=OLD.group_name;
            ELSE
                INSERT INTO mes_usage_count VALUES(NEW.wo,NEW.process,NEW.part,NEW.group_name,1)
                    ON CONFLICT(wo,process,part,group_name) DO UPDATE SET qty=mes_usage_count.qty+1;
            END IF;
            RETURN NULL;
        END $$;
        CREATE TRIGGER mes_count_entry AFTER INSERT OR DELETE ON mes_usage_entry
            FOR EACH ROW EXECUTE FUNCTION mes_count_entry();

        CREATE FUNCTION mes_refresh_usage() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE rid bigint;
        BEGIN
            IF TG_OP='DELETE' THEN rid:=OLD.result_id; ELSE rid:=NEW.result_id; END IF;
            IF TG_TABLE_NAME='mes_delivery' THEN
                IF TG_OP='UPDATE' AND OLD.state<>8 AND NEW.state<>8 THEN RETURN NULL; END IF;
                IF TG_OP='INSERT' AND NEW.state<>8 THEN RETURN NULL; END IF;
            ELSIF TG_OP='UPDATE' THEN
                IF OLD.route_id=NEW.route_id AND (OLD.state=mes_attempt_state_code('REJECTED')) =
                    (NEW.state=mes_attempt_state_code('REJECTED')) THEN RETURN NULL; END IF;
            END IF;
            WITH current_usage AS MATERIALIZED (
                SELECT DISTINCT * FROM mes_usage_source WHERE result_id=rid AND part IS NOT NULL
            ), removed AS (
                DELETE FROM mes_usage_entry e WHERE e.result_id=rid AND NOT EXISTS
                    (SELECT FROM current_usage c WHERE (c.wo,c.process,c.part,c.group_name)=(e.wo,e.process,e.part,e.group_name))
            )
            INSERT INTO mes_usage_entry SELECT * FROM current_usage ORDER BY wo,process,part,group_name
                ON CONFLICT DO NOTHING;
            RETURN NULL;
        END $$;
        CREATE TRIGGER mes_usage_delivery AFTER INSERT OR DELETE OR UPDATE OF state,destination,wo,process ON mes_delivery
            FOR EACH ROW EXECUTE FUNCTION mes_refresh_usage();
        CREATE TRIGGER mes_usage_attempt AFTER INSERT OR DELETE OR UPDATE OF state,route_id ON mes_wo_attempt
            FOR EACH ROW EXECUTE FUNCTION mes_refresh_usage();

        -- Keep the event identity even when production details expire before receipts.
        CREATE TABLE mes_receipt_cleanup(result_id bigint PRIMARY KEY,event_id uuid NOT NULL,eligible_since timestamptz NOT NULL);
        CREATE INDEX ix_mes_cleanup_age ON mes_receipt_cleanup(eligible_since,result_id);
        INSERT INTO mes_receipt_cleanup SELECT d.result_id,e."EventId",d.updated_at FROM mes_delivery d
            JOIN production_result_events e ON e."Id"=d.result_id WHERE d.state=8;
        CREATE FUNCTION mes_schedule_receipt() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            INSERT INTO mes_receipt_cleanup SELECT NEW.result_id,e."EventId",NEW.updated_at
                FROM production_result_events e WHERE e."Id"=NEW.result_id
                ON CONFLICT(result_id) DO UPDATE SET eligible_since=EXCLUDED.eligible_since,event_id=EXCLUDED.event_id;
            RETURN NULL;
        END $$;
        CREATE TRIGGER mes_schedule_receipt AFTER INSERT OR UPDATE OF state ON mes_delivery
            FOR EACH ROW WHEN (NEW.state=8) EXECUTE FUNCTION mes_schedule_receipt();
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP TRIGGER mes_schedule_receipt ON mes_delivery;
        DROP FUNCTION mes_schedule_receipt();
        DROP TABLE mes_receipt_cleanup;
        DROP TRIGGER mes_usage_attempt ON mes_wo_attempt;
        DROP TRIGGER mes_usage_delivery ON mes_delivery;
        DROP FUNCTION mes_refresh_usage();
        DROP TABLE mes_usage_entry,mes_usage_count;
        DROP FUNCTION mes_count_entry();
        DROP VIEW mes_usage_source;
        DROP INDEX ix_mes_work_ready,ix_mes_sent_recent,ix_mes_incoming_recent,ix_mes_unverified;
        """);
}
