[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$root=$PSScriptRoot
$statePath=Join-Path $root 'Manual\fixture.json'
$run=Join-Path $root ('Results\Background\run-'+[DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ')+'-'+[guid]::NewGuid().ToString('N').Substring(0,6))
New-Item -ItemType Directory -Path $run | Out-Null
$result=[ordered]@{Status='RUNNING';Undo='NOT_RUN';Concurrent='NOT_RUN';Cleaned=$false;Failure='';ProductVersion='1.35.30';StartedUtc=[DateTime]::UtcNow.ToString('O');FinishedUtc=''}
$createdByThisRun=$false
try {
    if(Test-Path -LiteralPath $statePath) {
        $old=Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
        if(!$old.Cleaned){throw 'Previous fixture not cleaned; review it before a new run'}
        Move-Item -LiteralPath $statePath -Destination (Join-Path $run 'previous-fixture.json')
    }
    $hashes=Get-Content -LiteralPath (Join-Path $root 'Results\Background\product-hashes.json') -Raw | ConvertFrom-Json
    foreach($entry in $hashes) {
        $file=Join-Path $root ('Manual\app-1.35.30\'+[IO.Path]::GetFileName($entry.Path))
        if((Get-FileHash -LiteralPath $file).Hash -ne $entry.Hash){throw 'Product binary changed; review version before comparing tests'}
    }
    Write-Output 'Creating a new bounded synthetic fixture'
    $createdByThisRun=$true
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Manual\Manual-F61.ps1') -Mode Setup -BackgroundFixture
    if($LASTEXITCODE -ne 0){throw 'Fixture setup failed'}
    foreach($name in @('Undo','ConcurrentA','ConcurrentB')) {
        $log=Join-Path $root "outputs\background-$name.log"
        if(Test-Path -LiteralPath $log){Copy-Item -LiteralPath $log -Destination (Join-Path $run "previous-$name.log")}
    }
    Write-Output 'Running Undo/Redo on the installed product DLLs'
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Run-Background.ps1') -Check Undo
    $undoLog=Join-Path $root 'outputs\background-Undo.log'
    Copy-Item -LiteralPath $undoLog -Destination $run
    $text=Get-Content -LiteralPath $undoLog -Raw
    # The original driver can return zero even when the check logs an exception.
    # Require the final expected checkpoint and reject exception text.
    $result.Undo=if($text -match 'PASS: cached stale estimate waits for nested read' -and $text -notmatch 'System\.[\w.]*Exception'){'PASS'}else{'FAIL_OR_INCOMPLETE'}
    Write-Output ('Undo result: '+$result.Undo)
    Write-Output 'Running two concurrent WPF clients on isolated desktops'
    $processes=@()
    foreach($check in @('ConcurrentA','ConcurrentB')) {
        $argsList=@('-NoProfile','-ExecutionPolicy','Bypass','-File',('"'+(Join-Path $root 'Run-Background.ps1')+'"'),'-Check',$check)
        $processes+=Start-Process -FilePath 'powershell.exe' -ArgumentList $argsList -WindowStyle Hidden -PassThru
    }
    foreach($process in $processes){$process.WaitForExit()}
    $passed=$true
    foreach($check in @('ConcurrentA','ConcurrentB')) {
        $log=Join-Path $root "outputs\background-$check.log"
        Copy-Item -LiteralPath $log -Destination $run
        $text=Get-Content -LiteralPath $log -Raw
        if($text -notmatch 'same-cell conflict, original/current/input, readback without replay' -or
           $text -notmatch 'fresh WPF open, independent documents' -or $text -match 'System\.[\w.]*Exception'){$passed=$false}
        if($check -eq 'ConcurrentA' -and $text -notmatch 'actual WPF insert and buffered input use committed insertion revision'){$passed=$false}
    }
    $result.Concurrent=if($passed){'PASS'}else{'FAIL_OR_INCOMPLETE'}
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Manual\Manual-F61.ps1') -Mode Read | Out-File -LiteralPath (Join-Path $run 'sql-after-checks.txt') -Encoding utf8
    $result.Status=if($result.Undo -eq 'PASS' -and $result.Concurrent -eq 'PASS'){'PASS'}else{'NEEDS_ATTENTION'}
} catch {
    $result.Status='BLOCKED'; $result.Failure=$_.Exception.Message
    Write-Output $result.Failure
} finally {
    if($createdByThisRun -and (Test-Path -LiteralPath $statePath)) {
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Manual\Manual-F61.ps1') -Mode Cleanup
        if($LASTEXITCODE -ne 0){$result.Status='CLEANUP_UNCONFIRMED'}
        $state=Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
        $result.Cleaned=[bool]$state.Cleaned
        Copy-Item -LiteralPath $statePath -Destination $run
    }
    $result.FinishedUtc=[DateTime]::UtcNow.ToString('O')
    $result | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'result.json') -Encoding utf8
    Write-Output ('Results: '+$run)
    Write-Output ('Status: '+$result.Status)
}
if($result.Status -eq 'PASS' -and $result.Cleaned){exit 0}
exit 1
