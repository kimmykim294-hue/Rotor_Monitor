using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ConstrainNumericProductionValues : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<decimal>(
                name: "CycleTimeSeconds",
                table: "production_result_events",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric",
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "RpmTotal",
                table: "production_hourly_summaries",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric");

            migrationBuilder.AlterColumn<decimal>(
                name: "CycleTimeTotalSeconds",
                table: "production_hourly_summaries",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric");

            migrationBuilder.AlterColumn<decimal>(
                name: "RpmTotal",
                table: "production_daily_summaries",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric");

            migrationBuilder.AlterColumn<decimal>(
                name: "CycleTimeTotalSeconds",
                table: "production_daily_summaries",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric");

            migrationBuilder.AlterColumn<decimal>(
                name: "Vib_p2",
                table: "balance_result_details",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric",
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "Vib_p1",
                table: "balance_result_details",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric",
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "Vib2",
                table: "balance_result_details",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric",
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "Vib1",
                table: "balance_result_details",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric",
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "ST_mass",
                table: "balance_result_details",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric",
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "ST_Phase",
                table: "balance_result_details",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric",
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "RPM_Ref",
                table: "balance_result_details",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric",
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "RPM_Min",
                table: "balance_result_details",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric",
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "RPM_Max",
                table: "balance_result_details",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric",
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "P2_mass",
                table: "balance_result_details",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric",
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "P2_Phase",
                table: "balance_result_details",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric",
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "P1_mass",
                table: "balance_result_details",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric",
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "P1_Phase",
                table: "balance_result_details",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric",
                oldNullable: true);

            migrationBuilder.Sql("""
                DO $$ BEGIN
                  IF EXISTS (SELECT 1 FROM work_orders WHERE "TargetQty" <= 0) THEN RAISE EXCEPTION 'Invalid non-positive work-order target'; END IF;
                  IF EXISTS (SELECT 1 FROM work_order_process_summaries WHERE "CurrentPassQty" < 0 OR "CurrentFailQty" < 0 OR "CurrentTestFailQty" < 0 OR "PassAttemptQty" < 0 OR "FailAttemptQty" < 0 OR "TestFailAttemptQty" < 0) THEN RAISE EXCEPTION 'Invalid negative process summary count'; END IF;
                  IF EXISTS (SELECT 1 FROM production_hourly_summaries WHERE "PassAttempts" < 0 OR "FailAttempts" < 0 OR "TestFailAttempts" < 0 OR "Output" < 0 OR "CycleTimeSamples" < 0 OR "RpmSamples" < 0) THEN RAISE EXCEPTION 'Invalid negative hourly count'; END IF;
                  IF EXISTS (SELECT 1 FROM production_daily_summaries WHERE "PassAttempts" < 0 OR "FailAttempts" < 0 OR "TestFailAttempts" < 0 OR "Output" < 0 OR "CycleTimeSamples" < 0 OR "RpmSamples" < 0) THEN RAISE EXCEPTION 'Invalid negative daily count'; END IF;
                  IF EXISTS (SELECT 1 FROM work_order_group_machines WHERE "PassQty" < 0) OR EXISTS (SELECT 1 FROM work_order_production_scopes WHERE "ResultCount" < 0) THEN RAISE EXCEPTION 'Invalid negative projection count'; END IF;
                END $$;
                ALTER TABLE work_orders ADD CONSTRAINT ck_work_orders_target_qty CHECK ("TargetQty" > 0);
                ALTER TABLE work_order_process_summaries ADD CONSTRAINT ck_work_order_process_summaries_counts CHECK ("CurrentPassQty" >= 0 AND "CurrentFailQty" >= 0 AND "CurrentTestFailQty" >= 0 AND "PassAttemptQty" >= 0 AND "FailAttemptQty" >= 0 AND "TestFailAttemptQty" >= 0);
                ALTER TABLE production_hourly_summaries ADD CONSTRAINT ck_production_hourly_summaries_counts CHECK ("PassAttempts" >= 0 AND "FailAttempts" >= 0 AND "TestFailAttempts" >= 0 AND "Output" >= 0 AND "CycleTimeSamples" >= 0 AND "RpmSamples" >= 0);
                ALTER TABLE production_daily_summaries ADD CONSTRAINT ck_production_daily_summaries_counts CHECK ("PassAttempts" >= 0 AND "FailAttempts" >= 0 AND "TestFailAttempts" >= 0 AND "Output" >= 0 AND "CycleTimeSamples" >= 0 AND "RpmSamples" >= 0);
                ALTER TABLE work_order_group_machines ADD CONSTRAINT ck_work_order_group_machines_pass_qty CHECK ("PassQty" >= 0);
                ALTER TABLE work_order_production_scopes ADD CONSTRAINT ck_work_order_production_scopes_result_count CHECK ("ResultCount" >= 0);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE work_orders DROP CONSTRAINT ck_work_orders_target_qty;
                ALTER TABLE work_order_process_summaries DROP CONSTRAINT ck_work_order_process_summaries_counts;
                ALTER TABLE production_hourly_summaries DROP CONSTRAINT ck_production_hourly_summaries_counts;
                ALTER TABLE production_daily_summaries DROP CONSTRAINT ck_production_daily_summaries_counts;
                ALTER TABLE work_order_group_machines DROP CONSTRAINT ck_work_order_group_machines_pass_qty;
                ALTER TABLE work_order_production_scopes DROP CONSTRAINT ck_work_order_production_scopes_result_count;
                """);
            migrationBuilder.AlterColumn<decimal>(
                name: "CycleTimeSeconds",
                table: "production_result_events",
                type: "numeric",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6,
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "RpmTotal",
                table: "production_hourly_summaries",
                type: "numeric",
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6);

            migrationBuilder.AlterColumn<decimal>(
                name: "CycleTimeTotalSeconds",
                table: "production_hourly_summaries",
                type: "numeric",
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6);

            migrationBuilder.AlterColumn<decimal>(
                name: "RpmTotal",
                table: "production_daily_summaries",
                type: "numeric",
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6);

            migrationBuilder.AlterColumn<decimal>(
                name: "CycleTimeTotalSeconds",
                table: "production_daily_summaries",
                type: "numeric",
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6);

            migrationBuilder.AlterColumn<decimal>(
                name: "Vib_p2",
                table: "balance_result_details",
                type: "numeric",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6,
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "Vib_p1",
                table: "balance_result_details",
                type: "numeric",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6,
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "Vib2",
                table: "balance_result_details",
                type: "numeric",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6,
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "Vib1",
                table: "balance_result_details",
                type: "numeric",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6,
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "ST_mass",
                table: "balance_result_details",
                type: "numeric",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6,
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "ST_Phase",
                table: "balance_result_details",
                type: "numeric",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6,
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "RPM_Ref",
                table: "balance_result_details",
                type: "numeric",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6,
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "RPM_Min",
                table: "balance_result_details",
                type: "numeric",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6,
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "RPM_Max",
                table: "balance_result_details",
                type: "numeric",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6,
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "P2_mass",
                table: "balance_result_details",
                type: "numeric",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6,
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "P2_Phase",
                table: "balance_result_details",
                type: "numeric",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6,
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "P1_mass",
                table: "balance_result_details",
                type: "numeric",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6,
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "P1_Phase",
                table: "balance_result_details",
                type: "numeric",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,6)",
                oldPrecision: 18,
                oldScale: 6,
                oldNullable: true);
        }
    }
}
