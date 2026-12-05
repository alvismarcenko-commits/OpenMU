BEGIN;
DO $$
DECLARE
    bound uuid := (SELECT nonce FROM aether_marketplace.siege_alpha_binding WHERE realm='Origin');
    guild_id uuid := gen_random_uuid();
    char_id uuid := gen_random_uuid();
    event_id uuid := gen_random_uuid();
    payload jsonb;
    position integer;
BEGIN
    INSERT INTO guild."Guild" ("Id","Name","Score") VALUES (guild_id,'V14TEST',0);
    INSERT INTO data."Character" ("Id","CharacterClassId","Name","CharacterSlot","CreateDate",
        "Experience","MasterExperience","LevelUpPoints","MasterLevelUpPoints","PositionX","PositionY",
        "PlayerKillCount","StateRemainingSeconds","State","CharacterStatus","Pose","UsedFruitPoints",
        "UsedNegFruitPoints","InventoryExtensions")
    SELECT char_id,"Id",'V14Read',0,now(),0,0,0,0,0,0,0,0,0,0,0,0,0,0
    FROM config."CharacterClass" LIMIT 1;
    INSERT INTO guild."GuildMember" ("Id","GuildId","Status") VALUES (char_id,guild_id,1);
    INSERT INTO aether_marketplace.ac_wallet (realm,account_id,balance)
    VALUES ('Origin','00000000-0000-0000-0000-000000000001',101)
    ON CONFLICT (realm,account_id) DO UPDATE SET balance=101;
    PERFORM aether_marketplace.settle_siege_alpha_c('Origin',bound,event_id,guild_id,false);

    FOREACH position IN ARRAY ARRAY[1,2,3,4] LOOP
        UPDATE guild."GuildMember" SET "Status"=position WHERE "Id"=char_id;
        payload := aether_marketplace.read_guild_treasury_alpha('Origin',bound,char_id);
        IF payload IS NULL OR payload->>'guildId'<>guild_id::text OR payload->>'balanceAc'<>'50'
            OR payload->'awards'->0->>'cycle_id'<>event_id::text
            OR payload->'awards'->0->>'operation_id' IS NULL
            OR payload->>'role'<>(ARRAY['member','master','battle-master','assistant'])[position] THEN
            RAISE EXCEPTION 'Guild Treasury read returned incorrect result for role %',position;
        END IF;
    END LOOP;

    IF aether_marketplace.read_guild_treasury_alpha('Legacy',bound,char_id) IS NOT NULL
       OR aether_marketplace.read_guild_treasury_alpha('Origin',gen_random_uuid(),char_id) IS NOT NULL
       OR aether_marketplace.read_guild_treasury_alpha('Origin',bound,gen_random_uuid()) IS NOT NULL THEN
        RAISE EXCEPTION 'Unexpected Guild Treasury disclosure';
    END IF;
    DELETE FROM guild."GuildMember" WHERE "Id"=char_id;
    IF aether_marketplace.read_guild_treasury_alpha('Origin',bound,char_id) IS NOT NULL THEN
        RAISE EXCEPTION 'Former member could read Treasury';
    END IF;
    RAISE NOTICE 'PASS current native guild roles, balance, award ID, Realm and nonce isolation, removed member';
END
$$;
ROLLBACK;
