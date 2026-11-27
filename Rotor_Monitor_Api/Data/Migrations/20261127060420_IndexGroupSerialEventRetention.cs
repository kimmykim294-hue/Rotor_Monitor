using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class IndexGroupSerialEventRetention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The existing (WO, machine, event) index cannot efficiently locate an
            // event's dependent rows during ON DELETE CASCADE.
            migrationBuilder.Sql("CREATE INDEX ix_work_order_group_serials_eventref ON work_order_group_serials (\"EventRefId\")");

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX ix_work_order_group_serials_eventref");

        }
    }
}
