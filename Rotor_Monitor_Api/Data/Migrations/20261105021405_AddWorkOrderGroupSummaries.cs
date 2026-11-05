using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkOrderGroupSummaries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "work_order_group_machines",
                columns: table => new
                {
                    WorkOrder = table.Column<string>(type: "text", nullable: false),
                    ProcessType = table.Column<string>(type: "text", nullable: false),
                    GroupName = table.Column<string>(type: "text", nullable: false),
                    MachineId = table.Column<string>(type: "text", nullable: false),
                    MachineName = table.Column<string>(type: "text", nullable: false),
                    LastEventId = table.Column<long>(type: "bigint", nullable: false),
                    PassQty = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_work_order_group_machines", x => new { x.WorkOrder, x.ProcessType, x.GroupName, x.MachineId });
                });

            migrationBuilder.CreateTable(
                name: "work_order_groups",
                columns: table => new
                {
                    WorkOrder = table.Column<string>(type: "text", nullable: false),
                    ProcessType = table.Column<string>(type: "text", nullable: false),
                    GroupName = table.Column<string>(type: "text", nullable: false),
                    MesPassQty = table.Column<int>(type: "integer", nullable: true),
                    MesSyncedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    MesAttemptedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    MesSyncError = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_work_order_groups", x => new { x.WorkOrder, x.ProcessType, x.GroupName });
                });

            migrationBuilder.CreateIndex(
                name: "IX_work_order_groups_MesAttemptedAt",
                table: "work_order_groups",
                column: "MesAttemptedAt");
            migrationBuilder.Sql(RotorMonitor.Api.Data.WorkOrderGroupProjectionSql.Create);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(RotorMonitor.Api.Data.WorkOrderGroupProjectionSql.Drop);
            migrationBuilder.DropTable(
                name: "work_order_group_machines");

            migrationBuilder.DropTable(
                name: "work_order_groups");
        }
    }
}
