using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPlanningScheduleLifecycleReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "planning_schedule_receipts",
                columns: table => new
                {
                    SourceScheduleId = table.Column<long>(type: "bigint", nullable: false),
                    WorkOrderRefId = table.Column<long>(type: "bigint", nullable: true),
                    WorkOrderNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Outcome = table.Column<short>(type: "smallint", nullable: false),
                    RevisionFingerprint = table.Column<byte[]>(type: "bytea", maxLength: 32, nullable: false),
                    SourceUpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PurgeAfter = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_planning_schedule_receipts", x => x.SourceScheduleId);
                    table.ForeignKey(
                        name: "FK_planning_schedule_receipts_work_orders_WorkOrderRefId",
                        column: x => x.WorkOrderRefId,
                        principalTable: "work_orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_planning_schedule_receipts_WorkOrderRefId",
                table: "planning_schedule_receipts",
                column: "WorkOrderRefId");

            migrationBuilder.CreateIndex(
                name: "IX_planning_schedule_receipts_PurgeAfter",
                table: "planning_schedule_receipts",
                column: "PurgeAfter");

            migrationBuilder.CreateIndex(
                name: "IX_planning_schedule_receipts_WorkOrderNumber",
                table: "planning_schedule_receipts",
                column: "WorkOrderNumber",
                unique: true);

            migrationBuilder.Sql("""
                ALTER TABLE planning_schedules DROP CONSTRAINT ck_planning_preparation_status;
                ALTER TABLE planning_schedules ADD CONSTRAINT ck_planning_preparation_status CHECK ("PreparationStatus" IN
                    ('WAITING_TARGET','PARTS_READY','DISCOVERED','PREPARING','READY','OVERDUE_WAITING','AUTH_REQUIRED',
                     'RETRY_PENDING','NEEDS_REVIEW','WORK_NOT_OPENED','EXPIRED_UNUSED'));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE planning_schedules SET "PreparationStatus"='READY'
                WHERE "PreparationStatus"='OVERDUE_WAITING';
                ALTER TABLE planning_schedules DROP CONSTRAINT ck_planning_preparation_status;
                ALTER TABLE planning_schedules ADD CONSTRAINT ck_planning_preparation_status CHECK ("PreparationStatus" IN
                    ('WAITING_TARGET','PARTS_READY','DISCOVERED','PREPARING','READY','AUTH_REQUIRED',
                     'RETRY_PENDING','NEEDS_REVIEW','WORK_NOT_OPENED','EXPIRED_UNUSED'));
                """);
            migrationBuilder.DropTable(
                name: "planning_schedule_receipts");
        }
    }
}
