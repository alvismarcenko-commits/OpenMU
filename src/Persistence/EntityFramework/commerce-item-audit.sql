BEGIN;
DO $guard$
BEGIN
    IF left(current_database(), 17) <> 'unified_shop_lab_' THEN
        RAISE EXCEPTION 'Commerce laboratory database required';
    END IF;
END
$guard$;
CREATE TABLE IF NOT EXISTS shop_admin.item_lifecycle (
    event_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    occurred_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    transaction_id xid8 NOT NULL DEFAULT pg_current_xact_id(),
    writer name NOT NULL DEFAULT session_user,
    application text NOT NULL DEFAULT current_setting('application_name'),
    operation text NOT NULL,
    item_id uuid NOT NULL,
    old_storage uuid, old_slot integer,
    new_storage uuid, new_slot integer
);
CREATE INDEX IF NOT EXISTS item_lifecycle_item_idx ON shop_admin.item_lifecycle(item_id,event_id);
CREATE OR REPLACE FUNCTION shop_admin.capture_item_lifecycle() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog AS $fn$
BEGIN
    INSERT INTO shop_admin.item_lifecycle(operation,item_id,old_storage,old_slot,new_storage,new_slot)
    VALUES (TG_OP,coalesce(NEW."Id",OLD."Id"),OLD."ItemStorageId",OLD."ItemSlot",NEW."ItemStorageId",NEW."ItemSlot");
    RETURN NULL;
END
$fn$;
CREATE OR REPLACE TRIGGER commerce_item_lifecycle AFTER INSERT OR DELETE OR UPDATE OF "ItemStorageId","ItemSlot"
ON data."Item" FOR EACH ROW EXECUTE FUNCTION shop_admin.capture_item_lifecycle();
COMMIT;
