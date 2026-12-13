param([ValidateSet('Undo','SummaryUndo','Startup','FirstMaterials')][string]$Check='Undo')
$ErrorActionPreference='Stop'
$root=$PSScriptRoot
if (Test-Path -LiteralPath (Join-Path $root 'LAB_CONSTRAINTS.json')) {
    $rules = Get-Content -LiteralPath (Join-Path $root 'LAB_CONSTRAINTS.json') -Raw | ConvertFrom-Json
    if (!$rules.AllowDatabaseDeletion -or !$rules.AllowHostsMutation) { throw 'Legacy auto-cleanup runner disabled by user instruction; use retained-fixture runner.' }
}

$run=Join-Path $root ('Results\Background\probe-'+[DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ'))
New-Item -ItemType Directory -Path $run | Out-Null
$statePath=Join-Path $root 'Manual\fixture.json'
$ownsAttempt=$false
$result=[ordered]@{Check=$Check;Status='BLOCKED';NormalSummaryUndoRedo=$false;Cleaned=$false;CanonicalFormulas=$true;ProductVersion='1.35.30';ProductRebuilt=$false}
try {
    $previous=Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    if(!$previous.Cleaned){throw 'Previous fixture not cleaned'}
    Move-Item -LiteralPath $statePath -Destination (Join-Path $run 'previous-fixture.json')
    $ownsAttempt=$true
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Manual\Manual-F61.ps1') -Mode Setup -BackgroundFixture -CanonicalFormulas
    if($LASTEXITCODE -ne 0){throw 'Fixture setup failed'}
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Manual\Capture-F61Snapshot.ps1') -Out (Join-Path $run 'snapshot-before.txt')
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Run-Background.ps1') -Check $Check -Probe
    Copy-Item -LiteralPath (Join-Path $root "outputs\background-$Check.log") -Destination $run
    $log=Get-Content -LiteralPath (Join-Path $run "background-$Check.log") -Raw
    $result.NormalSummaryUndoRedo=$log -match 'PASS: SUMMARY_NORMAL_UNDO_REDO_COMPLETE'
    $complete=if($Check -eq 'FirstMaterials'){'PASS: FIRST_MATERIALS_PROBE_COMPLETE'}elseif($Check -eq 'Startup'){'PASS: STARTUP_PROBE_COMPLETE'}elseif($Check -eq 'SummaryUndo'){'PASS: SUMMARY_UNDO_PROBE_COMPLETE'}else{'PASS: cached stale estimate waits for nested read'}
    $result.Status=if($log.Contains($complete) -and $log -notmatch 'System\.[\w.]*Exception'){'PASS'}else{'NEEDS_ATTENTION'}
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Manual\Capture-F61Snapshot.ps1') -Out (Join-Path $run 'snapshot-after.txt')
} finally {
    if($ownsAttempt -and (Test-Path -LiteralPath $statePath)) {
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Manual\Manual-F61.ps1') -Mode Cleanup
        Copy-Item -LiteralPath $statePath -Destination $run
        $state=Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
        $result.Cleaned=[bool]$state.Cleaned
        if(!$result.Cleaned){$result.Status='CLEANUP_UNCONFIRMED'}
    }
    $result | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'result.json') -Encoding utf8
    Write-Output ('Probe results: '+$run)
}
if($result.Status -eq 'PASS' -and $result.Cleaned){exit 0}
exit 1
