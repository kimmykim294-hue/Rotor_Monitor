using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace RotorMonitor.Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261205200000_UseProfileReferences")]
public sealed class UseProfileReferences : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        DROP TRIGGER link_mes_group ON model_profile_routes;
        DROP INDEX ux_rotor_part_route;
        ALTER TABLE model_profile_routes ALTER COLUMN "GroupName" DROP NOT NULL,
            DROP CONSTRAINT model_profile_routes_mes_group_id_fkey,
            ADD CONSTRAINT model_profile_routes_mes_group_id_fkey FOREIGN KEY(mes_group_id) REFERENCES mes_group_catalog("Id") ON DELETE RESTRICT;
        UPDATE model_profile_routes SET "GroupName"=NULL WHERE mes_group_id IS NOT NULL;
        ALTER TABLE model_profile_routes ADD CONSTRAINT ck_model_profile_route_group
            CHECK ((mes_group_id IS NULL) <> ("GroupName" IS NULL));
        CREATE UNIQUE INDEX ux_rotor_part_route ON model_profile_routes("ModelProfileId","GroupName","RouteCode","LineName","PartNoCondition")
            WHERE mes_group_id IS NULL;
        CREATE UNIQUE INDEX ux_rotor_part_route_group_id ON model_profile_routes("ModelProfileId",mes_group_id,"RouteCode","LineName","PartNoCondition")
            WHERE mes_group_id IS NOT NULL;
        CREATE FUNCTION normalize_profile_group() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF NEW."GroupName" IS NOT NULL THEN
                SELECT "Id" INTO NEW.mes_group_id FROM mes_group_catalog
                WHERE "GroupName"=NEW."GroupName" FOR KEY SHARE;
                IF NEW.mes_group_id IS NOT NULL THEN NEW."GroupName"=NULL; END IF;
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER normalize_profile_group BEFORE INSERT OR UPDATE OF "GroupName" ON model_profile_routes
            FOR EACH ROW EXECUTE FUNCTION normalize_profile_group();
        CREATE OR REPLACE FUNCTION link_new_catalog_group() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            UPDATE model_profile_routes SET mes_group_id=NEW."Id", "GroupName"=NULL
                WHERE mes_group_id IS NULL AND ("GroupName"=NEW."GroupName" OR (TG_OP='UPDATE' AND "GroupName"=OLD."GroupName"));
            UPDATE mes_wo_route SET mes_group_id=NEW."Id" WHERE mes_group_id IS NULL AND group_name=NEW."GroupName";
            RETURN NEW;
        END $$;

        DROP TRIGGER link_model_profile_source ON model_profiles;
        ALTER TABLE model_profiles DROP CONSTRAINT model_profiles_source_work_order_id_fkey,
            ADD CONSTRAINT model_profiles_source_work_order_id_fkey FOREIGN KEY(source_work_order_id) REFERENCES work_orders("Id") ON DELETE RESTRICT;
        UPDATE model_profiles SET "SourceWorkOrder"=NULL WHERE source_work_order_id IS NOT NULL;
        ALTER TABLE model_profiles ADD CONSTRAINT ck_model_profile_source_reference
            CHECK (source_work_order_id IS NULL OR "SourceWorkOrder" IS NULL);
        CREATE OR REPLACE FUNCTION link_model_profile_source() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            -- WO triggers set the reference and fallback together.
            IF TG_OP='UPDATE' AND OLD.source_work_order_id IS DISTINCT FROM NEW.source_work_order_id THEN
                RETURN NEW;
            END IF;
            NEW."SourceWorkOrder"=NULLIF(NEW."SourceWorkOrder",'');
            SELECT "Id" INTO NEW.source_work_order_id FROM work_orders
                WHERE "WorkOrderNumber"=NEW."SourceWorkOrder" FOR KEY SHARE;
            IF NEW.source_work_order_id IS NOT NULL THEN NEW."SourceWorkOrder"=NULL; END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER link_model_profile_source BEFORE INSERT OR UPDATE OF "SourceWorkOrder" ON model_profiles
            FOR EACH ROW EXECUTE FUNCTION link_model_profile_source();
        CREATE FUNCTION retain_profile_source_number() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            UPDATE model_profiles SET source_work_order_id=NULL, "SourceWorkOrder"=OLD."WorkOrderNumber"
                WHERE source_work_order_id=OLD."Id";
            RETURN OLD;
        END $$;
        CREATE TRIGGER retain_profile_source_number BEFORE DELETE ON work_orders
            FOR EACH ROW EXECUTE FUNCTION retain_profile_source_number();
        CREATE INDEX ix_model_profiles_unlinked_source ON model_profiles("SourceWorkOrder") WHERE source_work_order_id IS NULL;
        CREATE FUNCTION attach_profile_source_order() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            UPDATE model_profiles SET source_work_order_id=NEW."Id", "SourceWorkOrder"=NULL
                WHERE source_work_order_id IS NULL AND "SourceWorkOrder"=NEW."WorkOrderNumber";
            RETURN NEW;
        END $$;
        CREATE TRIGGER attach_profile_source_order AFTER INSERT ON work_orders
            FOR EACH ROW EXECUTE FUNCTION attach_profile_source_order();
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP TRIGGER attach_profile_source_order ON work_orders;
        DROP FUNCTION attach_profile_source_order();
        DROP INDEX ix_model_profiles_unlinked_source;
        DROP TRIGGER retain_profile_source_number ON work_orders;
        DROP FUNCTION retain_profile_source_number();
        DROP TRIGGER link_model_profile_source ON model_profiles;
        ALTER TABLE model_profiles DROP CONSTRAINT ck_model_profile_source_reference,
            DROP CONSTRAINT model_profiles_source_work_order_id_fkey,
            ADD CONSTRAINT model_profiles_source_work_order_id_fkey FOREIGN KEY(source_work_order_id) REFERENCES work_orders("Id") ON DELETE SET NULL;
        UPDATE model_profiles p SET "SourceWorkOrder"=w."WorkOrderNumber" FROM work_orders w WHERE w."Id"=p.source_work_order_id;
        CREATE OR REPLACE FUNCTION link_model_profile_source() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            SELECT "Id" INTO NEW.source_work_order_id FROM work_orders WHERE "WorkOrderNumber"=NEW."SourceWorkOrder";
            RETURN NEW;
        END $$;
        CREATE TRIGGER link_model_profile_source BEFORE INSERT OR UPDATE OF "SourceWorkOrder" ON model_profiles
            FOR EACH ROW EXECUTE FUNCTION link_model_profile_source();

        DROP TRIGGER normalize_profile_group ON model_profile_routes;
        DROP FUNCTION normalize_profile_group();
        DROP INDEX ux_rotor_part_route_group_id;
        DROP INDEX ux_rotor_part_route;
        ALTER TABLE model_profile_routes DROP CONSTRAINT ck_model_profile_route_group,
            DROP CONSTRAINT model_profile_routes_mes_group_id_fkey,
            ADD CONSTRAINT model_profile_routes_mes_group_id_fkey FOREIGN KEY(mes_group_id) REFERENCES mes_group_catalog("Id") ON DELETE SET NULL;
        UPDATE model_profile_routes r SET "GroupName"=c."GroupName" FROM mes_group_catalog c WHERE c."Id"=r.mes_group_id;
        ALTER TABLE model_profile_routes ALTER COLUMN "GroupName" SET NOT NULL;
        CREATE UNIQUE INDEX ux_rotor_part_route ON model_profile_routes("ModelProfileId","GroupName","RouteCode","LineName","PartNoCondition");
        CREATE TRIGGER link_mes_group BEFORE INSERT OR UPDATE OF "GroupName" ON model_profile_routes
            FOR EACH ROW EXECUTE FUNCTION link_mes_group('GroupName');
        CREATE OR REPLACE FUNCTION link_new_catalog_group() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            UPDATE model_profile_routes SET mes_group_id=NEW."Id" WHERE mes_group_id IS NULL AND "GroupName"=NEW."GroupName";
            UPDATE mes_wo_route SET mes_group_id=NEW."Id" WHERE mes_group_id IS NULL AND group_name=NEW."GroupName";
            RETURN NEW;
        END $$;
        """);
}
