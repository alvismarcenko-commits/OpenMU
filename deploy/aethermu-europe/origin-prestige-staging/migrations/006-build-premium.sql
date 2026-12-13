BEGIN;

ALTER TABLE aether_build.presets DROP CONSTRAINT presets_slot_check;
ALTER TABLE aether_build.presets ADD CONSTRAINT presets_slot_check CHECK (slot BETWEEN 1 AND 5);

CREATE TABLE aether_build.premium_entitlements (
    entitlement_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    account_id uuid NOT NULL,
    character_id uuid NOT NULL,
    realm text NOT NULL CHECK (realm IN ('origin', 'legacy', 'evolution', 'ascension')),
    product_id text NOT NULL DEFAULT 'BUILD_PREMIUM_2_SLOTS' CHECK (product_id = 'BUILD_PREMIUM_2_SLOTS'),
    additional_slots integer NOT NULL DEFAULT 2 CHECK (additional_slots = 2),
    price_eur numeric(6,2) NOT NULL DEFAULT 20.00 CHECK (price_eur = 20.00),
    purchase_id uuid NOT NULL UNIQUE,
    payment_status text NOT NULL DEFAULT 'authorized_demo' CHECK (payment_status = 'authorized_demo'),
    granted_at timestamptz NOT NULL DEFAULT now(),
    status text NOT NULL DEFAULT 'active' CHECK (status IN ('active', 'inactive')),
    granted_by text NOT NULL,
    reason text NOT NULL CHECK (length(btrim(reason)) BETWEEN 1 AND 500),
    UNIQUE (character_id, realm, product_id)
);
REVOKE ALL ON aether_build.premium_entitlements FROM PUBLIC;

-- Invoker rights only. A deployment must explicitly authorize the calling role.
CREATE FUNCTION aether_build.grant_premium_demo(
    p_account uuid, p_character uuid, p_realm text, p_purchase uuid, p_reason text
) RETURNS uuid LANGUAGE plpgsql SET search_path = pg_catalog AS $$
DECLARE
    granted uuid;
BEGIN
    IF p_account IS NULL OR p_character IS NULL OR p_purchase IS NULL
        OR p_realm IS NULL OR p_realm NOT IN ('origin', 'legacy', 'evolution', 'ascension')
        OR p_reason IS NULL OR length(btrim(p_reason)) NOT BETWEEN 1 AND 500 THEN
        RAISE EXCEPTION 'Invalid Build Premium grant' USING ERRCODE = '22023';
    END IF;

    IF (SELECT count(*) FROM shop_admin.lab_identity) <> 1
        OR NOT EXISTS (SELECT 1 FROM shop_admin.lab_identity WHERE realm = p_realm) THEN
        RAISE EXCEPTION 'Realm does not match this laboratory database' USING ERRCODE = '22023';
    END IF;

    PERFORM 1 FROM data."Character"
    WHERE "Id" = p_character AND "AccountId" = p_account FOR KEY SHARE;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Character does not belong to this account' USING ERRCODE = '22023';
    END IF;

    INSERT INTO aether_build.premium_entitlements
        (account_id, character_id, realm, purchase_id, granted_by, reason)
    VALUES (p_account, p_character, p_realm, p_purchase, session_user, btrim(p_reason))
    ON CONFLICT DO NOTHING
    RETURNING entitlement_id INTO granted;

    IF granted IS NOT NULL THEN
        RETURN granted;
    END IF;

    SELECT entitlement_id INTO granted FROM aether_build.premium_entitlements
    WHERE purchase_id = p_purchase AND account_id = p_account
      AND character_id = p_character AND realm = p_realm;

    IF granted IS NULL THEN
        RAISE EXCEPTION 'Purchase conflicts with an existing Build Premium grant' USING ERRCODE = '23505';
    END IF;
    RETURN granted;
END;
$$;
REVOKE ALL ON FUNCTION aether_build.grant_premium_demo(uuid, uuid, text, uuid, text) FROM PUBLIC;
COMMIT;
