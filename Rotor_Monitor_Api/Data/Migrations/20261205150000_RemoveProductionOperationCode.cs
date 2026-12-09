using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261205150000_RemoveProductionOperationCode")]
public sealed class RemoveProductionOperationCode : Migration
{
    private static readonly (string Table, string[] Keys, int OldPosition)[] Indexes =
    [
        ("production_result_events", ["ProcessType", "WorkOrderRefId", "SerialNumber", "AttemptNo"], 1),
        ("serial_latest_results", ["ProcessType", "WorkOrderRefId", "SerialNumber"], 1),
        ("work_order_process_summaries", ["WorkOrderRefId", "ProcessType"], 2),
        ("production_hourly_summaries", ["BucketStart", "MachineRefId", "WorkOrderRefId", "ProcessType"], 4),
        ("production_daily_summaries", ["ProductionDate", "MachineRefId", "WorkOrderRefId", "ProcessType"], 4)
    ];

    protected override void Up(MigrationBuilder migration)
    {
        foreach (var (table, keys, _) in Indexes)
        {
            migration.Sql($"""ALTER TABLE {table} DROP COLUMN "OperationCode";""");
            migration.CreateIndex(IndexName(table, keys), table, keys, unique: true);
        }
        migration.CreateIndex("IX_serial_latest_results_WorkOrderRefId", "serial_latest_results", "WorkOrderRefId");
    }

    protected override void Down(MigrationBuilder migration)
    {
        foreach (var (table, keys, position) in Indexes)
        {
            migration.Sql($"""
                ALTER TABLE {table} ADD COLUMN "OperationCode" text;
                UPDATE {table} SET "OperationCode" =
                    CASE "ProcessType" WHEN 1 THEN 'ACTIVE_BALANCE' WHEN 2 THEN 'AUTO_INSERT_MAGNET_RUBBER' END;
                ALTER TABLE {table} ALTER COLUMN "OperationCode" SET NOT NULL;
                """);
            var oldKeys = keys.Take(position).Append("OperationCode").Concat(keys.Skip(position)).ToArray();
            migration.DropIndex(IndexName(table, keys), table);
            migration.CreateIndex(IndexName(table, oldKeys), table, oldKeys, unique: true);
        }
        migration.CreateIndex(IndexName("serial_latest_results", ["WorkOrderRefId", "ProcessType", "OperationCode"]),
            "serial_latest_results", ["WorkOrderRefId", "ProcessType", "OperationCode"]);
        migration.DropIndex("IX_serial_latest_results_WorkOrderRefId", "serial_latest_results");
    }

    private static string IndexName(string table, string[] keys)
    {
        var name = $"IX_{table}_{string.Join('_', keys)}";
        return name.Length <= 63 ? name : name[..62] + "~";
    }
}
