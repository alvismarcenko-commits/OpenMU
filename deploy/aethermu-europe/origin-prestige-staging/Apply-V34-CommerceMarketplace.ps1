param([switch]$ValidateOnly)

$ErrorActionPreference = 'Stop'
$container = 'aether-gameplay-v2-20261203'
$database = 'unified_shop_lab_v34_marketplace_acceptance'
$expected = '965e007ac2b3be5b653e4c84f368f9d592e5da8fb6f3ab7c826814ca03ae2818 8a70fb8e42cc34616b1f825e4af116a4faafa5c76b42b0c8395b91c7423acd9b'
if ((docker inspect $container --format '{{.Id}} {{range .Mounts}}{{.Name}}{{end}}') -ne $expected) {
    throw 'Unexpected Commerce PostgreSQL container or volume.'
}

$source = Join-Path $PSScriptRoot '../../../src/AetherMarketplaceGameServer'
$migrations = @(
    'marketplace-transaction-v415.sql',
    'marketplace-account-binding-fix3.sql',
    'marketplace-native-ownership-fix3.sql',
    'marketplace-native-delivery-v51029-staging.sql'
)
$guard = @'
BEGIN;
DO $guard$
BEGIN
    IF current_database() <> 'unified_shop_lab_v34_marketplace_acceptance'
       OR NOT EXISTS (SELECT 1 FROM shop_admin.lab_identity WHERE realm = 'origin')
       OR to_regclass('aether_marketplace.ac_wallet') IS NULL THEN
        RAISE EXCEPTION 'Verified Commerce restore clone required';
    END IF;
END
$guard$;
SELECT pg_advisory_xact_lock(hashtext('v34-commerce-marketplace-install'));
CREATE TABLE IF NOT EXISTS shop_admin.commerce_marketplace_install (
    release text PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT clock_timestamp()
);
SELECT EXISTS(SELECT 1 FROM shop_admin.commerce_marketplace_install WHERE release = 'v415-v29') AS installed \gset
\if :installed
\else
DO $guard$
BEGIN
    IF to_regclass('aether_marketplace.player_listing') IS NOT NULL
       OR to_regclass('aether_marketplace.native_realm_custody') IS NOT NULL THEN
        RAISE EXCEPTION 'Untracked or partial Marketplace schema';
    END IF;
END
$guard$;
'@
$check = @'
INSERT INTO shop_admin.commerce_marketplace_install(release) VALUES ('v415-v29');
\endif
DO $verify$
BEGIN
    IF to_regclass('aether_marketplace.player_listing') IS NULL
       OR to_regclass('aether_marketplace.native_realm_custody') IS NULL
       OR to_regclass('aether_marketplace.native_custody_delivery') IS NULL THEN
        RAISE EXCEPTION 'Marketplace schema incomplete';
    END IF;
END
$verify$;
'@
$statements = foreach ($migration in $migrations) {
    Get-Content -LiteralPath (Join-Path $source $migration) -Raw
}
$end = if ($ValidateOnly) { 'ROLLBACK;' } else { 'COMMIT;' }
(@($guard) + $statements + @($check, $end)) -join "`n" | docker exec -i $container psql -U postgres -d $database -v ON_ERROR_STOP=1
if ($LASTEXITCODE) { throw 'Marketplace migration failed. The transaction was not committed.' }
