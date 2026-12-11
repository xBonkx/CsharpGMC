# Pure acceptance decision for the home series. No SQL or filesystem operations.
function Get-F61SeriesDecision {
    param([string]$Mode, [int]$ExitCode, $Evidence, $Summary, [string]$ExpectedServer,
        [string]$ExpectedClient, [bool]$DetailedTrace)
    if ($ExitCode -ne 0) {return 'CHILD_FAILED'}
    if (!$Evidence -or !$Summary) {return 'MISSING_EVIDENCE'}
    if ($Evidence.Profile -ne 'HOME_DEDICATED_SQL' -or
        $Evidence.Server -ne $ExpectedServer -or $Evidence.ExpectedServer -ne $ExpectedServer -or
        $Evidence.PhysicalServer -ne ($ExpectedServer.Split('\')[0]) -or
        $Evidence.Transport -ne 'TCP' -or $Evidence.ClientMachine -ne $ExpectedClient -or
        $Evidence.DetailedTrace -ne $DetailedTrace -or
        $Evidence.Topology -notin @('SERVER_LOCAL_TCP_HOME_SQL','CLIENT_PC_TCP_HOME_SQL')) {
        return 'WRONG_PROFILE_OR_MACHINE'
    }
    if ($Mode -eq 'Check') {
        if ($Evidence.Status -ne 'PREFLIGHT_ONLY' -or $Evidence.Created -or
            !$Evidence.CanObserveServer -or !$Evidence.CanCreateDatabase -or
            !$Evidence.TlsVerified -or !$Evidence.IsolatedHome) {return 'PREFLIGHT_BLOCKED'}
        return 'CONTINUE'
    }
    if ($Evidence.Created -ne $true -or $Evidence.Cleaned -ne $true) {return 'CLEANUP_UNCONFIRMED'}
    if ($Evidence.Status -ne 'PASS' -or $Summary.DataStatus -ne 'PASS') {return 'DATA_UNCONFIRMED'}
    if ($Summary.LatencyStatus -notin @('NEEDS_ATTENTION','WITHIN_DIAGNOSTIC_LIMITS')) {return 'LATENCY_UNCONFIRMED'}
    if ($Evidence.RowsPerDocument -ne 2501 -or $Evidence.WpfProcesses -ne 2) {return 'FIXTURE_MISMATCH'}
    $expectedTabs = if($Mode -eq 'Summary') {@('Summary')}else{@('Materials','Summary')}
    if (@(Compare-Object @($expectedTabs) @($Evidence.Tabs)).Count -ne 0) {return 'TAB_MISMATCH'}
    foreach ($name in @('QueueOfTwoEditsMs','InputAdmissionMs','DispatcherGapMs','StartupAndLoadDispatcherGapMs','DocumentLoadMs','SqlSelect1Ms')) {
        $stats = $Summary.$name
        if (!$stats -or $stats.Count -lt 1 -or $null -eq $stats.Max) {return 'METRIC_MISSING'}
    }
    return 'CONTINUE'
}
