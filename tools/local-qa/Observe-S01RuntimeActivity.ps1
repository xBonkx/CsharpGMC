# Read-only sampling during real S-01 WPF input; counts in Measure-S01RuntimeInput
# XE are separate. No raw SQL text, wait_resource, plan XML, user/host names,
# cache flush, settings, DML, advisory locks, new XE, or database-wide tracing.
param(
 [Parameter(Mandatory)][string]$ApprovedTargetJson,
 [Parameter(Mandatory)][string]$Deployment,
 [Parameter(Mandatory)][guid]$Epoch,
 [Parameter(Mandatory)][int]$Document,
 [Parameter(Mandatory)][string]$RunJson,
 [Parameter(Mandatory)][string]$ExpectedExePath,
 [Parameter(Mandatory)][string]$OutFile,
 [Parameter(Mandatory)][switch]$DisposableCopy,
 [ValidateRange(1,1800)][int]$Seconds=300,
 [ValidateRange(100,2000)][int]$PollMilliseconds=100
)
$ErrorActionPreference='Stop'
if(!$DisposableCopy -or $Deployment -cnotmatch '^[0-9a-f]{32}$' -or
 [guid]::ParseExact($Deployment,'N') -eq [guid]::Empty -or $Epoch -eq [guid]::Empty -or $Document -lt 1){
 throw 'Exact disposable generation and document required'
}
Add-Type -AssemblyName System.Data
try{
 $config=Get-Content -LiteralPath $ApprovedTargetJson -Raw|ConvertFrom-Json
 $db=[string]$config.Database;$guid=[guid]$config.DatabaseGuid
 $approved=New-Object System.Data.SqlClient.SqlConnectionStringBuilder ([string]$config.ConnectionString)
 if($config.Server -cne $env:COMPUTERNAME -or
    $db -cnotmatch '^GmcSmetaPilot_(Test|TxMeasure)_[A-Za-z0-9_]+$' -or $guid -eq [guid]::Empty -or
    $approved['Initial Catalog'] -cne $db -or $approved['Data Source'] -cnotin @('localhost','tcp:localhost,1433') -or
    !$approved['Integrated Security'] -or $approved['User ID'] -or $approved.Password -or !$approved.Encrypt -or
    $approved.TrustServerCertificate -or $approved.AttachDBFilename -or $approved['Failover Partner'] -or
    $approved['User Instance'] -or $approved['Context Connection']){throw 'Unapproved runtime transport'}
 $exe=(Get-Item -LiteralPath $ExpectedExePath).FullName
 if([IO.Path]::GetExtension($exe) -ine '.exe'){throw 'Expected exact local executable path'}
 $cs=New-Object System.Data.SqlClient.SqlConnectionStringBuilder
 $cs['Data Source']=$approved['Data Source'];$cs['Initial Catalog']=$db
 $cs['Integrated Security']=$true;$cs.Encrypt=$true;$cs.TrustServerCertificate=$false
 $cs.MultipleActiveResultSets=$false;$cs.Pooling=$false;$cs.Enlist=$false
 $cs['Connect Timeout']=5;$cs.ConnectRetryCount=0
 $cs['Application Name']='GMC S01 read-only runtime activity observer'
}catch{throw 'Exact Windows-authenticated local runtime manifest not verified'}
$conn=New-Object System.Data.SqlClient.SqlConnection ($cs.ConnectionString)
function Add-P($command,[string]$name,[System.Data.SqlDbType]$type,$value,[int]$size=0){
 $p=if($size){$command.Parameters.Add($name,$type,$size)}else{$command.Parameters.Add($name,$type)}
 $p.Value=$value
}
# Same runtime-copy identity as Observe-S01OwnedOpeningGrant, but a write
# campaign may legitimately advance journal/checkpoint. Never demand no writes.
function Read-Identity{
 $cmd=$conn.CreateCommand();$cmd.CommandTimeout=5;$r=$null
 $tx=$conn.BeginTransaction([System.Data.IsolationLevel]::Snapshot);$cmd.Transaction=$tx
 try{
  $cmd.CommandText=@'
SET NOCOUNT ON;
IF CONVERT(varbinary(512),@@SERVERNAME)<>CONVERT(varbinary(512),@server)
 OR CONVERT(int,SERVERPROPERTY('IsLocalDB'))<>0
 OR CONVERT(varbinary(256),DB_NAME())<>CONVERT(varbinary(256),@db)
 OR NOT EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
 OR NOT EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND state=0 AND compatibility_level>=130 AND snapshot_isolation_state=1 AND is_read_only=0)
 OR NOT EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'schema_version' AND [value]=N'32'
      AND DATALENGTH(CONVERT(nvarchar(max),[value]))=DATALENGTH(N'32'))
 OR NOT EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'agr10_schema_manifest'
      AND CONVERT(nvarchar(max),[value]) COLLATE Latin1_General_100_BIN2=N'AGR10-expand-1'
      AND DATALENGTH(CONVERT(nvarchar(max),[value]))=DATALENGTH(N'AGR10-expand-1'))
 OR NOT EXISTS(SELECT 1 FROM dbo.gmc_write_runtime r JOIN dbo.gmc_write_protocol p ON p.id=r.id AND p.epoch=r.epoch
   JOIN sys.change_tracking_tables ct ON ct.object_id=p.journal_table_object_id AND ct.begin_version=p.journal_tracking_begin_version
   WHERE r.id=1 AND r.contract_version IN (1,2) AND p.protocol_version=2 AND p.epoch=@epoch
    AND p.journal_table_object_id=OBJECT_ID(N'dbo.gmc_write_operations')
    AND DATALENGTH(r.deployment_id)=64 AND CONVERT(varbinary(64),r.deployment_id)=CONVERT(varbinary(64),@nonce)
    AND DATALENGTH(r.database_name)=DATALENGTH(DB_NAME())
    AND CONVERT(varbinary(256),r.database_name)=CONVERT(varbinary(256),DB_NAME())
    AND DATALENGTH(r.server_name)=DATALENGTH(@@SERVERNAME)
    AND CONVERT(varbinary(512),r.server_name)=CONVERT(varbinary(512),@@SERVERNAME))
 OR NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE id=@document AND kind=N'kp')
 THROW 51000,'Fixture generation or exact database identity not verified',1;
SELECT DB_ID() dbid,p.journal_tracking_begin_version tracking_begin,p.journal_table_object_id journal_table,
 CHANGE_TRACKING_CURRENT_VERSION() AS [checkpoint],(SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations) journal_rows
FROM dbo.gmc_write_protocol p WHERE p.id=1;
'@
  Add-P $cmd '@server' NVarChar $config.Server 128;Add-P $cmd '@db' NVarChar $db 128
  Add-P $cmd '@guid' UniqueIdentifier $guid;Add-P $cmd '@epoch' UniqueIdentifier $Epoch
  Add-P $cmd '@nonce' NVarChar $Deployment 40;Add-P $cmd '@document' Int $Document
  $r=$cmd.ExecuteReader()
  if(!$r.Read()){throw 'Identity missing'}
  $id=[ordered]@{}
  for($i=0;$i -lt $r.FieldCount;$i++){
   if($r.IsDBNull($i)){throw 'Invalid generation'}
   $id[$r.GetName($i)]=$r.GetValue($i)
  }
  if($r.Read() -or $r.NextResult()){throw 'Ambiguous generation'}
  $r.Close();$r=$null;$tx.Commit();return $id
 }finally{if($null -ne $r){$r.Dispose()};$cmd.Dispose();$tx.Dispose()}
}
function Read-ProcessIdentity([int]$pidValue){
 $p=Get-Process -Id $pidValue -ErrorAction Stop
 try{
  if(![string]::Equals($p.Path,$exe,[StringComparison]::OrdinalIgnoreCase)){throw 'Unexpected app process path'}
  return $p.StartTime.ToUniversalTime().Ticks
 }finally{$p.Dispose()}
}
function Write-Record($record){$writer.WriteLine(($record|ConvertTo-Json -Compress -Depth 6))}
$writer=$null;$poll=$null;$stage='connect'
try{
 $conn.Open();$stage='initial-identity';$before=Read-Identity
 $stage='process'
 # Start observer first, with a NEW path to Measure-S01RuntimeInput run.json;
 # runner writes it just after Start-Process. No arbitrary process discovery.
 $wait=[Diagnostics.Stopwatch]::StartNew();$run=$null
 while($wait.Elapsed.TotalSeconds -lt 60){
  if(Test-Path -LiteralPath $RunJson -PathType Leaf){
   try{$run=Get-Content -LiteralPath $RunJson -Raw|ConvertFrom-Json}catch{}
   if($null -ne $run){break}
  }
  Start-Sleep -Milliseconds 50
 }
 if($null -eq $run -or [string]$run.Database -cne $db -or [guid]$run.DatabaseGuid -ne $guid -or
    [int]$run.Document -ne $Document -or [int]$run.Pid -lt 1){throw 'Exact runner metadata unavailable'}
 $appPid=[int]$run.Pid;$startTicks=Read-ProcessIdentity $appPid
 $launch=[datetime]::Parse([string]$run.StartedUtc).ToUniversalTime()
 if([math]::Abs($launch.Ticks-$startTicks) -gt [TimeSpan]::FromSeconds(10).Ticks){
  throw 'Runner process start identity differs'
 }
 $stage='output'
 $file=[IO.File]::Open($OutFile,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
 $writer=New-Object IO.StreamWriter($file,(New-Object Text.UTF8Encoding($false)));$writer.AutoFlush=$true
 Write-Record @{kind='start';utc=[DateTime]::UtcNow.ToString('O');identity=$before;app_pid=$appPid;sample_interval_ms=$PollMilliseconds}
 $poll=$conn.CreateCommand();$poll.CommandTimeout=3
 # Sampling does NOT measure exact execution counts. Sleeping transactions
 # emitted separately; lock counts only for own scoped process when it blocks.
 $poll.CommandText=@'
SET NOCOUNT ON;
SELECT r.session_id,r.request_id,r.start_time,r.status,r.command,r.wait_type,r.wait_time wait_ms,
 r.total_elapsed_time elapsed_ms,r.cpu_time cpu_ms,r.logical_reads,r.reads,r.writes,
 r.blocking_session_id blocker,r.open_transaction_count,r.transaction_id,
 CONVERT(varchar(18),r.query_hash,1) query_hash,CONVERT(varchar(18),r.query_plan_hash,1) plan_hash,
 r.statement_start_offset start_offset,r.statement_end_offset end_offset,
 g.requested_memory_kb,g.granted_memory_kb,g.used_memory_kb
FROM sys.dm_exec_requests r JOIN sys.dm_exec_sessions s ON s.session_id=r.session_id
LEFT JOIN sys.dm_exec_query_memory_grants g ON g.session_id=r.session_id AND g.request_id=r.request_id
WHERE r.database_id=DB_ID() AND s.is_user_process=1 AND s.host_process_id=@pid AND r.session_id<>@@SPID;
SELECT st.session_id,st.transaction_id,tr.transaction_state,
 DATEDIFF_BIG(ms,tr.transaction_begin_time,SYSDATETIME()) age_ms,
 dt.database_transaction_log_bytes_used log_bytes,dt.database_transaction_log_record_count log_records
FROM sys.dm_tran_session_transactions st
JOIN sys.dm_exec_sessions s ON s.session_id=st.session_id
JOIN sys.dm_tran_active_transactions tr ON tr.transaction_id=st.transaction_id
JOIN sys.dm_tran_database_transactions dt ON dt.transaction_id=st.transaction_id
WHERE s.is_user_process=1 AND s.host_process_id=@pid AND dt.database_id=DB_ID() AND st.session_id<>@@SPID;
SELECT l.request_session_id session_id,l.resource_type,l.request_mode,l.request_status,l.request_owner_type,COUNT_BIG(*) lock_count
FROM sys.dm_tran_locks l JOIN sys.dm_exec_sessions s ON s.session_id=l.request_session_id
WHERE l.resource_database_id=DB_ID() AND s.is_user_process=1 AND s.host_process_id=@pid AND l.request_session_id<>@@SPID
 AND EXISTS(SELECT 1 FROM sys.dm_exec_requests r JOIN sys.dm_exec_sessions rs ON rs.session_id=r.session_id
  WHERE r.database_id=DB_ID() AND rs.is_user_process=1 AND rs.host_process_id=@pid
  AND (r.blocking_session_id<>0 OR r.wait_type LIKE N'LCK[_]M[_]%'))
GROUP BY l.request_session_id,l.resource_type,l.request_mode,l.request_status,l.request_owner_type;
'@
 Add-P $poll '@pid' Int $appPid
 $timer=[Diagnostics.Stopwatch]::StartNew();$polls=0;$errors=0;$records=0;$reason='duration'
 $stage='sample';Write-Host ('READY scoped app_pid='+$appPid+' checkpoint='+$before.checkpoint+' journal='+$before.journal_rows)
 while($timer.Elapsed.TotalSeconds -lt $Seconds){
  try{$nowTicks=Read-ProcessIdentity $appPid}catch{$reason='process_closed_or_unavailable';break}
  if($nowTicks -ne $startTicks){$reason='pid_reused';break}
  $r=$null;$stamp=[DateTime]::UtcNow.ToString('O')
  try{
   $r=$poll.ExecuteReader()
   foreach($kind in @('request','transaction','locks')){
    while($r.Read()){
     $data=[ordered]@{kind=$kind;utc=$stamp;sample=$polls}
     for($i=0;$i -lt $r.FieldCount;$i++){
      $data[$r.GetName($i)]=if($r.IsDBNull($i)){$null}else{$r.GetValue($i)}
     }
     Write-Record $data;$records++
    }
    if($kind -ne 'locks' -and !$r.NextResult()){throw 'Missing sample result set'}
   }
  }catch{$errors++;Write-Record @{kind='poll_error';utc=$stamp;sample=$polls;error='read_failed'}}
  finally{if($null -ne $r){$r.Dispose()}}
  $polls++;Start-Sleep -Milliseconds $PollMilliseconds
 }
 $stage='final-identity';$after=Read-Identity
 $same=$before.dbid -eq $after.dbid -and $before.tracking_begin -eq $after.tracking_begin -and
       $before.journal_table -eq $after.journal_table -and $after.checkpoint -ge $before.checkpoint -and
       $after.journal_rows -ge $before.journal_rows
 Write-Record @{kind='end';utc=[DateTime]::UtcNow.ToString('O');identity=$after;generation_verified=$same;reason=$reason;polls=$polls;poll_errors=$errors;records=$records}
 if(!$same -or $errors -ne 0 -or $reason -eq 'pid_reused'){throw 'Observation incomplete'}
 Write-Host ('DONE polls='+$polls+' records='+$records+' reason='+$reason+' checkpoint='+$after.checkpoint+' journal='+$after.journal_rows)
}catch{throw ('Observer stopped at '+$stage+'; no raw SQL retained')}
finally{if($null -ne $poll){$poll.Dispose()};if($null -ne $writer){$writer.Dispose()};$conn.Dispose()}
