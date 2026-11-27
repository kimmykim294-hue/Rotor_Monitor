using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class StoreOperationalCodesAsSmallint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                  IF EXISTS (SELECT 1 FROM production_issues WHERE "Status" NOT IN ('OPEN','ACKNOWLEDGED','VERIFYING','RESOLVED')) THEN RAISE EXCEPTION 'Unknown issue Status'; END IF;
                  IF EXISTS (SELECT 1 FROM production_issues WHERE "Category" NOT IN ('WO_CLOSED_OR_FULL','LINE_LOCKED','ARCHIVED_LATE_RESULT')) THEN RAISE EXCEPTION 'Unknown issue Category'; END IF;
                  IF EXISTS (SELECT 1 FROM production_issue_actions WHERE "Action" NOT IN ('OPENED','REOPENED','ACKNOWLEDGED','CORRECTION_DETECTED','AUTO_RESOLVED','MANUALLY_RESOLVED')) THEN RAISE EXCEPTION 'Unknown issue Action'; END IF;
                  IF EXISTS (SELECT 1 FROM machines WHERE "RegistrationSource" NOT IN ('BALANCE_RESULT','PRODUCTION_RESULT','HEARTBEAT')) THEN RAISE EXCEPTION 'Unknown machine RegistrationSource'; END IF;
                  IF EXISTS (SELECT 1 FROM machine_activity_events WHERE "EventType" NOT IN ('WORK_ORDER_STARTED','WORK_ORDER_CHANGED','OPERATOR_STARTED','OPERATOR_CHANGED')) THEN RAISE EXCEPTION 'Unknown activity EventType'; END IF;
                  IF EXISTS (SELECT 1 FROM work_order_process_summaries WHERE "CompletionSource" IS NOT NULL AND "CompletionSource" NOT IN ('MES_TARGET_QUANTITY','TARGET_REACHED_ALARM','MO_NOT_INLINE_OR_CLOSED_ALARM','MANUAL','TARGET_QUANTITY')) THEN RAISE EXCEPTION 'Unknown CompletionSource'; END IF;
                END $$;
                ALTER TABLE production_issues ALTER COLUMN "Status" TYPE smallint USING CASE "Status" WHEN 'OPEN' THEN 1 WHEN 'ACKNOWLEDGED' THEN 2 WHEN 'VERIFYING' THEN 3 WHEN 'RESOLVED' THEN 4 END;
                ALTER TABLE production_issues ALTER COLUMN "Category" TYPE smallint USING CASE "Category" WHEN 'WO_CLOSED_OR_FULL' THEN 1 WHEN 'LINE_LOCKED' THEN 2 WHEN 'ARCHIVED_LATE_RESULT' THEN 3 END;
                ALTER TABLE production_issue_actions ALTER COLUMN "Action" TYPE smallint USING CASE "Action" WHEN 'OPENED' THEN 1 WHEN 'REOPENED' THEN 2 WHEN 'ACKNOWLEDGED' THEN 3 WHEN 'CORRECTION_DETECTED' THEN 4 WHEN 'AUTO_RESOLVED' THEN 5 WHEN 'MANUALLY_RESOLVED' THEN 6 END;
                ALTER TABLE machines ALTER COLUMN "RegistrationSource" TYPE smallint USING CASE "RegistrationSource" WHEN 'BALANCE_RESULT' THEN 1 WHEN 'PRODUCTION_RESULT' THEN 2 WHEN 'HEARTBEAT' THEN 3 END;
                ALTER TABLE machine_activity_events ALTER COLUMN "EventType" TYPE smallint USING CASE "EventType" WHEN 'WORK_ORDER_STARTED' THEN 1 WHEN 'WORK_ORDER_CHANGED' THEN 2 WHEN 'OPERATOR_STARTED' THEN 3 WHEN 'OPERATOR_CHANGED' THEN 4 END;
                ALTER TABLE work_order_process_summaries ALTER COLUMN "CompletionSource" TYPE smallint USING CASE "CompletionSource" WHEN 'MES_TARGET_QUANTITY' THEN 1 WHEN 'TARGET_REACHED_ALARM' THEN 2 WHEN 'MO_NOT_INLINE_OR_CLOSED_ALARM' THEN 3 WHEN 'MANUAL' THEN 4 WHEN 'TARGET_QUANTITY' THEN 5 END;
                ALTER TABLE production_issues ADD CONSTRAINT ck_production_issues_status CHECK ("Status" BETWEEN 1 AND 4), ADD CONSTRAINT ck_production_issues_category CHECK ("Category" BETWEEN 1 AND 3);
                ALTER TABLE production_issue_actions ADD CONSTRAINT ck_production_issue_actions_action CHECK ("Action" BETWEEN 1 AND 6);
                ALTER TABLE machines ADD CONSTRAINT ck_machines_registration_source CHECK ("RegistrationSource" BETWEEN 1 AND 3);
                ALTER TABLE machine_activity_events ADD CONSTRAINT ck_machine_activity_events_event_type CHECK ("EventType" BETWEEN 1 AND 4);
                ALTER TABLE work_order_process_summaries ADD CONSTRAINT ck_work_order_process_summaries_completion_source CHECK ("CompletionSource" BETWEEN 1 AND 5);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE production_issues DROP CONSTRAINT ck_production_issues_status, DROP CONSTRAINT ck_production_issues_category;
                ALTER TABLE production_issue_actions DROP CONSTRAINT ck_production_issue_actions_action;
                ALTER TABLE machines DROP CONSTRAINT ck_machines_registration_source;
                ALTER TABLE machine_activity_events DROP CONSTRAINT ck_machine_activity_events_event_type;
                ALTER TABLE work_order_process_summaries DROP CONSTRAINT ck_work_order_process_summaries_completion_source;
                ALTER TABLE production_issues ALTER COLUMN "Status" TYPE varchar(20) USING CASE "Status" WHEN 1 THEN 'OPEN' WHEN 2 THEN 'ACKNOWLEDGED' WHEN 3 THEN 'VERIFYING' WHEN 4 THEN 'RESOLVED' END;
                ALTER TABLE production_issues ALTER COLUMN "Category" TYPE varchar(40) USING CASE "Category" WHEN 1 THEN 'WO_CLOSED_OR_FULL' WHEN 2 THEN 'LINE_LOCKED' WHEN 3 THEN 'ARCHIVED_LATE_RESULT' END;
                ALTER TABLE production_issue_actions ALTER COLUMN "Action" TYPE varchar(40) USING CASE "Action" WHEN 1 THEN 'OPENED' WHEN 2 THEN 'REOPENED' WHEN 3 THEN 'ACKNOWLEDGED' WHEN 4 THEN 'CORRECTION_DETECTED' WHEN 5 THEN 'AUTO_RESOLVED' WHEN 6 THEN 'MANUALLY_RESOLVED' END;
                ALTER TABLE machines ALTER COLUMN "RegistrationSource" TYPE text USING CASE "RegistrationSource" WHEN 1 THEN 'BALANCE_RESULT' WHEN 2 THEN 'PRODUCTION_RESULT' WHEN 3 THEN 'HEARTBEAT' END;
                ALTER TABLE machine_activity_events ALTER COLUMN "EventType" TYPE text USING CASE "EventType" WHEN 1 THEN 'WORK_ORDER_STARTED' WHEN 2 THEN 'WORK_ORDER_CHANGED' WHEN 3 THEN 'OPERATOR_STARTED' WHEN 4 THEN 'OPERATOR_CHANGED' END;
                ALTER TABLE work_order_process_summaries ALTER COLUMN "CompletionSource" TYPE varchar(40) USING CASE "CompletionSource" WHEN 1 THEN 'MES_TARGET_QUANTITY' WHEN 2 THEN 'TARGET_REACHED_ALARM' WHEN 3 THEN 'MO_NOT_INLINE_OR_CLOSED_ALARM' WHEN 4 THEN 'MANUAL' WHEN 5 THEN 'TARGET_QUANTITY' END;
                """);
        }
    }
}
