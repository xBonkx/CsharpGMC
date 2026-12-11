# Diagnostic build only: no release, tag, installation, SQL or version mutation.
[CmdletBinding()]
param([string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$nonce = [guid]::NewGuid().ToString('N').Substring(0,8)
$work = Join-Path $repo ('outputs/f61-portable-build-' + $nonce)
if (!$OutputDirectory) {$OutputDirectory = Join-Path $repo ('outputs/F61-Check-' + $nonce)}
$out = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $out) {throw 'Use a new output directory.'}
$package = Join-Path $out 'F61-Check'
$app = Join-Path $package 'app'
$pilot = Join-Path $work 'pilot'
New-Item -ItemType Directory -Path $work,$app -Force | Out-Null
Push-Location $repo
try {
    & dotnet publish tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o $app --nologo -v quiet *> (Join-Path $work 'wpf-publish.log')
    if ($LASTEXITCODE -ne 0) {throw ('WPF publish failed: ' + $work)}
    & dotnet publish tests/GmcSmeta.Pilot.E2E/GmcSmeta.Pilot.E2E.csproj -c Release -r win-x64 --self-contained true -p:F61Portable=true -p:DebugType=None -p:DebugSymbols=false -o $pilot --nologo -v quiet *> (Join-Path $work 'pilot-publish.log')
    if ($LASTEXITCODE -ne 0) {throw ('Pilot publish failed: ' + $work)}
    $prefix = $pilot.TrimEnd('\') + '\'
    foreach ($file in Get-ChildItem -LiteralPath $pilot -File -Recurse) {
        $relative = $file.FullName.Substring($prefix.Length)
        $target = Join-Path $app $relative
        if (Test-Path -LiteralPath $target) {
            if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $target).Hash) {throw ('Shared runtime collision: '+$relative)}
        } else {
            New-Item -ItemType Directory -Path (Split-Path $target -Parent) -Force | Out-Null
            Copy-Item -LiteralPath $file.FullName -Destination $target
        }
    }
    # Keep only diagnostic entry points. Referenced WPF DLL/resources remain.
    $normalHost = Join-Path $app 'GMC-Smeta-Next.exe'
    if (Test-Path -LiteralPath $normalHost) {Remove-Item -LiteralPath $normalHost}
    New-Item -ItemType Directory -Path (Join-Path $package 'tools/local-qa'),(Join-Path $package 'src/GmcSmeta.App'),(Join-Path $package 'outputs') -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $repo 'tools/local-qa/Invoke-IsolatedWpf.ps1') -Destination (Join-Path $package 'tools/local-qa/Invoke-IsolatedWpf.ps1')
    Copy-Item -LiteralPath (Join-Path $repo 'src/GmcSmeta.App/App.xaml') -Destination (Join-Path $package 'src/GmcSmeta.App/App.xaml')
    [IO.File]::WriteAllText((Join-Path $package 'GmcSmeta.slnx'), '<Solution />')
    # Windows PowerShell 5.1 needs a BOM for the Russian instructions/report.
    foreach ($file in Get-ChildItem (Join-Path $repo 'tools/f61-portable') -File | Where-Object Name -NotLike 'Test-*') {
        $target = Join-Path $package $file.Name
        if ($file.Extension -in '.ps1','.txt') {
            [IO.File]::WriteAllText($target,[IO.File]::ReadAllText($file.FullName),(New-Object Text.UTF8Encoding($true)))
        } else {Copy-Item -LiteralPath $file.FullName -Destination $target}
    }
    $head = (& git rev-parse HEAD).Trim()
    @{FormatVersion=1;Purpose='F61 bounded portable diagnostic, not a product release';BaseSource=$head;WorkingTree=(& git status --short);BuiltUtc=[DateTime]::UtcNow.ToString('O');Runtime='self-contained win-x64';ExpectedServer='DIMA\SQLEXPRESS';Endpoint='tcp:DIMA,1433';HomeProfile='Explicit isolated Windows host\GMCF61 TCP 14333 or default instance TCP 1433; validated TLS; non-admin F61 login';Data='synthetic only';MaxClients=2;RowsPerDocument=2501} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $package 'f61-portable.json') -Encoding utf8
    $packagePrefix = $package.TrimEnd('\')+'\'
    $manifest = @(Get-ChildItem -LiteralPath $package -File -Recurse | ForEach-Object {
        @{Path=$_.FullName.Substring($packagePrefix.Length);Sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash}
    })
    $manifest | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $package 'files.json') -Encoding utf8
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = Join-Path $out 'F61-Check-win-x64.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($package,$zip,[IO.Compression.CompressionLevel]::Optimal,$true)
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    ($hash+'  F61-Check-win-x64.zip') | Set-Content -LiteralPath (Join-Path $out 'SHA256SUMS.txt') -Encoding ascii
    @{Archive=$zip;Sha256=$hash;Files=$manifest.Count;WorkDirectory=$work;PackageDirectory=$package} | ConvertTo-Json | Write-Output
} finally {Pop-Location}
