using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261203110000_AddRotorPartDestination")]
public sealed class AddRotorPartDestination : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        foreach (var name in new[] { "LineName", "SectionName", "StationName" })
            migrationBuilder.AddColumn<string>(name, "model_profile_routes", type: "text", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        foreach (var name in new[] { "LineName", "SectionName", "StationName" })
            migrationBuilder.DropColumn(name, "model_profile_routes");
    }
}
