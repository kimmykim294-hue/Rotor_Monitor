using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261204090000_AddMesDeliveryQueue")]
public sealed class AddMesDeliveryQueue : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE mes_delivery (
            result_id bigint PRIMARY KEY, wo text NOT NULL, process text NOT NULL,
            part text, barcode text NOT NULL, result text NOT NULL, state text NOT NULL,
            received_at timestamptz NOT NULL, updated_at timestamptz NOT NULL DEFAULT now(),
            destination text, detail text, attempts integer NOT NULL DEFAULT 0
        );
        CREATE INDEX ix_mes_delivery_pending ON mes_delivery(received_at,result_id) WHERE state='QUEUED';
        CREATE INDEX ix_mes_delivery_wo ON mes_delivery(wo, process, part);
        CREATE TABLE mes_delivery_history (
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, result_id bigint NOT NULL,
            attempt integer NOT NULL, state text NOT NULL, destination text, detail text,
            changed_at timestamptz NOT NULL DEFAULT now()
        );
        CREATE INDEX ix_mes_delivery_history ON mes_delivery_history(result_id,id);
        CREATE FUNCTION record_mes_delivery_change() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            INSERT INTO mes_delivery_history(result_id,attempt,state,destination,detail)
            VALUES(NEW.result_id,NEW.attempts,NEW.state,NEW.destination,NEW.detail);
            RETURN NEW;
        END $$;
        CREATE TRIGGER mes_delivery_changes AFTER INSERT OR UPDATE OF state ON mes_delivery
        FOR EACH ROW EXECUTE FUNCTION record_mes_delivery_change();
        """);
    protected override void Down(MigrationBuilder migration) => migration.Sql("DROP TABLE mes_delivery; DROP FUNCTION record_mes_delivery_change(); DROP TABLE mes_delivery_history");
}
