-- Isolated staging upgrade. Apply after the native VIP schema and migration 009.
BEGIN;

CREATE OR REPLACE FUNCTION aether_vip.buy_alpha(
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

    purchased_at := clock_timestamp();
    SELECT expires_at INTO expires FROM aether_vip.entitlement WHERE account_id=p_account;
    IF expires > purchased_at THEN
        RAISE EXCEPTION 'VIP is already active' USING ERRCODE='P0001';
    END IF;

    SELECT wcoin_c_price INTO STRICT price FROM aether_vip.product WHERE days=p_days AND enabled FOR SHARE;
    IF coins < price THEN
        RAISE EXCEPTION 'Insufficient WCoin C' USING ERRCODE='P0001';
    END IF;


    expires := purchased_at + make_interval(hours => p_days * 24);
    UPDATE data."Account" SET "WCoinC"=coins-price WHERE "Id"=p_account;

    INSERT INTO aether_vip.entitlement VALUES (p_account,expires)
    ON CONFLICT (account_id) DO UPDATE SET expires_at=excluded.expires_at;
    INSERT INTO aether_vip.purchase VALUES (p_account,p_request,p_days,purchased_at,expires,coins,coins-price);
    RETURN expires;
END;
$$;

CREATE OR REPLACE FUNCTION aether_build.begin_vip_checkout_demo(p_account uuid,p_character uuid,p_realm text,p_product text)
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
    -- Serialize with native purchase and DEMO confirmation on the same account.
    PERFORM 1 FROM data."Account" WHERE "Id"=p_account FOR UPDATE;
    IF NOT FOUND OR EXISTS (
        SELECT 1 FROM aether_vip.entitlement WHERE account_id=p_account AND expires_at>clock_timestamp()
    ) THEN RETURN NULL; END IF;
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

        -- The native WCoinC path locks this same account row before checking the active entitlement.
        PERFORM 1 FROM data."Account" WHERE "Id"=p_account FOR UPDATE;
        IF NOT FOUND THEN RETURN NULL; END IF;
        activated := clock_timestamp();
        SELECT expires_at INTO new_expiry FROM aether_vip.entitlement WHERE account_id=p_account;
        IF new_expiry > activated THEN
            UPDATE aether_build.premium_checkout SET status='CANCELLED',finished_at=activated
            WHERE order_id=checkout.order_id;
            RETURN 'CANCELLED';
        END IF;
        new_expiry := activated + make_interval(hours => product.duration_days * 24);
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
