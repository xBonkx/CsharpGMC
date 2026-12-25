11.12.2026 — BUG-F61 PARTIAL: домашняя приёмка BLOCKED (TCP GMCF61 14333, недоверенная TLS-цепочка на TCP 1433). Portable собран, 36 адресных offline-проверок PASS. Домашних SQL/WPF-прогонов нет. [Результаты](F61_HOME_LAB_20261211.md).

11.12.2026 — BUG-F61 PARTIAL: домашняя серия одной кнопкой 5-Home-Series.cmd (preflight + 3 последовательных теста, configurable 1–5, новый nonce), объединённый ZIP с package SHA/manifest, двумя статусами, per-tab метриками и 20 worst threshold-ratio observations. Превышение времени не прекращает серию, ошибка/неполные данные/cleanup/identity/fixture — stop. Прежние SQL guards без изменений, новый офлайн decision test 11 cases подготовлен, не запущен. Сборка portable и LAN/SQL/WPF ещё не выполнены; split-client и memory pressure открыты. Рабочая БД/релиз без изменений. docs/F61_HOME_LAB_20261211.md.

11.12.2026 — BUG-F61 PARTIAL: домашняя лаборатория — ограниченный memory probe 8 с консервативным бюджетом/stop, UTC CSV и 14 offline decision cases; документированы условия split и безопасной очистки. Windows/SQL/WPF и тесты не запускались; полноценный split не реализован, счётчики прежние. [Инструкция](F61_HOME_LAB_20261211.md).

11.12.2026 — BUG-F61 PARTIAL: домашний ПК SQL → домашний ноутбук; добавлены read-only проверка установки GMCF61/TCP/памяти и пассивный 10-минутный монитор SQL-хоста для сопоставления с замерами ноутбука. SQL guard, рабочая БД и релиз без изменений. Windows/SQL/WPF не проверены, счётчики прежние. [Инструкция](F61_HOME_LAB_20261211.md).

11.12.2026 — BUG-F61 PARTIAL: домашняя лаборатория по запросу владельца. Отдельный explicit Home target (не офисный DIMA/SERV), named instance GMCF61 TCP 14333, Windows auth/TLS, actual identity/physical host и точный nonce fixture; прежние guards/cleanup и офисные команды сохранены. Portable 3-Home-Check/4-Home-Test, адресные offline target tests и инструкция для Codex: docs/F61_HOME_LAB_20261211.md. Пока оба WPF клиента на одной машине; настоящий split-client и контролируемая память остаются отдельным этапом. Сборка/SQL/WPF/реальная сеть не проверены, рабочего SQL/релиза нет.

11.12.2026 — Ф61 PARTIAL: получена реальная TCP-проба SERV→DIMA, пять SELECT1 p50 1,7882/max4,3974 мс, открытие 140,712 мс. Wrapper/ZIP на SERV работают. Вход DIMA\Гость, нет VIEW SERVER STATE и CREATE ANY DATABASE; полный тест заблокирован, Created=false, UI/сохранение не проверены. Права и рабочая БД не менялись. [Отчёт и исходный архив](F61_SERV_PROBE_20261211.md).

11.12.2026 — Ф61 PARTIAL: исправлены отказ SERV без VIEW SERVER STATE (только SELECT1 probe, без обхода resource guard), ZIP без Compress-Archive и частично перенесённое исправление. В Z:\GMC-vent\Ф61-проверка-20261211\F61-Check проверены 473 файла, зарегистрированы 6 известных обновлённых хешей, исходный манифест/логи сохранены. Полный тест не запускался; следующий шаг — 1-Check на SERV и ZIP результата. Portable build/7 report/ограниченный SQL guest probe/установка PASS; без выдачи прав, рабочего SQL, релиза; полный комплект отложен. [Отчёт](F61_SERV_FIX_20261211.md).

11.12.2026 — Добавлена переносимая утилита сервера/рабочих мест: [упаковка, запуск и измерения](F61_PORTABLE_20261211.md). Build-F61Portable.ps1 воспроизводит архив; tools/f61-portable/Test-Report-F61.ps1 — 6 сохранённых offline-сценариев. Серверный TCP теперь определяется по реальному имени машины; старый жёсткий LAN-ярлык не подтверждает межкомпьютерную сеть. По умолчанию минимальная телеметрия, подробный trace отдельно. Новый результат и исходники сохранены с привязкой к Ф61.

# Тесты Ф61 — постоянный указатель

Связь: **BUG-F61, BUG-F61.01.04, BUG-F61.02.08/.02.09, PERF-026**. Эта страница сохраняет уже написанные сценарии, команды и доказательства, чтобы продолжать крупную задачу без повторного создания оснастки. Статус всей задачи **PARTIAL**; список тестов не означает, что все критерии выполнены.

## Что использовать повторно

| Сценарий | Сохранённые исходники | Проверяет / ограничение |
|---|---|---|
| Исходные значения, независимые ячейки, формулы, точное продвижение baseline | [CellWriteBaselineTests](../tests/GmcSmeta.Core.Tests/CellWriteBaselineTests.cs), [CostSummaryBatchValidationTests](../tests/GmcSmeta.Core.Tests/CostSummaryBatchValidationTests.cs) | Адресные xUnit без SQL. 11.12.2026: 58/58 PASS; включён новый сценарий собственной цены после чужого закупа. |
| Локальные SQL-замеры | [Invoke-F61Timing.ps1](../tools/local-qa/Invoke-F61Timing.ps1), [F61TimingChecks](../tests/GmcSmeta.Pilot.E2E/F61TimingChecks.cs) | Собственный LocalDB, два документа по 2501 строке. **Удалённый сервер запрещён**; этот guard сохранён и отрицательно проверен. |
| Сетевые два WPF-клиента, Материалы/Сводная | [Invoke-F61Network.ps1](../tools/local-qa/Invoke-F61Network.ps1), [F61NetworkChecks](../tests/GmcSmeta.Pilot.E2E/F61NetworkChecks.cs), [F61NetworkClientChecks](../tests/GmcSmeta.App.Checks/F61NetworkClientChecks.cs) | Разные документы/строки/поля, два ввода подряд в FIFO, конфликт закупа, SQL rollback/recovery, проверка фактических значений/сумм. Два невидимых desktop; pinned TCP/TLS, nonce-каталог, ресурсный guard, очистка. Только маленький разрешённый прогон на общем SQL. |
| Адресная сетевая регрессия клиентской цены | [F61NetworkPriceChecks](../tests/GmcSmeta.Pilot.E2E/F61NetworkPriceChecks.cs) | 10 проверок: чужой закуп, последовательные цены, настоящий конфликт цены, неблагословление чужого закупа, Undo/Redo, другая строка, rollback, смена идентичности. Итоговый 11.12.2026: 10/10 PASS. |
| SQL/provider timing | [F61NetworkSqlTrace](../tests/GmcSmeta.App.Checks/F61NetworkSqlTrace.cs), [SqlRevisionTrace](../src/GmcSmeta.Core/Db/SqlRevisionTrace.cs), [StartupTrace](../src/GmcSmeta.Core/StartupTrace.cs) | command/commit без SQL-текста и параметров; wait/hold — клиентские интервалы, DMV — только собственные сессии. Пульсы Dispatcher и глубина очередей в JSON. Подробный файловый trace влияет на время. |
| Чтение по сети | [RemoteSqlBench](../tools/RemoteSqlBench/Program.cs) | Только чтение отдельной Pilot БД; не заменяет запись, WPF/FIFO и конфликты. Не запускать одновременно с другим замером. |
| Расширенные совместные SQL/WPF-сценарии | [SQL ConcurrentCellChecks](../tests/GmcSmeta.Pilot.E2E/ConcurrentCellChecks.cs), [WPF ConcurrentCellChecks](../tests/GmcSmeta.App.Checks/ConcurrentCellChecks.cs), [MaterialUndoAcceptanceChecks](../tests/GmcSmeta.App.Checks/MaterialUndoAcceptanceChecks.cs) | Уже существующая большая оснастка релизной/изолированной приёмки. Не подменять ей ограниченный сетевой smoke и не запускать весь набор без отдельно разрешённого релиза. |

## Команды продолжения

Из корня актуального `C:\Users\User\Desktop\CsharpGMC`. Сначала свежий `origin/main`, `AGENTS.md`, `CURRENT_TASK.md` и [сетевая квитанция](BUG_F61_NETWORK_20261211.md). Обычная работа — только нужная адресная проверка; успешные неизменившиеся проверки не повторять автоматически.

Адресные offline-регрессии:

```powershell
dotnet test tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj -c Release --filter "FullyQualifiedName~CellWriteBaselineTests|FullyQualifiedName~CostSummaryBatchValidationTests"
```

Один локальный изолированный замер, без сетевого fallback:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/local-qa/Invoke-F61Timing.ps1
```

Отдельные сетевые режимы (взаимоисключающие). **Все подключаются к общему серверу; наличие скрипта не разрешает тяжёлую нагрузку.** Перед повторным прогоном соблюдать текущие разрешения владельца и оценивать изоляцию/лимиты. Скрипт не получает строку подключения рабочей программы и не допускает произвольный каталог.

```powershell
# Только master/DMV; без создания БД и запуска WPF
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/local-qa/Invoke-F61Network.ps1 -PreflightOnly

# Только 10 адресных SQL-проверок исправленного пути цены; новая синтетическая БД
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/local-qa/Invoke-F61Network.ps1 -PriceOnly

# Только Сводная, два WPF-процесса; новая синтетическая БД
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/local-qa/Invoke-F61Network.ps1 -SummaryOnly

# Обе вкладки, два WPF-процесса; маленький фиксированный объём
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/local-qa/Invoke-F61Network.ps1
```

Прямые exe-режимы: Pilot `--f61-network-preflight`, `--f61-network-price`, `--f61-network-summary`, `--f61-network`; дочерний App.Checks `--f61-network-client` запускается оркестратором с nonce/документами/отдельным desktop. Самостоятельно подставлять рабочие подключения в дочерний режим нельзя.

## Сохранённые доказательства 11.12.2026

- [Подробный отчёт](BUG_F61_NETWORK_20261211.md): проблема, исправление, пределы, все остановки, реальные результаты и оставшиеся критерии.
- [Сводные результаты и SHA-256 сырых файлов](evidence/F61_NETWORK_20261211.json).
- [Архив исходных JSON/CSV/логов](evidence/F61_NETWORK_RAW_20261211.zip): **78 файлов**, 10 синтетических запусков, включая неуспешные, логи сборок/58 unit/отрицательного LocalDB guard. Файлов БД и рабочих данных нет. Копии сохранены в Git, а не только в очищаемом `outputs`.
- [Проверка архива](evidence/F61_NETWORK_ARCHIVE_20261211.json): все 78 записей прочитаны и побайтово проверены через SHA-256; архив SHA-256 `9670a10ad83e593ffcd5f65546134426565dddb1ce985d39c122bf70e195c523`.
- [Отдельная проверка очистки](evidence/F61_NETWORK_CLEANUP_20261211.json): все 10 точных собственных каталогов отсутствуют. Исходная квитанция первого неудачного cleanup не переписана задним числом.
- [Дополнительные scope/trace проверки](evidence/F61_NETWORK_SCOPE_UNIT_20261211.log): 13/13 PASS, сохранены отдельно от исходного архива; классы `EstimateSqlMutationScopeTests`, `SqlRevisionTraceSourceTests`.
- [Первый локальный замер](BUG_F61_TIMING_20261211.md) и [квитанция v1.35.29](https://github.com/xBonkx/CsharpGMC/blob/78ead1ca0c815bdba50ec86b5c809ffb1b1e51d2/docs/RELEASE_V1_35_29_20261211.md): прежние доказательства и ограничения остаются.

Материалы в `be829226981c` прошли собственные блоки; **весь родительский запуск FAIL** из-за последующего ожидания кешированного документа в стенде. Сводная `ca85e43a53ea` — отдельный PASS. Адресная цена `7bc830680818` — PASS. Не объединять эти статусы в вымышленный успешный общий прогон.

## Что ещё не доказано

Устранение общего meta.rev, полная отзывчивость (на стенде остались Dispatcher gaps до 402 мс), стабильные p95/p99, длительная работа, 100+ действий на сценарий, все writers, production schema parity, физический сетевой обрыв COMMIT. Симуляцию SQL THROW нельзя называть физическим обрывом или доказательством неизвестного COMMIT. Следующий измерительный блок не должен одновременно запускать сборки/тесты на клиенте; желательно отделить минимальную телеметрию от подробного файлового trace.

Новые сценарии дописывать к этим сохранённым компонентам и добавлять ссылки сюда, а не создавать очередную несвязанную оснастку. Изменение протокола блокировок требует собственных доказательств совместимости. Полный комплект и выпуск — только по отдельной прямой команде владельца.
