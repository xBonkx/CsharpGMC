param(
    [ValidateRange(64,12288)][int]$MiB = 512,
    [ValidateRange(10,900)][int]$Seconds = 300,
    [switch]$SelfTest
)
$ErrorActionPreference = 'Stop'
if ([IntPtr]::Size -ne 8) { throw 'Use 64-bit Windows PowerShell.' }
if (!$SelfTest -and $env:COMPUTERNAME -ne 'WIN-PJILKU9M5U1') {
    throw 'This kit is for the home SQL PC WIN-PJILKU9M5U1. No memory was allocated.'
}
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public static class F61ServerRam {
    [StructLayout(LayoutKind.Sequential)] public struct Memory {
        public uint Length, Load;
        public ulong Total, Available, CommitLimit, CommitAvailable, VirtualTotal, VirtualAvailable, Extended;
    }
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool GlobalMemoryStatusEx(ref Memory info);
    static readonly List<byte[]> Buffers = new List<byte[]>();
    public static long Allocated;
    public static Memory Snapshot() {
        var m = new Memory(); m.Length = (uint)Marshal.SizeOf(typeof(Memory));
        if (!GlobalMemoryStatusEx(ref m)) throw new System.ComponentModel.Win32Exception();
        return m;
    }
    public static void Add(int mib) {
        var block = new byte[checked(mib * 1024 * 1024)];
        for (int i=0; i<block.Length; i+=4096) block[i]=1;
        Buffers.Add(block); Allocated += block.LongLength;
    }
    public static void Release() { Buffers.Clear(); Allocated=0; GC.Collect(); }
}
'@
$created = $false
$mutex = [Threading.Mutex]::new($false, 'Local\GmcF61ServerRamLoad', [ref]$created)
if (!$created) { $mutex.Dispose(); throw 'A server RAM load is already running.' }
$stopFile = Join-Path $PSScriptRoot 'STOP.flag'
$runDir = Join-Path $PSScriptRoot ('Results\ram-' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ') + '-' + $PID)
$writer = $null
$reason = 'deadline'
$requested = $MiB
if ($SelfTest) { $requested = 8; $reason = 'self-test' }
function Write-RamStatus([string]$phase) {
    $state = [ordered]@{ Status=$phase; UpdatedUtc=[DateTime]::UtcNow.ToString('O'); Computer=$env:COMPUTERNAME
        Pid=$PID; RequestedMiB=$requested; AllocatedMiB=([F61ServerRam]::Allocated / 1MB); Reason=$reason; ResultDirectory=$runDir }
    $json = $state | ConvertTo-Json
    [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'status.json'), $json, [Text.Encoding]::UTF8)
    [IO.File]::WriteAllText((Join-Path $runDir 'status.json'), $json, [Text.Encoding]::UTF8)
}
function Write-RamSample([string]$phase) {
    $m = [F61ServerRam]::Snapshot()
    $writer.WriteLine(('{0},{1},{2},{3},{4},{5}' -f [DateTime]::UtcNow.ToString('O'), $phase,
        ([F61ServerRam]::Allocated / 1MB), [long]($m.Available / 1MB),
        [long]($m.CommitAvailable / 1MB), [long]($m.Total / 1MB)))
    return $m
}
try {
    New-Item -ItemType Directory -Path $runDir -Force | Out-Null
    if (Test-Path -LiteralPath $stopFile) { Remove-Item -LiteralPath $stopFile }
    $writer = [IO.StreamWriter]::new((Join-Path $runDir 'memory.csv'), $false, [Text.UTF8Encoding]::new($false))
    $writer.AutoFlush = $true
    $writer.WriteLine('Utc,Phase,AllocatedMiB,AvailableMiB,CommitAvailableMiB,TotalPhysicalMiB')
    $timer = [Diagnostics.Stopwatch]::StartNew()
    Write-RamStatus 'ALLOCATING'
    while ([F61ServerRam]::Allocated -lt ($requested * 1MB)) {
        if ($timer.Elapsed.TotalSeconds -ge $Seconds) { $reason='deadline during allocation'; break }
        $m = Write-RamSample 'ALLOCATING'
        $take = [int][Math]::Min(32, $requested - [F61ServerRam]::Allocated / 1MB)
        if ([double]$m.Available - ($take * 1MB) -lt 2GB -or [double]$m.CommitAvailable - ($take * 1MB) -lt 1GB) {
            $reason = 'reserve reached; requested load not fully allocated'; break
        }
        [F61ServerRam]::Add($take)
        if (Test-Path -LiteralPath $stopFile) { $reason='stop during allocation'; return }
    }
    Write-RamStatus 'READY'
    $null = Write-RamSample 'READY'
    Write-Output ('READY: {0} MiB held on {1}; results: {2}' -f ([F61ServerRam]::Allocated / 1MB), $env:COMPUTERNAME, $runDir)
    Write-Output 'Release: Stop.cmd, Ctrl+C, close this window, or wait for the deadline.'
    while (!$SelfTest -and $timer.Elapsed.TotalSeconds -lt $Seconds) {
        if (Test-Path -LiteralPath $stopFile) { $reason='stop requested'; break }
        $m = Write-RamSample 'HOLDING'
        if ($m.Available -lt 1536MB -or $m.CommitAvailable -lt 768MB) { $reason='automatic release: reserve fell'; break }
        Start-Sleep -Seconds 1
    }
}
catch {
    $reason = 'error: ' + $_.Exception.GetType().Name
    throw
}
finally {
    $held = [F61ServerRam]::Allocated / 1MB
    [F61ServerRam]::Release()
    if ($writer) { $writer.Dispose() }
    if (Test-Path -LiteralPath $runDir) { Write-RamStatus 'RELEASED' }
    $mutex.Dispose()
    Write-Output ('RELEASED {0} MiB: {1}' -f $held, $reason)
}
