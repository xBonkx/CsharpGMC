param([string]$App,[string]$Run,[string]$Probe,[string]$FixturePath,[string]$MasterConnection,[string]$Connection,[ValidateSet('materials','summary')][string]$Tab,[switch]$Burst,[switch]$BaselineDiagnostic,[switch]$LiveDrain)
$ErrorActionPreference='Stop'
$root=$PSScriptRoot
$fixture=Get-Content $FixturePath -Raw | ConvertFrom-Json
if ($fixture.Role -ne 'Write' -or $fixture.Dirty) { throw 'Unrestored or unowned write fixture; do not rerun' }
$job=[guid]::NewGuid().ToString('N')
$shared=Join-Path $Run 'two-client'
New-Item -ItemType Directory -Path $shared -Force | Out-Null
$fixture.Dirty=$true
$fixture | Add-Member -NotePropertyName JobToken -NotePropertyValue $job -Force
$fixture | Add-Member -NotePropertyName LastTest -NotePropertyValue ('two-client-'+$Tab) -Force
$fixture | Add-Member -NotePropertyName DataRestored -NotePropertyValue $false -Force
$fixture | ConvertTo-Json -Depth 8 | Set-Content $FixturePath -Encoding utf8
function Start-Worker([string]$exe,[string]$arguments,[hashtable]$environment,[string]$name) {
    $start=[Diagnostics.ProcessStartInfo]::new($exe)
    $start.Arguments=$arguments;$start.UseShellExecute=$false;$start.CreateNoWindow=$true
    $start.WorkingDirectory=$root;$start.RedirectStandardOutput=$true;$start.RedirectStandardError=$true
    foreach($key in $environment.Keys){$start.EnvironmentVariables[$key]=[string]$environment[$key]}
    $process=[Diagnostics.Process]::Start($start)
    [pscustomobject]@{Process=$process;Output=$process.StandardOutput.ReadToEndAsync();Error=$process.StandardError.ReadToEndAsync();Name=$name}
}
function Save-Worker($worker) {
    $worker.Process.WaitForExit()
    $text=$worker.Output.GetAwaiter().GetResult()+$worker.Error.GetAwaiter().GetResult()
    [IO.File]::WriteAllText((Join-Path $Run ($worker.Name+'-launcher.log')),$text)
    return $worker.Process.ExitCode
}
$actors=@();$holder=$null
try {
    $holder=Start-Worker $Probe ('--retained-fixture hold "'+$shared+'"') @{
        GMC_RETAINED_MASTER=$MasterConnection;GMC_RETAINED_WRITE_FIXTURE='1';GMC_F61_PROBE_APP=$App
    } 'sql-lock'
    $watch=[Diagnostics.Stopwatch]::StartNew()
    while(!(Test-Path (Join-Path $shared 'lock-ready'))) {
        if($holder.Process.HasExited -or $watch.Elapsed.TotalSeconds -gt 40){throw 'Owned SQL lock did not start'}
        Start-Sleep -Milliseconds 100
    }
    foreach($role in @('a','b')) {
        $roleDir=Join-Path $Run ('client-'+$role)
        New-Item -ItemType Directory -Path $roleDir -Force | Out-Null
        $log='two-client-'+$job+'-'+$role+'.log'
        $envs=@{GMC_MATERIAL_UNDO_CONNECTION=$Connection;GMC_MATERIAL_UNDO_NONCE=$fixture.Nonce;
            GMC_F61_PROBE_APP=$App;GMC_F61_PROBE_RESULT_DIR=$roleDir;GMC_RETAINED_WRITE_FIXTURE='1';
            GMC_F61_TWO_CLIENT_ROLE=$role;GMC_F61_TWO_CLIENT_JOB=$job;GMC_F61_TWO_CLIENT_DIR=$shared;
            GMC_F61_BURST_COUNT=$(if($Burst){'30'}else{''});GMC_F61_BURST_BASELINE_DIAGNOSTIC=$(if($BaselineDiagnostic){'1'}else{''});
            GMC_F61_LIVE_BURST_DRAIN=$(if($LiveDrain){'1'}else{''});
            GMC_SMETA_STARTUP_TRACE_DIR='';GMC_SMETA_NO_UPDATE='1';GMC_SMETA_AUTO_RESTART='0'}
        $mode='--'+$Tab+'-background-probe'
        $launchArguments='-NoProfile -ExecutionPolicy Bypass -File "'+(Join-Path $root 'tools\local-qa\Invoke-IsolatedWpf.ps1')+'" -Mode "'+$mode+'" -Log "'+$log+'" -ExecutablePath "'+$Probe+'" -TimeoutSeconds 240'
        $actor=Start-Worker 'powershell.exe' $launchArguments $envs ('client-'+$role)
        $actor | Add-Member -NotePropertyName Log -NotePropertyValue $log
        $actors+=$actor
    }
    $watch.Restart()
    while(!(Test-Path (Join-Path $shared 'a-queued')) -or !(Test-Path (Join-Path $shared 'b-queued'))) {
        if(@($actors | Where-Object {$_.Process.HasExited}).Count -or $watch.Elapsed.TotalSeconds -gt 100){throw 'Both UI clients did not queue before release'}
        Start-Sleep -Milliseconds 100
    }
    [IO.File]::WriteAllText((Join-Path $shared 'release-lock'),'release')
    if((Save-Worker $holder) -ne 0){throw 'SQL diagnostic lock release failed'}
    foreach($actor in $actors) {
        $exit=Save-Worker $actor
        $logPath=Join-Path $root ('outputs\'+$actor.Log)
        Copy-Item $logPath (Join-Path $Run ($actor.Name+'-background.log'))
        if($exit -ne 0 -or !(Get-Content $logPath -Raw).Contains('PASS: BACKGROUND_COST_PROBE_COMPLETE')){throw ('Client failed: '+$actor.Name)}
    }
    $reports=@('a','b') | ForEach-Object {Get-Content (Join-Path $Run ('client-'+$_+'\profile\background-cost-write.json')) -Raw | ConvertFrom-Json}
    if($reports[0].Document -ne 1 -or $reports[1].Document -ne 2 -or @($reports | Where-Object {!$_.BackgroundValuesConfirmed -or !$_.SnapshotRestored -or !$_.TwoClientProcesses}).Count){throw 'Two-client document/data proof rejected'}
    if($Burst -and @($reports | Where-Object {!$_.Burst -or (!$BaselineDiagnostic -and (!$_.PendingReturnEnabled -or $_.ActualDataGridEdits -ne 30))}).Count){throw 'Continuous two-client return scenario not completed'}
    if($LiveDrain -and @($reports | Where-Object {!$_.LiveDrain -or $_.InputsAfterOwnReceiptObserved -le 0}).Count){throw 'No overlap between continued input and SQL receipts'}
    $reports | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $Run 'two-client-result.json') -Encoding utf8
    Write-Output 'PASS: TWO_CLIENT_COST_PROBE_COMPLETE'
} finally {
    [IO.File]::WriteAllText((Join-Path $shared 'release-lock'),'release')
    foreach($worker in @($holder)+$actors){if($null -ne $worker){if(!$worker.Process.HasExited){[void]$worker.Process.WaitForExit(245000)};$worker.Process.Dispose()}}
}
