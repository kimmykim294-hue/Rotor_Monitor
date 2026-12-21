using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261219200000_MesRouteEvents")]
public sealed class MesRouteEvents : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        SET LOCAL lock_timeout='3s';
        -- Plan owns WO, process (smallint), part and line. Route owns catalog group and station.
        CREATE UNIQUE INDEX ux_mes_route_plan_id ON mes_wo_route(plan_id,id);
        CREATE TABLE mes_route_events (
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            plan_id bigint NOT NULL REFERENCES mes_wo_plan(id) ON DELETE CASCADE,
            route_id bigint,
            trace_id uuid NOT NULL,
            result_id bigint REFERENCES production_result_events("Id") ON DELETE SET NULL,
            event_type varchar(40) NOT NULL,
            status smallint NOT NULL CHECK(status BETWEEN 1 AND 3),
            details jsonb NOT NULL DEFAULT '{}' CHECK(jsonb_typeof(details)='object'),
            created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            FOREIGN KEY(plan_id,route_id) REFERENCES mes_wo_route(plan_id,id) ON DELETE SET NULL (route_id)
        );
        CREATE INDEX ix_route_events_plan ON mes_route_events(plan_id,id DESC);
        CREATE INDEX ix_route_events_result ON mes_route_events(result_id);
        CREATE INDEX ix_route_events_route ON mes_route_events(route_id,id DESC);
        CREATE INDEX ix_route_events_trace ON mes_route_events(trace_id,id);

        -- Only changes to an existing route, including manual edits and recovery.
        CREATE FUNCTION record_mes_route_change() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE kind text;
        BEGIN
          IF (OLD.station,OLD.section,OLD.group_name) IS DISTINCT FROM (NEW.station,NEW.section,NEW.group_name) THEN
            INSERT INTO mes_route_events(plan_id,route_id,trace_id,event_type,status,details)
            VALUES(NEW.plan_id,NEW.id,gen_random_uuid(),'DESTINATION_CHANGED',1,
              jsonb_build_object('previousStation',OLD.station,'station',NEW.station,
              'previousGroup',OLD.group_name,'group',NEW.group_name,'previousSection',OLD.section,'section',NEW.section));
          END IF;
          kind := CASE WHEN NEW.stop_reason IS DISTINCT FROM OLD.stop_reason AND NEW.stop_reason IS NOT NULL THEN NEW.stop_reason
                       WHEN NEW.rejected AND NOT OLD.rejected THEN 'ROUTE_REJECTED'
                       WHEN NEW.verified AND NOT NEW.rejected AND (NOT OLD.verified OR OLD.rejected) THEN 'ROUTE_VERIFIED'
                       WHEN OLD.verified AND NOT NEW.verified THEN 'VERIFICATION_RESET'
                       WHEN OLD.rejected AND NOT NEW.rejected THEN 'ROUTE_REOPENED' END;
          IF kind IS NOT NULL THEN
            INSERT INTO mes_route_events(plan_id,route_id,trace_id,event_type,status)
            VALUES(NEW.plan_id,NEW.id,gen_random_uuid(),kind,CASE WHEN kind='ROUTE_VERIFIED' THEN 1 ELSE 2 END);
          END IF;
          RETURN NEW;
        EXCEPTION WHEN OTHERS THEN
          RAISE WARNING 'Route change history unavailable (%)',SQLSTATE;
          RETURN NEW;
        END $$;
        CREATE TRIGGER mes_route_changed AFTER UPDATE OF station,section,group_name,verified,rejected,stop_reason
          ON mes_wo_route FOR EACH ROW EXECUTE FUNCTION record_mes_route_change();
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP TRIGGER mes_route_changed ON mes_wo_route;
        DROP FUNCTION record_mes_route_change();
        DROP TABLE mes_route_events;
        DROP INDEX ux_mes_route_plan_id;
        """);
}
