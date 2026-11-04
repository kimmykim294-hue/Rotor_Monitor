using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class NormalizeMachineStatuses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE machine_states
                SET "Status" = CASE UPPER(TRIM("Status"))
                    WHEN 'RUN' THEN 'RUN'
                    WHEN 'RUNNING' THEN 'RUN'
                    WHEN 'ONLINE' THEN 'RUN'
                    WHEN 'ERROR' THEN 'ERROR'
                    WHEN 'ALARM' THEN 'ERROR'
                    WHEN 'MAINTENANCE' THEN 'ERROR'
                    ELSE 'STANDBY'
                END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE machine_states
                SET "Status" = CASE "Status"
                    WHEN 'RUN' THEN 'RUNNING'
                    WHEN 'ERROR' THEN 'ALARM'
                    ELSE 'IDLE'
                END;
                """);
        }
    }
}
