using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261202170000_AddModelProfiles")]
public sealed class AddModelProfiles : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(name: "model_profiles", columns: table => new
        {
            Id = table.Column<long>(type: "bigint", nullable: false).Annotation("Npgsql:ValueGenerationStrategy", Npgsql.EntityFrameworkCore.PostgreSQL.Metadata.NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
            ModelName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
            ModelDescription = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
            ProcessType = table.Column<short>(type: "smallint", maxLength: 50, nullable: false),
            Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
            SourceType = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
            SourceWorkOrder = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
            CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
            ConfirmedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
            ConfirmedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
            IsActive = table.Column<bool>(type: "boolean", nullable: false),
            CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
            UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
        }, constraints: table => table.PrimaryKey("PK_model_profiles", x => x.Id));
        migrationBuilder.CreateTable(name: "model_profile_routes", columns: table => new
        {
            Id = table.Column<long>(type: "bigint", nullable: false).Annotation("Npgsql:ValueGenerationStrategy", Npgsql.EntityFrameworkCore.PostgreSQL.Metadata.NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
            ModelProfileId = table.Column<long>(type: "bigint", nullable: false),
            GroupName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
            RouteCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
            RouteName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
            StepSequence = table.Column<int>(type: "integer", nullable: true),
            PartNoCondition = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
            PartNameCondition = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
            IsActive = table.Column<bool>(type: "boolean", nullable: false)
        }, constraints: table => { table.PrimaryKey("PK_model_profile_routes", x => x.Id); table.ForeignKey("FK_model_profile_routes_model_profiles_ModelProfileId", x => x.ModelProfileId, "model_profiles", "Id", onDelete: ReferentialAction.Cascade); });
        migrationBuilder.CreateIndex("IX_model_profiles_ModelName_ProcessType", "model_profiles", new[] { "ModelName", "ProcessType" }, unique: true);
        migrationBuilder.CreateIndex("IX_model_profiles_Status_IsActive", "model_profiles", new[] { "Status", "IsActive" });
        migrationBuilder.CreateIndex("IX_model_profile_routes_ModelProfileId_GroupName_RouteCode", "model_profile_routes", new[] { "ModelProfileId", "GroupName", "RouteCode" }, unique: true);
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    { migrationBuilder.DropTable("model_profile_routes"); migrationBuilder.DropTable("model_profiles"); }
}
