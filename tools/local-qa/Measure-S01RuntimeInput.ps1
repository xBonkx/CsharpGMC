# Explicit destructive-to-copy diagnostic: runs real WPF edits and captures real SQL counts.
# Usage: see docs/S1_INPUT_BURST.md. Never use a working database.
param(
    [Parameter(Mandatory)][string]$ApprovedTargetJson,
    [Parameter(Mandatory)][string]$Deployment,
    [Parameter(Mandatory)][guid]$Epoch,
    [Parameter(Mandatory)][int]$Document,
    [Parameter(Mandatory)][string]$OutDir,
    [Parameter(Mandatory)][switch]$DisposableCopy,
    [switch]$PhysicalMixed,
    [switch]$PhysicalFinancialRoots,
    [switch]$PhysicalFinancialMixed,
    [switch]$PhysicalFinancialSameRoot,
    [switch]$PhysicalFinancialRepeatField,
    [switch]$PhysicalFinancialPassiveNavigation,
    [switch]$PhysicalFinancialActiveCrossNavigation,
    [switch]$PhysicalDispatcherPhases,
    [switch]$PhysicalNativePhases,
    [switch]$PhysicalFinancialHistory,
    [ValidateRange(30,1800)][int]$TimeoutSeconds=900
)
$ErrorActionPreference='Stop'
if(!$DisposableCopy -or $Deployment -notmatch '^[0-9a-f]{32}$' -or $Epoch -eq [guid]::Empty -or $Document -lt 1){throw 'Explicit disposable copy, deployment, epoch and document required'}
$config=Get-Content -LiteralPath $ApprovedTargetJson -Raw|ConvertFrom-Json
$db=[string]$config.Database; $guid=[guid]$config.DatabaseGuid
if($db -notmatch '^GmcSmetaPilot_(TxMeasure|Test)_[A-Za-z0-9_]+$' -or $config.Server -cne $env:COMPUTERNAME -or $guid -eq [guid]::Empty){throw 'Exact local test database required'}
$identity="SET NOCOUNT ON; IF NOT EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID(N'$db') AND database_guid='$guid') THROW 51000,'Wrong test database',1; SELECT DB_ID(N'$db');"
$dbIdText=(& sqlcmd -S localhost -E -N -b -h -1 -W -Q $identity|Out-String).Trim()
if($LASTEXITCODE -ne 0 -or $dbIdText -notmatch '^\d+$'){throw 'Verified SQL identity failed'}
$dbId=[int]$dbIdText
if($dbId -lt 5){throw 'System database refused'}
$stamp=[guid]::NewGuid().ToString('N'); $session='GMC_Input_'+$stamp
$backup=(& sqlcmd -S localhost -E -N -b -h -1 -W -Q "SET NOCOUNT ON; SELECT CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultBackupPath'));"|Out-String).Trim()
if($LASTEXITCODE -ne 0 -or !$backup){throw 'SQL backup path missing'}
$target=(Join-Path $backup ($session+'.xel')).Replace("'","''")
$path=[IO.Path]::GetFullPath($OutDir); if(Test-Path -LiteralPath $path){throw 'Choose a new evidence directory'}; New-Item -ItemType Directory -Path $path|Out-Null
$repo=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$exe=Join-Path $repo 'tests\GmcSmeta.App.Checks\bin\Release\net10.0-windows\GmcSmeta.App.Checks.exe'
if(!(Test-Path -LiteralPath $exe -PathType Leaf)){throw 'Build GmcSmeta.App.Checks Release first'}
$variables=@{GMC_SMETA_SQL_CONNECTION=$config.ConnectionString;GMC_INPUT_DISPOSABLE_COPY='YES';GMC_INPUT_DATABASE_GUID=$guid.ToString();GMC_COST_DEPLOYMENT=$Deployment;GMC_COST_EPOCH=$Epoch.ToString();GMC_COST_DOCUMENT=$Document.ToString()}
if($PhysicalFinancialActiveCrossNavigation -or $PhysicalFinancialPassiveNavigation){$PhysicalFinancialMixed=$true}
if($PhysicalFinancialRepeatField){$PhysicalFinancialSameRoot=$true}
if($PhysicalFinancialSameRoot){$PhysicalFinancialMixed=$true}
if(($PhysicalMixed -and ($PhysicalFinancialRoots -or $PhysicalFinancialMixed)) -or ($PhysicalFinancialRoots -and $PhysicalFinancialMixed)){throw 'Use one physical mode per run'}
if($PhysicalMixed){$variables['GMC_INPUT_PHYSICAL_MIXED']='1'}
if($PhysicalFinancialRoots){$variables['GMC_INPUT_PHYSICAL_FINANCIAL_ROOTS']='1'}
if($PhysicalFinancialMixed){$variables['GMC_INPUT_PHYSICAL_FINANCIAL_MIXED']='1'}
if($PhysicalFinancialPassiveNavigation){$variables['GMC_INPUT_FINANCIAL_PASSIVE_NAVIGATION']='1'}
if($PhysicalFinancialActiveCrossNavigation){$variables['GMC_INPUT_FINANCIAL_ACTIVE_CROSS_NAVIGATION']='1'}
if($PhysicalFinancialSameRoot){$variables['GMC_INPUT_PHYSICAL_FINANCIAL_SAME_ROOT']='1'}
if($PhysicalFinancialRepeatField){$variables['GMC_INPUT_PHYSICAL_FINANCIAL_REPEAT_FIELD']='1'}
if($PhysicalNativePhases){$PhysicalDispatcherPhases=$true;$variables['GMC_INPUT_PHYSICAL_NATIVE_PHASES']='1'}
if($PhysicalDispatcherPhases){$variables['GMC_INPUT_PHYSICAL_DISPATCHER_PHASES']='1'}
if($PhysicalFinancialHistory){
    if(!$PhysicalFinancialRoots -and !$PhysicalFinancialMixed -and $env:GMC_INPUT_PHYSICAL_FINANCIAL_ROOTS -ne '1' -and $env:GMC_INPUT_PHYSICAL_FINANCIAL_MIXED -ne '1'){throw 'History requires the focused financial roots mode'}
    $variables['GMC_INPUT_PHYSICAL_FINANCIAL_HISTORY']='1'
}
$saved=@{}; foreach($name in $variables.Keys){$saved[$name]=[Environment]::GetEnvironmentVariable($name,'Process')}
$start="CREATE EVENT SESSION [$session] ON SERVER ADD EVENT sqlserver.sql_transaction(ACTION(sqlserver.client_pid,sqlserver.session_id,sqlserver.database_id) WHERE ([sqlserver].[database_id]=($dbId) AND [transaction_type]=(1))),ADD EVENT sqlserver.rpc_completed(ACTION(sqlserver.client_pid,sqlserver.session_id,sqlserver.database_id) WHERE ([sqlserver].[database_id]=($dbId))),ADD EVENT sqlserver.sql_batch_completed(ACTION(sqlserver.client_pid,sqlserver.session_id,sqlserver.database_id) WHERE ([sqlserver].[database_id]=($dbId))) ADD TARGET package0.event_file(SET filename=N'$target',max_file_size=(30),max_rollover_files=(4)) WITH(MAX_DISPATCH_LATENCY=1 SECONDS); ALTER EVENT SESSION [$session] ON SERVER STATE=START;"
$started=$false; $proc=$null; $timedOut=$false
try {
    & sqlcmd -S localhost -E -N -b -Q $start; if($LASTEXITCODE){throw 'Extended Events start failed'}; $started=$true
    foreach($name in $variables.Keys){[Environment]::SetEnvironmentVariable($name,$variables[$name],'Process')}
    $proc=Start-Process -FilePath $exe -ArgumentList '--runtime-input-burst-check' -WorkingDirectory (Split-Path $exe) -WindowStyle Hidden -RedirectStandardOutput (Join-Path $path 'runtime.log') -RedirectStandardError (Join-Path $path 'runtime.err') -PassThru
    # Hold the exact child process handle before it exits (Windows PowerShell can otherwise lose ExitCode).
    $null=$proc.Handle
    @{Pid=$proc.Id; Database=$db; DatabaseGuid=$guid; Document=$Document; Session=$session; EventFile=$target; PhysicalMixed=($PhysicalMixed -or $env:GMC_INPUT_PHYSICAL_MIXED -eq '1'); PhysicalFinancialRoots=($PhysicalFinancialRoots -or $env:GMC_INPUT_PHYSICAL_FINANCIAL_ROOTS -eq '1'); PhysicalFinancialMixed=($PhysicalFinancialMixed -or $env:GMC_INPUT_PHYSICAL_FINANCIAL_MIXED -eq '1'); PhysicalFinancialSameRoot=($PhysicalFinancialSameRoot -or $env:GMC_INPUT_PHYSICAL_FINANCIAL_SAME_ROOT -eq '1'); PhysicalFinancialActiveCrossNavigation=($PhysicalFinancialActiveCrossNavigation -or $env:GMC_INPUT_FINANCIAL_ACTIVE_CROSS_NAVIGATION -eq '1'); PhysicalFinancialPassiveNavigation=($PhysicalFinancialPassiveNavigation -or $env:GMC_INPUT_FINANCIAL_PASSIVE_NAVIGATION -eq '1'); PhysicalFinancialRepeatField=($PhysicalFinancialRepeatField -or $env:GMC_INPUT_PHYSICAL_FINANCIAL_REPEAT_FIELD -eq '1'); PhysicalDispatcherPhases=($PhysicalDispatcherPhases -or $env:GMC_INPUT_PHYSICAL_DISPATCHER_PHASES -eq '1'); PhysicalNativePhases=($PhysicalNativePhases -or $env:GMC_INPUT_PHYSICAL_NATIVE_PHASES -eq '1'); TimeoutSeconds=$TimeoutSeconds; StartedUtc=[DateTime]::UtcNow.ToString('O')}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $path 'run.json') -Encoding utf8
    if(!$proc.WaitForExit($TimeoutSeconds*1000)){
        $timedOut=$true
        Write-Warning "Physical/WPF process $($proc.Id) timed out after $TimeoutSeconds s; failed, no command replay"
        # Kill only the exact disposable child process created above. Do not retry
        # any input after a timeout; SQL journal/trace evidence is retained.
        try {if(!$proc.HasExited){$proc.Kill()}} catch {if(!$proc.HasExited){throw}}
        $proc.WaitForExit()
        "PHYSICAL_TIMEOUT process=$($proc.Id) limit_s=$TimeoutSeconds failure=true" | Add-Content -LiteralPath (Join-Path $path 'runtime.err')
        $exitCode=124
    }else{
        $proc.WaitForExit()
        $exitCode=$proc.ExitCode
        if($null -eq $exitCode){
            $exitCode=125
            'PHYSICAL_PROCESS_EXIT_UNKNOWN failure=true no_replay=true' | Add-Content -LiteralPath (Join-Path $path 'runtime.err')
        }
    }
    @{ExitCode=$exitCode; TimedOut=$timedOut; FinishedUtc=[DateTime]::UtcNow.ToString('O')}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $path 'run-result.json') -Encoding utf8
} finally {
    foreach($name in $variables.Keys){[Environment]::SetEnvironmentVariable($name,$saved[$name],'Process')}
    if($started){& sqlcmd -S localhost -E -N -b -Q "SET NOCOUNT ON; SELECT name,dropped_event_count FROM sys.dm_xe_sessions WHERE name='$session'; ALTER EVENT SESSION [$session] ON SERVER STATE=STOP;" | Set-Content -LiteralPath (Join-Path $path 'xe-health.txt'); if($LASTEXITCODE){Write-Warning 'Inspect exact XE session manually; stop failed'}}
}
if(!$proc){throw 'Test did not start'}
$glob=$target.Replace('.xel','*.xel'); $query=@"
SET NOCOUNT ON;
WITH x AS (SELECT object_name,CAST(event_data AS xml) e FROM sys.fn_xe_file_target_read_file(N'$glob',NULL,NULL,NULL)), a AS (SELECT object_name,e.value('(/event/@timestamp)[1]','datetime2(7)') utc,e.value('(/event/data[@name="transaction_state"]/text)[1]','varchar(20)') state,e.value('(/event/data[@name="transaction_id"]/value)[1]','bigint') tx,e.value('(/event/action[@name="client_pid"]/value)[1]','int') pid FROM x) SELECT utc,object_name,state,tx FROM a WHERE pid=$($proc.Id) ORDER BY utc;
"@
$query|Set-Content -LiteralPath (Join-Path $path 'events.sql') -Encoding utf8
& sqlcmd -S localhost -E -N -I -b -W -s '|' -i (Join-Path $path 'events.sql') | Set-Content -LiteralPath (Join-Path $path 'events.txt') -Encoding utf8
if($LASTEXITCODE){throw 'Extended Events extraction failed'}
Write-Host "Evidence: $path; real runtime exit=$exitCode; timeout=$timedOut. Inspect BLOCKED, SQL verified, SETTLE and xe-health (zero dropped)."
if($PhysicalMixed -or $PhysicalFinancialRoots -or $PhysicalFinancialMixed -or $env:GMC_INPUT_PHYSICAL_MIXED -eq '1' -or $env:GMC_INPUT_PHYSICAL_FINANCIAL_ROOTS -eq '1' -or $env:GMC_INPUT_PHYSICAL_FINANCIAL_MIXED -eq '1'){
    $physicalLog=Join-Path $path 'runtime.log'
    if(Test-Path -LiteralPath $physicalLog){
        Get-Content -LiteralPath $physicalLog | Select-String '^PHYSICAL_RESULT ' | ForEach-Object{Write-Host $_.Line}
        if($timedOut){
            $requested=@(Select-String -LiteralPath $physicalLog -Pattern '^PHYSICAL_REQUEST ').Count
            $recorded=@(Select-String -LiteralPath $physicalLog -Pattern '^PHYSICAL_INPUT ').Count
            Write-Warning "Timed-out physical series failed; requests=$requested recorded_attempts=$recorded (incomplete observations are not passes)."
        }
    }
}
exit $exitCode
