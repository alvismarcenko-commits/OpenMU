$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot 'Test-V34-MarketplaceSettlementMigration.ps1'
$plan = & $source -Plan
if ($plan.Count -ne 10) { throw 'Expected ten verified migrations.' }

$fixture = Join-Path ([IO.Path]::GetTempPath()) "v34-marketplace-$([guid]::NewGuid())"
$scriptDirectory = Join-Path $fixture 'deploy/aethermu-europe/origin-prestige-staging'
$sqlDirectory = Join-Path $fixture 'src/AetherMarketplaceGameServer'
New-Item -ItemType Directory -Path $scriptDirectory, $sqlDirectory | Out-Null
Copy-Item -LiteralPath $source -Destination $scriptDirectory
foreach ($entry in $plan) {
    Copy-Item -LiteralPath $entry.Path -Destination $sqlDirectory
}
$script = Join-Path $scriptDirectory (Split-Path $source -Leaf)
if ((& $script -Plan).Count -ne 10) { throw 'Fixture does not reproduce the original plan.' }

$file = Join-Path $sqlDirectory 'marketplace-reserve-purchase-v415.sql'
$original = [IO.File]::ReadAllText($file)
[IO.File]::WriteAllText($file, $original.Replace("`r`n", "`n").Replace("`n", "`r`n"))
if ((& $script -Plan).Count -ne 10) { throw 'Plan depends on checkout line endings.' }

Add-Content -LiteralPath $file -Value '-- tampered'
try {
    & $script -Plan | Out-Null
    throw 'Modified migration passed unexpectedly.'
} catch {
    if ($_.Exception.Message -notlike 'Unexpected SHA-256*') { throw }
}
[IO.File]::WriteAllText($file, $original)
try {
    & $script -ContainerId ('0' * 64) | Out-Null
    throw 'Incorrect container identity passed unexpectedly.'
} catch {
    if ($_.Exception.Message -notlike 'The verified dedicated*') { throw }
}
'Marketplace migration plan, checkout line endings, hash and container identity checks passed.'
