# Synthetic child process only; no SQL, UI, install, or real environment output.
[CmdletBinding()]
param([switch]$Child)
$ErrorActionPreference = 'Stop'
if (!$Child) {
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath -Child
    if ($LASTEXITCODE -ne 0) { throw 'Release acceptance environment regression failed' }
    return
}
# The process is disposable: leave inherited configuration/credentials out of
# the evidence, and never mutate the invoking PowerShell session.
$selectors = @('GMC_SMETA_SQL_CONNECTION','GMC_PILOT_E2E_CASE',
    'GMC_PILOT_E2E_ALLOW_EXTERNAL','GMC_SYSTEM_AUX_METADATA_CONNECTION',
    'GMC_FUTURE_TEST_SELECTOR','gmc_case_insensitive_probe')
foreach ($key in $selectors) {
    [Environment]::SetEnvironmentVariable($key,'synthetic-do-not-use','Process')
}
$control = 'RELEASE_QA_NON_GMC_' + [guid]::NewGuid().ToString('N')
[Environment]::SetEnvironmentVariable($control,'retained','Process')
& (Join-Path $PSScriptRoot 'Clear-ReleaseAcceptanceEnvironment.ps1')
foreach ($key in $selectors) {
    if ($null -ne [Environment]::GetEnvironmentVariable($key,'Process')) {
        throw 'An inherited SQL or test selector survived isolation.'
    }
}
if (@([Environment]::GetEnvironmentVariables('Process').Keys | Where-Object { [string]$_ -like 'GMC_*' }).Count -ne 0) {
    throw 'Unexpected inherited GMC variable survived isolation.'
}
if ([Environment]::GetEnvironmentVariable($control,'Process') -cne 'retained') {
    throw 'An unrelated environment variable changed.'
}
Write-Host 'PASS release acceptance ignores inherited GMC SQL/test selectors; unrelated process environment retained'
