BEGIN;
CREATE TABLE aether_build.donate_products (
    product_id text PRIMARY KEY,
    price_minor integer NOT NULL CHECK (price_minor > 0),
    currency text NOT NULL CHECK (currency ~ '^[A-Z]{3}$'),
    entitlement_scope text NOT NULL CHECK (entitlement_scope IN ('account','character')),
    allowed_realms text[] NOT NULL CHECK (cardinality(allowed_realms) > 0
        AND array_position(allowed_realms, NULL) IS NULL
        AND allowed_realms <@ ARRAY['origin','legacy','evolution','ascension']::text[]),
    duration_days integer CHECK (duration_days > 0),
    activation_handler text NOT NULL CHECK (activation_handler IN ('build_slots')),
    enabled_demo boolean NOT NULL DEFAULT false,
    revision integer NOT NULL DEFAULT 1 CHECK (revision > 0)
);
INSERT INTO aether_build.donate_products
    (product_id, price_minor, currency, entitlement_scope, allowed_realms, duration_days, activation_handler, enabled_demo)
VALUES ('BUILD_PREMIUM_2_SLOTS', 2000, 'EUR', 'character', ARRAY['origin','legacy','evolution','ascension'], NULL, 'build_slots', true);
ALTER TABLE aether_build.premium_checkout
    ADD CONSTRAINT premium_checkout_product_fk FOREIGN KEY (product_id) REFERENCES aether_build.donate_products;
REVOKE ALL ON aether_build.donate_products FROM PUBLIC;
CREATE OR REPLACE FUNCTION aether_build.begin_premium_checkout(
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
    INSERT INTO aether_build.premium_checkout
        (token_hash, account_id, character_id, realm, product_id, price_minor, currency)
    SELECT sha256(convert_to(token, 'UTF8')), p_account, p_character, p_realm,
        product_id, price_minor, currency
    FROM aether_build.donate_products
    WHERE product_id = 'BUILD_PREMIUM_2_SLOTS' AND enabled_demo
        AND p_realm = ANY (allowed_realms) AND entitlement_scope = 'character'
        AND activation_handler = 'build_slots' AND duration_days IS NULL
    ON CONFLICT (character_id, realm)
        WHERE status IN ('CREATED','PENDING_PAYMENT','PAID_VERIFIED','ACTIVATION_PENDING')
    DO UPDATE SET token_hash = EXCLUDED.token_hash
        WHERE premium_checkout.account_id = EXCLUDED.account_id AND premium_checkout.status = 'CREATED';
    RETURN CASE WHEN FOUND THEN token ELSE NULL END;
END;
$$;

COMMIT;
