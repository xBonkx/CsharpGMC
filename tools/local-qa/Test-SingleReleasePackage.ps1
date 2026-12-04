[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$PackageDirectory)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
$package = (Resolve-Path -LiteralPath $PackageDirectory).Path
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('gmc-single-package-' + [guid]::NewGuid().ToString('N') + ' with spaces')
New-Item -ItemType Directory -Path $fixture | Out-Null
$bootstrap = Join-Path $package 'GmcSmeta.Launcher.exe'
function Check([bool]$ok,[string]$message) { if (!$ok) { throw $message }; Write-Output "PASS $message" }
function Invoke-Bootstrap([string]$path) {
    $process = Start-Process -FilePath $bootstrap -ArgumentList @('--bootstrap-test',('"' + $path + '"')) -WindowStyle Hidden -Wait -PassThru
    return $process.ExitCode
}
function FixtureZip([string]$path,[bool]$traversal) {
    New-Item -ItemType Directory -Path $path -Force | Out-Null
    $archive = Join-Path $path 'GMC-Smeta-Next-win-x64.zip'
    $file = [IO.File]::Open($archive,[IO.FileMode]::CreateNew)
    try {
        $zip = [IO.Compression.ZipArchive]::new($file,[IO.Compression.ZipArchiveMode]::Create,$true)
        try {
            foreach ($name in @('GmcSmeta.Launcher.exe','GMC-Smeta-CSharp-Start.exe','GmcSmeta.Launcher.dll','hostfxr.dll','GMC-Smeta-Next.exe')) {
                $entry = $zip.CreateEntry($name)
                $stream = $entry.Open()
                try { $stream.WriteByte(42) } finally { $stream.Dispose() }
            }
            if ($traversal) { [void]$zip.CreateEntry('../escape.txt') }
        } finally { $zip.Dispose() }
    } finally { $file.Dispose() }
    $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
    Set-Content -LiteralPath (Join-Path $path 'SHA256SUMS.txt') -Value "$hash  GMC-Smeta-Next-win-x64.zip"
}
try {
    $files = @(Get-ChildItem -LiteralPath $package -File)
    Check ($files.Count -eq 4) 'one archive, two entry points and SHA256 manifest'
    Check (@($files | Where-Object Length -gt 1MB).Count -eq 1) 'exactly one large uploaded file'
    Check ((Get-Item -LiteralPath $bootstrap).Length -lt 100KB) 'bootstrap is under 100 KB'
    Check ((Get-FileHash -LiteralPath $bootstrap).Hash -eq (Get-FileHash -LiteralPath (Join-Path $package 'GMC-Smeta-CSharp-Start.exe')).Hash) 'office and generic entry points are identical small binaries'
    $sumLines = @(Get-Content -LiteralPath (Join-Path $package 'SHA256SUMS.txt'))
    foreach ($asset in $files | Where-Object Name -ne 'SHA256SUMS.txt') {
        $hash = (Get-FileHash -LiteralPath $asset.FullName -Algorithm SHA256).Hash
        Check (@($sumLines | Where-Object { $_ -ieq "$hash  $($asset.Name)" }).Count -eq 1) ('SHA256 ' + $asset.Name)
    }
    $good = Join-Path $fixture 'valid'
    FixtureZip $good $false
    Check ((Invoke-Bootstrap $good) -eq 0) 'Framework bootstrap verified extraction and rejects external installed-state path'
    Check (Test-Path -LiteralPath (Join-Path $good 'test-result.txt')) 'test completed without network, shortcut or installation'
    $corrupt = Join-Path $fixture 'corrupt'
    FixtureZip $corrupt $false
    [IO.File]::AppendAllText((Join-Path $corrupt 'GMC-Smeta-Next-win-x64.zip'),'corruption')
    Check ((Invoke-Bootstrap $corrupt) -ne 0) 'corrupt archive rejected before host execution'
    $traversal = Join-Path $fixture 'traversal'
    FixtureZip $traversal $true
    Check ((Invoke-Bootstrap $traversal) -ne 0 -and !(Test-Path -LiteralPath (Join-Path $traversal 'escape.txt'))) 'ZIP traversal rejected'
    $archive = [IO.Compression.ZipArchive]::new([IO.File]::OpenRead((Join-Path $package 'GMC-Smeta-Next-win-x64.zip')))
    try {
        foreach ($name in 'hostfxr.dll','coreclr.dll','GmcSmeta.Launcher.dll','GMC-Smeta-Next.exe','GMC-Smeta-CSharp-Start.exe') {
            Check ($null -ne $archive.GetEntry($name)) ('shared bundle contains ' + $name)
        }
        Check (@($archive.Entries | Where-Object FullName -match '(^|/)coreclr.dll$').Count -eq 1) 'runtime stored once'
    } finally { $archive.Dispose() }
    Write-Output 'RESULT single release package PASS; no network, SQL or installation performed'
} finally {
    $absolute = [IO.Path]::GetFullPath($fixture)
    $allowed = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    if (!$absolute.StartsWith($allowed,[StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($absolute) -notlike 'gmc-single-package-*') { throw 'Unsafe fixture cleanup path.' }
    Remove-Item -LiteralPath $absolute -Recurse -Force
}
