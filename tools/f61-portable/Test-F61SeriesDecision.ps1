$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'F61-SeriesDecision.ps1')
function Check($actual,$expected) {if ($actual -ne $expected) {throw "Expected $expected, got $actual"}}
$e = [pscustomobject]@{Profile='HOME_DEDICATED_SQL';Server='HOME-PC\GMCF61';ExpectedServer='HOME-PC\GMCF61';PhysicalServer='HOME-PC';Transport='TCP';ClientMachine='LAPTOP';DetailedTrace=$false;Topology='CLIENT_PC_TCP_HOME_SQL';Status='PASS';Created=$true;Cleaned=$true;CanObserveServer=$true;CanCreateDatabase=$true;TlsVerified=$true;IsolatedHome=$true;RowsPerDocument=2501;WpfProcesses=2;Tabs=@('Materials','Summary')}
$stats = [pscustomobject]@{Count=3;Max=1500}
$s = [pscustomobject]@{DataStatus='PASS';LatencyStatus='NEEDS_ATTENTION';QueueOfTwoEditsMs=$stats;InputAdmissionMs=$stats;DispatcherGapMs=$stats;StartupAndLoadDispatcherGapMs=$stats;DocumentLoadMs=$stats;SqlSelect1Ms=$stats}
function Decide([string]$mode='Test',[int]$code=0) {Get-F61SeriesDecision -Mode $mode -ExitCode $code -Evidence $e -Summary $s -ExpectedServer 'HOME-PC\GMCF61' -ExpectedClient 'LAPTOP' -DetailedTrace $false}
Check (Decide) 'CONTINUE'
Check (Decide -code 1) 'CHILD_FAILED'
$e.Cleaned=$false; Check (Decide) 'CLEANUP_UNCONFIRMED';$e.Cleaned=$true
$s.DataStatus='UNCONFIRMED';Check (Decide) 'DATA_UNCONFIRMED';$s.DataStatus='PASS'
$s.QueueOfTwoEditsMs=$null;Check (Decide) 'METRIC_MISSING';$s.QueueOfTwoEditsMs=$stats
$e.Server='DIMA\SQLEXPRESS';Check (Decide) 'WRONG_PROFILE_OR_MACHINE';$e.Server='HOME-PC\GMCF61'
Check (Decide -mode Summary) 'TAB_MISMATCH'
$e.Tabs=@('Summary');Check (Decide -mode Summary) 'CONTINUE'
$e.Status='PREFLIGHT_ONLY';$e.Created=$false;$e.Cleaned=$false;Check (Decide -mode Check) 'CONTINUE'
$e.CanCreateDatabase=$false;Check (Decide -mode Check) 'PREFLIGHT_BLOCKED'
$e.CanCreateDatabase=$true;$e.Status='PROBE_ONLY_NO_SERVER_STATE';Check (Decide -mode Check) 'PREFLIGHT_BLOCKED'
$e.Status='PREFLIGHT_ONLY';$e.TlsVerified=$false;Check (Decide -mode Check) 'PREFLIGHT_BLOCKED'
$e.TlsVerified=$true;$e.IsolatedHome=$false;Check (Decide -mode Check) 'PREFLIGHT_BLOCKED'
Write-Output 'PASS: 13 home series decision checks (offline)'
