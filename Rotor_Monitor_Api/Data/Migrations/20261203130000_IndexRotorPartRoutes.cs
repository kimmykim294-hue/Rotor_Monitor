using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261203130000_IndexRotorPartRoutes")]
public sealed class IndexRotorPartRoutes : Migration
{
    protected override void Up(MigrationBuilder migration)
    {
        migration.DropIndex("IX_model_profile_routes_ModelProfileId_GroupName_RouteCode", "model_profile_routes");
        migration.CreateIndex("ux_rotor_part_route", "model_profile_routes",
            new[] { "ModelProfileId", "GroupName", "RouteCode", "LineName", "PartNoCondition" }, unique: true);
    }
    protected override void Down(MigrationBuilder migration)
    {
        migration.DropIndex("ux_rotor_part_route", "model_profile_routes");
        migration.CreateIndex("IX_model_profile_routes_ModelProfileId_GroupName_RouteCode", "model_profile_routes",
            new[] { "ModelProfileId", "GroupName", "RouteCode" }, unique: true);
    }
}
