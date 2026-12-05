-- Read-only native Alpha entitlement; no prices, grants, or payment changes.
BEGIN;
CREATE FUNCTION aether_vip.active_expiry_alpha(p_realm text, p_nonce uuid, p_account uuid)
RETURNS timestamptz
LANGUAGE sql STABLE SECURITY INVOKER SET search_path = pg_catalog
AS $$
    SELECT e.expires_at
    FROM aether_vip.alpha_binding b
    JOIN aether_vip.entitlement e ON e.account_id = p_account
    WHERE b.realm = p_realm AND b.nonce = p_nonce
      AND e.expires_at > statement_timestamp()
$$;
REVOKE ALL ON FUNCTION aether_vip.active_expiry_alpha(text,uuid,uuid) FROM PUBLIC;
COMMIT;
