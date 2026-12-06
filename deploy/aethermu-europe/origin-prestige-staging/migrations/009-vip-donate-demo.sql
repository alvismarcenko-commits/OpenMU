-- Extends CC-000014's checkout and catalogue for explicitly isolated VIP DEMO.
BEGIN;
DO $$ BEGIN
    IF current_database() NOT LIKE 'aether_gr_test_%'
        OR (SELECT count(*) FROM shop_admin.lab_identity) <> 1
        OR NOT EXISTS (SELECT FROM shop_admin.lab_identity l
                       JOIN aether_vip.alpha_binding b ON b.realm=initcap(l.realm)) THEN
        RAISE EXCEPTION 'Isolated VIP DEMO binding required' USING ERRCODE='42501';
    END IF;
END $$;

ALTER TABLE aether_build.donate_products DROP CONSTRAINT donate_products_activation_handler_check;
ALTER TABLE aether_build.donate_products ADD CONSTRAINT donate_products_activation_handler_check
    CHECK (activation_handler IN ('build_slots','vip_days'));

INSERT INTO aether_build.donate_products
    (product_id,price_minor,currency,entitlement_scope,allowed_realms,duration_days,activation_handler,enabled_demo)
VALUES
    ('VIP_7_DAYS',100,'EUR','account',ARRAY['origin','legacy','evolution','ascension'],7,'vip_days',true),
    ('VIP_30_DAYS',300,'EUR','account',ARRAY['origin','legacy','evolution','ascension'],30,'vip_days',true);

ALTER TABLE aether_build.premium_checkout DROP CONSTRAINT premium_checkout_product_id_check;
ALTER TABLE aether_build.premium_checkout DROP CONSTRAINT premium_checkout_price_minor_check;
ALTER TABLE aether_build.premium_checkout ADD COLUMN product_revision integer NOT NULL DEFAULT 1 CHECK(product_revision>0);
ALTER TABLE aether_build.premium_checkout ADD CONSTRAINT checkout_product_price_check CHECK
    ((product_id='BUILD_PREMIUM_2_SLOTS' AND price_minor=2000)
      OR (product_id IN ('VIP_7_DAYS','VIP_30_DAYS') AND price_minor>0));

CREATE TABLE aether_vip.demo_activation (
    order_id uuid PRIMARY KEY REFERENCES aether_build.premium_checkout(order_id),
    account_id uuid NOT NULL REFERENCES data."Account"("Id"),
    realm text NOT NULL CHECK (realm IN ('origin','legacy','evolution','ascension')),
    product_id text NOT NULL REFERENCES aether_build.donate_products(product_id),
    days integer NOT NULL CHECK (days IN (7,30)),
    activated_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL CHECK (expires_at>activated_at)
);
ALTER TABLE aether_build.premium_checkout ADD COLUMN vip_activation_id uuid UNIQUE
    REFERENCES aether_vip.demo_activation(order_id);
REVOKE ALL ON aether_vip.demo_activation FROM PUBLIC;
CREATE TRIGGER vip_demo_activation_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON aether_vip.demo_activation
    FOR EACH STATEMENT EXECUTE FUNCTION aether_marketplace.reject_guild_ac_ledger_mutation();

CREATE FUNCTION aether_build.begin_vip_checkout_demo(p_account uuid,p_character uuid,p_realm text,p_product text)
RETURNS text LANGUAGE plpgsql SET search_path=pg_catalog AS $$
DECLARE token text := replace(gen_random_uuid()::text || gen_random_uuid()::text,'-','');
BEGIN
    IF p_product NOT IN ('VIP_7_DAYS','VIP_30_DAYS') OR p_product IS NULL
        OR NOT EXISTS (SELECT 1 FROM shop_admin.lab_identity WHERE realm=p_realm)
        OR NOT EXISTS (SELECT 1 FROM aether_vip.alpha_binding WHERE realm=initcap(p_realm)) THEN
        RETURN NULL;
    END IF;
    PERFORM 1 FROM data."Character" WHERE "Id"=p_character AND "AccountId"=p_account FOR UPDATE;
    IF NOT FOUND THEN RETURN NULL; END IF;
    UPDATE aether_build.premium_checkout SET status='EXPIRED',finished_at=clock_timestamp()
    WHERE character_id=p_character AND realm=p_realm
      AND status IN ('CREATED','PENDING_PAYMENT') AND expires_at<=clock_timestamp();
    INSERT INTO aether_build.premium_checkout(token_hash,account_id,character_id,realm,product_id,price_minor,currency,product_revision)
    SELECT sha256(convert_to(token,'UTF8')),p_account,p_character,p_realm,product_id,price_minor,currency,revision
    FROM aether_build.donate_products
    WHERE product_id=p_product AND enabled_demo AND p_realm=ANY(allowed_realms)
      AND entitlement_scope='account' AND activation_handler='vip_days'
      AND duration_days=CASE p_product WHEN 'VIP_7_DAYS' THEN 7 ELSE 30 END
    ON CONFLICT(character_id,realm)
        WHERE status IN ('CREATED','PENDING_PAYMENT','PAID_VERIFIED','ACTIVATION_PENDING')
    DO UPDATE SET token_hash=excluded.token_hash
        WHERE premium_checkout.account_id=excluded.account_id AND premium_checkout.status='CREATED'
          AND premium_checkout.product_id=excluded.product_id;
    RETURN CASE WHEN FOUND THEN token ELSE NULL END;
END $$;
REVOKE ALL ON FUNCTION aether_build.begin_vip_checkout_demo(uuid,uuid,text,text) FROM PUBLIC;
CREATE OR REPLACE FUNCTION aether_build.finish_premium_checkout_demo(
    p_account uuid, p_token text, p_action text
) RETURNS text LANGUAGE plpgsql SET search_path = pg_catalog AS $$
DECLARE
    checkout aether_build.premium_checkout%ROWTYPE;
    granted uuid;
    product aether_build.donate_products%ROWTYPE;
    new_expiry timestamptz;
    activated timestamptz;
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

    IF checkout.product_id IN ('VIP_7_DAYS','VIP_30_DAYS') THEN
        SELECT * INTO product FROM aether_build.donate_products
        WHERE product_id=checkout.product_id AND enabled_demo
          AND checkout.realm=ANY(allowed_realms) AND activation_handler='vip_days'
          AND entitlement_scope='account' AND duration_days=CASE checkout.product_id WHEN 'VIP_7_DAYS' THEN 7 ELSE 30 END
          AND price_minor=checkout.price_minor AND currency=checkout.currency AND revision=checkout.product_revision
        FOR SHARE;
        IF NOT FOUND OR NOT EXISTS (SELECT 1 FROM shop_admin.lab_identity WHERE realm=checkout.realm)
            OR NOT EXISTS (SELECT 1 FROM aether_vip.alpha_binding WHERE realm=initcap(checkout.realm)) THEN
            UPDATE aether_build.premium_checkout SET status='REVIEW_REQUIRED',finished_at=clock_timestamp()
            WHERE order_id=checkout.order_id;
            RETURN 'REVIEW_REQUIRED';
        END IF;

        -- The native WCoinC path locks this same account row before extending expiry.
        PERFORM 1 FROM data."Account" WHERE "Id"=p_account FOR UPDATE;
        IF NOT FOUND THEN RETURN NULL; END IF;
        activated := clock_timestamp();
        SELECT expires_at INTO new_expiry FROM aether_vip.entitlement WHERE account_id=p_account;
        new_expiry := greatest(activated,new_expiry) + make_interval(hours => product.duration_days * 24);
        INSERT INTO aether_vip.entitlement(account_id,expires_at) VALUES (p_account,new_expiry)
        ON CONFLICT (account_id) DO UPDATE SET expires_at=excluded.expires_at;
        INSERT INTO aether_vip.demo_activation(order_id,account_id,realm,product_id,days,activated_at,expires_at)
        VALUES (checkout.order_id,p_account,checkout.realm,checkout.product_id,product.duration_days,activated,new_expiry);
        UPDATE aether_build.premium_checkout SET status='COMPLETED',payment_id=gen_random_uuid(),
            vip_activation_id=checkout.order_id,finished_at=activated WHERE order_id=checkout.order_id;
        RETURN 'COMPLETED';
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
COMMIT;
