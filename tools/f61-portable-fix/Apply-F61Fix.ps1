$ErrorActionPreference = 'Stop'
$target = Split-Path $PSScriptRoot -Parent
if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'app/GmcSmeta.Pilot.E2E.exe')) {$target=$PSScriptRoot}
$mutex = New-Object Threading.Mutex($false,'Local\GMC_F61_Diagnostic')
$locked = $false
try {
    if (!(Test-Path -LiteralPath (Join-Path $target 'app/GmcSmeta.Pilot.E2E.exe'))) {throw 'Place F61-Fix inside the extracted F61-Check folder.'}
    $locked = $mutex.WaitOne(0)
    if (!$locked) {throw 'Close the running F61 diagnostic first.'}
    $patch = Get-Content (Join-Path $PSScriptRoot 'patch.json') -Raw | ConvertFrom-Json
    $manifestPath = Join-Path $target 'files.json'
    if ((Get-FileHash -LiteralPath $manifestPath).Hash -ne $patch.BaseManifestSha256) {
        $already=$true
        foreach($entry in $patch.Files) {if((Get-FileHash -LiteralPath (Join-Path $target $entry.Path)).Hash -ne $entry.Sha256){$already=$false}}
        if($already){Write-Host 'Исправление уже установлено. Запустите 1-Check.cmd.';exit 0}
        throw 'This fix requires the original 20261211 package; no files changed.'
    }
    $manifest = Get-Content $manifestPath -Raw | ConvertFrom-Json
    $prefix = [IO.Path]::GetFullPath($target).TrimEnd('\')+'\'
    foreach($entry in $manifest) {
        $file = [IO.Path]::GetFullPath((Join-Path $target $entry.Path))
        if (!$file.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase) -or
            !((Get-FileHash -LiteralPath $file).Hash -eq $entry.Sha256 -or
              @($patch.Files|Where-Object {$_.Path -eq $entry.Path -and $_.Sha256 -eq (Get-FileHash -LiteralPath $file).Hash}).Count -eq 1)) {throw 'Original package file verification failed; no files changed.'}
    }
    foreach($entry in $patch.Files) {
        if ((Get-FileHash -LiteralPath (Join-Path $target $entry.Path)).Hash -eq $entry.Sha256) {continue}
        $file = Join-Path $PSScriptRoot ('payload/'+$entry.Path)
        if ((Get-FileHash -LiteralPath $file).Hash -ne $entry.Sha256) {throw 'Damaged fix payload; no files changed.'}
        if (@($manifest|Where-Object Path -eq $entry.Path).Count -ne 1) {throw 'Unexpected target file; no files changed.'}
    }
    $backup = Join-Path $target ('f61-fix-backup-'+[guid]::NewGuid().ToString('N').Substring(0,8))
    New-Item -ItemType Directory -Path $backup | Out-Null
    Copy-Item -LiteralPath $manifestPath -Destination (Join-Path $backup 'files.json')
    foreach($entry in $patch.Files) {
        $file=Join-Path $target $entry.Path; $saved=Join-Path $backup $entry.Path
        if ((Get-FileHash -LiteralPath $file).Hash -eq $entry.Sha256) {continue}
        New-Item -ItemType Directory -Force -Path (Split-Path $saved -Parent)|Out-Null
        Copy-Item -LiteralPath $file -Destination $saved
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot ('payload/'+$entry.Path)) -Destination $file
    }
    foreach($entry in $manifest) {$entry.Sha256=(Get-FileHash -LiteralPath (Join-Path $target $entry.Path)).Hash}
    $manifest|ConvertTo-Json -Depth 3|Set-Content -LiteralPath $manifestPath -Encoding utf8
    Write-Host 'Исправление установлено. Теперь запустите 1-Check.cmd.'
    Write-Host 'Настройки SQL и права не менялись. Без доступа к ресурсам сервера полный тест останется заблокирован.'
    exit 0
} catch {
    Write-Host ('Исправление не выполнено: '+$_.Exception.Message)
    exit 1
} finally {if($locked){$mutex.ReleaseMutex()};$mutex.Dispose()}
