# Stable identity of launcher build inputs, independent of application version and checkout line endings.
[CmdletBinding()]
param([string]$RepositoryRoot = (Split-Path $PSScriptRoot -Parent), [string]$OfficeBindingSha256)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $RepositoryRoot).Path
$paths = @(& git -C $root ls-files --cached --others --exclude-standard -- `
    tools/launcher/GmcSmeta.Launcher tools/launcher/OfficeBindingCheck tools/launcher/bootstrap tools/Build-ReleasePackage.ps1 src/GmcSmeta.Core/StartupTrace.cs src/GmcSmeta.Core/StartupTrace.LiveInput.cs src/GmcSmeta.App/Assets/app.ico `
    tools/Get-LauncherSourceHash.ps1 global.json NuGet.Config nuget.config Directory.Build.props Directory.Build.targets Directory.Packages.props)
if ($LASTEXITCODE -ne 0 -or $paths.Count -eq 0) { throw 'Cannot enumerate launcher build inputs.' }
[string[]]$paths = @($paths | Select-Object -Unique)
[Array]::Sort($paths, [StringComparer]::Ordinal)
Push-Location $root
try {
    $sdk = (& dotnet --version).Trim()
    if ($LASTEXITCODE -ne 0 -or $sdk -notmatch '^\d+\.\d+\.') { throw 'Cannot determine launcher SDK version.' }
} finally { Pop-Location }
$sha = [Security.Cryptography.SHA256]::Create()
try {
    $entries = @('gmc-launcher-source-v1', "sdk:$sdk")
    if ($OfficeBindingSha256) {
        if ($OfficeBindingSha256 -notmatch '^[0-9a-fA-F]{64}$') { throw 'Invalid Office binding fingerprint.' }
        $entries += ('office-runtime-binding-sha256:' + $OfficeBindingSha256.ToLowerInvariant())
    }
    foreach ($relative in $paths) {
        $file = Join-Path $root $relative
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing launcher input: $relative" }
        $extension = [IO.Path]::GetExtension($file).ToLowerInvariant()
        [byte[]]$bytes = [IO.File]::ReadAllBytes($file)
        if ($extension -in @('.cs', '.csproj', '.xaml', '.json', '.config', '.props', '.targets', '.ps1')) {
            $bytes = [Text.Encoding]::UTF8.GetBytes([IO.File]::ReadAllText($file).Replace("`r`n", "`n"))
        }
        $hash = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '').ToLowerInvariant()
        $entries += "$relative`:$hash"
    }
    [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($entries -join "`n")))).Replace('-', '').ToLowerInvariant()
} finally { $sha.Dispose() }
