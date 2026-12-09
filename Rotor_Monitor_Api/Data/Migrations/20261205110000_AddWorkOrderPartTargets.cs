using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261205110000_AddWorkOrderPartTargets")]
public sealed class AddWorkOrderPartTargets : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE work_order_part_targets (
            work_order_id bigint NOT NULL REFERENCES work_orders("Id") ON DELETE CASCADE,
            part_no text NOT NULL,
            plan_qty integer CHECK (plan_qty >= 0),
            first_result_at timestamptz NOT NULL,
            resolved_at timestamptz,
            next_retry_at timestamptz,
            lookup_status text NOT NULL DEFAULT 'PENDING',
            last_lookup_error text,
            PRIMARY KEY (work_order_id, part_no)
        );
        CREATE INDEX ix_part_targets_pending ON work_order_part_targets (first_result_at)
            WHERE lookup_status = 'PENDING';
        CREATE TABLE part_target_receipts (
            event_id uuid PRIMARY KEY REFERENCES production_result_events("EventId") ON DELETE CASCADE,
            target_qty integer,
            pass_qty integer NOT NULL,
            reached boolean NOT NULL
        );
        """);

    protected override void Down(MigrationBuilder migration) =>
        migration.Sql("DROP TABLE part_target_receipts; DROP TABLE work_order_part_targets;");
}
