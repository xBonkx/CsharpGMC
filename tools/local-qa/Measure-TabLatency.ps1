# Times the first and repeated opening of the document tabs of one running app instance.
# UI thread latency by WM_NULL ping plus process CPU, like Invoke-UiPoke.ps1 in this folder.
# Every step is preceded by a long quiet gap, so a CPU profile or an SQL request capture can be
# cut per click; click times are recorded as QPC ticks (Stopwatch.GetTimestamp), the same clock
# as MonotonicTicks in the app's StartupTrace CSV files.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File Measure-TabLatency.ps1 -AppPid <pid> -OutDir <dir> -Rounds 3 -Scenario contract
#
# Scenario "contract": home tab «Договоры» -> tree «Приложение № 1» -> «ДС № ДЕМО-ДС-1» -> the contract
# document tabs. Scenario "kp": home tab «КП» -> «ДЕМО · Вентиляция» -> «№ ДЕМО-КП-2» -> the KP tabs.
# Tree names belong to the demo test database; adjust them for another data set.
# Read-only for the database: the script only selects tree items and tab buttons.
param(
    [Parameter(Mandatory = $true)][int]$AppPid,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [int]$Rounds = 3,
    [string]$Scenario = 'contract',
    [int]$QuietMs = 3000
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, WindowsBase
Add-Type @"
using System; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class TabQa {
  [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
  [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
  [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  public static int Ping(IntPtr h) { IntPtr r; var sw = System.Diagnostics.Stopwatch.StartNew(); if (SendMessageTimeout(h, 0, IntPtr.Zero, IntPtr.Zero, 2, 5000, out r) == IntPtr.Zero) return -1; return (int)sw.Elapsed.TotalMilliseconds; }
  public static long CpuMs(int pid) { var h = OpenProcess(0x1000, false, pid); if (h == IntPtr.Zero) return -1; try { long c, e, k, u; if (!GetProcessTimes(h, out c, out e, out k, out u)) return -1; return (k + u) / 10000; } finally { CloseHandle(h); } }
}
"@
$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
$log = Join-Path $OutDir ('tabs-' + $Scenario + '.jsonl')
$main = $null
for ($i = 0; $i -lt 100 -and -not $main; $i++) {
    try { $main = $AE::RootElement.FindFirst($TS::Children, (New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $AppPid))) } catch { }
    if (-not $main) { Start-Sleep -Milliseconds 200 }
}
if (-not $main) { throw 'main window not found' }
$hwnd = [IntPtr]$main.Current.NativeWindowHandle
Start-Sleep -Milliseconds 1500
function ById([string]$id) { $main.FindFirst($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::AutomationIdProperty, $id))) }
function ByType([string]$typeName) {
    $t = [System.Windows.Automation.ControlType]::$typeName
    $main.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $t)))
}
function TreeItem([string]$prefix) {
    foreach ($e in (ByType 'TreeItem')) { if ($e.Current.Name.StartsWith($prefix)) { return $e } }
    $null
}
$freq = [Diagnostics.Stopwatch]::Frequency
$script:count = 0
function Wait-Quiet([int]$quietMs, [int]$timeoutMs) {
    $sw = [Diagnostics.Stopwatch]::StartNew(); $lastBusy = 0
    $cpu = [TabQa]::CpuMs($AppPid)
    while ($sw.ElapsedMilliseconds -lt $timeoutMs) {
        $t = $sw.ElapsedMilliseconds
        $lat = [TabQa]::Ping($hwnd)
        $now = [TabQa]::CpuMs($AppPid)
        if ($lat -ge 6 -or $now -ne $cpu) { $lastBusy = $t }
        $cpu = $now
        if (($t - $lastBusy) -ge $quietMs) { return $true }
        Start-Sleep -Milliseconds 15
    }
    return $false
}
function Select-Element($e, [string]$label) {
    $sp = $e.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
    $t0 = [Diagnostics.Stopwatch]::GetTimestamp()
    $sp.Select()
    $t1 = [Diagnostics.Stopwatch]::GetTimestamp()
    $cpu0 = [TabQa]::CpuMs($AppPid)
    $sw = [Diagnostics.Stopwatch]::StartNew(); $maxPing = 0; $lastBusy = 0; $lastCpuBusy = 0
    $lat0 = [TabQa]::Ping($hwnd)
    while ($sw.ElapsedMilliseconds -lt 20000) {
        $t = $sw.ElapsedMilliseconds
        $lat = [TabQa]::Ping($hwnd)
        $cpu = [TabQa]::CpuMs($AppPid)
        if ($lat -gt $maxPing) { $maxPing = $lat }
        if ($lat -ge 6) { $lastBusy = $t }
        if ($cpu -ne $script:prevCpu -and $script:prevCpu -ge 0) { $lastCpuBusy = $t }
        $script:prevCpu = $cpu
        if (($t - [Math]::Max($lastBusy, $lastCpuBusy)) -ge 400) { break }
        Start-Sleep -Milliseconds 5
    }
    $settle = $sw.ElapsedMilliseconds
    $script:count++
    $rec = [ordered]@{
        n = $script:count; label = $label; utc = [DateTime]::UtcNow.ToString('O'); qpc = $t0; qpcEnd = $t1; freq = $freq
        invokeMs = [Math]::Round(($t1 - $t0) * 1000.0 / $freq, 1); settleMs = $settle; maxPingMs = $maxPing; lastPingMs = $lastBusy; lastCpuMs = $lastCpuBusy
        cpuMs = [TabQa]::CpuMs($AppPid) - $cpu0
    }
    ($rec | ConvertTo-Json -Compress) | Out-File -LiteralPath $log -Encoding utf8 -Append
    '#{0,-3} {1,-34} select {2,5} ms | busy to {3,5} ms (cpu to {4,5}) | longest freeze {5,4} ms | processor {6,4} ms' -f $script:count, $label, $rec.invokeMs, $lastBusy, $lastCpuBusy, $maxPing, $rec.cpuMs | Write-Host
}
function Step($e, [string]$label) {
    if (-not $e) { throw ('element not found: ' + $label) }
    [void](Wait-Quiet $QuietMs 30000)
    Select-Element $e $label
}
$script:prevCpu = -1
function Expand-Collapsed {
    # Children of a lazy node appear only after it is expanded; selection alone may reload it.
    foreach ($e in @((ByType 'TreeItem'))) {
        try {
            $ec = $e.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
            if ($ec.Current.ExpandCollapseState -eq [System.Windows.Automation.ExpandCollapseState]::Collapsed) { $ec.Expand() }
        } catch { }
    }
}
function Open-Tree([string]$prefix, [string]$label) {
    $e = $null
    for ($i = 0; $i -lt 12 -and -not $e; $i++) {
        $e = TreeItem $prefix
        if (-not $e) { Expand-Collapsed; Start-Sleep -Milliseconds 700 }
    }
    if ($e) {
        $ec = $e.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
        if ($ec.Current.ExpandCollapseState -eq [System.Windows.Automation.ExpandCollapseState]::Collapsed) { $ec.Expand(); Start-Sleep -Milliseconds 800 }
    }
    Step $e $label
    Start-Sleep -Milliseconds 400
    Expand-Collapsed
}
try {
    [void](Wait-Quiet 1500 60000)
    if ($Scenario -eq 'contract') {
        # The annex contract sits in the home tab «Договоры»: application -> annex contract.
        Step (ById 'ContractsMode') 'home tab Contracts'
        Open-Tree 'Приложение № 1' 'tree: application 1'
        Open-Tree 'ДС № ДЕМО-ДС-1' 'open annex contract'
        for ($r = 1; $r -le $Rounds; $r++) {
            foreach ($id in @('ContractCostsTab', 'ContractProcurementTab', 'ContractShipmentsTab', 'ContractActsTab', 'ContractEstimateTab', 'ContractCostsTab', 'ContractSummaryModeTab', 'ContractTotalsModeTab', 'ContractMaterialsModeTab')) {
                Step (ById $id) ('round ' + $r + ' ' + $id)
            }
        }
    }
    elseif ($Scenario -eq 'kp') {
        Step (ById 'KpMode') 'home tab KP'
        Open-Tree 'ДЕМО · Вентиляция' 'tree: object'
        Open-Tree '№ ДЕМО-КП-2' 'open big KP 2500'
        for ($r = 1; $r -le $Rounds; $r++) {
            foreach ($id in @('MaterialsModeTab', 'SummaryModeTab', 'TotalsModeTab', 'EstimateModeTab')) {
                Step (ById $id) ('round ' + $r + ' ' + $id)
            }
        }
    }
}
catch {
    ('ERROR ' + $_.Exception.Message) | Out-File -LiteralPath $log -Encoding utf8 -Append
    throw
}
