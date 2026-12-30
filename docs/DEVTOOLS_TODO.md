# GMC Forge — отдельный TODO инструментов разработки

Цель: ускорять разработку и точную приёмку, сокращать повторное чтение. Отдельно от продуктового S‑01, релиза и рабочей БД. Продолжать Forge без пауз по поручению владельца; переиспользовать общие механизмы.

<a id="steps"></a>
## Порядок внедрения

Критерии и статусы — только в таблицах ниже. Сначала общий индекс; независимые задачи брать параллельно без пересечений.

1. Roslyn: оценить готовые решения; реальные определения, реализации, ссылки, входящие/исходящие вызовы и зависимости; проверка после правки.
2. MCP: тот же индекс, что CLI; одинаковые ответы, лимиты и разделение checkout.
3. Маршрут «Назначить поставщика»: XAML → WPF → обработчик → общий код → SQL → Undo/Redo → тест. Точные файлы/строки; гипотезы и пробелы отмечать, отсутствие связи не считать дефектом.
4. DEV-CONTEXT-06: карточка ID, маршрут/тест/приёмка через общий реестр.
5. Короткий вывод `gmc build/test/perf/audit`; полные логи отдельно, ошибки видимы.
6. DEV-CACHE-10: SHA, незакоммиченные правки, обновление кода/TODO/сценариев.
7. DEV-TEST-STAND-02: два клиента одной командой на разрешённой изолированной БД; отдельные запуски, очистка только своих ресурсов.
8. DEV-SCENARIO-03: маршрут, ожидаемый результат и источник статуса.
9. DEV-VERIFY-11: запись/конфликт/отмена/повтор/reopen; пропуски отдельно от отказов.
10. DEV-ARCH-GUARD-13: обходы общей очереди и возможные дубли для проверки.
11. DEV-AFFECTED-09: объяснить зависимые сценарии и тесты.
12. DEV-CHECK-MAIN-05 / DEV-DOC-AUDIT-12: адресные проверки после push.
13. DEV-PERF-04: фазы, задержки, блокировки, CPU, память.
14. DEV-PERF-04: сравнение одинаковой нагрузки и конфигурации, включая число SQL-запросов.
15. DEV-DISPATCH-15: пересечения задач, файлов и общих методов.
16. DEV-DISPATCH-15: передача микро-ID, SHA, diff, проверки, ограничения, остаток, следующий шаг.

DEV-MUTATION-14 — отдельная отложенная проверка рискованных тестов.

## Активно

| ID | P | Задача и критерий | Статус |
|---|---|---|---|
| DEV-INDEX-01 | P0 | [Рабочий локальный Roslyn/MCP](../tools/dev-index/README.md): 39 016 определений, 380 846 ссылок, 62 248 вызовов, 695 связей. Реальный stdio и новый локальный Codex вызов без запроса (13 конкретных read-only разрешений) PASS; точный checkout/SHA/digest, другой worktree отклоняется. Реальный partial clone: Git-read 2/2 без автозагрузки, положительный контроль скачивает локальный объект; общая политика для MCP/route/affected/arch/verifier. Точные XAML: root StaticResource RoutedCommand/CommandBinding, PreparingCellForEdit и literal ElementName: 3 реальных маршрута, 28/28 PASS; dynamic focus/DataContext/FindName остаются UNKNOWN. Остаток: generated WPF/dynamic и полный SQL→Undo→тест, read-only lab_evidence: опубликованы и проверены B/C (J4/J6, исторический SHA, без raw-логов/SQL и повторного запуска, 8/8 PASS), следующие сценарии ещё не подключены. Обновление индекса — DEV-CACHE-10. `find_mechanism compact=true`: 7/7 точное восстановление, 60 767→37 094 байт, batch preview/queue/recovery 0→3/3 без потери рёбер; 66 тестов PASS. Для точных имён rg может быть быстрее; токены не измерены. | PARTIAL |
| DEV-CONTEXT-06 | P0 | `context_pack` — статус/остаток/маршрут/тест; brief −9,9%. `todo_queue`: продукт 109, Forge 13 ID. `todo_card`: 4 linked ID 0→1, 5/5 поля равны, −74,4% только запись. `task_ids`: 4→1 вызов/одно чтение Git, 4/4 точная реконструкция, 1,845→0,502 с/13 028→12 286 байт (3 пары). `scenarios=true`: карточка + указатели на том же pinned HEAD, 5→1 вызов, 4/4 точная реконструкция, 2,384→1,616 с/19 527→18 744 байт (3 пары), 58 тестов PASS. `source_excerpt`: 3/3 точные строки и SHA, 8 601 байт вместо 131 877 полного текста файлов (только фрагменты), 24 теста PASS (41081f4). Остаток: SQL→Undo/Redo→тест и доказательства, холодная приёмка. | IN PROGRESS |

## В очереди

| ID | P | Задача и критерий | Статус |
|---|---|---|---|
| DEV-TEST-STAND-02 | P0 | `gmc lab` / `gmc test ID`: существующий безопасный изолированный стенд, автоматическое планирование и одноразовый реальный запуск. A: оболочка отказала до App.Checks, J0/39/meta неизменны, попытка закрыта. B natural Twin (doc20066, 1248 строк): actual plan+harmless preflight, два WPF exit0, peer/own Undo PASS; независимый J4 `FORGE_NATURAL_TWIN_TERMINAL_J4_PASS|1248|2|39|4|1|1`, original39/meta/retained exact, 4 ожидаемых audit rows при неизменном старом префиксе. Proof v2 SHA56FD1741…3F9F, log AA35AD84…93C7, exact manifest/role logs retained locally. C Twin3 на 183017a9: 3 WPF exit0, peer-before-ACK/own Undo PASS; независимый J6 (1248/3/39/6/1/1), все 39 оригиналов/meta/6 receipt и 6 ожидаемых audit exact. SQL E9955A28…E340, log D3A48592…0064. Общий planner 40/40 и synthetic runner 21/21 PASS (live backend не подключён). D: 5 реальных клиентов 3+2 на 83227215 — FAIL на held Summary (d), остальные остановились; независимая J1 сверка: один подтверждённый work_cost NULL→7 на test-copy после unwind, прочие 4 roots/meta exact, без replay. E на c2d73a17 — диагностический FAIL: held SQL=true, pending=true, grid/frame=true, row_a_unit=false; независимая J1 сверка exact (один work_cost NULL→7 при unwind, прочие roots/meta exact), D/E consumed. Найдено устаревшее ожидание теста: SummaryMissingOff + выбранные виды пропусков давали ожидаемый прочерк вместо пустого; общий SummaryMoneyDisplay.ActiveMarkKinds и существующие SummarySingleWorkDisplayChecks/UnitTests доказывают правило. Исправление test-only, пять клиентов J10 не приняты. Остаток: 5 WPF 3+2 разных КП J10, 2500+ real perf/Redo по сценариям и единая безопасная команда подготовки/запуска/postflight. Не повторять consumed/unknown, не использовать production. | IN PROGRESS |
| DEV-SCENARIO-03 | P0 | 12 вариантов: R25.21, R33, R34.01 (A2062/75), R43.01 (A2065), 07.3 (A2064 MAIN/A2070 пустой ДС; общий runner, отдельная typed подготовка), 78/78 актуальных указателей, 0 stale/unknown; общий request-local Git blob cache: 256→88 вызовов, 6,057→2,102 с (3 пары, ответ равен), 2/2 READY_PLAN_ONLY. MCP `scenario_refs` без Roslyn: 4/4 указателя совпали с карточками, 6 685 вместо 70 906 байт (−90,6% только для указателей), 40 адресных тестов PASS (aff3863). Запусков 0; исторический PASS не текущая приёмка. Остаток: другие TODO и фактическая приёмка. | IN PROGRESS |
| DEV-PERF-04 | P1 | `gmc perf --trace`: общий offline-отчёт WPF фаз; `queueOperationOutcomes` отдельно от raw markers, уникальный ordered admission/dequeue/terminal в intact session, конфликт/повтор — PARTIAL. Синтетически 2 unknown markers одного op → 0 доказанных unknown, 1 ambiguous; 40 тестов PASS. Живой B Twin: 2 CSV/600 rows/4 correlated ops, UI commit n2 28,53–30,78 мс, queue wait n4 1,23–2,57 мс, 4 confirmed markers/0 unknown/refused; намеренно held ACK, не benchmark. Живой C Twin3: 3 CSV/934 rows/6 correlated ops, UI commit n3 p50/p95 46,07/83,33 мс, queue wait n6 1,86/4,28 мс, 6 confirmed markers/0 unknown/refused; held ACK, не benchmark. Peer/render/следующий редактор/SQL count UNKNOWN (нет точной корреляции). Остались реальная скоростная серия 2500+ и доказуемая корреляция всех фаз; не дублировать S‑01. | IN PROGRESS |
| DEV-CHECK-MAIN-05 | P1 | Лёгкая автоматическая проверка main после push: сборка/адресные тесты, сводка PASS/FAIL, контроль доступности маршрутов. Переиспользовать имеющиеся CI; полная проверка только отдельно разрешённого релиза. `gmc check-main`: общий child-only no-lazy-fetch, path-only diff сохраняет обе стороны rename без содержимого. Реальный local partial clone раньше скачивал 2/2 blob, теперь 0/2; 43 теста PASS. Реальный gh 2.105.0 доступен, remote eabb26e: NOT_RUN (нет CI для точного SHA); релиз/приёмка не запускались. | IN PROGRESS |
| DEV-AFFECTED-09 | P0 | `affected` CLI/MCP: общий граф, clean HEAD, локальный предок, кандидаты. Исправлен ложный product scope CURRENT_TASK/Forge queue: реальный tool-only diff 35 проектов/7 сценариев → 0/0, `audit_arch` STATIC_EVIDENCE; Core delta всё ещё 35/7 и ручная проверка. 22 теста PASS (57543eb), safeToSkip=false. 32 KiB: сценарии > проекты > файлы, полные счётчики видны; реальный limit=50: сценарии 9→10/10, проекты 35/35, файлы 50→35/91; 72 теста PASS. `directPointerEvidence`: точная добавленная строка test/runner/task отдельно от изменённого файла; реальный diff 91 файл — 10 runner, 7 test, 9 task только review, не исключать кандидатов. Остаток: точность test-level, каталог; полный релизный регресс обязателен. | IN PROGRESS |
| DEV-CACHE-10 | P1 | Кеш по SHA/содержимому и конфигурации, отдельные worktree/obj/bin; stale отклонять. Граф 105,53 с/193 МБ, tool-only reuse 1,69 с. Batch 6 10,80→3,69 с; `compact=true` 10 816→9 191 байт (−15%, 6/6 точное восстановление, pre/postflight), 23 теста PASS (9326eaf). App-only incremental 103,14→72,71 с, точный граф, +595 МиБ, opt-in. Остаток: Core/config/membership incremental (полный fallback), безопасный кеш сборок/результатов; strict по умолчанию. | IN PROGRESS |
| DEV-VERIFY-11 | P1 | `gmc verify ID`: сборка, проверки общего механизма, тесты, WPF, SQL, Undo/Redo, второй клиент/2500 строк по критерию. Отличать CODE READY от DONE, не генерировать отсутствующие доказательства. Недостающий адаптер Forge output: `gmc test -- dotnet GmcSmeta.App.Checks.dll --grid-unification-check` (пять штатных строк PASS, exit0) сейчас UNKNOWN/NO_COMPLETE_TEST_SUMMARY. Нужна проверка точного контракта конкретного runner, без принятия произвольного PASS; negative/partial fixture. | NOT STARTED (отложено) |
| DEV-DOC-AUDIT-12 | P1 | Read-only `audit_docs`: 1 883 ссылки, 73 поля MASTER (17 общих + 56 по 4 секциям; выявляет взаимно компенсирующие расхождения), 0 доказанных issues; 212 фрагментов не проверены. `scenarios=true`: реальные 12/12 вариантов, 78 точных текущих указателей, 0 устаревших/неразрешённых; CLI=MCP, 68 тестов PASS (304c808). `queueCoverage`: из 109 открытых MASTER 108 в группах, PERF-068 P1 PARTIAL вне группы, чужих/закрытых ID 0; `todo_queue` отдельно показывает кандидата разработки, не приёмки. Не автоматическое назначение или дефект. Остаток: ссылки/методы вне каталога и междокументные статусы; никаких автоудалений. | IN PROGRESS |
| DEV-ARCH-GUARD-13 | P1 | `gmc audit --arch` / MCP `audit_arch`: точные контакты общей очереди/SQL/квитанций/Undo; review, не нарушение. 2/2 реальные CLI=MCP, 30 anchors; исправлен ложный missing для Theory с комментариями, 28/28 указателей тестов (не запускались), 31 тест инструмента PASS. Остаток: доказуемые новые обходы/дубли и runtime/legacy приёмка, не ослаблять защиту. | IN PROGRESS |
| DEV-MUTATION-14 | P2 | Мутационные проверки для наиболее рискованных тестов: доказать, что тест ловит намеренно внесённый дефект на отдельной копии кода, не менять штатный продукт ради прохождения тестов. FORGE-EXIT-01: изолированная мутация tooling-only, 9/9 синтетических тестов PASS; реальный на 7c433a9ce: GREEN→EXPECTED_ASSERTION→GREEN, DETECTED, исходный checkout неизменён. Остались reviewed product guard mutations. | IN PROGRESS |
| DEV-DISPATCH-15 | P2 | Диспетчер независимых работ: закрепление задачи/файлов/базы SHA, проверка пересечений, единая интеграция и сборка, реальные события в панели DimonLab. Не использовать недоступные приватные API. `gmc dispatch-plan`: точный SHA/scope/claims, до 6 предложений, dispatchCount=0; допуск по общим Git-карточкам (4/4 поля равны, 2,567→0,493 с, 3 пары), dirty/обрезанный TODO HOLD, граф только для прошедших. 61 тест PASS; реальный запуск и статусы требуют отдельного доверенного источника. | IN PROGRESS |

## Общая реализация и существующие средства

[Единый CLI/MCP](../tools/dev-index/README.md) и [стенд](../tools/gmc-forge/lab/README.md). Не включать Forge в релиз, не создавать второй индекс/справочник. Переиспользовать исходники (наличие не равно приёмке):

- Стенд: `tools/local-qa/Invoke-IsolatedWpf.ps1`, `Invoke-LocalAcceptance.ps1`, `tools/f61-lab/Invoke-TwoClientRetained.ps1`, `tools/sql-concurrency/Start-S01Test.ps1`.
- Каталог: `tools/local-qa/scenarios.json`, `todo_queue.py`, `MENU_INVENTORY.md`, `navigation_matrix.json`.
- Замеры: `tools/local-qa/Measure-SqlRequests.ps1`, `tools/RemoteSqlBench`, `tools/f61-lab`.
- CI: `.github/workflows/csharp-build.yml`, `s01-strict-test.yml` (сверять фактические триггеры).

## Измеримый эффект

До/после на нескольких сопоставимых задачах: байты/строки фактического контекста (токены только при доступном реальном токенизаторе), время поиска, полное время задачи и число повторных исправлений. Целевой ориентир экономии 30–50% по разработке — **гипотеза**, не измеренный результат. Не оптимизировать искусственно под цифры и не повторять один поиск несколькими агентами.

Полностью принятые пункты удалять из этого TODO без архива. Подробность один раз здесь, в MASTER — только ссылка.

[Подробные прежние замеры и формулировки до сокращения](https://github.com/xBonkx/CsharpGMC/blob/020b042273bea663af2bc416fd068bda44b0acb0/docs/DEVTOOLS_TODO.md).
