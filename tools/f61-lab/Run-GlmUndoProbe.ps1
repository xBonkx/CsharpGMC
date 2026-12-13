param(
    # 'control' = the installed 1.35.30 product DLLs in Manual\app-1.35.30 (default probe target).
    # Otherwise a path relative to the lab root that holds the candidate app (a copy of the
    # installed app whose GMC-Smeta-Next.dll / GmcSmeta.Core.dll are the lab build).
    [Parameter(Mandatory = $true)][string]$App,
    [Parameter(Mandatory = $true)][ValidateSet('Undo', 'SummaryUndo', 'Startup', 'FirstMaterials')][string]$Check,
    # Label of the lab step that owns the evidence folder.
    [ValidatePattern('^[A-Za-z0-9._-]{1,24}$')][string]$Step = 'Step1'
)
# Runs the existing Undo probe (Run-UndoProbe.ps1) against a chosen app folder and stores the
# evidence under Results\GLM\<Step>\probe\. The control DLLs are never modified. The SQL login
# password stays in the existing scripts (read to memory, passed by environment).
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
if (Test-Path -LiteralPath (Join-Path $root 'LAB_CONSTRAINTS.json')) {
    $rules = Get-Content -LiteralPath (Join-Path $root 'LAB_CONSTRAINTS.json') -Raw | ConvertFrom-Json
    if (!$rules.AllowDatabaseDeletion -or !$rules.AllowHostsMutation) { throw 'Legacy auto-cleanup runner disabled by user instruction; use retained-fixture runner.' }
}

if ($App -ne 'control') {
    $appPath = [IO.Path]::GetFullPath((Join-Path $root $App))
    if (!$appPath.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Candidate app must be inside the laboratory' }
    if (!(Test-Path -LiteralPath (Join-Path $appPath 'GmcSmeta.App.Checks.dll'))) { throw 'Candidate app folder has no harness' }
}
$statePath = Join-Path $root 'HANDOFF_STATE.json'
$handoff = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
if ($handoff.Status -ne 'READY' -or ($handoff.ActiveChecks -and @($handoff.ActiveChecks).Count -gt 0)) { throw ('Handoff is not READY: ' + $handoff.Status) }
$manual = Get-Content -LiteralPath (Join-Path $root 'Manual\fixture.json') -Raw | ConvertFrom-Json
if (!$manual.Cleaned) { throw 'Existing manual fixture not cleaned; probe rejected' }
$label = (($App -replace '[\\/:.]', '-') + '-' + $Check)
$evidence = Join-Path $root "Results\GLM\$Step\probe"
New-Item -ItemType Directory -Path $evidence -Force | Out-Null
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Threading;
public static class GlmProbeKeepAwake
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);
    private static Thread _thread; private static ManualResetEventSlim _stop;
    public static void Start()
    {
        if (_thread != null) return;
        _stop = new ManualResetEventSlim(false);
        _thread = new Thread(() =>
        {
            SetThreadExecutionState(0x80000001);
            while (!_stop.Wait(30000)) { }
            SetThreadExecutionState(0x80000000);
        }) { IsBackground = true, Name = "GlmProbeKeepAwake" };
        _thread.Start();
    }
    public static void Stop() { if (_thread == null) return; _stop.Set(); _thread.Join(3000); _thread = null; }
}
'@
$handoff.Status = 'RUNNING'; $handoff.ActiveChecks = @("undo-probe $label"); $handoff.UpdatedUtc = [DateTime]::UtcNow.ToString('O')
$handoff | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $statePath -Encoding utf8
[GlmProbeKeepAwake]::Start()
$before = @(Get-ChildItem -LiteralPath (Join-Path $root 'Results\Background') -Directory -Filter 'probe-*' | ForEach-Object FullName)
$code = 1
try {
    if ($App -ne 'control') { $env:GMC_F61_PROBE_APP = $App } else { $env:GMC_F61_PROBE_APP = $null }
    & (Join-Path $root 'Run-UndoProbe.ps1') -Check $Check
    $code = $LASTEXITCODE
}
finally {
    $env:GMC_F61_PROBE_APP = $null
    [GlmProbeKeepAwake]::Stop()
    $created = @(Get-ChildItem -LiteralPath (Join-Path $root 'Results\Background') -Directory -Filter 'probe-*' | Where-Object { $_.FullName -notin $before })
    $target = $null
    if ($created.Count -eq 1) {
        $target = Join-Path $evidence ($label + '-' + $created[0].Name.Substring('probe-'.Length))
        Move-Item -LiteralPath $created[0].FullName -Destination $target
    }
    if ($target) {
        $tested = if ($App -ne 'control') { [IO.Path]::GetFullPath((Join-Path $root $App)) } else { Join-Path $root 'Manual\app-1.35.30' }
        $hashes = @('GMC-Smeta-Next.dll', 'GmcSmeta.Core.dll', 'GmcSmeta.App.Checks.dll') | ForEach-Object {
            $file = Join-Path $tested $_
            [pscustomobject]@{ Name = $_; Bytes = (Get-Item -LiteralPath $file).Length; Sha256 = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash }
        }
        [ordered]@{ App = $App; Check = $Check; Step = $Step; FinishedUtc = [DateTime]::UtcNow.ToString('O'); ExitCode = $code
            Note = 'Framework-dependent probe on the installed runtime; the product DLLs under test are listed below. Control DLLs are not modified.'
            TestedBinaries = @($hashes) } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $target 'tested-binary.json') -Encoding utf8
    }
    $fixture = Get-Content -LiteralPath (Join-Path $root 'Manual\fixture.json') -Raw | ConvertFrom-Json
    $handoff = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    $handoff.Status = 'READY'; $handoff.ActiveChecks = @()
    $handoff.LastFixtureCleaned = [bool]$fixture.Cleaned
    $hostsNow = (Get-FileHash -LiteralPath 'C:\Windows\System32\drivers\etc\hosts' -Algorithm SHA256).Hash
    $handoff.HostsRestored = $hostsNow -eq (Get-FileHash -LiteralPath (Join-Path $root 'hosts-before-f61.bin') -Algorithm SHA256).Hash
    $handoff.UpdatedUtc = [DateTime]::UtcNow.ToString('O')
    $handoff | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $statePath -Encoding utf8
    Write-Output ('Probe evidence: ' + $target + '  exit=' + $code + '  fixture cleaned=' + $fixture.Cleaned + '  hosts restored=' + $handoff.HostsRestored)
}
if ($code -ne 0) { Write-Output 'Probe reported NEEDS_ATTENTION or failure; compare the log with the control before judging.' }
