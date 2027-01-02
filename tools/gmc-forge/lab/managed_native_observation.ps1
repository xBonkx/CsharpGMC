# Dot-source only. Reuse reviewed Launch-S01ManagedWarm.ps1 profile/build/native
# guards. No app, SQL mutation, or acceptance authority. Call only under a live
# exclusive managed runtime claim or reviewed shared read-only cohort. The
# typed case oracle and authenticated registry checks remain separate.
function Refuse-ManagedJournal([string]$Reason) {
    throw [InvalidOperationException]::new("ManagedJournal:$Reason")
}
function ConvertTo-ManagedJournalHash($Value) {
    if($Value -isnot [string] -or $Value -cnotmatch '^[A-Fa-f0-9]{64}$' -or
       $Value -match '^0{64}$'){Refuse-ManagedJournal 'HASH_REQUIRED'}
    $Value.ToLowerInvariant()
}
function Confirm-ManagedJournalWindow($Start,$End,$Native,$Rows,
    [Nullable[long]]$BaselineCT,[Nullable[long]]$BaselineJournal,[string]$BaselinePrefixSha256) {
    Assert-ManagedUnchanged $Start $End
    foreach($name in @('Journal','CT','TrackingBegin','JournalObject')){
        if($Native.$name -ne $Start.$name){Refuse-ManagedJournal 'SNAPSHOT_CHECKPOINT_DRIFT'}
    }
    if($Native.MinValidCT -lt 0 -or $Native.BaseCT -lt $Native.MinValidCT -or
       $Native.BaseCT -lt $Native.TrackingBegin -or $Native.BaseCT -gt $Native.CT -or
       $Native.PrefixCount -lt 0 -or $Native.PrefixCount -gt $Native.Journal -or $Native.Journal -gt 100000 -or
       $Rows.Count -gt 100 -or $Native.PrefixCount+$Rows.Count -ne $Native.Journal){
        Refuse-ManagedJournal 'INCOMPLETE_JOURNAL_WINDOW'
    }
    $prefix=ConvertTo-ManagedJournalHash $Native.PrefixSha256
    if($null -eq $BaselineCT){
        if($null -ne $BaselineJournal -or $BaselinePrefixSha256 -or $Native.BaseCT -ne $Native.CT -or
           $Rows.Count -ne 0 -or $Native.PrefixCount -ne $Native.Journal){Refuse-ManagedJournal 'INVALID_INITIAL_WINDOW'}
    } elseif($null -eq $BaselineJournal -or $Native.BaseCT -ne $BaselineCT -or
             $Native.PrefixCount -ne $BaselineJournal -or
             $prefix -cne (ConvertTo-ManagedJournalHash $BaselinePrefixSha256)){
        Refuse-ManagedJournal 'PRIOR_IMMUTABLE_PREFIX_MISMATCH'
    }
    $ids=[Collections.Generic.HashSet[Guid]]::new()
    $prior=[long]$Native.BaseCT
    foreach($r in $Rows){
        $op=[Guid]::Empty;$session=[Guid]::Empty
        if(-not [Guid]::TryParseExact($r.OperationId,'N',[ref]$op) -or
           -not [Guid]::TryParseExact($r.SessionId,'N',[ref]$session) -or
           $op -eq [Guid]::Empty -or $session -eq [Guid]::Empty -or -not $ids.Add($op) -or
           $r.Change -cne 'I' -or $r.CT -le $prior -or $r.CT -gt $Native.CT -or
           $r.ReceiptVersion -ne 1 -or $r.Outcome -notin @(1,2)){
            Refuse-ManagedJournal 'NATIVE_OPERATION_METADATA_REFUSED'
        }
        $prior=[long]$r.CT
        $null=ConvertTo-ManagedJournalHash $r.RequestSha256
        if($r.Outcome -eq 1){
            if($r.ReceiptBytes -le 0 -or $r.NotificationBytes -le 0){Refuse-ManagedJournal 'MISSING_APPLIED_EVIDENCE'}
            $null=ConvertTo-ManagedJournalHash $r.ReceiptSha256
            $null=ConvertTo-ManagedJournalHash $r.NotificationSha256
        } elseif($null -ne $r.ReceiptBytes -or $null -ne $r.NotificationBytes -or
                 $null -ne $r.ReceiptSha256 -or $null -ne $r.NotificationSha256){
            Refuse-ManagedJournal 'FENCED_EVIDENCE_SHAPE_REFUSED'
        }
        if($null -ne $r.GeneratedBytes){
            if($r.GeneratedBytes -le 0){Refuse-ManagedJournal 'GENERATED_EVIDENCE_SHAPE_REFUSED'}
            $null=ConvertTo-ManagedJournalHash $r.GeneratedSha256
        } elseif($null -ne $r.GeneratedSha256){Refuse-ManagedJournal 'GENERATED_EVIDENCE_SHAPE_REFUSED'}
    }
    # Journal outcome=1 does not prove acknowledgement; no live PASS here.
    [pscustomobject]@{Status='NATIVE_JOURNAL_OBSERVED';ExecutionAllowed=$false;CurrentPass=$false
        Journal=[long]$Native.Journal;CT=[long]$Native.CT;TrackingBegin=[long]$Native.TrackingBegin
        JournalObject=[int]$Native.JournalObject;MinValidCT=[long]$Native.MinValidCT;BaseCT=[long]$Native.BaseCT
        PrefixCount=[long]$Native.PrefixCount;PriorJournalPrefixSha256=$prefix;Operations=@($Rows)}
}
function Confirm-ManagedCheckClientHost([string]$MachineName) {
    # Do not widen the legacy stock-app roster path. Only the reviewed App.Checks
    # phases may use the nominated second PC against the same SQL server.
    if($MachineName -notin @('WIN-PJILKU9M5U1','WIN-03810OJ4GLM')){
        Refuse-ManagedJournal 'EXACT_CHECK_CLIENT_HOST_REQUIRED'
    }
    [bool]($MachineName -ieq 'WIN-03810OJ4GLM')
}
function Resolve-ManagedServerLoginZone([string]$ZoneId,$ServerNow) {
    # The identifier and offset must be read from the exact server in the
    # journal/roster snapshot; never substitute the observer's local zone.
    if([string]::IsNullOrWhiteSpace($ZoneId) -or $ZoneId.Length -gt 128 -or
       $ServerNow -isnot [DateTimeOffset]){Refuse-ManagedJournal 'SQL_SERVER_TIME_ZONE_REQUIRED'}
    try {$zone=[TimeZoneInfo]::FindSystemTimeZoneById($ZoneId)}
    catch {Refuse-ManagedJournal 'SQL_SERVER_TIME_ZONE_REQUIRED'}
    if($zone.Id -cne $ZoneId -or $zone.GetUtcOffset($ServerNow.UtcDateTime) -ne $ServerNow.Offset){
        Refuse-ManagedJournal 'SQL_SERVER_TIME_ZONE_OFFSET_MISMATCH'
    }
    $zone
}
function ConvertTo-ManagedLoginUtcTicks([datetime]$NativeLocal,[TimeZoneInfo]$Zone) {
    # sys.dm_exec_sessions.login_time is the server wall clock, not the
    # observer's. The caller must pass the verified zone explicitly.
    if($null -eq $Zone){Refuse-ManagedJournal 'SQL_SERVER_TIME_ZONE_REQUIRED'}
    $local=[DateTime]::SpecifyKind($NativeLocal,[DateTimeKind]::Unspecified)
    if($Zone.IsAmbiguousTime($local) -or $Zone.IsInvalidTime($local)){Refuse-ManagedJournal 'AMBIGUOUS_LOCAL_SQL_LOGIN_TIME'}
    $ticks=[TimeZoneInfo]::ConvertTimeToUtc($local,$Zone).Ticks
    if($ticks -le 0){Refuse-ManagedJournal 'SQL_LOGIN_TIME_REQUIRED'}
    [long]$ticks
}
function Get-ManagedReadOnlyProcessStarts([int]$ExpectedPid,[int]$PeerPid) {
    if([Environment]::MachineName -ine 'WIN-PJILKU9M5U1' -or
       $ExpectedPid -le 0 -or $PeerPid -le 0 -or $ExpectedPid -eq $PeerPid){
        Refuse-ManagedJournal 'EXACT_LOCAL_READONLY_PAIR_REQUIRED'
    }
    $processes=@(Get-ManagedLocalApps)
    Assert-ManagedProcessSet $processes @($ExpectedPid,$PeerPid)
    $starts=@{}
    foreach($process in $processes){
        $w=Read-ManagedProcessWitness $process
        if(-not $w.WindowReady -or $w.StartUtcTicks -le 0 -or $starts.ContainsKey([int]$w.Pid)){
            Refuse-ManagedJournal 'READONLY_PROCESS_WITNESS_REFUSED'
        }
        $starts[[int]$w.Pid]=[long]$w.StartUtcTicks
    }
    $starts
}
function Confirm-ManagedReadOnlyRoster($Start,$End,$Journal,$Rows,[int]$ExpectedPid,[int]$PeerPid,
    [hashtable]$ProcessStarts,[hashtable]$FinalProcessStarts) {
    Assert-ManagedUnchanged $Start $End
    if($ExpectedPid -le 0 -or $PeerPid -le 0 -or $ExpectedPid -eq $PeerPid -or
       $Journal.Status -cne 'NATIVE_JOURNAL_OBSERVED' -or $Journal.Operations.Count -ne 0 -or
       $Journal.Journal -ne $Start.Journal -or $Journal.CT -ne $Start.CT -or
       $Journal.BaseCT -ne $Journal.CT -or $Journal.PrefixCount -ne $Journal.Journal -or
       $Start.OtherSessions -ne 0 -or $End.OtherSessions -ne 0 -or
       $Start.OwnSessions -lt 1 -or $Start.OwnSessions -gt 32 -or
       $Start.PeerSessions -lt 1 -or $Start.PeerSessions -gt 32 -or
       $Start.OwnSessions -ne $End.OwnSessions -or $Start.PeerSessions -ne $End.PeerSessions -or
       $Rows.Count -ne ($Start.OwnSessions+$Start.PeerSessions) -or
       $ProcessStarts.Count -ne 2 -or $FinalProcessStarts.Count -ne 2){
        Refuse-ManagedJournal 'READONLY_ROSTER_CHECKPOINT_OR_COUNT_REFUSED'
    }
    foreach($clientPid in @($ExpectedPid,$PeerPid)){
        if(-not $ProcessStarts.ContainsKey($clientPid) -or -not $FinalProcessStarts.ContainsKey($clientPid) -or
           $ProcessStarts[$clientPid] -le 0 -or $ProcessStarts[$clientPid] -ne $FinalProcessStarts[$clientPid]){
            Refuse-ManagedJournal 'READONLY_PROCESS_START_CHANGED'
        }
    }
    $seen=[Collections.Generic.HashSet[int]]::new()
    $principal=$null
    foreach($row in $Rows){
        if(($row.ProcessId -isnot [int] -and $row.ProcessId -isnot [long]) -or
           ($row.SessionId -isnot [int] -and $row.SessionId -isnot [long]) -or
           $row.LoginUtcTicks -isnot [long] -or $row.HostExact -isnot [bool] -or
           $row.ProcessId -notin @($ExpectedPid,$PeerPid) -or $row.SessionId -le 0 -or
           $row.SessionId -gt 32767 -or -not $seen.Add([int]$row.SessionId) -or
           -not $row.HostExact -or $row.LoginUtcTicks -lt $ProcessStarts[[int]$row.ProcessId]){
            Refuse-ManagedJournal 'READONLY_NATIVE_SESSION_IDENTITY_REFUSED'
        }
        $login=ConvertTo-ManagedJournalHash $row.PrincipalSha256
        $expected=ConvertTo-ManagedJournalHash $row.OriginalPrincipalSha256
        if($login -cne $expected -or ($null -ne $principal -and $login -cne $principal)){
            Refuse-ManagedJournal 'READONLY_NATIVE_PRINCIPAL_MISMATCH'
        }
        $principal=$login
    }
    $participants=@(foreach($clientPid in @($ExpectedPid,$PeerPid)|Sort-Object){
        $sessions=@($Rows|Where-Object {$_.ProcessId -eq $clientPid}|Sort-Object SessionId)
        $expectedCount=if($clientPid -eq $ExpectedPid){$Start.OwnSessions}else{$Start.PeerSessions}
        if($sessions.Count -ne $expectedCount){Refuse-ManagedJournal 'READONLY_PID_SESSION_COUNT_MISMATCH'}
        [pscustomobject]@{processId=[int]$clientPid;processStartUtcTicks=[long]$ProcessStarts[$clientPid];principalSha256=$principal
            nativeSessions=@($sessions|ForEach-Object {[pscustomobject]@{sessionId=[int]$_.SessionId;loginUtcTicks=[long]$_.LoginUtcTicks}})}
    })
    # DMV rows are a bounded observation, not a continuous lease or native PASS.
    [pscustomobject]@{Status='NATIVE_READONLY_SESSION_ROSTER_OBSERVED';ExecutionAllowed=$false;CurrentPass=$false
        Journal=[long]$Journal.Journal;CT=[long]$Journal.CT;TrackingBegin=[long]$Journal.TrackingBegin
        JournalObject=[int]$Journal.JournalObject;Participants=$participants}
}
# App.Checks children on an independent reviewed desktop are NOT stock product
# windows. Astra's Job/window proof is separate; map only exact local PIDs,
# binary pin and starts here, before/after the same native observation.
function Get-ManagedCheckPairStarts([int]$A,[int]$B,[string]$Exe,[string]$Sha,[long]$ATicks,[long]$BTicks) {
    $null=Confirm-ManagedCheckClientHost ([Environment]::MachineName)
    if($A -le 0 -or $B -le 0 -or $A -eq $B -or
       $ATicks -le 0 -or $BTicks -le 0 -or ![IO.Path]::IsPathFullyQualified($Exe) -or
       [IO.Path]::GetFileName($Exe) -cne 'GmcSmeta.App.Checks.exe'){Refuse-ManagedJournal 'CHECK_PAIR_IDENTITY_REFUSED'}
    $file=Get-Item -LiteralPath $Exe -ErrorAction Stop
    if($file.PSIsContainer -or $file.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
       (ConvertTo-ManagedJournalHash (Get-FileHash -LiteralPath $Exe -Algorithm SHA256).Hash) -cne
       (ConvertTo-ManagedJournalHash $Sha)){Refuse-ManagedJournal 'CHECK_PAIR_EXE_REFUSED'}
    $processes=@(Get-ManagedLocalApps);Assert-ManagedProcessSet $processes @($A,$B)
    $starts=@{}
    foreach($process in $processes){
        $w=Read-ManagedProcessWitness $process;$procId=[int]$w.Pid
        $expected=if($procId -eq $A){$ATicks}else{$BTicks}
        if($w.ExecutablePath -ine $file.FullName -or $w.StartUtcTicks -ne $expected){
            Refuse-ManagedJournal 'CHECK_PAIR_PROCESS_REFUSED'
        }
        $starts[$procId]=[long]$w.StartUtcTicks
    }
    $starts
}
function Confirm-ManagedCheckPhase($Phase,[int]$ExpectedPid,[int]$PeerPid,[bool]$IncludeRoster,
    [string]$CheckExe,[string]$CheckExeSha256,[long]$ExpectedStartUtcTicks,[long]$PeerStartUtcTicks,
    [Nullable[long]]$BaselineCT,$Owner) {
    # ARMED is a real two-client startup-native snapshot before target
    # selection. It uses the same independent inner roster oracle.
    if($Phase -cnotin @('checkpoint','armed','mounted','observed','closed')){Refuse-ManagedJournal 'INVALID_CHECK_PHASE'}
    $outer=$Phase -cin @('checkpoint','closed')
    if(($Phase -ceq 'checkpoint') -ne ($null -eq $BaselineCT)){Refuse-ManagedJournal 'PHASE_BASELINE_REQUIRED'}
    $null=Confirm-ManagedNativeOwnerDescriptor $Owner
    if($outer){
        if($ExpectedPid -ne 0 -or $PeerPid -ne 0 -or $IncludeRoster -or $CheckExe -or $CheckExeSha256 -or
           $ExpectedStartUtcTicks -or $PeerStartUtcTicks){Refuse-ManagedJournal 'OUTER_ZERO_CLIENT_REQUIRED'}
    } elseif($ExpectedPid -le 0 -or $PeerPid -le 0 -or $ExpectedPid -eq $PeerPid -or
             !$CheckExe -or !$CheckExeSha256 -or $ExpectedStartUtcTicks -le 0 -or $PeerStartUtcTicks -le 0){
        Refuse-ManagedJournal 'INNER_EXACT_CHECK_PAIR_REQUIRED'
    }
    [bool]$outer
}
function Confirm-ManagedCheckPhaseReadOnly($Phase,$Start,$End,$Journal) {
    if($Phase -cnotin @('checkpoint','armed','mounted','observed','closed')){Refuse-ManagedJournal 'INVALID_CHECK_PHASE'}
    if($Journal.Status -cne 'NATIVE_JOURNAL_OBSERVED' -or $Journal.Operations.Count -ne 0 -or
       $Journal.BaseCT -ne $Journal.CT -or $Journal.PrefixCount -ne $Journal.Journal -or
       $Start.OtherSessions -ne 0 -or $End.OtherSessions -ne 0){Refuse-ManagedJournal 'PHASE_READONLY_DRIFT'}
    if($Phase -in @('checkpoint','closed') -and
       ($Start.OwnSessions -ne 0 -or $Start.PeerSessions -ne 0 -or
        $End.OwnSessions -ne 0 -or $End.PeerSessions -ne 0)){Refuse-ManagedJournal 'OUTER_NATIVE_ZERO_CLIENT_REQUIRED'}
}
# The caller supplies the exact authenticated owner descriptor from the managed
# plan. Native rows, NOT fields in that descriptor, produce the four hashes.
function ConvertTo-ManagedNativeIds($Values,[int]$Cap) {
    $out=[Collections.Generic.List[long]]::new()
    $prior=0L
    foreach($value in @($Values)) {
        if(($value -isnot [int] -and $value -isnot [long]) -or [long]$value -le $prior -or $out.Count -ge $Cap){
            Refuse-ManagedJournal 'OWNER_ID_ROSTER_REFUSED'
        }
        $prior=[long]$value;$out.Add($prior)
    }
    if($out.Count -eq 0){Refuse-ManagedJournal 'OWNER_ID_ROSTER_REFUSED'}
    ,$out.ToArray()
}
function Confirm-ManagedNativeOwnerDescriptor($Owner) {
    if($null -eq $Owner -or ($Owner.objectId -isnot [int] -and $Owner.objectId -isnot [long]) -or
       $Owner.objectId -le 0 -or $Owner.kind -isnot [string] -or $Owner.kind -cnotmatch '^[A-Za-z0-9_.:-]{1,96}$' -or
       $Owner.synthetic -isnot [bool]){Refuse-ManagedJournal 'OWNER_DESCRIPTOR_REFUSED'}
    if($Owner.synthetic){
        if($Owner.namespace -cne 'gmc-managed-qa' -or $Owner.fixtureId -isnot [string] -or
           $Owner.fixtureId -cnotmatch '^[a-f0-9]{32}$' -or $Owner.fixtureId -match '^0{32}$' -or
           $Owner.ownerMarker -cne ('GMC-QA-MANAGED-'+$Owner.fixtureId)){Refuse-ManagedJournal 'OWNER_NAMESPACE_REFUSED'}
    } elseif($Owner.namespace -cne 'existing-read-only' -or $null -ne $Owner.fixtureId -or $null -ne $Owner.ownerMarker){
        Refuse-ManagedJournal 'OWNER_NAMESPACE_REFUSED'
    }
    [pscustomobject]@{ObjectId=[long]$Owner.objectId;Kind=$Owner.kind;Namespace=$Owner.namespace
        Synthetic=$Owner.synthetic;FixtureId=$Owner.fixtureId;Marker=$Owner.ownerMarker
        Documents=ConvertTo-ManagedNativeIds $Owner.documentIds 32
        Systems=ConvertTo-ManagedNativeIds $Owner.systemIds 10000
        Positions=ConvertTo-ManagedNativeIds $Owner.positionIds 10000}
}
function Confirm-ManagedNativeOwnerRoster($Owner,$Documents,$Systems,$Positions) {
    $native=@{Documents=$Documents;Systems=$Systems;Positions=$Positions}
    foreach($name in @('Documents','Systems','Positions')){
        $a=@($Owner.$name);$b=@($native[$name])
        if($a.Count -ne $b.Count -or ($a -join ',') -cne ($b -join ',')){Refuse-ManagedJournal 'NATIVE_OWNER_ROSTER_CHANGED'}
    }
}
function Get-ManagedNativeDigest($Value) {
    $json=ConvertTo-Json -InputObject $Value -Depth 15 -Compress
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($json))).ToLowerInvariant()
}
function Add-ManagedOwnerParameters($Command,$Owner) {
    $Command.Parameters.Add('@objectId',[Data.SqlDbType]::BigInt).Value=$Owner.ObjectId
    $Command.Parameters.Add('@kind',[Data.SqlDbType]::NVarChar,96).Value=$Owner.Kind
    $Command.Parameters.Add('@marker',[Data.SqlDbType]::NVarChar,96).Value=if($null -eq $Owner.Marker){[DBNull]::Value}else{$Owner.Marker}
    $Command.Parameters.Add('@docs',[Data.SqlDbType]::NVarChar,-1).Value=ConvertTo-Json -InputObject @($Owner.Documents) -Compress
}
function Read-ManagedOwnerRosterInSnapshot($Connection,$Transaction,$Owner) {
    $command=$Connection.CreateCommand();$command.Transaction=$Transaction;$command.CommandTimeout=10;$reader=$null
    try {
        $command.CommandText=@'
SELECT COUNT_BIG(*) FROM dbo.objects o WHERE o.id=@objectId AND
 (@marker IS NULL OR o.name COLLATE Latin1_General_100_BIN2=@marker COLLATE Latin1_General_100_BIN2);
SELECT c.id FROM dbo.contracts c WHERE c.object_id=@objectId AND c.kind COLLATE Latin1_General_100_BIN2=@kind COLLATE Latin1_General_100_BIN2
 AND c.id IN(SELECT CONVERT(bigint,[value]) FROM OPENJSON(@docs)) ORDER BY c.id;
SELECT s.id FROM dbo.systems s JOIN dbo.contracts c ON c.id=s.contract_id
 WHERE c.object_id=@objectId AND c.id IN(SELECT CONVERT(bigint,[value]) FROM OPENJSON(@docs)) ORDER BY s.id;
SELECT p.id FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id JOIN dbo.contracts c ON c.id=s.contract_id
 WHERE c.object_id=@objectId AND c.id IN(SELECT CONVERT(bigint,[value]) FROM OPENJSON(@docs)) ORDER BY p.id;
'@
        Add-ManagedOwnerParameters $command $Owner
        $reader=$command.ExecuteReader()
        if(!$reader.Read() -or $reader.GetInt64(0) -ne 1 -or $reader.Read()){Refuse-ManagedJournal 'NATIVE_OWNER_IDENTITY_REFUSED'}
        $lists=[Collections.Generic.List[object]]::new()
        foreach($cap in @(32,10000,10000)){
            if(!$reader.NextResult() -or $reader.FieldCount -ne 1){Refuse-ManagedJournal 'NATIVE_OWNER_ROSTER_MISSING'}
            $ids=[Collections.Generic.List[long]]::new();$prior=0L
            while($reader.Read()){
                if($reader.IsDBNull(0) -or $ids.Count -ge $cap){Refuse-ManagedJournal 'NATIVE_OWNER_ROSTER_BOUNDED_OR_NULL'}
                $id=[long]$reader.GetValue(0)
                if($id -le $prior){Refuse-ManagedJournal 'NATIVE_OWNER_ROSTER_NOT_UNIQUE'}
                $prior=$id;$ids.Add($id)
            }
            $lists.Add($ids.ToArray())
        }
        if($reader.NextResult()){Refuse-ManagedJournal 'UNEXPECTED_NATIVE_OWNER_RESULT'}
        Confirm-ManagedNativeOwnerRoster $Owner $lists[0] $lists[1] $lists[2]
    }finally{if($reader){$reader.Dispose()};$command.Dispose()}
}
# Every protected business table from the same compiled guard inventory. The
# existing MigrationValueHash frames native bytes in exact primary-key order.
function Read-ManagedBusinessSchema($Connection,$Transaction,$Core) {
    $predicate=Read-ManagedCoreLiteral $Core 'GmcSmeta.Core.Db.SqlWriteProtocolSchema' 'BusinessTablePredicate'
    $command=$Connection.CreateCommand();$command.Transaction=$Transaction;$command.CommandTimeout=10;$reader=$null
    $tables=[ordered]@{}
    try {
        $command.CommandText=@"
SELECT t.name,c.column_id,c.name,TYPE_NAME(c.system_type_id),c.max_length,c.precision,c.scale,
 c.is_nullable,c.is_computed,c.collation_name,c.user_type_id,t.object_id,COALESCE(k.key_ordinal,0)
FROM sys.tables t JOIN sys.columns c ON c.object_id=t.object_id
LEFT JOIN sys.indexes pk ON pk.object_id=t.object_id AND pk.is_primary_key=1
LEFT JOIN sys.index_columns k ON k.object_id=pk.object_id AND k.index_id=pk.index_id AND k.column_id=c.column_id
WHERE ($predicate) ORDER BY t.name COLLATE Latin1_General_100_BIN2,c.column_id;
"@
        $reader=$command.ExecuteReader()
        $allowed=@('bigint','int','smallint','tinyint','bit','decimal','numeric','money','smallmoney','float','real',
          'date','time','datetime','datetime2','smalldatetime','datetimeoffset','char','varchar','nchar','nvarchar',
          'binary','varbinary','timestamp','rowversion','uniqueidentifier')
        while($reader.Read()){
            $table=$reader.GetString(0);$column=$reader.GetString(2);$type=$reader.GetString(3)
            if($table -cnotmatch '^[A-Za-z_][A-Za-z0-9_]{0,127}$' -or $column -cnotmatch '^[A-Za-z_][A-Za-z0-9_]{0,127}$' -or
               $type -cnotin $allowed){Refuse-ManagedJournal 'BUSINESS_SCHEMA_UNSUPPORTED'}
            if(!$tables.Contains($table)){
                if($tables.Count -ge 128){Refuse-ManagedJournal 'BUSINESS_SCHEMA_BOUNDED'}
                $tables.Add($table,[Collections.Generic.List[object]]::new())
            }
            $cols=$tables[$table]
            if($cols.Count -ge 256 -or ($cols.Count -gt 0 -and $reader.GetInt32(1) -le $cols[$cols.Count-1].Ordinal)){
                Refuse-ManagedJournal 'BUSINESS_SCHEMA_AMBIGUOUS'
            }
            $cols.Add([pscustomobject][ordered]@{Ordinal=$reader.GetInt32(1);Name=$column;Type=$type
                MaxLength=[int]$reader.GetValue(4);Precision=[int]$reader.GetValue(5);Scale=[int]$reader.GetValue(6)
                Nullable=$reader.GetBoolean(7);Computed=$reader.GetBoolean(8)
                Collation=if($reader.IsDBNull(9)){$null}else{$reader.GetString(9)}
                UserTypeId=$reader.GetInt32(10);ObjectId=$reader.GetInt32(11);KeyOrder=[int]$reader.GetValue(12)})
        }
        if($reader.NextResult() -or $tables.Count -eq 0){Refuse-ManagedJournal 'BUSINESS_SCHEMA_MISSING'}
        foreach($name in @('objects','contracts','systems','positions','procurement')){
            if(!$tables.Contains($name)){Refuse-ManagedJournal 'NATIVE_OWNER_TABLE_MISSING'}
        }
        $tables
    }finally{if($reader){$reader.Dispose()};$command.Dispose()}
}
function Read-ManagedBusinessTableDigest($Connection,$Transaction,$Core,[string]$Table,$Columns,[string]$Where,$Owner,$Budget) {
    # Table/column identifiers come solely from validated sys catalog; WHERE is
    # a constant at the call site. IDs and marker are bound parameters.
    $command=$Connection.CreateCommand();$command.Transaction=$Transaction;$command.CommandTimeout=30
    $reader=$null;$hash=$null
    try{
        $ordered=@($Columns|Where-Object {$_.KeyOrder -gt 0}|Sort-Object KeyOrder)
        if($ordered.Count -eq 0 -or ($ordered.KeyOrder -join ',') -cne ((1..$ordered.Count) -join ',')){
            Refuse-ManagedJournal 'BUSINESS_PRIMARY_KEY_MISSING'
        }
        $parts=@(foreach($c in $Columns){"CONVERT(varbinary(max),t.[$($c.Name)])"})
        $sizes=@(foreach($c in $Columns){"COALESCE(CONVERT(bigint,DATALENGTH(t.[$($c.Name)])),0)"})
        $order=@($ordered|ForEach-Object {"t.[$($_.Name)]"}) -join ','
        $source="FROM dbo.[$Table] t"+$(if($Where){" WHERE "+$Where}else{""})
        $partSql=$parts -join ',';$sizeSql=$sizes -join '+'
        $command.CommandText=@"
DECLARE @cnt bigint,@bytes bigint;
SELECT @cnt=COUNT_BIG(*),@bytes=COALESCE(SUM($sizeSql),0) $source;
IF @cnt>@maxRows OR @bytes>@maxBytes THROW 51000,'Managed business witness budget exceeded',1;
SELECT @cnt,@bytes;
SELECT $partSql $source ORDER BY $order;
"@
        Add-ManagedOwnerParameters $command $Owner
        $command.Parameters.Add('@maxRows',[Data.SqlDbType]::BigInt).Value=[long]$Budget.Rows
        $command.Parameters.Add('@maxBytes',[Data.SqlDbType]::BigInt).Value=[long]$Budget.Bytes
        $reader=$command.ExecuteReader([Data.CommandBehavior]::SequentialAccess)
        if(!$reader.Read() -or $reader.FieldCount -ne 2){Refuse-ManagedJournal 'BUSINESS_TABLE_WITNESS_MISSING'}
        $count=$reader.GetInt64(0);$bytes=$reader.GetInt64(1)
        if($count -lt 0 -or $bytes -lt 0 -or $count -gt $Budget.Rows -or $bytes -gt $Budget.Bytes -or
           $reader.Read() -or !$reader.NextResult() -or $reader.FieldCount -ne $Columns.Count){
            Refuse-ManagedJournal 'BUSINESS_TABLE_WITNESS_REFUSED'
        }
        # Actual existing raw migration witness codec (length-framed NULL and
        # exact SQL-native binary values), reused from the loaded reviewed Core.
        $hash=[Activator]::CreateInstance($Core.GetType('GmcSmeta.Core.Db.MigrationValueHash',$true))
        $rows=0L;$readBytes=0L
        while($reader.Read()){
            if($rows -ge $count){Refuse-ManagedJournal 'BUSINESS_TABLE_ROW_COUNT_DRIFT'}
            for($i=0;$i -lt $Columns.Count;$i++){
                if($reader.IsDBNull($i)){$hash.Append($null)}else{
                    $raw=[byte[]]$reader.GetValue($i);$readBytes+=$raw.LongLength
                    if($readBytes -gt $Budget.Bytes){Refuse-ManagedJournal 'BUSINESS_TABLE_BYTE_BUDGET'}
                    $hash.Append($raw)
                }
            }
            $rows++
        }
        if($rows -ne $count -or $reader.NextResult()){Refuse-ManagedJournal 'BUSINESS_TABLE_ROW_COUNT_DRIFT'}
        $digest=ConvertTo-ManagedJournalHash $hash.Finish()
        $Budget.Rows-=$count;$Budget.Bytes-=$readBytes
        [pscustomobject][ordered]@{Table=$Table;SchemaSha256=Get-ManagedNativeDigest ($Columns.ToArray())
            RowCount=$count;RawBytes=$readBytes;RowsSha256=$digest}
    }finally{if($reader){$reader.Dispose()};if($hash){$hash.Dispose()};$command.Dispose()}
}
function Read-ManagedOwnerCollateralInSnapshot($Connection,$Transaction,$Core,$Owner) {
    $o=Confirm-ManagedNativeOwnerDescriptor $Owner
    Read-ManagedOwnerRosterInSnapshot $Connection $Transaction $o
    $tables=Read-ManagedBusinessSchema $Connection $Transaction $Core
    $budget=@{Rows=100000L;Bytes=268435456L}
    $elapsed=[Diagnostics.Stopwatch]::StartNew()
    $all=[Collections.Generic.List[object]]::new()
    foreach($name in $tables.Keys){
        if($elapsed.Elapsed.TotalSeconds -gt 60){Refuse-ManagedJournal 'BUSINESS_WITNESS_TIME_BOUNDED'}
        $all.Add((Read-ManagedBusinessTableDigest $Connection $Transaction $Core $name $tables[$name] '' $o $budget))
    }
    $ownerRows=[Collections.Generic.List[object]]::new();$targetRows=[Collections.Generic.List[object]]::new()
    $doc='t.id IN(SELECT CONVERT(bigint,[value]) FROM OPENJSON(@docs)) AND t.object_id=@objectId'
    $system='t.contract_id IN(SELECT CONVERT(bigint,[value]) FROM OPENJSON(@docs))'
    $position='EXISTS(SELECT 1 FROM dbo.systems s WHERE s.id=t.system_id AND s.contract_id IN(SELECT CONVERT(bigint,[value]) FROM OPENJSON(@docs)))'
    $procurement='EXISTS(SELECT 1 FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=t.position_id AND s.contract_id IN(SELECT CONVERT(bigint,[value]) FROM OPENJSON(@docs)))'
    $scoped=@{Rows=100000L;Bytes=134217728L}
    $ownerRows.Add((Read-ManagedBusinessTableDigest $Connection $Transaction $Core 'objects' $tables['objects'] 't.id=@objectId' $o $scoped))
    $ownerRows.Add((Read-ManagedBusinessTableDigest $Connection $Transaction $Core 'contracts' $tables['contracts'] $doc $o $scoped))
    $ownerRows.Add((Read-ManagedBusinessTableDigest $Connection $Transaction $Core 'systems' $tables['systems'] $system $o $scoped))
    $targetRows.Add((Read-ManagedBusinessTableDigest $Connection $Transaction $Core 'positions' $tables['positions'] $position $o $scoped))
    $targetRows.Add((Read-ManagedBusinessTableDigest $Connection $Transaction $Core 'procurement' $tables['procurement'] $procurement $o $scoped))
    if($ownerRows[0].RowCount -ne 1 -or $ownerRows[1].RowCount -ne $o.Documents.Count -or
       $ownerRows[2].RowCount -ne $o.Systems.Count -or $targetRows[0].RowCount -ne $o.Positions.Count){
        Refuse-ManagedJournal 'OWNER_WITNESS_ROSTER_CHANGED'
    }
    # The read-only collateral hash intentionally covers ALL business tables,
    # including target rows; stronger than a disjoint complement, explicitly
    # unsuitable for claiming a mutating case's independent collateral.
    [pscustomobject]@{Status='NATIVE_READONLY_OWNER_OBSERVED';ExecutionAllowed=$false;CurrentPass=$false
        OwnerNamespaceProofSha256=Get-ManagedNativeDigest @('gmc-managed-owner-native-v1',$o,$ownerRows[0].RowsSha256)
        OwnerFingerprintSha256=Get-ManagedNativeDigest ($ownerRows.ToArray())
        TargetRowsSha256=Get-ManagedNativeDigest ($targetRows.ToArray())
        CollateralSha256=Get-ManagedNativeDigest ($all.ToArray())
        BusinessTableCount=$all.Count;Complete=$true}
}

function Read-ManagedJournalWindow($Profile,$Core,[int]$ExpectedPid,
    [Nullable[long]]$BaselineCT=$null,[Nullable[long]]$BaselineJournal=$null,
    [string]$BaselinePrefixSha256='', [int]$PeerPid=0, [switch]$IncludeReadOnlyRoster,
    [ValidateSet('','checkpoint','armed','mounted','observed','closed')][string]$ManagedCheckPhase='',
    [string]$CheckExe='', [string]$CheckExeSha256='', [long]$ExpectedStartUtcTicks=0, [long]$PeerStartUtcTicks=0, $Owner=$null) {
    # Caller supplies artifacts already verified by reviewed warm admission.
    $phase=$ManagedCheckPhase -ne ''; $outer=$false
    $clientMachine=[Environment]::MachineName
    $remoteCheck=$false
    if($phase){
        $remoteCheck=Confirm-ManagedCheckClientHost $clientMachine
        $outer=Confirm-ManagedCheckPhase $ManagedCheckPhase $ExpectedPid $PeerPid ([bool]$IncludeReadOnlyRoster) $CheckExe $CheckExeSha256 $ExpectedStartUtcTicks $PeerStartUtcTicks $BaselineCT $Owner
        if($outer){Assert-ManagedProcessSet @(Get-ManagedLocalApps) @()}else{$IncludeReadOnlyRoster=$true}
    } elseif($null -ne $Owner -or $CheckExe -or $CheckExeSha256 -or $ExpectedStartUtcTicks -or $PeerStartUtcTicks){
        Refuse-ManagedJournal 'EXPLICIT_CHECK_PHASE_REQUIRED'
    }
    if(($ExpectedPid -lt 0 -or ($ExpectedPid -eq 0 -and !$outer)) -or $PeerPid -lt 0 -or ($PeerPid -gt 0 -and $PeerPid -eq $ExpectedPid) -or -not (Get-Command Read-ManagedNative -ErrorAction SilentlyContinue) -or
       -not (Get-Command Assert-ManagedConnection -ErrorAction SilentlyContinue) -or
       -not (Get-Command Set-ManagedGuardTransport -ErrorAction SilentlyContinue)){Refuse-ManagedJournal 'REVIEWED_WARM_API_REQUIRED'}
    $processStarts=$null
    $remoteRoster=[bool]($IncludeReadOnlyRoster -and $remoteCheck)
    if($IncludeReadOnlyRoster){
        $processStarts=if($phase){Get-ManagedCheckPairStarts $ExpectedPid $PeerPid $CheckExe $CheckExeSha256 $ExpectedStartUtcTicks $PeerStartUtcTicks}else{Get-ManagedReadOnlyProcessStarts $ExpectedPid $PeerPid}
    }
    if($null -ne $BaselineCT -and ($BaselineCT -lt 0 -or $null -eq $BaselineJournal -or $BaselineJournal -lt 0)){
        Refuse-ManagedJournal 'BASELINE_REQUIRED'
    }
    if($null -eq $BaselineCT -and ($null -ne $BaselineJournal -or $BaselinePrefixSha256)){
        Refuse-ManagedJournal 'BASELINE_REQUIRED'
    }
    if($null -ne $BaselineCT){$null=ConvertTo-ManagedJournalHash $BaselinePrefixSha256}
    $before=Read-ManagedNative $Profile $Core $ExpectedPid $PeerPid
    $builder=[Microsoft.Data.SqlClient.SqlConnectionStringBuilder]::new($Profile.ConnectionString)
    Assert-ManagedConnection $builder $clientMachine
    Set-ManagedGuardTransport $builder
    $conn=[Microsoft.Data.SqlClient.SqlConnection]::new($builder.ConnectionString)
    $tx=$null;$cmd=$null;$reader=$null;$ownerObservation=$null
    $loginZone=$null;$serverNow=$null
    try {
        $conn.Open();$tx=$conn.BeginTransaction([Data.IsolationLevel]::Snapshot)
        $cmd=$conn.CreateCommand();$cmd.Transaction=$tx;$cmd.CommandTimeout=30
        $cmd.CommandText=@'
DECLARE @ct bigint=CHANGE_TRACKING_CURRENT_VERSION(),
        @obj int=OBJECT_ID(N'dbo.gmc_write_operations',N'U'),
        @floor bigint=CHANGE_TRACKING_MIN_VALID_VERSION(OBJECT_ID(N'dbo.gmc_write_operations',N'U'));
DECLARE @journal bigint,@journalBytes bigint;
SELECT @journal=COUNT_BIG(*),@journalBytes=COALESCE(SUM(COALESCE(DATALENGTH(receipt),0)+COALESCE(DATALENGTH(notification),0)+COALESCE(DATALENGTH(generated_identity),0)),0)
FROM dbo.gmc_write_operations;
-- Bounded proof budget, not a journal reset. Larger history requires reviewed incremental proof.
IF @journal>100000 OR @journalBytes>268435456
 THROW 51000,'Managed journal observation budget exceeded',1;
DECLARE @base bigint=COALESCE(@baseline,@ct);
IF @ct IS NULL OR @obj IS NULL OR @floor IS NULL OR @base<@floor OR @base>@ct
 THROW 51000,'Managed journal checkpoint unavailable',1;
SELECT CONVERT(nvarchar(128),@@SERVERNAME),DB_NAME(),DB_ID(),rs.database_guid,
 r.deployment_id,r.epoch,r.contract_version,p.epoch,p.protocol_version,
 @ct,ct.begin_version,ct.object_id,@journal,
 @floor,@base,
 (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations o
  WHERE NOT EXISTS(SELECT 1 FROM CHANGETABLE(CHANGES dbo.gmc_write_operations,@base) d WHERE d.operation_id=o.operation_id)),
 CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((
  SELECT o.operation_id,o.client_session_id,CONVERT(varchar(64),o.request_hash,2) AS request_sha,
    o.receipt_version,o.outcome,DATALENGTH(o.receipt) AS receipt_bytes,
    CONVERT(varchar(64),HASHBYTES('SHA2_256',o.receipt),2) AS receipt_sha,
    DATALENGTH(o.notification) AS notification_bytes,
    CONVERT(varchar(64),HASHBYTES('SHA2_256',o.notification),2) AS notification_sha,
    DATALENGTH(o.generated_identity) AS generated_bytes,
    CONVERT(varchar(64),HASHBYTES('SHA2_256',o.generated_identity),2) AS generated_sha,
    CONVERT(nvarchar(33),o.created_at,126) AS created_at
  FROM dbo.gmc_write_operations o
  WHERE NOT EXISTS(SELECT 1 FROM CHANGETABLE(CHANGES dbo.gmc_write_operations,@base) d WHERE d.operation_id=o.operation_id)
  ORDER BY o.operation_id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2)
FROM dbo.gmc_write_runtime r JOIN dbo.gmc_write_protocol p ON p.id=r.id
JOIN sys.database_recovery_status rs ON rs.database_id=DB_ID()
JOIN sys.change_tracking_tables ct ON ct.object_id=p.journal_table_object_id AND ct.begin_version=p.journal_tracking_begin_version
WHERE r.id=1 AND ct.object_id=@obj;
SELECT TOP(101) d.operation_id,o.client_session_id,d.SYS_CHANGE_VERSION,d.SYS_CHANGE_OPERATION,
 CONVERT(varchar(64),o.request_hash,2),o.receipt_version,o.outcome,
 DATALENGTH(o.receipt),CONVERT(varchar(64),HASHBYTES('SHA2_256',o.receipt),2),
 DATALENGTH(o.notification),CONVERT(varchar(64),HASHBYTES('SHA2_256',o.notification),2),
 DATALENGTH(o.generated_identity),CONVERT(varchar(64),HASHBYTES('SHA2_256',o.generated_identity),2)
FROM CHANGETABLE(CHANGES dbo.gmc_write_operations,@base) d
LEFT JOIN dbo.gmc_write_operations o ON o.operation_id=d.operation_id
ORDER BY d.SYS_CHANGE_VERSION,d.operation_id;
-- Remote App.Checks sessions use the exact SQL server time zone identifier.
-- Dynamic SELECT keeps the same-host PC1 route independent of SQL 2022's
-- CURRENT_TIMEZONE_ID function. Unsupported remote servers fail closed.
IF @remoteRoster=1
 BEGIN
  BEGIN TRY
   EXEC sys.sp_executesql N'SELECT CONVERT(nvarchar(128),CURRENT_TIMEZONE_ID()),SYSDATETIMEOFFSET();';
  END TRY
  BEGIN CATCH
   -- SQL Server before 2022: explicit missing witness, never guess a zone.
   IF ERROR_NUMBER()<>195 THROW;
   SELECT CONVERT(nvarchar(128),NULL),CONVERT(datetimeoffset,NULL);
  END CATCH;
 END;
-- Optional local-client shared-reader roster in this same bounded observation.
-- Never return raw login_name or ORIGINAL_LOGIN() to the process/log.
IF @includeRoster=1
 SELECT TOP(65) session_id,host_process_id,login_time,
  CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),login_name)),2),
  CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),ORIGINAL_LOGIN())),2),
  CASE WHEN ISNULL(host_name,N'') COLLATE Latin1_General_100_BIN2=@clientHost COLLATE Latin1_General_100_BIN2 THEN 1 ELSE 0 END
 FROM sys.dm_exec_sessions WHERE is_user_process=1 AND database_id=DB_ID() AND session_id<>@@SPID
 ORDER BY host_process_id,session_id;
'@
        $cmd.Parameters.Add('@baseline',[Data.SqlDbType]::BigInt).Value=if($null -eq $BaselineCT){[DBNull]::Value}else{[long]$BaselineCT}
        $cmd.Parameters.Add('@includeRoster',[Data.SqlDbType]::Bit).Value=[bool]$IncludeReadOnlyRoster
        $cmd.Parameters.Add('@remoteRoster',[Data.SqlDbType]::Bit).Value=$remoteRoster
        $cmd.Parameters.Add('@clientHost',[Data.SqlDbType]::NVarChar,128).Value=$clientMachine
        $reader=$cmd.ExecuteReader()
        if(-not $reader.Read() -or $reader.FieldCount -ne 17){Refuse-ManagedJournal 'NATIVE_SHAPE_REFUSED'}
        $epoch=[Guid]::ParseExact($Profile.Epoch,'N')
        # Native identity repeated in the exact journal snapshot; warm API
        # independently checks compiled predicates, permissions and sessions.
        if($reader.GetString(0) -ine 'WIN-PJILKU9M5U1' -or
           $reader.GetString(1) -cne 'GmcSmetaPilot_Test_Home_20261224_153318' -or
           ([int]$reader.GetValue(2)) -ne 193 -or $reader.GetGuid(3) -ne [Guid]'8e351f6a-2b90-4dc4-be79-558d3593a4b7' -or
           $reader.GetString(4) -cne $Profile.Deployment -or $reader.GetGuid(5) -ne $epoch -or
           ([int]$reader.GetValue(6)) -ne 1 -or $reader.GetGuid(7) -ne $epoch -or ([int]$reader.GetValue(8)) -ne 2){
            Refuse-ManagedJournal 'EXACT_NATIVE_TARGET_REFUSED'
        }
        $native=[pscustomobject]@{CT=$reader.GetInt64(9);TrackingBegin=$reader.GetInt64(10)
            JournalObject=[int]$reader.GetValue(11);Journal=$reader.GetInt64(12);MinValidCT=$reader.GetInt64(13)
            BaseCT=$reader.GetInt64(14);PrefixCount=$reader.GetInt64(15);PrefixSha256=$reader.GetString(16)}
        if($reader.Read() -or -not $reader.NextResult() -or $reader.FieldCount -ne 13){Refuse-ManagedJournal 'NATIVE_SHAPE_REFUSED'}
        $rows=[Collections.Generic.List[object]]::new()
        while($reader.Read()){
            if($rows.Count -ge 100 -or $reader.IsDBNull(1) -or $reader.IsDBNull(4) -or $reader.IsDBNull(5) -or $reader.IsDBNull(6)){Refuse-ManagedJournal 'UNKNOWN_OR_OVERSIZED_DELTA'}
            $rows.Add([pscustomobject]@{OperationId=$reader.GetGuid(0).ToString('N');SessionId=$reader.GetGuid(1).ToString('N')
                CT=$reader.GetInt64(2);Change=$reader.GetString(3);RequestSha256=$reader.GetString(4).ToLowerInvariant()
                ReceiptVersion=[int]$reader.GetValue(5);Outcome=$reader.GetByte(6)
                ReceiptBytes=if($reader.IsDBNull(7)){$null}else{[long]$reader.GetValue(7)}
                ReceiptSha256=if($reader.IsDBNull(8)){$null}else{$reader.GetString(8).ToLowerInvariant()}
                NotificationBytes=if($reader.IsDBNull(9)){$null}else{[long]$reader.GetValue(9)}
                NotificationSha256=if($reader.IsDBNull(10)){$null}else{$reader.GetString(10).ToLowerInvariant()}
                GeneratedBytes=if($reader.IsDBNull(11)){$null}else{[long]$reader.GetValue(11)}
                GeneratedSha256=if($reader.IsDBNull(12)){$null}else{$reader.GetString(12).ToLowerInvariant()}})
        }
        $sessionRows=[Collections.Generic.List[object]]::new()
        if($IncludeReadOnlyRoster){
            if($remoteRoster){
                if(-not $reader.NextResult() -or $reader.FieldCount -ne 2 -or -not $reader.Read() -or
                   $reader.IsDBNull(0) -or $reader.IsDBNull(1)){Refuse-ManagedJournal 'SQL_SERVER_TIME_ZONE_REQUIRED'}
                $serverNow=$reader.GetDateTimeOffset(1)
                $loginZone=Resolve-ManagedServerLoginZone ($reader.GetString(0)) $serverNow
                if($reader.Read()){Refuse-ManagedJournal 'SQL_SERVER_TIME_ZONE_REQUIRED'}
            } else {
                # The stock/local route retains its original same-host witness.
                # A non-PC1 client can never reach the local-zone conversion.
                if($clientMachine -ine 'WIN-PJILKU9M5U1'){Refuse-ManagedJournal 'SQL_SERVER_TIME_ZONE_REQUIRED'}
                $loginZone=[TimeZoneInfo]::Local
            }
            if(-not $reader.NextResult() -or $reader.FieldCount -ne 6){Refuse-ManagedJournal 'READONLY_NATIVE_ROSTER_MISSING'}
            while($reader.Read()){
                if($sessionRows.Count -ge 64 -or @(0..5|Where-Object {$reader.IsDBNull($_)}).Count -gt 0){
                    Refuse-ManagedJournal 'READONLY_NATIVE_ROSTER_BOUNDED_OR_NULL'}
                $sessionRows.Add([pscustomobject]@{SessionId=[int]$reader.GetValue(0);ProcessId=[int]$reader.GetValue(1)
                    LoginUtcTicks=ConvertTo-ManagedLoginUtcTicks ($reader.GetDateTime(2)) $loginZone
                    PrincipalSha256=$reader.GetString(3);OriginalPrincipalSha256=$reader.GetString(4)
                    HostExact=($reader.GetInt32(5) -eq 1)})
            }
        }
        if($reader.NextResult()){Refuse-ManagedJournal 'UNEXPECTED_NATIVE_RESULT'}
        $reader.Dispose();$reader=$null
        if($phase){$ownerObservation=Read-ManagedOwnerCollateralInSnapshot $conn $tx $Core $Owner}
        $tx.Commit()
    } catch {
        if($_.Exception.Message -cmatch '^ManagedJournal:[A-Z0-9_]+$'){throw}
        Refuse-ManagedJournal 'NATIVE_READ_REFUSED'
    } finally {
        if($reader){$reader.Dispose()};if($cmd){$cmd.Dispose()};if($tx){$tx.Dispose()};$conn.Dispose()
    }
    $after=Read-ManagedNative $Profile $Core $ExpectedPid $PeerPid
    $journal=Confirm-ManagedJournalWindow $before $after $native ($rows.ToArray()) $BaselineCT $BaselineJournal $BaselinePrefixSha256
    if($phase){
        Confirm-ManagedCheckPhaseReadOnly $ManagedCheckPhase $before $after $journal
        if($outer){Assert-ManagedProcessSet @(Get-ManagedLocalApps) @()}
        $journal|Add-Member -NotePropertyName Phase -NotePropertyValue $ManagedCheckPhase
        $journal|Add-Member -NotePropertyName OwnerObservation -NotePropertyValue $ownerObservation
        if($outer){
            $journal|Add-Member -NotePropertyName ReadOnlyRoster -NotePropertyValue ([pscustomobject]@{
                Status='NATIVE_READONLY_SESSION_ROSTER_OBSERVED';ExecutionAllowed=$false;CurrentPass=$false
                Journal=$journal.Journal;CT=$journal.CT;TrackingBegin=$journal.TrackingBegin;JournalObject=$journal.JournalObject;Participants=@()})
        }
    }
    if($IncludeReadOnlyRoster){
        $finalStarts=if($phase){Get-ManagedCheckPairStarts $ExpectedPid $PeerPid $CheckExe $CheckExeSha256 $ExpectedStartUtcTicks $PeerStartUtcTicks}else{Get-ManagedReadOnlyProcessStarts $ExpectedPid $PeerPid}
        $roster=Confirm-ManagedReadOnlyRoster $before $after $journal ($sessionRows.ToArray()) $ExpectedPid $PeerPid $processStarts $finalStarts
        if($phase){$roster|Add-Member -NotePropertyName Role -NotePropertyValue 'App.Checks'}
        if($remoteRoster){
            $roster|Add-Member -NotePropertyName ServerLoginTimeZone -NotePropertyValue $loginZone.Id
            $roster|Add-Member -NotePropertyName ServerLoginTimeZoneSource -NotePropertyValue 'SQL_CURRENT_TIMEZONE_ID'
            $roster|Add-Member -NotePropertyName ServerUtcOffsetMinutes -NotePropertyValue ([int]$serverNow.Offset.TotalMinutes)
        }
        $journal|Add-Member -NotePropertyName ReadOnlyRoster -NotePropertyValue $roster
    }
    $journal
}
