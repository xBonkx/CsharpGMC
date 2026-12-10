[CmdletBinding()]
param([switch]$MaterialsDrag)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
Set-Location $root
$localDb = Get-ChildItem "$env:ProgramFiles/Microsoft SQL Server/*/Tools/Binn/SqlLocalDB.exe" |
    Sort-Object { [int]$_.Directory.Parent.Parent.Name } -Descending |
    Select-Object -First 1 -ExpandProperty FullName
if (!$localDb) { throw 'Private LocalDB required; no shared SQL fallback' }
& dotnet build tests/GmcSmeta.Pilot.E2E/GmcSmeta.Pilot.E2E.csproj -c Release --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'Timing harness build failed' }
if ($MaterialsDrag) {
    & dotnet build tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'WPF harness build failed' }
}
$instance = 'GmcF61Bench_' + [guid]::NewGuid().ToString('N').Substring(0,8)
$created = $false
$oldAdmin = $env:GMC_F61_TIMING_ADMIN
$oldSha = $env:GMC_F61_TIMING_SHA
try {
    & $localDb create $instance
    if ($LASTEXITCODE -ne 0) { throw 'Private LocalDB creation failed' }
    $created = $true
    & $localDb start $instance
    if ($LASTEXITCODE -ne 0) { throw 'Private LocalDB start failed' }
    $env:GMC_F61_TIMING_ADMIN = "Data Source=(localdb)\$instance;Initial Catalog=master;Integrated Security=True;Encrypt=False"
    $env:GMC_F61_TIMING_SHA = (& git rev-parse HEAD).Trim()
    $mode = if ($MaterialsDrag) { '--materials-drag-wpf' } else { '--f61-timing' }
    & dotnet tests/GmcSmeta.Pilot.E2E/bin/Release/net10.0/GmcSmeta.Pilot.E2E.dll $mode
    if ($LASTEXITCODE -ne 0) { throw 'F61 timing failed; see evidence.json' }
} finally {
    $env:GMC_F61_TIMING_ADMIN = $oldAdmin
    $env:GMC_F61_TIMING_SHA = $oldSha
    if ($created) {
        & $localDb stop $instance
        if ($LASTEXITCODE -ne 0) { throw "Unable to stop owned LocalDB $instance" }
        & $localDb delete $instance
        if ($LASTEXITCODE -ne 0) { throw "Unable to delete owned LocalDB $instance" }
    }
}
