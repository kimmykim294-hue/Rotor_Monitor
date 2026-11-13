using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;
namespace Rotor_Monitor_Api.Data.Migrations;
[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261112000300_ScopeProductionIssuesByProcess")]
public class ScopeProductionIssuesByProcess:Migration {
    protected override void Up(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("""
        ALTER TABLE production_issues ADD COLUMN "ProcessType" text NULL;
        UPDATE production_issues i SET "ProcessType"=e."ProcessType" FROM production_result_events e WHERE e."EventId"=i."LastEventId";
        CREATE INDEX ix_production_issues_process_seen ON production_issues ("ProcessType","LastSeenAt");
        """);
    protected override void Down(MigrationBuilder migrationBuilder)=>migrationBuilder.Sql("""
        DROP INDEX ix_production_issues_process_seen;
        ALTER TABLE production_issues DROP COLUMN "ProcessType";
        """);
}
