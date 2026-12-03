-- Synthetic Alpha C regression. No GameServer outcome is injected by this file.
BEGIN;
DO $$
DECLARE
    nonce uuid := gen_random_uuid();
    cycle uuid := gen_random_uuid();
    guild uuid := gen_random_uuid();
    treasury constant uuid := '00000000-0000-0000-0000-000000000001';
BEGIN
    INSERT INTO aether_marketplace.ac_wallet(realm,account_id,balance)
    VALUES ('Origin',treasury,101),('Legacy',treasury,100);

    BEGIN
        PERFORM aether_marketplace.settle_siege_alpha_c('Origin',nonce,cycle,guild,false);
        RAISE EXCEPTION 'Unarmed Alpha policy accepted';
    EXCEPTION WHEN insufficient_privilege THEN NULL;
    END;
    INSERT INTO aether_marketplace.siege_alpha_binding VALUES ('Origin',nonce,'isolated-alpha-c');
    BEGIN
        PERFORM aether_marketplace.settle_siege_alpha_c('Legacy',nonce,cycle,guild,false);
        RAISE EXCEPTION 'Wrong Realm accepted';
    EXCEPTION WHEN insufficient_privilege THEN NULL;
    END;
    IF aether_marketplace.settle_siege_alpha_c('Origin',nonce,cycle,guild,false) <> 51
        OR aether_marketplace.settle_siege_alpha_c('Origin',nonce,cycle,guild,false) <> 51 THEN
        RAISE EXCEPTION 'Winner or replay balance differs';
    END IF;
    BEGIN
        PERFORM aether_marketplace.settle_siege_alpha_c('Origin',nonce,cycle,gen_random_uuid(),false);
        RAISE EXCEPTION 'Conflicting replay accepted';
    EXCEPTION WHEN invalid_parameter_value THEN NULL;
    END;
    IF aether_marketplace.settle_siege_alpha_c('Origin',nonce,gen_random_uuid(),NULL,false) <> 51
        OR aether_marketplace.settle_siege_alpha_c('Origin',nonce,gen_random_uuid(),NULL,true) IS NOT NULL
        OR (SELECT balance FROM aether_marketplace.ac_wallet WHERE realm='Origin' AND account_id=treasury) <> 51
        OR (SELECT balance FROM aether_marketplace.ac_wallet WHERE realm='Legacy' AND account_id=treasury) <> 100
        OR (SELECT balance FROM aether_marketplace.guild_ac_treasury WHERE realm='Origin' AND guild_id=guild) <> 50
        OR (SELECT count(*) FROM aether_marketplace.guild_ac_ledger) <> 1
        OR EXISTS(SELECT FROM aether_marketplace.siege_payout_recipient WHERE place<>1) THEN
        RAISE EXCEPTION 'Cancellation, empty result or Realm conservation failed';
    END IF;
    RAISE NOTICE 'PASS Alpha C disabled by default, binding, winner-only, odd rollover, no winner, cancellation and replay';
END
$$;
ROLLBACK;
