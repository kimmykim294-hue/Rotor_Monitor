using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations;

public partial class OptimizeProductionResultIndexesV2 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP INDEX CONCURRENTLY IF EXISTS \"IX_production_result_events_ResultAt\";", suppressTransaction: true);
        migrationBuilder.Sql("DROP INDEX CONCURRENTLY IF EXISTS \"IX_balance_result_events_ResultAt\";", suppressTransaction: true);
        Rebuild(migrationBuilder, "IX_production_result_events_MachineRefId_ResultAt_Id",
            "tmp_pr_machine_result", "\"MachineRefId\",\"ResultAt\",\"Id\"");
        Rebuild(migrationBuilder, "IX_production_result_events_ProcessType_ResultAt",
            "tmp_pr_process_result", "\"ProcessType\",\"ResultAt\"");
        Rebuild(migrationBuilder, "IX_production_result_events_Result_ResultAt",
            "tmp_pr_result_result", "\"Result\",\"ResultAt\"", "IX_balance_result_events_Result_ResultAt");
        Rebuild(migrationBuilder, "IX_production_result_events_Shift_ResultAt",
            "tmp_pr_shift_result", "\"Shift\",\"ResultAt\"", "IX_balance_result_events_Shift_ResultAt");
        Rebuild(migrationBuilder, "IX_production_result_events_WorkOrderRefId_ProcessType_ResultA~",
            "tmp_pr_wo_process_result", "\"WorkOrderRefId\",\"ProcessType\",\"ResultAt\",\"Id\"");
        migrationBuilder.Sql("""
            CREATE INDEX CONCURRENTLY ix_production_results_page ON production_result_events
                ("Disposition","ResultAt","Id") WHERE "Disposition"=1;
            """, suppressTransaction: true);
        migrationBuilder.Sql("""
            DO $$ BEGIN
              IF to_regclass('"IX_production_result_events_Disposition_ReceivedAt"') IS NULL AND
                 to_regclass('"IX_balance_result_events_Disposition_ReceivedAt"') IS NOT NULL THEN
                ALTER INDEX "IX_balance_result_events_Disposition_ReceivedAt" RENAME TO "IX_production_result_events_Disposition_ReceivedAt";
              END IF;
              IF to_regclass('"IX_production_result_events_EventId"') IS NULL AND
                 to_regclass('"IX_balance_result_events_EventId"') IS NOT NULL THEN
                ALTER INDEX "IX_balance_result_events_EventId" RENAME TO "IX_production_result_events_EventId";
              END IF;
              IF to_regclass('"IX_production_result_events_SerialNumber"') IS NULL AND
                 to_regclass('"IX_balance_result_events_SerialNumber"') IS NOT NULL THEN
                ALTER INDEX "IX_balance_result_events_SerialNumber" RENAME TO "IX_production_result_events_SerialNumber";
              END IF;
            END $$;
            """, suppressTransaction: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP INDEX ix_production_results_page;");
        Restore(migrationBuilder, "IX_production_result_events_MachineRefId_ResultAt_Id", "tmp_pr_machine_result", "\"MachineRefId\",\"ResultAt\",\"Id\"");
        Restore(migrationBuilder, "IX_production_result_events_ProcessType_ResultAt", "tmp_pr_process_result", "\"ProcessType\",\"ResultAt\"");
        Restore(migrationBuilder, "IX_production_result_events_Result_ResultAt", "tmp_pr_result_result", "\"Result\",\"ResultAt\"");
        Restore(migrationBuilder, "IX_production_result_events_Shift_ResultAt", "tmp_pr_shift_result", "\"Shift\",\"ResultAt\"");
        Restore(migrationBuilder, "IX_production_result_events_WorkOrderRefId_ProcessType_ResultA~", "tmp_pr_wo_process_result", "\"WorkOrderRefId\",\"ProcessType\",\"ResultAt\",\"Id\"");
        migrationBuilder.Sql("CREATE INDEX \"IX_production_result_events_ResultAt\" ON production_result_events (\"ResultAt\");");
    }

    private static void Rebuild(MigrationBuilder migrationBuilder, string name, string temporaryName, string columns,
        string legacyName = null)
    {
        migrationBuilder.Sql($"CREATE INDEX CONCURRENTLY IF NOT EXISTS \"{temporaryName}\" ON production_result_events ({columns}) WHERE \"Disposition\"=1;", suppressTransaction: true);
        migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS \"{name}\";", suppressTransaction: true);
        if (legacyName != null)
            migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS \"{legacyName}\";", suppressTransaction: true);
        migrationBuilder.Sql($"ALTER INDEX \"{temporaryName}\" RENAME TO \"{name}\";", suppressTransaction: true);
    }

    private static void Restore(MigrationBuilder migrationBuilder, string name, string temporaryName, string columns)
    {
        migrationBuilder.Sql($"CREATE INDEX CONCURRENTLY \"{temporaryName}\" ON production_result_events ({columns});", suppressTransaction: true);
        migrationBuilder.Sql($"DROP INDEX CONCURRENTLY \"{name}\";", suppressTransaction: true);
        migrationBuilder.Sql($"ALTER INDEX \"{temporaryName}\" RENAME TO \"{name}\";", suppressTransaction: true);
    }
}
