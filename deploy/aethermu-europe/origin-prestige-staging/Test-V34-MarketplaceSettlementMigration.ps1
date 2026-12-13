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
$expectedHashes = @{
    'marketplace-reserve-purchase-v415.sql' = 'B2D5359235A92D7C339CC9F4509E06C7DE85464DC48057E202D63803EE277E89'
    'marketplace-identity-hardening-fix3.sql' = '890954AC18FCCD769F7A0FFCE0B62D899DDD9E1CDB0E7A6D116471BE63B8243E'
    'marketplace-settlement-ledger-fix3.sql' = '3BD631E5EEDFB2C4D21175FDBE7F008750DE7C3BDA134DE324B14B59952B6EDA'
    'marketplace-settlement-integration-fix3.sql' = '10A99E66E3F9B7F0525B61CB45622891EB5B3CE1911179E564735D4E33F3C8E2'
    'marketplace-ac-wallet-fix3.sql' = '0135FD471D20C15F30D56431547C3B51BDE084EC8D14558B7BAF23D091FCC463'
    'marketplace-ac-atomic-settlement-v3-staging.sql' = '417EAE9A81BB2776C56FAD01449446D5F51EBECD473488A18E2DFBE8E32B36BF'
    'marketplace-payment-proof-v1-staging.sql' = '40BDE4C613A93663F7479AD5BA77E3EE488078171A0A3D0B95398333230A3FA7'
    'marketplace-ac-lifecycle-v51028-staging.sql' = 'B10DF35EB321D2CF36E3C6AA2CB964310C1958C6A3441828D32DF70C3E5D2CF1'
    'marketplace-native-delivery-permissions-v29-staging.sql' = '64567756D63BE70359F1BC27F7EFC1F8ECD0D48ECB2E0F326D629F551BC7C729'
    'marketplace-zen-native-v51030-staging.sql' = '3CE23FACDB18D531B16377F4603FBA144DD6F0D56CA80F3B907480FE62F8A5ED'
}
$statements = foreach ($file in $files) {
    $script = [IO.File]::ReadAllText($file.FullName).Replace("`r`n", "`n")
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $hash = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($script))).Replace('-', '')
    } finally {
        $sha.Dispose()
    }
    if ($expectedHashes[$file.Name] -ne $hash) {
        throw "Unexpected SHA-256 for $($file.Name)."
    }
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
if (!$ContainerId -or (docker inspect $container --format '{{.Id}} {{.State.Running}} {{json .HostConfig.PortBindings}}') -notin @("$ContainerId true {}", "$ContainerId true null")) {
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
    IF EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND backend_type = 'client backend' AND pid <> pg_backend_pid()) THEN
        RAISE EXCEPTION 'Other clients are connected to the dedicated clone';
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
