using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261205120000_NormalizePartTargetsAndDeliveryPlans")]
public sealed class NormalizePartTargetsAndDeliveryPlans : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE production_result_events
            ADD COLUMN part_target_at_accept integer,
            ADD COLUMN part_pass_at_accept integer;
        UPDATE production_result_events e
        SET part_target_at_accept=r.target_qty, part_pass_at_accept=r.pass_qty
        FROM part_target_receipts r WHERE e."EventId"=r.event_id;
        DROP TABLE part_target_receipts;

        ALTER TABLE mes_wo_plan ADD COLUMN work_order_id bigint;
        UPDATE mes_wo_plan p SET work_order_id=w."Id" FROM work_orders w WHERE p.wo=w."WorkOrderNumber";
        ALTER TABLE mes_wo_plan ALTER COLUMN work_order_id SET NOT NULL;
        ALTER TABLE mes_wo_plan ADD CONSTRAINT fk_mes_wo_plan_work_order
            FOREIGN KEY (work_order_id) REFERENCES work_orders("Id");
        ALTER TABLE mes_wo_plan DROP COLUMN wo;
        ALTER TABLE mes_wo_plan ALTER COLUMN process TYPE smallint USING
            CASE process WHEN 'ACTIVE_BALANCE' THEN 1 WHEN 'AUTO_INSERT_MAGNET_RUBBER' THEN 2 END;
        ALTER TABLE mes_wo_plan ADD CONSTRAINT ck_mes_wo_plan_process CHECK (process IN (1,2));
        ALTER TABLE mes_wo_plan ADD UNIQUE(work_order_id,process,part,line);
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE mes_wo_plan ADD COLUMN wo text;
        UPDATE mes_wo_plan p SET wo=w."WorkOrderNumber" FROM work_orders w WHERE p.work_order_id=w."Id";
        ALTER TABLE mes_wo_plan ALTER COLUMN wo SET NOT NULL;
        ALTER TABLE mes_wo_plan DROP COLUMN work_order_id;
        ALTER TABLE mes_wo_plan DROP CONSTRAINT ck_mes_wo_plan_process;
        ALTER TABLE mes_wo_plan ALTER COLUMN process TYPE text USING
            CASE process WHEN 1 THEN 'ACTIVE_BALANCE' WHEN 2 THEN 'AUTO_INSERT_MAGNET_RUBBER' END;
        ALTER TABLE mes_wo_plan ADD UNIQUE(wo,process,part,line);

        CREATE TABLE part_target_receipts (
            event_id uuid PRIMARY KEY REFERENCES production_result_events("EventId") ON DELETE CASCADE,
            target_qty integer, pass_qty integer NOT NULL, reached boolean NOT NULL
        );
        INSERT INTO part_target_receipts
        SELECT "EventId",part_target_at_accept,part_pass_at_accept,
            COALESCE(part_pass_at_accept >= part_target_at_accept,false)
        FROM production_result_events WHERE part_pass_at_accept IS NOT NULL;
        ALTER TABLE production_result_events DROP COLUMN part_target_at_accept, DROP COLUMN part_pass_at_accept;
        """);
}
