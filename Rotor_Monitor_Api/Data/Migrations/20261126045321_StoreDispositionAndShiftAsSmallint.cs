using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class StoreDispositionAndShiftAsSmallint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM production_result_events WHERE "Disposition" NOT IN
                        ('PRODUCTION','WO_OR_LINE_REJECTED','ARCHIVED_LATE')) THEN
                        RAISE EXCEPTION 'Disposition smallint migration rejected unknown values';
                    END IF;
                    IF EXISTS (SELECT 1 FROM production_result_events WHERE "Shift" NOT IN
                        ('UNASSIGNED','DAY','NIGHT')) THEN
                        RAISE EXCEPTION 'Shift smallint migration rejected unknown values';
                    END IF;
                END $$;
                ALTER TABLE production_result_events ALTER COLUMN "Disposition" DROP DEFAULT;
                ALTER TABLE production_result_events ALTER COLUMN "Disposition" TYPE smallint USING
                    CASE "Disposition" WHEN 'PRODUCTION' THEN 1 WHEN 'WO_OR_LINE_REJECTED' THEN 2 WHEN 'ARCHIVED_LATE' THEN 3 END;
                ALTER TABLE production_result_events ALTER COLUMN "Disposition" SET DEFAULT 1;
                ALTER TABLE production_result_events ALTER COLUMN "Shift" TYPE smallint USING
                    CASE "Shift" WHEN 'UNASSIGNED' THEN 0 WHEN 'DAY' THEN 1 WHEN 'NIGHT' THEN 2 END;
                ALTER TABLE production_result_events ADD CONSTRAINT ck_production_result_events_disposition CHECK ("Disposition" BETWEEN 1 AND 3);
                ALTER TABLE production_result_events ADD CONSTRAINT ck_production_result_events_shift CHECK ("Shift" BETWEEN 0 AND 2);
                DO $$ DECLARE definition text; updated text; BEGIN
                    SELECT pg_get_functiondef('project_work_order_group(production_result_events)'::regprocedure) INTO definition;
                    updated := replace(definition, 'IF e."Disposition" <> ''PRODUCTION'' THEN', 'IF e."Disposition" <> 1 THEN');
                    IF updated = definition THEN RAISE EXCEPTION 'Could not update work-order projection disposition guard'; END IF;
                    EXECUTE updated;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ DECLARE definition text; updated text; BEGIN
                    SELECT pg_get_functiondef('project_work_order_group(production_result_events)'::regprocedure) INTO definition;
                    updated := replace(definition, 'IF e."Disposition" <> 1 THEN', 'IF e."Disposition" <> ''PRODUCTION'' THEN');
                    IF updated = definition THEN RAISE EXCEPTION 'Could not restore work-order projection disposition guard'; END IF;
                    EXECUTE updated;
                END $$;
                ALTER TABLE production_result_events DROP CONSTRAINT ck_production_result_events_disposition;
                ALTER TABLE production_result_events DROP CONSTRAINT ck_production_result_events_shift;
                ALTER TABLE production_result_events ALTER COLUMN "Disposition" DROP DEFAULT;
                ALTER TABLE production_result_events ALTER COLUMN "Disposition" TYPE varchar(40) USING
                    CASE "Disposition" WHEN 1 THEN 'PRODUCTION' WHEN 2 THEN 'WO_OR_LINE_REJECTED' WHEN 3 THEN 'ARCHIVED_LATE' END;
                ALTER TABLE production_result_events ALTER COLUMN "Disposition" SET DEFAULT 'PRODUCTION';
                ALTER TABLE production_result_events ALTER COLUMN "Shift" TYPE text USING
                    CASE "Shift" WHEN 0 THEN 'UNASSIGNED' WHEN 1 THEN 'DAY' WHEN 2 THEN 'NIGHT' END;
                """);
        }
    }
}
