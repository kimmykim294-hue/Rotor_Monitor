using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RotorMonitor.Api.Data;

namespace Rotor_Monitor_Api.Data.Migrations;

[DbContext(typeof(RotorMonitorDbContext))]
[Migration("20261215110000_SharedTwinBaseline")]
public sealed class SharedTwinBaseline : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE rotor_quota
            ADD COLUMN estimated_front integer NOT NULL DEFAULT 0 CHECK (estimated_front >= 0),
            ADD COLUMN estimated_rear integer NOT NULL DEFAULT 0 CHECK (estimated_rear >= 0);
        ALTER TABLE rotor_quota_piece DROP CONSTRAINT rotor_quota_piece_side_check,
            ADD CONSTRAINT rotor_quota_piece_side_check CHECK
                (side IN ('F','R') OR (side='U' AND state='history'));
        """);

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DO $$ BEGIN
            IF EXISTS (SELECT FROM rotor_quota WHERE estimated_front + estimated_rear > 0) THEN
                RAISE EXCEPTION 'Reconcile estimated Twin balances before rollback';
            END IF;
        END $$;
        ALTER TABLE rotor_quota_piece DROP CONSTRAINT rotor_quota_piece_side_check,
            ADD CONSTRAINT rotor_quota_piece_side_check CHECK (side IN ('F','R'));
        ALTER TABLE rotor_quota DROP COLUMN estimated_front, DROP COLUMN estimated_rear;
        """);
}
