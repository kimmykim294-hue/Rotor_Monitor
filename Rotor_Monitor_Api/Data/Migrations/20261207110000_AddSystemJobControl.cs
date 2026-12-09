using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261207110000_AddSystemJobControl")]
public sealed class AddSystemJobControl : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE system_job_status (
            job_name varchar(100) PRIMARY KEY,
            instance_id varchar(200) NOT NULL,
            status varchar(30) NOT NULL,
            last_started_at timestamptz,
            last_completed_at timestamptz,
            last_succeeded_at timestamptz,
            last_heartbeat_at timestamptz NOT NULL,
            last_duration_ms bigint,
            last_processed_count integer NOT NULL DEFAULT 0,
            consecutive_failures integer NOT NULL DEFAULT 0,
            last_error varchar(2000),
            updated_at timestamptz NOT NULL,
            CONSTRAINT ck_system_job_status CHECK (status IN ('RUNNING','HEALTHY','DEGRADED','DISABLED'))
        );
        CREATE INDEX ix_system_job_status_health ON system_job_status(status,last_heartbeat_at);

        ALTER TABLE mes_delivery
            ADD COLUMN next_retry_at timestamptz;
        CREATE INDEX ix_mes_delivery_worker_due ON mes_delivery(next_retry_at,updated_at,result_id)
            WHERE state IN (1,2,3,4,5,6,7);
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP INDEX ix_mes_delivery_worker_due;
        ALTER TABLE mes_delivery DROP COLUMN next_retry_at;
        DROP TABLE system_job_status;
        """);
}
