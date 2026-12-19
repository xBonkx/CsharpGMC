# No SQL can be used by this test. -WithBuild additionally invokes the real offline build/profile.
[CmdletBinding()]
param([switch]$WithBuild)
$ErrorActionPreference = 'Stop'
$runner = Join-Path $PSScriptRoot 'Invoke-KpCopyUndo.ps1'
$pwsh = (Get-Process -Id $PID).Path
function Test-Invocation([string[]]$Arguments, [string]$ExpectedResult, [string]$ExpectedStage, [int]$ExpectedExit) {
    $text = @(& $pwsh -NoLogo -NoProfile -File $runner @Arguments)
    if ($LASTEXITCODE -ne $ExpectedExit) { throw "Expected exit $ExpectedExit, got $LASTEXITCODE. $text" }
    $line = @($text -cmatch '^Report: ')
    if ($line.Count -ne 1) { throw "Expected one report location. $text" }
    $record = Get-Content -LiteralPath $line[0].Substring(8) -Raw | ConvertFrom-Json
    if ($record.Result -cne $ExpectedResult -or $record.Stage -cne $ExpectedStage -or
        $record.ExitCode -ne $ExpectedExit -or $record.SqlAttempted -ne $false -or $record.Instance -or
        $record.Profile -cne 's01-kp-copy-undo-v1') { throw "Wrong or unsafe runner result. $text" }
    if (Test-Path -LiteralPath (Join-Path (Split-Path $line[0].Substring(8)) 'baseline.json')) {
        throw 'An offline/refused invocation must not leave SQL evidence.'
    }
}
Test-Invocation -Arguments @('-RepoRoot', $PSScriptRoot) -ExpectedResult 'REFUSED' -ExpectedStage 'source' -ExpectedExit 2
if (!$IsWindows) {
    Test-Invocation -Arguments @('-RunSql') -ExpectedResult 'REFUSED' -ExpectedStage 'platform' -ExpectedExit 2
}
if ($WithBuild) {
    $root = Split-Path (Split-Path $PSScriptRoot)
    Test-Invocation -Arguments @() -ExpectedResult 'OFFLINE_PASS' -ExpectedStage 'offline' -ExpectedExit 0
    Test-Invocation -Arguments @('-RepoRoot', $root) -ExpectedResult 'OFFLINE_PASS' -ExpectedStage 'offline' -ExpectedExit 0
}
Write-Output 'PASS KP copy Undo runner entry-point checks; no SQL opened.'
