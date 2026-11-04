using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;
using RotorMonitor.Api.Data;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261012060000_AddMachineMaster")]
public sealed class AddMachineMaster : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "machines",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy",
                        NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                MachineId = table.Column<string>(type: "text", nullable: false),
                MachineName = table.Column<string>(type: "text", nullable: false),
                GroupName = table.Column<string>(type: "text", nullable: true),
                LineName = table.Column<string>(type: "text", nullable: true),
                StationName = table.Column<string>(type: "text", nullable: true),
                MacAddress = table.Column<string>(type: "text", nullable: true),
                IsActive = table.Column<bool>(type: "boolean", nullable: false),
                RegistrationSource = table.Column<string>(type: "text", nullable: false),
                FirstSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                LastSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_machines", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_machines_IsActive_GroupName_LineName",
            table: "machines",
            columns: new[] { "IsActive", "GroupName", "LineName" });

        migrationBuilder.CreateIndex(
            name: "IX_machines_MachineId",
            table: "machines",
            column: "MachineId",
            unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "machines");
    }
}
