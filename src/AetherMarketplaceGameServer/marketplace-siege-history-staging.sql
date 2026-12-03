-- Staging amendment. Apply after marketplace-siege-payout-staging.sql.
BEGIN;

CREATE FUNCTION aether_marketplace.guard_siege_cycle_history()
RETURNS trigger LANGUAGE plpgsql SET search_path = pg_catalog AS $$
BEGIN
    IF OLD.settled_at IS NOT NULL OR OLD.cancelled_at IS NOT NULL THEN
        RAISE EXCEPTION 'Terminal Siege cycle cannot be modified' USING ERRCODE = '55000';
    END IF;
    IF TG_OP = 'DELETE' THEN
        RETURN OLD;
    END IF;
    RETURN NEW;
END;
$$;

CREATE FUNCTION aether_marketplace.guard_siege_recipient_history()
RETURNS trigger LANGUAGE plpgsql SET search_path = pg_catalog AS $$
DECLARE
    payout aether_marketplace.siege_payout_cycle%ROWTYPE;
    recipient aether_marketplace.siege_payout_recipient%ROWTYPE;
BEGIN
    IF TG_OP = 'UPDATE' THEN
        RAISE EXCEPTION 'Replace pending Siege recipients by delete and insert' USING ERRCODE = '55000';
    END IF;

    IF TG_OP = 'DELETE' THEN
        recipient := OLD;
    ELSE
        recipient := NEW;
    END IF;

    SELECT * INTO STRICT payout FROM aether_marketplace.siege_payout_cycle
    WHERE realm = recipient.realm AND cycle_id = recipient.cycle_id FOR UPDATE;
    IF payout.settled_at IS NOT NULL OR payout.cancelled_at IS NOT NULL THEN
        RAISE EXCEPTION 'Terminal Siege recipients cannot be modified' USING ERRCODE = '55000';
    END IF;

    RETURN recipient;
END;
$$;

CREATE TRIGGER siege_cycle_history_guard
BEFORE UPDATE OR DELETE ON aether_marketplace.siege_payout_cycle
FOR EACH ROW EXECUTE FUNCTION aether_marketplace.guard_siege_cycle_history();

CREATE TRIGGER siege_recipient_history_guard
BEFORE INSERT OR UPDATE OR DELETE ON aether_marketplace.siege_payout_recipient
FOR EACH ROW EXECUTE FUNCTION aether_marketplace.guard_siege_recipient_history();

CREATE TRIGGER siege_recipient_no_truncate
BEFORE TRUNCATE ON aether_marketplace.siege_payout_recipient
FOR EACH STATEMENT EXECUTE FUNCTION aether_marketplace.reject_guild_ac_ledger_mutation();

COMMIT;
