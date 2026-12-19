[CmdletBinding(DefaultParameterSetName='Launch')]
param(
    [Parameter(ParameterSetName='Launch')][switch]$RecordStartupEvidence,
    [Parameter(Mandatory=$true, ParameterSetName='Checklist')][switch]$AcceptanceChecklist)
$ErrorActionPreference='Stop'
$base=$PSScriptRoot
if ($PSCmdlet.ParameterSetName -eq 'Checklist') {
    # Offline only: use the same published pointer/integrity checks as the
    # home launcher. Never read credentials/config contents or start the EXE.
    . (Join-Path $base 'S01UpdatePaths.ps1')
    $build=$null
    $installStatus='Домашняя установка S-01 не найдена.'
    if ($env:ProgramData) {
        $root=Join-Path $env:ProgramData 'GmcSmetaS01Home'
        if ([IO.File]::Exists((Join-Path $root 'runtime-launch.json'))) {
            try {
                $build=Get-S01Current -InstallRoot $root
                $installStatus='Проверена целостность опубликованных файлов. Запуск и подключение к БД не проверены.'
            } catch {
                $installStatus='Текущая сборка не подтверждена: указатель отсутствует или файлы не совпадают. Не запускайте EXE вручную.'
            }
        }
    }

    $report=Join-Path ([IO.Path]::GetTempPath()) ('GmcSmetaS01-Acceptance-'+[Guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($report)
    $cases=@(
        @('KP-OPEN','КП','Откройте сохранённое тестовое КП с обычной строкой.','Открылось выбранное КП; видны строки, количества и цены.'),
        @('KP-QTY','КП','Измените количество одной обычной строки. Дождитесь сохранения, закройте и снова откройте КП.','Новое количество сохраняется после повторного открытия; цена не изменилась.'),
        @('KP-PRICE','КП','Измените клиентскую цену той же строки. Дождитесь сохранения и повторно откройте КП.','Новая цена сохраняется; количество из KP-QTY осталось прежним.'),
        @('MATERIALS','Материалы','В том же КП откройте Материалы и найдите изменённую позицию.','Таблица не пустая; у этой позиции видны новое количество и клиентская цена.'),
        @('SUMMARY','Сводная','В том же КП откройте Сводную без фильтра и проверьте изменённую позицию.','Количество и клиентская цена совпадают с КП; запишите сопоставимые клиентские суммы.'),
        @('TOTALS','Итоги','В том же КП сравните сопоставимые клиентские суммы Сводной и Итогов. Используйте одинаковые правила НДС и скидки.','Материалы, СМР и общий итог сравниваются по одинаковым показателям; разница для каждой сравнимой суммы 0,00 ₽.'),
        @('KP-XLSX','КП / Excel','Выгрузите это КП в XLSX и откройте полученный файл.','Выбранное КП, изменённая строка и сопоставимый клиентский итог совпадают с экраном.'),
        @('KS2','КС-2','Откройте заранее согласованный тестовый черновик КС-2 в обычном договоре. Проверьте ввод количества и повторное открытие; не подписывайте.','Черновик открывается, сохранённое количество и пересчитанная сумма сверяются после повторного открытия.'),
        @('KS3','КС-3','Откройте КС-3 того же договора. Проверьте период, состав актов и их суммы.','Выбраны нужный период и акты; суммы соответствуют этим актам и правилам формы.'),
        @('KS2-XLSX','КС-2 / Excel','Выгрузите проверенный КС-2 в отдельный XLSX и откройте его.','Строки, количество и итог совпадают с выбранным КС-2.'),
        @('KS3-XLSX','КС-3 / Excel','Выгрузите проверенный КС-3 в отдельный XLSX и откройте его.','Период, состав и итог совпадают с выбранным КС-3; сводный отчёт не заменяет этот экспорт.')
    )
    $rows=foreach ($case in $cases) {
        [pscustomobject]@{ID=$case[0]; Area=$case[1]; Action=$case[2]; Expected=$case[3]; Result='NOT RUN'; Actual=''; Evidence=''}
    }
    $rows | Export-Csv -LiteralPath (Join-Path $report 'acceptance.csv') -NoTypeInformation -UseCulture -Encoding UTF8
    $summary=@(
        '# S-01: ручная приёмка пяти вкладок',
        '',
        ('Создано UTC: '+[DateTime]::UtcNow.ToString('o')),
        ('Итог формирования шаблона: PASS=0 / FAIL=0 / NOT RUN='+$rows.Count),
        '',
        $installStatus,
        'Это не прогон приложения. Не запускались WPF, Excel или SQL; данные не изменялись.',
        '',
        'Перед ручным прогоном убедитесь, что разрешена именно домашняя тестовая БД S-01 и выбран тестовый документ.',
        'Запускайте только ярлыком «ГМЦ-Смета S01» под подготовленной ограниченной учётной записью.',
        'Не запускайте обнаруженный EXE напрямую, не подключайтесь к рабочей БД и не проверяйте правки на подписанных актах.',
        'Для проверок записи пользуйтесь только заранее согласованными тестовыми КП и черновиком КС-2.',
        'Подготовку, подключение и сохранение этот скрипт не выполняет.',
        '',
        'В acceptance.csv отметьте PASS или FAIL только после наблюдения результата. Укажите факт и доказательство',
        '(например: ID тестового документа, суммы, снимок или локальный файл экспорта). Непроверенный шаг оставьте NOT RUN с причиной.',
        'Не прикладывайте пароли, строки подключения или данные рабочих документов.'
    )
    if ($null -ne $build) {
        $summary += @('', ('Опубликованный EXE: '+$build.Exe), ('Коммит: '+$build.Commit), ('Версия: '+$build.Version))
    }
    $summary | Set-Content -LiteralPath (Join-Path $report 'README.md') -Encoding UTF8
    Write-Output ('Шаблон приёмки: '+$report)
    return
}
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
