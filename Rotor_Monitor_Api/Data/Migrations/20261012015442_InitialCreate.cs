using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "balance_result_events",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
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
                    CycleTimeSeconds = table.Column<decimal>(type: "numeric", nullable: true),
                    Rpm = table.Column<decimal>(type: "numeric", nullable: true),
                    FailureCode = table.Column<string>(type: "text", nullable: true),
                    FailureMessage = table.Column<string>(type: "text", nullable: true),
                    FailedStep = table.Column<string>(type: "text", nullable: true),
                    MeasurementsJson = table.Column<string>(type: "jsonb", nullable: false),
                    SubProgram = table.Column<string>(type: "text", nullable: true),
                    SubProgramVersion = table.Column<string>(type: "text", nullable: true),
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
                    table.PrimaryKey("PK_balance_result_events", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "machine_states",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MachineId = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    CurrentWorkOrder = table.Column<string>(type: "text", nullable: true),
                    ProgramVersion = table.Column<string>(type: "text", nullable: true),
                    LastHeartbeatAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_machine_states", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "serial_latest_results",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    WorkOrder = table.Column<string>(type: "text", nullable: false),
                    SerialNumber = table.Column<string>(type: "text", nullable: false),
                    BalanceResultEventId = table.Column<long>(type: "bigint", nullable: false),
                    AttemptNo = table.Column<int>(type: "integer", nullable: false),
                    Result = table.Column<string>(type: "text", nullable: false),
                    MachineId = table.Column<string>(type: "text", nullable: false),
                    ResultAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_serial_latest_results", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "work_orders",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    WorkOrderNumber = table.Column<string>(type: "text", nullable: false),
                    Model = table.Column<string>(type: "text", nullable: false),
                    ModelDescription = table.Column<string>(type: "text", nullable: true),
                    TargetQty = table.Column<int>(type: "integer", nullable: false),
                    ActualQty = table.Column<int>(type: "integer", nullable: false),
                    CurrentPassQty = table.Column<int>(type: "integer", nullable: false),
                    CurrentFailQty = table.Column<int>(type: "integer", nullable: false),
                    PassAttemptQty = table.Column<int>(type: "integer", nullable: false),
                    FailAttemptQty = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    PlannedStartAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FirstResultAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastResultAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PurgeAfter = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_work_orders", x => x.Id);
                });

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
                name: "IX_balance_result_events_WorkOrder_ResultAt",
                table: "balance_result_events",
                columns: new[] { "WorkOrder", "ResultAt" });

            migrationBuilder.CreateIndex(
                name: "IX_balance_result_events_WorkOrder_SerialNumber_AttemptNo",
                table: "balance_result_events",
                columns: new[] { "WorkOrder", "SerialNumber", "AttemptNo" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_machine_states_MachineId",
                table: "machine_states",
                column: "MachineId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_serial_latest_results_MachineId_ResultAt",
                table: "serial_latest_results",
                columns: new[] { "MachineId", "ResultAt" });

            migrationBuilder.CreateIndex(
                name: "IX_serial_latest_results_WorkOrder_SerialNumber",
                table: "serial_latest_results",
                columns: new[] { "WorkOrder", "SerialNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_work_orders_Status_PurgeAfter",
                table: "work_orders",
                columns: new[] { "Status", "PurgeAfter" });

            migrationBuilder.CreateIndex(
                name: "IX_work_orders_WorkOrderNumber",
                table: "work_orders",
                column: "WorkOrderNumber",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "balance_result_events");

            migrationBuilder.DropTable(
                name: "machine_states");

            migrationBuilder.DropTable(
                name: "serial_latest_results");

            migrationBuilder.DropTable(
                name: "work_orders");
        }
    }
}
