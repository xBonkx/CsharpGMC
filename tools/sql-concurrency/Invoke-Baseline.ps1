[CmdletBinding()]
param([switch]$ProtocolProbe, [switch]$LegacyBatchProbe, [switch]$ProcurementBatchProbe, [switch]$Schema32Review, [switch]$Schema32NoteWriter, [switch]$WithWpf, [switch]$R66SingleNoteObservation)
if (([int]$ProtocolProbe.IsPresent + [int]$LegacyBatchProbe.IsPresent + [int]$ProcurementBatchProbe.IsPresent + [int]$Schema32Review.IsPresent + [int]$Schema32NoteWriter.IsPresent) -gt 1) { throw "Choose one bounded probe mode" }
if ($WithWpf -and -not ($ProtocolProbe -or $Schema32NoteWriter)) { throw "WithWpf requires ProtocolProbe or Schema32NoteWriter" }
if ($R66SingleNoteObservation -and ($ProtocolProbe -or $LegacyBatchProbe -or $ProcurementBatchProbe -or $Schema32Review -or $WithWpf)) { throw "R66 observation requires plain baseline or Schema32NoteWriter without WPF" }
$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$taskRun = Join-Path $taskRoot ('artifacts/sql-concurrency/baseline-' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ'))
New-Item -ItemType Directory -Path $taskRun | Out-Null
$taskLocalDb = Get-Command SqlLocalDB.exe -ErrorAction Stop
$taskInstance = 'GmcSqlConcur_' + [guid]::NewGuid().ToString('N').Substring(0, 8)
$taskState = [ordered]@{ Instance = $taskInstance; Created = $false; Retained = $true; Stopped = $false; Deleted = $false; HostsTouched = $false }
$taskPreviousAdmin = $env:GMC_SQL_CONCUR_ADMIN
$taskPreviousOut = $env:GMC_SQL_CONCUR_OUT
$taskPreviousSha = $env:GMC_SQL_CONCUR_SHA
$taskPreviousPilotReport = $env:GMC_PILOT_E2E_REPORT_DIR
$taskPreviousWpfExe = $env:GMC_S1_WPF_CHECK_EXE
$taskMayHaveWpfChild = ($ProtocolProbe.IsPresent -or $Schema32NoteWriter.IsPresent) -and ($WithWpf.IsPresent -or -not [string]::IsNullOrWhiteSpace($taskPreviousWpfExe))
$taskRunnerSucceeded = $false
try {
    if ($WithWpf) {
        & dotnet build (Join-Path $taskRoot 'tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj') --nologo -v quiet
        if ($LASTEXITCODE -ne 0) { throw 'Owned WPF harness build failed' }
        $env:GMC_S1_WPF_CHECK_EXE = Join-Path $taskRoot 'tests/GmcSmeta.App.Checks/bin/Debug/net10.0-windows/GmcSmeta.App.Checks.exe'
    }
    if ($taskMayHaveWpfChild -and (-not (Test-Path -LiteralPath $env:GMC_S1_WPF_CHECK_EXE -PathType Leaf) -or
        [IO.Path]::GetFileName($env:GMC_S1_WPF_CHECK_EXE) -ine 'GmcSmeta.App.Checks.exe')) {
        throw 'Explicit built App.Checks executable required before creating LocalDB'
    }
    $taskProject = if ($ProcurementBatchProbe) { 'GmcSmeta.Procurement.SqlChecks' } else { 'GmcSmeta.Pilot.E2E' }
    & dotnet build (Join-Path $taskRoot ('tests/' + $taskProject + '/' + $taskProject + '.csproj')) --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'Baseline harness build failed' }
    & $taskLocalDb.Source create $taskInstance
    if ($LASTEXITCODE -ne 0) { throw 'Dedicated LocalDB creation failed' }
    $taskState.Created = $true
    & $taskLocalDb.Source start $taskInstance
    if ($LASTEXITCODE -ne 0) { throw 'Dedicated LocalDB start failed' }
    $env:GMC_SQL_CONCUR_ADMIN = "Data Source=(localdb)\$taskInstance;Initial Catalog=master;Integrated Security=True;Encrypt=False"
    $env:GMC_SQL_CONCUR_OUT = $taskRun
    $env:GMC_SQL_CONCUR_SHA = (& git -C $taskRoot rev-parse HEAD).Trim()
    $env:GMC_PILOT_E2E_REPORT_DIR = $taskRun
    $taskMode = if ($ProcurementBatchProbe) { '--retained-s1' } elseif ($LegacyBatchProbe) { '--sql-concurrency-legacy-batch-probe' } elseif ($ProtocolProbe) { '--sql-concurrency-protocol-probe' } elseif ($Schema32Review) { '--sql-concurrency-schema32-review' } elseif ($Schema32NoteWriter) { '--sql-concurrency-schema32-note-writer' } else { '--sql-concurrency-baseline' }
    $taskArgs = @($taskMode)
    if ($R66SingleNoteObservation) { $taskArgs += '--r66-single-note-observation' }
    & dotnet (Join-Path $taskRoot ('tests/' + $taskProject + '/bin/Debug/net10.0/' + $taskProject + '.dll')) @taskArgs
    if ($LASTEXITCODE -ne 0) { throw ('Baseline failed; evidence and database retained: ' + $taskRun) }
    $taskRunnerSucceeded = $true
} finally {
    $env:GMC_SQL_CONCUR_ADMIN = $taskPreviousAdmin
    $env:GMC_SQL_CONCUR_OUT = $taskPreviousOut
    $env:GMC_SQL_CONCUR_SHA = $taskPreviousSha
    $env:GMC_PILOT_E2E_REPORT_DIR = $taskPreviousPilotReport
    $env:GMC_S1_WPF_CHECK_EXE = $taskPreviousWpfExe
    if ($taskState.Created -and $taskMayHaveWpfChild -and -not $taskRunnerSucceeded) {
        # The child may have a pending SQL COMMIT. Do not stop its server.
        $taskState['RetainedRunningForInspection'] = $true
        Write-Warning ('Owned protocol fixture left running; inspect and drain the WPF child before stopping: ' + $taskInstance)
    } elseif ($taskState.Created) {
        # Stop only the exact instance created above; preserve its database files and registration.
        & $taskLocalDb.Source stop $taskInstance
        $taskState.Stopped = $LASTEXITCODE -eq 0
    }
    $taskState | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $taskRun 'instance.json') -Encoding utf8
    Write-Output ('Retained baseline: ' + $taskRun)
}
