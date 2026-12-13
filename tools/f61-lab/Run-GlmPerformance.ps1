param(
    # Benchmark package name under Benchmarks\ (any lab variant; control packages work too).
    [Parameter(Mandatory = $true)][ValidatePattern('^[A-Za-z0-9]{3,24}$')][string]$Variant,
    [ValidateRange(1, 3)][int]$Repeats = 3,
    # Optional label appended to the result folder (e.g. pass number in an alternating A/B block).
    [ValidatePattern('^[A-Za-z0-9._-]{0,24}$')][string]$Tag = '',
    [switch]$DetailedTrace
)
# One F61 home series of a benchmark package: 2 real WPF processes, 2501 rows per document,
# dedicated GMCF61:14333, fresh fixture per run, cleanup confirmed by the harness evidence.
# Same conditions as Run-Performance.ps1; differences: results go to Results\GLM, the handoff
# state is closed for the series, the system is kept out of idle sleep, and leftover pilot
# databases are checked read-only through the same strict-TLS login before hosts is restored.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
if (Test-Path -LiteralPath (Join-Path $root 'LAB_CONSTRAINTS.json')) {
    $rules = Get-Content -LiteralPath (Join-Path $root 'LAB_CONSTRAINTS.json') -Raw | ConvertFrom-Json
    if (!$rules.AllowDatabaseDeletion -or !$rules.AllowHostsMutation) { throw 'Legacy auto-cleanup runner disabled by user instruction; use retained-fixture runner.' }
}

$package = Join-Path $root "Benchmarks\$Variant"
if (!(Test-Path -LiteralPath (Join-Path $package 'Run-F61HomeSeries.ps1'))) { throw "Unknown variant: $Variant" }
$stamp = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ')
$name = $Variant + '-' + $stamp + $(if ($Tag) { '-' + $Tag } else { '' })
$destination = Join-Path $root ('Results\GLM\runs\' + $name)
$statePath = Join-Path $root 'HANDOFF_STATE.json'
$hostsPath = 'C:\Windows\System32\drivers\etc\hosts'
$handoff = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
if ($handoff.Status -ne 'READY' -or ($handoff.ActiveChecks -and @($handoff.ActiveChecks).Count -gt 0)) {
    throw ('Handoff is not READY: ' + $handoff.Status + ' ' + (@($handoff.ActiveChecks) -join ','))
}
$busy = @(Get-Process -Name 'GmcSmeta.App.Checks', 'GmcSmeta.Pilot.E2E', 'GMC-Smeta-Next' -ErrorAction SilentlyContinue)
if ($busy.Count -gt 0) { throw ('Load processes are already running: ' + (($busy | ForEach-Object Id) -join ',')) }
$manual = Get-Content -LiteralPath (Join-Path $root 'Manual\fixture.json') -Raw | ConvertFrom-Json
if (!$manual.Cleaned) { throw 'Existing manual fixture not cleaned; series rejected' }

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Threading;
public static class GlmKeepAwake
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);
    private const uint EsContinuous = 0x80000000, EsSystemRequired = 0x00000001;
    private static Thread _thread; private static ManualResetEventSlim _stop;
    // Keeps the system out of idle sleep while the series runs. No power plan is changed;
    // the request is released on Stop() and belongs to this process only.
    public static void Start()
    {
        if (_thread != null) return;
        _stop = new ManualResetEventSlim(false);
        _thread = new Thread(() =>
        {
            SetThreadExecutionState(EsContinuous | EsSystemRequired);
            while (!_stop.Wait(30000)) { }
            SetThreadExecutionState(EsContinuous);
        }) { IsBackground = true, Name = "GlmKeepAwake" };
        _thread.Start();
    }
    public static void Stop()
    {
        if (_thread == null) return;
        _stop.Set(); _thread.Join(3000); _thread = null;
    }
}
'@
Add-Type -AssemblyName System.Data

$handoff.Status = 'RUNNING'
$handoff.ActiveChecks = @($name)
$handoff.UpdatedUtc = [DateTime]::UtcNow.ToString('O')
$handoff | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $statePath -Encoding utf8
[GlmKeepAwake]::Start()
$original = [IO.File]::ReadAllBytes($hostsPath)
$temporary = [byte[]]($original + [Text.Encoding]::ASCII.GetBytes("`r`n192.168.101.13 WIN-PJILKU9M5U1 # temporary F61 performance comparison`r`n"))
$exitCode = 1
$lastCleaned = $null; $lastFixture = $null
try {
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    [IO.File]::WriteAllBytes((Join-Path $destination 'hosts-original.bin'), $original)
    [IO.File]::WriteAllBytes($hostsPath, $temporary)
    Clear-DnsClientCache
    $env:GMC_F61_NET_PASSWORD = (Get-Content -LiteralPath (Join-Path $root 'Private\runner-password.txt') -Raw).Trim()
    $env:GMC_SMETA_NO_UPDATE = '1'
    $before = @(Get-ChildItem -LiteralPath $package -Filter 'F61-Series-*.zip' | ForEach-Object Name)
    $seriesArgs = @{ HomeServer = 'WIN-PJILKU9M5U1'; HomePort = 14333; SqlLogin = $true; Repeats = $Repeats; DetailedTrace = [bool]$DetailedTrace }
    & (Join-Path $package 'Run-F61HomeSeries.ps1') @seriesArgs
    $exitCode = $LASTEXITCODE
    $env:GMC_F61_NET_PASSWORD = $null
    Get-ChildItem -LiteralPath $package -Filter 'F61-Series-*.zip' | Where-Object { $_.Name -notin $before } | Copy-Item -Destination $destination
    $last = Get-ChildItem -LiteralPath (Join-Path $package 'outputs') -Directory -Filter 'f61-series-*' |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($last) { Copy-Item -LiteralPath $last.FullName -Destination $destination -Recurse }
    if ($last) {
        # Nested Join-Path: Windows PowerShell 5.1 has no third positional ChildPath.
        $seriesName = Split-Path $last.FullName -Leaf
        $seriesFile = Join-Path (Join-Path $destination $seriesName) 'series.json'
        if (Test-Path -LiteralPath $seriesFile) {
            $series = Get-Content -LiteralPath $seriesFile -Raw | ConvertFrom-Json
            foreach ($step in @($series.Steps | Where-Object { $_.Mode -eq 'Test' })) {
                $lastCleaned = $step.Cleaned
                $evidenceFile = Join-Path (Join-Path $destination $seriesName) ('{0:00}-Test\evidence.json' -f $step.Step)
                if (Test-Path -LiteralPath $evidenceFile) {
                    $lastFixture = (Get-Content -LiteralPath $evidenceFile -Raw | ConvertFrom-Json).Database
                }
                Write-Output ('{0} step {1}: data={2} cleaned={3} queue={4:N1} opening={5:N1} edit={6:N1} admission={7:N1} load={8:N1}' -f `
                    $name, $step.Step, $step.DataStatus, $step.Cleaned, $step.QueueMaxMs, $step.OpeningGapMaxMs, $step.EditGapMaxMs, $step.AdmissionMaxMs, $step.DocumentLoadMaxMs)
            }
            Write-Output ('{0}: status={1} latency={2} accepted={3}/{4}' -f $name, $series.Status, $series.LatencyStatus, $series.AcceptedRuns, $series.RequestedRuns)
        }
    }
    # Read-only proof that the series left no pilot database behind (same login, strict TLS).
    $builder = New-Object System.Data.SqlClient.SqlConnectionStringBuilder
    $builder['Data Source'] = 'tcp:WIN-PJILKU9M5U1,14333'; $builder['Initial Catalog'] = 'master'
    $builder['User ID'] = 'gmc_f61_runner'; $builder['Password'] = (Get-Content -LiteralPath (Join-Path $root 'Private\runner-password.txt') -Raw).Trim()
    $builder['Encrypt'] = $true; $builder['TrustServerCertificate'] = $false; $builder['Connect Timeout'] = 15
    $left = @(); $leftoverCheck = 'not run'
    $connection = New-Object System.Data.SqlClient.SqlConnection -ArgumentList $builder.ConnectionString
    $builder.Clear()
    try {
        $connection.Open()
        $command = $connection.CreateCommand()
        $command.CommandText = "SELECT name FROM sys.databases WHERE name LIKE N'GmcSmetaPilot[_]%' ORDER BY name"
        $reader = $command.ExecuteReader()
        while ($reader.Read()) { $left += $reader.GetString(0) }
        $reader.Close()
        $leftoverCheck = 'ok'
    } catch { $leftoverCheck = 'unavailable: ' + $_.Exception.GetBaseException().GetType().Name }
    finally { $connection.Dispose() }
    Write-Output ('Leftover pilot databases visible to the runner login: ' + $(if ($left.Count) { $left -join ', ' } else { 'none' }) + ' (check ' + $leftoverCheck + ')')
    if ($lastCleaned -ne $true -or $left.Count -gt 0) { $exitCode = 1 }
}
finally {
    $env:GMC_F61_NET_PASSWORD = $null
    $hostsRestored = $false
    if ([Convert]::ToBase64String([IO.File]::ReadAllBytes($hostsPath)) -eq [Convert]::ToBase64String($temporary)) {
        [IO.File]::WriteAllBytes($hostsPath, $original); Clear-DnsClientCache; $hostsRestored = $true
        Write-Output 'Original hosts restored'
    } else { Write-Output 'Hosts changed concurrently; preserved for review' }
    [GlmKeepAwake]::Stop()
    $handoff = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    $handoff.Status = 'READY'
    $handoff.ActiveChecks = @()
    $handoff.HostsRestored = $hostsRestored
    if ($lastFixture) { $handoff.LastNetworkFixture = $lastFixture }
    if ($null -ne $lastCleaned) { $handoff.LastFixtureCleaned = [bool]$lastCleaned }
    $handoff.UpdatedUtc = [DateTime]::UtcNow.ToString('O')
    $handoff | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $statePath -Encoding utf8
    Write-Output ('Results: ' + $destination)
}
if ($exitCode -ne 0) { throw ('Series did not complete cleanly; see ' + $destination) }
