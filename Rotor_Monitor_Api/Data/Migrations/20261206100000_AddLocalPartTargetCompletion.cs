using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261206100000_AddLocalPartTargetCompletion")]
public sealed class AddLocalPartTargetCompletion : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE work_order_process_summaries
            DROP CONSTRAINT ck_work_order_process_summaries_completion_source;
        ALTER TABLE work_order_process_summaries
            ADD CONSTRAINT ck_work_order_process_summaries_completion_source
            CHECK ("CompletionSource" BETWEEN 1 AND 6);

        CREATE TABLE work_order_part_catalogs (
            work_order_id bigint PRIMARY KEY REFERENCES work_orders("Id") ON DELETE CASCADE,
            loaded_at timestamptz NOT NULL,
            part_count integer NOT NULL CHECK (part_count > 0)
        );
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP TABLE work_order_part_catalogs;
        UPDATE work_order_process_summaries SET "CompletionSource"=5 WHERE "CompletionSource"=6;
        ALTER TABLE work_order_process_summaries
            DROP CONSTRAINT ck_work_order_process_summaries_completion_source;
        ALTER TABLE work_order_process_summaries
            ADD CONSTRAINT ck_work_order_process_summaries_completion_source
            CHECK ("CompletionSource" BETWEEN 1 AND 5);
        """);
}
