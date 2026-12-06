\set ON_ERROR_STOP on
BEGIN;
DO $test$
DECLARE
    sample data."Item"%ROWTYPE;
    events text[];
BEGIN
    IF left(current_database(), length('unified_shop_lab_investigation_')) <> 'unified_shop_lab_investigation_' THEN
        RAISE EXCEPTION 'Disposable investigation clone required';
    END IF;
    SELECT * INTO STRICT sample FROM data."Item" LIMIT 1;
    sample."Id" := gen_random_uuid();
    sample."ItemStorageId" := NULL;
    INSERT INTO data."Item" SELECT sample.*;
    UPDATE data."Item" SET "ItemSlot" = 13 WHERE "Id" = sample."Id";
    BEGIN
        DELETE FROM data."Item" WHERE "Id" = sample."Id";
        RAISE EXCEPTION SQLSTATE 'ZX001';
    EXCEPTION WHEN SQLSTATE 'ZX001' THEN NULL;
    END;
    DELETE FROM data."Item" WHERE "Id" = sample."Id";
    SELECT array_agg(operation ORDER BY event_id) INTO events
      FROM shop_admin.item_lifecycle WHERE item_id = sample."Id";
    IF events IS DISTINCT FROM ARRAY['INSERT','UPDATE','DELETE'] THEN
        RAISE EXCEPTION 'Unexpected lifecycle %', events;
    END IF;
END
$test$;
ROLLBACK;
