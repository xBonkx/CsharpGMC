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
# Synthetic local roster proof only; no DMV or product SQL execution.
$ro=Clone-Record $proof;$ro|Add-Member -NotePropertyName OwnSessions -NotePropertyValue 1L
$ro|Add-Member -NotePropertyName PeerSessions -NotePropertyValue 1L
$ro|Add-Member -NotePropertyName OtherSessions -NotePropertyValue 0L
$starts=@{12345=100L;12346=200L}
$row1=[pscustomobject]@{SessionId=91;ProcessId=12345;LoginUtcTicks=110L;HostExact=$true;PrincipalSha256=$h;OriginalPrincipalSha256=$h}
$row2=[pscustomobject]@{SessionId=92;ProcessId=12346;LoginUtcTicks=210L;HostExact=$true;PrincipalSha256=$h;OriginalPrincipalSha256=$h}
$roster=Confirm-ManagedReadOnlyRoster $ro $ro $start @($row1,$row2) 12345 12346 $starts $starts
Need-Test ($roster.Status -ceq 'NATIVE_READONLY_SESSION_ROSTER_OBSERVED' -and -not $roster.ExecutionAllowed -and -not $roster.CurrentPass -and $roster.Participants.Count -eq 2 -and $roster.Participants[0].nativeSessions[0].sessionId -eq 91 -and $roster.Participants[1].nativeSessions[0].loginUtcTicks -eq 210 -and $roster.Participants[1].principalSha256 -ceq $h) 'exact read-only session roster'
foreach($case in @('duplicate-session','unknown-pid','wrong-login','other-host','login-before-start')){
    $bad=Clone-Record $row2;$bad.ProcessId=[int]$bad.ProcessId;$bad.SessionId=[int]$bad.SessionId;$bad.LoginUtcTicks=[long]$bad.LoginUtcTicks
    switch($case){
        'duplicate-session'{$bad.SessionId=91}
        'unknown-pid'{$bad.ProcessId=12347}
        'wrong-login'{$bad.PrincipalSha256='b'*64}
        'other-host'{$bad.HostExact=$false}
        'login-before-start'{$bad.LoginUtcTicks=199L}
    }
    Must-Hold {Confirm-ManagedReadOnlyRoster $ro $ro $start @($row1,$bad) 12345 12346 $starts $starts} $case
}
$changedStarts=@{12345=100L;12346=201L}
Must-Hold {Confirm-ManagedReadOnlyRoster $ro $ro $start @($row1,$row2) 12345 12346 $starts $changedStarts} 'PID start changed'
$badCounts=Clone-Record $ro;$badCounts.OtherSessions=1
Must-Hold {Confirm-ManagedReadOnlyRoster $ro $badCounts $start @($row1,$row2) 12345 12346 $starts $starts} 'other native session'
$badCounts=Clone-Record $ro;$badCounts.PeerSessions=2
Must-Hold {Confirm-ManagedReadOnlyRoster $ro $badCounts $start @($row1,$row2) 12345 12346 $starts $starts} 'roster count drift'
Must-Hold {Confirm-ManagedReadOnlyRoster $ro $ro $observed @($row1,$row2) 12345 12346 $starts $starts} 'nonzero journal delta'
$utc=[TimeZoneInfo]::Utc;$known=[datetime]'2026-01-01T12:00:00'
Need-Test ((ConvertTo-ManagedLoginUtcTicks $known $utc) -eq [datetime]::SpecifyKind($known,[DateTimeKind]::Utc).Ticks) 'exact UTC ticks'
Need-Test (-not (Confirm-ManagedCheckClientHost 'WIN-PJILKU9M5U1')) 'PC1 reviewed local check route'
Need-Test (Confirm-ManagedCheckClientHost 'WIN-03810OJ4GLM') 'PC2 reviewed remote check route'
Must-Hold {Confirm-ManagedCheckClientHost 'WIN-OTHER'} 'foreign local host'
Must-Hold {Confirm-ManagedCheckClientHost 'WIN-03810OJ4GLM.evil'} 'host suffix not exact'
Must-Hold {Confirm-ManagedCheckClientHost ''} 'unknown local host'
Must-Hold {ConvertTo-ManagedLoginUtcTicks $known $null} 'login conversion requires explicit zone'
$serverNow=[DateTimeOffset]::Parse('2026-01-01T10:00:00-05:00',[Globalization.CultureInfo]::InvariantCulture)
$dst=Resolve-ManagedServerLoginZone 'Eastern Standard Time' $serverNow
Need-Test ($dst.Id -ceq 'Eastern Standard Time' -and
    (ConvertTo-ManagedLoginUtcTicks $known $dst) -eq ([datetime]'2026-01-01T17:00:00').Ticks) 'explicit remote server wall clock'
$serverSummer=[DateTimeOffset]::Parse('2026-07-01T10:00:00-04:00',[Globalization.CultureInfo]::InvariantCulture)
Need-Test ((Resolve-ManagedServerLoginZone 'Eastern Standard Time' $serverSummer).Id -ceq $dst.Id) 'remote daylight offset matches'
Must-Hold {Resolve-ManagedServerLoginZone '' $serverNow} 'missing server timezone'
Must-Hold {Resolve-ManagedServerLoginZone 'not-a-server-timezone' $serverNow} 'unknown server timezone'
Must-Hold {Resolve-ManagedServerLoginZone 'UTC' $serverNow} 'remote offset mismatch'
Must-Hold {Resolve-ManagedServerLoginZone 'Eastern Standard Time' $null} 'missing native server time offset'
Must-Hold {Resolve-ManagedServerLoginZone 'Eastern Standard Time' $serverSummer.UtcDateTime} 'server time without native offset rejected'
# Even exact process ID and matching start must not admit a different host.
$foreign=Clone-Record $row1;$foreign.ProcessId=[int]$foreign.ProcessId;$foreign.SessionId=[int]$foreign.SessionId;$foreign.LoginUtcTicks=[long]$foreign.LoginUtcTicks;$foreign.HostExact=$false
Must-Hold {Confirm-ManagedReadOnlyRoster $ro $ro $start @($foreign,$row2) 12345 12346 $starts $starts} 'foreign host with same PID/start'

Must-Hold {ConvertTo-ManagedLoginUtcTicks ([datetime]'2026-11-01T01:30:00') $dst} 'ambiguous DST'
Must-Hold {ConvertTo-ManagedLoginUtcTicks ([datetime]'2026-03-08T02:30:00') $dst} 'invalid DST'
Must-Hold {Read-ManagedJournalWindow $null $null 1 -PeerPid 1 -IncludeReadOnlyRoster} 'invalid roster pair'
# Managed App.Checks phase metadata/refusal checks. No process or SQL launch.
$owner=[pscustomobject]@{namespace='existing-read-only';kind='kp';fixtureId=$null;ownerMarker=$null
    objectId=2;documentIds=@(13);systemIds=@(100,101);positionIds=@(1000,1001);synthetic=$false}
$normalized=Confirm-ManagedNativeOwnerDescriptor $owner
Confirm-ManagedNativeOwnerRoster $normalized @(13L) @(100L,101L) @(1000L,1001L)
Need-Test ($normalized.Documents.Count -eq 1 -and $normalized.Positions.Count -eq 2) 'native owner exact descriptor'
Must-Hold {Confirm-ManagedNativeOwnerRoster $normalized @(13L) @(100L,101L) @(1000L,1002L)} 'unverified native roster'
$badOwner=Clone-Record $owner;$badOwner.positionIds=@(1001,1000)
Must-Hold {Confirm-ManagedNativeOwnerDescriptor $badOwner} 'unsorted native owner ids'
$badOwner=Clone-Record $owner;$badOwner.ownerMarker='not-approved'
Must-Hold {Confirm-ManagedNativeOwnerDescriptor $badOwner} 'existing owner cannot forge marker'
Need-Test (Confirm-ManagedCheckPhase checkpoint 0 0 $false '' '' 0 0 $null $owner) 'checkpoint zero-client'
Need-Test (Confirm-ManagedCheckPhase closed 0 0 $false '' '' 0 0 295L $owner) 'closed zero-client'
Need-Test (-not (Confirm-ManagedCheckPhase mounted 12 13 $false 'C:\owned\GmcSmeta.App.Checks.exe' $h 1 2 295L $owner)) 'mounted exact pair shape'
Need-Test (-not (Confirm-ManagedCheckPhase armed 12 13 $false 'C:\owned\GmcSmeta.App.Checks.exe' $h 1 2 295L $owner)) 'armed exact inner pair shape'
Must-Hold {Confirm-ManagedCheckPhase armed 0 0 $false '' '' 0 0 295L $owner} 'armed cannot use outer/zero-client proof'
Must-Hold {Confirm-ManagedCheckPhase armed 12 12 $false 'C:\owned\GmcSmeta.App.Checks.exe' $h 1 2 295L $owner} 'armed requires independent pair'
Must-Hold {Confirm-ManagedCheckPhase armed 12 13 $false 'C:\owned\GmcSmeta.App.Checks.exe' $h 1 0 295L $owner} 'armed requires both process starts'
Must-Hold {Confirm-ManagedCheckPhase armed 12 13 $false 'C:\owned\GmcSmeta.App.Checks.exe' $h 1 2 $null $owner} 'armed baseline mandatory'
Must-Hold {Confirm-ManagedCheckPhase 'unknown' 12 13 $false 'C:\owned\GmcSmeta.App.Checks.exe' $h 1 2 295L $owner} 'unknown inner phase refused'
Must-Hold {Confirm-ManagedCheckPhase checkpoint 12 0 $false '' '' 0 0 $null $owner} 'checkpoint PID refused'
Must-Hold {Confirm-ManagedCheckPhase closed 0 0 $false '' '' 0 0 $null $owner} 'closed baseline required'
Must-Hold {Confirm-ManagedCheckPhase mounted 12 12 $false 'C:\owned\GmcSmeta.App.Checks.exe' $h 1 2 295L $owner} 'pair same PID refused'
$zero=Clone-Record $ro;$zero.OwnSessions=0;$zero.PeerSessions=0
Confirm-ManagedCheckPhaseReadOnly checkpoint $zero $zero $start
Confirm-ManagedCheckPhaseReadOnly armed $ro $ro $start
Must-Hold {Confirm-ManagedCheckPhaseReadOnly armed $ro $ro $observed} 'armed cannot tolerate any native operation'
Must-Hold {Confirm-ManagedCheckPhaseReadOnly 'unknown' $ro $ro $start} 'unknown native phase refused'
Must-Hold {Confirm-ManagedCheckPhaseReadOnly closed $zero $ro $start} 'outer native session drift'
Must-Hold {Confirm-ManagedCheckPhaseReadOnly observed $ro $ro $observed} 'read-only managed phase no journal delta'

'MANAGED_NATIVE_OBSERVATION_OFFLINE_PASS (metadata comparison only; no SQL/WPF)'
