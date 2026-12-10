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
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/local-qa/Invoke-IsolatedWpf.ps1 -Mode '--offline-check' -Log 'release-offline-wpf.log' -TimeoutSeconds 240
if ($LASTEXITCODE -ne 0) { throw 'Offline WPF acceptance failed' }
Run-Dotnet @('run','--project','tests/GmcSmeta.Export.Checks/GmcSmeta.Export.Checks.csproj','-c','Release','--no-build')
Run-Dotnet @('run','--project','tests/GmcSmeta.Procurement.Checks/GmcSmeta.Procurement.Checks.csproj','-c','Release')
Run-Dotnet @('run','--project','tests/GmcSmeta.ContractExport.Checks/GmcSmeta.ContractExport.Checks.csproj','-c','Release')
$pilotProject = 'tests/GmcSmeta.Pilot.E2E/GmcSmeta.Pilot.E2E.csproj'
Run-Dotnet @('build',$pilotProject,'-c','Release','--nologo')

$localDbCommand = Get-Command SqlLocalDB.exe -ErrorAction SilentlyContinue
$localDb = if ($localDbCommand) { $localDbCommand.Source } else {
    $candidate = Get-ChildItem "$env:ProgramFiles\Microsoft SQL Server\*\Tools\Binn\SqlLocalDB.exe" -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1
    if ($candidate) { $candidate.FullName }
}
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
    Run-Dotnet @('run','--project',$pilotProject,'-c','Release','--no-build')
    Run-Dotnet @('run','--project',$pilotProject,'-c','Release','--no-build','--','--concurrent-cell-check','--wpf')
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
Write-Host 'PASS release SQL Pilot, BUG-F61 two-client WPF and export acceptance'
