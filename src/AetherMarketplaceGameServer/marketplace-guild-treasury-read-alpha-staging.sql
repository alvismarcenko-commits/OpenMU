-- V1.4 isolated Alpha. Caller supplies an authenticated native character ID.
-- No PUBLIC grants and no spending or transfer operation.
BEGIN;
CREATE FUNCTION aether_marketplace.read_guild_treasury_alpha(
    p_realm text, p_nonce uuid, p_character uuid)
RETURNS jsonb
LANGUAGE sql STABLE SECURITY INVOKER SET search_path = pg_catalog
AS $$
    SELECT jsonb_build_object(
        'realm',binding.realm,
        'guildId',g."Id",
        'guildName',g."Name",
        'role',CASE member."Status"
            WHEN 1 THEN 'member' WHEN 2 THEN 'master'
            WHEN 3 THEN 'battle-master' WHEN 4 THEN 'assistant' END,
        'balanceAc',COALESCE(wallet.balance,0),
        'frozen',wallet.frozen_at IS NOT NULL,
        'awards',COALESCE(history.awards,'[]'::jsonb))
    FROM aether_marketplace.siege_alpha_binding binding
    JOIN guild."GuildMember" member ON member."Id"=p_character AND member."Status" IN (1,2,3,4)
    JOIN guild."Guild" g ON g."Id"=member."GuildId"
    LEFT JOIN aether_marketplace.guild_ac_treasury wallet
        ON wallet.realm=binding.realm AND wallet.guild_id=g."Id"
    LEFT JOIN LATERAL (
        SELECT jsonb_agg(to_jsonb(row) ORDER BY row.recorded_at DESC,row.operation_id DESC) awards
        FROM (
            SELECT l.operation_id,l.cycle_id,l.amount,l.recorded_at
            FROM aether_marketplace.guild_ac_ledger l
            WHERE l.realm=binding.realm AND l.guild_id=g."Id"
            ORDER BY l.recorded_at DESC,l.operation_id DESC
            LIMIT 50
        ) row
    ) history ON true
    WHERE binding.realm=p_realm AND binding.nonce=p_nonce
$$;

REVOKE ALL ON FUNCTION aether_marketplace.read_guild_treasury_alpha(text,uuid,uuid) FROM PUBLIC;
COMMIT;
