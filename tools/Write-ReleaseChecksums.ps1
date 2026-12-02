# Four public assets: both runtime flavors, one launcher, and this checksum manifest.
[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$Directory,
      [Parameter(Mandatory=$true)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$LauncherSourceHash)
$ErrorActionPreference = 'Stop'
$expected = @('GMC-Smeta-Next-win-x64.zip', 'GMC-Smeta-Next-win-x64-fx.zip', 'GmcSmeta.Launcher.exe')
$files = @(Get-ChildItem -LiteralPath $Directory -File | Where-Object Name -ne 'SHA256SUMS.txt')
if ($files.Count -ne $expected.Count -or @($files | Where-Object Name -notin $expected).Count -ne 0) {
    throw 'Unexpected release assets: both application archives and exactly one launcher are required.'
}
$lines = @('# launcher-source-sha256: ' + $LauncherSourceHash.ToLowerInvariant())
foreach ($file in ($files | Sort-Object Name)) {
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $lines += "$hash  $($file.Name)"
}
Set-Content -LiteralPath (Join-Path $Directory 'SHA256SUMS.txt') -Value $lines -Encoding utf8
