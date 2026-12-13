# Step14 — непрерывный ввод двух клиентов и возврат при сохранении

13.12.2026, Asia/Vladivostok. Текущий лабораторный кандидат **GlmStep14**, Source/GLM = Step4+6b+8+12+13c+14. Установленный клиент не заменяли, Git/релиза не было. Hosts не меняли, базы не удаляли. Постоянное правило стенда теперь в корневом AGENTS.md и LAB_CONSTRAINTS.json: основные live workflow проверять2 независимыми WPF-клиентами одновременно.

## Найденное ограничение

13c разрешал уйти из сметы с принятой очередью, но повторное открытие cached view задавало IsEnabled=false и ждало её опустошения. Baseline diagnostic на2 клиентах воспроизвёл это: каждый принял29 правок, при возврате до release SQL lock страница отключена,30-я недоступна. После release оба подтвердили29 значений и выполнили29 Undo с точным восстановлением snapshots. Его PASS означает завершённый diagnostic/data restore, **не успешную pending-return UX приёмку**.

Baseline: Results/RetainedTests/20261213T000814Z-Builds-Probe-GlmStep13c-app-TwoClientBurstMaterials. Там исходные method-only input timings; финальные используют dispatcher post→end, а сценарий финально фокусируется на возврате в свою editing tab. Не вычислять из этих данных «ускорение ввода до/после» или прямое отношение времени return.

## Изменение

Fast resume только для **собственной ещё активной** Materials/Summary очереди: та же cached view/host/connection и совпадающие metadata, pending ровно1, нет normal-cell queue, refresh/reload, conflict, failed/unknown/recovery, незавершённого редактора и bulk-write state; owning tab совпадает с видимым режимом, cost data/baseline доступны и cost revision==server revision. Существующий ordered writer/CAS/права/архив/ожидаемые значения/receipt/Undo не менялись.

Это возобновление своей optimistic presentation, а не утверждение, что произвольный cached snapshot свежий. Все остальные случаи идут через прежнюю revision validation. Acts/stages/search-focus navigation не использует fast path. При attach активной очереди layout preferences не перечитываются посреди ввода и не запускается конкурирующее чтение. Если drain успел закончиться до Loaded, выполняется обычный authoritative reload. Summary load теперь не сбрасывает own revision, пока её writer сам выполняет readback.

## Два рабочих режима

В каждом раунде2 отдельных WPF-процесса ноутбука, документы1/2, независимые desktops/profiles, один retained SQL fixture и строгий TLS .13:14333.

1. **Held SQL:**29 real Cell commits каждого клиента, уход и возврат до снятия общей SQL UPDLOCK/HOLDLOCK,30-й commit после возврата, затем release и подтверждение всех30 значений. По30 собственных Undo/клиент возвращают оба полных snapshots.
2. **Live drain:**15 commits, уход/возврат и16-й commit до release, затем14 следующих вводов одновременно с реальной обработкой SQL/квитанций. На каждого также30 записей и30 Undo. Зафиксировано11/7/10/12 вводов, сделанных уже после получения собственных SQL-квитанций. Это дополнение проверяет работу во время обработки подтверждений, а не только ожидание lock.

Ровно30 выбрано по текущему UndoManager.MaxSteps=30. Проверка не требует бесконечной истории и не утверждает возможность отменить все50 после ограничения30. Никакого CommitEdit(Row) в пробнике: используются реальные BeginEdit/CellEditEnding, idle row завершает production helper.

## Задержки текущего ввода

Замер dispatcher **post→end** включает ожидание предыдущей UI-публикации; отдельно сохранены execution/wait. Это программный WPF-ввод, не физический keyboard-to-screen кадр. Каждая строка таблицы содержит30 действий.

| Режим | Вкладка/клиент | Медиана, мс | p95, мс | Максимум, мс | Max UI-pulse input, мс |
|---|---|---:|---:|---:|---:|
| Held | Материалы A |15,4|34,2|55,5|84,3|
| Held | Материалы B |15,9|33,6|56,6|82,6|
| Held | Сводная A |15,1|37,9|46,1|137,6|
| Held | Сводная B |16,9|33,3|45,3|161,5|
| Live drain | Материалы A |11,2|19,9|44,7|64,7|
| Live drain | Материалы B |11,7|28,9|40,0|57,0|
| Live drain | Сводная A |16,7|37,2|45,3|133,4|
| Live drain | Сводная B |18,1|26,8|45,7|130,9|

Все**240 вводов** уложились в100мс; input UI-pulse максимум161,5мс, ниже250мс. Это bounded выборка на текущем стенде, не гарантия всех рабочих данных/ПК/операций. Для live drain максимальный input45,7мс — примерно2,2раза ниже ориентира100мс. Полное время подтверждения SQL/60 транзакций и Undo не выдаём за задержку ввода.

Возврат и attach занимали143–182мс в Held и88–224мс в Live drain. Главное: view была включена и принимала следующий input **до** снятия lock; ждать завершения очереди не требовалось. Отдельного согласованного100мс лимита для reattach нет; эта операция ещё может улучшаться, её не называем нулевой задержкой.

## Правильность и защиты

114/114 адресных tests PASS: pending resume scope, cache/navigation/editor/revision/lifecycle guards. Во всех8 actor sessions дополнительно по8 runtime отрицательных проверок: conflict, awaiting readback, save error, pending count2, stale cost revision, другая connection, другой owner, изменённые metadata. Они не разрешили fast resume; это проверки flags/ownership, не новая SQL injection неизвестного COMMIT.

Во всех4 финальных двухклиентных раундах: приняты30 edits/actor, SQL values проверены, false recovery нет, own Undo восстановил все значения, before/after snapshots **обоих** документов побайтно одинаковы. Pending app-close защищён, после подтверждения ложного closing warning нет. DataStatus PASS, writer fixture Dirty=false/DataRestored=true. Сами базы и audit/meta revisions не удалялись/не откатывались вручную. Полный тестовый комплект отложен до релиза.

Финальные runs:

- 20261213T001605Z-Builds-Probe-GlmStep14-app-TwoClientBurstMaterials
- 20261213T001724Z-Builds-Probe-GlmStep14-app-TwoClientBurstSummary
- 20261213T002139Z-Builds-Probe-GlmStep14-app-TwoClientBurstMaterials (LiveBurstDrain)
- 20261213T002220Z-Builds-Probe-GlmStep14-app-TwoClientBurstSummary (LiveBurstDrain)

Они находятся в Results/RetainedTests. В каждом result.json, two-client-result.json, actors/profile/background-cost-write.json, work-pulses.json, close-state.json, launcher/coordinator logs и snapshots. Здесь measurements.csv/summary.json содержат8 сводок actor sessions, input-latencies.csv — все240 действий. p95 — nearest rank, ceil(0,95×30).

## Правило стенда и сохранение

AGENTS.md/LAB_CONSTRAINTS.json закрепляют2 live клиента; Run-RetainedF61.ps1 по умолчанию запускает TwoClientMaterials на GlmStep14 с Pooling=Enabled. Burst/LiveBurstDrain выбираются явно. Technical probes/build/unit/preflight не выдавать за двухклиентный workflow. В metadata новых прогонов записываются WorkflowClientCount и WorkflowAcceptanceEligible; baseline diagnostic не является workflow acceptance.

Source/GLM и именованные Builds/GlmStep14, Benchmarks/GlmStep14, Builds/Probe-GlmStep14/app сохранены. files/step14.patch/manifest — новый diff относительно13c, Cumulative — полная композиция относительно Baseline. Source-integration check проверяет состав и неизменность Core DLL. Reproduction tools без Private/пароля, WORK_LOG.md и HANDOFF_STATE.json обновлены. Стенд READY.

Read fixture GmcSmetaPilot_E2E_2b7822cc95f6 и write fixture GmcSmetaPilot_E2E_f94a34f71c97 сохранены; ownership metadata не удалять. Dirty=true блокирует rerun до разбора. Не запускать старые cleanup harness, не менять hosts/TLS и не удалять базы.

F61 остаётся PARTIAL до интеграции/релизной приёмки. Проверены закупочные цены в разных строках двух разных смет по2501 позиции, а не все поля/массовые операции/реальные длинные наименования и состояния всех рабочих документов. Undo проверялся для подтверждённых своих записей. Same-cell conflict и unknown COMMIT здесь заново не инъецировались; Core-протокол не менялся. Текущая память SQL-ПК не измерена, новой memory pressure нагрузки не создавали. Установленная программа всё ещё прежняя.

## Дополнительная проверка UI-pulse и состав diff

По всем4 раундам максимум pulse с фазой writing99,4мс, undo67,7мс. Navigation достигает303,9мс (live269,9мс), то есть ориентир250мс для всей навигации пока превышен. Метка фазы выставлена на момент тика и может пересекать границу операций: это не доказательство конкретной причины паузы. Успешный текущий ввод не означает закрытие всех задержек F61.

Diff относительно13c:6 файлов +114/-1; из них5 production +58/-1,1 test +56. Cumulative32 файла +1538/-46. Core DLL побайтно прежний.
