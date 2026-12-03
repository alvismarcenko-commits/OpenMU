-- Run after marketplace-ac-wallet-fix3.sql and marketplace-siege-payout-staging.sql
-- in a fresh disposable database. All fixture work is rolled back.
BEGIN;
DO $$
DECLARE
    treasury constant uuid := '00000000-0000-0000-0000-000000000001';
    cycle uuid;
    wallets uuid[] := ARRAY[gen_random_uuid(), gen_random_uuid(), gen_random_uuid()];
    opening bigint;
    retained bigint;
    expected bigint;
    i integer;
    n integer;
BEGIN
    INSERT INTO aether_marketplace.ac_wallet (realm, account_id, balance)
    VALUES ('Origin', treasury, 0), ('Legacy', treasury, 1024);
    INSERT INTO aether_marketplace.ac_wallet (realm, account_id)
    SELECT 'Origin', unnest(wallets);

    FOR n IN 0..3 LOOP
        FOR opening IN SELECT unnest(ARRAY[0,101,1000]) LOOP
            cycle := gen_random_uuid();
            UPDATE aether_marketplace.ac_wallet
            SET balance = CASE WHEN account_id = treasury THEN opening ELSE 0 END WHERE realm = 'Origin';
            INSERT INTO aether_marketplace.siege_payout_cycle (realm,cycle_id,evidence,approved_by)
            VALUES ('Origin',cycle,'synthetic-final-result','fixture');
            FOR i IN 1..n LOOP
                INSERT INTO aether_marketplace.siege_payout_recipient
                VALUES ('Origin',cycle,i,gen_random_uuid(),wallets[i]);
            END LOOP;
            retained := aether_marketplace.settle_siege_payout('Origin',cycle);
            expected := opening;
            FOR i IN 1..3 LOOP
                IF i <= n THEN
                    expected := expected - opening * (ARRAY[50,30,20])[i] / 100;
                END IF;
                IF (SELECT balance FROM aether_marketplace.ac_wallet WHERE realm = 'Origin' AND account_id = wallets[i])
                    <> (CASE WHEN i <= n THEN opening * (ARRAY[50,30,20])[i] / 100 ELSE 0 END) THEN
                    RAISE EXCEPTION 'Incorrect wallet for % recipients, % AC, place %', n, opening, i;
                END IF;
            END LOOP;
            IF retained <> expected OR aether_marketplace.settle_siege_payout('Origin',cycle) <> expected
                OR (SELECT sum(balance) FROM aether_marketplace.ac_wallet WHERE realm = 'Origin') <> opening
                OR (SELECT balance FROM aether_marketplace.ac_wallet WHERE realm = 'Legacy' AND account_id = treasury) <> 1024 THEN
                RAISE EXCEPTION 'Rollover, replay, conservation or realm isolation failed';
            END IF;
            RAISE NOTICE 'PASS recipients=% opening_ac=% rollover_ac=%', n, opening, retained;
        END LOOP;
    END LOOP;

    -- Force a failure after the first award has already executed inside the call.
    cycle := gen_random_uuid();
    UPDATE aether_marketplace.ac_wallet SET balance = 100 WHERE realm = 'Origin' AND account_id = treasury;
    UPDATE aether_marketplace.ac_wallet SET balance = 0 WHERE realm = 'Origin' AND account_id = wallets[1];
    UPDATE aether_marketplace.ac_wallet SET balance = 9223372036854775807 WHERE realm = 'Origin' AND account_id = wallets[2];
    INSERT INTO aether_marketplace.siege_payout_cycle (realm,cycle_id,evidence,approved_by)
    VALUES ('Origin',cycle,'synthetic-overflow','fixture');
    INSERT INTO aether_marketplace.siege_payout_recipient VALUES
        ('Origin',cycle,1,gen_random_uuid(),wallets[1]), ('Origin',cycle,2,gen_random_uuid(),wallets[2]);
    BEGIN
        PERFORM aether_marketplace.settle_siege_payout('Origin',cycle);
        RAISE EXCEPTION 'Expected an overflow';
    EXCEPTION WHEN numeric_value_out_of_range THEN
        IF (SELECT balance FROM aether_marketplace.ac_wallet WHERE realm = 'Origin' AND account_id = wallets[1]) <> 0
            OR EXISTS (SELECT FROM aether_marketplace.ac_wallet_ledger WHERE reference LIKE 'siege:Origin:' || cycle || ':%')
            OR EXISTS (SELECT FROM aether_marketplace.siege_payout_cycle WHERE realm = 'Origin' AND cycle_id = cycle AND settled_at IS NOT NULL) THEN
            RAISE EXCEPTION 'Partial payout survived rollback';
        END IF;
    END;
    RAISE NOTICE 'PASS failed second credit rolled back first credit and ledger';
END
$$;
ROLLBACK;
