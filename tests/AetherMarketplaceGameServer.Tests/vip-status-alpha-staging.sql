BEGIN;
DO $$
DECLARE
    bound uuid := gen_random_uuid();
    actor uuid := (SELECT "Id" FROM data."Account" WHERE "LoginName"='siege14a');
    purchase uuid := gen_random_uuid();
    purchased timestamptz;
    extended timestamptz;
BEGIN
    IF current_database() <> 'cc000015_siege_alpha' OR actor IS NULL THEN
        RAISE EXCEPTION 'Isolated Alpha test actor required';
    END IF;
    INSERT INTO aether_vip.alpha_binding VALUES (true,'Origin',bound);
    INSERT INTO aether_vip.product VALUES (7,100,true),(30,300,true);
    UPDATE data."Account" SET "WCoinC"=400 WHERE "Id"=actor;
    IF aether_vip.active_expiry_alpha('Origin',bound,actor) IS NOT NULL THEN
        RAISE EXCEPTION 'Unexpected entitlement';
    END IF;
    purchased := aether_vip.buy_alpha('Origin',bound,actor,purchase,7::smallint);
    IF aether_vip.active_expiry_alpha('Origin',bound,actor) IS DISTINCT FROM purchased
       OR aether_vip.buy_alpha('Origin',bound,actor,purchase,7::smallint) IS DISTINCT FROM purchased THEN
        RAISE EXCEPTION 'Wrong activation or replay';
    END IF;
    extended := aether_vip.buy_alpha('Origin',bound,actor,gen_random_uuid(),30::smallint);
    IF extended-purchased <> interval '720 hours'
       OR aether_vip.active_expiry_alpha('Legacy',bound,actor) IS NOT NULL
       OR aether_vip.active_expiry_alpha('Origin',gen_random_uuid(),actor) IS NOT NULL THEN
        RAISE EXCEPTION 'Wrong renewal or isolation';
    END IF;
    BEGIN
        PERFORM aether_vip.buy_alpha('Origin',bound,actor,gen_random_uuid(),7::smallint);
        RAISE EXCEPTION 'Insufficient funds accepted';
    EXCEPTION WHEN raise_exception THEN
        IF SQLERRM <> 'Insufficient WCoin C' THEN RAISE; END IF;
    END;
    UPDATE aether_vip.entitlement SET expires_at=statement_timestamp() WHERE account_id=actor;
    IF aether_vip.active_expiry_alpha('Origin',bound,actor) IS NOT NULL
       OR (SELECT "WCoinC" FROM data."Account" WHERE "Id"=actor) <> 0
       OR (SELECT count(*) FROM aether_vip.purchase WHERE account_id=actor) <> 2 THEN
        RAISE EXCEPTION 'Expiry or debit invariant failed';
    END IF;
    RAISE NOTICE 'PASS VIP 7/30, renewal, expiry boundary, replay, insufficient funds, Realm and nonce';
END
$$;
ROLLBACK;
