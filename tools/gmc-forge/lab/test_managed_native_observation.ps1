# Offline tests: no SQL, launcher, profile, credentials, or live PASS.
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '../../runtime-setup/Launch-S01ManagedWarm.ps1')
. (Join-Path $PSScriptRoot 'managed_native_observation.ps1')
function Need-Test([bool]$Condition,[string]$Name){if(-not $Condition){throw "TEST_FAILED:$Name"}}
function Must-Hold([scriptblock]$Action,[string]$Name){
    $refused=$false
    try{$null=& $Action}catch{$refused=($_.Exception.Message -cmatch '^Managed(Journal|Warm):[A-Z0-9_]+$')}
    Need-Test $refused $Name
}
function Clone-Record($Value){$Value|ConvertTo-Json -Depth 10 -Compress|ConvertFrom-Json}
$h='a'*64;$op1='11111111111111111111111111111111';$op2='22222222222222222222222222222222'
$session='33333333333333333333333333333333'
$proof=[pscustomobject]@{Journal=295L;CT=295L;TrackingBegin=0L;JournalObject=1070626857;RepairPathAvailable=$true}
$native=[pscustomobject]@{Journal=295L;CT=295L;TrackingBegin=0L;JournalObject=1070626857
    MinValidCT=0L;BaseCT=295L;PrefixCount=295L;PrefixSha256=$h}
$start=Confirm-ManagedJournalWindow $proof $proof $native @() $null $null ''
Need-Test ($start.Status -eq 'NATIVE_JOURNAL_OBSERVED' -and -not $start.ExecutionAllowed -and -not $start.CurrentPass -and $start.Journal -eq 295 -and $start.Operations.Count -eq 0) 'nonzero initial'
$applied=[pscustomobject]@{OperationId=$op1;SessionId=$session;CT=296L;Change='I';RequestSha256='b'*64
    ReceiptVersion=1;Outcome=1;ReceiptBytes=100L;ReceiptSha256='c'*64
    NotificationBytes=90L;NotificationSha256='d'*64;GeneratedBytes=$null;GeneratedSha256=$null}
$fenced=[pscustomobject]@{OperationId=$op2;SessionId=$session;CT=297L;Change='I';RequestSha256='e'*64
    ReceiptVersion=1;Outcome=2;ReceiptBytes=$null;ReceiptSha256=$null
    NotificationBytes=$null;NotificationSha256=$null;GeneratedBytes=$null;GeneratedSha256=$null}
$terminalProof=Clone-Record $proof;$terminalProof.Journal=297L;$terminalProof.CT=297L
$delta=Clone-Record $native;$delta.Journal=297L;$delta.CT=297L
$observed=Confirm-ManagedJournalWindow $terminalProof $terminalProof $delta @($applied,$fenced) 295L 295L $h
Need-Test ($observed.Status -eq 'NATIVE_JOURNAL_OBSERVED' -and $observed.Operations.Count -eq 2 -and -not $observed.CurrentPass -and -not $observed.ExecutionAllowed) 'native applied and fence metadata'
Must-Hold {Confirm-ManagedJournalWindow $terminalProof $terminalProof $delta @($applied,$fenced) 295L 295L ('f'*64)} 'prefix mismatch'
Must-Hold {Confirm-ManagedJournalWindow $terminalProof $terminalProof $delta @($applied,$fenced) 295L 294L $h} 'count mismatch'
Must-Hold {Confirm-ManagedJournalWindow $terminalProof $proof $delta @($applied,$fenced) 295L 295L $h} 'drift'
$d=Clone-Record $delta;$d.MinValidCT=296L
Must-Hold {Confirm-ManagedJournalWindow $terminalProof $terminalProof $d @($applied,$fenced) 295L 295L $h} 'stale tracking'
$d=Clone-Record $delta;$d.JournalObject=1
Must-Hold {Confirm-ManagedJournalWindow $terminalProof $terminalProof $d @($applied,$fenced) 295L 295L $h} 'tracking identity'
Must-Hold {Confirm-ManagedJournalWindow $terminalProof $terminalProof $delta @($applied) 295L 295L $h} 'partial delta'
foreach($case in @('same-operation','same-ct','delete','unknown','missing-receipt','fence-receipt','bad-generated')){
    $a=Clone-Record $applied;$b=Clone-Record $fenced
    switch($case){
        'same-operation'{$b.OperationId=$a.OperationId}
        'same-ct'{$b.CT=$a.CT}
        'delete'{$b.Change='D'}
        'unknown'{$b.Outcome=0}
        'missing-receipt'{$a.ReceiptSha256=$null}
        'fence-receipt'{$b.ReceiptBytes=1L;$b.ReceiptSha256='c'*64}
        'bad-generated'{$a.GeneratedBytes=3L}
    }
    Must-Hold {Confirm-ManagedJournalWindow $terminalProof $terminalProof $delta @($a,$b) 295L 295L $h} $case
}
Must-Hold {Read-ManagedJournalWindow $null $null 1 -PeerPid 1} 'duplicate peer PID'
Must-Hold {Read-ManagedJournalWindow $null $null 1 -PeerPid -1} 'invalid peer PID'
'MANAGED_NATIVE_OBSERVATION_OFFLINE_PASS (metadata comparison only; no SQL/WPF)'
