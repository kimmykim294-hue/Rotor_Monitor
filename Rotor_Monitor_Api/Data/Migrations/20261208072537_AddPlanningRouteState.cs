using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPlanningRouteState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RouteCode",
                table: "planning_schedules",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);
            migrationBuilder.Sql("""
                UPDATE planning_schedules SET "RouteCode"='__UNKNOWN__' WHERE "RouteCode" IS NULL;
                ALTER TABLE planning_schedules DROP CONSTRAINT ck_planning_preparation_status;
                ALTER TABLE planning_schedules ADD CONSTRAINT ck_planning_preparation_status CHECK ("PreparationStatus" IN
                    ('WAITING_TARGET','PARTS_READY','DISCOVERED','PREPARING','READY','AUTH_REQUIRED','RETRY_PENDING','NEEDS_REVIEW','WORK_NOT_OPENED'));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE planning_schedules SET "PreparationStatus"='DISCOVERED'
                WHERE "PreparationStatus"='WORK_NOT_OPENED';
                ALTER TABLE planning_schedules DROP CONSTRAINT ck_planning_preparation_status;
                ALTER TABLE planning_schedules ADD CONSTRAINT ck_planning_preparation_status CHECK ("PreparationStatus" IN
                    ('WAITING_TARGET','PARTS_READY','DISCOVERED','PREPARING','READY','AUTH_REQUIRED','RETRY_PENDING','NEEDS_REVIEW'));
                """);
            migrationBuilder.DropColumn(
                name: "RouteCode",
                table: "planning_schedules");
        }
    }
}
