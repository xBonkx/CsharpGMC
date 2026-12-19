param([switch]$RecordStartupEvidence)
$ErrorActionPreference='Stop'
$base=$PSScriptRoot
$pinPath=$null
$publication=$null
try {
    . (Join-Path $base 'S01UpdatePaths.ps1')
    $config=Read-S01Json (Join-Path $base 'runtime-launch.json')
    $identity=[System.Security.Principal.WindowsIdentity]::GetCurrent()
    $principal=New-Object System.Security.Principal.WindowsPrincipal($identity)
    if($identity.Name -cne $config.WindowsIdentity -or
        $principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Expected the real restricted Windows identity.'
    }
    if($config.Deployment -cnotmatch '^[0-9a-f]{32}$' -or $config.Epoch -cnotmatch '^[0-9a-f]{32}$') {
        throw 'Invalid runtime deployment or epoch.'
    }
    $publication=Enter-S01PublicationLock -InstallRoot $base
    $build=Get-S01Current -InstallRoot $base
    $runtimeProfile=Join-Path $env:SystemDrive ('Users\'+$identity.Name.Split('\')[-1])
    foreach($part in @('AppData\Local','AppData\Roaming','AppData\Local\Temp')) {
        New-Item -ItemType Directory -Path (Join-Path $runtimeProfile $part) -Force | Out-Null
    }
    $env:USERPROFILE=$runtimeProfile
    $env:LOCALAPPDATA=Join-Path $runtimeProfile 'AppData\Local'
    $env:APPDATA=Join-Path $runtimeProfile 'AppData\Roaming'
    $env:TEMP=Join-Path $runtimeProfile 'AppData\Local\Temp'; $env:TMP=$env:TEMP
    $env:GMC_SMETA_SQL_CONNECTION=$config.ConnectionString
    $env:GMC_S01_STRICT_META_REV=$null; $env:GMC_SMETA_DEMO=$null
    $env:GMC_SMETA_STARTUP_TRACE_DIR=$null
    if($RecordStartupEvidence) {
        $env:GMC_SMETA_STARTUP_TRACE_DIR=Join-Path $base 'state\startup'
        $env:GMC_SMETA_PERF_RUN_ID='s01-home-startup'; $env:GMC_SMETA_PERF_CACHE='cold'
    }
    $app=Start-Process -FilePath $build.Exe -WorkingDirectory $build.Directory -WindowStyle Normal -ArgumentList @('--s01-runtime',$config.Deployment,$config.Epoch) -PassThru
    $running=Join-Path $base 'state\running'
    New-Item -ItemType Directory -Path $running -Force | Out-Null
    $pinPath=Join-Path $running ($app.Id.ToString()+'.json')
    Write-S01AtomicJson $pinPath ([pscustomobject]@{Pid=$app.Id;Exe=$build.Exe})
    $publication.Dispose(); $publication=$null
    [pscustomobject]@{Pid=$app.Id;WindowsIdentity=$identity.Name;WindowsAdministrator=$false;Deployment=$config.Deployment;Epoch=$config.Epoch;Commit=$build.Commit;Version=$build.Version;Exe=$build.Exe} |
        ConvertTo-Json | Out-File -LiteralPath (Join-Path $base 'state\application-process.json') -Encoding utf8
    # The credential-owning wrapper keeps this Windows profile loaded until exit.
    $app.WaitForExit()
    [pscustomobject]@{Pid=$app.Id;ExitCode=$app.ExitCode} | ConvertTo-Json |
        Out-File -LiteralPath (Join-Path $base 'state\application-exit.json') -Encoding utf8
} catch {
    $_.Exception.GetType().FullName | Out-File -LiteralPath (Join-Path $base 'state\launch-error.txt') -Encoding utf8
    exit 1
} finally {
    if($publication){$publication.Dispose()}
    if($pinPath -and [IO.File]::Exists($pinPath) -and (-not $app -or $app.HasExited)) {
        Remove-Item -LiteralPath $pinPath -Force
    }
}
