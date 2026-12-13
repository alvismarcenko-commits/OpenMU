BEGIN;

CREATE TABLE aether_build.premium_checkout (
    order_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    token_hash bytea NOT NULL UNIQUE,
    account_id uuid NOT NULL,
    character_id uuid NOT NULL,
    realm text NOT NULL CHECK (realm IN ('origin', 'legacy', 'evolution', 'ascension')),
    product_id text NOT NULL DEFAULT 'BUILD_PREMIUM_2_SLOTS' CHECK (product_id = 'BUILD_PREMIUM_2_SLOTS'),
    price_minor integer NOT NULL DEFAULT 2000 CHECK (price_minor = 2000),
    currency text NOT NULL DEFAULT 'EUR' CHECK (currency = 'EUR'),
    expires_at timestamptz NOT NULL DEFAULT (clock_timestamp() + interval '10 minutes'),
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    status text NOT NULL DEFAULT 'CREATED' CHECK (status IN
        ('CREATED','PENDING_PAYMENT','PAID_VERIFIED','ACTIVATION_PENDING','COMPLETED','CANCELLED','FAILED','EXPIRED','REVIEW_REQUIRED')),
    payment_id uuid UNIQUE,
    entitlement_id uuid UNIQUE REFERENCES aether_build.premium_entitlements,
    finished_at timestamptz
);
CREATE UNIQUE INDEX premium_checkout_one_open ON aether_build.premium_checkout (character_id, realm)
    WHERE status IN ('CREATED', 'PENDING_PAYMENT', 'PAID_VERIFIED', 'ACTIVATION_PENDING');
REVOKE ALL ON aether_build.premium_checkout FROM PUBLIC;

CREATE FUNCTION aether_build.begin_premium_checkout(
    p_account uuid, p_character uuid, p_realm text
) RETURNS text LANGUAGE plpgsql SET search_path = pg_catalog AS $$
DECLARE
    token text := replace(gen_random_uuid()::text || gen_random_uuid()::text, '-', '');
BEGIN
    IF (SELECT count(*) FROM shop_admin.lab_identity) <> 1
        OR NOT EXISTS (SELECT 1 FROM shop_admin.lab_identity WHERE realm = p_realm) THEN
        RAISE EXCEPTION 'Invalid checkout realm' USING ERRCODE = '22023';
    END IF;
    PERFORM 1 FROM data."Character" WHERE "Id" = p_character AND "AccountId" = p_account FOR UPDATE;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Invalid checkout character' USING ERRCODE = '22023';
    END IF;
    IF EXISTS (SELECT 1 FROM aether_build.premium_entitlements
        WHERE character_id = p_character AND account_id = p_account AND realm = p_realm AND status = 'active') THEN
        RETURN NULL;
    END IF;
    UPDATE aether_build.premium_checkout SET status = 'EXPIRED', finished_at = clock_timestamp()
    WHERE character_id = p_character AND realm = p_realm
      AND status IN ('CREATED','PENDING_PAYMENT') AND expires_at <= clock_timestamp();

    -- Rotate an unused link on reopen; retain the order identity and original deadline.
    INSERT INTO aether_build.premium_checkout (token_hash, account_id, character_id, realm)
    VALUES (sha256(convert_to(token, 'UTF8')), p_account, p_character, p_realm)
    ON CONFLICT (character_id, realm)
        WHERE status IN ('CREATED','PENDING_PAYMENT','PAID_VERIFIED','ACTIVATION_PENDING')
    DO UPDATE SET token_hash = EXCLUDED.token_hash
        WHERE premium_checkout.account_id = EXCLUDED.account_id AND premium_checkout.status = 'CREATED';
    RETURN CASE WHEN FOUND THEN token ELSE NULL END;
END;
$$;

CREATE FUNCTION aether_build.finish_premium_checkout_demo(
    p_account uuid, p_token text, p_action text
) RETURNS text LANGUAGE plpgsql SET search_path = pg_catalog AS $$
DECLARE
    checkout aether_build.premium_checkout%ROWTYPE;
    granted uuid;
BEGIN
    IF p_token IS NULL OR p_token !~ '^[0-9a-f]{64}$'
        OR p_action IS NULL OR p_action NOT IN ('confirm', 'cancel', 'fail') THEN
        RETURN NULL;
    END IF;
    SELECT * INTO checkout FROM aether_build.premium_checkout
    WHERE token_hash = sha256(convert_to(p_token, 'UTF8')) AND account_id = p_account;
    IF NOT FOUND THEN RETURN NULL; END IF;
    -- Match begin_checkout's character-before-order lock ordering.
    PERFORM 1 FROM data."Character" WHERE "Id" = checkout.character_id AND "AccountId" = p_account FOR UPDATE;
    IF NOT FOUND THEN RETURN NULL; END IF;
    SELECT * INTO checkout FROM aether_build.premium_checkout
    WHERE token_hash = sha256(convert_to(p_token, 'UTF8')) AND account_id = p_account FOR UPDATE;
    IF NOT FOUND THEN RETURN NULL; END IF;
    IF checkout.status NOT IN ('CREATED','PENDING_PAYMENT') THEN RETURN checkout.status; END IF;
    IF checkout.expires_at <= clock_timestamp() THEN
        UPDATE aether_build.premium_checkout SET status = 'EXPIRED', finished_at = clock_timestamp()
        WHERE order_id = checkout.order_id;
        RETURN 'EXPIRED';
    END IF;
    IF p_action IN ('cancel', 'fail') THEN
        UPDATE aether_build.premium_checkout
        SET status = CASE WHEN p_action = 'cancel' THEN 'CANCELLED' ELSE 'FAILED' END,
            finished_at = clock_timestamp()
        WHERE order_id = checkout.order_id RETURNING status INTO checkout.status;
        RETURN checkout.status;
    END IF;

    -- This adapter creates an internal DEMO payment. No provider or browser payment claim is accepted.
    granted := aether_build.grant_premium_demo(checkout.account_id, checkout.character_id, checkout.realm,
        checkout.order_id, 'Verified internal Donate DEMO checkout');
    UPDATE aether_build.premium_checkout SET status = 'COMPLETED', payment_id = gen_random_uuid(),
        entitlement_id = granted, finished_at = clock_timestamp()
    WHERE order_id = checkout.order_id;
    RETURN 'COMPLETED';
END;
$$;
REVOKE ALL ON FUNCTION aether_build.begin_premium_checkout(uuid, uuid, text) FROM PUBLIC;
REVOKE ALL ON FUNCTION aether_build.finish_premium_checkout_demo(uuid, text, text) FROM PUBLIC;
COMMIT;
