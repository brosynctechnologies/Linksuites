-- LinkSuite: the API's own database role, with only the rights it needs at run time (least privilege).
--
-- Run as postgres, inside the db container, in the saas database; safe to run again (it also resets the password):
--   docker compose -f docker-compose.vps.yml exec -T db \
--     psql -U postgres -d saas -v ON_ERROR_STOP=1 -v app_password="$DB_APP_PASSWORD" -f - < deploy/db-least-privilege.sql
--
-- linksuite_app can read and write rows (SELECT/INSERT/UPDATE/DELETE), use sequences and call functions; it cannot create, alter or drop
-- anything (no CREATE on the schema or database, not a superuser, no BYPASSRLS, not a table owner, so no TRUNCATE either).
-- Migrations and the startup seeding run as postgres through ConnectionStrings__Migrations; tables those migrations create later get the
-- same grants through ALTER DEFAULT PRIVILEGES FOR ROLE postgres below.
--
-- What the API does at run time, checked against these grants: plain DML through EF Core; raw SQL that is DML only (document and order
-- counters, listing/banner stats, job_runs and error_events upserts, SMS balance updates, demo removal's DELETEs, FOR UPDATE SKIP LOCKED
-- queues, which need UPDATE); advisory locks (pg_advisory_lock and friends need no grant); the DataProtection keys table
-- (data_protection_keys: rows only). Nothing at run time uses CREATE EXTENSION, TRUNCATE, temp tables, COPY or LISTEN/NOTIFY.

\set ON_ERROR_STOP on

-- psql variables are not expanded inside the DO body, so the password goes through a session setting.
SELECT set_config('linksuite.app_password', :'app_password', false);

DO $$
DECLARE
    pw text := current_setting('linksuite.app_password');
BEGIN
    IF pw IS NULL OR length(pw) < 16 THEN
        RAISE EXCEPTION 'Pass a password of at least 16 characters: -v app_password=...';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'linksuite_app') THEN
        EXECUTE format('CREATE ROLE linksuite_app LOGIN PASSWORD %L', pw);
    ELSE
        EXECUTE format('ALTER ROLE linksuite_app WITH LOGIN PASSWORD %L', pw);
    END IF;
    -- Whatever it was before, it is none of these.
    ALTER ROLE linksuite_app NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT;
    EXECUTE format('GRANT CONNECT ON DATABASE %I TO linksuite_app', current_database());
    EXECUTE format('REVOKE CREATE ON DATABASE %I FROM linksuite_app', current_database());
END
$$;

SELECT set_config('linksuite.app_password', '', false);

-- PostgreSQL 15+ already denies CREATE on public to everyone but its owner; a database made on an older version may not.
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
REVOKE CREATE ON SCHEMA public FROM linksuite_app;
GRANT USAGE ON SCHEMA public TO linksuite_app;

GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO linksuite_app;
GRANT USAGE, SELECT, UPDATE ON ALL SEQUENCES IN SCHEMA public TO linksuite_app;
GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA public TO linksuite_app;

-- Tables, sequences and functions that later migrations (run as postgres) create get the same rights.
ALTER DEFAULT PRIVILEGES FOR ROLE postgres IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO linksuite_app;
ALTER DEFAULT PRIVILEGES FOR ROLE postgres IN SCHEMA public GRANT USAGE, SELECT, UPDATE ON SEQUENCES TO linksuite_app;
ALTER DEFAULT PRIVILEGES FOR ROLE postgres IN SCHEMA public GRANT EXECUTE ON FUNCTIONS TO linksuite_app;
