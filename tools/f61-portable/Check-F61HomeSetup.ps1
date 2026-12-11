[CmdletBinding()]
param(
    [ValidateSet('Host','Client')][string]$Role,
    [string]$HomeServer,
    [ValidateRange(0,1800)][int]$MonitorSeconds = 0
)
$ErrorActionPreference = 'Stop'
# Diagnostic only: no SQL connections, credentials, config changes or firewall writes.
if (!$Role) {
    $choice = Read-Host '1 - домашний ПК с SQL; 2 - домашний ноутбук'
    switch ($choice) { '1' {$Role='Host'} '2' {$Role='Client'} default {throw 'Choose 1 or 2.'} }
}
if (!$HomeServer) {
    if ($Role -eq 'Host') {$HomeServer = $env:COMPUTERNAME}
    else {$HomeServer = Read-Host 'Имя домашнего ПК с SQL'}
}
$HomeServer = $HomeServer.Trim().ToUpperInvariant()
if ($HomeServer -notmatch '^(?=.{1,15}$)(?=.*[A-Z])[A-Z0-9](?:[A-Z0-9-]*[A-Z0-9])?$' -or
    $HomeServer -in @('DIMA','SERV','LOCALHOST')) {throw 'Invalid home computer name.'}
if (($Role -eq 'Host') -ne ($HomeServer -eq $env:COMPUTERNAME)) {
    throw 'Host must run on the named SQL PC; Client must run on the other computer.'
}
if ($MonitorSeconds -gt 0 -and $Role -ne 'Host') {throw 'Monitoring is host-only.'}
$dir = Join-Path $PSScriptRoot ('outputs/home-setup-' + [guid]::NewGuid().ToString('N').Substring(0,12))
New-Item -ItemType Directory -Path $dir -Force | Out-Null
$checks = New-Object 'System.Collections.Generic.List[object]'
function Add-Check([string]$Name,[string]$Status,[string]$Detail) {
    $checks.Add([pscustomobject]@{Name=$Name;Status=$Status;Detail=$Detail})
    Write-Host ('[{0}] {1}: {2}' -f $Status,$Name,$Detail)
}
function Test-HomeTcp {
    $client = New-Object Net.Sockets.TcpClient
    $pending = $null
    try {
        $pending = $client.BeginConnect($HomeServer,14333,$null,$null)
        if (!$pending.AsyncWaitHandle.WaitOne(4000)) {return $false}
        $client.EndConnect($pending)
        return $client.Connected
    } catch {return $false}
    finally {
        $client.Close()
        if ($pending) {$pending.AsyncWaitHandle.Close()}
    }
}
$service = $null
$os = $null
$profile = @()
$monitorStatus = 'NOT_REQUESTED'
$started = [DateTime]::UtcNow.ToString('O')
try {
    Add-Check 'Target' 'INFO' ($HomeServer+'\GMCF61 / TCP 14333')
    try {
        $os = Get-CimInstance Win32_OperatingSystem
        $free = [math]::Floor($os.FreePhysicalMemory/1024)
        $total = [math]::Floor($os.TotalVisibleMemorySize/1024)
        Add-Check 'Memory' $(if ($free -ge 2048) {'OK'} else {'BLOCKED'}) ('RAM {0} MB; available {1} MB. Existing F61 SQL/resource guard still applies.' -f $total,$free)
    } catch {Add-Check 'Memory' 'UNKNOWN' 'Unable to read OS memory.'}
    try {
        $profile = @(Get-NetConnectionProfile -ErrorAction Stop | Select-Object InterfaceAlias,NetworkCategory)
        $private = @($profile | Where-Object NetworkCategory -eq 'Private')
        Add-Check 'Network profile' $(if ($private.Count) {'OK'} else {'WARN'}) 'Verify the actual home LAN adapter is Private; do not open public firewall ports.'
    } catch {Add-Check 'Network profile' 'UNKNOWN' 'Inspect the home LAN profile manually.'}
    if ($Role -eq 'Host') {
        try {
            $service = Get-CimInstance Win32_Service -Filter 'Name="MSSQL$GMCF61"'
            if (!$service) {Add-Check 'Dedicated SQL service' 'BLOCKED' 'Install a separate SQL Server Express named GMCF61.'}
            elseif ($service.State -ne 'Running' -or $service.ProcessId -le 0) {Add-Check 'Dedicated SQL service' 'BLOCKED' 'Start only MSSQL$GMCF61.'}
            else {Add-Check 'Dedicated SQL service' 'OK' 'GMCF61 is running.'}
        } catch {Add-Check 'Dedicated SQL service' 'UNKNOWN' 'Cannot inspect GMCF61 service.'}
        try {
            # Explicit native 64-bit SQL registry view; never enumerate or modify other instances.
            $hklm = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine,[Microsoft.Win32.RegistryView]::Registry64)
            try {
                $mapping = $hklm.OpenSubKey('SOFTWARE\Microsoft\Microsoft SQL Server\Instance Names\SQL')
                $instanceId = $null
                if ($mapping) {try {$instanceId = $mapping.GetValue('GMCF61')} finally {$mapping.Dispose()}}
                if (!$instanceId -or $instanceId -notmatch '^MSSQL[0-9]+\.GMCF61$') {
                    Add-Check 'SQL TCP configuration' 'BLOCKED' 'Dedicated instance registry mapping missing or unexpected.'
                } else {
                    $net = $hklm.OpenSubKey(('SOFTWARE\Microsoft\Microsoft SQL Server\'+$instanceId+'\MSSQLServer\SuperSocketNetLib'))
                    if (!$net) {Add-Check 'SQL TCP configuration' 'UNKNOWN' 'Cannot inspect network settings.'}
                    else {
                        try {
                            $tcp = $net.OpenSubKey('Tcp')
                            if (!$tcp) {Add-Check 'SQL TCP configuration' 'BLOCKED' 'TCP/IP settings absent.'}
                            else {
                                try {
                                    $all = $tcp.OpenSubKey('IPAll')
                                    $fixed = ''; $dynamic = ''
                                    if ($all) {try {$fixed = [string]$all.GetValue('TcpPort');$dynamic = [string]$all.GetValue('TcpDynamicPorts')} finally {$all.Dispose()}}
                                    $valid = $tcp.GetValue('Enabled') -eq 1 -and $tcp.GetValue('ListenOnAllIPs') -eq 1 -and $fixed -eq '14333' -and !$dynamic
                                    Add-Check 'SQL TCP configuration' $(if ($valid) {'OK'} else {'BLOCKED'}) 'Expected TCP enabled, Listen All=Yes, IPAll fixed port 14333, dynamic ports empty. Check in Configuration Manager; restart GMCF61 only.'
                                } finally {$tcp.Dispose()}
                            }
                            $cert = [string]$net.GetValue('Certificate')
                            Add-Check 'SQL TLS certificate binding' $(if ($cert) {'OK'} else {'BLOCKED'}) 'Explicit certificate binding expected. Actual certificate name/trust is checked only by 3-Home-Check.'
                        } finally {$net.Dispose()}
                    }
                }
            } finally {$hklm.Dispose()}
        } catch {Add-Check 'SQL registry settings' 'UNKNOWN' 'Cannot read native registry settings; inspect Configuration Manager.'}
        try {
            $listeners = @(Get-NetTCPConnection -LocalPort 14333 -State Listen -ErrorAction SilentlyContinue)
            $owned = @($listeners | Where-Object {$service -and $_.OwningProcess -eq $service.ProcessId -and $_.LocalAddress -notin @('127.0.0.1','::1')})
            $foreign = @($listeners | Where-Object {!$service -or $_.OwningProcess -ne $service.ProcessId})
            Add-Check 'TCP listener ownership' $(if ($owned.Count -and !$foreign.Count) {'OK'} else {'BLOCKED'}) 'Port 14333 must belong only to running GMCF61 and listen beyond loopback.'
        } catch {Add-Check 'TCP listener ownership' 'UNKNOWN' 'Unable to inspect listener owner.'}
    }
    Add-Check 'TCP connectivity' $(if (Test-HomeTcp) {'OK'} else {'BLOCKED'}) 'TCP only; this does not prove SQL identity, TLS, authentication, permission or fixture safety.'
    $blockers = @($checks | Where-Object {$_.Status -in @('BLOCKED','UNKNOWN')})
    if ($MonitorSeconds -gt 0) {
        if ($blockers.Count) {$monitorStatus='BLOCKED'}
        else {
            # No synthetic memory allocation. Sample only the dedicated SQL service and OS.
            $monitorStatus = 'RUNNING'
            $csv = Join-Path $dir 'host-memory.csv'
            $sqlPid = [int]$service.ProcessId
            $watch = [Diagnostics.Stopwatch]::StartNew()
            while ($watch.Elapsed.TotalSeconds -lt $MonitorSeconds) {
                try {
                    $nowService = Get-CimInstance Win32_Service -Filter 'Name="MSSQL$GMCF61"'
                    if (!$nowService -or $nowService.State -ne 'Running' -or $nowService.ProcessId -ne $sqlPid) {throw 'Dedicated SQL process changed.'}
                    $process = Get-Process -Id $sqlPid -ErrorAction Stop
                    $memory = Get-CimInstance Win32_OperatingSystem
                    $perf = $null
                    try {$perf = Get-CimInstance Win32_PerfFormattedData_PerfOS_Memory} catch {}
                    [pscustomobject]@{
                        Utc=[DateTime]::UtcNow.ToString('O');ElapsedMs=$watch.ElapsedMilliseconds
                        AvailableMB=[math]::Floor($memory.FreePhysicalMemory/1024)
                        SqlPrivateMB=[math]::Round($process.PrivateMemorySize64/1MB,1)
                        SqlWorkingSetMB=[math]::Round($process.WorkingSet64/1MB,1)
                        PageReadsPerSec=$perf.PageReadsPersec;PagesInputPerSec=$perf.PagesInputPersec;PagesOutputPerSec=$perf.PagesOutputPersec
                    } | Export-Csv -LiteralPath $csv -NoTypeInformation -Append -Encoding UTF8
                    if ($memory.FreePhysicalMemory -lt 2048*1024) {$monitorStatus='LOW_RAM_STOP';break}
                } catch {$monitorStatus='SAMPLE_FAILED';break}
                Start-Sleep -Seconds 5
            }
            if ($monitorStatus -eq 'RUNNING') {$monitorStatus='COMPLETE'}
        }
    }
} finally {
    $blockers = @($checks | Where-Object {$_.Status -in @('BLOCKED','UNKNOWN')})
    $result = [ordered]@{
        Status=$(if ($blockers.Count -or !$checks.Count) {'BLOCKED'} else {'ENVIRONMENT_CHECKED'})
        Role=$Role;Computer=$env:COMPUTERNAME;HomeServer=$HomeServer
        StartedUtc=$started;FinishedUtc=[DateTime]::UtcNow.ToString('O')
        NetworkProfiles=$profile;Checks=@($checks.ToArray());MonitorStatus=$monitorStatus
        Caveat='No SQL connection, no database changes; only Run-F61 Home preflight validates actual identity, TLS, permissions and fixture.'
    }
    $result | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $dir 'setup.json') -Encoding UTF8
    Write-Host ('Отчёт: '+$dir)
    Write-Host 'Следующий шаг после устранения блокеров: 3-Home-Check.cmd, затем 5-Home-Series.cmd на ноутбуке.'
}
if ($blockers.Count -or $monitorStatus -in @('BLOCKED','LOW_RAM_STOP','SAMPLE_FAILED')) {exit 1}
exit 0
