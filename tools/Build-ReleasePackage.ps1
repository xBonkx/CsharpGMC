# Build only. No GitHub writes, tags, installation, SQL or RELEASE_VERSION changes.
[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$Version,
      [Parameter(Mandatory=$true)][int]$SchemaVersion,
      [Parameter(Mandatory=$true)][string]$WorkDirectory,
      [Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$work = [IO.Path]::GetFullPath($WorkDirectory)
$out = [IO.Path]::GetFullPath($OutputDirectory)
if ((Test-Path $out) -and @(Get-ChildItem -LiteralPath $out -Force).Count) { throw 'Output directory must be empty.' }
if ((Test-Path $work) -and @(Get-ChildItem -LiteralPath $work -Force).Count) { throw 'Work directory must be empty.' }
New-Item -ItemType Directory -Path $work,$out -Force | Out-Null
$hash = & (Join-Path $PSScriptRoot 'Get-LauncherSourceHash.ps1') -RepositoryRoot $repo
Push-Location $repo
try {
    # First install uses the full bundle. Existing .NET 10 Desktop installations
    # can use the compact bundle with exactly the same application and launcher.
    foreach ($flavor in @('sc','fx')) {
        $selfContained = if ($flavor -eq 'sc') { 'true' } else { 'false' }
        $app = Join-Path $work ('app-' + $flavor)
        $launcher = Join-Path $work ('launcher-' + $flavor)
        & dotnet publish src/GmcSmeta.App/GmcSmeta.App.csproj -c Release -r win-x64 --self-contained $selfContained `
            -p:Version=$Version -p:DebugType=None -p:DebugSymbols=false -o $app --nologo -v q
        if ($LASTEXITCODE -ne 0) { throw "Application publish failed: $flavor." }
        & dotnet publish tools/launcher/GmcSmeta.Launcher/GmcSmeta.Launcher.csproj -c Release -r win-x64 --self-contained $selfContained `
            -p:PublishSingleFile=false -p:Version=$Version -p:LauncherSourceHash=$hash -p:DebugType=None -p:DebugSymbols=false -o $launcher --nologo -v q
        if ($LASTEXITCODE -ne 0) { throw "Launcher publish failed: $flavor." }
        # Both use the same SDK/runtime. Never silently overwrite differing shared files.
        $launcherPrefix = $launcher.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
        foreach ($file in Get-ChildItem -LiteralPath $launcher -File -Recurse) {
            if (-not $file.FullName.StartsWith($launcherPrefix, [StringComparison]::OrdinalIgnoreCase)) {
                throw "Launcher file escaped its publish directory: $($file.FullName)"
            }
            # Path.GetRelativePath is unavailable in Windows PowerShell 5.1.
            $relative = $file.FullName.Substring($launcherPrefix.Length)
            $target = Join-Path $app $relative
            if (Test-Path -LiteralPath $target) {
                if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $target).Hash) {
                    throw "Shared runtime collision: $relative"
                }
            } else {
                New-Item -ItemType Directory -Path (Split-Path $target -Parent) -Force | Out-Null
                Copy-Item -LiteralPath $file.FullName -Destination $target
            }
        }
        Copy-Item -LiteralPath (Join-Path $app 'GmcSmeta.Launcher.exe') -Destination (Join-Path $app 'GMC-Smeta-CSharp-Start.exe')
        Set-Content -LiteralPath (Join-Path $app 'gmc-package-version.txt') -Value $Version -Encoding utf8
        Set-Content -LiteralPath (Join-Path $app 'gmc-package-schema.txt') -Value $SchemaVersion -Encoding utf8
        & (Join-Path $PSScriptRoot 'verify-brand-icons.ps1') -ExePaths @(
            (Join-Path $app 'GMC-Smeta-Next.exe'), (Join-Path $app 'GmcSmeta.Launcher.exe'))
        $asset = if ($flavor -eq 'sc') { 'GMC-Smeta-Next-win-x64.zip' } else { 'GMC-Smeta-Next-win-x64-fx.zip' }
        Compress-Archive -Path (Join-Path $app '*') -DestinationPath (Join-Path $out $asset) -CompressionLevel Optimal
    }
    $framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
    $compiler = Join-Path $framework 'csc.exe'
    if (!(Test-Path $compiler)) { throw 'Windows .NET Framework compiler is required for the small bootstrap.' }
    $info = Join-Path $work 'BootstrapVersion.cs'
    [IO.File]::WriteAllText($info, ('[assembly:System.Reflection.AssemblyVersion("' + $Version + '")]' +
        '[assembly:System.Reflection.AssemblyFileVersion("' + $Version + '")]' +
        '[assembly:System.Reflection.AssemblyInformationalVersion("' + $Version + '+' + $hash + '")]'))
    & $compiler /nologo /target:winexe /platform:x64 /optimize+ /utf8output /codepage:65001 `
        /reference:System.Web.Extensions.dll /reference:System.Windows.Forms.dll /reference:System.IO.Compression.dll `
        /reference:System.IO.Compression.FileSystem.dll /reference:Microsoft.CSharp.dll `
        ("/win32icon:" + (Join-Path $repo 'src/GmcSmeta.App/Assets/app.ico')) `
        ("/out:" + (Join-Path $out 'GmcSmeta.Launcher.exe')) `
        (Join-Path $PSScriptRoot 'launcher/bootstrap/Bootstrap.cs') `
        (Join-Path $PSScriptRoot 'launcher/GmcSmeta.Launcher/RuntimeProbe.cs') $info
    if ($LASTEXITCODE -ne 0) { throw 'Bootstrap compile failed.' }
    Copy-Item -LiteralPath (Join-Path $out 'GmcSmeta.Launcher.exe') -Destination (Join-Path $out 'GMC-Smeta-CSharp-Start.exe')
    & (Join-Path $PSScriptRoot 'verify-brand-icons.ps1') -ExePaths @((Join-Path $out 'GmcSmeta.Launcher.exe'))
    & (Join-Path $PSScriptRoot 'Write-ReleaseChecksums.ps1') -Directory $out -LauncherSourceHash $hash
    Get-ChildItem -LiteralPath $out -File | Select-Object Name,Length
} finally { Pop-Location }
