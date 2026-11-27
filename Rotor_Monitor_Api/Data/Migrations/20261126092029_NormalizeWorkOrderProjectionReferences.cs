using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class NormalizeWorkOrderProjectionReferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            ValidateLegacyReferences(migrationBuilder);
            migrationBuilder.DropIndex(
                name: "IX_work_order_production_scopes_WorkOrder_FirstResultAt_LastRe~",
                table: "work_order_production_scopes");

            migrationBuilder.DropIndex(
                name: "IX_work_order_production_scopes_WorkOrder_GroupName_StationNam~",
                table: "work_order_production_scopes");

            migrationBuilder.DropIndex(
                name: "IX_work_order_process_summaries_WorkOrder_ProcessType_Operatio~",
                table: "work_order_process_summaries");

            migrationBuilder.DropIndex(
                name: "IX_work_order_process_summaries_WorkOrderRefId_ProcessType_Ope~",
                table: "work_order_process_summaries");

            migrationBuilder.DropPrimaryKey(
                name: "PK_work_order_groups",
                table: "work_order_groups");

            migrationBuilder.DropIndex(
                name: "IX_work_order_groups_WorkOrderRefId_ProcessType_GroupName",
                table: "work_order_groups");

            migrationBuilder.DropPrimaryKey(
                name: "PK_work_order_group_machines",
                table: "work_order_group_machines");

            migrationBuilder.DropColumn(
                name: "MachineId",
                table: "work_order_production_scopes");

            migrationBuilder.DropColumn(
                name: "WorkOrder",
                table: "work_order_production_scopes");

            migrationBuilder.DropColumn(
                name: "WorkOrder",
                table: "work_order_process_summaries");

            migrationBuilder.DropColumn(
                name: "WorkOrder",
                table: "work_order_groups");

            migrationBuilder.DropColumn(
                name: "WorkOrder",
                table: "work_order_group_machines");

            migrationBuilder.DropColumn(
                name: "MachineId",
                table: "work_order_group_machines");

            migrationBuilder.AddPrimaryKey(
                name: "PK_work_order_groups",
                table: "work_order_groups",
                columns: new[] { "WorkOrderRefId", "ProcessType", "GroupName" });

            migrationBuilder.AddPrimaryKey(
                name: "PK_work_order_group_machines",
                table: "work_order_group_machines",
                columns: new[] { "WorkOrderRefId", "ProcessType", "GroupName", "MachineRefId" });

            migrationBuilder.CreateIndex(
                name: "IX_work_order_production_scopes_WorkOrderRefId_FirstResultAt_L~",
                table: "work_order_production_scopes",
                columns: new[] { "WorkOrderRefId", "FirstResultAt", "LastResultAt" });

            migrationBuilder.CreateIndex(
                name: "IX_work_order_production_scopes_WorkOrderRefId_GroupName_Stati~",
                table: "work_order_production_scopes",
                columns: new[] { "WorkOrderRefId", "GroupName", "StationName", "LineName", "MachineRefId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_work_order_process_summaries_WorkOrderRefId_ProcessType_Ope~",
                table: "work_order_process_summaries",
                columns: new[] { "WorkOrderRefId", "ProcessType", "OperationCode" },
                unique: true);
            migrationBuilder.Sql(ReferenceProjectionSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_work_order_production_scopes_WorkOrderRefId_FirstResultAt_L~",
                table: "work_order_production_scopes");

            migrationBuilder.DropIndex(
                name: "IX_work_order_production_scopes_WorkOrderRefId_GroupName_Stati~",
                table: "work_order_production_scopes");

            migrationBuilder.DropIndex(
                name: "IX_work_order_process_summaries_WorkOrderRefId_ProcessType_Ope~",
                table: "work_order_process_summaries");

            migrationBuilder.DropPrimaryKey(
                name: "PK_work_order_groups",
                table: "work_order_groups");

            migrationBuilder.DropPrimaryKey(
                name: "PK_work_order_group_machines",
                table: "work_order_group_machines");

            migrationBuilder.AddColumn<string>(
                name: "MachineId",
                table: "work_order_production_scopes",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "WorkOrder",
                table: "work_order_production_scopes",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "WorkOrder",
                table: "work_order_process_summaries",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "WorkOrder",
                table: "work_order_groups",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "WorkOrder",
                table: "work_order_group_machines",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "MachineId",
                table: "work_order_group_machines",
                type: "text",
                nullable: false,
                defaultValue: "");

            RestoreLegacyReferences(migrationBuilder);
            migrationBuilder.AddPrimaryKey(
                name: "PK_work_order_groups",
                table: "work_order_groups",
                columns: new[] { "WorkOrder", "ProcessType", "GroupName" });

            migrationBuilder.AddPrimaryKey(
                name: "PK_work_order_group_machines",
                table: "work_order_group_machines",
                columns: new[] { "WorkOrder", "ProcessType", "GroupName", "MachineId" });

            migrationBuilder.CreateIndex(
                name: "IX_work_order_production_scopes_WorkOrder_FirstResultAt_LastRe~",
                table: "work_order_production_scopes",
                columns: new[] { "WorkOrder", "FirstResultAt", "LastResultAt" });

            migrationBuilder.CreateIndex(
                name: "IX_work_order_production_scopes_WorkOrder_GroupName_StationNam~",
                table: "work_order_production_scopes",
                columns: new[] { "WorkOrder", "GroupName", "StationName", "LineName", "MachineId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_work_order_process_summaries_WorkOrder_ProcessType_Operatio~",
                table: "work_order_process_summaries",
                columns: new[] { "WorkOrder", "ProcessType", "OperationCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_work_order_process_summaries_WorkOrderRefId_ProcessType_Ope~",
                table: "work_order_process_summaries",
                columns: new[] { "WorkOrderRefId", "ProcessType", "OperationCode" });

            migrationBuilder.CreateIndex(
                name: "IX_work_order_groups_WorkOrderRefId_ProcessType_GroupName",
                table: "work_order_groups",
                columns: new[] { "WorkOrderRefId", "ProcessType", "GroupName" });
            migrationBuilder.Sql(LegacyProjectionSql);
            migrationBuilder.Sql("""
                CREATE TRIGGER project_group_refs_after_insert AFTER INSERT ON production_result_events
                FOR EACH ROW EXECUTE FUNCTION project_work_order_group_refs();
                """);
        }
    }
}
