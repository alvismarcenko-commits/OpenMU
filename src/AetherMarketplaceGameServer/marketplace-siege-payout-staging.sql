-- Staging only. Apply after marketplace-ac-wallet-fix3.sql.
-- An operator-controlled writer must verify immutable native results and guild custody
-- before inserting the approved cycle and its recipients together. No runtime grant is installed.
BEGIN;

-- Fresh staging schema only. Existing personal payout journals require separate review.
CREATE TABLE aether_marketplace.guild_ac_treasury (
    realm text NOT NULL CHECK (realm IN ('Origin','Legacy','Evolution','Ascension')),
    guild_id uuid NOT NULL CHECK (guild_id <> '00000000-0000-0000-0000-000000000000'),
    balance bigint NOT NULL DEFAULT 0 CHECK (balance >= 0),
    frozen_at timestamptz,
    freeze_reason text,
    PRIMARY KEY (realm, guild_id),
    CHECK ((frozen_at IS NULL AND freeze_reason IS NULL)
        OR (frozen_at IS NOT NULL AND COALESCE(btrim(freeze_reason), '') <> ''))
);

CREATE TABLE aether_marketplace.guild_ac_ledger (
    operation_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    realm text NOT NULL,
    guild_id uuid NOT NULL,
    cycle_id uuid NOT NULL,
    amount bigint NOT NULL CHECK (amount > 0),
    balance_before bigint NOT NULL CHECK (balance_before >= 0),
    balance_after bigint NOT NULL CHECK (balance_after::numeric = balance_before::numeric + amount),
    recorded_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (realm, cycle_id, guild_id),
    FOREIGN KEY (realm, guild_id) REFERENCES aether_marketplace.guild_ac_treasury
);

CREATE FUNCTION aether_marketplace.reject_guild_ac_ledger_mutation()
RETURNS trigger LANGUAGE plpgsql SET search_path = pg_catalog AS $$
BEGIN
    RAISE EXCEPTION 'Guild AC ledger is append-only';
END;
$$;

CREATE TRIGGER guild_ac_ledger_append_only
BEFORE UPDATE OR DELETE OR TRUNCATE ON aether_marketplace.guild_ac_ledger
FOR EACH STATEMENT EXECUTE FUNCTION aether_marketplace.reject_guild_ac_ledger_mutation();

CREATE TABLE aether_marketplace.siege_payout_cycle (
    realm text NOT NULL CHECK (realm IN ('Origin','Legacy','Evolution','Ascension')),
    cycle_id uuid NOT NULL,
    evidence text NOT NULL CHECK (btrim(evidence) <> ''),
    approved_by text NOT NULL CHECK (btrim(approved_by) <> ''),
    available_ac bigint CHECK (available_ac >= 0),
    rollover_ac bigint CHECK (rollover_ac BETWEEN 0 AND available_ac),
    settled_at timestamptz,
    cancelled_at timestamptz CHECK (cancelled_at IS NULL OR settled_at IS NULL),
    PRIMARY KEY (realm, cycle_id),
    CHECK ((settled_at IS NULL AND available_ac IS NULL AND rollover_ac IS NULL)
        OR (settled_at IS NOT NULL AND available_ac IS NOT NULL AND rollover_ac IS NOT NULL))
);

ALTER TABLE aether_marketplace.guild_ac_ledger
    ADD FOREIGN KEY (realm, cycle_id) REFERENCES aether_marketplace.siege_payout_cycle;

CREATE TABLE aether_marketplace.siege_payout_recipient (
    realm text NOT NULL,
    cycle_id uuid NOT NULL,
    place smallint NOT NULL CHECK (place BETWEEN 1 AND 3),
    guild_id uuid NOT NULL,
    PRIMARY KEY (realm, cycle_id, place),
    UNIQUE (realm, cycle_id, guild_id),
    FOREIGN KEY (realm, cycle_id) REFERENCES aether_marketplace.siege_payout_cycle,
    FOREIGN KEY (realm, guild_id) REFERENCES aether_marketplace.guild_ac_treasury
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

    IF cycle.cancelled_at IS NOT NULL THEN
        RAISE EXCEPTION 'Cancelled Siege cycle cannot pay out';
    END IF;

    -- The realm's existing Marketplace treasury wallet is the serialization point.
    SELECT balance INTO STRICT available FROM aether_marketplace.ac_wallet
    WHERE realm = p_realm AND account_id = treasury FOR UPDATE;

    FOR recipient IN
        SELECT r.place, r.guild_id, g.balance, g.frozen_at
        FROM aether_marketplace.siege_payout_recipient r
        JOIN aether_marketplace.guild_ac_treasury g USING (realm, guild_id)
        WHERE r.realm = p_realm AND r.cycle_id = p_cycle ORDER BY r.place
        FOR UPDATE OF r, g
    LOOP
        award := floor(available::numeric * (CASE recipient.place
            WHEN 1 THEN 50 WHEN 2 THEN 30 ELSE 20 END) / 100)::bigint;
        IF award = 0 OR recipient.frozen_at IS NOT NULL THEN
            CONTINUE;
        END IF;

        UPDATE aether_marketplace.guild_ac_treasury
        SET balance = balance + award
        WHERE realm = p_realm AND guild_id = recipient.guild_id;

        INSERT INTO aether_marketplace.guild_ac_ledger
            (realm, guild_id, cycle_id, amount, balance_before, balance_after)
        VALUES (p_realm, recipient.guild_id, p_cycle, award, recipient.balance, recipient.balance + award);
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
