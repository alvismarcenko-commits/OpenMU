param(
    [switch]$Plan,
    [ValidatePattern('^[0-9a-f]{64}$')][string]$ContainerId,
    [switch]$CommitToClone
)

$ErrorActionPreference = 'Stop'
$directory = Join-Path $PSScriptRoot '../../../src/AetherMarketplaceGameServer'
$migrations = @(
    'marketplace-reserve-purchase-v415.sql',
    'marketplace-identity-hardening-fix3.sql',
    'marketplace-settlement-ledger-fix3.sql',
    'marketplace-settlement-integration-fix3.sql',
    'marketplace-ac-wallet-fix3.sql',
    'marketplace-ac-atomic-settlement-v3-staging.sql',
    'marketplace-payment-proof-v1-staging.sql',
    'marketplace-ac-lifecycle-v51028-staging.sql',
    'marketplace-native-delivery-permissions-v29-staging.sql',
    'marketplace-zen-native-v51030-staging.sql'
)
$files = foreach ($migration in $migrations) {
    Get-Item -LiteralPath (Join-Path $directory $migration)
}
$statements = foreach ($file in $files) {
    $script = Get-Content -LiteralPath $file.FullName -Raw
    if ($script -match '(?im)^\s*(?:BEGIN|COMMIT|ROLLBACK);\s*$|^\s*\\') {
        throw "Unexpected transaction or client directive in $($file.Name)."
    }
    $script
}
if ($Plan) {
    $files | Get-FileHash
    return
}

$container = 'aether-v34-marketplace-integration'
$db = 'unified_shop_lab_v34_marketplace_acceptance'
if (!$ContainerId -or (docker inspect $container --format '{{.Id}} {{.State.Running}}') -ne "$ContainerId true") {
    throw 'The verified dedicated Marketplace container is required.'
}
$guard = @'
BEGIN;
DO $guard$
BEGIN
    IF current_database() <> 'unified_shop_lab_v34_marketplace_acceptance'
       OR NOT EXISTS (SELECT 1 FROM shop_admin.lab_identity WHERE realm = 'origin')
       OR NOT EXISTS (SELECT 1 FROM shop_admin.commerce_marketplace_install WHERE release = 'v415-v29') THEN
        RAISE EXCEPTION 'Verified v29 Commerce restore clone required';
    END IF;
END
$guard$;
SELECT pg_advisory_xact_lock(hashtext('v34-commerce-marketplace-install'));
SELECT EXISTS(SELECT 1 FROM shop_admin.commerce_marketplace_install WHERE release = 'v30-settlement') AS installed \gset
\if :installed
\else
DO $guard$
BEGIN
    IF to_regprocedure('aether_marketplace.reserve_authorized_purchase_v30(uuid,uuid,uuid,uuid,text)') IS NOT NULL
       OR to_regclass('aether_marketplace.settlement_ledger') IS NOT NULL THEN
        RAISE EXCEPTION 'Existing or partial untracked settlement schema';
    END IF;
END
$guard$;
'@
$check = @'
INSERT INTO shop_admin.commerce_marketplace_install(release) VALUES ('v30-settlement');
\endif
DO $verify$
BEGIN
    IF to_regprocedure('aether_marketplace.reserve_authorized_purchase_v30(uuid,uuid,uuid,uuid,text)') IS NULL
       OR to_regprocedure('aether_marketplace.settle_authorized_ac_entry_v30(uuid,text,uuid,uuid)') IS NULL
       OR to_regprocedure('aether_marketplace.cancel_native_listing_v30(uuid,text,uuid,uuid)') IS NULL THEN
        RAISE EXCEPTION 'Marketplace gateway entry points incomplete';
    END IF;
END
$verify$;
'@
$end = if ($CommitToClone) { 'COMMIT;' } else { 'ROLLBACK;' }
(@($guard) + $statements + @($check, $end)) -join "`n" | docker exec -i $container psql -X -U postgres -d $db -v ON_ERROR_STOP=1
if ($LASTEXITCODE) { throw 'Settlement migration verification failed.' }
