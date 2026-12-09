using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261205190000_NormalizeMesPlansAndProfiles")]
public sealed class NormalizeMesPlansAndProfiles : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        DROP INDEX "IX_model_profiles_Status_IsActive";
        UPDATE model_profiles SET "Status"='INACTIVE' WHERE NOT "IsActive";
        ALTER TABLE model_profiles DROP COLUMN "IsActive",
            ALTER COLUMN "Status" TYPE smallint USING CASE "Status"
                WHEN 'DRAFT' THEN 1 WHEN 'INCOMPLETE' THEN 2 WHEN 'CONFIRMED' THEN 3 WHEN 'INACTIVE' THEN 4 END,
            ALTER COLUMN "SourceType" TYPE smallint USING CASE "SourceType" WHEN 'MANUAL' THEN 1 WHEN 'MES_HISTORY' THEN 2 END,
            ADD CONSTRAINT ck_model_profiles_status CHECK ("Status" IN (1,2,3,4)),
            ADD CONSTRAINT ck_model_profiles_source CHECK ("SourceType" IN (1,2)),
            ADD COLUMN source_work_order_id bigint REFERENCES work_orders("Id") ON DELETE SET NULL;
        CREATE INDEX "IX_model_profiles_Status" ON model_profiles("Status");
        UPDATE model_profiles p SET source_work_order_id=w."Id" FROM work_orders w WHERE p."SourceWorkOrder"=w."WorkOrderNumber";
        CREATE INDEX ix_model_profiles_source_work_order ON model_profiles(source_work_order_id);
        CREATE FUNCTION link_model_profile_source() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            SELECT "Id" INTO NEW.source_work_order_id FROM work_orders WHERE "WorkOrderNumber"=NEW."SourceWorkOrder";
            RETURN NEW;
        END $$;
        CREATE TRIGGER link_model_profile_source BEFORE INSERT OR UPDATE OF "SourceWorkOrder" ON model_profiles
            FOR EACH ROW EXECUTE FUNCTION link_model_profile_source();

        ALTER TABLE model_profile_routes ADD COLUMN mes_group_id bigint REFERENCES mes_group_catalog("Id") ON DELETE SET NULL;
        ALTER TABLE mes_wo_route ADD COLUMN mes_group_id bigint REFERENCES mes_group_catalog("Id") ON DELETE SET NULL;
        UPDATE model_profile_routes r SET mes_group_id=c."Id" FROM mes_group_catalog c WHERE r."GroupName"=c."GroupName";
        UPDATE mes_wo_route r SET mes_group_id=c."Id" FROM mes_group_catalog c WHERE r.group_name=c."GroupName";
        CREATE INDEX ix_model_profile_routes_mes_group ON model_profile_routes(mes_group_id);
        CREATE INDEX ix_mes_wo_route_mes_group ON mes_wo_route(mes_group_id);
        CREATE FUNCTION link_mes_group() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            SELECT "Id" INTO NEW.mes_group_id FROM mes_group_catalog WHERE "GroupName"=(to_jsonb(NEW)->>TG_ARGV[0]);
            RETURN NEW;
        END $$;
        CREATE TRIGGER link_mes_group BEFORE INSERT OR UPDATE OF "GroupName" ON model_profile_routes
            FOR EACH ROW EXECUTE FUNCTION link_mes_group('GroupName');
        CREATE TRIGGER link_mes_group BEFORE INSERT OR UPDATE OF group_name ON mes_wo_route
            FOR EACH ROW EXECUTE FUNCTION link_mes_group('group_name');
        CREATE FUNCTION link_new_catalog_group() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            UPDATE model_profile_routes SET mes_group_id=NEW."Id" WHERE mes_group_id IS NULL AND "GroupName"=NEW."GroupName";
            UPDATE mes_wo_route SET mes_group_id=NEW."Id" WHERE mes_group_id IS NULL AND group_name=NEW."GroupName";
            RETURN NEW;
        END $$;
        CREATE TRIGGER link_new_catalog_group AFTER INSERT OR UPDATE OF "GroupName" ON mes_group_catalog
            FOR EACH ROW EXECUTE FUNCTION link_new_catalog_group();

        ALTER TABLE mes_profile_revision
            ALTER COLUMN before_json TYPE jsonb USING before_json::jsonb,
            ALTER COLUMN after_json TYPE jsonb USING after_json::jsonb,
            ADD CONSTRAINT fk_mes_profile_revision_profile FOREIGN KEY(profile_id) REFERENCES model_profiles("Id"),
            ADD COLUMN work_order_id bigint REFERENCES work_orders("Id") ON DELETE SET NULL;
        UPDATE mes_profile_revision r SET work_order_id=w."Id" FROM work_orders w WHERE r.wo=w."WorkOrderNumber";
        CREATE INDEX ix_mes_profile_revision_profile ON mes_profile_revision(profile_id);
        CREATE INDEX ix_mes_profile_revision_work_order ON mes_profile_revision(work_order_id);

        CREATE FUNCTION mes_attempt_state_code(text) RETURNS smallint LANGUAGE sql IMMUTABLE STRICT AS $$
            SELECT (CASE $1 WHEN 'RESERVED' THEN 1 WHEN 'VERIFYING' THEN 2 WHEN 'ACCEPTED' THEN 3 WHEN 'REJECTED' THEN 4 WHEN 'UNKNOWN' THEN 5 END)::smallint
        $$;
        CREATE FUNCTION mes_attempt_state_name(smallint) RETURNS text LANGUAGE sql IMMUTABLE STRICT AS $$
            SELECT CASE $1 WHEN 1 THEN 'RESERVED' WHEN 2 THEN 'VERIFYING' WHEN 3 THEN 'ACCEPTED' WHEN 4 THEN 'REJECTED' WHEN 5 THEN 'UNKNOWN' END
        $$;
        DROP INDEX ix_mes_attempt_active_result;
        ALTER TABLE mes_wo_attempt DROP CONSTRAINT mes_wo_attempt_state_check,
            ALTER COLUMN state TYPE smallint USING mes_attempt_state_code(state),
            ADD CONSTRAINT ck_mes_attempt_state CHECK (state IN (1,2,3,4,5)),
            ADD CONSTRAINT fk_mes_attempt_delivery FOREIGN KEY(result_id) REFERENCES mes_delivery(result_id);
        CREATE UNIQUE INDEX ix_mes_attempt_active_result ON mes_wo_attempt(result_id) WHERE state<>4;
        CREATE INDEX ix_mes_attempt_result ON mes_wo_attempt(result_id);
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP INDEX ix_mes_attempt_result;
        DROP INDEX ix_mes_attempt_active_result;
        ALTER TABLE mes_wo_attempt DROP CONSTRAINT fk_mes_attempt_delivery, DROP CONSTRAINT ck_mes_attempt_state,
            ALTER COLUMN state TYPE text USING mes_attempt_state_name(state),
            ADD CONSTRAINT mes_wo_attempt_state_check CHECK (state IN ('RESERVED','VERIFYING','ACCEPTED','REJECTED','UNKNOWN'));
        CREATE UNIQUE INDEX ix_mes_attempt_active_result ON mes_wo_attempt(result_id) WHERE state<>'REJECTED';
        DROP FUNCTION mes_attempt_state_name(smallint);
        DROP FUNCTION mes_attempt_state_code(text);
        ALTER TABLE mes_profile_revision DROP CONSTRAINT fk_mes_profile_revision_profile, DROP COLUMN work_order_id,
            ALTER COLUMN before_json TYPE text USING before_json::text, ALTER COLUMN after_json TYPE text USING after_json::text;
        DROP INDEX ix_mes_profile_revision_profile;
        DROP TRIGGER link_new_catalog_group ON mes_group_catalog;
        DROP TRIGGER link_mes_group ON model_profile_routes;
        DROP TRIGGER link_mes_group ON mes_wo_route;
        DROP FUNCTION link_new_catalog_group();
        DROP FUNCTION link_mes_group();
        ALTER TABLE model_profile_routes DROP COLUMN mes_group_id;
        ALTER TABLE mes_wo_route DROP COLUMN mes_group_id;
        DROP TRIGGER link_model_profile_source ON model_profiles;
        DROP FUNCTION link_model_profile_source();
        DROP INDEX "IX_model_profiles_Status";
        ALTER TABLE model_profiles DROP COLUMN source_work_order_id, DROP CONSTRAINT ck_model_profiles_status,
            DROP CONSTRAINT ck_model_profiles_source, ADD COLUMN "IsActive" boolean NOT NULL DEFAULT true,
            ALTER COLUMN "Status" TYPE varchar(30) USING CASE "Status"
                WHEN 1 THEN 'DRAFT' WHEN 2 THEN 'INCOMPLETE' WHEN 3 THEN 'CONFIRMED' WHEN 4 THEN 'INACTIVE' END,
            ALTER COLUMN "SourceType" TYPE varchar(30) USING CASE "SourceType" WHEN 1 THEN 'MANUAL' WHEN 2 THEN 'MES_HISTORY' END;
        UPDATE model_profiles SET "IsActive"=("Status"<>'INACTIVE');
        ALTER TABLE model_profiles ALTER COLUMN "IsActive" DROP DEFAULT;
        CREATE INDEX "IX_model_profiles_Status_IsActive" ON model_profiles("Status","IsActive");
        """);
}
