[CmdletBinding()]
param([ValidateRange(16,512)][int]$RequestedMb=256,
      [ValidateRange(15,300)][int]$Seconds=120,
      [ValidateSet('Host','Client')][string]$Role,[string]$HomeServer)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'F61-PressureBudget.ps1')
if (!$Role) {
    switch (Read-Host '1 - домашний ПК SQL; 2 - домашний ноутбук') {
        '1' {$Role='Host'} '2' {$Role='Client'} default {throw 'Choose 1 or 2.'}
    }
}
if (!$HomeServer) {
    if ($Role -eq 'Host') {$HomeServer=$env:COMPUTERNAME}
    else {$HomeServer=Read-Host 'Имя домашнего ПК SQL'}
}
$HomeServer=$HomeServer.Trim().ToUpperInvariant()
if ($HomeServer -notmatch '^(?=.{1,15}$)(?=.*[A-Z])[A-Z0-9](?:[A-Z0-9-]*[A-Z0-9])?$' -or
    $HomeServer -in @('DIMA','SERV','LOCALHOST') -or $env:COMPUTERNAME -in @('DIMA','SERV') -or
    (($Role -eq 'Host') -ne ($HomeServer -eq $env:COMPUTERNAME))) {throw 'Invalid home role/host.'}
if ($Role -eq 'Host') {
    $svc=Get-CimInstance Win32_Service -Filter 'Name="MSSQL$GMCF61"'
    if (!$svc -or $svc.State -ne 'Running') {throw 'Dedicated GMCF61 service not running.'}
}
Write-Host 'Закройте несохранённые документы. Не запускайте пробу одновременно на двух ПК.'
if ((Read-Host 'Для запуска ограниченной нагрузки введите YES') -cne 'YES') {throw 'Cancelled.'}
$mutex=New-Object Threading.Mutex($false,'Local\GMC_F61_MemoryPressure')
$locked=$false; $dir=$null; $allocated=0; $peak=0; $budget=0; $status='BLOCKED'; $failure=''
$started=[DateTime]::UtcNow.ToString('O');$watch=[Diagnostics.Stopwatch]::StartNew()
$holder=$null
function Read-Memory {
    $m=Get-CimInstance Win32_OperatingSystem -ErrorAction Stop
    return [pscustomobject]@{Total=[long][Math]::Floor($m.TotalVisibleMemorySize/1024);Available=[long][Math]::Floor($m.FreePhysicalMemory/1024)}
}
try {
    $locked=$mutex.WaitOne(0)
    if (!$locked) {throw 'Another local memory probe is running.'}
    $dir=Join-Path $PSScriptRoot ('outputs/home-pressure-'+[guid]::NewGuid().ToString('N').Substring(0,12))
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $csv=Join-Path $dir 'memory.csv'
    $initial=Read-Memory
    $budget=Get-F61PressureBudget $initial.Total $initial.Available $RequestedMb
    if (!$budget) {throw 'Insufficient safe memory headroom.'}
    Add-Type -TypeDefinition @'
using System.Collections.Generic;
public sealed class F61MemoryHolder {
    private readonly List<byte[]> blocks = new List<byte[]>();
    public void AddChunk() {
        var b = new byte[16*1024*1024];
        for (int i=0; i<b.Length; i+=4096) b[i]=1;
        b[b.Length-1]=1;
        blocks.Add(b);
    }
    public void Release() { blocks.Clear(); }
}
'@
    $holder=New-Object F61MemoryHolder
    function Sample([string]$Phase) {
        $m=Read-Memory
        $proc=Get-Process -Id $PID -ErrorAction Stop
        $paging=$null
        try {$paging=Get-CimInstance Win32_PerfFormattedData_PerfOS_Memory -ErrorAction Stop} catch {}
        [pscustomobject]@{
            Utc=[DateTime]::UtcNow.ToString('O');ElapsedMs=$watch.ElapsedMilliseconds;Phase=$Phase
            AllocatedMb=$allocated;AvailableMb=$m.Available;TotalMb=$m.Total
            ProbeWorkingSetMb=[Math]::Round($proc.WorkingSet64/1MB,1)
            ProbePrivateMb=[Math]::Round($proc.PrivateMemorySize64/1MB,1)
            PageReadsPerSec=$paging.PageReadsPersec;PagesInputPerSec=$paging.PagesInputPersec
        } | Export-Csv -LiteralPath $csv -NoTypeInformation -Append -Encoding UTF8
        return $m
    }
    $status='RAMP'
    while ($allocated -lt $budget) {
        $m=Sample 'RAMP'
        if (!(Test-F61PressureNextChunk $m.Available $allocated $budget)) {$status='HEADROOM_STOP';break}
        $holder.AddChunk();$allocated+=16;$peak=$allocated
        Start-Sleep -Milliseconds 250
    }
    if ($status -eq 'RAMP') {
        $m=Sample 'HOLD'
        if ($m.Available -lt 3328) {$status='HEADROOM_STOP'}
        else {
            Write-Host ('Нагрузка готова: '+$allocated+' MiB; '+$Seconds+' секунд. Запустите один домашний F61 Test.')
            $status='HOLD';$hold=[Diagnostics.Stopwatch]::StartNew()
            while ($hold.Elapsed.TotalSeconds -lt $Seconds) {
                $m=Sample 'HOLD'
                if ($m.Available -lt 3328) {$status='HEADROOM_STOP';break}
                Start-Sleep -Seconds 2
            }
            if ($status -eq 'HOLD') {$status='COMPLETE'}
        }
    }
} catch {
    $failure=$_.Exception.GetType().Name
    if ($status -ne 'BLOCKED') {$status='FAILED'}
    Write-Host ('Проба остановлена: '+$_.Exception.Message)
} finally {
    try {
        if ($holder) {$holder.Release();$holder=$null;$allocated=0;[GC]::Collect()}
        if ($dir) {
            @{Status=$status;Failure=$failure;Role=$Role;Computer=$env:COMPUTERNAME;HomeServer=$HomeServer
              RequestedMb=$RequestedMb;BudgetMb=$budget;PeakAllocatedMb=$peak;HoldSeconds=$Seconds
              StartedUtc=$started;FinishedUtc=[DateTime]::UtcNow.ToString('O')
              Caveat='Moderate allocation only, not low-memory reproduction or SQL/WPF acceptance; process exit releases memory.'} |
                ConvertTo-Json | Set-Content -LiteralPath (Join-Path $dir 'pressure.json') -Encoding UTF8
            Write-Host ('Отчёт: '+$dir)
        }
    } finally {if ($locked) {$mutex.ReleaseMutex()};$mutex.Dispose()}
}
if ($status -eq 'COMPLETE') {exit 0}
exit 1
