$ErrorActionPreference='Stop'
$shared=Join-Path $PSScriptRoot 'S01UpdatePaths.ps1'
if(-not(Test-Path -LiteralPath $shared)){throw 'S-01 atomic update publisher is not implemented'}
. $shared
$testRoot=Join-Path ([IO.Path]::GetTempPath()) ('GmcS01UpdaterTest_'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path (Join-Path $testRoot 'versions') -Force | Out-Null
function Candidate([string]$name,[string]$commit) {
    $dir=Join-Path $testRoot ('versions\'+$name)
    New-Item -ItemType Directory -Path $dir | Out-Null
    foreach($file in @('GmcSmeta.App.exe','GMC-Smeta-Next.dll','GmcSmeta.Core.dll','GMC-Smeta-Next.deps.json','GMC-Smeta-Next.runtimeconfig.json')) {
        [IO.File]::WriteAllText((Join-Path $dir $file),$name)
    }
    New-S01BuildManifest -Directory $dir -Commit $commit -Version '1.35.31' | Out-Null
    return $dir
}
function MustFail([scriptblock]$action) {
    $failed=$false
    try { & $action | Out-Null } catch { $failed=$true }
    if(-not $failed){throw 'Expected publication rejection'}
}
try {
    $hashInput=Join-Path $testRoot 'hash-input.txt'
    [IO.File]::WriteAllText($hashInput,'abc',(New-Object Text.UTF8Encoding($false)))
    if((Get-S01FileHash $hashInput) -cne 'BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD') {
        throw 'Incorrect file hash formatting or streaming'
    }
    Write-Output 'PASS: file hash does not depend on PowerShell module autoloading'
    $one=Candidate 'first' ('a'*40)
    Publish-S01Current -InstallRoot $testRoot -Directory $one | Out-Null
    $before=[IO.File]::ReadAllText((Join-Path $testRoot 'current-app.json'))
    $two=Candidate 'second' ('b'*40)
    [IO.File]::AppendAllText((Join-Path $two 'GmcSmeta.Core.dll'),'corrupt')
    MustFail {Publish-S01Current -InstallRoot $testRoot -Directory $two}
    if($before -cne [IO.File]::ReadAllText((Join-Path $testRoot 'current-app.json'))){throw 'Failed update changed the current pointer'}
    Write-Output 'PASS: incomplete or corrupted build preserves the current application'
    New-S01BuildManifest -Directory $two -Commit ('b'*40) -Version '1.35.31' | Out-Null
    $running=[IO.File]::Open((Join-Path $one 'GMC-Smeta-Next.dll'),'Open','Read','Read')
    try {Publish-S01Current -InstallRoot $testRoot -Directory $two | Out-Null} finally {$running.Dispose()}
    if((Get-S01Current -InstallRoot $testRoot).Commit -cne ('b'*40)){throw 'New pointer not published'}
    if(-not(Test-Path -LiteralPath (Join-Path $one 'GMC-Smeta-Next.dll'))){throw 'Previous application deleted'}
    Write-Output 'PASS: an open previous binary does not block publication or get overwritten'
    $previous=Get-Content -LiteralPath (Join-Path $testRoot 'previous-app.json') -Raw | ConvertFrom-Json
    if($previous.Commit -cne ('a'*40)){throw 'Previous pointer was not retained'}
    Write-Output 'PASS: previous application pointer retained'
    MustFail {Publish-S01Current -InstallRoot $testRoot -Directory ([IO.Path]::GetTempPath())}
    Write-Output 'PASS: candidate outside the version directory rejected'
    $manifestPath=Join-Path $two 'gmc-s01-build.json'
    $manifest=Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $manifest.Flavor='strict'
    [IO.File]::WriteAllText($manifestPath,($manifest|ConvertTo-Json))
    MustFail {Get-S01Current -InstallRoot $testRoot}
    Write-Output 'PASS: a non-ordinary build is not launched'
    $manifest.Flavor='ordinary'
    [IO.File]::WriteAllText($manifestPath,($manifest|ConvertTo-Json))
    Invoke-S01Cleanup -InstallRoot $testRoot
    if(Test-Path -LiteralPath $one){throw 'Closed old version was not deleted'}
    if(-not(Test-Path -LiteralPath $two)){throw 'Current version was deleted'}
    if(Test-Path -LiteralPath (Join-Path $testRoot 'previous-app.json')){throw 'Deleted version pointer retained'}
    Write-Output 'PASS: closed old version deleted, current version preserved'
    MustFail {Remove-S01OwnedDirectory -InstallRoot $testRoot -Directory ([IO.Path]::GetTempPath())}
    Write-Output 'PASS: recursive deletion outside owned directories refused'
    $running=Join-Path $testRoot 'state\running'
    New-Item -ItemType Directory -Path $running -Force | Out-Null
    $pin=Join-Path $running 'active.json'
    Write-S01AtomicJson $pin ([pscustomobject]@{Pid=$PID;Exe=(Join-Path $two 'GmcSmeta.App.exe')})
    $three=Candidate 'third' ('c'*40)
    Publish-S01Current -InstallRoot $testRoot -Directory $three | Out-Null
    if(-not(Test-Path -LiteralPath $two)){throw 'Pinned active version deleted'}
    Remove-Item -LiteralPath $pin
    Invoke-S01Cleanup -InstallRoot $testRoot
    if(Test-Path -LiteralPath $two){throw 'Closed pinned version not cleaned on next launch'}
    Write-Output 'PASS: active version retained until closed, then removed'
} finally {
    $resolved=[IO.Path]::GetFullPath($testRoot)
    $temp=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')+'\'
    if($resolved.StartsWith($temp,[StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetFileName($resolved) -match '^GmcS01UpdaterTest_[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
