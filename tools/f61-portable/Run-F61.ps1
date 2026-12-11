[CmdletBinding()]
param([ValidateSet('Check','Test','Summary')][string]$Mode = 'Check', [switch]$DetailedTrace,
    [Alias('Home')][switch]$HomeProfile, [string]$HomeServer, [ValidateSet(1433,14333)][int]$HomePort = 14333,
    [switch]$SqlLogin)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
Set-Location -LiteralPath $root
New-Item -ItemType Directory -Force -Path (Join-Path $root 'outputs') | Out-Null
$sessionLog = Join-Path $root ('outputs/session-' + [guid]::NewGuid().ToString('N').Substring(0,12) + '.log')
$mutex = New-Object Threading.Mutex($false, 'Local\GMC_F61_Diagnostic')
$locked = $false
try {
    $locked = $mutex.WaitOne(0)
    if (!$locked) { throw 'Another F61 diagnostic is already running.' }
    # Verify the exact portable files before executing the diagnostic. Results
    # are outside the manifest; user databases/configuration are never inputs.
    $manifest = Get-Content -LiteralPath (Join-Path $root 'files.json') -Raw | ConvertFrom-Json
    $prefix = [IO.Path]::GetFullPath($root).TrimEnd('\') + '\'
    foreach ($entry in $manifest) {
        $path = [IO.Path]::GetFullPath((Join-Path $root $entry.Path))
        if (!$path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -or
            !(Test-Path -LiteralPath $path -PathType Leaf) -or
            (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $entry.Sha256) {
            throw 'Portable file verification failed. Extract the original ZIP again.'
        }
    }
    if ($HomeServer -and !$HomeProfile) { throw 'Specify -Home for the home SQL profile.' }
    if ($HomeProfile) {
        if (!$HomeServer) { $HomeServer = Read-Host 'Имя домашнего компьютера с SQL (экземпляр GMCF61)' }
        $HomeServer = $HomeServer.Trim().ToUpperInvariant()
        if ($HomeServer -notmatch '^(?=.{1,15}$)(?=.*[A-Z])[A-Z0-9](?:[A-Z0-9-]*[A-Z0-9])?$' -or
            $HomeServer -in @('DIMA','SERV','LOCALHOST')) { throw 'Invalid home computer name.' }
        $flag = switch ($Mode) { 'Check' {'--f61-home-preflight'} 'Summary' {'--f61-home-summary'} default {'--f61-home'} }
        if ($HomePort -eq 1433) {$flag=$flag.Replace('--f61-home','--f61-home1433')}
        if ($SqlLogin -and !$env:GMC_F61_NET_PASSWORD) {
            $credential=Get-Credential -UserName 'gmc_f61_runner' -Message 'Пароль отдельного тестового SQL-логина F61'
            if (!$credential -or $credential.UserName -ne 'gmc_f61_runner') {throw 'Expected dedicated F61 SQL login'}
            $env:GMC_F61_NET_PASSWORD=$credential.GetNetworkCredential().Password
        }
        $nativeArgs = @($flag, $HomeServer)
    } else {
        $flag = switch ($Mode) { 'Check' {'--f61-network-preflight'} 'Summary' {'--f61-network-summary'} default {'--f61-network'} }
        $nativeArgs = @($flag)
    }
    $env:GMC_F61_NET_HOME_HOST = $null
    $env:GMC_F61_NET_DETAILED_TRACE = if ($DetailedTrace) { '1' } else { $null }
    $env:GMC_SMETA_SQL_CONNECTION = $null
    $env:GMC_PILOT_E2E_ADMIN = $null
    $env:GMC_SMETA_STARTUP_TRACE_DIR = $null
    $env:GMC_F61_NET_TAB = $null
    $before = @{}; Get-ChildItem (Join-Path $root 'outputs') -Directory -ErrorAction SilentlyContinue | ForEach-Object {$before[$_.FullName]=$true}
    Write-Host 'Ф61: проверка подключения и ресурсов. Рабочая БД не используется.'
    $nativePreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        & (Join-Path $root 'app/GmcSmeta.Pilot.E2E.exe') @nativeArgs 2>&1 | Tee-Object -FilePath $sessionLog
        $code = $LASTEXITCODE
    } finally { $ErrorActionPreference = $nativePreference }
    $runs = @(Get-ChildItem (Join-Path $root 'outputs') -Directory | Where-Object {!$before.ContainsKey($_.FullName) -and $_.Name -like 'f61-network-*'})
    if ($runs.Count -ne 1) { throw 'Expected one diagnostic result folder.' }
    $run = $runs[0].FullName
    Copy-Item -LiteralPath (Join-Path $root 'f61-portable.json') -Destination (Join-Path $run 'package.json')
    & (Join-Path $root 'Report-F61.ps1') -RunDirectory $run
    Copy-Item -LiteralPath $sessionLog -Destination (Join-Path $run 'session.log')
    foreach ($role in @('a','b')) {
        $childLog = Join-Path $root ('outputs/' + $runs[0].Name + '-' + $role + '.log')
        if (Test-Path -LiteralPath $childLog) {Copy-Item -LiteralPath $childLog -Destination (Join-Path $run ('client-'+$role+'.log'))}
    }
    $archive = Join-Path $root ('F61-Results-' + $runs[0].Name.Substring('f61-network-'.Length) + '.zip')
    # ZipFile is available on .NET Framework 4.5; Compress-Archive is absent
    # from older Windows PowerShell installations such as the reported SERV.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($run,$archive,[IO.Compression.CompressionLevel]::Optimal,$true)
    Write-Host ('Результаты: ' + $run)
    Write-Host ('Архив для разбора: ' + $archive)
    exit $code
} catch {
    Write-Host ('Проверка остановлена: ' + $_.Exception.GetType().Name)
    ('Wrapper failure: '+$_.Exception.GetType().Name) | Add-Content -LiteralPath $sessionLog -Encoding utf8
    Write-Host 'Не меняйте настройки SQL. Сохраните журнал и сообщите результат.'
    exit 1
} finally {
    $env:GMC_F61_NET_PASSWORD=$null
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
