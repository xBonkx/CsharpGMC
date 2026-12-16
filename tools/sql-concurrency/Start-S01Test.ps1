[CmdletBinding()]
param([switch]$CheckOnly, [switch]$Report, [switch]$AutoTests)
$ErrorActionPreference = 'Stop'
if (([int]$CheckOnly.IsPresent + [int]$Report.IsPresent + [int]$AutoTests.IsPresent) -gt 1) { throw 'Choose one S01 mode' }
# Only an exact retained synthetic LocalDB is used; fresh setup never consumes office settings.
$exe = Join-Path $PSScriptRoot 'app/GMC-Smeta-Next.exe'
$ownedRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'GMC-Smeta-Demo/CSharp/owned-s01/'
# Keep the executable/profile admission intact. An extracted external package is
# only a launcher source; copy immutable payload files, never a fixture or settings.
function Assert-UnredirectedPath([string]$candidate) {
    $full = [IO.Path]::GetFullPath($candidate)
    while ($full) {
        if (Test-Path -LiteralPath $full) {
            $item = Get-Item -LiteralPath $full -Force
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Redirected test installation is forbidden' }
        }
        $parent = [IO.Directory]::GetParent($full)
        $full = if ($parent) { $parent.FullName } else { $null }
    }
}
Assert-UnredirectedPath $PSScriptRoot
Assert-UnredirectedPath $ownedRoot
if (-not ([IO.Path]::GetFullPath($exe)).StartsWith([IO.Path]::GetFullPath($ownedRoot), [StringComparison]::OrdinalIgnoreCase)) {
    $commitFile = Join-Path $PSScriptRoot 'source-commit.txt'
    Assert-UnredirectedPath $commitFile
    $commit = (Get-Content -LiteralPath $commitFile -Raw -Encoding ASCII).Trim()
    if ($commit -cnotmatch '^[0-9a-f]{40}$') { throw 'Invalid strict package source commit' }
    $source = [IO.Path]::GetFullPath($PSScriptRoot).ToUpperInvariant()
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $identity = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($source + '|' + $commit))).Replace('-','').ToLowerInvariant() }
    finally { $sha.Dispose() }
    New-Item -ItemType Directory -Path $ownedRoot -Force | Out-Null
    Assert-UnredirectedPath $ownedRoot
    $target = Join-Path $ownedRoot ('archive-' + $identity)
    $lockPath = Join-Path $ownedRoot ('archive-' + $identity + '.lock')
    Assert-UnredirectedPath $target
    Assert-UnredirectedPath $lockPath
    $stageLock = [IO.File]::Open($lockPath, 'OpenOrCreate', 'ReadWrite', 'None')
    try {
        $marker = Join-Path $target 'archive-source-id.txt'
        if (!(Test-Path -LiteralPath $target)) {
            # Build a new directory and publish only after the complete payload
            # has been copied. Retain any interrupted staging directory for inspection.
            $staging = Join-Path $ownedRoot ('staging-' + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $staging | Out-Null
            foreach ($name in @('app','checks','sql-checks','src','Start-S01Test.ps1','Test-S01Launcher.ps1','source-commit.txt','README.txt','START-S01.cmd','RUN-AUTO-TESTS.cmd','REPORT-META-REV.cmd','meta-rev-source-candidates.txt')) {
                $from = Join-Path $PSScriptRoot $name
                Assert-UnredirectedPath $from
                $item = Get-Item -LiteralPath $from -Force
                if ($item.PSIsContainer) {
                    $pending = New-Object 'System.Collections.Generic.Stack[string]'
                    $pending.Push($item.FullName)
                    while ($pending.Count -gt 0) {
                        foreach ($entry in @(Get-ChildItem -LiteralPath ($pending.Pop()) -Force)) {
                            if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Redirected archive payload is forbidden' }
                            if ($entry.PSIsContainer) { $pending.Push($entry.FullName) }
                        }
                    }
                }
                Copy-Item -LiteralPath $from -Destination (Join-Path $staging $name) -Recurse
            }
            $identity | Set-Content -LiteralPath (Join-Path $staging 'archive-source-id.txt') -Encoding ASCII
            [IO.Directory]::Move($staging, $target)
        }
        Assert-UnredirectedPath $marker
        if ((Get-Content -LiteralPath $marker -Raw -Encoding ASCII).Trim() -cne $identity) { throw 'Unexpected staged package identity' }
        foreach ($name in @('Start-S01Test.ps1','app/GMC-Smeta-Next.exe','checks/GmcSmeta.App.Checks.exe','sql-checks/GmcSmeta.Pilot.E2E.exe')) {
            $payload = Join-Path $target $name
            Assert-UnredirectedPath $payload
            if (!(Test-Path -LiteralPath $payload -PathType Leaf)) { throw 'Incomplete staged package; extract a fresh archive to a new folder' }
        }
    } finally { $stageLock.Dispose() }
    Write-Host ('Изолированная установка: ' + $target)
    # The source folder may remain in Downloads. The child uses the existing
    # owned launcher, path guards and retained synthetic fixture, unchanged.
    $forward = @{}
    if ($CheckOnly) { $forward.CheckOnly = $true }
    if ($Report) { $forward.Report = $true }
    if ($AutoTests) { $forward.AutoTests = $true }
    & (Join-Path $target 'Start-S01Test.ps1') @forward
    return
}
function Assert-Fixture($f) {
    if ($f.FixtureProfile -cne 'strict-full-v2') {
        throw 'Старая тестовая база не подходит. Распакуйте новый архив в новую папку; прежние данные не изменяются.'
    }
    if ($f.Instance -cnotmatch '^GmcSqlConcur_[0-9a-f]{8}$' -or
        $f.Nonce -cnotmatch '^[0-9a-f]{32}$' -or $f.Nonce -ceq ('0' * 32) -or
        $f.Epoch -cnotmatch '^[0-9a-f]{32}$' -or $f.Epoch -ceq ('0' * 32) -or
        $f.Database -cne ('GmcSmetaPilot_SqlConcur_' + $f.Nonce.Substring(0,12)) -or
        $f.Status -cne 'PASS' -or [string]::IsNullOrWhiteSpace($f.ServerIdentity)) {
        throw 'Invalid isolated S01 fixture identity'
    }
}
function New-TestProcess([string]$file, [string]$arguments) {
    $s = New-Object Diagnostics.ProcessStartInfo
    $s.FileName = $file
    $s.WorkingDirectory = Split-Path $file -Parent
    $s.UseShellExecute = $false
    $s.CreateNoWindow = $true
    $s.Arguments = $arguments
    foreach ($key in @($s.EnvironmentVariables.Keys)) {
        if ($key -like 'GMC_*') { $s.EnvironmentVariables.Remove($key) }
    }
    $s.EnvironmentVariables['GMC_SMETA_NO_UPDATE'] = '1'
    $s.EnvironmentVariables['GMC_SMETA_AUTO_RESTART'] = '0'
    $s.EnvironmentVariables['GMC_S01_STRICT_META_REV'] = '1'
    return $s
}
$fixturePath = Join-Path $PSScriptRoot 'fixture.json'
if (!(Test-Path -LiteralPath $fixturePath -PathType Leaf)) {
    if ($Report -or $CheckOnly) { throw 'No local synthetic fixture; run START-S01.cmd or RUN-AUTO-TESTS.cmd first' }
    $provisionLock = [IO.File]::Open((Join-Path $PSScriptRoot 'provision.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
    try {
        if (!(Test-Path -LiteralPath $fixturePath -PathType Leaf)) {
            $pilot = Join-Path $PSScriptRoot 'sql-checks/GmcSmeta.Pilot.E2E.exe'
            if (!(Test-Path -LiteralPath $pilot -PathType Leaf)) { throw 'Fixture provisioner is not installed' }
            $localdb = Get-Command SqlLocalDB.exe -ErrorAction Stop
            $instance = 'GmcSqlConcur_' + [guid]::NewGuid().ToString('N').Substring(0,8)
            $existing = @(& $localdb.Source info)
            if ($LASTEXITCODE -ne 0 -or $existing -contains $instance) { throw 'Cannot prove a new local instance' }
            & $localdb.Source create $instance
            if ($LASTEXITCODE -ne 0) { throw 'Cannot create fresh LocalDB' }
            & $localdb.Source start $instance
            if ($LASTEXITCODE -ne 0) { throw 'Cannot start fresh LocalDB' }
            $out = Join-Path $PSScriptRoot ('provision-' + $instance)
            New-Item -ItemType Directory -Path $out | Out-Null
            $s = New-TestProcess $pilot '--s01-provision-fixture'
            $s.EnvironmentVariables['GMC_S01_NEW_INSTANCE'] = $instance
            $s.EnvironmentVariables['GMC_SQL_CONCUR_OUT'] = $out
            $p = [Diagnostics.Process]::Start($s)
            try {
                # Do not terminate an uncertain SQL transaction or delete retained data.
                if (!$p.WaitForExit(600000)) { throw "Provisioning still running; retained $instance; inspect $out" }
                if ($p.ExitCode -ne 0) { throw "Synthetic setup failed; retained $instance; inspect $out" }
            } finally { $p.Dispose() }
            $freshPath = Join-Path $out 'fixture.json'
            $fresh = Get-Content -LiteralPath $freshPath -Raw -Encoding UTF8 | ConvertFrom-Json
            Assert-Fixture $fresh
            if ($fresh.Instance -cne $instance) { throw 'Unexpected provisioned instance' }
            Copy-Item -LiteralPath $freshPath -Destination $fixturePath
        }
    } finally { $provisionLock.Dispose() }
}
$fixture = Get-Content -LiteralPath $fixturePath -Raw -Encoding UTF8 | ConvertFrom-Json
Assert-Fixture $fixture
if ($Report) {
    $reportRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) ('GMC-Smeta-Demo/CSharp/owned-s01-reports/' + $fixture.Nonce)
    $events = @(Get-ChildItem -LiteralPath $reportRoot -Filter '*.jsonl' -ErrorAction SilentlyContinue |
        ForEach-Object { Get-Content -LiteralPath $_.FullName -Encoding UTF8 | ForEach-Object { $_ | ConvertFrom-Json } })
    $rows = @($events | Group-Object Id | ForEach-Object {
        $ordered = @($_.Group | Sort-Object TimeUtc)
        $category = if (($ordered[0].Stack -join ' ') -match 'SqlStrictMetaRevChecks') { 'Контроль режима' } else { 'Приложение / требует разбора' }
        [pscustomobject]@{ Id=$_.Name; Category=$category; Count=$_.Count; Site=$ordered[0].Site;
            FirstUtc=$ordered[0].TimeUtc; LastUtc=$ordered[-1].TimeUtc;
            Stack=($ordered[0].Stack -join ' -> '); Reason=$ordered[0].Reason }
    } | Sort-Object Count -Descending)
    New-Item -ItemType Directory -Path $reportRoot -Force | Out-Null
    $csv = Join-Path $reportRoot 'meta-rev-report.csv'
    $rows | Export-Csv -LiteralPath $csv -NoTypeInformation -Encoding UTF8
    $md = @('# S01: обращения к meta.rev, остановленные до SQL', '',
        'Только выполненные действия. Не является полным покрытием программы. Неоднозначные обращения к meta также блокируются.', '',
        'Контроль режима — намеренно запрещённые запросы проверки, а не найденные ошибки приложения.', '',
        '| ID | Категория | Повторы | Место | Причина |', '|---|---|---:|---|---|')
    $md += @($rows | ForEach-Object { '| ' + $_.Id + ' | ' + $_.Category + ' | ' + $_.Count + ' | ' + $_.Site.Replace('|','/') + ' | ' + $_.Reason + ' |' })
    $md | Set-Content -LiteralPath (Join-Path $reportRoot 'meta-rev-report.md') -Encoding UTF8
    Write-Output $csv
    Write-Output (Join-Path $reportRoot 'meta-rev-report.md')
    return
}
& SqlLocalDB.exe start $fixture.Instance
if ($LASTEXITCODE -ne 0) { throw 'Cannot start retained S01 LocalDB' }
# LocalDB changes @@SERVERNAME after idle shutdown/reboot. Rebind only the
# captured provenance of this exact successful synthetic fixture and epoch;
# never change application data, protocol admission, or a foreign marker.
$identityLock = [IO.File]::Open((Join-Path $PSScriptRoot 'fixture.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
try {
    $fixture = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'fixture.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    Assert-Fixture $fixture
    $connection = New-Object System.Data.SqlClient.SqlConnection "Data Source=(localdb)\$($fixture.Instance);Initial Catalog=$($fixture.Database);Integrated Security=True;Encrypt=False"
    try {
        $connection.Open()
        $command = $connection.CreateCommand()
        $command.CommandText = @'
SELECT server_name,CONVERT(nvarchar(128),@@SERVERNAME)
FROM dbo.__pilot_provenance WHERE token=@nonce AND database_name=DB_NAME()
AND CONVERT(int,SERVERPROPERTY('IsLocalDB'))=1
AND EXISTS(SELECT 1 FROM dbo.gmc_write_protocol WHERE id=1 AND protocol_version=2 AND epoch=@epoch);
'@
        [void]$command.Parameters.AddWithValue('@nonce', [string]$fixture.Nonce)
        [void]$command.Parameters.AddWithValue('@epoch', [Guid]::ParseExact($fixture.Epoch,'N'))
        $reader = $command.ExecuteReader()
        try {
            if (-not $reader.Read()) { throw 'Owned fixture generation not proved' }
            $stored = $reader.GetString(0)
            $current = $reader.GetString(1)
            if ($reader.Read() -or $stored -cne $fixture.ServerIdentity) { throw 'Foreign or changed provenance; no repair attempted' }
        } finally { $reader.Dispose() }
        if ($stored -cne $current) {
            $command.CommandText = 'UPDATE dbo.__pilot_provenance SET server_name=@@SERVERNAME WHERE token=@nonce AND database_name=DB_NAME() AND server_name=@previous AND EXISTS(SELECT 1 FROM dbo.gmc_write_protocol WHERE id=1 AND protocol_version=2 AND epoch=@epoch); IF @@ROWCOUNT<>1 THROW 51007,''Provenance changed'',1;'
            [void]$command.Parameters.AddWithValue('@previous', $stored)
            [void]$command.ExecuteNonQuery()
            $fixture.ServerIdentity = $current
            $fixture | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'fixture.json') -Encoding UTF8
        }
    } finally { if ($connection) { $connection.Dispose() } }
} finally { $identityLock.Dispose() }
if ($AutoTests) {
    $testExe = Join-Path $PSScriptRoot 'checks/GmcSmeta.App.Checks.exe'
    if (!(Test-Path -LiteralPath $testExe -PathType Leaf)) { throw 'Strict WPF checks are not installed' }
    $reportRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) ('GMC-Smeta-Demo/CSharp/owned-s01-reports/' + $fixture.Nonce)
    $runRoot = Join-Path $reportRoot ('auto-tests/' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ') + '-' + [guid]::NewGuid().ToString('N').Substring(0,8))
    New-Item -ItemType Directory -Path $runRoot -Force | Out-Null
    $rows = @()
    $sqlExe = Join-Path $PSScriptRoot 'sql-checks/GmcSmeta.Pilot.E2E.exe'
    if (!(Test-Path -LiteralPath $sqlExe -PathType Leaf)) { throw 'Strict SQL checks are not installed' }
    $dirtyPath = Join-Path $PSScriptRoot 'auto-writer-pending.json'
    $autoLock = [IO.File]::Open((Join-Path $PSScriptRoot 'auto-tests.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
    try {
    $writeUncertain = Test-Path -LiteralPath $dirtyPath
    if ($writeUncertain) { Write-Warning 'Previous writer outcome uncertain. Read-only WPF checks only; inspect auto-writer-pending.json before any further writes.' }
    # Enumerate executable cases before the control so a failed precondition
    # cannot make the coverage list look smaller than the planned run.
    $wpfCases = @(foreach ($document in @(0,1)) {
        foreach ($tab in @('Estimate','Materials','Summary','Totals')) {
            [pscustomobject]@{ Case=('doc' + ($document + 1) + '-' + $tab); Document=$document; Tab=$tab }
        }
    })
    $wpfCases += @(foreach ($tab in @('ContractEstimate','ContractMaterials','ContractSummary','ContractTotals','ContractProcurement','ContractShipments','ContractActs','ContractKsProgress')) {
        [pscustomobject]@{ Case=('wpf-' + $tab); Document='contract'; Tab=$tab }
    })
    $sqlCases = @(foreach ($document in @(0,1)) {
        foreach ($phase in @('estimate','materials','summary','totals')) {
            [pscustomobject]@{ Case=('sql-doc' + ($document + 1) + '-' + $phase); Document=$document; Phase=$phase; Extended=$false; Write=$false }
        }
    })
    $sqlCases += @(foreach ($phase in @('procurement','shipment','stages','ks-summary','ks-groups')) {
        [pscustomobject]@{ Case=('sql-extended-' + $phase); Document=0; Phase=$phase; Extended=$true; Write=$false }
    })
    $sqlCases += @(foreach ($document in @(0,1)) {
        [pscustomobject]@{ Case=('sql-doc' + ($document + 1) + '-note'); Document=$document; Phase='note'; Extended=$false; Write=$true }
    })
    $sqlCases += @(foreach ($phase in @('numeric-quantity','numeric-sale-price','numeric-purchase-price','numeric-work-price','procurement-note','procurement-fact-cost','ks-quantity')) {
        [pscustomobject]@{ Case=('sql-write-' + $phase); Document=0; Phase=$phase; Extended=$true; Write=$true }
    })
    function Get-CaseBlocks([string]$id) {
        $logs = @(); $events = @(); $problem = ''
        try {
            $logs = @(Get-ChildItem -LiteralPath $reportRoot -Filter ('case-' + $id + '-*.jsonl') -File -ErrorAction Stop)
            foreach ($log in $logs) {
                foreach ($line in @(Get-Content -LiteralPath $log.FullName -Encoding UTF8)) {
                    if ([string]::IsNullOrWhiteSpace($line)) { continue }
                    $event = $line | ConvertFrom-Json
                    if ([string]::IsNullOrWhiteSpace($event.Id) -or [string]::IsNullOrWhiteSpace($event.Site)) {
                        throw 'Incomplete strict report record'
                    }
                    $events += $event
                }
            }
        } catch { $problem = $_.Exception.Message }
        return [pscustomobject]@{
            Count=$events.Count; Paths=(($logs | ForEach-Object FullName) -join '; ')
            Sites=(($events | ForEach-Object { $_.Id + ': ' + $_.Site + ' [' + $_.Reason + ']' } | Sort-Object -Unique) -join '; ')
            Problem=$problem
        }
    }
    function Get-FunctionalResult($evidence, [string]$result, $blocked) {
        if ($null -ne $blocked -and $blocked -gt 0) { return 'META_REV_BLOCKED' }
        if ($result -ceq 'PASS') { return 'PASS' }
        if ($null -ne $evidence -and $evidence.Status -ceq 'FUNCTION_UNAVAILABLE') { return 'FUNCTION_UNAVAILABLE' }
        return 'OTHER_FAILURE'
    }
    function Write-RunSummary($items, [string]$destination) {
        $summary = @('# S-01 — результаты диагностики', '', 'Контроль №0 намеренно блокирует один запрос; это не ошибка приложения.', '',
            '| Статус | Количество |', '|---|---:|')
        foreach ($status in @('PASS','META_REV_BLOCKED','FUNCTION_UNAVAILABLE','OTHER_FAILURE','NOT_RUN')) {
            $count = @($items | Where-Object Result -ceq $status).Count
            $summary += ('| ' + $status + ' | ' + $count + ' |')
        }
        $summary += @('', 'META_REV_BLOCKED: сработал строгий SQL-guard (включая недоказанно безопасный SQL). Точное место и причина — в StrictReport.', 'FUNCTION_UNAVAILABLE: явно недоступная функция или неподтверждённый допуск. Не считается успешным тестом.', 'NOT_RUN: сценарий не выполнен. Остальное непокрытое — в coverage.csv.', '', '| Сценарий | Результат | Причина |', '|---|---|---|')
        foreach ($row in $items) {
            $detail = ([string]$row.Detail).Replace('|','/').Replace([char]13,' ').Replace([char]10,' ')
            if ($row.BlockedSites) { $detail += ' — ' + ([string]$row.BlockedSites).Replace('|','/') }
            $summary += ('| ' + $row.Case + ' | ' + $row.Result + ' | ' + $detail + ' |')
        }
        $summary | Set-Content -LiteralPath (Join-Path $destination 'diagnostics-summary.md') -Encoding UTF8
    }
    # A deliberate read-only blocked call proves that an empty application
    # report really means no observed calls, not an inactive detector.
    $controlCaseId = [guid]::NewGuid().ToString('N')
    $controlOutput = Join-Path $runRoot '00-guard-control'
    New-Item -ItemType Directory -Path $controlOutput | Out-Null
    $controlResult = 'OTHER_FAILURE'; $controlDetail = ''; $controlBlocked = $null; $controlReport = ''; $process = $null
    try {
        $start = New-TestProcess $sqlExe '--s01-strict-guard-control'
        $start.EnvironmentVariables['GMC_S01_DIAGNOSTIC_CASE_ID'] = $controlCaseId
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        $start.EnvironmentVariables['GMC_S1_STRICT_CHECK_CS'] = "Data Source=(localdb)\$($fixture.Instance);Initial Catalog=$($fixture.Database);Integrated Security=True;Encrypt=False;Pooling=False"
        $start.EnvironmentVariables['GMC_S1_STRICT_CHECK_NONCE'] = [string]$fixture.Nonce
        $controlEvidence = Join-Path $controlOutput 'sql-check.json'
        $start.EnvironmentVariables['GMC_S01_SQL_EVIDENCE'] = $controlEvidence
        $process = [Diagnostics.Process]::Start($start)
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(60000)) { $process.Kill(); $process.WaitForExit(); throw 'Read-only guard control timed out' }
        $stdout.GetAwaiter().GetResult() | Set-Content -LiteralPath (Join-Path $controlOutput 'stdout.log') -Encoding UTF8
        $stderr.GetAwaiter().GetResult() | Set-Content -LiteralPath (Join-Path $controlOutput 'stderr.log') -Encoding UTF8
        $ev = Get-Content -LiteralPath $controlEvidence -Raw -Encoding UTF8 | ConvertFrom-Json
        $controlBlocked = $ev.Blocked; $controlReport = $ev.StrictReportPath; $controlDetail = $ev.Failure
        if ($process.ExitCode -eq 0 -and $ev.Status -ceq 'PASS' -and $controlBlocked -eq 1 -and $ev.EnabledAdapters -gt 1) {
            $controlResult = 'PASS'
            $controlDetail = ('Expected block; enabled adapters: ' + $ev.EnabledAdapters)
        }
    } catch { $controlDetail = $_.Exception.Message }
    finally { if ($process) { $process.Dispose() } }
    $controlLog = Get-CaseBlocks $controlCaseId
    if ($controlLog.Count -ne 1 -or $controlLog.Problem) {
        $controlResult = 'OTHER_FAILURE'
        $controlDetail += '; Correlated guard report missing, invalid or unexpected: ' + $controlLog.Problem
    }
    if ($controlLog.Count -gt 0) { $controlBlocked = $controlLog.Count; $controlReport = $controlLog.Paths }
    $rows += [pscustomobject]@{ Case='00-guard-control'; Result=$controlResult; Blocked=$controlBlocked; Detail=$controlDetail; StrictReport=$controlReport; BlockedSites=$controlLog.Sites; Evidence=$controlOutput }
    Write-Host "$controlResult 00-guard-control"
    if ($controlResult -ne 'PASS') {
        foreach ($planned in @($wpfCases) + @($sqlCases)) {
            $rows += [pscustomobject]@{ Case=$planned.Case; Result='NOT_RUN'; Blocked=$null; Detail='Positive guard control failed'; StrictReport=''; BlockedSites=''; Evidence='' }
        }
        Write-RunSummary $rows $runRoot
        $rows | Export-Csv -LiteralPath (Join-Path $runRoot 'auto-tests.csv') -NoTypeInformation -Encoding UTF8
        [pscustomobject]@{ Scenario='Functional checks'; Coverage='NOT_RUN_CONTROL_FAILED'; Cases=0 } |
            Export-Csv -LiteralPath (Join-Path $runRoot 'coverage.csv') -NoTypeInformation -Encoding UTF8
        & $PSCommandPath -Report
        Write-Host ('Automatic test report: ' + $runRoot)
        Invoke-Item -LiteralPath $runRoot -ErrorAction SilentlyContinue
        exit 1
    }

    foreach ($planned in $wpfCases) {
            $document = $planned.Document; $tab = $planned.Tab; $case = $planned.Case
            $caseId = [guid]::NewGuid().ToString('N')
            $output = Join-Path $runRoot $case
            New-Item -ItemType Directory -Path $output -Force | Out-Null
            $result = 'OTHER_FAILURE'; $evidence = $null
            $detail = ''
            $blocked = $null
            $strictReport = ''
            $process = $null
            try {
                $start = New-TestProcess $testExe '--s01-owned-tab-check'
                $start.EnvironmentVariables['GMC_S01_DIAGNOSTIC_CASE_ID'] = $caseId
                $start.RedirectStandardOutput = $true
                $start.RedirectStandardError = $true
                $start.EnvironmentVariables['GMC_SMETA_SQL_CONNECTION'] = "Data Source=(localdb)\$($fixture.Instance);Initial Catalog=$($fixture.Database);Integrated Security=True;Encrypt=False;Pooling=False"
                $start.EnvironmentVariables['GMC_SMETA_NO_UPDATE'] = '1'
                $start.EnvironmentVariables['GMC_SMETA_AUTO_RESTART'] = '0'
                $start.EnvironmentVariables['GMC_S01_STRICT_META_REV'] = '1'
                $start.EnvironmentVariables['GMC_S01_TAB_NONCE'] = [string]$fixture.Nonce
                $start.EnvironmentVariables['GMC_S01_TAB_EPOCH'] = [string]$fixture.Epoch
                $start.EnvironmentVariables['GMC_S01_TAB_OUTPUT'] = $output
                $start.EnvironmentVariables['GMC_S01_TAB_ONLY'] = $tab
                $start.EnvironmentVariables['GMC_S01_TAB_DOCUMENT_INDEX'] = [string]$document
                $process = [Diagnostics.Process]::Start($start)
                $stdout = $process.StandardOutput.ReadToEndAsync()
                $stderr = $process.StandardError.ReadToEndAsync()
                $timedOut = -not $process.WaitForExit(180000)
                if ($timedOut) { $process.Kill(); $process.WaitForExit() }
                $stdout.GetAwaiter().GetResult() | Set-Content -LiteralPath (Join-Path $output 'stdout.log') -Encoding UTF8
                $stderr.GetAwaiter().GetResult() | Set-Content -LiteralPath (Join-Path $output 'stderr.log') -Encoding UTF8
                if ($timedOut) { throw 'Read-only WPF check timed out' }
                $evidencePath = Join-Path $output 'tab-check.json'
                if (!(Test-Path -LiteralPath $evidencePath -PathType Leaf)) { throw "Missing test evidence, exit $($process.ExitCode)" }
                $evidence = Get-Content -LiteralPath $evidencePath -Raw -Encoding UTF8 | ConvertFrom-Json
                $blocked = $evidence.Blocked
                $strictReport = $evidence.StrictReportPath
                $detail = $evidence.Failure
                if ($process.ExitCode -eq 0 -and $evidence.Status -ceq 'PASS' -and
                    $null -ne $blocked -and $blocked -eq 0 -and @($evidence.Steps).Count -eq 1 -and
                    $evidence.Steps[0].Tab -ceq $tab -and $evidence.Steps[0].Result -ceq 'PASS') {
                    $result = 'PASS'
                } elseif ([string]::IsNullOrWhiteSpace($detail)) { $detail = "Failed or incomplete evidence, exit $($process.ExitCode)" }
            } catch { $detail = $_.Exception.Message }
            finally { if ($process) { $process.Dispose() } }
            $correlated = Get-CaseBlocks $caseId
            if ($correlated.Count -gt 0) {
                $blocked = [Math]::Max([int]$blocked, [int]$correlated.Count)
                $strictReport = $correlated.Paths
            }
            if ($correlated.Problem -or ($null -ne $blocked -and $blocked -ne $correlated.Count)) {
                $detail += '; Incomplete correlated guard evidence: ' + $correlated.Problem
                if ($result -eq 'PASS') { $result = 'OTHER_FAILURE' }
            }
            $result = Get-FunctionalResult $evidence $result $blocked
            $rows += [pscustomobject]@{ Case=$case; Result=$result; Blocked=$blocked; Detail=$detail; StrictReport=$strictReport; BlockedSites=$correlated.Sites; Evidence=$output }
            Write-Host "$result $case"
    }
    foreach ($planned in $sqlCases) {
            $document = $planned.Document; $phase = $planned.Phase; $case = $planned.Case
            $caseId = [guid]::NewGuid().ToString('N')
            $output = Join-Path $runRoot $case
            New-Item -ItemType Directory -Path $output -Force | Out-Null
            $result = 'OTHER_FAILURE'; $detail = ''; $blocked = $null; $strictReport = ''; $process = $null; $evidence = $null
            $isWrite = $planned.Write
            if ($writeUncertain) {
                $rows += [pscustomobject]@{ Case=$case; Result='NOT_RUN'; Blocked=$null; Detail='Previous writer outcome uncertain; inspect retained fixture'; StrictReport=''; BlockedSites=''; Evidence=$output }
                continue
            }
            try {
                $selector = if ($isWrite -and $planned.Extended) { '--s01-strict-extended-write-case' } elseif ($isWrite) { '--s01-strict-note-case' } elseif ($planned.Extended) { '--s01-strict-extended-read-case' } else { '--s01-strict-read-case' }
                $start = New-TestProcess $sqlExe $selector
                $start.EnvironmentVariables['GMC_S01_DIAGNOSTIC_CASE_ID'] = $caseId
                $start.RedirectStandardOutput = $true
                $start.RedirectStandardError = $true
                $start.EnvironmentVariables['GMC_S1_STRICT_CHECK_CS'] = "Data Source=(localdb)\$($fixture.Instance);Initial Catalog=$($fixture.Database);Integrated Security=True;Encrypt=False;Pooling=False"
                $start.EnvironmentVariables['GMC_S1_STRICT_CHECK_NONCE'] = [string]$fixture.Nonce
                $start.EnvironmentVariables['GMC_S01_SQL_PHASE'] = $phase
                $start.EnvironmentVariables['GMC_S01_SQL_DOCUMENT_INDEX'] = [string]$document
                $evidencePath = Join-Path $output 'sql-check.json'
                $start.EnvironmentVariables['GMC_S01_SQL_EVIDENCE'] = $evidencePath
                if ($isWrite) {
                    # Create durable fail-closed marker before starting the process.
                    $pending = [pscustomobject]@{ Case=$case; StartedUtc=[DateTime]::UtcNow.ToString('o'); Evidence=$output; Nonce=$fixture.Nonce }
                    $stream = [IO.File]::Open($dirtyPath, 'CreateNew', 'Write', 'None')
                    try {
                        $bytes = [Text.Encoding]::UTF8.GetBytes(($pending | ConvertTo-Json -Compress))
                        $stream.Write($bytes, 0, $bytes.Length)
                        $stream.Flush($true)
                    } finally { $stream.Dispose() }
                }
                $process = [Diagnostics.Process]::Start($start)
                $stdout = $process.StandardOutput.ReadToEndAsync()
                $stderr = $process.StandardError.ReadToEndAsync()
                if (!$process.WaitForExit(180000)) {
                    if ($isWrite) { $writeUncertain = $true; throw 'Writer timeout; not terminated or retried; inspect retained fixture' }
                    $process.Kill(); $process.WaitForExit(); throw 'Read-only SQL check timed out'
                }
                $stdout.GetAwaiter().GetResult() | Set-Content -LiteralPath (Join-Path $output 'stdout.log') -Encoding UTF8
                $stderr.GetAwaiter().GetResult() | Set-Content -LiteralPath (Join-Path $output 'stderr.log') -Encoding UTF8
                if (!(Test-Path -LiteralPath $evidencePath -PathType Leaf)) { throw "Missing SQL evidence, exit $($process.ExitCode)" }
                $evidence = Get-Content -LiteralPath $evidencePath -Raw -Encoding UTF8 | ConvertFrom-Json
                $blocked = $evidence.Blocked; $strictReport = $evidence.StrictReportPath; $detail = $evidence.Failure
                if ($process.ExitCode -eq 0 -and $evidence.Status -ceq 'PASS' -and $null -ne $blocked -and $blocked -eq 0) {
                    $result = 'PASS'
                } elseif ([string]::IsNullOrWhiteSpace($detail)) { $detail = "Failed SQL case, exit $($process.ExitCode)" }
            } catch { $detail = $_.Exception.Message }
            finally { if ($process) { $process.Dispose() } }
            $correlated = Get-CaseBlocks $caseId
            if ($correlated.Count -gt 0) {
                $blocked = [Math]::Max([int]$blocked, [int]$correlated.Count)
                $strictReport = $correlated.Paths
            }
            if ($correlated.Problem -or ($null -ne $blocked -and $blocked -ne $correlated.Count)) {
                $detail += '; Incomplete correlated guard evidence: ' + $correlated.Problem
                if ($result -eq 'PASS') { $result = 'OTHER_FAILURE' }
            }
            $result = Get-FunctionalResult $evidence $result $blocked
            if ($isWrite) {
                if ($result -eq 'PASS') {
                    try { Remove-Item -LiteralPath $dirtyPath -ErrorAction Stop }
                    catch { $writeUncertain = $true; $result = 'OTHER_FAILURE'; $detail = 'Verified writer but pending marker could not be cleared: ' + $_.Exception.Message }
                } else { $writeUncertain = $true }
            }
            $rows += [pscustomobject]@{ Case=$case; Result=$result; Blocked=$blocked; Detail=$detail; StrictReport=$strictReport; BlockedSites=$correlated.Sites; Evidence=$output }
            Write-Host "$result $case"
    }
    Write-RunSummary $rows $runRoot
    $coverage = @(
        [pscustomobject]@{ Scenario='Positive guard control (1 intentional block; not an app error)'; Coverage='AUTOMATED'; Cases=1 },
        [pscustomobject]@{ Scenario='All registered owned writers enabled (manual access, not automatic acceptance)'; Coverage='AVAILABLE_FOR_DIAGNOSTICS'; Cases=0 },
        [pscustomobject]@{ Scenario='Estimate / Materials / Summary / Totals WPF read'; Coverage='AUTOMATED'; Cases=8 },
        [pscustomobject]@{ Scenario='Contract estimate / three cost tabs / procurement / shipment / KS acts / KS summary WPF'; Coverage='AUTOMATED'; Cases=8 },
        [pscustomobject]@{ Scenario='Estimate / Materials / Summary / Totals SQL read'; Coverage='AUTOMATED'; Cases=8 },
        [pscustomobject]@{ Scenario='Procurement / shipment / stage allocation / KS summary / KS group SQL read'; Coverage='AUTOMATED'; Cases=5 },
        [pscustomobject]@{ Scenario='Note save / stale peer rejection / receipt Undo / Redo / exact restore (Core, not UI)'; Coverage='AUTOMATED'; Cases=2 },
        [pscustomobject]@{ Scenario='Quantity / sale / purchase / work price formulas, procurement note / fact cost, KS draft quantity (save / stale peer / receipt history / restore)'; Coverage='AUTOMATED'; Cases=7 }
    )
    foreach ($gap in @('Objects and agreement create/edit/delete','Stage writes and WPF allocation','Other cell fields / numeric saves beyond four covered fields','Row/system insert/delete/reorder/copy/paste','Other procurement writes / shipment writes','KS-2 / KS-3 other act edits / signature / export','Import and commercial offer export','Financial / discount / transport / SMR writes','WPF Undo / Redo / FIFO / conflict recovery outside the tested Core note case','Directories / letters / passports / people / reports','Server-side trigger/view/function indirect dependencies','Two-client concurrency / network / physical DPI / performance')) {
        $coverage += [pscustomobject]@{ Scenario=$gap; Coverage='NOT_COVERED'; Cases=0 }
    }
    $coverage | Export-Csv -LiteralPath (Join-Path $runRoot 'coverage.csv') -NoTypeInformation -Encoding UTF8
    $rows | Export-Csv -LiteralPath (Join-Path $runRoot 'auto-tests.csv') -NoTypeInformation -Encoding UTF8
    & $PSCommandPath -Report
    Write-Host ('Automatic test report: ' + $runRoot)
    Invoke-Item -LiteralPath $runRoot -ErrorAction SilentlyContinue
    if (@($rows | Where-Object Result -ne 'PASS').Count -ne 0) { exit 1 }
    return
    } finally { $autoLock.Dispose() }
}
$start = New-TestProcess $exe ''
if ($CheckOnly) {
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
}
$selector = if ($CheckOnly) { '--s01-owned-startup-check' } else { '--s01-owned-startup' }
$start.Arguments = "$selector $($fixture.Nonce) $($fixture.Epoch)"
$start.EnvironmentVariables['GMC_SMETA_SQL_CONNECTION'] = "Data Source=(localdb)\$($fixture.Instance);Initial Catalog=$($fixture.Database);Integrated Security=True;Encrypt=False;Pooling=False"
$start.EnvironmentVariables['GMC_SMETA_NO_UPDATE'] = '1'
$start.EnvironmentVariables['GMC_SMETA_AUTO_RESTART'] = '0'
$start.EnvironmentVariables['GMC_S01_STRICT_META_REV'] = '1'
$process = [Diagnostics.Process]::Start($start)
try {
    if ($CheckOnly) {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        Write-Output $stdout.GetAwaiter().GetResult()
        $errorText = $stderr.GetAwaiter().GetResult()
        if ($process.ExitCode -ne 0) { throw "S01 startup probe failed: $($process.ExitCode); $errorText" }
        Write-Output 'PASS isolated S01 startup probe (no window)'
    }
} finally { $process.Dispose() }
