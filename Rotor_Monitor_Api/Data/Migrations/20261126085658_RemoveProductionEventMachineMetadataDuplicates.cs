using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class RemoveProductionEventMachineMetadataDuplicates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM production_result_events e
                        LEFT JOIN machines m ON m."Id"=e."MachineRefId"
                        WHERE m."Id" IS NULL
                           OR nullif(btrim(m."MacAddress"),'') IS NULL
                           OR (nullif(btrim(e."MacAddress"),'') IS NOT NULL
                               AND upper(regexp_replace(e."MacAddress",'[^0-9A-Fa-f]','','g'))
                                   IS DISTINCT FROM upper(regexp_replace(m."MacAddress",'[^0-9A-Fa-f]','','g')))
                    ) THEN
                        RAISE EXCEPTION 'Production machine metadata migration rejected missing/conflicting master MAC.';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropColumn(
                name: "MacAddress",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "MachineName",
                table: "production_result_events");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "MacAddress",
                table: "production_result_events",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MachineName",
                table: "production_result_events",
                type: "text",
                nullable: false,
                defaultValue: "");

            // Historical names are intentionally replaced by current master metadata.
            migrationBuilder.Sql("""
                UPDATE production_result_events e
                SET "MachineName"=m."MachineName", "MacAddress"=m."MacAddress"
                FROM machines m WHERE m."Id"=e."MachineRefId";
                """);
        }
    }
}
