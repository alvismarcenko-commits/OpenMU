#Requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$SiegeSourceRoot,
    [Parameter(Mandatory)][guid]$PurchaseId
)

$ErrorActionPreference = 'Stop'
$container = 'aether-v34-marketplace-integration'
$db = 'unified_shop_lab_v34_marketplace_acceptance'
$wallet = '00000000-0000-0000-0000-000000000001'
$containerId = docker inspect $container --format '{{.Id}}'
if ($LASTEXITCODE -or $containerId -cne '39144e12a36612e4e882a8029a7eb3efc16e3fc6555598eeb9a798a8559ccfe1') {
    throw 'Unexpected Commerce acceptance container.'
}

$root = Join-Path $SiegeSourceRoot 'src/AetherMarketplaceGameServer'
function Read-Migration([string]$Name) {
    $body = Get-Content -LiteralPath (Join-Path $root "marketplace-siege-$Name-staging.sql") -Raw
    foreach ($marker in 'BEGIN', 'COMMIT') {
        if ([regex]::Matches($body, "(?m)^${marker};\r?$").Count -ne 1) {
            throw "Unexpected transaction markers in $Name."
        }
    }
    $body -replace '(?m)^(BEGIN|COMMIT);\r?$', ''
}

function Replace-Expected([string]$Source, [string]$Old, [string]$New, [int]$Count = 1) {
    if ([regex]::Matches($Source, [regex]::Escape($Old)).Count -ne $Count) {
        throw "Unexpected payout source near $Old."
    }
    $Source.Replace($Old, $New)
}

$payout = (Read-Migration 'payout') -replace '\r\n', "`n"
$history = Read-Migration 'history'
$alpha = Read-Migration 'alpha-c'

# Siege retains Origin as its native identity. Its test-only Castle balance
# operations target the existing Commerce origin wallet and one nominated credit.
$pool = @'
SELECT balance INTO STRICT wallet_balance FROM aether_marketplace.ac_wallet
    WHERE realm = p_realm AND account_id = treasury FOR UPDATE;
    SELECT l.amount INTO STRICT available
    FROM pg_temp.shared_treasury_fixture f
    JOIN aether_marketplace.castle_treasury_ledger l ON l.purchase_id = f.purchase_id
    JOIN aether_marketplace.purchase_reservation p ON p.purchase_id = l.purchase_id
    WHERE f.cycle_id = p_cycle AND p_realm = 'Origin' AND l.realm = 'origin'
      AND l.amount = 5 AND p.realm = l.realm AND p.status = 'COMPLETED'
      AND p.currency = 'AetherCoins' AND p.price = 100;
    IF wallet_balance < available THEN
        RAISE EXCEPTION 'Insufficient balance for the nominated Marketplace credit';
    END IF;
'@
$payout = Replace-Expected $payout '    available bigint;' "    available bigint;`n    wallet_balance bigint;"
$payout = Replace-Expected $payout "SELECT balance INTO STRICT available FROM aether_marketplace.ac_wallet`n    WHERE realm = p_realm AND account_id = treasury FOR UPDATE;" $pool
$payout = Replace-Expected $payout 'WHERE realm = p_realm AND account_id = treasury' "WHERE realm = 'origin' AND account_id = treasury" 2
$payout = Replace-Expected $payout 'SET balance = available - paid, updated_at = now()' 'SET balance = wallet_balance - paid, updated_at = now()'
$payout = Replace-Expected $payout 'VALUES (gen_random_uuid(), p_realm, treasury, -paid, available, available - paid,' "VALUES (gen_random_uuid(), 'origin', treasury, -paid, wallet_balance, wallet_balance - paid,"

$guard = @'
BEGIN;
DO $guard$
BEGIN
    IF current_database() <> 'unified_shop_lab_v34_marketplace_acceptance'
       OR (SELECT count(*) FROM shop_admin.lab_identity WHERE realm = 'origin') <> 1
       OR to_regclass('aether_marketplace.siege_payout_cycle') IS NOT NULL THEN
        RAISE EXCEPTION 'Unexpected shared Treasury fixture';
    END IF;
END
$guard$;
CREATE TEMP TABLE shared_treasury_fixture (purchase_id uuid PRIMARY KEY, cycle_id uuid UNIQUE NOT NULL);
'@
$cycle = [guid]::NewGuid()
$guild = [guid]::NewGuid()
$nonce = [guid]::NewGuid()
$check = @"
INSERT INTO shared_treasury_fixture VALUES ('$PurchaseId', '$cycle');
INSERT INTO aether_marketplace.siege_alpha_binding VALUES ('Origin', '$nonce', 'isolated-alpha-c');
INSERT INTO aether_marketplace.ac_wallet(realm,account_id,balance)
VALUES ('Legacy', '$wallet', 11) ON CONFLICT DO NOTHING;
CREATE TEMP TABLE shared_treasury_before AS
SELECT realm,balance FROM aether_marketplace.ac_wallet WHERE account_id='$wallet';
SELECT 'start',realm,balance FROM shared_treasury_before ORDER BY realm;
SELECT 'purchase-cycle','$PurchaseId','$cycle';
SELECT 'first-rollover',aether_marketplace.settle_siege_alpha_c('Origin','$nonce','$cycle','$guild',false);
SELECT 'replay-rollover',aether_marketplace.settle_siege_alpha_c('Origin','$nonce','$cycle','$guild',false);
SELECT 'finish',realm,balance FROM aether_marketplace.ac_wallet WHERE account_id='$wallet' ORDER BY realm;
SELECT 'guild-credit',count(*),sum(amount) FROM aether_marketplace.guild_ac_ledger
WHERE realm='Origin' AND cycle_id='$cycle' AND guild_id='$guild';
SELECT 'treasury-debit',count(*),sum(amount) FROM aether_marketplace.ac_wallet_ledger
WHERE realm='origin' AND reference='siege:Origin:$($cycle):treasury';
DO `$assert`$
BEGIN
    BEGIN
        PERFORM aether_marketplace.settle_siege_alpha_c('Legacy','$nonce','$cycle','$guild',false);
        RAISE EXCEPTION 'Origin credentials unexpectedly authorized a Legacy payout';
    EXCEPTION WHEN insufficient_privilege THEN
        RAISE NOTICE 'Legacy payout rejected for Origin binding';
    END;
    IF (SELECT count(*) FROM aether_marketplace.guild_ac_ledger
        WHERE realm='Origin' AND cycle_id='$cycle' AND guild_id='$guild' AND amount=2) <> 1
       OR (SELECT count(*) FROM aether_marketplace.ac_wallet_ledger
           WHERE realm='origin' AND reference='siege:Origin:$($cycle):treasury' AND amount=-2) <> 1
       OR (SELECT rollover_ac FROM aether_marketplace.siege_payout_cycle
           WHERE realm='Origin' AND cycle_id='$cycle') IS DISTINCT FROM 3::bigint
       OR EXISTS (
           SELECT 1 FROM shared_treasury_before b
           JOIN aether_marketplace.ac_wallet w ON w.realm=b.realm AND w.account_id='$wallet'
           WHERE w.balance IS DISTINCT FROM b.balance - CASE WHEN b.realm='origin' THEN 2 ELSE 0 END
       )
       OR EXISTS (SELECT 1 FROM aether_marketplace.guild_ac_ledger WHERE realm <> 'Origin') THEN
        RAISE EXCEPTION 'Shared Treasury replay or Realm isolation assertion failed';
    END IF;
END
`$assert`$;
ROLLBACK;
SELECT 'rollback-schema-absent',to_regclass('aether_marketplace.siege_payout_cycle') IS NULL;
"@
($guard, $payout, $history, $alpha, $check -join "`n") |
    docker exec -i $container psql -X -w -U postgres -d $db -Atqv ON_ERROR_STOP=1
if ($LASTEXITCODE) { throw 'Shared Treasury rollback proof failed.' }
