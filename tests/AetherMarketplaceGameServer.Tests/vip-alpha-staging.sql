BEGIN;
DO $$
DECLARE
    nonce uuid := gen_random_uuid();
    account uuid := gen_random_uuid();
    initial_request uuid := gen_random_uuid();
    initial_expiry timestamptz;
    extended_expiry timestamptz;
BEGIN
    INSERT INTO data."Account" VALUES (account,500,40);
    BEGIN
        PERFORM aether_vip.buy_alpha('Origin',nonce,account,initial_request,7::smallint);
        RAISE EXCEPTION 'Unbound VIP purchase accepted';
    EXCEPTION WHEN insufficient_privilege THEN NULL;
    END;
    INSERT INTO aether_vip.alpha_binding VALUES (true,'Origin',nonce);
    INSERT INTO aether_vip.product VALUES (7,100,true),(30,300,true);
    initial_expiry := aether_vip.buy_alpha('Origin',nonce,account,initial_request,7::smallint);
    IF aether_vip.buy_alpha('Origin',nonce,account,initial_request,7::smallint) <> initial_expiry THEN
        RAISE EXCEPTION 'VIP replay returned a different expiry';
    END IF;
    BEGIN
        PERFORM aether_vip.buy_alpha('Origin',nonce,account,initial_request,30::smallint);
        RAISE EXCEPTION 'Conflicting duration accepted';
    EXCEPTION WHEN invalid_parameter_value THEN NULL;
    END;
    extended_expiry := aether_vip.buy_alpha('Origin',nonce,account,gen_random_uuid(),30::smallint);
    IF extended_expiry-initial_expiry <> interval '720 hours'
        OR (SELECT expires_at-created_at FROM aether_vip.purchase WHERE request_id=initial_request) <> interval '168 hours'
        OR (SELECT "WCoinC" FROM data."Account" WHERE "Id"=account) <> 100
        OR (SELECT "WCoinP" FROM data."Account" WHERE "Id"=account) <> 40
        OR (SELECT count(*) FROM aether_vip.purchase) <> 2 THEN
        RAISE EXCEPTION 'Incorrect term, debit or currency isolation';
    END IF;
    BEGIN
        PERFORM aether_vip.buy_alpha('Origin',nonce,account,gen_random_uuid(),30::smallint);
        RAISE EXCEPTION 'Insufficient funds accepted';
    EXCEPTION WHEN raise_exception THEN
        IF SQLERRM <> 'Insufficient WCoin C' THEN RAISE; END IF;
    END;
    IF (SELECT count(*) FROM aether_vip.purchase) <> 2
        OR (SELECT expires_at FROM aether_vip.entitlement WHERE account_id=account) <> extended_expiry THEN
        RAISE EXCEPTION 'Failed debit changed purchase state';
    END IF;
    RAISE NOTICE 'PASS VIP unarmed binding, 7/30 days, renewal, replay, insufficient funds, WCoin isolation';
END
$$;
ROLLBACK;
