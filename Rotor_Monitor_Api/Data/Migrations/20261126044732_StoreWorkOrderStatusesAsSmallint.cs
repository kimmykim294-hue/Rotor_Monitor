using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class StoreWorkOrderStatusesAsSmallint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM work_orders WHERE "Status" NOT IN ('ACTIVE','COMPLETED','ARCHIVED'))
                       OR EXISTS (SELECT 1 FROM work_order_process_summaries WHERE "Status" NOT IN ('ACTIVE','COMPLETED','ARCHIVED')) THEN
                        RAISE EXCEPTION 'Work-order status smallint migration rejected unknown values';
                    END IF;
                END $$;
                ALTER TABLE work_orders ALTER COLUMN "Status" DROP DEFAULT;
                ALTER TABLE work_order_process_summaries ALTER COLUMN "Status" DROP DEFAULT;
                ALTER TABLE work_orders ALTER COLUMN "Status" TYPE smallint USING
                    CASE "Status" WHEN 'ACTIVE' THEN 1 WHEN 'COMPLETED' THEN 2 WHEN 'ARCHIVED' THEN 3 END;
                ALTER TABLE work_order_process_summaries ALTER COLUMN "Status" TYPE smallint USING
                    CASE "Status" WHEN 'ACTIVE' THEN 1 WHEN 'COMPLETED' THEN 2 WHEN 'ARCHIVED' THEN 3 END;
                ALTER TABLE work_orders ADD CONSTRAINT ck_work_orders_status CHECK ("Status" BETWEEN 1 AND 3);
                ALTER TABLE work_order_process_summaries ADD CONSTRAINT ck_work_order_process_summaries_status CHECK ("Status" BETWEEN 1 AND 3);
                ALTER TABLE work_orders ALTER COLUMN "Status" SET DEFAULT 1;
                ALTER TABLE work_order_process_summaries ALTER COLUMN "Status" SET DEFAULT 1;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE work_orders DROP CONSTRAINT ck_work_orders_status;
                ALTER TABLE work_order_process_summaries DROP CONSTRAINT ck_work_order_process_summaries_status;
                ALTER TABLE work_orders ALTER COLUMN "Status" DROP DEFAULT;
                ALTER TABLE work_order_process_summaries ALTER COLUMN "Status" DROP DEFAULT;
                ALTER TABLE work_orders ALTER COLUMN "Status" TYPE text USING
                    CASE "Status" WHEN 1 THEN 'ACTIVE' WHEN 2 THEN 'COMPLETED' WHEN 3 THEN 'ARCHIVED' END;
                ALTER TABLE work_order_process_summaries ALTER COLUMN "Status" TYPE text USING
                    CASE "Status" WHEN 1 THEN 'ACTIVE' WHEN 2 THEN 'COMPLETED' WHEN 3 THEN 'ARCHIVED' END;
                ALTER TABLE work_orders ALTER COLUMN "Status" SET DEFAULT 'ACTIVE';
                ALTER TABLE work_order_process_summaries ALTER COLUMN "Status" SET DEFAULT 'ACTIVE';
                """);
        }
    }
}
