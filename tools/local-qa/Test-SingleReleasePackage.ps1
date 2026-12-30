[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$PackageDirectory,
      [Parameter(Mandatory=$true)][string]$OfficeRuntimeBinding)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
$package = (Resolve-Path -LiteralPath $PackageDirectory).Path
$bindingSha = (Get-FileHash -LiteralPath $OfficeRuntimeBinding -Algorithm SHA256).Hash
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('gmc-single-package-' + [guid]::NewGuid().ToString('N') + ' with spaces')
New-Item -ItemType Directory -Path $fixture | Out-Null
$bootstrap = Join-Path $package 'GmcSmeta.Launcher.exe'
function Check([bool]$ok,[string]$message) { if (!$ok) { throw $message }; Write-Output "PASS $message" }
function Read-EntryText($archive,[string]$name) {
    $reader = [IO.StreamReader]::new($archive.GetEntry($name).Open())
    try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
}
function EntryHash($archive,[string]$name) {
    $stream = $archive.GetEntry($name).Open()
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($stream)) }
    finally { $stream.Dispose(); $sha.Dispose() }
}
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
    $expected = @('GMC-Smeta-Next-win-x64.zip','GMC-Smeta-Next-win-x64-fx.zip','GmcSmeta.Launcher.exe','GMC-Smeta-CSharp-Start.exe','SHA256SUMS.txt')
    Check ($files.Count -eq $expected.Count -and @($files | Where-Object Name -notin $expected).Count -eq 0) 'full and compact archives, two entry points and SHA256 manifest'
    $fullZip = Get-Item -LiteralPath (Join-Path $package 'GMC-Smeta-Next-win-x64.zip')
    $compactZip = Get-Item -LiteralPath (Join-Path $package 'GMC-Smeta-Next-win-x64-fx.zip')
    Check ($compactZip.Length -lt $fullZip.Length) 'compact update is smaller than the full bundle'
    Check (@($files | Where-Object Length -gt 1MB).Count -eq 2) 'only archives are large uploaded files'
    Write-Output ("SIZE full={0:N2} MiB; compact={1:N2} MiB" -f ($fullZip.Length / 1MB),($compactZip.Length / 1MB))
    Check ((Get-Item -LiteralPath $bootstrap).Length -lt 100KB) 'bootstrap is under 100 KB'
    Check ((Get-FileHash -LiteralPath $bootstrap).Hash -eq (Get-FileHash -LiteralPath (Join-Path $package 'GMC-Smeta-CSharp-Start.exe')).Hash) 'office and generic entry points are identical small binaries'
    $sumLines = @(Get-Content -LiteralPath (Join-Path $package 'SHA256SUMS.txt'))
    $sourceHashLines = @($sumLines | Where-Object { $_ -cmatch '^# launcher-source-sha256: [0-9a-f]{64}$' })
    Check ($sourceHashLines.Count -eq 1) 'one exact launcher source fingerprint'
    $sourceHash = $sourceHashLines[0].Substring('# launcher-source-sha256: '.Length)
    Check (@($sumLines | Where-Object { $_ -match '^[0-9a-fA-F]{64}  ' }).Count -eq 4) 'one checksum per asset'
    foreach ($asset in $files | Where-Object Name -ne 'SHA256SUMS.txt') {
        $hash = (Get-FileHash -LiteralPath $asset.FullName -Algorithm SHA256).Hash
        Check (@($sumLines | Where-Object { $_ -ieq "$hash  $($asset.Name)" }).Count -eq 1) ('SHA256 ' + $asset.Name)
    }
    $good = Join-Path $fixture 'valid'
    FixtureZip $good $false
    Check ((Invoke-Bootstrap $good) -eq 0) 'Framework bootstrap verifies SC/FX installed host, missing runtime fallback and external state paths'
    Check ((Get-Content -LiteralPath (Join-Path $good 'test-result.txt') -Raw) -match 'SC/FX installed host resolution, missing runtime fallback, hash checks') 'test completed without network, shortcut or installation'
    $corrupt = Join-Path $fixture 'corrupt'
    FixtureZip $corrupt $false
    [IO.File]::AppendAllText((Join-Path $corrupt 'GMC-Smeta-Next-win-x64.zip'),'corruption')
    Check ((Invoke-Bootstrap $corrupt) -ne 0) 'corrupt archive rejected before host execution'
    $traversal = Join-Path $fixture 'traversal'
    FixtureZip $traversal $true
    Check ((Invoke-Bootstrap $traversal) -ne 0 -and !(Test-Path -LiteralPath (Join-Path $traversal 'escape.txt'))) 'ZIP traversal rejected'
    $fullVersion = $null
    $fullSchema = $null
    foreach ($flavor in @('sc','fx')) {
        $asset = if ($flavor -eq 'sc') { $fullZip } else { $compactZip }
        $archive = [IO.Compression.ZipArchive]::new([IO.File]::OpenRead($asset.FullName))
        try {
            foreach ($name in @('GmcSmeta.Launcher.exe','GmcSmeta.Launcher.dll','GmcSmeta.Launcher.deps.json','GmcSmeta.Launcher.runtimeconfig.json',
                                'GMC-Smeta-Next.exe','GMC-Smeta-Next.dll','GMC-Smeta-Next.deps.json','GMC-Smeta-Next.runtimeconfig.json','GmcSmeta.Core.dll',
                                'GmcSmeta.RuntimeSetup.exe','GmcSmeta.RuntimeSetup.dll','GmcSmeta.RuntimeSetup.deps.json','GmcSmeta.RuntimeSetup.runtimeconfig.json','OFFICE-LAUNCH-CONFIG.md',
                                'GMC-Smeta-CSharp-Start.exe','gmc-package-version.txt','gmc-package-schema.txt','s01-runtime-capability.txt','s01-office-runtime-required.txt')) {
                Check ($null -ne $archive.GetEntry($name)) ("$flavor contains $name")
            }
            Check ((EntryHash $archive 'GmcSmeta.Launcher.exe') -eq (EntryHash $archive 'GMC-Smeta-CSharp-Start.exe')) "$flavor inner entry points are identical"
            $version = (Read-EntryText $archive 'gmc-package-version.txt').Trim()
            $schema = (Read-EntryText $archive 'gmc-package-schema.txt').Trim()
            $marker = (Read-EntryText $archive 's01-runtime-capability.txt').Trim() -replace '\r?\n', ';'
            Check ($version -match '^\d+\.\d+\.\d+(\.\d+)?$' -and $schema -match '^\d+$') "$flavor valid version and schema metadata"
            Check ($marker -ceq "GMC-S01-RUNTIME-1;schema=$schema;contracts=1,2") "$flavor runtime capability matches package schema"
            Check ((Read-EntryText $archive 's01-office-runtime-required.txt').Trim() -ceq 'GMC-S01-OFFICE-RUNTIME-REQUIRED-1') "$flavor requires approved Office runtime binding"
            foreach ($runtime in @('hostfxr.dll','hostpolicy.dll','coreclr.dll','PresentationFramework.dll','System.Private.CoreLib.dll')) {
                $count = @($archive.Entries | Where-Object FullName -match ('(^|[/\\])' + [regex]::Escape($runtime) + '$')).Count
                Check ($count -eq $(if ($flavor -eq 'sc') { 1 } else { 0 })) "$flavor has expected runtime copy count of $runtime"
            }
            # The packaged administrative tool uses the same desktop runtime
            # as the two ordinary entry points; its standalone CLI remains separate.
            $sharedFrameworks = $null
            foreach ($name in @('GMC-Smeta-Next.runtimeconfig.json','GmcSmeta.Launcher.runtimeconfig.json','GmcSmeta.RuntimeSetup.runtimeconfig.json')) {
                $config = (Read-EntryText $archive $name | ConvertFrom-Json).runtimeOptions
                $frameworks = @(if ($flavor -eq 'sc') { $config.includedFrameworks } else { $config.frameworks })
                Check ($config.tfm -ceq 'net10.0' -and $frameworks.Count -eq 2) "$flavor $name uses the exact shared .NET 10 framework pair"
                Check (@($frameworks | Where-Object { $_.name -ceq 'Microsoft.NETCore.App' -and $_.version -match '^10\.\d+\.\d+$' }).Count -eq 1) "$flavor $name uses stable Core 10"
                Check (@($frameworks | Where-Object { $_.name -ceq 'Microsoft.WindowsDesktop.App' -and $_.version -match '^10\.\d+\.\d+$' }).Count -eq 1) "$flavor $name uses stable Desktop 10"
                $frameworkKey = ($frameworks | Sort-Object name | ForEach-Object { "$($_.name)=$($_.version)" }) -join ';'
                if ($null -eq $sharedFrameworks) { $sharedFrameworks = $frameworkKey }
                Check ($frameworkKey -ceq $sharedFrameworks) "$flavor $name matches the exact shared framework versions"
            }
            if ($flavor -eq 'sc') {
                $fullVersion = $version
                $fullSchema = $schema
            } else {
                Check ($version -ceq $fullVersion -and $schema -ceq $fullSchema) 'full and compact version/schema match'
            }
        } finally { $archive.Dispose() }
    }
    $entryPointVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($bootstrap).ProductVersion
    Check ($entryPointVersion -ceq "$fullVersion+$sourceHash") 'actual bootstrap PE ProductVersion matches package version and launcher source fingerprint'
    # Exercise the actual managed host's explicit-runtime process
    # contract on both verified archives. The check never launches WPF,
    # RuntimeSetup, SQL, a real profile or a network request.
    $managedCheck = Join-Path $fixture 'compiled-managed-host'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($fullZip.FullName,$managedCheck)
    $managed = Join-Path $managedCheck 'GmcSmeta.Launcher.exe'
    $process = Start-Process -FilePath $managed -ArgumentList @('--office-runtime-package-check',('"' + $package + '"'),$bindingSha) -WindowStyle Hidden -Wait -PassThru
    Check ($process.ExitCode -eq 0) 'compiled managed host verifies both sealed RuntimeSetup tools, exact embedded bindings and explicit runtime process contracts'
    Write-Output 'RESULT both release package variants PASS; no network, SQL or installation performed'
} finally {
    $absolute = [IO.Path]::GetFullPath($fixture)
    $allowed = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    if (!$absolute.StartsWith($allowed,[StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($absolute) -notlike 'gmc-single-package-*') { throw 'Unsafe fixture cleanup path.' }
    Remove-Item -LiteralPath $absolute -Recurse -Force
}
