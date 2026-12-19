param([string]$ConfigPath=(Join-Path $env:LOCALAPPDATA 'GmcSmetaS01Setup\updater.json'))
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'S01UpdatePaths.ps1')
$lock=$null
$work=$null
$root=$null
function Invoke-S01BuildTool([string]$Executable,[string[]]$Arguments,[string]$LogPath) {
    $savedPreference=$ErrorActionPreference
    try {
        # Windows PowerShell wraps native stderr records as ErrorRecord, including
        # git progress. The native exit code, not that wrapping, decides success.
        $ErrorActionPreference='Continue'
        & $Executable @Arguments *> $LogPath
        $nativeExit=$LASTEXITCODE
    } finally {$ErrorActionPreference=$savedPreference}
    if($nativeExit -ne 0) {
        Get-Content -LiteralPath $LogPath -Tail 16 | ForEach-Object {Write-Host $_}
        throw "Команда завершилась с ошибкой $nativeExit. Журнал: $LogPath"
    }
}
try {
    $config=Read-S01Json $ConfigPath
    if($env:COMPUTERNAME -cne $config.Machine){throw 'Настройки относятся к другому компьютеру.'}
    $root=[IO.Path]::GetFullPath($config.InstallRoot).TrimEnd('\')
    $expectedRoot=Join-Path $env:ProgramData 'GmcSmetaS01Home'
    if(-not[string]::Equals($root,$expectedRoot,[StringComparison]::OrdinalIgnoreCase) -or
        -not(Test-Path -LiteralPath (Join-Path $root 'runtime-launch.json'))) {
        throw 'Не найдена подготовленная домашняя установка S01.'
    }
    Assert-S01NotRedirected $root
    $lock=[IO.File]::Open((Join-Path $root 'update.lock'),'OpenOrCreate','ReadWrite','None')
    Remove-S01OldBuildWork -InstallRoot $root
    $repo=[IO.Path]::GetFullPath($config.SourceRepository)
    $git=(Get-Command git.exe -ErrorAction Stop).Source
    $dotnet=(Get-Command dotnet.exe -ErrorAction Stop).Source
    $origin=(& $git -C $repo remote get-url origin | Out-String).Trim()
    if($LASTEXITCODE -ne 0 -or $origin -notin @('https://github.com/xBonkx/CsharpGMC.git','https://github.com/xBonkx/CsharpGMC')) {
        throw 'SourceRepository должен указывать на локальный xBonkx/CsharpGMC.'
    }
    $run=[DateTime]::UtcNow.ToString('yyyyMMdd_HHmmss')+'_'+[Guid]::NewGuid().ToString('N').Substring(0,8)
    $work=Join-Path $root ('builds\'+$run)
    $versions=Join-Path $root 'versions'
    New-Item -ItemType Directory -Path $work,$versions -Force | Out-Null
    Assert-S01NotRedirected $versions
    Write-Host 'Получаю свежий main. Незакоммиченные правки других агентов не затрагиваются.'
    Invoke-S01BuildTool $git @('-C',$repo,'fetch','--no-tags','origin','main') (Join-Path $work 'fetch.log')
    $commit=(& $git -C $repo rev-parse 'FETCH_HEAD^{commit}' | Out-String).Trim()
    if($LASTEXITCODE -ne 0 -or $commit -cnotmatch '^[0-9a-f]{40}$'){throw 'Не удалось определить точный коммит main.'}
    $archive=Join-Path $work 'source.zip'
    Invoke-S01BuildTool $git @('-C',$repo,'archive','--format=zip',('--output='+$archive),$commit) (Join-Path $work 'archive.log')
    $source=Join-Path $work 'source'
    Expand-Archive -LiteralPath $archive -DestinationPath $source
    $version=([IO.File]::ReadAllText((Join-Path $source 'RELEASE_VERSION'))).Trim().TrimStart('v')
    if($version -notmatch '^\d+\.\d+\.\d+$'){throw 'Недопустимый RELEASE_VERSION.'}
    $publish=Join-Path $work 'publish'
    Write-Host ("Собираю обычную ГМЦ-Смету v{0}, коммит {1}." -f $version,$commit.Substring(0,12))
    Invoke-S01BuildTool $dotnet @('publish',(Join-Path $source 'src\GmcSmeta.App\GmcSmeta.App.csproj'),
        '-c','Release','-r','win-x64','--self-contained','false','-p:S01StrictTest=false',
        ('-p:Version='+$version),('-p:InformationalVersion='+$version+'+'+$commit),('-p:SourceRevisionId='+$commit),
        '-p:UseSharedCompilation=false','-nodeReuse:false',
        '-o',$publish,'--verbosity','quiet') (Join-Path $work 'build.log')
    Copy-Item -LiteralPath (Join-Path $publish 'GMC-Smeta-Next.exe') -Destination (Join-Path $publish 'GmcSmeta.App.exe')
    New-S01BuildManifest -Directory $publish -Commit $commit -Version $version | Out-Null
    $directory=Join-Path $versions ('v'+$version+'-'+$commit.Substring(0,12)+'-'+$run)
    [IO.Directory]::Move($publish,$directory)
    # Validate the complete candidate before changing any pointer or launcher.
    Get-S01Build -InstallRoot $root -Directory $directory | Out-Null
    $current=Publish-S01Current -InstallRoot $root -Directory $directory
    Write-Host ''
    Write-Host 'ГОТОВО. Ярлык «ГМЦ-Смета S01» теперь откроет новую сборку.' -ForegroundColor Green
    Write-Host 'Закройте старое окно программы и снова откройте ярлык S01.'
    Write-Host 'База, учётная запись и подключение не изменялись. Тесты записи не запускались.'
    Write-Host 'Старые закрытые версии удалены. Открытые будут удалены после закрытия при следующем запуске или обновлении.'
    Write-Host ('Коммит: '+$current.Commit)
    Write-Host ('Журнал сборки: '+(Join-Path $root 'last-build.log'))
    exit 0
} catch {
    Write-Host ('ОБНОВЛЕНИЕ НЕ ВЫПОЛНЕНО: '+$_.Exception.Message) -ForegroundColor Red
    Write-Host 'Открытая программа и прежние файлы сборки не перезаписывались.'
    exit 1
} finally {
    if($work -and $root -and [IO.Directory]::Exists($work)) {
        if([IO.File]::Exists((Join-Path $work 'build.log'))) {
            try {[IO.File]::Copy((Join-Path $work 'build.log'),(Join-Path $root 'last-build.log'),$true)}
            catch {Write-Warning 'Could not retain the last build log.'}
        }
        try {Remove-S01OwnedDirectory -InstallRoot $root -Directory $work}
        catch {Write-Warning 'Some temporary build files are busy; cleanup will be retried on the next update.'}
    }
    if($lock){$lock.Dispose()}
}
