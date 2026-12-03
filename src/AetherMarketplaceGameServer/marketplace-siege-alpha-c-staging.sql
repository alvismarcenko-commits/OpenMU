-- Economy V1.2, isolated Alpha only. Existing 50/30/20 settlement remains unchanged.
-- Requires marketplace-siege-history-staging.sql. Starts unarmed; no runtime grants.
BEGIN;

CREATE TABLE aether_marketplace.siege_alpha_binding (
    realm text PRIMARY KEY CHECK (realm IN ('Origin','Legacy','Evolution','Ascension')),
    nonce uuid NOT NULL CHECK (nonce <> '00000000-0000-0000-0000-000000000000'),
    policy text NOT NULL CHECK (policy = 'isolated-alpha-c')
);

CREATE FUNCTION aether_marketplace.settle_siege_alpha_c(
    p_realm text, p_nonce uuid, p_cycle uuid, p_winner uuid, p_cancelled boolean)
RETURNS bigint
LANGUAGE plpgsql SECURITY INVOKER SET search_path = pg_catalog
AS $$
DECLARE
    cycle aether_marketplace.siege_payout_cycle%ROWTYPE;
    winner uuid;
    alpha_policy constant text := 'isolated-alpha-c';
BEGIN
    IF p_cycle IS NULL OR p_cycle = '00000000-0000-0000-0000-000000000000'
        OR p_winner = '00000000-0000-0000-0000-000000000000'
        OR p_cancelled IS NULL OR (p_cancelled AND p_winner IS NOT NULL) THEN
        RAISE EXCEPTION 'Invalid Alpha Siege result' USING ERRCODE = '22023';
    END IF;

    PERFORM 1 FROM aether_marketplace.siege_alpha_binding
    WHERE realm = p_realm AND nonce = p_nonce AND siege_alpha_binding.policy = alpha_policy FOR SHARE;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Isolated Alpha Siege binding required' USING ERRCODE = '42501';
    END IF;

    INSERT INTO aether_marketplace.siege_payout_cycle(realm,cycle_id,evidence,approved_by,cancelled_at)
    VALUES (p_realm,p_cycle,alpha_policy,alpha_policy,CASE WHEN p_cancelled THEN now() END)
    ON CONFLICT (realm,cycle_id) DO NOTHING;

    IF FOUND THEN
        IF p_winner IS NOT NULL THEN
            INSERT INTO aether_marketplace.guild_ac_treasury(realm,guild_id)
            VALUES (p_realm,p_winner) ON CONFLICT (realm,guild_id) DO NOTHING;

            INSERT INTO aether_marketplace.siege_payout_recipient(realm,cycle_id,place,guild_id)
            VALUES (p_realm,p_cycle,1,p_winner);
        END IF;
    ELSE
        SELECT * INTO STRICT cycle FROM aether_marketplace.siege_payout_cycle
        WHERE realm=p_realm AND cycle_id=p_cycle FOR UPDATE;
        SELECT guild_id INTO winner FROM aether_marketplace.siege_payout_recipient
        WHERE realm=p_realm AND cycle_id=p_cycle AND place=1;
        IF cycle.approved_by <> alpha_policy OR cycle.evidence <> alpha_policy
            OR (cycle.cancelled_at IS NOT NULL) <> p_cancelled
            OR winner IS DISTINCT FROM p_winner
            OR EXISTS (SELECT FROM aether_marketplace.siege_payout_recipient
                       WHERE realm=p_realm AND cycle_id=p_cycle AND place<>1) THEN
            RAISE EXCEPTION 'Conflicting Alpha Siege replay' USING ERRCODE = '22023';
        END IF;
    END IF;

    IF p_cancelled THEN
        RETURN NULL;
    END IF;
    RETURN aether_marketplace.settle_siege_payout(p_realm,p_cycle);
END;
$$;

REVOKE ALL ON TABLE aether_marketplace.siege_alpha_binding FROM PUBLIC;
REVOKE ALL ON FUNCTION aether_marketplace.settle_siege_alpha_c(text,uuid,uuid,uuid,boolean) FROM PUBLIC;
COMMIT;
