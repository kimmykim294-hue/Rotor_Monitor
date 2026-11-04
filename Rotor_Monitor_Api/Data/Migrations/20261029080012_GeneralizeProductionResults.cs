using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable
#pragma warning disable CS0162

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class GeneralizeProductionResults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE balance_result_events RENAME TO production_result_events;
                ALTER TABLE production_result_events ADD COLUMN "SchemaVersion" integer NOT NULL DEFAULT 1;
                ALTER TABLE production_result_events ADD COLUMN "ProcessType" text NOT NULL DEFAULT 'ACTIVE_BALANCE';
                ALTER TABLE production_result_events ADD COLUMN "OperationCode" text NOT NULL DEFAULT 'ACTIVE_BALANCE';
                DROP INDEX "IX_balance_result_events_WorkOrder_SerialNumber_AttemptNo";
                CREATE UNIQUE INDEX "IX_production_result_events_Process_Operation_WorkOrder_Serial_Attempt" ON production_result_events ("ProcessType", "OperationCode", "WorkOrder", "SerialNumber", "AttemptNo");
                CREATE INDEX "IX_production_result_events_ProcessType_ResultAt" ON production_result_events ("ProcessType", "ResultAt");
                ALTER TABLE machines ADD COLUMN "ProcessType" varchar(50) NOT NULL DEFAULT 'ACTIVE_BALANCE';
                ALTER TABLE serial_latest_results RENAME COLUMN "BalanceResultEventId" TO "ProductionResultEventId";
                ALTER TABLE serial_latest_results ADD COLUMN "ProcessType" text NOT NULL DEFAULT 'ACTIVE_BALANCE';
                ALTER TABLE serial_latest_results ADD COLUMN "OperationCode" text NOT NULL DEFAULT 'ACTIVE_BALANCE';
                DROP INDEX "IX_serial_latest_results_WorkOrder_SerialNumber";
                CREATE UNIQUE INDEX "IX_serial_latest_results_Process_Operation_WorkOrder_Serial" ON serial_latest_results ("ProcessType", "OperationCode", "WorkOrder", "SerialNumber");
                ALTER TABLE production_hourly_summaries ADD COLUMN "ProcessType" text NOT NULL DEFAULT 'ACTIVE_BALANCE';
                ALTER TABLE production_hourly_summaries ADD COLUMN "OperationCode" text NOT NULL DEFAULT 'ACTIVE_BALANCE';
                DROP INDEX "IX_production_hourly_summaries_BucketStart_MachineId_WorkOrder";
                CREATE UNIQUE INDEX "IX_production_hourly_summaries_Bucket_Machine_WorkOrder_Process_Operation" ON production_hourly_summaries ("BucketStart", "MachineId", "WorkOrder", "ProcessType", "OperationCode");
                ALTER TABLE production_daily_summaries ADD COLUMN "ProcessType" text NOT NULL DEFAULT 'ACTIVE_BALANCE';
                ALTER TABLE production_daily_summaries ADD COLUMN "OperationCode" text NOT NULL DEFAULT 'ACTIVE_BALANCE';
                DROP INDEX "IX_production_daily_summaries_ProductionDate_MachineId_WorkOrd~";
                CREATE UNIQUE INDEX "IX_production_daily_summaries_Date_Machine_WorkOrder_Process_Operation" ON production_daily_summaries ("ProductionDate", "MachineId", "WorkOrder", "ProcessType", "OperationCode");
                """);
            return;
            migrationBuilder.DropTable(
                name: "balance_result_events");

            migrationBuilder.DropIndex(
                name: "IX_serial_latest_results_WorkOrder_SerialNumber",
                table: "serial_latest_results");

            migrationBuilder.DropIndex(
                name: "IX_production_hourly_summaries_BucketStart_MachineId_WorkOrder",
                table: "production_hourly_summaries");

            migrationBuilder.DropIndex(
                name: "IX_production_daily_summaries_ProductionDate_MachineId_WorkOrd~",
                table: "production_daily_summaries");

            migrationBuilder.RenameColumn(
                name: "BalanceResultEventId",
                table: "serial_latest_results",
                newName: "ProductionResultEventId");

            migrationBuilder.AddColumn<string>(
                name: "OperationCode",
                table: "serial_latest_results",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ProcessType",
                table: "serial_latest_results",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "OperationCode",
                table: "production_hourly_summaries",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ProcessType",
                table: "production_hourly_summaries",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "OperationCode",
                table: "production_daily_summaries",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ProcessType",
                table: "production_daily_summaries",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ProcessType",
                table: "machines",
                type: "character varying(50)",
                maxLength: 50,
                nullable: false,
                defaultValue: "ACTIVE_BALANCE");

            migrationBuilder.CreateTable(
                name: "production_result_events",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    SchemaVersion = table.Column<int>(type: "integer", nullable: false),
                    ProcessType = table.Column<string>(type: "text", nullable: false),
                    OperationCode = table.Column<string>(type: "text", nullable: false),
                    ResultAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    MachineId = table.Column<string>(type: "text", nullable: false),
                    MachineName = table.Column<string>(type: "text", nullable: false),
                    GroupName = table.Column<string>(type: "text", nullable: true),
                    LineName = table.Column<string>(type: "text", nullable: true),
                    StationName = table.Column<string>(type: "text", nullable: true),
                    OperatorId = table.Column<string>(type: "text", nullable: true),
                    MacAddress = table.Column<string>(type: "text", nullable: true),
                    WorkOrder = table.Column<string>(type: "text", nullable: false),
                    SerialNumber = table.Column<string>(type: "text", nullable: false),
                    AttemptNo = table.Column<int>(type: "integer", nullable: false),
                    Result = table.Column<string>(type: "text", nullable: false),
                    Disposition = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false, defaultValue: "PRODUCTION"),
                    CycleTimeSeconds = table.Column<decimal>(type: "numeric", nullable: true),
                    FailureCode = table.Column<string>(type: "text", nullable: true),
                    FailureMessage = table.Column<string>(type: "text", nullable: true),
                    FailedStep = table.Column<string>(type: "text", nullable: true),
                    P1_mass = table.Column<decimal>(type: "numeric", nullable: true),
                    P1_Phase = table.Column<decimal>(type: "numeric", nullable: true),
                    P2_mass = table.Column<decimal>(type: "numeric", nullable: true),
                    P2_Phase = table.Column<decimal>(type: "numeric", nullable: true),
                    ST_mass = table.Column<decimal>(type: "numeric", nullable: true),
                    ST_Phase = table.Column<decimal>(type: "numeric", nullable: true),
                    Vib1 = table.Column<decimal>(type: "numeric", nullable: true),
                    Vib_p1 = table.Column<decimal>(type: "numeric", nullable: true),
                    Vib2 = table.Column<decimal>(type: "numeric", nullable: true),
                    Vib_p2 = table.Column<decimal>(type: "numeric", nullable: true),
                    RPM_Ref = table.Column<decimal>(type: "numeric", nullable: true),
                    RPM_Max = table.Column<decimal>(type: "numeric", nullable: true),
                    RPM_Min = table.Column<decimal>(type: "numeric", nullable: true),
                    SubProgram = table.Column<string>(type: "text", nullable: true),
                    SubProgramVersion = table.Column<string>(type: "text", nullable: true),
                    PartNo = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    PartName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    ItemLogId = table.Column<string>(type: "text", nullable: true),
                    InlineCkbmId = table.Column<string>(type: "text", nullable: true),
                    KpidCkbmId = table.Column<string>(type: "text", nullable: true),
                    JigIdsJson = table.Column<string>(type: "jsonb", nullable: false),
                    PointInspection = table.Column<string>(type: "text", nullable: true),
                    SourceLogId = table.Column<string>(type: "text", nullable: true),
                    TestItemFilePath = table.Column<string>(type: "text", nullable: true),
                    LogDataFilePath = table.Column<string>(type: "text", nullable: true),
                    Shift = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_production_result_events", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_serial_latest_results_ProcessType_OperationCode_WorkOrder_S~",
                table: "serial_latest_results",
                columns: new[] { "ProcessType", "OperationCode", "WorkOrder", "SerialNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_production_hourly_summaries_BucketStart_MachineId_WorkOrder~",
                table: "production_hourly_summaries",
                columns: new[] { "BucketStart", "MachineId", "WorkOrder", "ProcessType", "OperationCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_production_daily_summaries_ProductionDate_MachineId_WorkOrd~",
                table: "production_daily_summaries",
                columns: new[] { "ProductionDate", "MachineId", "WorkOrder", "ProcessType", "OperationCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_production_result_events_Disposition_ReceivedAt",
                table: "production_result_events",
                columns: new[] { "Disposition", "ReceivedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_production_result_events_EventId",
                table: "production_result_events",
                column: "EventId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_production_result_events_MachineId_ResultAt",
                table: "production_result_events",
                columns: new[] { "MachineId", "ResultAt" });

            migrationBuilder.CreateIndex(
                name: "IX_production_result_events_MachineId_SourceLogId",
                table: "production_result_events",
                columns: new[] { "MachineId", "SourceLogId" },
                unique: true,
                filter: "\"SourceLogId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_production_result_events_ProcessType_OperationCode_WorkOrde~",
                table: "production_result_events",
                columns: new[] { "ProcessType", "OperationCode", "WorkOrder", "SerialNumber", "AttemptNo" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_production_result_events_ProcessType_ResultAt",
                table: "production_result_events",
                columns: new[] { "ProcessType", "ResultAt" });

            migrationBuilder.CreateIndex(
                name: "IX_production_result_events_Result_ResultAt",
                table: "production_result_events",
                columns: new[] { "Result", "ResultAt" });

            migrationBuilder.CreateIndex(
                name: "IX_production_result_events_ResultAt",
                table: "production_result_events",
                column: "ResultAt");

            migrationBuilder.CreateIndex(
                name: "IX_production_result_events_SerialNumber",
                table: "production_result_events",
                column: "SerialNumber");

            migrationBuilder.CreateIndex(
                name: "IX_production_result_events_Shift_ResultAt",
                table: "production_result_events",
                columns: new[] { "Shift", "ResultAt" });

            migrationBuilder.CreateIndex(
                name: "IX_production_result_events_WorkOrder_ResultAt",
                table: "production_result_events",
                columns: new[] { "WorkOrder", "ResultAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP INDEX "IX_production_daily_summaries_Date_Machine_WorkOrder_Process_Operation";
                ALTER TABLE production_daily_summaries DROP COLUMN "OperationCode", DROP COLUMN "ProcessType";
                CREATE UNIQUE INDEX "IX_production_daily_summaries_ProductionDate_MachineId_WorkOrd~" ON production_daily_summaries ("ProductionDate", "MachineId", "WorkOrder");
                DROP INDEX "IX_production_hourly_summaries_Bucket_Machine_WorkOrder_Process_Operation";
                ALTER TABLE production_hourly_summaries DROP COLUMN "OperationCode", DROP COLUMN "ProcessType";
                CREATE UNIQUE INDEX "IX_production_hourly_summaries_BucketStart_MachineId_WorkOrder" ON production_hourly_summaries ("BucketStart", "MachineId", "WorkOrder");
                DROP INDEX "IX_serial_latest_results_Process_Operation_WorkOrder_Serial";
                ALTER TABLE serial_latest_results DROP COLUMN "OperationCode", DROP COLUMN "ProcessType";
                ALTER TABLE serial_latest_results RENAME COLUMN "ProductionResultEventId" TO "BalanceResultEventId";
                CREATE UNIQUE INDEX "IX_serial_latest_results_WorkOrder_SerialNumber" ON serial_latest_results ("WorkOrder", "SerialNumber");
                ALTER TABLE machines DROP COLUMN "ProcessType";
                DROP INDEX "IX_production_result_events_ProcessType_ResultAt";
                DROP INDEX "IX_production_result_events_Process_Operation_WorkOrder_Serial_Attempt";
                ALTER TABLE production_result_events DROP COLUMN "OperationCode", DROP COLUMN "ProcessType", DROP COLUMN "SchemaVersion";
                ALTER TABLE production_result_events RENAME TO balance_result_events;
                CREATE UNIQUE INDEX "IX_balance_result_events_WorkOrder_SerialNumber_AttemptNo" ON balance_result_events ("WorkOrder", "SerialNumber", "AttemptNo");
                """);
            return;
            migrationBuilder.DropTable(
                name: "production_result_events");

            migrationBuilder.DropIndex(
                name: "IX_serial_latest_results_ProcessType_OperationCode_WorkOrder_S~",
                table: "serial_latest_results");

            migrationBuilder.DropIndex(
                name: "IX_production_hourly_summaries_BucketStart_MachineId_WorkOrder~",
                table: "production_hourly_summaries");

            migrationBuilder.DropIndex(
                name: "IX_production_daily_summaries_ProductionDate_MachineId_WorkOrd~",
                table: "production_daily_summaries");

            migrationBuilder.DropColumn(
                name: "OperationCode",
                table: "serial_latest_results");

            migrationBuilder.DropColumn(
                name: "ProcessType",
                table: "serial_latest_results");

            migrationBuilder.DropColumn(
                name: "OperationCode",
                table: "production_hourly_summaries");

            migrationBuilder.DropColumn(
                name: "ProcessType",
                table: "production_hourly_summaries");

            migrationBuilder.DropColumn(
                name: "OperationCode",
                table: "production_daily_summaries");

            migrationBuilder.DropColumn(
                name: "ProcessType",
                table: "production_daily_summaries");

            migrationBuilder.DropColumn(
                name: "ProcessType",
                table: "machines");

            migrationBuilder.RenameColumn(
                name: "ProductionResultEventId",
                table: "serial_latest_results",
                newName: "BalanceResultEventId");

            migrationBuilder.CreateTable(
                name: "balance_result_events",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AttemptNo = table.Column<int>(type: "integer", nullable: false),
                    CycleTimeSeconds = table.Column<decimal>(type: "numeric", nullable: true),
                    Disposition = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false, defaultValue: "PRODUCTION"),
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    FailedStep = table.Column<string>(type: "text", nullable: true),
                    FailureCode = table.Column<string>(type: "text", nullable: true),
                    FailureMessage = table.Column<string>(type: "text", nullable: true),
                    GroupName = table.Column<string>(type: "text", nullable: true),
                    InlineCkbmId = table.Column<string>(type: "text", nullable: true),
                    ItemLogId = table.Column<string>(type: "text", nullable: true),
                    JigIdsJson = table.Column<string>(type: "jsonb", nullable: false),
                    KpidCkbmId = table.Column<string>(type: "text", nullable: true),
                    LineName = table.Column<string>(type: "text", nullable: true),
                    LogDataFilePath = table.Column<string>(type: "text", nullable: true),
                    MacAddress = table.Column<string>(type: "text", nullable: true),
                    MachineId = table.Column<string>(type: "text", nullable: false),
                    MachineName = table.Column<string>(type: "text", nullable: false),
                    OperatorId = table.Column<string>(type: "text", nullable: true),
                    P1_mass = table.Column<decimal>(type: "numeric", nullable: true),
                    P1_Phase = table.Column<decimal>(type: "numeric", nullable: true),
                    P2_mass = table.Column<decimal>(type: "numeric", nullable: true),
                    P2_Phase = table.Column<decimal>(type: "numeric", nullable: true),
                    PartName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    PartNo = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    PointInspection = table.Column<string>(type: "text", nullable: true),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Result = table.Column<string>(type: "text", nullable: false),
                    ResultAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RPM_Max = table.Column<decimal>(type: "numeric", nullable: true),
                    RPM_Min = table.Column<decimal>(type: "numeric", nullable: true),
                    RPM_Ref = table.Column<decimal>(type: "numeric", nullable: true),
                    SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SerialNumber = table.Column<string>(type: "text", nullable: false),
                    Shift = table.Column<string>(type: "text", nullable: false),
                    SourceLogId = table.Column<string>(type: "text", nullable: true),
                    ST_mass = table.Column<decimal>(type: "numeric", nullable: true),
                    ST_Phase = table.Column<decimal>(type: "numeric", nullable: true),
                    StationName = table.Column<string>(type: "text", nullable: true),
                    SubProgram = table.Column<string>(type: "text", nullable: true),
                    SubProgramVersion = table.Column<string>(type: "text", nullable: true),
                    TestItemFilePath = table.Column<string>(type: "text", nullable: true),
                    Vib1 = table.Column<decimal>(type: "numeric", nullable: true),
                    Vib2 = table.Column<decimal>(type: "numeric", nullable: true),
                    Vib_p1 = table.Column<decimal>(type: "numeric", nullable: true),
                    Vib_p2 = table.Column<decimal>(type: "numeric", nullable: true),
                    WorkOrder = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_balance_result_events", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_serial_latest_results_WorkOrder_SerialNumber",
                table: "serial_latest_results",
                columns: new[] { "WorkOrder", "SerialNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_production_hourly_summaries_BucketStart_MachineId_WorkOrder",
                table: "production_hourly_summaries",
                columns: new[] { "BucketStart", "MachineId", "WorkOrder" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_production_daily_summaries_ProductionDate_MachineId_WorkOrd~",
                table: "production_daily_summaries",
                columns: new[] { "ProductionDate", "MachineId", "WorkOrder" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_balance_result_events_Disposition_ReceivedAt",
                table: "balance_result_events",
                columns: new[] { "Disposition", "ReceivedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_balance_result_events_EventId",
                table: "balance_result_events",
                column: "EventId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_balance_result_events_MachineId_ResultAt",
                table: "balance_result_events",
                columns: new[] { "MachineId", "ResultAt" });

            migrationBuilder.CreateIndex(
                name: "IX_balance_result_events_MachineId_SourceLogId",
                table: "balance_result_events",
                columns: new[] { "MachineId", "SourceLogId" },
                unique: true,
                filter: "\"SourceLogId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_balance_result_events_Result_ResultAt",
                table: "balance_result_events",
                columns: new[] { "Result", "ResultAt" });

            migrationBuilder.CreateIndex(
                name: "IX_balance_result_events_ResultAt",
                table: "balance_result_events",
                column: "ResultAt");

            migrationBuilder.CreateIndex(
                name: "IX_balance_result_events_SerialNumber",
                table: "balance_result_events",
                column: "SerialNumber");

            migrationBuilder.CreateIndex(
                name: "IX_balance_result_events_Shift_ResultAt",
                table: "balance_result_events",
                columns: new[] { "Shift", "ResultAt" });

            migrationBuilder.CreateIndex(
                name: "IX_balance_result_events_WorkOrder_ResultAt",
                table: "balance_result_events",
                columns: new[] { "WorkOrder", "ResultAt" });

            migrationBuilder.CreateIndex(
                name: "IX_balance_result_events_WorkOrder_SerialNumber_AttemptNo",
                table: "balance_result_events",
                columns: new[] { "WorkOrder", "SerialNumber", "AttemptNo" },
                unique: true);
        }
    }
}
