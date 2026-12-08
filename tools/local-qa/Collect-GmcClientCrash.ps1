# Read-only client diagnostics. No SQL, network, configuration changes or memory dumps.
[CmdletBinding()]
param([string]$OutputDirectory = [Environment]::GetFolderPath('Desktop'),
      [ValidateRange(1,72)][int]$Hours = 24)
$ErrorActionPreference = 'Stop'
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$name = 'GMC-Crash-' + $env:COMPUTERNAME + '-' + $stamp + '-' + [guid]::NewGuid().ToString('N').Substring(0,6)
$root = [IO.Path]::Combine([IO.Path]::GetFullPath($OutputDirectory), $name)
New-Item -ItemType Directory -Path $root -Force | Out-Null
$since = (Get-Date).AddHours(-$Hours)
$notes = New-Object 'System.Collections.Generic.List[string]'
function SafeText([string]$value) {
    [regex]::Replace($value, '(?i)((?:password|pwd|access[ _]token)\s*=\s*)[^;\r\n]+', '$1[REDACTED]')
}
function SaveJson([string]$file, $value) {
    $json = ConvertTo-Json -InputObject $value -Depth 8
    [IO.File]::WriteAllText((Join-Path $root $file), $json, [Text.UTF8Encoding]::new($false))
}

$metadata = [ordered]@{
    Computer = $env:COMPUTERNAME
    CollectedUtc = [DateTime]::UtcNow.ToString('o')
    SinceUtc = $since.ToUniversalTime().ToString('o')
    TimeZone = [TimeZoneInfo]::Local.Id
    Collector = 'GMC client crash collector 2026-12-08'
    SqlAccess = 'NONE'
    NetworkAccess = 'NONE'
}
try {
    $os = Get-CimInstance Win32_OperatingSystem
    $metadata['Windows'] = $os.Caption
    $metadata['Build'] = $os.BuildNumber
    $metadata['FreeMemoryKbAtCollection'] = $os.FreePhysicalMemory
} catch { $notes.Add('OS metadata unavailable: ' + $_.Exception.GetType().Name) }
SaveJson 'computer.json' $metadata

$records = @()
try {
    $events = Get-WinEvent -FilterHashtable @{ LogName='Application'; Id=1000,1001,1026; StartTime=$since } -MaxEvents 500
    $records = @($events | Where-Object { $_.Message -match 'GMC-Smeta-Next|GmcSmeta\.App|GMC-Smeta\.exe' } | ForEach-Object {
        [ordered]@{ Utc=$_.TimeCreated.ToUniversalTime().ToString('o'); Id=$_.Id;
            Provider=$_.ProviderName; RecordId=$_.RecordId; Message=(SafeText $_.Message) }
    })
} catch { $notes.Add('Windows events: ' + (SafeText $_.Exception.Message)) }
SaveJson 'windows-events.json' @($records)

$wer = @()
foreach ($directory in @((Join-Path $env:ProgramData 'Microsoft\Windows\WER\ReportArchive'),
    (Join-Path $env:ProgramData 'Microsoft\Windows\WER\ReportQueue'),
    (Join-Path $env:LOCALAPPDATA 'Microsoft\Windows\WER\ReportArchive'))) {
    if (!(Test-Path -LiteralPath $directory)) { continue }
    try {
        $reports = @(Get-ChildItem -LiteralPath $directory -Directory | Where-Object {
            $_.Name -match 'GMC-Smeta|GmcSmeta' -and $_.LastWriteTime -ge $since
        } | Sort-Object LastWriteTime -Descending | Select-Object -First 10)
        foreach ($report in $reports) {
            $file = Join-Path $report.FullName 'Report.wer'
            if (Test-Path -LiteralPath $file) {
                # Only WER text metadata; never copy dumps, attachments or documents.
                $lines = @(Get-Content -LiteralPath $file | Where-Object {
                    $_ -match '^(EventType|AppName|AppPath|AppVersion|ReportIdentifier|Sig\[\d+\]\.(Name|Value)|DynamicSig\[\d+\]\.(Name|Value))='
                })
                $wer += [ordered]@{ Report=$report.Name; ModifiedUtc=$report.LastWriteTimeUtc.ToString('o'); Fields=@($lines | ForEach-Object { SafeText $_ }) }
            }
        }
    } catch { $notes.Add('WER metadata unavailable: ' + $_.Exception.GetType().Name) }
}
SaveJson 'wer-metadata.json' @($wer)

$appLog = Join-Path $env:APPDATA 'GMC-Smeta-Next\logs\errors.jsonl'
if (Test-Path -LiteralPath $appLog) {
    try {
        $lines = Get-Content -LiteralPath $appLog -Tail 300
        [IO.File]::WriteAllLines((Join-Path $root 'application-errors.jsonl'), @($lines | ForEach-Object { SafeText $_ }), [Text.UTF8Encoding]::new($false))
    } catch { $notes.Add('Application log unavailable: ' + $_.Exception.GetType().Name) }
} else { $notes.Add('No local structured application log was found.') }

$processes = @(Get-Process -Name 'GMC-Smeta-Next' -ErrorAction SilentlyContinue | ForEach-Object {
    [ordered]@{ Id=$_.Id; SessionId=$_.SessionId; Started=$_.StartTime.ToUniversalTime().ToString('o');
        WorkingSetBytes=$_.WorkingSet64; PrivateMemoryBytes=$_.PrivateMemorySize64 }
})
SaveJson 'running-app.json' $processes
$crashDirectory = Join-Path $env:APPDATA 'GMC-Smeta-Next\logs\crashes'
if (Test-Path -LiteralPath $crashDirectory) {
    try {
        $reports = @(Get-ChildItem -LiteralPath $crashDirectory -Filter 'crash-*.json' -File | Where-Object {
            $_.LastWriteTime -ge $since -and $_.Length -le 256KB
        } | Sort-Object LastWriteTime -Descending | Select-Object -First 20)
        if ($reports.Count -gt 0) {
            $destination = Join-Path $root 'application-crashes'
            New-Item -ItemType Directory -Path $destination | Out-Null
            foreach ($report in $reports) { Copy-Item -LiteralPath $report.FullName -Destination $destination }
        }
    } catch { $notes.Add('Application crash reports unavailable: ' + $_.Exception.GetType().Name) }
}
$notes.Add('Matching Windows events: ' + $records.Count)
$notes.Add('Matching WER reports: ' + $wer.Count)
$notes.Add('No SQL connection, network request, restart, installation or setting change was performed.')
[IO.File]::WriteAllLines((Join-Path $root 'collection-notes.txt'), $notes, [Text.UTF8Encoding]::new($false))
$archive = $root + '.zip'
Compress-Archive -Path (Join-Path $root '*') -DestinationPath $archive
Write-Output $archive
