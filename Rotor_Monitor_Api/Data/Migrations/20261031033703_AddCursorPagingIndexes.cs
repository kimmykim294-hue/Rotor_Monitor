using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCursorPagingIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE INDEX CONCURRENTLY IF NOT EXISTS "IX_production_result_events_MachineId_ResultAt_Id"
                ON production_result_events ("MachineId", "ResultAt", "Id")
                """, suppressTransaction: true);
            migrationBuilder.Sql("""
                CREATE INDEX CONCURRENTLY IF NOT EXISTS "IX_production_result_events_WorkOrder_ProcessType_ResultAt_Id"
                ON production_result_events ("WorkOrder", "ProcessType", "ResultAt", "Id")
                """, suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP INDEX CONCURRENTLY IF EXISTS "IX_production_result_events_MachineId_ResultAt_Id"
                """, suppressTransaction: true);
            migrationBuilder.Sql("""
                DROP INDEX CONCURRENTLY IF EXISTS "IX_production_result_events_WorkOrder_ProcessType_ResultAt_Id"
                """, suppressTransaction: true);
        }
    }
}
