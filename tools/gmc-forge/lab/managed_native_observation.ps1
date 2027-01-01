# Dot-source only. Reuse reviewed Launch-S01ManagedWarm.ps1 profile/build/native
# guards. No app, SQL mutation, or acceptance authority. Call only under a live
# exclusive managed runtime claim. The typed case oracle checks actual scope.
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
function Read-ManagedJournalWindow($Profile,$Core,[int]$ExpectedPid,
    [Nullable[long]]$BaselineCT=$null,[Nullable[long]]$BaselineJournal=$null,
    [string]$BaselinePrefixSha256='', [int]$PeerPid=0) {
    # Caller supplies artifacts already verified by reviewed warm admission.
    if($ExpectedPid -le 0 -or $PeerPid -lt 0 -or $PeerPid -eq $ExpectedPid -or -not (Get-Command Read-ManagedNative -ErrorAction SilentlyContinue) -or
       -not (Get-Command Assert-ManagedConnection -ErrorAction SilentlyContinue)){Refuse-ManagedJournal 'REVIEWED_WARM_API_REQUIRED'}
    if($null -ne $BaselineCT -and ($BaselineCT -lt 0 -or $null -eq $BaselineJournal -or $BaselineJournal -lt 0)){
        Refuse-ManagedJournal 'BASELINE_REQUIRED'
    }
    if($null -eq $BaselineCT -and ($null -ne $BaselineJournal -or $BaselinePrefixSha256)){
        Refuse-ManagedJournal 'BASELINE_REQUIRED'
    }
    if($null -ne $BaselineCT){$null=ConvertTo-ManagedJournalHash $BaselinePrefixSha256}
    $before=Read-ManagedNative $Profile $Core $ExpectedPid $PeerPid
    $builder=[Microsoft.Data.SqlClient.SqlConnectionStringBuilder]::new($Profile.ConnectionString)
    Assert-ManagedConnection $builder ([Environment]::MachineName)
    $builder.Pooling=$false;$builder.ConnectRetryCount=0;$builder.ConnectTimeout=10
    $conn=[Microsoft.Data.SqlClient.SqlConnection]::new($builder.ConnectionString)
    $tx=$null;$cmd=$null;$reader=$null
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
'@
        $cmd.Parameters.Add('@baseline',[Data.SqlDbType]::BigInt).Value=if($null -eq $BaselineCT){[DBNull]::Value}else{[long]$BaselineCT}
        $reader=$cmd.ExecuteReader()
        if(-not $reader.Read() -or $reader.FieldCount -ne 17){Refuse-ManagedJournal 'NATIVE_SHAPE_REFUSED'}
        $epoch=[Guid]::ParseExact($Profile.Epoch,'N')
        # Native identity repeated in the exact journal snapshot; warm API
        # independently checks compiled predicates, permissions and sessions.
        if($reader.GetString(0) -ine 'WIN-PJILKU9M5U1' -or
           $reader.GetString(1) -cne 'GmcSmetaPilot_Test_Home_20261224_153318' -or
           $reader.GetInt32(2) -ne 193 -or $reader.GetGuid(3) -ne [Guid]'8e351f6a-2b90-4dc4-be79-558d3593a4b7' -or
           $reader.GetString(4) -cne $Profile.Deployment -or $reader.GetGuid(5) -ne $epoch -or
           $reader.GetInt32(6) -ne 1 -or $reader.GetGuid(7) -ne $epoch -or $reader.GetInt32(8) -ne 2){
            Refuse-ManagedJournal 'EXACT_NATIVE_TARGET_REFUSED'
        }
        $native=[pscustomobject]@{CT=$reader.GetInt64(9);TrackingBegin=$reader.GetInt64(10)
            JournalObject=$reader.GetInt32(11);Journal=$reader.GetInt64(12);MinValidCT=$reader.GetInt64(13)
            BaseCT=$reader.GetInt64(14);PrefixCount=$reader.GetInt64(15);PrefixSha256=$reader.GetString(16)}
        if($reader.Read() -or -not $reader.NextResult() -or $reader.FieldCount -ne 13){Refuse-ManagedJournal 'NATIVE_SHAPE_REFUSED'}
        $rows=[Collections.Generic.List[object]]::new()
        while($reader.Read()){
            if($rows.Count -ge 100 -or $reader.IsDBNull(1) -or $reader.IsDBNull(4) -or $reader.IsDBNull(5) -or $reader.IsDBNull(6)){Refuse-ManagedJournal 'UNKNOWN_OR_OVERSIZED_DELTA'}
            $rows.Add([pscustomobject]@{OperationId=$reader.GetGuid(0).ToString('N');SessionId=$reader.GetGuid(1).ToString('N')
                CT=$reader.GetInt64(2);Change=$reader.GetString(3);RequestSha256=$reader.GetString(4).ToLowerInvariant()
                ReceiptVersion=$reader.GetInt32(5);Outcome=$reader.GetByte(6)
                ReceiptBytes=if($reader.IsDBNull(7)){$null}else{[long]$reader.GetValue(7)}
                ReceiptSha256=if($reader.IsDBNull(8)){$null}else{$reader.GetString(8).ToLowerInvariant()}
                NotificationBytes=if($reader.IsDBNull(9)){$null}else{[long]$reader.GetValue(9)}
                NotificationSha256=if($reader.IsDBNull(10)){$null}else{$reader.GetString(10).ToLowerInvariant()}
                GeneratedBytes=if($reader.IsDBNull(11)){$null}else{[long]$reader.GetValue(11)}
                GeneratedSha256=if($reader.IsDBNull(12)){$null}else{$reader.GetString(12).ToLowerInvariant()}})
        }
        if($reader.NextResult()){Refuse-ManagedJournal 'UNEXPECTED_NATIVE_RESULT'}
        $reader.Dispose();$reader=$null;$tx.Commit()
    } catch {
        if($_.Exception.Message -cmatch '^ManagedJournal:[A-Z0-9_]+$'){throw}
        Refuse-ManagedJournal 'NATIVE_READ_REFUSED'
    } finally {
        if($reader){$reader.Dispose()};if($cmd){$cmd.Dispose()};if($tx){$tx.Dispose()};$conn.Dispose()
    }
    $after=Read-ManagedNative $Profile $Core $ExpectedPid $PeerPid
    Confirm-ManagedJournalWindow $before $after $native ($rows.ToArray()) $BaselineCT $BaselineJournal $BaselinePrefixSha256
}
