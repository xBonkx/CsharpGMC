[CmdletBinding()]
param([switch]$CheckOnly, [switch]$Report, [switch]$AutoTests)
$ErrorActionPreference = 'Stop'
if (([int]$CheckOnly.IsPresent + [int]$Report.IsPresent + [int]$AutoTests.IsPresent) -gt 1) { throw 'Choose one S01 mode' }
# This launcher only binds an existing retained synthetic fixture. No creation,
# migration, adapter enabling, update download or fallback to office settings.
$fixture = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'fixture.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ($fixture.Instance -cnotmatch '^GmcSqlConcur_[0-9a-f]{8}$' -or
    $fixture.Nonce -cnotmatch '^[0-9a-f]{32}$' -or
    $fixture.Epoch -cnotmatch '^[0-9a-f]{32}$' -or
    $fixture.Database -cne ('GmcSmetaPilot_SqlConcur_' + $fixture.Nonce.Substring(0,12))) {
    throw 'Invalid isolated S01 fixture identity'
}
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
$exe = Join-Path $PSScriptRoot 'app/GMC-Smeta-Next.exe'
$ownedRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'GMC-Smeta-Demo/CSharp/owned-s01/'
if (-not ([IO.Path]::GetFullPath($exe)).StartsWith([IO.Path]::GetFullPath($ownedRoot), [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Run this launcher only from its isolated owned-s01 installation'
}
& SqlLocalDB.exe start $fixture.Instance
if ($LASTEXITCODE -ne 0) { throw 'Cannot start retained S01 LocalDB' }
# LocalDB changes @@SERVERNAME after idle shutdown/reboot. Rebind only the
# captured provenance of this exact successful synthetic fixture and epoch;
# never change application data, protocol admission, or a foreign marker.
$identityLock = [IO.File]::Open((Join-Path $PSScriptRoot 'fixture.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
try {
    $fixture = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'fixture.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($fixture.Status -cne 'PASS' -or [string]::IsNullOrWhiteSpace($fixture.ServerIdentity)) {
        throw 'Successful retained fixture with captured server identity required'
    }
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
    foreach ($document in @(0,1)) {
        foreach ($tab in @('Estimate','Materials','Summary','Totals')) {
            $case = 'doc' + ($document + 1) + '-' + $tab
            $output = Join-Path $runRoot $case
            New-Item -ItemType Directory -Path $output -Force | Out-Null
            $result = 'FAIL'
            $detail = ''
            $blocked = $null
            $strictReport = ''
            $process = $null
            try {
                $start = New-Object Diagnostics.ProcessStartInfo
                $start.FileName = $testExe
                $start.WorkingDirectory = Split-Path $testExe -Parent
                $start.UseShellExecute = $false
                $start.CreateNoWindow = $true
                $start.RedirectStandardOutput = $true
                $start.RedirectStandardError = $true
                $start.Arguments = '--s01-owned-tab-check'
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
            $rows += [pscustomobject]@{ Case=$case; Result=$result; Blocked=$blocked; Detail=$detail; StrictReport=$strictReport; Evidence=$output }
            Write-Host "$result $case"
        }
    }
    $rows | Export-Csv -LiteralPath (Join-Path $runRoot 'auto-tests.csv') -NoTypeInformation -Encoding UTF8
    & $PSCommandPath -Report
    Write-Host ('Automatic test report: ' + $runRoot)
    if (@($rows | Where-Object Result -ne 'PASS').Count -ne 0) { exit 1 }
    return
}
$start = New-Object Diagnostics.ProcessStartInfo
$start.FileName = $exe
$start.WorkingDirectory = Split-Path $exe -Parent
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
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
