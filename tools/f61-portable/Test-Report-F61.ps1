# Addressed offline regression: data correctness and latency must remain separate.
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$root = Join-Path $repo ('outputs/f61-report-tests-' + [guid]::NewGuid().ToString('N').Substring(0,8))
New-Item -ItemType Directory -Path $root | Out-Null
$results = @()
foreach ($case in @('preflight','fast','slow','slow_load','missing_client','failed_data','permission_denied')) {
    $dir = Join-Path $root $case; New-Item -ItemType Directory -Path $dir | Out-Null
    $status = if($case -eq 'preflight'){'PREFLIGHT_ONLY'}elseif($case -eq 'permission_denied'){'PROBE_ONLY_NO_SERVER_STATE'}elseif($case -eq 'failed_data'){'FAIL'}else{'PASS'}
    @{Status=$status;Cleaned=($case -ne 'preflight');Created=($case -ne 'preflight');Topology='SYNTHETIC_OFFLINE_REPORT_TEST';ClientMachine='fixture';DetailedTrace=$false;RoundTripMs=@(1,2,3,4,5)} | ConvertTo-Json | Set-Content (Join-Path $dir 'evidence.json') -Encoding utf8
    if ($case -notin @('preflight','permission_denied')) {
        foreach ($role in @('a','b')) {
            if ($case -eq 'missing_client' -and $role -eq 'b') {continue}
            @{Status='PASS';Role=$role;DispatcherPulses=@(@{Phase='Summary/different_fields/queue';GapMs=if($case -eq 'slow'){300}else{25}},@{Phase='Summary/load';GapMs=if($case -eq 'slow_load'){900}else{25}});Records=@(@{Phase='Summary/different_fields/queue_admission_ui';Ms=10},@{Phase='Summary/different_fields/queue_to_receipt_and_idle';Ms=200;Passed=$true})} | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $dir ('client-'+$role+'.json')) -Encoding utf8
        }
    }
    & (Join-Path $PSScriptRoot 'Report-F61.ps1') -RunDirectory $dir *> (Join-Path $dir 'report.log')
    $summary = Get-Content (Join-Path $dir 'summary.json') -Raw | ConvertFrom-Json
    $expectedData = switch($case){'preflight'{'PREFLIGHT_ONLY'} 'permission_denied'{'PROBE_ONLY_NO_SERVER_STATE'} 'missing_client'{'UNCONFIRMED'} 'failed_data'{'FAIL'} default{'PASS'}}
    $expectedLatency = switch($case){'preflight'{'NOT_MEASURED'} 'permission_denied'{'NOT_MEASURED'} 'slow'{'NEEDS_ATTENTION'} 'slow_load'{'NEEDS_ATTENTION'} 'missing_client'{'NOT_ACCEPTED'} 'failed_data'{'NOT_ACCEPTED'} default{'WITHIN_DIAGNOSTIC_LIMITS'}}
    if($summary.DataStatus -ne $expectedData -or $summary.LatencyStatus -ne $expectedLatency){throw ('Incorrect report: '+$case)}
    $results += @{Case=$case;DataStatus=$summary.DataStatus;LatencyStatus=$summary.LatencyStatus;Passed=$true}
}
$results | ConvertTo-Json | Set-Content (Join-Path $root 'results.json') -Encoding utf8
Write-Output ('PASS: 7 addressed report regressions; evidence='+$root)
