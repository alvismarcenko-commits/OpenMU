BEGIN;

DO $guard$
BEGIN
    IF current_database() <> 'unified_shop_lab_v34_marketplace_acceptance'
       OR (SELECT count(*) FROM shop_admin.lab_identity WHERE realm = 'origin') <> 1 THEN
        RAISE EXCEPTION 'This migration requires the isolated V3.4 Marketplace acceptance clone';
    END IF;
END
$guard$;

CREATE OR REPLACE FUNCTION aether_marketplace.settle_authorized_ac_entry_v30(
    p_purchase uuid, p_realm text, p_buyer uuid, p_account uuid)
RETURNS text
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
AS $function$
DECLARE
    result text;
    released_listing uuid;
BEGIN
    result := aether_marketplace.settle_authorized_ac_purchase_v4(
        p_purchase, p_realm, p_buyer, p_account);
    IF result IS DISTINCT FROM 'INSUFFICIENT_FUNDS' THEN
        RETURN result;
    END IF;

    -- The settlement function holds the reservation and listing locks and
    -- returns insufficient funds before making any wallet or ledger writes.
    UPDATE aether_marketplace.purchase_reservation p
    SET status = 'CANCELLED', updated_at = now()
    WHERE p.purchase_id = p_purchase
      AND p.realm = p_realm
      AND p.buyer_character_id = p_buyer
      AND p.status = 'RESERVED'
      AND EXISTS (
          SELECT 1 FROM aether_marketplace.settlement_ledger s
          WHERE s.purchase_id = p.purchase_id
            AND s.listing_id = p.listing_id
            AND s.status = 'PENDING'
            AND s.debit_reference IS NULL
            AND s.committed_at IS NULL
      )
    RETURNING p.listing_id INTO released_listing;

    IF NOT FOUND THEN
        RAISE EXCEPTION 'Cannot release insufficient-funds reservation %', p_purchase;
    END IF;

    UPDATE aether_marketplace.player_listing l
    SET status = 'ACTIVE', updated_at = now()
    WHERE l.listing_id = released_listing
      AND l.realm = p_realm
      AND l.status = 'RESERVED';

    IF NOT FOUND THEN
        RAISE EXCEPTION 'Cannot reopen released Marketplace listing %', released_listing;
    END IF;

    RETURN result;
END
$function$;

COMMIT;
