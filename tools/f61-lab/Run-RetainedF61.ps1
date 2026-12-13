param(
    [string]$App = 'Builds/Probe-GlmStep14/app',
    [ValidateSet('Startup','FirstMaterials','FirstTotals','MaterialsCache','AdmissionMaterials','AdmissionSummary','BackgroundMaterials','BackgroundSummary','TwoClientMaterials','TwoClientSummary','TwoClientBurstMaterials','TwoClientBurstSummary')][string]$Check = 'TwoClientMaterials',
    [switch]$SetupOnly,
    [switch]$ProfilePhases,
    [switch]$ProfileThreads,
    [ValidateSet('Disabled','Enabled')][string]$SqlPooling = 'Enabled',
    [switch]$TotalsUnpublishedParent,
    [switch]$BurstBaselineDiagnostic,
    [switch]$LiveBurstDrain
)
# Persistent owned fixture. No hosts operations and no database deletion, including on failure.
$ErrorActionPreference='Stop'
if ($TotalsUnpublishedParent -and $Check -ne 'FirstTotals') { throw 'TotalsUnpublishedParent is only a FirstTotals diagnostic' }
if ($BurstBaselineDiagnostic -and $Check -notlike 'TwoClientBurst*') { throw 'Baseline diagnostic requires a two-client burst scenario' }
if ($LiveBurstDrain -and ($Check -notlike 'TwoClientBurst*' -or $BurstBaselineDiagnostic)) { throw 'Live drain requires a normal two-client burst scenario' }
$root=$PSScriptRoot
$statePath=Join-Path $root 'HANDOFF_STATE.json'
$burst=$Check -like 'TwoClientBurst*'
$twoClient=$burst -or $Check -in @('TwoClientMaterials','TwoClientSummary')
$writeFixture=$twoClient -or $Check -in @('BackgroundMaterials','BackgroundSummary')
$fixturePath=Join-Path $root $(if($writeFixture){'Manual\retained-write-fixture.json'}else{'Manual\retained-fixture.json'})
$appPath=[IO.Path]::GetFullPath((Join-Path $root $App))
if (!$appPath.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase) -or !(Test-Path (Join-Path $appPath 'GmcSmeta.App.Checks.dll'))) { throw 'App must be a lab copy with the shared harness' }
$state=Get-Content $statePath -Raw | ConvertFrom-Json
if ($state.Status -ne 'READY' -or @($state.ActiveChecks).Count) { throw 'Another test is active' }
if (@(Get-Process -Name 'GmcSmeta.App.Checks','GmcSmeta.Pilot.E2E','GMC-Smeta-Next','F61.Probe' -ErrorAction SilentlyContinue).Count) { throw 'A test process is still active' }
$created=$false
$mutex=[Threading.Mutex]::new($false,'Local\GmcF61RetainedRun',[ref]$created)
if (!$created) { $mutex.Dispose(); throw 'Another retained run is active' }
$stamp=[DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ')
$label=($App -replace '[^A-Za-z0-9._-]','-')+'-'+$Check
$run=Join-Path $root ('Results\RetainedTests\'+$stamp+'-'+$label)
New-Item -ItemType Directory -Path $run -Force | Out-Null
Add-Type -AssemblyName System.Data
$b=[System.Data.SqlClient.SqlConnectionStringBuilder]::new()
$b['Data Source']='tcp:192.168.101.13,14333';$b['Initial Catalog']='master'
$b['User ID']='gmc_f61_runner';$b['Password']=([IO.File]::ReadAllText((Join-Path $root 'Private\runner-password.txt'))).Trim()
$b['Encrypt']=$true;$b['TrustServerCertificate']=$false;$b['Pooling']=$false;$b['Connect Timeout']=10
$b['Application Name']='F61 retained lab test'
# Microsoft.Data.SqlClient 6.1.7 validates this certificate name while connecting to fixed IPv4.
$masterCs=$b.ConnectionString+';HostNameInCertificate=WIN-PJILKU9M5U1'
$probe=Join-Path $root 'Probe\bin\Release\net10.0-windows\F61.Probe.exe'
$result=[ordered]@{Status='BLOCKED';App=$App;Check=$Check;StartedUtc=[DateTime]::UtcNow.ToString('O');DatabaseRetained=$true;DatabaseDeleted=$false;HostsTouched=$false;SnapshotUnchanged=$null}
$result['WorkflowClientCount']=$(if($SetupOnly){0}elseif($twoClient){2}else{1})
$result['WorkflowAcceptanceEligible']=$twoClient -and !$SetupOnly -and !$BurstBaselineDiagnostic
function Invoke-RetainedTool([string]$action,[string]$out='',[int]$document=1) {
    $start=[Diagnostics.ProcessStartInfo]::new($probe)
    $start.UseShellExecute=$false;$start.CreateNoWindow=$true;$start.RedirectStandardOutput=$true;$start.RedirectStandardError=$true
    $start.WorkingDirectory=$root
    $start.Arguments='--retained-fixture '+$action+$(if($out){' "'+$out+'"'}else{''})
    $start.EnvironmentVariables['GMC_RETAINED_MASTER']=$masterCs
    $start.EnvironmentVariables['GMC_F61_PROBE_APP']=$App
        $start.EnvironmentVariables['GMC_RETAINED_WRITE_FIXTURE']=$(if($writeFixture){'1'}else{''})
        $start.EnvironmentVariables['GMC_RETAINED_SNAPSHOT_DOCUMENT']=[string]$document
    $p=[Diagnostics.Process]::Start($start)
    try {
        $stdout=$p.StandardOutput.ReadToEndAsync();$stderr=$p.StandardError.ReadToEndAsync()
        $p.WaitForExit()
        $log=$stdout.GetAwaiter().GetResult()+$stderr.GetAwaiter().GetResult()
        [IO.File]::WriteAllText((Join-Path $run ($action+'-'+[guid]::NewGuid().ToString('N')+'.log')),$log)
        if ($p.ExitCode -ne 0) { throw ('Retained '+$action+' failed; database preserved; see '+$run) }
    } finally { $p.Dispose() }
}
try {
    $state.Status='RUNNING';$state.ActiveChecks=@('retained '+$label);$state | ConvertTo-Json -Depth 8 | Set-Content $statePath -Encoding utf8
    Invoke-RetainedTool 'setup'
    $fixture=Get-Content $fixturePath -Raw | ConvertFrom-Json
    $result.Database=$fixture.Database
    if (!$SetupOnly) {
        Invoke-RetainedTool 'snapshot' (Join-Path $run 'snapshot-before.json')
        if($twoClient){Invoke-RetainedTool 'snapshot' (Join-Path $run 'snapshot-before-doc2.json') 2}
        $b['Initial Catalog']=$fixture.Database
        # Master setup/snapshot connections remain unpooled. Vary only the test client's policy.
        $b['Pooling']=($SqlPooling -eq 'Enabled')
        $result['ClientSqlPooling']=($SqlPooling -eq 'Enabled')
        $cs=$b.ConnectionString+';HostNameInCertificate=WIN-PJILKU9M5U1'
        $child=@{GMC_MATERIAL_UNDO_CONNECTION=$cs;GMC_MATERIAL_UNDO_NONCE=$fixture.Nonce;GMC_MATERIAL_UNDO_DOCUMENT='1';GMC_MATERIAL_UNDO_POSITION='1';GMC_MATERIAL_UNDO_OTHER_DOCUMENT='2';GMC_F61_PROBE_APP=$App;GMC_F61_PROBE_RESULT_DIR=$run;GMC_SMETA_NO_UPDATE='1';GMC_SMETA_AUTO_RESTART='0'}
        $child['GMC_SMETA_STARTUP_TRACE_DIR']=$(if ($ProfilePhases) { Join-Path $run 'phase-trace' } else { '' })
        $child['GMC_F61_TOTALS_UNPUBLISHED_PARENT']=$(if ($TotalsUnpublishedParent) { '1' } else { '' })
        $child['GMC_RETAINED_WRITE_FIXTURE']=$(if($writeFixture){'1'}else{''})
        $result['FixtureRole']=$(if($writeFixture){'Write'}else{'Read'})
        $result['TotalsUnpublishedParent']=[bool]$TotalsUnpublishedParent
        $result['PhaseProfiling']=[bool]$ProfilePhases
        $result['ThreadProfiling']=[bool]$ProfileThreads
        $mode=switch($Check){'Startup'{'--startup-probe'} 'FirstMaterials'{'--first-materials-probe'} 'FirstTotals'{'--first-totals-probe'} 'MaterialsCache'{'--materials-cache-probe'} 'AdmissionMaterials'{'--materials-admission-probe'} 'AdmissionSummary'{'--summary-admission-probe'} 'BackgroundMaterials'{'--materials-background-probe'} 'BackgroundSummary'{'--summary-background-probe'}}
        $logName='retained-'+$stamp+'-'+$Check+'.log'
        $launch=$probe
        if ($ProfileThreads) {
            $launch=Join-Path $root '.tools\dotnet-trace.exe'
            $mode='collect --profile dotnet-sampled-thread-time --format Speedscope --output "'+(Join-Path $run 'threads.nettrace')+'" --show-child-io -- "'+$probe+'" '+$mode
        }
        if($twoClient) {
            $logPath=Join-Path $run 'two-client-coordinator.log'
            $tab=$(if($Check -like '*Materials'){'materials'}else{'summary'})
            $result['Burst']=[bool]$burst;$result['BaselineDiagnostic']=[bool]$BurstBaselineDiagnostic
            $result['LiveBurstDrain']=[bool]$LiveBurstDrain
            & (Join-Path $root 'Invoke-TwoClientRetained.ps1') -App $App -Run $run -Probe $probe -FixturePath $fixturePath -MasterConnection $masterCs -Connection $cs -Tab $tab -Burst:$burst -BaselineDiagnostic:$BurstBaselineDiagnostic -LiveDrain:$LiveBurstDrain *> $logPath
        } else {
            & (Join-Path $root 'tools\local-qa\Invoke-IsolatedWpf.ps1') -Mode $mode -Log $logName -ExecutablePath $launch -ChildEnvironment $child -TimeoutSeconds 240
            $logPath=Join-Path $root ('outputs\'+$logName)
            Copy-Item $logPath (Join-Path $run ('background-'+$Check+'.log'))
        }
        $log=Get-Content $logPath -Raw
        $footer=switch($Check){'Startup'{'PASS: STARTUP_PROBE_COMPLETE'} 'FirstMaterials'{'PASS: FIRST_MATERIALS_PROBE_COMPLETE'} 'FirstTotals'{'PASS: FIRST_TOTALS_PROBE_COMPLETE'} 'MaterialsCache'{'PASS: MATERIALS_CACHE_PROBE_COMPLETE'} 'AdmissionMaterials'{'PASS: CELL_ADMISSION_PROBE_COMPLETE'} 'AdmissionSummary'{'PASS: CELL_ADMISSION_PROBE_COMPLETE'} 'BackgroundMaterials'{'PASS: BACKGROUND_COST_PROBE_COMPLETE'} 'BackgroundSummary'{'PASS: BACKGROUND_COST_PROBE_COMPLETE'}}
        if($twoClient){$footer='PASS: TWO_CLIENT_COST_PROBE_COMPLETE'}
        if (!$log.Contains($footer)) { throw 'Probe completion not confirmed' }
        Invoke-RetainedTool 'snapshot' (Join-Path $run 'snapshot-after.json')
        $result.SnapshotUnchanged=(Get-FileHash (Join-Path $run 'snapshot-before.json')).Hash -eq (Get-FileHash (Join-Path $run 'snapshot-after.json')).Hash
        if (!$result.SnapshotUnchanged) { throw 'Read-only fixture changed; preserve and inspect' }
        if($twoClient) {
            Invoke-RetainedTool 'snapshot' (Join-Path $run 'snapshot-after-doc2.json') 2
            $result['SecondDocumentSnapshotUnchanged']=(Get-FileHash (Join-Path $run 'snapshot-before-doc2.json')).Hash -eq (Get-FileHash (Join-Path $run 'snapshot-after-doc2.json')).Hash
            if(!$result.SecondDocumentSnapshotUnchanged){throw 'Second owned document not restored; preserve fixture, do not rerun'}
            $writeState=Get-Content $fixturePath -Raw | ConvertFrom-Json
            $writeState.Dirty=$false;$writeState.DataRestored=$true
            $writeState | ConvertTo-Json -Depth 8 | Set-Content $fixturePath -Encoding utf8
        }
    }
    $result.Status='PASS'
}
finally {
    $b.Clear();$masterCs=$null
    $result.FinishedUtc=[DateTime]::UtcNow.ToString('O')
    $result.TestedBinaries=@('GMC-Smeta-Next.dll','GmcSmeta.Core.dll','GmcSmeta.App.Checks.dll') | ForEach-Object { @{Name=$_;Sha256=(Get-FileHash (Join-Path $appPath $_)).Hash} }
    $result | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $run 'result.json') -Encoding utf8
    $state.Status='READY';$state.ActiveChecks=@();$state.UpdatedUtc=[DateTime]::UtcNow.ToString('O')
    $state | ConvertTo-Json -Depth 8 | Set-Content $statePath -Encoding utf8
    $mutex.Dispose()
    Write-Output ('Retained results: '+$run+'; status='+$result.Status+'; no database deletion, no hosts changes')
}
