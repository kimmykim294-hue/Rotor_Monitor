using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261207150000_AddPartCatalog")]
public sealed class AddPartCatalog : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE part_catalogs (
            part_no varchar(100) PRIMARY KEY,
            part_name varchar(300) NOT NULL,
            source varchar(30) NOT NULL,
            updated_at timestamptz NOT NULL
        );
        INSERT INTO part_catalogs(part_no,part_name,source,updated_at)
        SELECT DISTINCT ON (upper("PartNo")) upper(trim("PartNo")),trim("PartName"),'PRODUCTION_RESULT',"ResultAt"
        FROM production_result_events
        WHERE "PartNo" IS NOT NULL AND trim("PartNo")<>'' AND "PartName" IS NOT NULL AND trim("PartName")<>''
        ORDER BY upper("PartNo"),"ResultAt" DESC,"Id" DESC;
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("DROP TABLE part_catalogs;");
}
