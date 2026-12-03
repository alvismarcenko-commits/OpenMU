-- Isolated staging only. Run after Guild Treasury staging and native Account schema.
-- No prices, binding or grants are installed by this migration.
BEGIN;
CREATE SCHEMA aether_vip;
CREATE TABLE aether_vip.alpha_binding (
    singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton),
    realm text NOT NULL CHECK (realm IN ('Origin','Legacy','Evolution','Ascension')),
    nonce uuid NOT NULL CHECK (nonce <> '00000000-0000-0000-0000-000000000000')
);
CREATE TABLE aether_vip.product (
    days smallint PRIMARY KEY CHECK (days IN (7,30)),
    wcoin_c_price integer NOT NULL CHECK (wcoin_c_price > 0),
    enabled boolean NOT NULL DEFAULT false
);
CREATE TABLE aether_vip.entitlement (
    account_id uuid PRIMARY KEY REFERENCES data."Account" ("Id"),
    expires_at timestamptz NOT NULL
);
CREATE TABLE aether_vip.purchase (
    account_id uuid NOT NULL REFERENCES data."Account" ("Id"),
    request_id uuid NOT NULL,
    days smallint NOT NULL CHECK (days IN (7,30)),
    created_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL,
    wcoin_c_before integer NOT NULL CHECK (wcoin_c_before >= 0),
    wcoin_c_after integer NOT NULL CHECK (wcoin_c_after >= 0 AND wcoin_c_after < wcoin_c_before),
    PRIMARY KEY (account_id,request_id)
);
CREATE TRIGGER vip_purchase_append_only
BEFORE UPDATE OR DELETE OR TRUNCATE ON aether_vip.purchase
FOR EACH STATEMENT EXECUTE FUNCTION aether_marketplace.reject_guild_ac_ledger_mutation();

CREATE FUNCTION aether_vip.buy_alpha(
    p_realm text, p_nonce uuid, p_account uuid, p_request uuid, p_days smallint)
RETURNS timestamptz
LANGUAGE plpgsql SECURITY INVOKER SET search_path = pg_catalog
AS $$
DECLARE
    coins integer;
    price integer;
    prior aether_vip.purchase%ROWTYPE;
    expires timestamptz;
    purchased_at timestamptz;
BEGIN
    IF p_request IS NULL OR p_request='00000000-0000-0000-0000-000000000000'
        OR p_days IS NULL OR p_days NOT IN (7,30) THEN
        RAISE EXCEPTION 'Invalid VIP purchase request' USING ERRCODE='22023';
    END IF;
    PERFORM 1 FROM aether_vip.alpha_binding WHERE realm=p_realm AND nonce=p_nonce FOR SHARE;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Isolated VIP binding required' USING ERRCODE='42501';
    END IF;

    SELECT "WCoinC" INTO STRICT coins FROM data."Account" WHERE "Id"=p_account FOR UPDATE;
    SELECT * INTO prior FROM aether_vip.purchase WHERE account_id=p_account AND request_id=p_request;
    IF FOUND THEN
        IF prior.days <> p_days THEN
            RAISE EXCEPTION 'Conflicting VIP purchase replay' USING ERRCODE='22023';
        END IF;
        RETURN prior.expires_at;
    END IF;

    SELECT wcoin_c_price INTO STRICT price FROM aether_vip.product WHERE days=p_days AND enabled FOR SHARE;
    IF coins < price THEN
        RAISE EXCEPTION 'Insufficient WCoin C' USING ERRCODE='P0001';
    END IF;

    purchased_at := clock_timestamp();
    SELECT expires_at INTO expires FROM aether_vip.entitlement WHERE account_id=p_account;
    -- Isolated proposal: stack from the current expiry, using exact UTC duration.
    expires := greatest(purchased_at,expires) + make_interval(hours => p_days * 24);
    UPDATE data."Account" SET "WCoinC"=coins-price WHERE "Id"=p_account;

    INSERT INTO aether_vip.entitlement VALUES (p_account,expires)
    ON CONFLICT (account_id) DO UPDATE SET expires_at=excluded.expires_at;
    INSERT INTO aether_vip.purchase VALUES (p_account,p_request,p_days,purchased_at,expires,coins,coins-price);
    RETURN expires;
END;
$$;
REVOKE ALL ON SCHEMA aether_vip FROM PUBLIC;
REVOKE ALL ON FUNCTION aether_vip.buy_alpha(text,uuid,uuid,uuid,smallint) FROM PUBLIC;
COMMIT;
