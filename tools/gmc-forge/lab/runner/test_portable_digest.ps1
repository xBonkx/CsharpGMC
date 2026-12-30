# Harmless compatibility test: fixed adjacent helper, synthetic temporary text only.
param([Parameter(Mandatory=$true)][string]$Fixture)
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop' -or
    $PSVersionTable.PSVersion.Major -ne 5 -or $PSVersionTable.PSVersion.Minor -ne 1) {
    throw 'WINPS_51_REQUIRED'
}
. (Join-Path $PSScriptRoot 'portable_digest.ps1')
[Console]::WriteLine((Get-ForgePortableRoleSha256 $Fixture))
