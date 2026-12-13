-- Run after the verified configuration rows have been staged in the same transaction.
DO $$
BEGIN
    IF current_database() !~ '^cc000015_recovery_[ab]$' THEN
        RAISE EXCEPTION 'This migration is restricted to CC-000015 recovery databases';
    END IF;
END $$;

LOCK TABLE config."MonsterDefinition", config."QuestReward", data."ItemStorage", data."Item",
    data."ItemOptionLink", data."ItemItemOfItemSet" IN SHARE ROW EXCLUSIVE MODE;

CREATE TEMP TABLE missing_merchant ON COMMIT DROP AS
SELECT DISTINCT m."MerchantStoreId" AS id
FROM config."MonsterDefinition" m
WHERE m."MerchantStoreId" IS NOT NULL
AND NOT EXISTS (SELECT FROM data."ItemStorage" s WHERE s."Id" = m."MerchantStoreId");

CREATE TEMP TABLE missing_quest ON COMMIT DROP AS
SELECT DISTINCT q."ItemRewardId" AS id
FROM config."QuestReward" q
WHERE q."ItemRewardId" IS NOT NULL
AND NOT EXISTS (SELECT FROM data."Item" i WHERE i."Id" = q."ItemRewardId");

DO $$
BEGIN
    IF EXISTS (SELECT id FROM missing_merchant EXCEPT SELECT "Id" FROM donor_storage)
       OR EXISTS (SELECT id FROM missing_quest EXCEPT SELECT "Id" FROM donor_item WHERE "ItemStorageId" IS NULL) THEN
        RAISE EXCEPTION 'Donor lacks exact missing merchant or detached quest rows';
    END IF;
END $$;

CREATE TEMP TABLE recovered_items ON COMMIT DROP AS
SELECT i.* FROM donor_item i
WHERE EXISTS (SELECT FROM missing_merchant m WHERE m.id = i."ItemStorageId")
   OR EXISTS (SELECT FROM missing_quest q WHERE q.id = i."Id");

CREATE SCHEMA IF NOT EXISTS aether_recovery;
CREATE TABLE IF NOT EXISTS aether_recovery.configuration_repair (
    relation text NOT NULL,
    row_key uuid NOT NULL,
    donor_sha256 text NOT NULL CHECK (donor_sha256 ~ '^[0-9A-F]{64}$'),
    recovered_at timestamptz NOT NULL DEFAULT transaction_timestamp(),
    PRIMARY KEY (relation, row_key)
);

WITH inserted AS (
    INSERT INTO data."ItemStorage" ("Id", "Money")
    SELECT "Id", "Money" FROM donor_storage WHERE "Id" IN (SELECT id FROM missing_merchant)
    RETURNING "Id"
)
INSERT INTO aether_recovery.configuration_repair(relation,row_key,donor_sha256)
SELECT 'merchant_storage',"Id",current_setting('aether.recovery_donor') FROM inserted;

WITH inserted AS (
    INSERT INTO data."Item"
        ("Id","ItemStorageId","DefinitionId","ItemSlot","Durability","Level","HasSkill","SocketCount",
         "StorePrice","PetExperience","StorePriceCoinType","StorePriceItemDefinitionId")
    SELECT "Id","ItemStorageId","DefinitionId","ItemSlot","Durability","Level","HasSkill","SocketCount",
           "StorePrice","PetExperience","StorePriceCoinType","StorePriceItemDefinitionId"
    FROM recovered_items
    RETURNING "Id","ItemStorageId"
)
INSERT INTO aether_recovery.configuration_repair(relation,row_key,donor_sha256)
SELECT CASE WHEN "ItemStorageId" IS NULL THEN 'quest_reward' ELSE 'merchant_item' END,
       "Id",current_setting('aether.recovery_donor') FROM inserted;

INSERT INTO data."ItemOptionLink" ("Id","ItemOptionId","ItemId","Level","Index")
SELECT "Id","ItemOptionId","ItemId","Level","Index" FROM donor_option
WHERE "ItemId" IN (SELECT "Id" FROM recovered_items);
INSERT INTO data."ItemItemOfItemSet" ("ItemId","ItemOfItemSetId")
SELECT "ItemId","ItemOfItemSetId" FROM donor_item_set
WHERE "ItemId" IN (SELECT "Id" FROM recovered_items);

DO $$
BEGIN
    IF NOT EXISTS (SELECT FROM pg_constraint WHERE conrelid='config."MonsterDefinition"'::regclass
                   AND conname='FK_MonsterDefinition_ItemStorage_MerchantStoreId') THEN
        ALTER TABLE config."MonsterDefinition" ADD CONSTRAINT "FK_MonsterDefinition_ItemStorage_MerchantStoreId"
        FOREIGN KEY ("MerchantStoreId") REFERENCES data."ItemStorage"("Id") ON DELETE CASCADE;
    END IF;
    IF NOT EXISTS (SELECT FROM pg_constraint WHERE conrelid='config."QuestReward"'::regclass
                   AND conname='FK_QuestReward_Item_ItemRewardId') THEN
        ALTER TABLE config."QuestReward" ADD CONSTRAINT "FK_QuestReward_Item_ItemRewardId"
        FOREIGN KEY ("ItemRewardId") REFERENCES data."Item"("Id") ON DELETE CASCADE;
    END IF;
END $$;

ALTER TABLE config."MonsterDefinition" VALIDATE CONSTRAINT "FK_MonsterDefinition_ItemStorage_MerchantStoreId";
ALTER TABLE config."QuestReward" VALIDATE CONSTRAINT "FK_QuestReward_Item_ItemRewardId";
