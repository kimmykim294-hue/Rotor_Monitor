using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261204160000_AddWorkOrderDeliveryPlans")]
public sealed class AddWorkOrderDeliveryPlans : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE mes_wo_plan (
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            wo text NOT NULL, process text NOT NULL, part text NOT NULL, line text NOT NULL,
            part_target integer NOT NULL CHECK(part_target > 0),
            wo_target integer NOT NULL CHECK(wo_target > 0),
            created_at timestamptz NOT NULL DEFAULT now(),
            UNIQUE(wo,process,part,line)
        );
        CREATE TABLE mes_wo_route (
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            plan_id bigint NOT NULL REFERENCES mes_wo_plan(id),
            group_name text NOT NULL, section text NOT NULL, station text NOT NULL,
            ordinal integer NOT NULL, verified boolean NOT NULL DEFAULT false,
            rejected boolean NOT NULL DEFAULT false,
            UNIQUE(plan_id,group_name)
        );
        CREATE TABLE mes_wo_attempt (
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            result_id bigint NOT NULL, route_id bigint NOT NULL REFERENCES mes_wo_route(id),
            state text NOT NULL CHECK(state IN ('RESERVED','VERIFYING','ACCEPTED','REJECTED','UNKNOWN')),
            http_status integer, response text,
            created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now()
        );
        CREATE UNIQUE INDEX ix_mes_attempt_active_result ON mes_wo_attempt(result_id)
            WHERE state <> 'REJECTED';
        CREATE INDEX ix_mes_attempt_route ON mes_wo_attempt(route_id,state);
        CREATE TABLE mes_profile_revision (
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            profile_id bigint NOT NULL, wo text NOT NULL, before_json text NOT NULL, after_json text NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now()
        );
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP TABLE mes_profile_revision;
        DROP TABLE mes_wo_attempt;
        DROP TABLE mes_wo_route;
        DROP TABLE mes_wo_plan;
        """);
}
