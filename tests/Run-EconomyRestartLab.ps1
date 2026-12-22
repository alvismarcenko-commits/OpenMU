param(
    [Parameter(Mandatory)][string]$PostgreSqlBin,
    [Parameter(Mandatory)][string]$LabRoot,
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
$bin = (Resolve-Path -LiteralPath $PostgreSqlBin).Path
$root = (Resolve-Path -LiteralPath $LabRoot).Path
if ([IO.Path]::GetPathRoot($root) -ine 'G:\') { throw 'The SEC-01 lab root must be on G:.' }
for ($parent = Get-Item -LiteralPath $root; $null -ne $parent; $parent = $parent.Parent) {
    if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'The lab root must not be redirected.' }
}
$postgres = Join-Path $bin 'postgres.exe'
$control = Join-Path $bin 'pg_ctl.exe'
$init = Join-Path $bin 'initdb.exe'
$psql = Join-Path $bin 'psql.exe'
foreach ($file in $postgres, $control, $init, $psql) { [void](Get-Item -LiteralPath $file) }
if ((& $postgres --version) -cne 'postgres (PostgreSQL) 17.12') { throw 'Expected the verified portable PostgreSQL 17.12 binaries.' }

$project = Join-Path $PSScriptRoot 'MUnique.OpenMU.Tests/MUnique.OpenMU.Tests.csproj'
if (!$NoBuild) {
    & dotnet build $project --no-restore -c Release -p:ci=true
    if ($LASTEXITCODE) { throw 'SEC-01 test build failed.' }
}

$token = [Guid]::NewGuid().ToString('N')
$directory = (New-Item -ItemType Directory -Path (Join-Path $root "sec01-economy-$token")).FullName
$data = Join-Path $directory 'data'
$passwordFile = Join-Path $directory 'init-password'
$password = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)).ToLowerInvariant()
$database = "aether_sec01_$token"
$role = 'sec01_' + $token.Substring(0, 12)
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
try {
    $listener.Start()
    $port = $listener.LocalEndpoint.Port
} finally {
    $listener.Stop()
}
if ($port -lt 49152) { throw 'Expected a dynamic port in the private range.' }

function Invoke-Tool {
    param([string]$Executable, [string[]]$Arguments, [string]$Secret)
    $start = [Diagnostics.ProcessStartInfo]::new($Executable)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    foreach ($key in @($start.Environment.Keys) | Where-Object { $_ -like 'PG*' }) { [void]$start.Environment.Remove($key) }
    if ($Secret) { $start.Environment['PGPASSWORD'] = $Secret }
    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(90000)) { throw "$([IO.Path]::GetFileName($Executable)) timed out." }
        $output = $stdout.GetAwaiter().GetResult().Trim()
        $errors = $stderr.GetAwaiter().GetResult().Trim()
        if ($process.ExitCode) { throw "$([IO.Path]::GetFileName($Executable)) exited $($process.ExitCode). $errors $output" }
        return $output
    } finally {
        $process.Dispose()
    }
}

function Invoke-Sql {
    param([string]$Database, [string]$Query)
    Invoke-Tool $psql @('-X', '-w', '-v', 'ON_ERROR_STOP=1', '-At', '-h', '127.0.0.1', '-p', "$port", '-U', $role, '-d', $Database, '-c', $Query) $password
}

function Invoke-Control {
    param([string]$Action, [string[]]$Options)
    $stdout = Join-Path $directory "pg-ctl-$Action.out"
    $stderr = Join-Path $directory "pg-ctl-$Action.err"
    # PostgreSQL may inherit pg_ctl's output handles. Disk files allow pg_ctl to finish without waiting for pipe EOF.
    $arguments = @($Action, '-D', ('"' + $data + '"'), '-w', '-t', '60') + $Options
    $process = Start-Process -FilePath $control -ArgumentList $arguments -WindowStyle Hidden -PassThru `
        -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    try {
        if (!$process.WaitForExit(70000)) { throw "pg_ctl $Action timed out." }
        Get-Content -LiteralPath $stdout,$stderr
        if ($process.ExitCode) { throw "pg_ctl $Action exited $($process.ExitCode)." }
    } finally {
        $process.Dispose()
    }
}

function Assert-ProcessIdentity {
    $serverId = [int](Get-Content -LiteralPath (Join-Path $data 'postmaster.pid') -TotalCount 1)
    $server = Get-CimInstance Win32_Process -Filter "ProcessId=$serverId"
    $ports = @(Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue)
    if (!$server -or $server.ExecutablePath -ine $postgres -or !($server.CommandLine.Replace('/', '\').Contains($data, [StringComparison]::OrdinalIgnoreCase)) `
        -or $ports.Count -ne 1 -or $ports[0].OwningProcess -ne $serverId -or $ports[0].LocalAddress -ne '127.0.0.1') {
        throw 'Refusing a process without matching executable, directory and loopback binding.'
    }
    "Process guard PASS: PID $serverId on 127.0.0.1:$port"
}

function Assert-Stopped {
    if ((Test-Path -LiteralPath $pidFile) -or (Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue)) {
        throw 'Expected no postmaster PID file or listener on the disposable port.'
    }
}

function Assert-SqlIdentity {
    param([string]$Database, [string]$Marker)
    Assert-ProcessIdentity
    $identity = (Invoke-Sql $Database "SELECT current_database(), current_user, host(inet_server_addr()), inet_server_port(), current_setting('data_directory'), coalesce(shobj_description(oid, 'pg_database'), '') FROM pg_database WHERE datname=current_database();").Split('|')
    if ($identity.Count -ne 6 -or $identity[0] -cne $Database -or $identity[1] -cne $role -or $identity[2] -ne '127.0.0.1' `
        -or $identity[3] -ne "$port" -or ([IO.Path]::GetFullPath($identity[4])) -ine $data -or $identity[5] -cne $Marker) {
        throw 'SQL guard refused the server-reported identity.'
    }
    "SQL guard PASS: $Database, loopback and generated data directory"
}

function Invoke-LabPhase {
    param([string]$Phase)
    $settings = @{
        AETHER_SEC01_ECONOMY_TOKEN = $token
        AETHER_SEC01_ECONOMY_PORT = "$port"
        AETHER_SEC01_ECONOMY_DIR = $directory
        AETHER_SEC01_ECONOMY_PASSWORD = $password
        AETHER_SEC01_ECONOMY_PHASE = $Phase
    }
    $previous = @{}
    try {
        foreach ($key in $settings.Keys) {
            $previous[$key] = [Environment]::GetEnvironmentVariable($key)
            [Environment]::SetEnvironmentVariable($key, $settings[$key])
        }
        & dotnet test $project --no-build --no-restore -c Release -p:ci=true --filter 'FullyQualifiedName~EconomyPostgreSqlRestartTests' `
            --logger "trx;LogFileName=$Phase.trx" --logger 'console;verbosity=detailed' --results-directory $directory
        if ($LASTEXITCODE) { throw "SEC-01 $Phase phase failed." }
        [xml]$result = Get-Content -Raw -LiteralPath (Join-Path $directory "$Phase.trx")
        if ($result.TestRun.ResultSummary.Counters.passed -ne '1' -or $result.TestRun.ResultSummary.Counters.total -ne '1') {
            throw "SEC-01 $Phase phase did not execute exactly one passing test."
        }
    } finally {
        foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key]) }
    }
}

$pidFile = Join-Path $data 'postmaster.pid'
$serverLog = Join-Path $directory 'postgres.log'
$serverOptions = @('-l', ('"' + $serverLog + '"'), '-o', ('"-h 127.0.0.1 -p ' + $port + '"'))
try {
    "SEC-01 lab: $directory"
    $secretFile = New-Item -ItemType File -Path $passwordFile
    $acl = Get-Acl -LiteralPath $secretFile.FullName
    $acl.SetAccessRuleProtection($true, $false)
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $acl.SetAccessRule([Security.AccessControl.FileSystemAccessRule]::new($identity, 'FullControl', 'Allow'))
    Set-Acl -LiteralPath $secretFile.FullName -AclObject $acl
    [IO.File]::WriteAllText($passwordFile, "$password`n")
    Invoke-Tool $init @('-D', $data, '-U', $role, '--auth=scram-sha-256', "--pwfile=$passwordFile", '--encoding=UTF8', '--locale=C')
    Remove-Item -LiteralPath $passwordFile
    Assert-Stopped
    Invoke-Control 'start' $serverOptions
    Assert-SqlIdentity 'postgres' 'default administrative connection database'
    Invoke-Sql postgres "CREATE DATABASE $database TEMPLATE template0;"
    Invoke-Sql postgres "COMMENT ON DATABASE $database IS 'aether-sec01-disposable:$token';"
    Assert-SqlIdentity $database "aether-sec01-disposable:$token"
    Invoke-LabPhase 'write'
    Assert-ProcessIdentity
    Invoke-Control 'stop' @('-m', 'fast')
    Assert-Stopped
    Invoke-Control 'start' $serverOptions
    Assert-SqlIdentity $database "aether-sec01-disposable:$token"
    Invoke-LabPhase 'verify'
} finally {
    if (Test-Path -LiteralPath $passwordFile) { Remove-Item -LiteralPath $passwordFile }
    if (Test-Path -LiteralPath $pidFile) {
        Assert-ProcessIdentity
        Invoke-Control 'stop' @('-m', 'fast')
        Assert-Stopped
        'Isolated PostgreSQL instance stopped and loopback listener released.'
    }
}
