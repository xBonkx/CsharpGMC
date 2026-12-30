# Windows PowerShell 5.1 launcher preflight; run in a dedicated -NoProfile process.
# Reuses the existing isolated desktop helper with a fixed harmless command.
# Never opens a manifest as JSON, starts App.Checks, or makes SQL/network calls.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Repo,
    [Parameter(Mandatory=$true)][string]$Manifest,
    [Parameter(Mandatory=$true)][string]$ManifestSha,
    [Parameter(Mandatory=$true)][string]$LogDir,
    [string]$ExpectedExeSha
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2
$marker = 'FORGE_ISOLATED_DESKTOP_PREFLIGHT_PASS'
$reason = 'PRECHECK_FAILED'
$ownedLogDir = $null

function Need([bool]$ok, [string]$code) {
    if (!$ok) { throw [InvalidOperationException]::new($code) }
}

function SafePath([string]$raw, [bool]$missing = $false) {
    # The existing helper constructs a quoted cmd.exe command. Refuse all
    # shell metacharacters, expansion characters, UNC/device paths and ambiguity.
    Need ($raw -match '^[A-Za-z]:\\[A-Za-z0-9_ .\\-]+$') 'UNSAFE_PATH'
    $full = [IO.Path]::GetFullPath($raw).TrimEnd('\')
    Need ($raw.TrimEnd('\') -ieq $full) 'NONCANONICAL_PATH'
    Need ($full.Length -gt 3) 'DRIVE_ROOT_REFUSED'
    $part = $full
    $first = $true
    while ($part) {
        if (![IO.File]::Exists($part) -and ![IO.Directory]::Exists($part)) {
            Need ($first -and $missing -and !(Test-Path -LiteralPath $part)) 'PATH_MISSING'
        } else {
            $item = Get-Item -LiteralPath $part -Force
            Need (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) 'REPARSE_PATH_REFUSED'
            if ($first -and $missing) { throw [InvalidOperationException]::new('LOG_DIR_ALREADY_EXISTS') }
        }
        $first = $false
        $parent = [IO.Path]::GetDirectoryName($part)
        if (!$parent -or $parent -eq $part) { break }
        $part = $parent
    }
    return $full
}

function Digest([string]$path) {
    $stream = [IO.File]::OpenRead($path)
    $hash = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($hash.ComputeHash($stream)).Replace('-','').ToLowerInvariant() }
    finally { $hash.Dispose(); $stream.Dispose() }
}

function WriteProof([string]$dir,[string]$json) {
    $stream = [IO.File]::Open((Join-Path $dir 'preflight-result.json'),[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try {
        $bytes = [Text.UTF8Encoding]::new($false).GetBytes($json)
        $stream.Write($bytes,0,$bytes.Length)
        $stream.Flush()
    } finally { $stream.Dispose() }
}

function IsInside([string]$child,[string]$parent) {
    return $child.StartsWith($parent.TrimEnd('\') + '\',[StringComparison]::OrdinalIgnoreCase)
}

try {
    $reason = 'UNSAFE_OR_MISSING_INPUT'
    Need ($PSVersionTable.PSEdition -eq 'Desktop' -and $PSVersionTable.PSVersion.Major -eq 5 -and $PSVersionTable.PSVersion.Minor -eq 1) 'WINPS_51_REQUIRED'
    $shellPath = [Diagnostics.Process]::GetCurrentProcess().MainModule.FileName
    $expectedShell = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::System)) 'WindowsPowerShell\v1.0\powershell.exe'
    Need ($shellPath -ieq $expectedShell) 'FIXED_WINPS_REQUIRED'
    $root = SafePath $Repo
    $installedRoot = (Split-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) -Parent)
    Need ([IO.Path]::GetFullPath($installedRoot) -ieq $root) 'EXACT_REPO_REQUIRED'
    $manifestPath = SafePath $Manifest
    Need ([IO.Path]::GetFileName($manifestPath) -ieq 'forge-lab-manifest.json') 'METADATA_MANIFEST_REQUIRED'
    Need ([IO.File]::Exists($manifestPath)) 'MANIFEST_MISSING'
    Need ((Get-Item -LiteralPath $manifestPath).Length -le 1048576) 'MANIFEST_TOO_LARGE'
    $fixture = [IO.Path]::GetDirectoryName($manifestPath)
    Need (!(IsInside $fixture $root) -and !(IsInside $root $fixture) -and $fixture -ine $root) 'FIXTURE_MUST_BE_EXTERNAL'
    $reason = 'MANIFEST_HASH_MISMATCH'
    Need ($ManifestSha -match '^[0-9a-fA-F]{64}$' -and (Digest $manifestPath) -ieq $ManifestSha) 'MANIFEST_HASH_MISMATCH'
    $reason = 'LOG_DIR_REFUSED'
    $logs = SafePath $LogDir $true
    Need ([IO.Path]::GetDirectoryName($logs) -ieq $fixture) 'LOG_DIR_MUST_BE_FIXTURE_CHILD'
    Need ([IO.Path]::GetFileName($logs) -match '^forge-launcher-preflight-[A-Za-z0-9_-]+$') 'LOG_DIR_NAME_REFUSED'
    $output = SafePath (Join-Path $root 'outputs')
    Need ([IO.Directory]::Exists($output)) 'EXISTING_OUTPUT_DIR_REQUIRED'
    Need ([IO.Path]::GetPathRoot($logs) -ieq [IO.Path]::GetPathRoot($output)) 'SAME_VOLUME_REQUIRED'
    $echoFile = Join-Path $logs 'echo.log'
    # Existing helper requires a log name relative to repo/outputs. Resolve
    # its exact intended destination before invoking; no copy or wildcard.
    $from = [Uri]($output.TrimEnd('\') + '\')
    $to = [Uri]$echoFile
    $relative = [Uri]::UnescapeDataString($from.MakeRelativeUri($to).ToString()).Replace('/','\')
    Need ([IO.Path]::GetFullPath((Join-Path $output $relative)) -ieq $echoFile) 'LOG_ROUTE_MISMATCH'
    $helper = SafePath (Join-Path $root 'tools\local-qa\Invoke-IsolatedWpf.ps1')
    $clear = SafePath (Join-Path $root 'tools\local-qa\Clear-ReleaseAcceptanceEnvironment.ps1')
    $cmd = SafePath (Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::System)) 'cmd.exe')
    Need ([IO.File]::Exists($helper) -and [IO.File]::Exists($clear) -and [IO.File]::Exists($cmd)) 'FIXED_HELPER_MISSING'
    $helperSha = Digest $helper
    $clearSha = Digest $clear
    $selfSha = Digest $PSCommandPath
    $exeSha = $null
    if ($ExpectedExeSha) {
        $reason = 'CHECKS_EXE_HASH_MISMATCH'
        $checkExe = SafePath (Join-Path $root 'tests\GmcSmeta.App.Checks\bin\Release\net10.0-windows\GmcSmeta.App.Checks.exe')
        Need ($ExpectedExeSha -match '^[0-9a-fA-F]{64}$' -and [IO.File]::Exists($checkExe)) 'CHECKS_EXE_NOT_PROVEN'
        $exeSha = Digest $checkExe
        Need ($exeSha -ieq $ExpectedExeSha) 'CHECKS_EXE_HASH_MISMATCH'
    }
    $reason = 'PROCESS_ISOLATION_FAILED'
    # Intentionally process-local in this dedicated PowerShell process.
    . $clear
    Need (@([Environment]::GetEnvironmentVariables('Process').Keys | Where-Object { [string]$_ -like 'GMC_*' }).Count -eq 0) 'GMC_ENV_NOT_CLEARED'
    [Environment]::SetEnvironmentVariable('ComSpec',$cmd,'Process')
    Need (!(Test-Path -LiteralPath $logs)) 'LOG_DIR_ALREADY_EXISTS'
    [void][IO.Directory]::CreateDirectory($logs)
    $ownedLogDir = $logs
    $reason = 'ISOLATED_ECHO_FAILED'
    # No arbitrary args/child environment. Existing helper creates the isolated
    # desktop and wraps exactly this cmd.exe echo with its bounded timeout.
    $lines = @(& $helper -Mode ('/d /c echo ' + $marker) -Log $relative -ExecutablePath $cmd -ChildEnvironment @{} -TimeoutSeconds 20)
    $code = $LASTEXITCODE
    Need ($code -eq 0 -and $lines.Count -eq 1 -and ($lines[0] -ceq $marker -or $lines[0] -ceq ($marker + ' '))) 'ECHO_MISMATCH'
    Need ([IO.File]::Exists($echoFile) -and (Get-Item -LiteralPath $echoFile).Length -le 256) 'ECHO_FILE_MISSING'
    $echoText = [IO.File]::ReadAllText($echoFile)
    Need ($echoText -ceq ($marker + "`r`n") -or $echoText -ceq ($marker + " `r`n")) 'ECHO_FILE_MISMATCH'
    Need ((Digest $manifestPath) -ieq $ManifestSha) 'MANIFEST_CHANGED'
    Need ((Digest $helper) -ceq $helperSha -and (Digest $clear) -ceq $clearSha -and (Digest $PSCommandPath) -ceq $selfSha) 'LAUNCHER_CHANGED'
    if ($ExpectedExeSha) { Need ((Digest $checkExe) -ceq $exeSha) 'CHECKS_EXE_CHANGED' }
    $proof = [ordered]@{
        status='PREFLIGHT_PASS'; repo=$root; shellPath=$shellPath; shellVersion=$PSVersionTable.PSVersion.ToString();
        manifestSha256=$ManifestSha.ToLowerInvariant(); echoSha256=(Digest $echoFile); launcherSha256=$helperSha;
        clearEnvironmentSha256=$clearSha; preflightSha256=$selfSha; exeSha256=$exeSha;
        isolatedDesktopEcho=$true; processGmcEnvironmentCleared=$true; appCheckStarted=$false;
        sqlAccessed=$false; acceptanceEstablished=$false; executionAllowed=$false
    } | ConvertTo-Json -Compress
    $reason = 'PROOF_WRITE_FAILED'
    WriteProof $logs $proof
    $proof
    exit 0
} catch {
    # Never echo manifest content, environment values or arbitrary exceptions.
    $proof = [ordered]@{
        status='BLOCKED'; reason=$reason; appCheckStarted=$false; sqlAccessed=$false;
        acceptanceEstablished=$false; executionAllowed=$false
    } | ConvertTo-Json -Compress
    if ($ownedLogDir) { try { WriteProof $ownedLogDir $proof } catch {} }
    $proof
    exit 2
}
