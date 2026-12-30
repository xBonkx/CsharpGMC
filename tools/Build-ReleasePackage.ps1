# Build only. No GitHub writes, tags, installation, SQL or RELEASE_VERSION changes.
[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$Version,
      [Parameter(Mandatory=$true)][int]$SchemaVersion,
      [Parameter(Mandatory=$true)][string]$WorkDirectory,
      [Parameter(Mandatory=$true)][string]$OutputDirectory,
      [Parameter(Mandatory=$true)][string]$OfficeRuntimeBinding)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$work = [IO.Path]::GetFullPath($WorkDirectory)
$out = [IO.Path]::GetFullPath($OutputDirectory)
if ((Test-Path $out) -and @(Get-ChildItem -LiteralPath $out -Force).Count) { throw 'Output directory must be empty.' }
if ((Test-Path $work) -and @(Get-ChildItem -LiteralPath $work -Force).Count) { throw 'Work directory must be empty.' }
New-Item -ItemType Directory -Path $work,$out -Force | Out-Null
# Pin a single immutable copy of the explicitly admin-exported binding before
# any product publish. Never infer the SQL target or print configuration bytes.
$inputBinding = (Resolve-Path -LiteralPath $OfficeRuntimeBinding).Path
if ([IO.DriveInfo]::new([IO.Path]::GetPathRoot($inputBinding)).DriveType -ne [IO.DriveType]::Fixed) { throw 'Office binding must be a local file.' }
$bindingItem = Get-Item -LiteralPath $inputBinding -Force
if ($bindingItem.PSIsContainer -or ($bindingItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    $bindingItem.Length -le 0 -or $bindingItem.Length -gt 16384) { throw 'Invalid Office binding file.' }
for ($parent=$bindingItem.Directory; $null -ne $parent; $parent=$parent.Parent) {
    if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Redirected Office binding path refused.' }
}
$binding = Join-Path $work 'approved-office-binding.json'
$stream = [IO.File]::Open($inputBinding,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
try {
    if ($stream.Length -le 0 -or $stream.Length -gt 16384) { throw 'Invalid Office binding size.' }
    $copy = [IO.File]::Open($binding,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try { $stream.CopyTo($copy); $copy.Flush($true) } finally { $copy.Dispose() }
} finally { $stream.Dispose() }
& dotnet run --project (Join-Path $PSScriptRoot 'launcher/OfficeBindingCheck/OfficeBindingCheck.csproj') -c Release -- $binding
if ($LASTEXITCODE -ne 0) { throw 'Approved Office binding format not verified. Release cancelled.' }
$bindingSha = (Get-FileHash -LiteralPath $binding -Algorithm SHA256).Hash
$hash = & (Join-Path $PSScriptRoot 'Get-LauncherSourceHash.ps1') -RepositoryRoot $repo -OfficeBindingSha256 $bindingSha
# All executables use the same SDK/runtime. Keep one copy of each file
# and reject an inconsistent assembly rather than overwriting either build.
function Merge-PublishedFiles([string]$Source,[string]$Destination) {
    $prefix = $Source.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    foreach ($file in Get-ChildItem -LiteralPath $Source -File -Recurse) {
        if (-not $file.FullName.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Published file escaped its directory: $($file.FullName)"
        }
        # Path.GetRelativePath is unavailable in Windows PowerShell 5.1.
        $relative = $file.FullName.Substring($prefix.Length)
        $target = Join-Path $Destination $relative
        if (Test-Path -LiteralPath $target) {
            if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $target).Hash) {
                throw "Shared runtime collision: $relative"
            }
        } else {
            New-Item -ItemType Directory -Path (Split-Path $target -Parent) -Force | Out-Null
            Copy-Item -LiteralPath $file.FullName -Destination $target
        }
    }
}
Push-Location $repo
try {
    # First install uses the full bundle. Existing .NET 10 Desktop installations
    # can use the compact bundle with exactly the same application and launcher.
    foreach ($flavor in @('sc','fx')) {
        $selfContained = if ($flavor -eq 'sc') { 'true' } else { 'false' }
        $app = Join-Path $work ('app-' + $flavor)
        $launcher = Join-Path $work ('launcher-' + $flavor)
        & dotnet publish src/GmcSmeta.App/GmcSmeta.App.csproj -c Release -r win-x64 --self-contained $selfContained `
            -p:Version=$Version -p:S01OfficeRelease=true "-p:S01OfficeBindingResource=$binding" -p:DebugType=None -p:DebugSymbols=false -o $app --nologo -v q
        if ($LASTEXITCODE -ne 0) { throw "Application publish failed: $flavor." }
        & dotnet publish tools/launcher/GmcSmeta.Launcher/GmcSmeta.Launcher.csproj -c Release -r win-x64 --self-contained $selfContained `
            -p:PublishSingleFile=false -p:Version=$Version -p:LauncherSourceHash=$hash -p:S01OfficeRelease=true "-p:S01OfficeBindingResource=$binding" -p:DebugType=None -p:DebugSymbols=false -o $launcher --nologo -v q
        if ($LASTEXITCODE -ne 0) { throw "Launcher publish failed: $flavor." }
        # Ship the explicit, separately invoked administrative tool inside
        # the same checksummed release. The ordinary updater never runs it.
        $setup = Join-Path $work ('runtime-setup-' + $flavor)
        & dotnet publish tools/runtime-setup/GmcSmeta.RuntimeSetup/GmcSmeta.RuntimeSetup.csproj -c Release -r win-x64 --self-contained $selfContained `
            -p:PublishSingleFile=false -p:Version=$Version -p:S01OfficeRelease=true -p:DebugType=None -p:DebugSymbols=false -o $setup --nologo -v q
        if ($LASTEXITCODE -ne 0) { throw "RuntimeSetup publish failed: $flavor." }
        Merge-PublishedFiles $launcher $app
        Merge-PublishedFiles $setup $app
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'runtime-setup/OFFICE-LAUNCH-CONFIG.md') -Destination $app
        Copy-Item -LiteralPath (Join-Path $app 'GmcSmeta.Launcher.exe') -Destination (Join-Path $app 'GMC-Smeta-CSharp-Start.exe')
        Set-Content -LiteralPath (Join-Path $app 'gmc-package-version.txt') -Value $Version -Encoding utf8
        Set-Content -LiteralPath (Join-Path $app 'gmc-package-schema.txt') -Value $SchemaVersion -Encoding utf8
        # Only the new official release requires S-01 on the Office path.
        # Earlier capability-only packages and isolated/demo builds keep their contract.
        Set-Content -LiteralPath (Join-Path $app 's01-office-runtime-required.txt') -Value 'GMC-S01-OFFICE-RUNTIME-REQUIRED-1' -Encoding utf8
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
