-- Run inside a single transaction with ON_ERROR_STOP before Marketplace grants.
-- Existing roles and memberships are validated, never repaired.
DO $guard$
DECLARE
    protected_role record;
    existing_role record;
    approved_login text := NULLIF(current_setting('aether.marketplace_bridge_login', true), '');
BEGIN
    PERFORM pg_catalog.pg_advisory_xact_lock(183372931, 29);

    FOR protected_role IN
        SELECT name FROM (VALUES ('aether_v29_custody_owner'), ('aether_v29_runtime'),
                                 ('aether_v30_settlement_runtime')) roles(name)
    LOOP
        SELECT * INTO existing_role FROM pg_catalog.pg_roles WHERE rolname = protected_role.name;
        IF NOT FOUND THEN
            CONTINUE;
        END IF;

        IF existing_role.rolcanlogin OR existing_role.rolsuper OR existing_role.rolcreatedb
           OR existing_role.rolcreaterole OR existing_role.rolbypassrls OR existing_role.rolreplication
           OR NOT existing_role.rolinherit THEN
            RAISE EXCEPTION 'Marketplace role policy mismatch: %', protected_role.name;
        END IF;

        IF EXISTS (
            SELECT FROM pg_catalog.pg_auth_members membership
            JOIN pg_catalog.pg_roles parent ON parent.oid = membership.roleid
            WHERE membership.member = existing_role.oid
              AND NOT (protected_role.name = 'aether_v30_settlement_runtime'
                       AND parent.rolname = 'aether_v29_runtime'
                       AND NOT membership.admin_option AND membership.inherit_option)
        ) OR EXISTS (
            SELECT FROM pg_catalog.pg_auth_members membership
            JOIN pg_catalog.pg_roles member ON member.oid = membership.member
            WHERE membership.roleid = existing_role.oid
              AND NOT (
                  (protected_role.name = 'aether_v29_runtime'
                   AND member.rolname = 'aether_v30_settlement_runtime'
                   AND NOT membership.admin_option AND membership.inherit_option)
                  OR (protected_role.name IN ('aether_v29_runtime', 'aether_v30_settlement_runtime')
                      AND member.rolname = COALESCE(approved_login, '')
                      AND member.rolcanlogin AND NOT member.rolsuper AND NOT member.rolcreaterole
                      AND NOT member.rolcreatedb AND NOT member.rolbypassrls AND NOT member.rolreplication
                      AND NOT membership.admin_option AND membership.inherit_option)
              )
        ) THEN
            RAISE EXCEPTION 'Marketplace role membership mismatch: %', protected_role.name;
        END IF;
    END LOOP;

    IF NOT EXISTS (SELECT FROM pg_catalog.pg_roles WHERE rolname = 'aether_v29_custody_owner') THEN
        CREATE ROLE aether_v29_custody_owner NOLOGIN INHERIT NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
    END IF;
    IF NOT EXISTS (SELECT FROM pg_catalog.pg_roles WHERE rolname = 'aether_v29_runtime') THEN
        CREATE ROLE aether_v29_runtime NOLOGIN INHERIT NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
    END IF;
END
$guard$;
