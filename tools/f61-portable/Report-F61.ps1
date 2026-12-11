[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$RunDirectory)
$ErrorActionPreference = 'Stop'
$e = Get-Content -LiteralPath (Join-Path $RunDirectory 'evidence.json') -Raw | ConvertFrom-Json
$clients = @(Get-ChildItem -LiteralPath $RunDirectory -Filter 'client-*.json' | ForEach-Object {Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json})
function Stats($values) {
    $v = @($values | ForEach-Object {[double]$_} | Sort-Object)
    if (!$v.Count) {return $null}
    return [ordered]@{Count=$v.Count;P50=$v[[Math]::Max(0,[Math]::Ceiling($v.Count*.50)-1)];P95=$v[[Math]::Max(0,[Math]::Ceiling($v.Count*.95)-1)];Max=$v[-1]}
}
$pulses = @($clients | ForEach-Object {$_.DispatcherPulses} | Where-Object {$_.Phase -notmatch 'load|startup'})
$records = @($clients | ForEach-Object {$_.Records})
$ui = Stats @($pulses | ForEach-Object {$_.GapMs})
$loadUi = Stats @($clients | ForEach-Object {$_.DispatcherPulses} | Where-Object {$_.Phase -match 'load|startup'} | ForEach-Object {$_.GapMs})
$loads = Stats @($records | Where-Object {$_.Phase -like '*/load'} | ForEach-Object {$_.Ms})
$input = Stats @($records | Where-Object {$_.Phase -like '*/queue_admission_ui'} | ForEach-Object {$_.Ms})
$queue = Stats @($records | Where-Object {$_.Phase -like '*/queue_to_receipt_and_idle'} | ForEach-Object {$_.Ms})
$readback = Stats @($records | Where-Object {$_.Phase -like '*/verified_readback'} | ForEach-Object {$_.Ms})
$ping = Stats $e.RoundTripMs
$correct = $e.Status -eq 'PASS' -and $e.Cleaned -and $clients.Count -eq 2 -and @($clients | Where-Object Status -ne 'PASS').Count -eq 0
$speed = if (!$ui -or !$queue) {'NOT_MEASURED'} elseif (!$correct) {'NOT_ACCEPTED'} elseif ($ui.Max -gt 250 -or ($loadUi -and $loadUi.Max -gt 250) -or $input.Max -gt 100 -or $queue.Max -gt 1000) {'NEEDS_ATTENTION'} else {'WITHIN_DIAGNOSTIC_LIMITS'}
$result = [ordered]@{DataStatus=if($correct){'PASS'}elseif($e.Status -eq 'PASS'){'UNCONFIRMED'}else{$e.Status};LatencyStatus=$speed;Topology=$e.Topology;ClientMachine=$e.ClientMachine;DetailedTrace=$e.DetailedTrace;ConnectionMs=$e.ConnectionMs;SqlSelect1Ms=$ping;InputAdmissionMs=$input;QueueOfTwoEditsMs=$queue;VerificationReadbackMs=$readback;DispatcherGapMs=$ui;UiGapsOver250ms=@($pulses|Where-Object GapMs -gt 250).Count;Cleaned=$e.Cleaned;DatabaseCreated=$e.Created;Failure=$e.Failure;Caveat='Small synthetic smoke; diagnostic limits are not an SLA. Queue contains two edits plus confirmation/reconciliation. Provider tracing has overhead. No physical input or COMMIT break.'}
$result.Profile = $e.Profile
$result.ExpectedServer = $e.ExpectedServer
$result.PhysicalServer = $e.PhysicalServer
$result.SqlVersion = $e.Version
$result.RowsPerDocument = $e.RowsPerDocument
$result.Tabs = $e.Tabs
$result.DocumentLoadMs = $loads
$result.StartupAndLoadDispatcherGapMs = $loadUi
# Per-tab breakdown and worst observations retain the real phase and role.
# Do not infer the cause of the delay from a single elapsed time.
$result.ByTab = [ordered]@{}
foreach ($tab in @('Materials','Summary')) {
    $tr = @($records | Where-Object {$_.Phase -like "$tab/*"})
    $tp = @($clients | ForEach-Object {$_.DispatcherPulses} | Where-Object {$_.Phase -like "$tab/*"})
    if ($tr.Count -or $tp.Count) {
        $result.ByTab[$tab] = [ordered]@{
            QueueOfTwoEditsMs = Stats @($tr | Where-Object {$_.Phase -like '*/queue_to_receipt_and_idle'} | ForEach-Object {$_.Ms})
            InputAdmissionMs = Stats @($tr | Where-Object {$_.Phase -like '*/queue_admission_ui'} | ForEach-Object {$_.Ms})
            DocumentLoadMs = Stats @($tr | Where-Object {$_.Phase -like '*/load'} | ForEach-Object {$_.Ms})
            DispatcherGapMs = Stats @($tp | Where-Object {$_.Phase -notmatch 'load|startup'} | ForEach-Object {$_.GapMs})
            OpeningGapMs = Stats @($tp | Where-Object {$_.Phase -match 'load|startup'} | ForEach-Object {$_.GapMs})
        }
    }
}
$worst = @(foreach ($c in $clients) {
    foreach ($r in @($c.Records | Where-Object {
        ($_.Phase -like '*/queue_to_receipt_and_idle' -and $_.Ms -gt 1000) -or
        ($_.Phase -like '*/queue_admission_ui' -and $_.Ms -gt 100)
    })) {
        [pscustomobject]@{Role=$c.Role;Phase=$r.Phase;Ms=[double]$r.Ms;LimitMs=if($r.Phase -like '*/queue_admission_ui'){100}else{1000};Kind='Operation'}
    }
    foreach ($p in @($c.DispatcherPulses | Where-Object {$_.GapMs -gt 250})) {
        [pscustomobject]@{Role=$c.Role;Phase=$p.Phase;Ms=[double]$p.GapMs;LimitMs=250;Kind='Dispatcher'}
    }
})
$result.CriticalObservations = @($worst | Sort-Object -Property @{Expression={$_.Ms / $_.LimitMs};Descending=$true} | Select-Object -First 20)
$result.CriticalObservationCount = $worst.Count
$result | ConvertTo-Json -Depth 7 | Set-Content -LiteralPath (Join-Path $RunDirectory 'summary.json') -Encoding utf8
$dbText = if(!$e.Created){'Тестовая БД не создавалась.'}elseif($e.Cleaned){'Тестовая БД создана и удалена.'}else{'Тестовая БД НЕ удалена; сохраните результат и не повторяйте тест.'}
$lines = @('Ф61 — результат ограниченной проверки', '', ('Место запуска: '+$e.Topology), ('Компьютер: '+$e.ClientMachine), ('Статус данных: '+$result.DataStatus), ('Статус задержек: '+$speed), $dbText)
if ($e.Failure) {$lines += 'Причина остановки (код): '+$e.Failure}
if ($e.Failure -match 'MISSING_VIEW_SERVER_STATE|SqlException:(300|297)') {
    $lines += 'Подключение есть, но этой учётной записи SQL не разрешено наблюдать ресурсы сервера (VIEW SERVER STATE).'
    $lines += 'Полный тест не запускался. Простые SELECT 1 измеряют только задержку соединения, без тестирования нагрузки и интерфейса.'
}
if ($e.Failure -eq 'MISSING_CREATE_ANY_DATABASE') {$lines += 'Нет права создать отдельную тестовую БД. Полный тест не запускался.'}
if ($e.Failure -like '*51039*') {$lines += 'Уже выполняется другой диагностический прогон. Не запускайте тесты одновременно.'}
if ($ping) {$lines += ('SQL SELECT 1: медиана {0:N1} мс, максимум {1:N1} мс' -f $ping.P50,$ping.Max)}
if ($input) {$lines += ('Приём ввода интерфейсом: максимум {0:N1} мс' -f $input.Max)}
if ($queue) {$lines += ('Два ввода → подтверждение и сверка: медиана {0:N1} мс, максимум {1:N1} мс' -f $queue.P50,$queue.Max)}
if ($ui) {$lines += ('Паузы UI при правках: максимум {0:N1} мс; пауз >250 мс: {1}' -f $ui.Max,$result.UiGapsOver250ms)}
if ($loadUi) {$lines += ('Паузы UI при старте/открытии: максимум {0:N1} мс' -f $loadUi.Max)}
$lines += @('', 'Правильные данные не означают отсутствие торможений.', 'Ориентиры: приём ввода <=100 мс, пауза UI <=250 мс, очередь двух вводов <=1000 мс.', 'Это короткая синтетическая проверка, не гарантия скорости и не полная приёмка.', 'SERVER_LOCAL_TCP_* — запуск на сервере; CLIENT_PC_TCP_* — запуск по сети с другого компьютера.', 'Для сравнения используйте один и тот же архив сначала на сервере, затем на рабочем компьютере. Одновременно не запускайте.', 'Если тестовая БД создана, но не удалена: не повторяйте запуск, сохраните результаты для разбора.')
$lines | Set-Content -LiteralPath (Join-Path $RunDirectory 'Результат.txt') -Encoding utf8
$lines | ForEach-Object {Write-Host $_}
