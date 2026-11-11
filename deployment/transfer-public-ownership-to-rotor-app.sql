\set ON_ERROR_STOP on

BEGIN;

-- Run while connected to rotor_monitor as postgres (or another superuser).
-- This intentionally gives the runtime application role DDL ownership over
-- application objects in public so EF migrations can run during API startup.

GRANT CONNECT ON DATABASE rotor_monitor TO rotor_app;
GRANT USAGE, CREATE ON SCHEMA public TO rotor_app;

DO $ownership$
DECLARE
    object_record record;
    alter_kind text;
BEGIN
    FOR object_record IN
        SELECT namespace.nspname AS schema_name,
               class.relname AS object_name,
               class.relkind
        FROM pg_class AS class
        JOIN pg_namespace AS namespace ON namespace.oid = class.relnamespace
        WHERE namespace.nspname = 'public'
          AND class.relkind IN ('r', 'p', 'S', 'v', 'm', 'f')
          AND NOT EXISTS (
              SELECT 1
              FROM pg_depend AS dependency
              JOIN pg_extension AS extension
                ON extension.oid = dependency.refobjid
              WHERE dependency.classid = 'pg_class'::regclass
                AND dependency.objid = class.oid
                AND dependency.deptype = 'e'
          )
        -- Tables first: changing a table owner also changes its linked identity/
        -- serial sequences. Processing a linked sequence first is rejected.
        ORDER BY CASE class.relkind
                    WHEN 'r' THEN 1
                    WHEN 'p' THEN 1
                    WHEN 'S' THEN 2
                    WHEN 'v' THEN 3
                    WHEN 'm' THEN 4
                    WHEN 'f' THEN 5
                    ELSE 6
                 END,
                 class.relname
    LOOP
        alter_kind := CASE object_record.relkind
            WHEN 'S' THEN 'SEQUENCE'
            WHEN 'v' THEN 'VIEW'
            WHEN 'm' THEN 'MATERIALIZED VIEW'
            WHEN 'f' THEN 'FOREIGN TABLE'
            ELSE 'TABLE'
        END;

        EXECUTE format(
            'ALTER %s %I.%I OWNER TO rotor_app',
            alter_kind,
            object_record.schema_name,
            object_record.object_name
        );
    END LOOP;

    FOR object_record IN
        SELECT procedure.oid,
               procedure.prokind
        FROM pg_proc AS procedure
        JOIN pg_namespace AS namespace ON namespace.oid = procedure.pronamespace
        WHERE namespace.nspname = 'public'
          AND procedure.prokind IN ('f', 'p')
          AND NOT EXISTS (
              SELECT 1
              FROM pg_depend AS dependency
              JOIN pg_extension AS extension
                ON extension.oid = dependency.refobjid
              WHERE dependency.classid = 'pg_proc'::regclass
                AND dependency.objid = procedure.oid
                AND dependency.deptype = 'e'
          )
        ORDER BY procedure.oid
    LOOP
        IF object_record.prokind = 'p' THEN
            EXECUTE format(
                'ALTER PROCEDURE %s OWNER TO rotor_app',
                object_record.oid::regprocedure
            );
        ELSE
            EXECUTE format(
                'ALTER FUNCTION %s OWNER TO rotor_app',
                object_record.oid::regprocedure
            );
        END IF;
    END LOOP;
END
$ownership$;

-- Existing and future runtime data access. Future objects created by rotor_app
-- are already owned by rotor_app; these grants document the intended scope.
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO rotor_app;
GRANT USAGE, SELECT, UPDATE ON ALL SEQUENCES IN SCHEMA public TO rotor_app;

COMMIT;

-- Verification: this query must return zero rows.
SELECT namespace.nspname AS schema_name,
       class.relname AS object_name,
       class.relkind,
       pg_get_userbyid(class.relowner) AS owner
FROM pg_class AS class
JOIN pg_namespace AS namespace ON namespace.oid = class.relnamespace
WHERE namespace.nspname = 'public'
  AND class.relkind IN ('r', 'p', 'S', 'v', 'm', 'f')
  AND pg_get_userbyid(class.relowner) <> 'rotor_app'
  AND NOT EXISTS (
      SELECT 1
      FROM pg_depend AS dependency
      JOIN pg_extension AS extension ON extension.oid = dependency.refobjid
      WHERE dependency.classid = 'pg_class'::regclass
        AND dependency.objid = class.oid
        AND dependency.deptype = 'e'
  )
ORDER BY class.relname;
