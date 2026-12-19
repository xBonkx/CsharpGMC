#requires -Version 7.0
[CmdletBinding(PositionalBinding=$false)]
param([string]$RepoRoot = (Split-Path (Split-Path $PSScriptRoot)), [switch]$RunSql)
$ErrorActionPreference = 'Stop'
$profileId = 's01-kp-copy-undo-v1'
$run = Join-Path ([IO.Path]::GetTempPath()) ('GmcSmeta-KpCopyUndo-' + [guid]::NewGuid().ToString('N'))
$reportPath = Join-Path $run 'run.json'
[void][IO.Directory]::CreateDirectory($run)
$report = [ordered]@{
    Profile = $profileId; Result = 'REFUSED'; Stage = 'source'; ExitCode = 2
    SqlAttempted = $false; Instance = $null; Database = $null; NativeExit = $null
    FailureSqlNumber = $null; Detail = ''; Cases = @()
}
function Save-Report {
    $report | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $reportPath -Encoding utf8
}
function Set-Stage([string]$stage) {
    $report.Stage = $stage
    $report.NativeExit = $null
    Save-Report
}
function Refuse([string]$detail) {
    $report.Detail = $detail
    throw [InvalidOperationException]::new($detail)
}
function Assert-LocalPath([string]$path) {
    if ($IsWindows -and $path -cnotmatch '^[A-Za-z]:\\') { Refuse 'Choose a local source directory, not a network or device path.' }
    for ($cursor = $path; $cursor; ) {
        $item = Get-Item -LiteralPath $cursor -Force
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { Refuse 'Source redirects are not supported.' }
        $parent = [IO.Directory]::GetParent($cursor)
        $cursor = if ($parent) { $parent.FullName }
    }
}
function Invoke-Checked([string]$tool, [string[]]$arguments, [int]$seconds, [hashtable]$variables = @{}) {
    $start = [Diagnostics.ProcessStartInfo]::new($tool)
    $start.WorkingDirectory = $root
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($arg in $arguments) { [void]$start.ArgumentList.Add($arg) }
    foreach ($key in @($start.Environment.Keys)) { if ($key -ilike 'GMC_*') { [void]$start.Environment.Remove($key) } }
    $start.Environment['DOTNET_CLI_TELEMETRY_OPTOUT'] = '1'
    $start.Environment['DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE'] = 'true'
    foreach ($key in $variables.Keys) { $start.Environment[$key] = $variables[$key] }
    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit($seconds * 1000)) {
            # Never kill a process that may still be committing SQL or stop/delete its instance.
            Refuse "Process timed out (PID $($process.Id)); do not rerun or stop SQL until inspected."
        }
        $report.NativeExit = $process.ExitCode
        if (![Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($stdout, $stderr), 10000)) {
            Refuse 'Native process exited, but its output did not close; no success evidence.'
        }
        $outText = $stdout.GetAwaiter().GetResult()
        [IO.File]::WriteAllText((Join-Path $run ($report.Stage + '.out.log')), $outText)
        [IO.File]::WriteAllText((Join-Path $run ($report.Stage + '.err.log')), $stderr.GetAwaiter().GetResult())
        if ($process.ExitCode -ne 0) { Refuse "Stage $($report.Stage) exited $($process.ExitCode); see its logs." }
        return $outText
    } finally { $process.Dispose() }
}
try {
    if ($RunSql -and !$IsWindows) { Set-Stage 'platform'; Refuse 'Live check requires Windows and SQL Server Express LocalDB; no SQL opened.' }
    $root = [IO.Path]::GetFullPath($RepoRoot, $PWD.ProviderPath)
    if ($IsWindows -and $root -cnotmatch '^[A-Za-z]:\\') { Refuse 'Choose a local source directory, not a network or device path.' }
    if (Test-Path -LiteralPath $root -PathType Container) { Assert-LocalPath $root }
    $project = Join-Path $root 'tests/GmcSmeta.Pilot.E2E/GmcSmeta.Pilot.E2E.csproj'
    $source = Join-Path $root 'tests/GmcSmeta.Pilot.E2E/SqlKpCopyUndoFixtureChecks.cs'
    if (!(Test-Path -LiteralPath $project -PathType Leaf) -or !(Test-Path -LiteralPath $source -PathType Leaf)) {
        Refuse 'Select the KP copy review source directory, not an installed app or a database.'
    }
    Assert-LocalPath $project
    Assert-LocalPath $source
    Set-Stage 'build'
    $dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
    $bin = Join-Path $run 'bin'
    $pilot = Join-Path $bin 'GmcSmeta.Pilot.E2E.dll'
    [void](Invoke-Checked $dotnet @('build', $project, '-c', 'Release', '--nologo', '--disable-build-servers', '--artifacts-path', (Join-Path $run 'build'),
        '--output', $bin, '-p:S01StrictTest=false', '-p:F61Portable=false') 600)
    if (!(Test-Path -LiteralPath $pilot -PathType Leaf)) { Refuse 'Built Pilot binary is missing.' }
    Set-Stage 'offline'
    $offline = Invoke-Checked $dotnet @($pilot, '--sql-concurrency-schema32-kp-copy-undo-offline-check') 45
    if ($offline.Trim() -cne "PASS $($profileId): synthetic shape/leading-key definition check. No SQL opened.") {
        Refuse 'Built executable did not confirm the exact KP copy Undo synthetic profile.'
    }
    if (!$RunSql) { $report.Result = 'OFFLINE_PASS'; $report.ExitCode = 0 }
    else {
        Set-Stage 'live-registry'
        $registry = Invoke-Checked $dotnet @($pilot, '--sql-concurrency-schema32-kp-copy-undo-live-preflight') 45
        if ($registry.Trim() -cne "PASS $($profileId): exact optional adapter registered; defaults remain disabled. No SQL opened.") {
            Refuse 'The built source did not prove the exact optional copy adapter. No LocalDB instance created.'
        }
        Set-Stage 'localdb-version'
        $localdb = (Get-Command SqlLocalDB.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
        if (!$localdb) {
            $installed = Join-Path $env:ProgramFiles 'Microsoft SQL Server'
            $localdb = Get-ChildItem -LiteralPath $installed -Directory -ErrorAction SilentlyContinue |
                Where-Object Name -Match '^[0-9]{3}$' | Sort-Object Name -Descending |
                ForEach-Object { Join-Path $_.FullName 'Tools/Binn/SqlLocalDB.exe' } |
                Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
        }
        if (!$localdb) { Refuse 'Install SQL Server Express LocalDB 2016 or later. No SQL opened.' }
        $versions = Invoke-Checked $localdb @('versions') 30
        $version = [regex]::Matches($versions, '\(([0-9]+\.[0-9]+\.[0-9]+\.[0-9]+)\)') |
            ForEach-Object { [version]$_.Groups[1].Value } | Where-Object Major -GE 13 |
            Sort-Object -Descending | Select-Object -First 1
        if (!$version) { Refuse 'Cannot prove installed SQL Server Express LocalDB 2016 or later.' }
        $instance = 'GmcSqlConcur_' + [guid]::NewGuid().ToString('N').Substring(0,8)
        Set-Stage 'localdb-fresh'
        $previous = Invoke-Checked $localdb @('info') 30
        if ($previous -split '\r?\n' -contains $instance) { Refuse 'Fresh LocalDB name collided; no instance was started.' }
        $report.Result = 'FAIL'; $report.ExitCode = 1; $report.Instance = $instance
        Set-Stage 'localdb-create'
        [void](Invoke-Checked $localdb @('create', $instance, ('{0}.{1}' -f $version.Major, $version.Minor)) 90)
        Set-Stage 'localdb-start'
        [void](Invoke-Checked $localdb @('start', $instance) 90)
        $report.SqlAttempted = $true
        Set-Stage 'sql'
        $evidence = $null
        $evidencePath = Join-Path $run 'baseline.json'
        try {
            [void](Invoke-Checked $dotnet @($pilot, '--sql-concurrency-schema32-kp-copy-undo') 600 @{
                GMC_S01_NEW_INSTANCE = $instance; GMC_SQL_CONCUR_OUT = $run
            })
        } finally {
            if (Test-Path -LiteralPath $evidencePath -PathType Leaf) {
                $evidence = Get-Content -LiteralPath $evidencePath -Raw | ConvertFrom-Json
                if ($evidence.Profile -ceq $profileId -and $evidence.SyntheticInstance -ceq $instance -and
                    $evidence.Nonce -cmatch '^[0-9a-f]{32}$' -and $evidence.Nonce -cne ('0' * 32) -and
                    $evidence.Database -ceq ('GmcSmetaPilot_SqlConcur_' + $evidence.Nonce.Substring(0,12))) {
                    if ($evidence.DatabaseCreated -eq $true) { $report.Database = $evidence.Database }
                    $report.Stage = $evidence.Stage
                    $report.FailureSqlNumber = $evidence.FailureSqlNumber
                    $report.Cases = @($evidence.ProtocolResults)
                } else { $evidence = $null }
            }
        }
        $expected = @('r4203_own_copy_and_undo_exact_tree_reconciled_without_replaying_delete',
            'r4203_missing_receipt_fenced_without_copy',
            'r4203_own_undo_refuses_peer_price_at_same_physical_id',
            'r4203_own_undo_refuses_new_attachment_even_without_cascade',
            'r4203_source_native_graph_and_legacy_revision_unchanged')
        if (!$evidence -or $evidence.Status -cne 'PASS' -or $evidence.Stage -cne 'complete' -or
            $evidence.KpCopyUndoOnly -ne $true -or $evidence.DatabaseRetained -ne $true -or
            $evidence.DatabaseDeleted -ne $false -or $evidence.HostsTouched -ne $false -or !$report.Database -or
            ($report.Cases -join ',') -cne ($expected -join ',')) { Refuse 'SQL process did not return all five exact scenario results and final disabled-state evidence.' }
        $report.Result = 'SYNTHETIC_SQL_PASS'; $report.ExitCode = 0
    }
} catch {
    if (!$report.Detail) { $report.Detail = $_.Exception.GetType().Name }
} finally {
    Save-Report
    Write-Output "$($report.Result): $($report.Stage) (exit $($report.ExitCode))"
    Write-Output "Report: $reportPath"
}
exit $report.ExitCode
