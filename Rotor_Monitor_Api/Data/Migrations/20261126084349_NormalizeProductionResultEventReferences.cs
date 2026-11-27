using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Rotor_Monitor_Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class NormalizeProductionResultEventReferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM production_result_events e
                        LEFT JOIN machines m ON m."Id"=e."MachineRefId"
                        LEFT JOIN work_orders w ON w."Id"=e."WorkOrderRefId"
                        WHERE m."MachineId" IS DISTINCT FROM e."MachineId"
                           OR w."WorkOrderNumber" IS DISTINCT FROM e."WorkOrder"
                    ) THEN
                        RAISE EXCEPTION 'Production event references do not match legacy machine/WO values.';
                    END IF;
                END $$;
                """);
            migrationBuilder.Sql(ReferenceProjectionSql);
            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_production_result_events_MachineId_ResultAt\";");

            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_production_result_events_MachineId_ResultAt_Id\";");

            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_production_result_events_MachineId_SourceLogId\";");

            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_production_result_events_ProcessType_OperationCode_WorkOrde~\";");

            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_production_result_events_WorkOrder_ProcessType_ResultAt_Id\";");

            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_production_result_events_WorkOrder_ResultAt\";");

            migrationBuilder.DropColumn(
                name: "MachineId",
                table: "production_result_events");

            migrationBuilder.DropColumn(
                name: "WorkOrder",
                table: "production_result_events");

            migrationBuilder.CreateIndex(
                name: "IX_production_result_events_MachineRefId_SourceLogId",
                table: "production_result_events",
                columns: new[] { "MachineRefId", "SourceLogId" },
                unique: true,
                filter: "\"SourceLogId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_production_result_events_ProcessType_OperationCode_WorkOrde~",
                table: "production_result_events",
                columns: new[] { "ProcessType", "OperationCode", "WorkOrderRefId", "SerialNumber", "AttemptNo" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_production_result_events_WorkOrderRefId_ResultAt",
                table: "production_result_events",
                columns: new[] { "WorkOrderRefId", "ResultAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_production_result_events_MachineRefId_SourceLogId",
                table: "production_result_events");

            migrationBuilder.DropIndex(
                name: "IX_production_result_events_ProcessType_OperationCode_WorkOrde~",
                table: "production_result_events");

            migrationBuilder.DropIndex(
                name: "IX_production_result_events_WorkOrderRefId_ResultAt",
                table: "production_result_events");

            migrationBuilder.AddColumn<string>(
                name: "MachineId",
                table: "production_result_events",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "WorkOrder",
                table: "production_result_events",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.Sql("""
                UPDATE production_result_events e
                SET "MachineId"=(SELECT m."MachineId" FROM machines m WHERE m."Id"=e."MachineRefId"),
                    "WorkOrder"=(SELECT w."WorkOrderNumber" FROM work_orders w WHERE w."Id"=e."WorkOrderRefId");
                """);
            migrationBuilder.Sql(LegacyProjectionSql);

            migrationBuilder.CreateIndex(
                name: "IX_production_result_events_MachineId_ResultAt",
                table: "production_result_events",
                columns: new[] { "MachineId", "ResultAt" });

            migrationBuilder.CreateIndex(
                name: "IX_production_result_events_MachineId_ResultAt_Id",
                table: "production_result_events",
                columns: new[] { "MachineId", "ResultAt", "Id" });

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
                name: "IX_production_result_events_WorkOrder_ProcessType_ResultAt_Id",
                table: "production_result_events",
                columns: new[] { "WorkOrder", "ProcessType", "ResultAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_production_result_events_WorkOrder_ResultAt",
                table: "production_result_events",
                columns: new[] { "WorkOrder", "ResultAt" });
        }
        private const string ReferenceProjectionSql = """
            CREATE OR REPLACE FUNCTION public.project_work_order_group(e production_result_events)
             RETURNS void
             LANGUAGE plpgsql
            AS $function$
            DECLARE normalized_work_order text; normalized_machine_id text; g text := upper(btrim(coalesce(e."GroupName", ''))); previous work_order_group_serials%ROWTYPE;
            BEGIN
              SELECT "WorkOrderNumber" INTO STRICT normalized_work_order FROM work_orders WHERE "Id"=e."WorkOrderRefId";
              SELECT "MachineId" INTO STRICT normalized_machine_id FROM machines WHERE "Id"=e."MachineRefId";
              IF e."Disposition" <> 1 THEN RETURN; END IF;
              PERFORM pg_advisory_xact_lock(741903, hashtext(normalized_work_order));
              INSERT INTO work_order_groups ("WorkOrder","ProcessType","GroupName","WorkOrderRefId") VALUES (normalized_work_order,e."ProcessType",g,e."WorkOrderRefId")
                ON CONFLICT ("WorkOrder","ProcessType","GroupName") DO UPDATE SET "WorkOrderRefId"=EXCLUDED."WorkOrderRefId";
              INSERT INTO work_order_group_machines ("WorkOrder","ProcessType","GroupName","MachineId","LastEventId","PassQty","WorkOrderRefId","MachineRefId","LastEventRefId")
                VALUES (normalized_work_order,e."ProcessType",g,normalized_machine_id,e."Id",0,e."WorkOrderRefId",e."MachineRefId",e."Id")
                ON CONFLICT ("WorkOrder","ProcessType","GroupName","MachineId") DO UPDATE SET "LastEventId"=EXCLUDED."LastEventId","WorkOrderRefId"=EXCLUDED."WorkOrderRefId","MachineRefId"=EXCLUDED."MachineRefId","LastEventRefId"=EXCLUDED."LastEventRefId"
                WHERE work_order_group_machines."LastEventId" < EXCLUDED."LastEventId";
              SELECT * INTO previous FROM work_order_group_serials WHERE "WorkOrder"=normalized_work_order AND "ProcessType"=e."ProcessType" AND "GroupName"=g AND "SerialNumber"=e."SerialNumber" FOR UPDATE;
              IF FOUND AND previous."EventId" >= e."Id" THEN RETURN; END IF;
              IF previous."Result"=1 THEN UPDATE work_order_group_machines SET "PassQty"="PassQty"-1 WHERE "WorkOrder"=normalized_work_order AND "ProcessType"=e."ProcessType" AND "GroupName"=g AND "MachineId"=previous."MachineId"; END IF;
              IF e."Result"=1 THEN UPDATE work_order_group_machines SET "PassQty"="PassQty"+1 WHERE "WorkOrder"=normalized_work_order AND "ProcessType"=e."ProcessType" AND "GroupName"=g AND "MachineId"=normalized_machine_id; END IF;
              INSERT INTO work_order_group_serials ("WorkOrder","ProcessType","GroupName","SerialNumber","EventId","MachineId","Result","WorkOrderRefId","MachineRefId","EventRefId") VALUES (normalized_work_order,e."ProcessType",g,e."SerialNumber",e."Id",normalized_machine_id,e."Result",e."WorkOrderRefId",e."MachineRefId",e."Id")
                ON CONFLICT ("WorkOrder","ProcessType","GroupName","SerialNumber") DO UPDATE SET "EventId"=EXCLUDED."EventId","MachineId"=EXCLUDED."MachineId","Result"=EXCLUDED."Result","WorkOrderRefId"=EXCLUDED."WorkOrderRefId","MachineRefId"=EXCLUDED."MachineRefId","EventRefId"=EXCLUDED."EventRefId";
            END $function$;
            
            CREATE OR REPLACE FUNCTION public.project_work_order_group_refs()
             RETURNS trigger
             LANGUAGE plpgsql
            AS $function$
            DECLARE normalized_work_order text; normalized_machine_id text;
            BEGIN
              SELECT "WorkOrderNumber" INTO STRICT normalized_work_order FROM work_orders WHERE "Id"=NEW."WorkOrderRefId";
              SELECT "MachineId" INTO STRICT normalized_machine_id FROM machines WHERE "Id"=NEW."MachineRefId";
                UPDATE work_order_groups SET "WorkOrderRefId"=NEW."WorkOrderRefId"
                WHERE "WorkOrder"=normalized_work_order AND "ProcessType"=NEW."ProcessType" AND "GroupName"=upper(btrim(coalesce(NEW."GroupName",'')));
                UPDATE work_order_group_machines SET "WorkOrderRefId"=NEW."WorkOrderRefId", "MachineRefId"=NEW."MachineRefId",
                    "LastEventRefId"=NEW."Id"
                WHERE "WorkOrder"=normalized_work_order AND "ProcessType"=NEW."ProcessType"
                  AND "GroupName"=upper(btrim(coalesce(NEW."GroupName",''))) AND "MachineId"=normalized_machine_id;
                UPDATE work_order_group_serials SET "WorkOrderRefId"=NEW."WorkOrderRefId", "MachineRefId"=NEW."MachineRefId", "EventRefId"=NEW."Id"
                WHERE "WorkOrder"=normalized_work_order AND "ProcessType"=NEW."ProcessType"
                  AND "GroupName"=upper(btrim(coalesce(NEW."GroupName",''))) AND "SerialNumber"=NEW."SerialNumber";
                RETURN NEW;
            END $function$;
            """;

        private const string LegacyProjectionSql = """
            CREATE OR REPLACE FUNCTION public.project_work_order_group(e production_result_events)
             RETURNS void
             LANGUAGE plpgsql
            AS $function$
            DECLARE g text := upper(btrim(coalesce(e."GroupName", ''))); previous work_order_group_serials%ROWTYPE;
            BEGIN
              IF e."Disposition" <> 1 THEN RETURN; END IF;
              PERFORM pg_advisory_xact_lock(741903, hashtext(e."WorkOrder"));
              INSERT INTO work_order_groups ("WorkOrder","ProcessType","GroupName","WorkOrderRefId") VALUES (e."WorkOrder",e."ProcessType",g,e."WorkOrderRefId")
                ON CONFLICT ("WorkOrder","ProcessType","GroupName") DO UPDATE SET "WorkOrderRefId"=EXCLUDED."WorkOrderRefId";
              INSERT INTO work_order_group_machines ("WorkOrder","ProcessType","GroupName","MachineId","LastEventId","PassQty","WorkOrderRefId","MachineRefId","LastEventRefId")
                VALUES (e."WorkOrder",e."ProcessType",g,e."MachineId",e."Id",0,e."WorkOrderRefId",e."MachineRefId",e."Id")
                ON CONFLICT ("WorkOrder","ProcessType","GroupName","MachineId") DO UPDATE SET "LastEventId"=EXCLUDED."LastEventId","WorkOrderRefId"=EXCLUDED."WorkOrderRefId","MachineRefId"=EXCLUDED."MachineRefId","LastEventRefId"=EXCLUDED."LastEventRefId"
                WHERE work_order_group_machines."LastEventId" < EXCLUDED."LastEventId";
              SELECT * INTO previous FROM work_order_group_serials WHERE "WorkOrder"=e."WorkOrder" AND "ProcessType"=e."ProcessType" AND "GroupName"=g AND "SerialNumber"=e."SerialNumber" FOR UPDATE;
              IF FOUND AND previous."EventId" >= e."Id" THEN RETURN; END IF;
              IF previous."Result"=1 THEN UPDATE work_order_group_machines SET "PassQty"="PassQty"-1 WHERE "WorkOrder"=e."WorkOrder" AND "ProcessType"=e."ProcessType" AND "GroupName"=g AND "MachineId"=previous."MachineId"; END IF;
              IF e."Result"=1 THEN UPDATE work_order_group_machines SET "PassQty"="PassQty"+1 WHERE "WorkOrder"=e."WorkOrder" AND "ProcessType"=e."ProcessType" AND "GroupName"=g AND "MachineId"=e."MachineId"; END IF;
              INSERT INTO work_order_group_serials ("WorkOrder","ProcessType","GroupName","SerialNumber","EventId","MachineId","Result","WorkOrderRefId","MachineRefId","EventRefId") VALUES (e."WorkOrder",e."ProcessType",g,e."SerialNumber",e."Id",e."MachineId",e."Result",e."WorkOrderRefId",e."MachineRefId",e."Id")
                ON CONFLICT ("WorkOrder","ProcessType","GroupName","SerialNumber") DO UPDATE SET "EventId"=EXCLUDED."EventId","MachineId"=EXCLUDED."MachineId","Result"=EXCLUDED."Result","WorkOrderRefId"=EXCLUDED."WorkOrderRefId","MachineRefId"=EXCLUDED."MachineRefId","EventRefId"=EXCLUDED."EventRefId";
            END $function$;
            
            CREATE OR REPLACE FUNCTION public.project_work_order_group_refs()
             RETURNS trigger
             LANGUAGE plpgsql
            AS $function$
            BEGIN
                UPDATE work_order_groups SET "WorkOrderRefId"=NEW."WorkOrderRefId"
                WHERE "WorkOrder"=NEW."WorkOrder" AND "ProcessType"=NEW."ProcessType" AND "GroupName"=upper(btrim(coalesce(NEW."GroupName",'')));
                UPDATE work_order_group_machines SET "WorkOrderRefId"=NEW."WorkOrderRefId", "MachineRefId"=NEW."MachineRefId",
                    "LastEventRefId"=NEW."Id"
                WHERE "WorkOrder"=NEW."WorkOrder" AND "ProcessType"=NEW."ProcessType"
                  AND "GroupName"=upper(btrim(coalesce(NEW."GroupName",''))) AND "MachineId"=NEW."MachineId";
                UPDATE work_order_group_serials SET "WorkOrderRefId"=NEW."WorkOrderRefId", "MachineRefId"=NEW."MachineRefId", "EventRefId"=NEW."Id"
                WHERE "WorkOrder"=NEW."WorkOrder" AND "ProcessType"=NEW."ProcessType"
                  AND "GroupName"=upper(btrim(coalesce(NEW."GroupName",''))) AND "SerialNumber"=NEW."SerialNumber";
                RETURN NEW;
            END $function$;
            """;
    }
}
