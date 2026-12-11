[CmdletBinding()]
param([string]$HomeServer, [ValidateRange(1,5)][int]$Repeats = 3,
    [ValidateSet('Test','Summary')][string]$Mode = 'Test', [switch]$DetailedTrace,
    [ValidateSet(1433,14333)][int]$HomePort = 14333, [switch]$SqlLogin)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
. (Join-Path $root 'F61-SeriesDecision.ps1')
if (!$HomeServer) {$HomeServer = Read-Host 'Имя домашнего компьютера с SQL (GMCF61)'}
$HomeServer = $HomeServer.Trim().ToUpperInvariant()
if ($HomeServer -notmatch '^(?=.{1,15}$)(?=.*[A-Z])[A-Z0-9](?:[A-Z0-9-]*[A-Z0-9])?$' -or $HomeServer -in @('DIMA','SERV','LOCALHOST')) {
    throw 'Invalid home computer name.'
}
$expectedServer = if($HomePort -eq 1433){$HomeServer}else{$HomeServer + '\GMCF61'}
$nonce = [guid]::NewGuid().ToString('N').Substring(0,12)
$directory = Join-Path $root ('outputs/f61-series-' + $nonce)
$archive = Join-Path $root ('F61-Series-' + $nonce + '.zip')
$mutex = New-Object Threading.Mutex($false,'Local\GMC_F61_HomeSeries')
$locked = $false
$entries = @()
$state = 'STOPPED'
$failure = 'NOT_STARTED'
$meta = $null
$manifestHash = $null
$started = [DateTime]::UtcNow.ToString('O')
try {
    if ($SqlLogin -and !$env:GMC_F61_NET_PASSWORD) {
        $credential=Get-Credential -UserName 'gmc_f61_runner' -Message 'Пароль отдельного тестового SQL-логина F61'
        if (!$credential -or $credential.UserName -ne 'gmc_f61_runner') {throw 'Expected dedicated F61 SQL login'}
        $env:GMC_F61_NET_PASSWORD=$credential.GetNetworkCredential().Password
    }
    $locked = $mutex.WaitOne(0)
    if (!$locked) {throw 'Another home series is running.'}
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
    $meta = Get-Content -LiteralPath (Join-Path $root 'f61-portable.json') -Raw | ConvertFrom-Json
    $manifestHash = (Get-FileHash -LiteralPath (Join-Path $root 'files.json') -Algorithm SHA256).Hash
    # Evidence is comparable only within one package and trace profile.
    $plan = @('Check') + @(1..$Repeats | ForEach-Object {$Mode})
    $i = 0
    foreach ($step in $plan) {
        $i++
        $failure = 'STEP_INCOMPLETE'
        $stepDir = Join-Path $directory ('{0:00}-{1}' -f $i,$step)
        New-Item -ItemType Directory -Path $stepDir | Out-Null
        $before = @{}
        Get-ChildItem -LiteralPath $root -Filter 'F61-Results-*.zip' -File | ForEach-Object {$before[$_.FullName]=$true}
        $argsList = @('-NoProfile','-ExecutionPolicy','Bypass','-File',(Join-Path $root 'Run-F61.ps1'),'-Home','-HomeServer',$HomeServer,'-Mode',$step,'-HomePort',"$HomePort")
        if ($DetailedTrace) {$argsList += '-DetailedTrace'}
        Write-Host ('Ф61: этап {0}/{1}: {2}' -f $i,$plan.Count,$step)
        $savedPreference = $ErrorActionPreference
        try {
            $ErrorActionPreference = 'Continue'
            & powershell.exe @argsList 2>&1 | Tee-Object -FilePath (Join-Path $stepDir 'wrapper.log') | Out-Host
            $code = $LASTEXITCODE
        } finally {$ErrorActionPreference = $savedPreference}
        $zips = @(Get-ChildItem -LiteralPath $root -Filter 'F61-Results-*.zip' -File | Where-Object {!$before.ContainsKey($_.FullName)})
        $e = $null; $s = $null; $rawName = $null; $decision = 'ARCHIVE_MISSING_OR_AMBIGUOUS'
        if ($zips.Count -eq 1) {
            $zip = $zips[0]
            $rawName = $zip.Name
            Copy-Item -LiteralPath $zip.FullName -Destination $stepDir
            $id = $zip.BaseName.Substring('F61-Results-'.Length)
            if ($id -match '^[0-9a-f]{12}$') {
                $runDir = Join-Path $root ('outputs/f61-network-' + $id)
                foreach ($name in @('evidence.json','summary.json','package.json')) {
                    $file = Join-Path $runDir $name
                    if (Test-Path -LiteralPath $file -PathType Leaf) {Copy-Item -LiteralPath $file -Destination $stepDir}
                }
                $ep = Join-Path $stepDir 'evidence.json'; $sp = Join-Path $stepDir 'summary.json'
                if (Test-Path -LiteralPath $ep) {$e = Get-Content -LiteralPath $ep -Raw | ConvertFrom-Json}
                if (Test-Path -LiteralPath $sp) {$s = Get-Content -LiteralPath $sp -Raw | ConvertFrom-Json}
                $decision = Get-F61SeriesDecision -Mode $step -ExitCode $code -Evidence $e -Summary $s -ExpectedServer $expectedServer -ExpectedClient $env:COMPUTERNAME -DetailedTrace ([bool]$DetailedTrace)
                $packageFile = Join-Path $stepDir 'package.json'
                if ($decision -eq 'CONTINUE') {
                    if (!(Test-Path -LiteralPath $packageFile)) {$decision = 'PACKAGE_MISSING'}
                    else {
                        $pm = Get-Content -LiteralPath $packageFile -Raw | ConvertFrom-Json
                        if ($pm.BaseSource -ne $meta.BaseSource -or
                            (Get-FileHash -LiteralPath (Join-Path $root 'files.json') -Algorithm SHA256).Hash -ne $manifestHash) {
                            $decision = 'PACKAGE_CHANGED'
                        }
                    }
                }
            }
        }
        $entries += [pscustomobject]@{
            Step=$i; Mode=$step; ExitCode=$code; Decision=$decision; RawArchive=$rawName
            DataStatus=$s.DataStatus; LatencyStatus=$s.LatencyStatus; Created=$e.Created; Cleaned=$e.Cleaned
            QueueMaxMs=$s.QueueOfTwoEditsMs.Max; OpeningGapMaxMs=$s.StartupAndLoadDispatcherGapMs.Max
            EditGapMaxMs=$s.DispatcherGapMs.Max; AdmissionMaxMs=$s.InputAdmissionMs.Max
            DocumentLoadMaxMs=$s.DocumentLoadMs.Max; SqlPingMaxMs=$s.SqlSelect1Ms.Max
            CriticalObservations=@($s.CriticalObservations); ByTab=$s.ByTab
        }
        if ($decision -ne 'CONTINUE') {$failure=$decision;break}
        if ($i -lt $plan.Count) {Start-Sleep -Seconds 3}
    }
    if ($entries.Count -eq $plan.Count -and @($entries | Where-Object Decision -ne 'CONTINUE').Count -eq 0) {
        $state = 'COMPLETE'; $failure = ''
    }
} catch {
    $failure = $_.Exception.GetType().Name
    Write-Host ('Серия остановлена: '+$failure)
} finally {
    $env:GMC_F61_NET_PASSWORD=$null
    try {
        if ($locked -and (Test-Path -LiteralPath $directory)) {
            $runs = @($entries | Where-Object {$_.Mode -ne 'Check' -and $_.Decision -eq 'CONTINUE'})
            $critical = @($runs | ForEach-Object {
                $step = $_.Step
                foreach ($observation in $_.CriticalObservations) {
                    if ($observation) {[pscustomobject]@{Step=$step;Role=$observation.Role;Phase=$observation.Phase;Ms=$observation.Ms;LimitMs=$observation.LimitMs;Kind=$observation.Kind}}
                }
            } | Sort-Object -Property @{Expression={$_.Ms/$_.LimitMs};Descending=$true} | Select-Object -First 20)
            $dataStatus = if($state -eq 'COMPLETE'){'PASS'}else{'INCOMPLETE'}
            $latencyStatus = if($state -ne 'COMPLETE'){'INCOMPLETE'}elseif(@($runs | Where-Object LatencyStatus -eq 'NEEDS_ATTENTION').Count){'NEEDS_ATTENTION'}else{'WITHIN_DIAGNOSTIC_LIMITS'}
            $result = [ordered]@{Status=$state;Failure=$failure;DataStatus=$dataStatus;LatencyStatus=$latencyStatus
                RequestedRuns=$Repeats;AcceptedRuns=$runs.Count;Mode=$Mode;HomeServer=$expectedServer;ClientMachine=$env:COMPUTERNAME
                StartedUtc=$started;FinishedUtc=[DateTime]::UtcNow.ToString('O');DetailedTrace=[bool]$DetailedTrace
                PackageSource=$meta.BaseSource;PackageManifestSha256=$manifestHash;Steps=$entries;CriticalObservations=$critical
                Caveat='Same-machine pair of WPF clients. Small sequential synthetic runs, not SLA or cross-machine simultaneous client acceptance.'}
            $result | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $directory 'series.json') -Encoding utf8
            $lines = @('Ф61 — домашняя серия',('Статус: '+$state),('Данные: '+$dataStatus),('Задержки: '+$latencyStatus),('Пройдено: '+$runs.Count+'/'+$Repeats),('Причина остановки: '+$failure),('ПК: '+$env:COMPUTERNAME),('SQL: '+$expectedServer),('SHA: '+$meta.BaseSource),'','Этап | очередь, мс | открытие UI, мс | правки UI, мс | приём ввода, мс')
            foreach ($r in $runs) {$lines += ('{0} | {1:N1} | {2:N1} | {3:N1} | {4:N1}' -f $r.Step,$r.QueueMaxMs,$r.OpeningGapMaxMs,$r.EditGapMaxMs,$r.AdmissionMaxMs)}
            $lines += @('','Критические наблюдения:')
            foreach ($c in $critical) {$lines += ('Этап {0}, клиент {1}, {2}: {3:N1} мс (цель {4})' -f $c.Step,$c.Role,$c.Phase,$c.Ms,$c.LimitMs)}
            $lines += 'Не повторяйте серию при неизвестной очистке тестовой БД. Причину задержки определять по сырым трассам, а не только по максимуму.'
            $lines | Set-Content -LiteralPath (Join-Path $directory 'Результат-серии.txt') -Encoding utf8
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            [IO.Compression.ZipFile]::CreateFromDirectory($directory,$archive,[IO.Compression.CompressionLevel]::Optimal,$true)
            Write-Host ('Общий архив для Codex: '+$archive)
        }
    } finally {if ($locked) {$mutex.ReleaseMutex()};$mutex.Dispose()}
}
if ($state -eq 'COMPLETE') {exit 0}
exit 1
