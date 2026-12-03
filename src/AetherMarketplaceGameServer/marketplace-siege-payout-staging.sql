-- Staging only. Apply after marketplace-ac-wallet-fix3.sql.
-- An operator-controlled writer must verify immutable native results and guild custody
-- before inserting the approved cycle and its recipients together. No runtime grant is installed.
BEGIN;

CREATE TABLE aether_marketplace.siege_payout_cycle (
    realm text NOT NULL CHECK (realm IN ('Origin','Legacy','Evolution','Ascension')),
    cycle_id uuid NOT NULL,
    evidence text NOT NULL CHECK (btrim(evidence) <> ''),
    approved_by text NOT NULL CHECK (btrim(approved_by) <> ''),
    available_ac bigint CHECK (available_ac >= 0),
    rollover_ac bigint CHECK (rollover_ac BETWEEN 0 AND available_ac),
    settled_at timestamptz,
    PRIMARY KEY (realm, cycle_id),
    CHECK ((settled_at IS NULL AND available_ac IS NULL AND rollover_ac IS NULL)
        OR (settled_at IS NOT NULL AND available_ac IS NOT NULL AND rollover_ac IS NOT NULL))
);

CREATE TABLE aether_marketplace.siege_payout_recipient (
    realm text NOT NULL,
    cycle_id uuid NOT NULL,
    place smallint NOT NULL CHECK (place BETWEEN 1 AND 3),
    guild_id uuid NOT NULL,
    account_id uuid NOT NULL CHECK (account_id <> '00000000-0000-0000-0000-000000000001'),
    PRIMARY KEY (realm, cycle_id, place),
    UNIQUE (realm, cycle_id, guild_id),
    UNIQUE (realm, cycle_id, account_id),
    FOREIGN KEY (realm, cycle_id) REFERENCES aether_marketplace.siege_payout_cycle,
    FOREIGN KEY (realm, account_id) REFERENCES aether_marketplace.ac_wallet
);

CREATE FUNCTION aether_marketplace.settle_siege_payout(p_realm text, p_cycle uuid)
RETURNS bigint
LANGUAGE plpgsql
SECURITY INVOKER
SET search_path = pg_catalog
AS $$
DECLARE
    treasury constant uuid := '00000000-0000-0000-0000-000000000001';
    cycle aether_marketplace.siege_payout_cycle%ROWTYPE;
    recipient record;
    available bigint;
    paid bigint := 0;
    award bigint;
    operation_prefix text := 'siege:' || p_realm || ':' || p_cycle::text || ':';
BEGIN
    SELECT * INTO STRICT cycle FROM aether_marketplace.siege_payout_cycle
    WHERE realm = p_realm AND cycle_id = p_cycle FOR UPDATE;
    IF cycle.settled_at IS NOT NULL THEN
        RETURN cycle.rollover_ac;
    END IF;

    -- Match Marketplace settlement's deterministic wallet order.
    PERFORM 1 FROM aether_marketplace.ac_wallet w
    WHERE w.realm = p_realm AND (w.account_id = treasury OR w.account_id IN (
        SELECT r.account_id FROM aether_marketplace.siege_payout_recipient r
        WHERE r.realm = p_realm AND r.cycle_id = p_cycle
    )) ORDER BY w.account_id FOR UPDATE;

    SELECT balance INTO STRICT available FROM aether_marketplace.ac_wallet
    WHERE realm = p_realm AND account_id = treasury;

    FOR recipient IN
        SELECT r.place, r.account_id, w.balance
        FROM aether_marketplace.siege_payout_recipient r
        JOIN aether_marketplace.ac_wallet w USING (realm, account_id)
        WHERE r.realm = p_realm AND r.cycle_id = p_cycle ORDER BY r.place
    LOOP
        award := floor(available::numeric * (CASE recipient.place
            WHEN 1 THEN 50 WHEN 2 THEN 30 ELSE 20 END) / 100)::bigint;
        IF award = 0 THEN
            CONTINUE;
        END IF;

        UPDATE aether_marketplace.ac_wallet
        SET balance = balance + award, updated_at = now()
        WHERE realm = p_realm AND account_id = recipient.account_id;

        INSERT INTO aether_marketplace.ac_wallet_ledger
            (operation_id, realm, account_id, amount, balance_before, balance_after, operation_type, reference)
        VALUES (gen_random_uuid(), p_realm, recipient.account_id, award, recipient.balance,
                recipient.balance + award, 'CREDIT', operation_prefix || recipient.place);
        paid := paid + award;
    END LOOP;

    IF paid > 0 THEN
        UPDATE aether_marketplace.ac_wallet SET balance = available - paid, updated_at = now()
        WHERE realm = p_realm AND account_id = treasury;

        INSERT INTO aether_marketplace.ac_wallet_ledger
            (operation_id, realm, account_id, amount, balance_before, balance_after, operation_type, reference)
        VALUES (gen_random_uuid(), p_realm, treasury, -paid, available, available - paid,
                'DEBIT', operation_prefix || 'treasury');
    END IF;

    UPDATE aether_marketplace.siege_payout_cycle
    SET available_ac = available, rollover_ac = available - paid, settled_at = now()
    WHERE realm = p_realm AND cycle_id = p_cycle;
    RETURN available - paid;
END;
$$;

REVOKE ALL ON FUNCTION aether_marketplace.settle_siege_payout(text, uuid) FROM PUBLIC;
COMMIT;
