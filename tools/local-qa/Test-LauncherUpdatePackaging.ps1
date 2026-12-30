# Isolated build-input and five-asset compatibility checks. No network, UI, SQL or installation.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$hashTool = Join-Path $repoRoot 'tools/Get-LauncherSourceHash.ps1'
$checksumTool = Join-Path $repoRoot 'tools/Write-ReleaseChecksums.ps1'
$fixtureRoot = Join-Path ([IO.Path]::GetTempPath()) ('gmc-launcher-packaging-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $fixtureRoot | Out-Null
$count = 0
function Check([bool]$ok, [string]$message) {
    if (-not $ok) { throw $message }
    $script:count++
    Write-Output "PASS $message"
}
function Put([string]$relative, [string]$content) {
    $path = Join-Path $fixtureRoot $relative
    New-Item -ItemType Directory -Path (Split-Path $path -Parent) -Force | Out-Null
    [IO.File]::WriteAllText($path, $content)
}
function Fingerprint { & $hashTool -RepositoryRoot $fixtureRoot }
try {
    & git -C $fixtureRoot init --quiet
    if ($LASTEXITCODE -ne 0) { throw 'Fixture git init failed.' }
    Put '.gitignore' "bin/`nobj/`n"
    Put 'tools/launcher/GmcSmeta.Launcher/Program.cs' "class Launcher { }`n"
    Put 'src/GmcSmeta.Core/StartupTrace.cs' "class Trace { }`n"
    Put 'src/GmcSmeta.Core/StartupTrace.LiveInput.cs' "class LiveTrace { }`n"
    Put 'src/GmcSmeta.App/Assets/app.ico' 'synthetic icon bytes'
    & git -C $fixtureRoot add .
    if ($LASTEXITCODE -ne 0) { throw 'Fixture git add failed.' }
    $initial = Fingerprint
    Check ($initial -match '^[0-9a-f]{64}$' -and $initial -eq (Fingerprint)) 'deterministic fingerprint'
    $bound = & $hashTool -RepositoryRoot $fixtureRoot -OfficeBindingSha256 ('a' * 64)
    $other = & $hashTool -RepositoryRoot $fixtureRoot -OfficeBindingSha256 ('b' * 64)
    Check ($bound -ne $initial -and $bound -ne $other) 'changed approved binding changes launcher fingerprint'
    Put 'RELEASE_VERSION' 'v99.0.0'
    Check ($initial -eq (Fingerprint)) 'application version does not force launcher download'
    Put 'tools/launcher/GmcSmeta.Launcher/Program.cs' "class Launcher { }`r`n"
    Check ($initial -eq (Fingerprint)) 'checkout CRLF and LF are equivalent'
    Put 'tools/launcher/GmcSmeta.Launcher/bin/generated.dll' 'ignored'
    Check ($initial -eq (Fingerprint)) 'ignored build output does not change fingerprint'
    Put 'tools/launcher/GmcSmeta.Launcher/Program.cs' "class ChangedLauncher { }`n"
    Check ($initial -ne (Fingerprint)) 'changed launcher source changes fingerprint'
    Put 'tools/launcher/GmcSmeta.Launcher/Program.cs' "class Launcher { }`n"
    Put 'tools/launcher/GmcSmeta.Launcher/NewPolicy.cs' ''
    Check ($initial -ne (Fingerprint)) 'new empty source file is detected'
    Remove-Item -LiteralPath (Join-Path $fixtureRoot 'tools/launcher/GmcSmeta.Launcher/NewPolicy.cs')
    Put 'src/GmcSmeta.Core/StartupTrace.cs' 'changed linked trace'
    Check ($initial -ne (Fingerprint)) 'linked source is included'
    Put 'src/GmcSmeta.Core/StartupTrace.cs' "class Trace { }`n"
    Put 'src/GmcSmeta.Core/StartupTrace.LiveInput.cs' 'changed linked live trace'
    Check ($initial -ne (Fingerprint)) 'linked live trace is included'
    Put 'src/GmcSmeta.Core/StartupTrace.LiveInput.cs' "class LiveTrace { }`n"
    Put 'src/GmcSmeta.App/Assets/app.ico' 'changed synthetic icon'
    Check ($initial -ne (Fingerprint)) 'linked icon is included'
    $assets = Join-Path $fixtureRoot 'assets'
    New-Item -ItemType Directory -Path $assets | Out-Null
    foreach ($name in 'GMC-Smeta-Next-win-x64.zip', 'GMC-Smeta-Next-win-x64-fx.zip', 'GMC-Smeta-CSharp-Start.exe', 'GmcSmeta.Launcher.exe') {
        [IO.File]::WriteAllText((Join-Path $assets $name), 'synthetic ' + $name)
    }
    & $checksumTool -Directory $assets -LauncherSourceHash $initial
    Check (@(Get-ChildItem -LiteralPath $assets -File).Count -eq 5) 'exactly five release assets'
    $manifest = @(Get-Content -LiteralPath (Join-Path $assets 'SHA256SUMS.txt'))
    Check ($manifest[0] -eq "# launcher-source-sha256: $initial") 'source identity is in checksum comment'
    # Existing launchers ignore comment lines: only 64-character hexadecimal hashes are accepted.
    $legacy = @($manifest | Where-Object { $_ -match '^([0-9a-fA-F]{64})  (.+)$' })
    Check ($legacy.Count -eq 4) 'legacy checksum entries remain readable'
    foreach ($line in $legacy) {
        $parts = $line -split '  ', 2
        Check ($parts[0] -eq (Get-FileHash -LiteralPath (Join-Path $assets $parts[1]) -Algorithm SHA256).Hash.ToLowerInvariant()) ('verified ' + $parts[1])
    }
    [IO.File]::WriteAllText((Join-Path $assets 'unwanted.zip'), 'unexpected asset')
    $rejected = $false
    try { & $checksumTool -Directory $assets -LauncherSourceHash $initial } catch { $rejected = $true }
    Check $rejected 'unexpected release file is rejected'
    Remove-Item -LiteralPath (Join-Path $assets 'unwanted.zip')
    Remove-Item -LiteralPath (Join-Path $assets 'GMC-Smeta-Next-win-x64-fx.zip')
    $rejected = $false
    try { & $checksumTool -Directory $assets -LauncherSourceHash $initial } catch { $rejected = $true }
    Check $rejected 'missing compact update is rejected'
    foreach ($script in @($hashTool, $checksumTool, (Join-Path $repoRoot 'tools/publish-release.ps1'), (Join-Path $repoRoot 'tools/Build-ReleasePackage.ps1'), (Join-Path $repoRoot 'tools/install-desktop-launcher.ps1'))) {
        $tokens = $null; $errors = $null
        [void][Management.Automation.Language.Parser]::ParseFile($script, [ref]$tokens, [ref]$errors)
        Check ($errors.Count -eq 0) ('PowerShell syntax: ' + [IO.Path]::GetFileName($script))
    }
    Write-Output "RESULT $count PASS; no release or installation performed"
} finally {
    $absolute = [IO.Path]::GetFullPath($fixtureRoot)
    $allowed = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    if (-not $absolute.StartsWith($allowed, [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetFileName($absolute) -notlike 'gmc-launcher-packaging-*') { throw 'Unsafe fixture cleanup path.' }
    Remove-Item -LiteralPath $absolute -Recurse -Force
}
