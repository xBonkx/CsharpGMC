[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$Version)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid release version' }
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
Set-Location $root
New-Item -ItemType Directory -Force -Path (Join-Path $root 'outputs') | Out-Null

# No inherited office connections are permitted in release acceptance.
foreach ($key in @('GMC_SMETA_SQL_CONNECTION','GMC_CONTRACT_EXPORT_SQL_PILOT',
    'GMC_PILOT_E2E_ADMIN','GMC_PILOT_E2E_EXPECTED_SERVER','GMC_PILOT_E2E_ALLOW_EXTERNAL',
    'GMC_F61_ADMIN','GMC_F61_CONNECTION','GMC_EXPORT_SAMPLE_DIR',
    'GMC_PROCUREMENT_EXPORT_SAMPLE_DIR')) {
    [Environment]::SetEnvironmentVariable($key,$null,'Process')
}
function Run-Dotnet([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments -join ' ') failed: $LASTEXITCODE" }
}
# Independent checks must all report their result in the same CI run.
# Any failure still blocks publication; never turn a failed check into PASS.
$failures = [System.Collections.Generic.List[string]]::new()
function Invoke-Gate([string]$Name,[scriptblock]$Action) {
    Write-Host "BEGIN $Name"
    try {
        & $Action
        Write-Host "PASS $Name"
    } catch {
        $failures.Add("$Name : $($_.Exception.Message)")
        Write-Host "FAIL $Name : $_"
    }
}
Invoke-Gate 'Offline WPF' {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/local-qa/Invoke-IsolatedWpf.ps1 -Mode '--offline-check' -Log 'release-offline-wpf.log' -TimeoutSeconds 240
    if ($LASTEXITCODE -ne 0) { throw 'Offline WPF acceptance failed' }
}
Invoke-Gate 'KS and VOR exports' {
    Run-Dotnet @('run','--project','tests/GmcSmeta.Export.Checks/GmcSmeta.Export.Checks.csproj','-c','Release','--no-build')
}
Invoke-Gate 'Procurement exports' {
    Run-Dotnet @('run','--project','tests/GmcSmeta.Procurement.Checks/GmcSmeta.Procurement.Checks.csproj','-c','Release')
}
Invoke-Gate 'Contract exports' {
    Run-Dotnet @('run','--project','tests/GmcSmeta.ContractExport.Checks/GmcSmeta.ContractExport.Checks.csproj','-c','Release')
}
Invoke-Gate 'Isolated SQL acceptance' {
$pilotProject = 'tests/GmcSmeta.Pilot.E2E/GmcSmeta.Pilot.E2E.csproj'
Run-Dotnet @('build',$pilotProject,'-c','Release','--nologo')

$localDbCandidates = @(
    # PATH may resolve an old SQL Server 2012/2014 LocalDB, which lacks
    # DROP TRIGGER IF EXISTS and FOR JSON ... INCLUDE_NULL_VALUES. Release
    # acceptance must use the newest installed LocalDB engine instead.
    @(Get-ChildItem "$env:ProgramFiles\Microsoft SQL Server\*\Tools\Binn\SqlLocalDB.exe" -ErrorAction SilentlyContinue |
        ForEach-Object FullName)
    (Get-Command SqlLocalDB.exe -ErrorAction SilentlyContinue).Source
) | Where-Object { $_ } | Sort-Object {
    $folder = Split-Path (Split-Path (Split-Path $_ -Parent) -Parent) -Leaf
    if ($folder -match '^\d+$') { [int]$folder } else { 0 }
} -Descending
$localDb = $localDbCandidates | Select-Object -First 1
if (!$localDb) { throw 'SQL Server LocalDB is not installed; refusing untested release' }
$instance = 'GmcRelease' + ($Version -replace '\.','') + '_' + [guid]::NewGuid().ToString('N').Substring(0,8)
$created = $false
try {
    & $localDb create $instance
    if ($LASTEXITCODE -ne 0) { throw 'Unable to create isolated LocalDB' }
    $created = $true
    & $localDb start $instance
    if ($LASTEXITCODE -ne 0) { throw 'Unable to start isolated LocalDB' }
    $admin = "Data Source=(localdb)\$instance;Initial Catalog=master;Integrated Security=True;Encrypt=False;Connect Timeout=15"
    $env:GMC_PILOT_E2E_ADMIN = $admin
    $env:GMC_F61_ADMIN = $admin
    $beforeSqlFailures = $failures.Count
    Invoke-Gate 'General SQL Pilot' {
        Run-Dotnet @('run','--project',$pilotProject,'-c','Release','--no-build')
    }
    Invoke-Gate 'BUG-F61 SQL and two WPF clients' {
        Run-Dotnet @('run','--project',$pilotProject,'-c','Release','--no-build','--','--concurrent-cell-check','--wpf')
    }
    if ($failures.Count -ne $beforeSqlFailures) { throw 'One or more SQL checks failed' }
} finally {
    $env:GMC_PILOT_E2E_ADMIN = $null
    $env:GMC_F61_ADMIN = $null
    if ($created) {
        & $localDb stop $instance
        if ($LASTEXITCODE -ne 0) { throw 'Unable to stop owned LocalDB' }
        & $localDb delete $instance
        if ($LASTEXITCODE -ne 0) { throw 'Unable to delete owned LocalDB' }
    }
}
}
Invoke-Gate 'Materials grip, multi-row move and Undo' {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/local-qa/Invoke-F61Timing.ps1 -MaterialsDrag
    if ($LASTEXITCODE -ne 0) { throw 'Materials drag acceptance failed' }
}
if ($failures.Count -gt 0) {
    throw ("Release acceptance failed (" + $failures.Count + "): " + ($failures -join "; "))
}
# Successful gates may follow a failed native process; report the aggregate
# outcome rather than a stale LASTEXITCODE from an earlier tool.
$global:LASTEXITCODE = 0
Write-Host 'PASS release SQL Pilot, BUG-F61 two-client WPF and export acceptance'
