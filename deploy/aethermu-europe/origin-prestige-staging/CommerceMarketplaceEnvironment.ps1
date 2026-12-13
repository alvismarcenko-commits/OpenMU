function New-CommerceMarketplaceEnvironment {
    param(
        [Parameter(Mandatory)][string]$ConnectionString,
        [Parameter(Mandatory)][string]$Database,
        [Parameter(Mandatory)][int[]]$ServerIds,
        [Parameter(Mandatory)][string]$Token
    )

    $connection = [System.Data.Common.DbConnectionStringBuilder]::new()
    $connection.set_ConnectionString($ConnectionString)
    $hostName = if ($connection.ContainsKey('Host')) { $connection['Host'] } else { $connection['Server'] }
    $port = [int]$connection['Port']
    if (($connection.ContainsKey('Host') -and $connection.ContainsKey('Server')) -or $hostName -ne '127.0.0.1' -or $connection['Database'] -cne $Database -or
        $Database -cne 'unified_shop_lab_v34_marketplace_acceptance' -or
        $port -lt 1024 -or $port -gt 65535) {
        throw 'Marketplace requires the verified, loopback-only Commerce acceptance database.'
    }
    if ($Token.Length -lt 32 -or $ServerIds.Count -eq 0 -or
        @($ServerIds | Where-Object { $_ -lt 0 -or $_ -gt 255 }).Count -or
        @($ServerIds | Sort-Object -Unique).Count -ne $ServerIds.Count) {
        throw 'Marketplace requires a private token and unique byte-sized server IDs.'
    }
    $realms = @{}
    foreach ($serverId in $ServerIds) { $realms[[string]$serverId] = 'origin' }
    $connection.set_Item('Options', '-c role=aether_v30_settlement_runtime')
    return @{
        AETHER_NATIVE_MARKETPLACE_ENABLED = 'true'
        AETHER_NATIVE_MARKETPLACE_TOKEN = $Token
        AETHER_NATIVE_MARKETPLACE_ROUTING = (@{
            Realms = $realms
            ConnectionVariables = @{ origin = 'AETHER_COMMERCE_MARKETPLACE_DSN' }
        } | ConvertTo-Json -Compress)
        AETHER_COMMERCE_MARKETPLACE_DSN = $connection.get_ConnectionString()
    }
}
