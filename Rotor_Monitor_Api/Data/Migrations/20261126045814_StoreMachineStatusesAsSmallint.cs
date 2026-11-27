using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class StoreMachineStatusesAsSmallint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM (
                        SELECT "Status" FROM machine_states UNION ALL SELECT "Status" FROM machine_status_events
                        UNION ALL SELECT "Status" FROM machine_status_spans) x
                        WHERE upper(btrim("Status")) NOT IN
                        ('RUN','RUNNING','ONLINE','OFFLINE','STANDBY','IDLE','IDEL','MAINTENANCE','CALCULATE','CALCULAT','ERROR','ALARM')) THEN
                        RAISE EXCEPTION 'Machine-status smallint migration rejected unknown values';
                    END IF;
                END $$;
                ALTER TABLE machine_status_events ALTER COLUMN "Status" DROP DEFAULT;
                ALTER TABLE machine_states ALTER COLUMN "Status" TYPE smallint USING CASE upper(btrim("Status"))
                    WHEN 'RUN' THEN 1 WHEN 'RUNNING' THEN 1 WHEN 'ONLINE' THEN 1 WHEN 'OFFLINE' THEN 2
                    WHEN 'STANDBY' THEN 3 WHEN 'IDLE' THEN 3 WHEN 'IDEL' THEN 3 WHEN 'MAINTENANCE' THEN 4
                    WHEN 'CALCULATE' THEN 5 WHEN 'CALCULAT' THEN 5 WHEN 'ERROR' THEN 6 WHEN 'ALARM' THEN 6 END;
                ALTER TABLE machine_status_events ALTER COLUMN "Status" TYPE smallint USING CASE upper(btrim("Status"))
                    WHEN 'RUN' THEN 1 WHEN 'RUNNING' THEN 1 WHEN 'ONLINE' THEN 1 WHEN 'OFFLINE' THEN 2
                    WHEN 'STANDBY' THEN 3 WHEN 'IDLE' THEN 3 WHEN 'IDEL' THEN 3 WHEN 'MAINTENANCE' THEN 4
                    WHEN 'CALCULATE' THEN 5 WHEN 'CALCULAT' THEN 5 WHEN 'ERROR' THEN 6 WHEN 'ALARM' THEN 6 END;
                ALTER TABLE machine_status_spans ALTER COLUMN "Status" TYPE smallint USING CASE upper(btrim("Status"))
                    WHEN 'RUN' THEN 1 WHEN 'RUNNING' THEN 1 WHEN 'ONLINE' THEN 1 WHEN 'OFFLINE' THEN 2
                    WHEN 'STANDBY' THEN 3 WHEN 'IDLE' THEN 3 WHEN 'IDEL' THEN 3 WHEN 'MAINTENANCE' THEN 4
                    WHEN 'CALCULATE' THEN 5 WHEN 'CALCULAT' THEN 5 WHEN 'ERROR' THEN 6 WHEN 'ALARM' THEN 6 END;
                ALTER TABLE machine_status_events ALTER COLUMN "Status" SET DEFAULT 5;
                ALTER TABLE machine_states ADD CONSTRAINT ck_machine_states_status CHECK ("Status" BETWEEN 1 AND 6);
                ALTER TABLE machine_status_events ADD CONSTRAINT ck_machine_status_events_status CHECK ("Status" BETWEEN 1 AND 6);
                ALTER TABLE machine_status_spans ADD CONSTRAINT ck_machine_status_spans_status CHECK ("Status" BETWEEN 1 AND 6);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE machine_states DROP CONSTRAINT ck_machine_states_status;
                ALTER TABLE machine_status_events DROP CONSTRAINT ck_machine_status_events_status;
                ALTER TABLE machine_status_spans DROP CONSTRAINT ck_machine_status_spans_status;
                ALTER TABLE machine_status_events ALTER COLUMN "Status" DROP DEFAULT;
                ALTER TABLE machine_states ALTER COLUMN "Status" TYPE text USING CASE "Status"
                    WHEN 1 THEN 'RUN' WHEN 2 THEN 'OFFLINE' WHEN 3 THEN 'STANDBY' WHEN 4 THEN 'MAINTENANCE' WHEN 5 THEN 'CALCULATE' WHEN 6 THEN 'ERROR' END;
                ALTER TABLE machine_status_events ALTER COLUMN "Status" TYPE varchar(20) USING CASE "Status"
                    WHEN 1 THEN 'RUN' WHEN 2 THEN 'OFFLINE' WHEN 3 THEN 'STANDBY' WHEN 4 THEN 'MAINTENANCE' WHEN 5 THEN 'CALCULATE' WHEN 6 THEN 'ERROR' END;
                ALTER TABLE machine_status_spans ALTER COLUMN "Status" TYPE text USING CASE "Status"
                    WHEN 1 THEN 'RUN' WHEN 2 THEN 'OFFLINE' WHEN 3 THEN 'STANDBY' WHEN 4 THEN 'MAINTENANCE' WHEN 5 THEN 'CALCULATE' WHEN 6 THEN 'ERROR' END;
                ALTER TABLE machine_status_events ALTER COLUMN "Status" SET DEFAULT 'CALCULATE';
                """);
        }
    }
}
