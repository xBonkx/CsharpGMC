param([ValidateSet('Undo','SummaryUndo','Startup','FirstMaterials','ConcurrentA','ConcurrentB')][string]$Check='Undo',[switch]$Probe)
$ErrorActionPreference='Stop'
$state=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Manual\fixture.json') -Raw | ConvertFrom-Json
if(!$state.Seeded -or $state.Cleaned -or $state.Database -notmatch '^GmcSmetaPilot_E2E_[0-9a-f]{12}$'){throw 'Owned background fixture required'}
$b=New-Object System.Data.SqlClient.SqlConnectionStringBuilder
$b['Data Source']='tcp:WIN-PJILKU9M5U1,14333'
$b['Initial Catalog']=$state.Database
$b['User ID']='gmc_f61_runner'
$b['Password']=(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Private\runner-password.txt') -Raw).Trim()
$b['Encrypt']=$true; $b['TrustServerCertificate']=$false; $b['Pooling']=$false; $b['Connect Timeout']=5
$b['Application Name']='F61 installed 1.35.30 background acceptance'
$child=@{}
if($Check -in @('Undo','SummaryUndo','Startup','FirstMaterials')) {
    $mode='--material-undo-check'; $prefix='GMC_MATERIAL_UNDO_'
    $child[$prefix+'CONNECTION']=$b.ConnectionString
    $child[$prefix+'NONCE']=$state.Nonce
    $child[$prefix+'DOCUMENT']='1'; $child[$prefix+'POSITION']='1'; $child[$prefix+'OTHER_DOCUMENT']='2'
    if($Check -eq 'SummaryUndo'){$mode='--summary-undo-probe';$Probe=$true}
    if($Check -eq 'Startup'){$mode='--startup-probe';$Probe=$true}
    if($Check -eq 'FirstMaterials'){$mode='--first-materials-probe';$Probe=$true}
} else {
    $mode='--concurrent-cell-check'; $prefix='GMC_F61_'
    $child[$prefix+'CONNECTION']=$b.ConnectionString; $child[$prefix+'NONCE']=$state.Nonce
    $child[$prefix+'DOCUMENT']='1'; $child[$prefix+'POSITION']='1'
    $child[$prefix+'OTHER_DOCUMENT']='2'; $child[$prefix+'OTHER_POSITION']='2502'
    $child[$prefix+'ROLE']=$(if($Check -eq 'ConcurrentA'){'a'}else{'b'})
}
$child['GMC_SMETA_NO_UPDATE']='1'; $child['GMC_SMETA_AUTO_RESTART']='0'
$exe=Join-Path $PSScriptRoot 'Manual\app-1.35.30\GmcSmeta.App.Checks.exe'
if($Probe){$exe=Join-Path $PSScriptRoot 'Probe\bin\Release\net10.0-windows\F61.Probe.exe'}
& (Join-Path $PSScriptRoot 'tools\local-qa\Invoke-IsolatedWpf.ps1') -Mode $mode -Log "background-$Check.log" -ExecutablePath $exe -ChildEnvironment $child -TimeoutSeconds 240
