using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261205170000_NormalizeMesDeliveryStorage")]
public sealed class NormalizeMesDeliveryStorage : Migration
{
    private static readonly string[] States =
    [
        "QUEUED", "WAITING_PROFILE", "SENDING", "VERIFYING_GROUP", "GROUP_NOT_FOUND", "SEND_FAILED",
        "SENT_PENDING_PROFILE", "SENT", "WO_FULL", "NEEDS_REVIEW", "UNVERIFIED", "EXCLUDED_NG"
    ];

    protected override void Up(MigrationBuilder migration)
    {
        var codes = string.Join(' ', States.Select((state, index) => $"WHEN '{state}' THEN {index + 1}"));
        var names = string.Join(' ', States.Select((state, index) => $"WHEN {index + 1} THEN '{state}'"));
        migration.Sql($"""
            CREATE FUNCTION mes_delivery_state_code(text) RETURNS smallint
            LANGUAGE sql IMMUTABLE STRICT AS $$ SELECT (CASE $1 {codes} END)::smallint $$;
            CREATE FUNCTION mes_delivery_state_name(smallint) RETURNS text
            LANGUAGE sql IMMUTABLE STRICT AS $$ SELECT CASE $1 {names} END $$;
            """);
        migration.Sql("""
            DROP TRIGGER mes_delivery_changes ON mes_delivery;
            DROP INDEX ix_mes_delivery_pending;
            DROP INDEX ix_mes_delivery_wo;

            ALTER TABLE mes_delivery_history ADD COLUMN barcode text, ADD COLUMN part text;
            UPDATE mes_delivery_history h SET barcode=d.barcode,part=d.part
            FROM mes_delivery d
            WHERE h.id=(SELECT min(x.id) FROM mes_delivery_history x WHERE x.result_id=d.result_id);
            INSERT INTO mes_delivery_history(result_id,attempt,state,destination,detail,changed_at,barcode,part)
            SELECT d.result_id,d.attempts,d.state,d.destination,d.detail,d.updated_at,d.barcode,d.part FROM mes_delivery d
            WHERE NOT EXISTS(SELECT 1 FROM mes_delivery_history h WHERE h.result_id=d.result_id);

            ALTER TABLE mes_delivery_history
                ALTER COLUMN state TYPE smallint USING mes_delivery_state_code(state),
                ALTER COLUMN destination TYPE jsonb USING destination::jsonb,
                ADD CONSTRAINT ck_mes_delivery_history_state CHECK (state BETWEEN 1 AND 12);
            CREATE UNIQUE INDEX ix_mes_delivery_history_identity ON mes_delivery_history(result_id) WHERE barcode IS NOT NULL;
            ALTER TABLE mes_delivery
                DROP COLUMN barcode, DROP COLUMN part,
                ALTER COLUMN state TYPE smallint USING mes_delivery_state_code(state),
                ALTER COLUMN process TYPE smallint USING CASE process WHEN 'ACTIVE_BALANCE' THEN 1 WHEN 'AUTO_INSERT_MAGNET_RUBBER' THEN 2 END,
                ALTER COLUMN result TYPE smallint USING CASE result WHEN 'PASS' THEN 1 WHEN 'FAIL' THEN 2 WHEN 'NG' THEN 3 END,
                ALTER COLUMN destination TYPE jsonb USING destination::jsonb,
                ADD CONSTRAINT ck_mes_delivery_state CHECK (state BETWEEN 1 AND 12),
                ADD CONSTRAINT ck_mes_delivery_process CHECK (process IN (1,2)),
                ADD CONSTRAINT ck_mes_delivery_result CHECK (result IN (1,2,3));
            CREATE INDEX ix_mes_delivery_pending ON mes_delivery(received_at,result_id) WHERE state=1;
            CREATE INDEX ix_mes_delivery_wo ON mes_delivery(wo,process,result_id);

            CREATE OR REPLACE FUNCTION record_mes_delivery_change() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF TG_OP='INSERT' THEN
                    INSERT INTO mes_delivery_history(result_id,attempt,state,destination,detail,barcode,part)
                    SELECT NEW.result_id,NEW.attempts,NEW.state,NEW.destination,NEW.detail,e."SerialNumber",e."PartNo"
                    FROM production_result_events e WHERE e."Id"=NEW.result_id;
                    IF NOT FOUND THEN RAISE EXCEPTION 'MES delivery requires a production result (%)', NEW.result_id; END IF;
                ELSE
                    INSERT INTO mes_delivery_history(result_id,attempt,state,destination,detail)
                    VALUES(NEW.result_id,NEW.attempts,NEW.state,NEW.destination,NEW.detail);
                END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER mes_delivery_changes AFTER INSERT OR UPDATE OF state ON mes_delivery
                FOR EACH ROW EXECUTE FUNCTION record_mes_delivery_change();

            CREATE VIEW mes_delivery_read AS
            SELECT d.result_id,d.wo,
                CASE d.process WHEN 1 THEN 'ACTIVE_BALANCE' WHEN 2 THEN 'AUTO_INSERT_MAGNET_RUBBER' END AS process,
                COALESCE(e."SerialNumber",h.barcode) AS barcode,
                CASE WHEN e."Id" IS NOT NULL THEN e."PartNo" ELSE h.part END AS part,
                CASE d.result WHEN 1 THEN 'PASS' WHEN 2 THEN 'FAIL' WHEN 3 THEN 'NG' END AS result,
                mes_delivery_state_name(d.state) AS state, d.received_at,d.updated_at,d.destination::text AS destination,
                d.detail,d.attempts
            FROM mes_delivery d
            LEFT JOIN production_result_events e ON e."Id"=d.result_id
            LEFT JOIN mes_delivery_history h ON e."Id" IS NULL AND h.result_id=d.result_id AND h.barcode IS NOT NULL;
            """);
    }

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP TRIGGER mes_delivery_changes ON mes_delivery;
        DROP INDEX ix_mes_delivery_pending;
        DROP INDEX ix_mes_delivery_wo;
        ALTER TABLE mes_delivery ADD COLUMN barcode text, ADD COLUMN part text;
        UPDATE mes_delivery d SET barcode=r.barcode,part=r.part FROM mes_delivery_read r WHERE d.result_id=r.result_id;
        DROP VIEW mes_delivery_read;
        ALTER TABLE mes_delivery
            ALTER COLUMN barcode SET NOT NULL,
            DROP CONSTRAINT ck_mes_delivery_state, DROP CONSTRAINT ck_mes_delivery_process, DROP CONSTRAINT ck_mes_delivery_result,
            ALTER COLUMN state TYPE text USING mes_delivery_state_name(state),
            ALTER COLUMN process TYPE text USING CASE process WHEN 1 THEN 'ACTIVE_BALANCE' WHEN 2 THEN 'AUTO_INSERT_MAGNET_RUBBER' END,
            ALTER COLUMN result TYPE text USING CASE result WHEN 1 THEN 'PASS' WHEN 2 THEN 'FAIL' WHEN 3 THEN 'NG' END,
            ALTER COLUMN destination TYPE text USING destination::text;
        ALTER TABLE mes_delivery_history DROP CONSTRAINT ck_mes_delivery_history_state,
            ALTER COLUMN state TYPE text USING mes_delivery_state_name(state),
            ALTER COLUMN destination TYPE text USING destination::text,
            DROP COLUMN barcode, DROP COLUMN part;
        CREATE INDEX ix_mes_delivery_pending ON mes_delivery(received_at,result_id) WHERE state='QUEUED';
        CREATE INDEX ix_mes_delivery_wo ON mes_delivery(wo,process,part);
        CREATE OR REPLACE FUNCTION record_mes_delivery_change() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            INSERT INTO mes_delivery_history(result_id,attempt,state,destination,detail)
            VALUES(NEW.result_id,NEW.attempts,NEW.state,NEW.destination,NEW.detail);
            RETURN NEW;
        END $$;
        CREATE TRIGGER mes_delivery_changes AFTER INSERT OR UPDATE OF state ON mes_delivery
            FOR EACH ROW EXECUTE FUNCTION record_mes_delivery_change();
        DROP FUNCTION mes_delivery_state_code(text);
        DROP FUNCTION mes_delivery_state_name(smallint);
        """);
}
