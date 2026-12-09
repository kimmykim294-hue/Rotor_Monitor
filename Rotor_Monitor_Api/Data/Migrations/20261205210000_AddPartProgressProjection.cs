using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261205210000_AddPartProgressProjection")]
public sealed class AddPartProgressProjection : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE work_order_part_progress (
            work_order_id bigint NOT NULL REFERENCES work_orders("Id") ON DELETE CASCADE,
            process smallint NOT NULL,
            part_no text NOT NULL,
            current_pass_qty integer NOT NULL DEFAULT 0 CHECK (current_pass_qty >= 0),
            updated_at timestamptz NOT NULL,
            PRIMARY KEY(work_order_id,process,part_no)
        );
        INSERT INTO work_order_part_progress(work_order_id,process,part_no,current_pass_qty,updated_at)
        SELECT s."WorkOrderRefId",s."ProcessType",upper(trim(e."PartNo")),count(*)::integer,now()
        FROM serial_latest_results s JOIN production_result_events e ON e."Id"=s."ProductionResultEventId"
        WHERE e."Disposition"=1 AND e."Result"=1 AND NULLIF(trim(e."PartNo"),'') IS NOT NULL
        GROUP BY s."WorkOrderRefId",s."ProcessType",upper(trim(e."PartNo"));
        """);

    protected override void Down(MigrationBuilder migration) =>
        migration.Sql("DROP TABLE work_order_part_progress;");
}
