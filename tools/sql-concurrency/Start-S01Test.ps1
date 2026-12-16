[CmdletBinding()]
param([switch]$CheckOnly)
$ErrorActionPreference = 'Stop'
# This launcher only binds an existing retained synthetic fixture. No creation,
# migration, adapter enabling, update download or fallback to office settings.
$fixture = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'fixture.json') -Raw | ConvertFrom-Json
if ($fixture.Instance -cnotmatch '^GmcSqlConcur_[0-9a-f]{8}$' -or
    $fixture.Nonce -cnotmatch '^[0-9a-f]{32}$' -or
    $fixture.Epoch -cnotmatch '^[0-9a-f]{32}$' -or
    $fixture.Database -cne ('GmcSmetaPilot_SqlConcur_' + $fixture.Nonce.Substring(0,12))) {
    throw 'Invalid isolated S01 fixture identity'
}
$exe = Join-Path $PSScriptRoot 'app/GMC-Smeta-Next.exe'
$ownedRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'GMC-Smeta-Demo/CSharp/owned-s01/'
if (-not ([IO.Path]::GetFullPath($exe)).StartsWith([IO.Path]::GetFullPath($ownedRoot), [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Run this launcher only from its isolated owned-s01 installation'
}
& SqlLocalDB.exe start $fixture.Instance
if ($LASTEXITCODE -ne 0) { throw 'Cannot start retained S01 LocalDB' }
$start = New-Object Diagnostics.ProcessStartInfo
$start.FileName = $exe
$start.WorkingDirectory = Split-Path $exe -Parent
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
if ($CheckOnly) {
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
}
$selector = if ($CheckOnly) { '--s01-owned-startup-check' } else { '--s01-owned-startup' }
$start.Arguments = "$selector $($fixture.Nonce) $($fixture.Epoch)"
$start.EnvironmentVariables['GMC_SMETA_SQL_CONNECTION'] = "Data Source=(localdb)\$($fixture.Instance);Initial Catalog=$($fixture.Database);Integrated Security=True;Encrypt=False;Pooling=False"
$start.EnvironmentVariables['GMC_SMETA_NO_UPDATE'] = '1'
$start.EnvironmentVariables['GMC_SMETA_AUTO_RESTART'] = '0'
$process = [Diagnostics.Process]::Start($start)
try {
    if ($CheckOnly) {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        Write-Output $stdout.GetAwaiter().GetResult()
        $errorText = $stderr.GetAwaiter().GetResult()
        if ($process.ExitCode -ne 0) { throw "S01 startup probe failed: $($process.ExitCode); $errorText" }
        Write-Output 'PASS isolated S01 startup probe (no window)'
    }
} finally { $process.Dispose() }
