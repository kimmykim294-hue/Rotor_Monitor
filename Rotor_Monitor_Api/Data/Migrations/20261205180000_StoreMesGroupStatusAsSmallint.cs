using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261205180000_StoreMesGroupStatusAsSmallint")]
public sealed class StoreMesGroupStatusAsSmallint : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE mes_group_catalog ALTER COLUMN "Status" TYPE smallint USING
            CASE "Status" WHEN 'UNMAPPED' THEN 1 WHEN 'ACTIVE' THEN 2 WHEN 'IGNORED' THEN 3 END;
        ALTER TABLE mes_group_catalog ADD CONSTRAINT ck_mes_group_catalog_status CHECK ("Status" IN (1,2,3));
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE mes_group_catalog DROP CONSTRAINT ck_mes_group_catalog_status;
        ALTER TABLE mes_group_catalog ALTER COLUMN "Status" TYPE varchar(20) USING
            CASE "Status" WHEN 1 THEN 'UNMAPPED' WHEN 2 THEN 'ACTIVE' WHEN 3 THEN 'IGNORED' END;
        """);
}
