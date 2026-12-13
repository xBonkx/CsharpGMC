param(
    # 'control' = the installed 1.35.30 product DLLs in Manual\app-1.35.30. Otherwise a path relative to
    # the lab root that holds the candidate app (a copy of the installed app whose GMC-Smeta-Next.dll /
    # GmcSmeta.Core.dll are the lab build). Control DLLs are never modified.
    [Parameter(Mandatory = $true)][string]$App,
    # Expected behaviour of the application under test; defaults from -App.
    [ValidateSet('control', 'candidate')][string]$Expect = '',
    # Cost tab whose queue writes: the Summary or the Materials one.
    [ValidateSet('Summary', 'Materials')][string]$Tab = 'Summary',
    # Label of the lab step that owns the evidence folder.
    [ValidatePattern('^[A-Za-z0-9._-]{1,24}$')][string]$Step = 'Step3'
)
# Two-process readback check of the "Summary" cost-tab queue on one owned synthetic fixture.
#   role a: a real WPF client (product DLLs of -App) writing through the ordinary queue;
#   role b: a colleague process that commits under the same writer-lock protocol right behind the
#           client's transaction (or before it), so the narrow readback window is hit every time.
# The SQL login password stays in memory and reaches the children through their environment only.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
if (Test-Path -LiteralPath (Join-Path $root 'LAB_CONSTRAINTS.json')) {
    $rules = Get-Content -LiteralPath (Join-Path $root 'LAB_CONSTRAINTS.json') -Raw | ConvertFrom-Json
    if (!$rules.AllowDatabaseDeletion -or !$rules.AllowHostsMutation) { throw 'Legacy auto-cleanup runner disabled by user instruction; use retained-fixture runner.' }
}

if ($Expect -eq '') { $Expect = 'control'; if ($App -ne 'control') { $Expect = 'candidate' } }
$appFolder = Join-Path $root 'Manual\app-1.35.30'
$appSetting = $null
if ($App -ne 'control') {
    $appFolder = [IO.Path]::GetFullPath((Join-Path $root $App))
    if (!$appFolder.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Candidate app must be inside the laboratory' }
    if (!(Test-Path -LiteralPath (Join-Path $appFolder 'GmcSmeta.App.Checks.dll'))) { throw 'Candidate app folder has no harness' }
    $appSetting = $App
}
$probe = Join-Path $root 'Probe\bin\Release\net10.0-windows\F61.Probe.exe'
if (!(Test-Path -LiteralPath $probe)) { throw 'Probe is not built' }
$statePath = Join-Path $root 'HANDOFF_STATE.json'
$handoff = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
if ($handoff.Status -ne 'READY' -or ($handoff.ActiveChecks -and @($handoff.ActiveChecks).Count -gt 0)) { throw ('Handoff is not READY: ' + $handoff.Status) }
$fixturePath = Join-Path $root 'Manual\fixture.json'
$manual = Get-Content -LiteralPath $fixturePath -Raw | ConvertFrom-Json
if (!$manual.Cleaned) { throw 'Existing manual fixture not cleaned; pair rejected' }
$load = @(Get-Process -Name 'GmcSmeta.App.Checks', 'GmcSmeta.Pilot.E2E', 'GMC-Smeta-Next', 'F61.Probe' -ErrorAction SilentlyContinue)
if ($load.Count) { throw 'A load process is still running' }
$label = (($App -replace '[\\/:.]', '-') + '-' + $Expect + '-' + $Tab)
$evidence = Join-Path $root ("Results\GLM\$Step\pair\" + $label + '-' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ'))
$sync = Join-Path $evidence 'sync'
New-Item -ItemType Directory -Path $sync -Force | Out-Null
Add-Type -AssemblyName System.Data
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class GlmPairKeepAwake
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);
    private static System.Threading.Thread _thread; private static System.Threading.ManualResetEventSlim _stop;
    public static void Start()
    {
        if (_thread != null) return;
        _stop = new System.Threading.ManualResetEventSlim(false);
        _thread = new System.Threading.Thread(() =>
        {
            SetThreadExecutionState(0x80000001);
            while (!_stop.Wait(30000)) { }
            SetThreadExecutionState(0x80000000);
        }) { IsBackground = true, Name = "GlmPairKeepAwake" };
        _thread.Start();
    }
    public static void Stop() { if (_thread == null) return; _stop.Set(); _thread.Join(3000); _thread = null; }
}
public static class GlmPairLaunch
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct SI { public int cb; public string reserved; public string desktop; public string title; public int x, y, xSize, ySize, xChars, yChars, fill, flags; public short show, reserved2; public IntPtr reservedPtr, input, output, error; }
    [StructLayout(LayoutKind.Sequential)] public struct PI { public IntPtr process, thread; public int pid, tid; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);
    [DllImport("user32.dll")] public static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool CreateProcess(string app, string cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string cwd, ref SI si, out PI pi);
    [DllImport("kernel32.dll")] public static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32.dll")] public static extern bool GetExitCodeProcess(IntPtr process, out uint code);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);
}
'@
$handoff.Status = 'RUNNING'; $handoff.ActiveChecks = @("readback-pair $label"); $handoff.UpdatedUtc = [DateTime]::UtcNow.ToString('O')
$handoff | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $statePath -Encoding utf8
[GlmPairKeepAwake]::Start()
$ownsAttempt = $false
$result = [ordered]@{ App = $App; Expect = $Expect; Tab = $Tab; Step = $Step; Status = 'BLOCKED'; ExitA = -1; ExitB = -1; AssertionsPassed = 0; Cleaned = $false; Evidence = '' }
$childKeys = @('GMC_F61_RP_ROLE', 'GMC_F61_RP_CONNECTION', 'GMC_F61_RP_NONCE', 'GMC_F61_RP_SYNC', 'GMC_F61_RP_EXPECT', 'GMC_F61_RP_TAB',
    'GMC_F61_PROBE_APP', 'GMC_RATE_TEST_ISOLATED_DESKTOP', 'GMC_SMETA_NO_UPDATE', 'GMC_SMETA_AUTO_RESTART')
try {
    Move-Item -LiteralPath $fixturePath -Destination (Join-Path $evidence 'previous-fixture.json')
    $ownsAttempt = $true
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Manual\Manual-F61.ps1') -Mode Setup -BackgroundFixture -CanonicalFormulas
    if ($LASTEXITCODE -ne 0) { throw 'Fixture setup failed' }
    $fixture = Get-Content -LiteralPath $fixturePath -Raw | ConvertFrom-Json
    if (!$fixture.Seeded -or $fixture.Cleaned -or $fixture.Database -notmatch '^GmcSmetaPilot_E2E_[0-9a-f]{12}$') { throw 'Owned pair fixture required' }
    $builder = New-Object System.Data.SqlClient.SqlConnectionStringBuilder
    $builder['Data Source'] = 'tcp:WIN-PJILKU9M5U1,14333'
    $builder['Initial Catalog'] = $fixture.Database
    $builder['User ID'] = 'gmc_f61_runner'
    $builder['Password'] = (Get-Content -LiteralPath (Join-Path $root 'Private\runner-password.txt') -Raw).Trim()
    $builder['Encrypt'] = $true; $builder['TrustServerCertificate'] = $false; $builder['Pooling'] = $false; $builder['Connect Timeout'] = 5
    $builder['Application Name'] = 'F61 readback pair lab check'
    $env:GMC_F61_RP_CONNECTION = $builder.ConnectionString
    $builder.Clear()
    $env:GMC_F61_RP_NONCE = $fixture.Nonce
    $env:GMC_F61_RP_SYNC = $sync
    $env:GMC_F61_RP_EXPECT = $Expect
    $env:GMC_F61_RP_TAB = $Tab
    [Environment]::SetEnvironmentVariable('GMC_F61_PROBE_APP', $appSetting)
    $env:GMC_RATE_TEST_ISOLATED_DESKTOP = '1'
    $env:GMC_SMETA_NO_UPDATE = '1'; $env:GMC_SMETA_AUTO_RESTART = '0'
    $env:GMC_SMETA_SQL_CONNECTION = $null
    $desktopName = 'GmcIsolatedQa_' + [guid]::NewGuid().ToString('N')
    $desktop = [GlmPairLaunch]::CreateDesktop($desktopName, [IntPtr]::Zero, [IntPtr]::Zero, 0, 0x10000000, [IntPtr]::Zero)
    if ($desktop -eq [IntPtr]::Zero) { throw 'CreateDesktop failed' }
    $started = @()
    try {
        foreach ($role in @('a', 'b')) {
            # Each child inherits the environment of this process at the moment it is created.
            $env:GMC_F61_RP_ROLE = $role
            $si = New-Object GlmPairLaunch+SI
            $si.cb = [Runtime.InteropServices.Marshal]::SizeOf($si)
            $si.desktop = $desktopName; $si.flags = 1; $si.show = 0
            $pi = New-Object GlmPairLaunch+PI
            $log = Join-Path $evidence ('pair-' + $role + '.log')
            $command = 'cmd.exe /d /s /c ""' + $probe + '" --readback-pair-probe > "' + $log + '" 2>&1"'
            if (![GlmPairLaunch]::CreateProcess($env:ComSpec, $command, [IntPtr]::Zero, [IntPtr]::Zero, $false, 0, [IntPtr]::Zero, $root, [ref]$si, [ref]$pi)) {
                throw ('CreateProcess failed: ' + [Runtime.InteropServices.Marshal]::GetLastWin32Error())
            }
            $started += [pscustomobject]@{ Role = $role; Handle = $pi.process; Thread = $pi.thread; ProcessId = $pi.pid; Log = $log }
        }
    }
    finally {
        foreach ($key in $childKeys) { [Environment]::SetEnvironmentVariable($key, $null) }
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(420)
    $pending = @($started)
    while ($pending.Count -gt 0) {
        $waiting = @()
        foreach ($item in $pending) { if ([GlmPairLaunch]::WaitForSingleObject($item.Handle, 500) -eq 258) { $waiting += $item } }
        $pending = $waiting
        if ($pending.Count -gt 0 -and [DateTime]::UtcNow -gt $deadline) {
            # Only the two process trees started above are stopped; SQL sessions are never killed.
            foreach ($item in $pending) { & taskkill.exe /PID $item.ProcessId /T /F | Out-Null }
            throw 'Readback pair exceeded the time limit'
        }
    }
    foreach ($item in $started) {
        [uint32]$code = 0
        [void][GlmPairLaunch]::GetExitCodeProcess($item.Handle, [ref]$code)
        if ($item.Role -eq 'a') { $result.ExitA = $code } else { $result.ExitB = $code }
        [void][GlmPairLaunch]::CloseHandle($item.Handle); [void][GlmPairLaunch]::CloseHandle($item.Thread)
    }
    [void][GlmPairLaunch]::CloseDesktop($desktop)
    $textA = [IO.File]::ReadAllText(($started | Where-Object Role -eq 'a').Log)
    $textB = [IO.File]::ReadAllText(($started | Where-Object Role -eq 'b').Log)
    $lines = @($textA -split "`r?`n" | Where-Object { $_ -match '^(PASS: RP |PAIR ASSERTION|READBACK_PAIR_A_(FAILED|SUMMARY|DRAIN))' })
    $lines | ForEach-Object { Write-Output $_ }
    $result.AssertionsPassed = @($lines | Where-Object { $_ -like 'PASS: RP *' }).Count
    $result.Status = if ($result.ExitA -eq 0 -and $result.ExitB -eq 0 -and $textA.Contains('PASS: READBACK_PAIR_A_COMPLETE') -and
        $textB.Contains('PASS: READBACK_PAIR_B_COMPLETE') -and !$textA.Contains('PAIR ASSERTION')) { 'PASS' } else { 'NEEDS_ATTENTION' }
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Manual\Capture-F61Snapshot.ps1') -Out (Join-Path $evidence 'snapshot-after.txt')
}
finally {
    foreach ($key in $childKeys) { [Environment]::SetEnvironmentVariable($key, $null) }
    if ($ownsAttempt -and (Test-Path -LiteralPath $fixturePath)) {
        # No load process may remain before the owned fixture is dropped.
        $left = @(Get-Process -Name 'F61.Probe' -ErrorAction SilentlyContinue)
        if ($left.Count) { Start-Sleep -Seconds 5 }
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Manual\Manual-F61.ps1') -Mode Cleanup
        if (Test-Path -LiteralPath $fixturePath) {
            Copy-Item -LiteralPath $fixturePath -Destination $evidence
            $state = Get-Content -LiteralPath $fixturePath -Raw | ConvertFrom-Json
            $result.Cleaned = [bool]$state.Cleaned
            if (!$result.Cleaned -and $result.Status -eq 'PASS') { $result.Status = 'CLEANUP_UNCONFIRMED' }
        }
    }
    if ($result.Status -eq 'BLOCKED') { $result.Status = 'NEEDS_ATTENTION' }
    $result.Evidence = $evidence
    $result | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $evidence 'result.json') -Encoding utf8
    $tested = @('GMC-Smeta-Next.dll', 'GmcSmeta.Core.dll', 'GmcSmeta.App.Checks.dll') | ForEach-Object {
        $file = Join-Path $appFolder $_
        [pscustomobject]@{ Name = $_; Bytes = (Get-Item -LiteralPath $file).Length; Sha256 = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash }
    }
    [ordered]@{ App = $App; Expect = $Expect; FinishedUtc = [DateTime]::UtcNow.ToString('O')
        Note = 'Framework-dependent probe on the installed runtime; the product DLLs under test are listed below. Control DLLs are not modified.'
        TestedBinaries = @($tested) } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $evidence 'tested-binary.json') -Encoding utf8
    [GlmPairKeepAwake]::Stop()
    $fixtureNow = Get-Content -LiteralPath $fixturePath -Raw | ConvertFrom-Json
    $handoff = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    $handoff.Status = 'READY'; $handoff.ActiveChecks = @()
    $handoff.LastFixtureCleaned = [bool]$fixtureNow.Cleaned
    $handoff.HostsRestored = (Get-FileHash -LiteralPath 'C:\Windows\System32\drivers\etc\hosts' -Algorithm SHA256).Hash -eq (Get-FileHash -LiteralPath (Join-Path $root 'hosts-before-f61.bin') -Algorithm SHA256).Hash
    $handoff.UpdatedUtc = [DateTime]::UtcNow.ToString('O')
    $handoff | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $statePath -Encoding utf8
    Write-Output ('Readback pair: ' + $result.Status + '  exit a=' + $result.ExitA + ' b=' + $result.ExitB + '  cleaned=' + $result.Cleaned + '  hosts restored=' + $handoff.HostsRestored)
    Write-Output ('Evidence: ' + $evidence)
}
if ($result.Status -eq 'PASS' -and $result.Cleaned) { exit 0 }
exit 1
