# S-01 — первое открытие вкладок документа: замеры и причина задержки (19.12.2026)

Актуальное состояние после поручения владельца: **TAB-PERF-20261219 CODE READY**, общий viewport-only layout и удаление прикладных прав реализованы, сборка/адресные SQL/WPF выполнены. [Исправление, карта и ограничения](#tab-perf-20261219--открытие-вкладок-и-модель-полного-sql-доступа). Исходные выводы ниже сохранены как история: metadata запрос ошибочно смешивался с identity, число запросов sampler не равно числу RPC; подробности уточнены в разделе исправления. Общая приёмка R64.A16/R73 остаётся открытой.

Статус исходного среза ниже: **PARTIAL — только диагностика.** Код программы не менялся, сборка/тесты/релиз не выполнялись, счётчики и статусы не повышены.
Поручение владельца 19.12.2026: «вкладки очень долго грузятся, разобраться и пофиксить»; до S‑01 и в Python‑эталоне ([xBonkx/gmcsmeta](https://github.com/xBonkx/gmcsmeta)) настолько длинных загрузок не было.
Привязка: [R64.A16](S1_REMAINING_STEPS_20261214.md) (SQL и производительность), [R73](S1_REMAINING_STEPS_20261214.md) (парные замеры), PERF‑017/PERF‑018 ([быстродействие](PERFORMANCE_TODO_20261124.md#tab-open-20261219--первое-открытие-вкладок-в-режиме-s-01-диагностика-partial)).

Место и база замера: домашний стенд S01 (обычный запуск `--s01-runtime`, Windows login `GmcSmetaS01`, локальный SQL Server 17.0.1000.7), сборка v1.35.31, main `732bfa68a7ee8654bf7f2919cbad6bf4b5987e4b`, тестовая БД `GmcSmetaPilot_Test_Agreement_Demo_991f4dfd4362`. Документ — договор «ДС № ДЕМО‑ДС‑1».

Как читать цифры:

- «окно занято» — сколько миллисекунд после клика окно не отвечает на запросы (поток интерфейса занят);
- «ступор» — самый длинный непрерывный отрезок, когда окно не реагирует;
- «процессор» — время CPU всего процесса на это действие (все потоки);
- «SQL» — время выполнения запроса на самом сервере (`sys.dm_exec_requests`: `total_elapsed_time`, `cpu_time`).

## 1. Выводы

1. **Повторное открытие вкладки быстрое; тормозит только первое открытие каждой вкладки.** Повторный клик: окно занято ≤ 0,14–0,23 с, ступоров нет, CPU ≤ 0,19 с. Первое открытие: окно занято 0,2–1,3 с, CPU 0,6–1,8 с, ступор до 0,23 с.
2. **Основная причина — цепочка последовательных запросов к SQL Server в scoped‑режиме S‑01, а не отрисовка.** Перед каждым чтением выполняется проверка допуска (`SqlRuntimeAdmission.BindIdentity` ← `SqlWriteClientAdmission.RequireOwnedFixture`); на сервере она стоит **110–145 мс CPU** при ~2 500–2 850 логических чтений. Для лёгких вкладок («Материалы», «Итоги», «Смета», «Закупки») это 85–100 % всего времени SQL, сами данные читаются за 3–20 мс. Первое открытие вкладки — 7–59 запросов подряд, 0,16–0,84 с только на сервере.
3. **Гипотеза владельца «отрисовывается вся таблица, а не кусочек» верна наполовину.** Строки виртуализированы; но автоподбор ширины столбцов (`DocumentColumnFit.ReadWidths`) перебирает все строки и измеряет текст каждой скалярной ячейки на потоке окна. В профиле первого открытия «Себестоимости» разметка и отрисовка заняли ~170 мс из ~700 мс; доля именно подбора ширины не выделена.
4. **Документы из дерева открываются тяжелее вкладок:** «Приложение № 1» — 3,1 с CPU, окно занято 0,77–2,0 с, ступор 0,16–0,20 с, 59 запросов; договор ДС — CPU 1,5–1,7 с, 29 запросов.

Совпадает с наблюдением владельца: всё время сидит в ветке кода, которая существует только в S‑01 (см. раздел 3). Формальная сверка с историей git до S‑01 и с Python не выполнена.

## 2. Замеры без профильровщика

Четыре прогона, каждый в свежем экземпляре программы ([Measure-TabLatency.ps1](../tools/local-qa/Measure-TabLatency.ps1), сценарий `contract`). Диапазон по прогонам.

| Действие | Окно занято до, мс | Самый длинный ступор, мс | Процессор, мс |
|---|---|---|---|
| Дерево: открыть «Приложение № 1» | 765–2060 | 164–203 | 3090–3190 |
| Открыть договор ДС | 359–1021 | 84–88 | 1540–1720 |
| 1-й клик «Себестоимость» | 0–1196 (в 2 прогонах из 4 данные уже прочитаны при открытии документа) | до 235 | 62–1410 |
| 1-й клик «Закупки» | 0 | 0 | 250–330 |
| 1-й клик «Выдача» | 407–423 | 129–201 | 1100–1800 |
| 1-й клик «КС-2 / КС-3» | 245–1082 | 6–29 | 515–890 |
| 1-й клик «Сводная» | 0–1013 | до 230 | 200–690 |
| 1-й клик «Итоги» | 166–581 | 27–34 | 170–250 |
| 1-й клик «Материалы» | 0 | 0 | 32–46 |
| Повторный клик, любая вкладка (2‑й и 3‑й круг) | 0–141 | 0–19 | 0–190 |

Большая КП (2500 позиций) в том же сеансе: вкладки «Материалы / Сводная / Итоги» — окно ≤ 0,23 с, CPU ≤ 0,19 с, панели уже были созданы. Отдельно холодную большую КП не мерили.

Цифры «отклик 0,5–0,9 с» из [прогона кнопок](tools/local-qa/Invoke-UiPoke.ps1) — это те же первые открытия; ~0,15–0,18 с из них — собственный пол утилиты прогона.

## 3. Анатомия первого открытия (профиль CPU, dotnet-trace)

Первое открытие «Себестоимость → Материалы»:

```
окно (UI):   0–60 мс занято → 60–680 мс простаивает → 680–880 мс занято (разметка и отрисовка)
фон-поток:   18 мс подключение к SQL → 22–140 проверка прав → 34–140 чтение метаданных
             → 142–192 данные материалов → 198–212 доп. проверки → 216–264 «цели заметок»
             → 266–387 «заметки» позиций → … → 688 привязка к таблице
```

- Работа окна: ~56 мс (создание панели) и ~172 мс (разметка/отрисовка). Остальное — ожидание SQL.
- Из ~228 мс занятости потока окна в профиле ~58 мс — `Monitor.Enter_Slowpath` и ~64 мс — `Thread.PollGC` (циклы ожидания). Какую блокировку ждёт окно, не выяснено.
- Внутри 172 мс: `ContextLayoutManager.UpdateLayout` ~140 мс, `MediaContext.RenderMessageHandler` ~138 мс; кадры приложения — `EstimateView.ApplyEstimateMode`, `LoadMaterialsAsync`, `TableColumnMenu+Layout.OnLoaded`, `DocumentColumnFit`, `GridDisplayWidthMeasure`.
- SQL идёт по ветке `_scopedReadNonce != null`: `SqlFeedSnapshot.RunOwnedSchema32Async` → `OpenOwnedFixtureTransport` → `RequireOwnedFixture`/`RequireIdentity` → `CaptureMaterialsRecoveryCheckpoint` → `CaptureSchema32ReadCursor` → `ReadScopedMaterialsSnapshot` → `ReadScopedMaterialsCells` → `SqlPlainPositionRead.ReadSchema32Notes`. Legacy‑ветка делает один вызов `SqlServerCostSummary.MaterialsData` и `ReadCellWriteBaseline`.

## 4. Что происходит на сервере

Снимок `sys.dm_exec_requests` каждые ~0,5 мс ([Measure-SqlRequests.ps1](../tools/local-qa/Measure-SqlRequests.ps1)), один прогон, каждое действие в свежем состоянии.

| Клик | Запросов | SQL суммарно, мс | Самое дорогое |
|---|---|---|---|
| Дерево: «Приложение № 1» | 59 | ~665 | проверка допуска 115 мс CPU; пачки позиций 56–66 мс CPU |
| Открыть договор ДС | 29 | ~393 | проверка допуска 131 мс; метаданные 53 мс |
| «Себестоимость» (холодной панелью, другой прогон) | 16 | ~377 | проверка допуска 118 мс; пачка позиций 113 мс CPU |
| «Закупки» | 7 | ~159 | проверка допуска 106 мс |
| «Выдача» | 44 | ~838 | один запрос 681 мс на сервере / 408 мс CPU / 92 632 чтения страниц (`PAGEIOLATCH_SH`) |
| «КС-2 / КС-3» | формально 2657 — число ненадёжно, сессии чередуются | — | пачки `@position0…@position7` по 40–115 мс CPU, похоже на запрос на каждую позицию |
| «Сводная» | 22 | ~368 | проверка допуска 142 мс |
| «Итоги» | 13 | ~185 | проверка допуска 113 мс |
| «Материалы» (панель уже создана) | 3 | ~141 | проверка допуска 117 мс + проверка среды 17 мс + проверка схемы 3 мс; данные не читались |

Проверка допуска — запрос вида `SELECT p.epoch, CHANGE_TRACKING_MIN_VALID_VERSION(OBJECT_ID(N'dbo.gmc_write_operations')), CHANGE_TRACKING_CURRENT_VERSION(), CASE WHEN EXISTS (SELECT 1 FROM dbo.gmc_write_guard_manifest m JOIN …`; собирается в `src/GmcSmeta.Core/Db/SqlRuntimeAdmission.cs` (`BindIdentity`, `IdentityPredicate`, предикаты `SqlRuntimeSecurity`).

Статус запроса всё время `running`, серверное время ≈ процессорному: **время уходит на сервере, сеть и клиент ни при чём.** Ожидания `MEMORY_ALLOCATION_EXT`, `PREEMPTIVE_OS_LOOKUPACCOUNTSID`, `PREEMPTIVE_OS_CRYPTACQUIRECONTEXT` намекают на компиляцию при каждом запуске и/или дорогие проверки прав; кэш планов на сервере почти пуст (16 планов) после сотен выполненных запросов.

Сервер: ОЗУ машины 16 ГБ, лимит SQL 6,9 ГБ, база 72 МБ, `optimize for ad hoc workloads = 0`, нехватки памяти не видно.

**Не проверено:** выполнить один и тот же запрос дважды подряд, чтобы разделить «компилируется каждый раз» и «запрос сам по себе дорогой».

## 5. Про отрисовку всей таблицы

Подтверждается:

- таблицы вкладок объявлены с виртуализацией строк (`CostSummaryPane.xaml:102–103, 157–158, 188, 221`, `ContractActsWorkspace.xaml:194–199`); в профиле строки идут через `VirtualizingStackPanel.MeasureChild`;
- автоподбор ширины обходит весь источник: `DocumentColumnFit.ReadWidths` (`src/GmcSmeta.App/DocumentColumnFit.cs:126–190`) делает `foreach (var item in source)` и для каждой строки и каждого скалярного столбца форматирует и измеряет текст (`GridDisplayWidthMeasure.Shape` → `FormattedText`). Работа на потоке окна, пропорциональная строк × столбцов.

Для сметы в 2500 позиций этот перебор — вероятная главная стоимость открытия, фильтров и сворачивания систем; отдельно не измерялось.

Не доделано: доля подбора ширины в 170 мс; сравнение с Python; пересчитывается ли ширина по всем строкам при каждом обновлении (в коде есть `_schedule.Request()` и `invalidateOnLoad: true` — до конца не прослежено).

## 6. Что не сделано

- Сверка с историей git до S‑01 и с Python‑эталоном: каким коммитом добавлены проверка допуска перед каждым чтением и цепочка scoped‑чтений.
- Какую блокировку ждёт поток окна (`Monitor.Enter_Slowpath` ~58 мс на открытие).
- Точное число запросов за «КС‑2 / КС‑3» и их форма (одна сессия).
- Холодная большая КП, фильтры проблем и сворачивание систем под профильровщиком.
- Исправление.

## 7. Куда идти с исправлением

1. **Не выполнять проверку допуска перед каждым чтением.** Варианты: объединить предикат допуска с первым запросом данных (для записи так уже сделано — `AppendWriteAdmission`); проверять один раз на подключение/эпоху с перепроверкой при смене эпохи; сделать сам запрос дешёвым. Ожидаемо −110…−145 мс с каждого клика и открытия. **Это гарантия безопасности S‑01 — менять только по решению владельца.**
2. Разделить «компиляция» и «дорогой запрос»: выполнить проверку допуска дважды в sqlcmd. Если второй раз быстрый — чинить кэширование плана (SET‑опции, `OPTION (RECOMPILE)`, устойчивый текст), не трогая логику.
3. «КС‑2 / КС‑3»: заменить запросы пачками по позициям одним set‑based запросом.
4. Автоподбор ширины: мерить видимые строки и заголовок, остальное досчитывать в фоне; замер до/после на 2500 позиций.
5. Мелочи: ReadyToRun уберёт JIT‑часть первого открытия; найти блокировку `Monitor.Enter` на потоке окна.
6. Продуктовый вариант (решение владельца): после открытия документа готовить данные вкладок в фоне, чтобы первый клик был мгновенным; минус — больше запросов к базе.

## 8. Методика

- Клики и время: [Measure-TabLatency.ps1](../tools/local-qa/Measure-TabLatency.ps1) — открывает документ, перед каждым кликом ждёт 3 с тишины, пишет `tabs-<scenario>.jsonl` с QPC‑временем клика.
- Сервер: [Measure-SqlRequests.ps1](../tools/local-qa/Measure-SqlRequests.ps1) — только чтение `sys.dm_exec_requests`; нужен login с `VIEW SERVER STATE`.
- Профиль CPU: dotnet‑trace запускается из обёртки под runtime login (из‑под учётной записи агента diagnostic IPC недоступен), `--format speedscope`; разбор — `tools/f61-lab/GlmTools/TraceSlices` (`timeline`, `slice`, `callers`). Внутренние фазы — `StartupTrace` (`-RecordStartupEvidence` у ярлыка); `MonotonicTicks` там и `qpc` кликов — один и тот же QPC.
- Ограничения: под профильровщиком runtime приостанавливается ~540 раз/с, поэтому «до/после» мерить без трассы; в speedscope‑экспорте бездействие приписывается последнему стеку.

# TAB-PERF-20261219 — открытие вкладок и модель полного SQL-доступа

Статус: CODE READY; фактическая приёмка всех вкладок на двух клиентах открыта. Прямое поручение владельца: общий viewport-only layout всех вкладок, полностью убрать прикладной допуск по SQL-правам, проверить 681 мс/92 632 reads и цепочку открытия документа; готовый результат отправить в main.

Карта до кода, исходный main `120105fc588cd81c2fe437da6514e8e50c19bfae`; перед публикацией сверено с `a096be1fd652f159fffcaf0aa5d67c0a189febae`, который добавил только диагностические документы/QA scripts, затронутый код совпадает:
1. Старый маршрут: Python `smeta/ui/common.py:setup_columns` — Interactive/default widths и явная пользовательская подгонка; WPF legacy `SqlServerCostSummary.MaterialsData`/`ReadCellWriteBaseline`, прежние DTO/форматирование. Источник Python найден в `C:/Users/user/Documents/CsharpGMC/python`, актуальность upstream ещё не проверена.
2. Переиспользуются `TableColumnMenu`, `GridViewportOffsets.RealizedRows/RowY`, существующие scalar formatters, `GridColumnFitSchedule`, `SummaryColumnFit`; SQL readers, caller-owned Snapshot/COMMIT, FIFO/CAS/receipt/own Undo не переписываются.
3. Новый маршрут: `SqlFeedSnapshot.RunOwnedSchema32OnWorker` → `RequireOwnedFixture` → `SqlRuntimeAdmission.RequireIdentity`; `CaptureSchema32ReadCursor` → `SqlWriteNotificationFeed.ReadMetadata`; layout — `DocumentColumnFit`, `LegacyCostColumnFit`, `SummaryColumnFit`, `EstimateView.ColumnLayout`.
4. Разница: четыре измерителя обходят ItemsSource целиком; runtime требует специально ограниченные права/SID/роль вопреки модели владельца. Сохранённая SQL sequence показывает: запрос 681 мс — ReadMetadata/guard coverage, не чтение выдач; 115 мс на открытии дерева также относится к metadata query, а первоначальный identity SELECT в этом фрагменте занимает 13 мс. Число 59 включает повторные наблюдения RPC/вложенных statements, не доказано как 59 отдельных round trips.
5. Минимальный пакет: общий обход реально видимых контейнеров и lifecycle инвалидирования для существующих fitters; удалить runtime role/SID/privilege admission и создание его установщиком, сохранив совместимость старых footprints; адресно оптимизировать metadata query только с эквивалентной проверкой покрытия/definition hashes. Проверки: адресные xUnit, WPF viewport на 2500 строк/scroll/hidden/edit, read-only SQL сравнение на точно известной домашней GmcSmetaPilot_*; никакого business DML/DDL или внедрения.

Исходные замеры — внешний `FINDINGS-tabs.md`/`sql3-sequence.txt`; новые замеры до/после и ограничения будут записаны здесь. Удалённые исходные прогоны не восстановлены, их цифры не объявляются независимо воспроизведёнными.

Результат реализации:
- `GridViewportOffsets.VisibleItems/ObserveVisibleRows` переиспользуют существующие `RealizedRows/RowY` и viewport владельца: только пересекающие экран контейнеры, без перечисления модели, ScrollIntoView или принудительной материализации. Все четыре fitter-а подключены к этому одному механизму. Loading/UnloadingRow и вертикальная прокрутка/изменение высоты viewport инвалидируют замер; скрытая вкладка не читает значения. Общий DataGrid style задаёт row/column virtualization, Recycling и CanContentScroll. Прежние formatters/converters, DPI, ручные ширины, stage display, editor guards остаются.
- `SqlRuntimeSecurity` сохраняет только точную установку/базу и epoch, `SqlRuntimeAdmission` — существующий Snapshot/COMMIT/launch generation. SQL-роли, SID allowlist, ограничения server/database/table/column/module прав удалены из runtime и schema28 admission, schema-review и area prerequisite. Metadata proof проверяет наличие реальных core objects; существующие definition hashes/event coverage/manifest/CT остаются. В Core DB больше нет `HAS_PERMS_BY_NAME`, `IS_ROLEMEMBER` или `sys.user_token` admission.
- `SqlRuntimeInstaller`/RuntimeSetup больше не создают LOGIN/USER/ROLE, grants или principals-реестр и не требуют отдельного Windows user. Launcher также не отвергает администратора/другую Windows identity и использует реальный профиль вызывающего пользователя. Старый `gmc_write_runtime_principals` остаётся только в списках исторического footprint/исключённых служебных таблиц, чтобы открывалась уже установленная БД. Никаких DROP/GRANT/REVOKE на реальной БД не выполнено.
- Owner threat model уточнён явно: пользователи с SQL-доступом доверенные и имеют полный доступ. Приложение не обещает защиту от администратора, намеренно отключающего триггеры/меняющего служебную схему. CAS/scopes, protocol barrier, FIFO, journal, terminal receipts, transaction boundaries, публикация и own Undo не ослаблялись и не переписывались.

Адресная проверка замеров и SQL:
- На сохранённой sequence запрос 681 мс/92 632 logical reads — `SqlWriteNotificationFeed.ReadMetadata`, а не `Shipments/LinesOf`. Для дерева начальный identity SELECT имеет 13 мс, следующий metadata SELECT — 115 мс: старый отчёт смешал эти две проверки.
- `sqlseq.py` группирует только соседние записи по session/request/statement offsets/первым 400 символам текста, без request start_time. Чередование сессий разбивает одно исполнение на множество групп; RPC и внутренний statement также различаются ключом. `sys.dm_exec_requests.cpu_time/total_elapsed_time/logical_reads` — накопления request, а не цена текущего statement. Поэтому 59 и особенно 2657 не доказывают столько отдельных round trips или N+1. Сам production reader Выдачи имеет готовый whole-object/no-change путь: `ShipmentsPane.Loading.ReadScopedSnapshot` → `CaptureOwnedProjectionCheckpoint` → `ReadObjectSnapshot`/`LinesOf`; он переиспользован без изменения DML.
- Добавлен `App.Checks --tab-sql-readonly-check <runtime-launch.json> <coverage-export.sql>`: точный известный localhost test target, настоящие вызовы identity/CaptureCursor и write precondition без business DML. На полно-доступном SQL-пользователе read identity и write precondition PASS; в контрольном прогоне identity 51,2 / 0,7 / 0,5 мс, metadata 133,5 / 19,3 / 20,7 мс (предыдущий контрольный прогон 35,8 / 0,7 / 0,5 и 134,0 / 19,7 / 19,5 мс). Первая компиляция дороже последующих вызовов; 681 мс и 92 632 reads в этих адресных повторах не воспроизведены.
- Испытаны grouped events, join sql_modules и временный SQL catalog inventory. Изолированный inventory сначала показывал 11–12 мс, но с полным identity→metadata порядком повторные компиляции дали 127–143 мс. Эти экспериментальные изменения **полностью удалены**: `SqlWriteNotificationFeed`/coverage algorithm не меняются. Нельзя публиковать ускорение по одному упрощённому запросу, переносить guarded proof на время запуска или кэшировать его между транзакциями.

Проверки итогового кода:
- `dotnet build GmcSmeta.slnx --no-restore` PASS; RuntimeSetup отдельная сборка PASS. Старые nullable/xUnit warnings сохраняются.
- `App.Checks --tab-column-fit-check` PASS: реальное WPF-окно, 2500 строк/13 видимых, ровно 13 getter reads за замер, ограниченное число контейнеров, длинное число после прокрутки, скрытая таблица без чтений, сохранение активного редактора. Прежние SummaryColumnFitChecks адаптированы к реальному viewport: форматирование/DPI/manual preferences, legacy DTO, DataRowView и разрешённые converters PASS.
- `App.Checks --s01-runtime-admission-contract` 25/25 PASS. Адресный xUnit пакет: 254 PASS, девять прежних source failures; все девять теми же именами воспроизведены по экспортированным неизменённым файлам main `120105fc5` (baseline 15 PASS/9 FAIL). Это HiddenTotals visibility assertion, три OptInColumns bindings и пять ScopedMaterials lifecycle assertions. Новых failures нет; baseline не засчитывается как успешная приёмка. Полный suite не запускался.
- PowerShell launcher проверяется парсером без запуска приложения/обновления установленной копии. Workspace `.packages` не относится к правке и не добавляется в git.

Остаток приёмки: реальное первое/повторное открытие всех рабочих вкладок и документов на одинаковых данных/одной учётке до и после без профилировщика; холодная смета 2500+ с фильтрами/сворачиванием, DPI/горизонтальная прокрутка/ручные ширины; чистый подсчёт RPC по request start_time на одной сессии, отдельный разбор КС при воспроизводимом N+1; два независимых клиента, конфликт/собственная отмена и COMMIT recovery по общим S-01 300+ критериям. Фактическое ускорение всего окна, полный паритет Python и готовность к переключению S-01 целиком не объявлены. Рабочая БД, установленный EXE, версия, release и deployment не менялись.

Размеры затронутых компонентов: EstimateView.ColumnLayout 333→335, GridViewportOffsets 88→110, SummaryColumnFit 379→379, SqlWriteProtocolAdmission 444→434, SqlWriteSchemaReview 673→577. В существующий App.Checks dispatcher Program 1509→1518 добавлены только ветки вызова двух отдельных диагностических классов; новая логика в него не помещалась. Рефакторинг harness вне объёма задачи.

Context7: WPF `/dotnet/wpf` — DataGrid virtualizing rows/recycling и CanContentScroll; SQL `/microsoftdocs/sql-docs` — STATISTICS TIME отдельно показывает compile/execute, DMV cpu_time относится к request, sys.sql_modules/OBJECT_DEFINITION возвращают определения или NULL при недоступности. Для SQL 17 индексированных version docs нет, сервис вернул current docs. Это справка, не замена фактических SQL/WPF результатов. Python образец `python/smeta/ui/common.py:setup_columns` на локальном историческом `c405871849f275350dcc595c9a57b9e454fd4a61`: Interactive/default widths и явный resize; свежий upstream и визуальный паритет отдельно не проверены.
