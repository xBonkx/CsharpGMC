[CmdletBinding()]
param([switch]$PreflightOnly, [switch]$SummaryOnly, [switch]$PriceOnly, [switch]$DetailedTrace)
$ErrorActionPreference = 'Stop'
if (([int]$PreflightOnly.IsPresent + [int]$SummaryOnly.IsPresent + [int]$PriceOnly.IsPresent) -gt 1) { throw 'Select only one diagnostic mode' }
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
Set-Location $root
# The office endpoint is pinned deliberately. No inherited application connection,
# catalog override, certificate bypass, or remote fallback in the LocalDB runner.
& dotnet build tests/GmcSmeta.Pilot.E2E/GmcSmeta.Pilot.E2E.csproj -c Release --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'Network diagnostic build failed' }
if (!$PreflightOnly -and !$PriceOnly) {
    & dotnet build tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'Network WPF diagnostic build failed' }
}
$mode = if ($PreflightOnly) { '--f61-network-preflight' } elseif ($SummaryOnly) { '--f61-network-summary' } elseif ($PriceOnly) { '--f61-network-price' } else { '--f61-network' }
$oldTrace = $env:GMC_F61_NET_DETAILED_TRACE
try {
    $env:GMC_F61_NET_DETAILED_TRACE = if ($DetailedTrace) { '1' } else { $null }
    & dotnet tests/GmcSmeta.Pilot.E2E/bin/Release/net10.0/GmcSmeta.Pilot.E2E.dll $mode
    if ($LASTEXITCODE -ne 0) { throw 'Network diagnostic stopped; inspect outputs/f61-network-*/evidence.json' }
} finally { $env:GMC_F61_NET_DETAILED_TRACE = $oldTrace }
