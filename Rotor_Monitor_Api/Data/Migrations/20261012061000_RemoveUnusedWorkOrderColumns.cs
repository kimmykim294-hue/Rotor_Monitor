using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261012061000_RemoveUnusedWorkOrderColumns")]
public sealed class RemoveUnusedWorkOrderColumns : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ModelDescription",
            table: "work_orders");

        migrationBuilder.DropColumn(
            name: "PlannedStartAt",
            table: "work_orders");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ModelDescription",
            table: "work_orders",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PlannedStartAt",
            table: "work_orders",
            type: "timestamp with time zone",
            nullable: true);
    }
}
