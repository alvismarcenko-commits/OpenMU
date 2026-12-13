BEGIN;
DO $guard$
BEGIN
    IF current_database() !~ '^aether_gr_test_cc000015_vip_guard_' THEN
        RAISE EXCEPTION 'This test requires a disposable CC-000015 VIP Donate/Alpha clone';
    END IF;
END;
$guard$;
DO $test$
#variable_conflict use_variable
DECLARE
    account_id uuid;
    character_id uuid;
    binding uuid;
    first_days smallint;
    next_days smallint;
    request uuid;
    expiry timestamptz;
    pending text;
    result text;
    balance integer;
    previously integer;
BEGIN
    SELECT a."Id",c."Id" INTO STRICT account_id,character_id
    FROM data."Account" a JOIN data."Character" c ON c."AccountId"=a."Id" WHERE c."Name"='Treas141';
    SELECT nonce INTO STRICT binding FROM aether_vip.alpha_binding WHERE realm='Origin';
    FOREACH first_days IN ARRAY ARRAY[7,30]::smallint[] LOOP
        FOREACH next_days IN ARRAY ARRAY[7,30]::smallint[] LOOP
            BEGIN
                DELETE FROM aether_vip.entitlement e WHERE e.account_id=account_id;
                UPDATE data."Account" SET "WCoinC"=1000 WHERE "Id"=account_id;
                SELECT count(*) INTO previously FROM aether_vip.purchase p WHERE p.account_id=account_id;
                pending := aether_build.begin_vip_checkout_demo(account_id,character_id,'origin','VIP_'||next_days||'_DAYS');
                IF pending IS NULL THEN RAISE EXCEPTION 'Missing pending checkout'; END IF;
                request := gen_random_uuid();
                expiry := aether_vip.buy_alpha('Origin',binding,account_id,request,first_days);
                IF aether_vip.buy_alpha('Origin',binding,account_id,request,first_days) <> expiry THEN RAISE EXCEPTION 'Exact replay differs'; END IF;
                BEGIN
                    PERFORM aether_vip.buy_alpha('Origin',binding,account_id,gen_random_uuid(),next_days);
                    RAISE EXCEPTION 'Active native buy succeeded' USING ERRCODE='ZX002';
                EXCEPTION WHEN raise_exception THEN
                    IF SQLERRM <> 'VIP is already active' THEN RAISE; END IF;
                END;
                IF aether_build.begin_vip_checkout_demo(account_id,character_id,'origin','VIP_'||next_days||'_DAYS') IS NOT NULL THEN
                    RAISE EXCEPTION 'Active DEMO checkout started';
                END IF;
                result := aether_build.finish_premium_checkout_demo(account_id,pending,'confirm');
                IF result IS DISTINCT FROM 'CANCELLED'
                    OR aether_build.finish_premium_checkout_demo(account_id,pending,'confirm') IS DISTINCT FROM 'CANCELLED' THEN
                    RAISE EXCEPTION 'Stale DEMO confirmation was not cancelled idempotently';
                END IF;
                SELECT "WCoinC" INTO STRICT balance FROM data."Account" WHERE "Id"=account_id;
                IF balance <> 1000-(SELECT wcoin_c_price FROM aether_vip.product WHERE days=first_days)
                    OR expiry <> (SELECT expires_at FROM aether_vip.entitlement e WHERE e.account_id=account_id)
                    OR (SELECT count(*) FROM aether_vip.purchase p WHERE p.account_id=account_id) <> previously+1 THEN
                    RAISE EXCEPTION 'Denied operation mutated VIP or currency';
                END IF;
                RAISE NOTICE 'PASS % → % Native purchase + exact replay + native denial + DEMO begin denial + DEMO stale confirmation denial',first_days,next_days;
                RAISE SQLSTATE 'ZX001';
            EXCEPTION WHEN SQLSTATE 'ZX001' THEN NULL;
            END;
            BEGIN
                DELETE FROM aether_vip.entitlement e WHERE e.account_id=account_id;
                UPDATE data."Account" SET "WCoinC"=1000 WHERE "Id"=account_id;
                pending := aether_build.begin_vip_checkout_demo(account_id,character_id,'origin','VIP_'||first_days||'_DAYS');
                IF aether_build.finish_premium_checkout_demo(account_id,pending,'confirm') IS DISTINCT FROM 'COMPLETED'
                    OR aether_build.finish_premium_checkout_demo(account_id,pending,'confirm') IS DISTINCT FROM 'COMPLETED' THEN
                    RAISE EXCEPTION 'DEMO activation/replay failed';
                END IF;
                SELECT e.expires_at INTO STRICT expiry FROM aether_vip.entitlement e WHERE e.account_id=account_id;
                IF aether_build.begin_vip_checkout_demo(account_id,character_id,'origin','VIP_'||next_days||'_DAYS') IS NOT NULL THEN
                    RAISE EXCEPTION 'Second DEMO started';
                END IF;
                BEGIN
                    PERFORM aether_vip.buy_alpha('Origin',binding,account_id,gen_random_uuid(),next_days);
                    RAISE EXCEPTION 'Native purchase after DEMO succeeded' USING ERRCODE='ZX002';
                EXCEPTION WHEN raise_exception THEN
                    IF SQLERRM <> 'VIP is already active' THEN RAISE; END IF;
                END;
                IF expiry <> (SELECT e.expires_at FROM aether_vip.entitlement e WHERE e.account_id=account_id)
                   OR (SELECT "WCoinC" FROM data."Account" WHERE "Id"=account_id) <> 1000 THEN RAISE EXCEPTION 'Denied path changed state'; END IF;
                RAISE NOTICE 'PASS % → % DEMO activation + replay + active DEMO and native denial',first_days,next_days;
                RAISE SQLSTATE 'ZX001';
            EXCEPTION WHEN SQLSTATE 'ZX001' THEN NULL;
            END;
        END LOOP;
    END LOOP;
END;
$test$;
ROLLBACK;
