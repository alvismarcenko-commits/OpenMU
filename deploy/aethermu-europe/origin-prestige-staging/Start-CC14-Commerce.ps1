#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SourceRoot,
    [Parameter(Mandatory)][string]$BuildRoot,
    [Parameter(Mandatory)][ValidateRange(1,2147483647)][int]$WebsiteAccountId,
    [Parameter(Mandatory)][string]$RuntimeRoot,
    [switch]$SaveAcceptanceToken
)

$ErrorActionPreference = 'Stop'
$database = 'unified_shop_lab_v34_marketplace_acceptance'
$container = 'aether-v34-marketplace-integration'
$relay = 'cc14-commerce-loopback-relay'
$verifiedBuild = Join-Path $BuildRoot 'GameplayV34CommerceServer-9470600'
$server = Join-Path $RuntimeRoot 'cc14-server-9470600'
$startup = 'MUnique.OpenMU.Startup.dll'
$ports = @(64615,64616,64680,64701,64702,64703,64704,64705,64706,64780)

if ((Get-FileHash (Join-Path $verifiedBuild $startup)).Hash -cne '56159D8CC42A5DE27338EF11CF629F33913A481C249AB0963D9E93ADD26D1305') {
    throw 'Unexpected GameServer binary.'
}
$containerId = docker inspect $container --format '{{.Id}}'
if ($LASTEXITCODE -or $containerId -cne '39144e12a36612e4e882a8029a7eb3efc16e3fc6555598eeb9a798a8559ccfe1') {
    throw 'Unexpected PostgreSQL container.'
}
$binding = docker port $relay 5432
if ($LASTEXITCODE -or $binding -cne '127.0.0.1:55434' -or
    !(Get-NetTCPConnection -LocalAddress 127.0.0.1 -LocalPort 55434 -State Listen -ErrorAction SilentlyContinue)) {
    throw 'The verified PostgreSQL loopback relay is unavailable.'
}
if (Get-NetTCPConnection -LocalPort $ports -State Listen -ErrorAction SilentlyContinue) {
    throw 'An isolated Commerce port is already in use.'
}
$identity = docker exec $container psql -w -U postgres -d $database -Atqv ON_ERROR_STOP=1 -c 'SELECT current_database(),realm,nonce FROM shop_admin.lab_identity'
if ($LASTEXITCODE -or @($identity).Count -ne 1 -or $identity -notlike "$database|origin|?*") {
    throw 'Commerce test database identity mismatch.'
}
$nonce = ($identity -split '\|')[2]
$clonePassword = docker exec $container printenv POSTGRES_PASSWORD
if ($LASTEXITCODE -or @($clonePassword).Count -ne 1 -or !$clonePassword) {
    throw 'The verified PostgreSQL clone did not supply its configured password.'
}

$settingsPath = Join-Path $BuildRoot 'GameplayV34CommerceServer/ConnectionSettings.xml'
[xml]$settings = Get-Content -LiteralPath $settingsPath -Raw
$connections = $settings.SelectNodes("//*[local-name()='ConnectionString']")
if ($connections.Count -ne 8) { throw 'Unexpected number of database contexts.' }
foreach ($node in $connections) {
    $connection = [System.Data.Common.DbConnectionStringBuilder]::new()
    $connection.set_ConnectionString($node.InnerText)
    if ($connection['Server'] -cne '127.0.0.1' -or $connection.ContainsKey('Host') -or
        $connection['Database'] -cne 'unified_shop_lab_v34_quote_acceptance') {
        throw 'Unexpected source database binding.'
    }
    $connection.set_Item('Database', $database)
    $connection.set_Item('Port', 55434)
    if ($connection['User ID'] -cne 'postgres') {
        throw 'Unexpected source database login.'
    }
    $connection.set_Item('Password', $clonePassword)
    $node.InnerText = $connection.get_ConnectionString()
}

. (Join-Path $SourceRoot 'deploy/aethermu-europe/origin-prestige-staging/CommerceMarketplaceEnvironment.ps1')
$token = [Convert]::ToHexString([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$runtime = New-CommerceMarketplaceEnvironment -ConnectionString $connections[0].InnerText -Database $database -ServerIds @(0,1,2) -Token $token
$runtime.AETHER_NATIVE_SHOP_DSN = $connections[0].InnerText
$runtime.AETHER_NATIVE_SHOP_NONCE = $nonce
$runtime.AETHER_NATIVE_SHOP_REALM = 'origin'
$runtime.AETHER_NATIVE_RUNTIME_LAB_DATABASE = $database
$runtime.AETHER_LOCAL_STAGING = 'true'
$runtime.AETHER_CONNECT_XOR32_COMPAT = 'true'
$runtime.ASPNETCORE_URLS = 'http://127.0.0.1:64680'

robocopy $verifiedBuild $server /E /XF ConnectionSettings.xml '*.log' /XD logs /R:1 /W:1 /NFL /NDL /NJH /NJS /NP
if ($LASTEXITCODE -ge 8) { throw 'Commerce server staging failed.' }
$settings.Save((Join-Path $server 'ConnectionSettings.xml'))
$binary = Join-Path $server $startup
$process = Start-Process dotnet -ArgumentList "`"$binary`" -autostart" -WorkingDirectory $server -WindowStyle Hidden -Environment $runtime -RedirectStandardOutput (Join-Path $server 'startup.log') -RedirectStandardError (Join-Path $server 'startup-errors.log') -PassThru
try {
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        $process.Refresh()
        if ($process.HasExited) { throw 'GameServer exited during startup. Check the isolated startup logs.' }
        $listeners = @(Get-NetTCPConnection -OwningProcess $process.Id -State Listen -ErrorAction SilentlyContinue)
        if ($listeners | Where-Object LocalAddress -ne '127.0.0.1') { throw 'GameServer opened a non-loopback listener.' }
        if (@($listeners | Where-Object LocalPort -in $ports).Count -eq $ports.Count) { break }
        Start-Sleep -Seconds 1
    }
    if ($attempt -eq 60) { throw 'GameServer listeners did not become ready.' }

    $body = @{websiteAccountId=$WebsiteAccountId; realm='origin'; currency='AetherCoins'} | ConvertTo-Json -Compress
    $response = Invoke-WebRequest 'http://127.0.0.1:64680/internal/marketplace/browse' -Method Post -Headers @{Authorization="Bearer $token"} -ContentType 'application/json' -Body $body -SkipHttpErrorCheck -TimeoutSec 15
    if ($response.StatusCode -ne 200) { throw "Authenticated catalog HTTP $($response.StatusCode): $($response.Content)" }
    if ($SaveAcceptanceToken) {
        ConvertTo-SecureString $token -AsPlainText | ConvertFrom-SecureString |
            Set-Content -LiteralPath (Join-Path $RuntimeRoot 'cc14-gateway-token.dpapi')
    }
    [pscustomobject]@{ ProcessId=$process.Id; CatalogStatus=$response.StatusCode }
} catch {
    Stop-Process -InputObject $process -ErrorAction SilentlyContinue
    throw
}
