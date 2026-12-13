$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CommerceMarketplaceEnvironment.ps1')

$db = 'unified_shop_lab_v34_marketplace_acceptance'
$dsn = "Host=127.0.0.1;Port=55496;Database=$db;Username=fixture"
$token = 'x' * 32
$environment = New-CommerceMarketplaceEnvironment $dsn $db @(0,1,2) $token
$routing = $environment.AETHER_NATIVE_MARKETPLACE_ROUTING | ConvertFrom-Json
if ($environment.AETHER_NATIVE_MARKETPLACE_ENABLED -cne 'true' -or
    $environment.AETHER_NATIVE_MARKETPLACE_TOKEN -cne $token -or
    $routing.Realms.'2' -cne 'origin' -or
    $routing.ConnectionVariables.origin -cne 'AETHER_COMMERCE_MARKETPLACE_DSN' -or
    $environment.AETHER_COMMERCE_MARKETPLACE_DSN -notmatch 'role=aether_v30_settlement_runtime') {
    throw 'Gateway configuration differs from the Commerce test environment.'
}

$reject = @(
    @{ Dsn = $dsn.Replace('127.0.0.1','10.0.0.1'); Ids = @(0); Token = $token },
    @{ Dsn = "$dsn;Server=10.0.0.1"; Ids = @(0); Token = $token },
    @{ Dsn = $dsn.Replace($db,'origin_live'); Ids = @(0); Token = $token },
    @{ Dsn = $dsn.Replace('55496','0'); Ids = @(0); Token = $token },
    @{ Dsn = $dsn; Ids = @(0,0); Token = $token },
    @{ Dsn = $dsn; Ids = @(256); Token = $token },
    @{ Dsn = $dsn; Ids = @(0); Token = 'short' }
)
foreach ($case in $reject) {
    $rejected = $false
    try { New-CommerceMarketplaceEnvironment $case.Dsn $db $case.Ids $case.Token | Out-Null }
    catch { $rejected = $_.Exception.Message -like 'Marketplace requires*' }
    if (!$rejected) { throw 'Unsafe Marketplace settings were not rejected as expected.' }
}
'Marketplace configuration and seven rejection checks passed.'
