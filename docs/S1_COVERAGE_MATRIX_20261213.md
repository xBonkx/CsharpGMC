# S-1 — матрица охвата .03: первая конечная привязка реестра

15.12.2026 — R51.02: [матрица транзитивных зависимостей и прав](S1_DEPENDENCY_RIGHTS_MATRIX_20261215.md), 40/40 зарегистрированных adapters, точные domain scope helpers, бизнес-допуск и SQL grants раздельно, остаток R50/R54/R62/R63. [PR #133](https://github.com/xBonkx/CsharpGMC/pull/133). Только статический анализ, не SQL/WPF-приёмка.


15.12.2026 — R50.04: завершена статическая инвентаризация штатных структурных/юридических входов и справочников: 20 групп, конечные UI/Core маршруты, явные legacy/owned границы, связь с R35–R43, R47/R49 и сохранённым CSV .29/.30/.33. [Карта](S1_PROCUREMENT_STRUCTURE_COVERAGE_20261213.md#r5004--штатная-структура-юридические-операции-и-справочники-15122026). Не утверждает перенос всех writers: R50.06/.07, общий R50 и live SQL/WPF открыты; новых запусков и изменений продукта нет.


15.12.2026 — R50.01/R50.02: завершена статическая инвентаризация штатных входов КП, Материалов, Сводной, Итогов, КС и этапов (22 групп сценариев). R50 целиком открыт. Остаток: 51 R-ID до завершения реализации и аудита, 67 всего, 296 микро-ID, 20 проходов аудита. [Матрица](S1_ESTIMATE_KS_STAGE_COVERAGE_20261215.md).

15.12.2026 — R50.05/R49.01: завершена статическая инвентаризация импортов и служебных входов (23 группы сценариев), уточнены legacy/owned границы и оставшиеся владельцы. R49/R50 открыты; без сборки/SQL/WPF/внешнего перескана. Остаток: 51 R-ID до завершения реализации и аудита, 67 всего, 299 микро-ID, 20 проходов аудита. [Матрица](S1_IMPORT_SERVICE_COVERAGE_20261215.md).
13.12.2026 · S-1.01/.03 · PARTIAL. Текущая snapshot на `7d247826` + contract projection patch/rules; первоначальная ревизия GLM была на `40faeea6`. [План](SQL_CONCURRENCY_TODO_20261213.md), [инвентарь](SQL_CONCURRENCY_INVENTORY_20261213.md), [реестр](SQL_CONCURRENCY_CANDIDATES_20261213.csv), [назначения](S1_COVERAGE_20261213.csv). Изменены только утилита анализа и документация: продуктовый writer, схема, данные и релиз не трогались.

15.12.2026 — R50.03: инвентарь штатных закупок/выдачи завершён по исходникам: обе формы, XAML/ПКМ/F4, 5 owned adapter types, 8 shipment mutations + IssueViaListBatch, cross-owners Материалов/Сводной. 106/106 сверок точных символов и 71 сохранённое назначение .27/.28. R50 целиком открыт; сканер не перезапускался, внешние/runtime входы R50.06/.07 и недостающие записи R33/R34 остаются. [Матрица](S1_PROCUREMENT_STRUCTURE_COVERAGE_20261213.md#r5003--актуальный-инвентарь-штатных-входов-закупок-и-выдачи-15122026).

15.12.2026 — R50.05/R49.01: дополнительная независимая сверка и [PR #126](https://github.com/xBonkx/CsharpGMC/pull/126) уточнили фактический вход актуализации Excel (старый private hook не подтверждён как штатный), отдельный meta writer пустых папок и программные import menus; три точных правила 14 новых owners, адресный Python fixture 17 сценариев PASS. Доказательства сведены в [единую матрицу импортов и служебных входов](S1_IMPORT_SERVICE_COVERAGE_20261215.md), галочки не дублировались. Полный Roslyn/SQL/WPF не запускался.


## R50.06/.07 — внешние CLI и граница исключений (15.12.2026, PARTIAL)

Срез исходников `e9f6c1300961f0c83d3050134bc13c0ff4e58637` (claim до работы). Вручную сверены все команды диагностического C# CLI: `src/GmcSmeta.Cli/Program.cs`, `SqlLive.cs`, `Bench.cs`, `AgreementAuditCommand.cs`, конечные Core writers и CSV. 11 именованных входов (3 верхнего уровня чтения, 7 подкоманд sql, 1 bench), 5 маршрутов с записью; никакие команды не выполнялись.

| Внешний вход | Конечная цепочка / режим | Назначение остатка |
|---|---|---|
| totals / estimate / check (3) | Program → явный GMC_SMETA_SQL_CONNECTION / Pilot guard → Open → Totals.ReadAll или EstimateReader.Load → EnsureRevision; check сверяет локальный JSON | legacy read; .21, R62/R63.08; не считать scoped-read |
| sql status | SqlLive.Status → Open → Revision + COUNT_BIG таблиц | legacy read, .21; отдельного RequirePilotDatabase в этом методе нет, действует Core Open |
| sql smoke | SqlLive.Smoke → Open → EstimateReader.Load / Totals.ReadOne для каждого документа | legacy read, .21; внешний smoke не доказательство owned admission |
| sql agreement-audit | AgreementAuditCommand.Run → RequirePilotDatabase → Open → read/Revision guard | legacy read, .21/R62; CSV может не видеть делегирование |
| sql schema31 | Schema31Acceptance → IsOrdinarySchema31TestDatabase → SaveContractDiscount, Create, SaveDiscount, SaveSections, ToggleSigned, Delete, SqlServerUndo.Apply | legacy fixture writes, .21/.32/.36; отдельная приёмка R62/R74 |
| sql trash | TrashRoundtrip → SqlServerWorkspace.DeleteContract → MAX(trash.id) → SqlServerTrash.Restore | legacy write, .21/.33/.35; R42/R48/R62; не считать U чтением |
| sql trash-obj | TrashObjectRoundtrip → SqlServerWorkspace.DeleteObject → MAX(trash.id) → SqlServerTrash.Restore | legacy write, .21/.33/.35; R41/R48/R62; не считать U чтением |
| sql restore | RestoreOnly → RevisionFresh → SqlServerTrash.Restore → RestoreCore → BumpRevision/COMMIT/unknown-COMMIT readback | legacy write, .21/.35; R48/R62; отсутствует как owner в сохранённом CSV |
| bench | Bench.Run → exact dedicated Bench DB name + actual DB identity → SaveCell/AddPosition/AddSection → RestoreQuantities (UPDATE positions) / CleanupCreated (DELETE positions/systems) | 3 W/WR + 1 U в CSV; .21/.29/.30; direct DML не разрешать как обычную запись |

В сохранённом CSV 12 строк CLI: 4 Bench и 8 SqlLive. `Schema31Acceptance`, `TrashRoundtrip`, `TrashObjectRoundtrip` маркированы U, хотя являются доказанными cross-type writers. `RestoreOnly` — дополнительный явный writer вне этого синтаксического реестра (нет собственного SQL literal/execute). Верхнеуровневый dispatcher и `AgreementAuditCommand.Run` также отсутствуют как владельцы CSV. Это не новые независимые бизнес-writers, а реальные внешние входы в существующие семейства; не добавлять искусственные строки в generated CSV и не менять его счётчики вручную. Нужен свежий прогон inventory и сверка полного межтипового графа. Особый риск `MAX(trash.id)`: между отдельными delete/restore другая сессия может создать запись; нельзя переносить это как exact receipt в owned протокол. Для диагностики разрешены только изолированные fixtures; R62/R74 должны проверить отказ старого CLI и raw DML, а не только WPF.

Сверка границ внешних сценариев: `tools/local-qa/python_qt_campaign.py` запускает отдельный Python worker с guarded demo, read-only SQL guard и сверкой identity/revision/schema; `paired_qt_reference.py` загружает отдельный checkout Python в demo и выполняет SELECT, но сам внешний Python source/все ORM paths не доступны в данном срезе. `python_baseline.py` использует pyodbc и `python_baseline_guard.read_only_sql` (консервативная проверка, не SQL parser). `.github/workflows/csharp-build.yml` строит Pilot checks без SQL; `csharp-release.yml` содержит отдельный release acceptance SQL/WPF — это внешний QA маршрут, не разрешение на запуск. Сканер охватывает src/tools/.github и root scripts, но явно исключает tests и не разрешает helper graph/reflection/multiline scripts/external clients. Поэтому полнота внешних входов не подтверждена.

### Граница X-DEFERRED: исключается запуск модуля, а не вся таблица

Сохранённый CSV: 66 X-DEFERRED (9 файлов), 35 X-TOOL, 16 X-SCHEMA, 2 X-FALSEPOSITIVE, 30 X-MECHANISM. Проверены `WorkspaceModules` (PtoAvailable/PassportsAvailable/MetalAvailable всегда false), прямые handlers `MainWindow.Pto.cs`, `MainWindow.Passports.cs`, `MainWindow.Metal.cs`; действующие письма/допуски/приказы не отнесены к X-DEFERRED. Существующий `DeferredWorkspaceModulesChecks.Run` проверяет скрытые команды, старую настройку и прямой вызов пяти обработчиков; в этом пакете не запускался. Исключения действительны для штатного UI, но не доказывают недоступность Core API из внешнего клиента. Существенная активная междоменная зависимость: `SqlServerWorkspace.DeleteObject` выполняет `UPDATE dbo.metal_entries SET object_id=NULL WHERE object_id=@id` независимо от отключения UI металла; эта запись остаётся в активной структуре/каскаде (.33/R41/R48/R54), её нельзя вычёркивать из scope/целостности/приёмки. Не удалять таблицы, Core API или необходимые каскады только по признаку X-DEFERRED.

Context7 `/microsoftdocs/sql-docs`: для SQL Server 2012 индексированной версии нет, получена текущая документация EXECUTE AS/ownership chaining и BULK INSERT. Проверка разрешений на внешний модуль, права на underlying objects и bulk permissions не эквивалентны клиентскому guard; dynamic SQL не покрывается обычной ownership chain. Фактические grants/roles/trigger/admission — R62/R63/R74, не доказаны этой сверкой. SDK, полный Roslyn scan, xUnit, SQL/WPF, сторонний Python source и физические права не проверялись. R50.06/.07 и R50 остаются открыты; изменения только документации, рабочая БД/версия/релиз без изменений.

### R50.06 — исправление детектора внешних CLI writers, 15.12.2026

[77563706](https://github.com/xBonkx/CsharpGMC/commit/77563706fb60072e80df7d39b66b003793572ce5): существующий Roslyn inventory сохраняет `ReviewedCliWriterCall` для 13 проверенных квалифицированных статических Core вызовов из двух файлов `SqlLive.cs` / `Bench.cs`. Даже метод без своего SQL (`RestoreOnly`) теперь попадает в inventory; генератор назначает WR, не W, и сохраняет старое назначение .21 / .29. `Schema31Acceptance`, `TrashRoundtrip`, `TrashObjectRoundtrip` получают reviewed cross-type evidence вместо неразрешённого U. Не добавлен новый scanner, writer или механизм SQL. Обычное совпадение имени, прочие файлы, строки, неизвестные receiver и чтение не расширяют reviewed inference. Полный реестр не регенерирован: исторические CSV остаются прежними.

13/13 имён сопоставлены с актуальным исходным CLI; все четыре изменённых blob SHA сверены после публикации. 12/12 проверок извлечённых функций Python `write_paths/has_write_evidence/has_reviewed_cli_delegation` PASS (direct/WR, propagation, isolation, generic sinks, U). Расширены существующие Roslyn self-check и Python unittest, полный проектный набор не запускался. Context7 `/dotnet/roslyn`: syntax tree не заменяет semantic model/GetSymbolInfo; именно поэтому квалификация ограничена заранее просмотренными вызовами и двумя конкретными файлами. Точная перегрузка, алиасы, reflection, другие транзитивные цепочки и внешний Python остаются отдельным инвентарём. SDK отсутствует, checkout недоступен из среды, SQL/WPF не запускались. Не повышать статус R50.06/.07/R50 до сверки полноты и нового полного inventory; продуктовые writers и рабочая БД без изменений.

## R50.07 — точные исключения ложных SQL-кандидатов (15.12.2026, PARTIAL)

В прежнем `build_coverage.py` весь `UpdateRestartCoordinator.cs` назначался X-FALSEPOSITIVE, поэтому новый обнаруженный SQL-writer в этом файле мог автоматически получить исключение. Теперь только `UpdateRestartCoordinator/Tick(object? sender,EventArgs e)` и `EstimateView/RestoreRejectedBulkInsert()` допускаются по точной сигнатуре и единственному уже разобранному evidence `SqlWriteLiteralCandidate:DML` с native scanner table token `close` / `rollback` соответственно. Сдвиг строки допустим; другой owner, table token, дополнительное или изменённое evidence отклоняются до открытия выходного CSV, старый отчёт сохраняется. Сверены исходные trace-сообщения и обе точные строки зарегистрированного реестра (842 кандидата). Прямой вызов `Close()` по-прежнему требует проверки транзитивного графа; X-FALSEPOSITIVE не доказывает runtime read-only. Отключённые ПТО/паспорта/металл не включались: отдельно проверены `WorkspaceModules`, `MainWindow.Pto.cs`, `MainWindow.Passports.cs`, `MainWindow.Metal.cs`, карточки и меню; внешние Core/CLI входы остаются R50.06/.07.

[Изменение генератора](https://github.com/xBonkx/CsharpGMC/commit/d086680ca70c5c7f41dcdc6eb449de8a9c19bcd4), [регрессия](https://github.com/xBonkx/CsharpGMC/commit/81fb4a054c53ff282e90fa5f272b62209987669b). Адресная Python unittest на извлечённом точном коде функции/генератора и двух применимых правилах: PASS (1 тест, 9 сценариев — две исходные сигнатуры, для каждой дополнительный ExecuteNonQuery, новая таблица и изменённая сигнатура, плюс новый метод в updater-файле). Полный репозиторный генератор, Roslyn и живой SQL/WPF не запускались: нет локального checkout/SDK. Context7 не требовался: изменение внутренних правил Python и сверка исходников, без нового внешнего API. R50.07 остаётся открытым до полноты инвентаря. Схема, рабочая БД, writers продукта, версия и релиз не менялись.

## R50.07 — точные отложенные owners (15.12.2026, PARTIAL)

[Код eaa407ea](https://github.com/xBonkx/CsharpGMC/commit/eaa407ea2f9e66aa84ef20e77d22b8f241144a3f); до работы claim в CURRENT_TASK. В прежнем генераторе четыре широких правила автоматически присваивали X-DEFERRED любому SQL-кандидату в файлах с prefix SqlServerMetal/Passports/Pto и PtoSqlSource. Теперь список reviewed исключений содержит ровно 66 полных (file, owner) signatures в девяти файлах, сопоставленных по (file, owner, line) с сохранённым 842-row coverage и compact registry: 66/66 совпадений, 0 дублей. Для каждого сохранены exact DirectTables и упорядоченные Kind:Name evidence, без номеров строк. Неизвестный метод/файл и изменённый набор таблиц/SQL evidence не получают X-DEFERRED автоматически: генератор завершает работу до открытия output. Это защита статической классификации, не доказательство неизменности произвольного SQL-текста или runtime call graph.

Сверены WorkspaceModules (все три Available=false), MainWindow.Pto/Passports/Metal, MainWindow.xaml и .xaml.cs: direct launch guards, невозможность включения сохранённым режимом, меню/контекст/карточки. Letters/Access/Orders активны, DeleteObject в SqlServerWorkspace по-прежнему очищает metal_entries.object_id и не исключается. Retained SQL-код и данные не изменялись. DeferredWorkspaceModulesChecks уже содержит offline WPF-сценарий; в этом пакете он не запускался.

Проверки: 66/66 exact records после публикации, guard перед open(output_path,w), 12/12 изолированных Python проверок извлечённых predicates на двух реальных строках реестра (положительные, смена сигнатуры/файла, дополнительная таблица/SQL API, удаление evidence). Существующий unittest расширен на 66 владельцев, drift и сохранение старого output; полный генератор/Roslyn/SDK не запускались. Не выдавать это за новый полный scan или проверку внешних клиентов. Context7 не требовался: внутренняя классификация Python без нового внешнего API. R50.06/.07 открыты до полноты транзитивных/external входов и нового реестра. Рабочая БД, продукт, версия, релиз не менялись.

## Обновление R50 / S‑1.01, 15.12.2026, 03:30

Два запуска по этому исходному дереву: 875 C#‑файлов, 842 кандидата в 215 файлах, 26 сценариев,
те же 2 диагностические метки. JSON и CSV совпали: 302 W / 50 WR / 490 U, без неназначенных.
Создание передаётся существующему DML `SqlServerDatabase.ApplyAddPosition`, удаление собственного
корня отмечено как W, чтения точного исходного снимка и маркеров остаются U, не read-only.
Сканер 29/29, генератор 14/14, включая отказ нового неизвестного метода в тех же файлах.
Runtime, внешние клиенты и фактический SQL отдельно.

## Обновление R50 / S‑1.01, 15.12.2026, 02:30

Два запуска по этому исходному дереву: 872 C#‑файла, 837 кандидатов в 213 файлах, 26 сценариев,
те же 2 диагностические метки. JSON и CSV совпали: 300 W / 50 WR / 487 U, без неназначенных.
Точные правила охватывают пять владельцев создания договора: локальная SQL-запись маркера W,
а вызов общего `SqlServerAgreements.Save` из отдельного типа остаётся U, не read-only.
Сканер 29/29, генератор 13/13, включая отказ нового неизвестного метода в тех же файлах.
Runtime, внешние клиенты и фактический SQL не проверялись.

## Обновление R50 / S‑1.01, 15.12.2026

Два запуска по одному дереву дали одинаковые JSON и CSV: 868 C#‑файлов, 829 кандидатов в 210 файлах,
26 сценариев и прежние 2 диагностические метки. Привязка: 299 W / 49 WR / 481 U, без неназначенных
владельцев. Сканер 29/29, генератор 12/12. Шесть дополнительных владельцев относительно первого
среза ниже включают новый writer карточки, его SQL и локальные чтения native исходников. Это статический
учёт; непрямые U и внешние клиенты не считаются доказанно read-only, SQL не выполнялся.

## Обновление R50 / S‑1.01, 14.12.2026

На исходниках `5e35558a` штатный Roslyn-сканер дважды детерминированно проверил 861 C#‑файл:
823 SQL-кандидата в 209 файлах и 26 сценариев. Совпали JSON и CSV; 29/29 проверок сканера и
12/12 тестов генератора прошли. Первая привязка отказалась обработать 38 нераспределённых
владельцев. Для них добавлены точные правила по файлу и имени метода; повторная привязка покрывает
все 823 строки: W=297, WR=49, U=477. **U не означает «только чтение».** В частности, маршруты
`Apply` актов/вложений могут передавать DML другому классу; классификация владельца не меняет допуск.

- Отключённые в штатном UI ПТО, паспорта, металл/склад оставлены в X-DEFERRED; условно
  действующие письма, допуски и приказы не исключены. Проверены реальные menu/retained точки
  входа, а не только названия.
- Два диагностических `#if DEBUG` относятся только к меткам сборки: `StartupTrace.cs`
  (build-debug/build-release) и `RemoteSqlBench/Program.cs` (BuildConfiguration). Они не
  скрывают запись. Другие disabled-ветки не игнорируются автоматически.
- C#‑владельцы и правила: [кандидаты](SQL_CONCURRENCY_CANDIDATES_20261213.csv),
  [привязка](S1_COVERAGE_20261213.csv). Старый разбор ниже сохранён как историческое сравнение.

### Внешние сценарии, найденные сканером

| Класс | Пути и граница |
|---|---|
| Справка, не штатный вход | `schema_reference.sql`: SQL-образец, штатный запуск не найден. |
| X-SCHEMA, меняют схему или тестовые данные при явном запуске | `migrate_discount_v29.sql`, `migrate_ks_discount_v31.sql`, `migrate_ks_sections_v30.sql`, `proposals/agreements/expand_v32.sql` и `rollback_empty_v32.sql` в `tools/sql-migrations/`. Предложения не включены в обычный запуск. |
| X-TOOL, реальные внешние записи только для изолированных QA-фикстур | `tools/f61-lab/Run-AllBackground.ps1`, `tools/local-qa/Invoke-F61Timing.ps1`, `tools/local-qa/Invoke-ReleaseAcceptance.ps1`. Не считать только чтением и не запускать без допуска. |
| X-TOOL, выгрузка и чтение guarded demo/QA | `tools/local-qa/Invoke-LocalAcceptance.ps1`, `paired_qt_reference.py`, `python_baseline.py`. |
| X-TOOL, статические/эталонные скрипты, не штатные SQL-writers | `metarev_inventory.py`; в `tools/local-qa/`: `estimate_footer_reference.py`, `estimate_toolbar_reference.py`, `menu_inventory.py`, `navigation_glyph_reference.py`, `navigation_surface_reference.py`, `python_baseline_guard.py`, `test_legacy_storage_inventory.py`, `test_menu_inventory.py`, `test_python_baseline.py`, `test_python_baseline_guard.py`, `write_retention_matrix.py`; в `tools/sql-concurrency/`: `build_coverage.py`, `test_build_coverage.py`. |

Это полный список обнаруженных скриптов, а не доказательство отсутствия внешних клиентов или
косвенных запусков. SQL, QA-сценарии, Windows и рабочая БД не запускались. R50 остаётся PARTIAL:
нужна проверка неразрешённых цепочек и фактической доступности оставшихся входов; R74 — отдельно.

## Исторический срез: что было сделано 13.12.2026

- Реестр .01 перегенерирован штатной утилитой на текущем дереве: 810 C#-файлов src/tools, **704 владельца SQL-признаков в 180 файлах** (на `c887641e` было 751 / 661 / 156: первый новый проход707: добавилось65, исчезло19; после общего DML helper —706). Self-test утилиты 19/19; два прохода на одном дереве совпали. Диагностика прежняя — два неактивных `#if`-участка без SQL.
- Script-кандидатов стало 12 вместо 10: добавились `build_coverage.py` и его `test_build_coverage.py` (служебные названия API). Оба не выполняют SQL; прежние десять сохранены.
- Новый генератор `tools/sql-concurrency/build_coverage.py` назначает каждому владельцу реестра ровно одно назначение по явной таблице правил «файл / метод → семейство → владелец». Результат — [S1_COVERAGE_20261213.csv](S1_COVERAGE_20261213.csv), 704 строки, **неприписанных 0**.
- Генератор отказывается работать (exit 1, файл не создаётся), если у владельца нет правила, есть дубли либо компактный реестр (включая evidence) не совпадает с `inventory.json`; без аргументов — exit 2. 12/12 адресных unittest PASS: точные evidence kinds, transitive wrappers, generic sink exclusions, family overrides, deferred exclusion и отказ без перезаписи отчёта. CLI без аргументов проверен отдельно (exit 2).

Вид строки: **W** — в самом владельце есть SQL записи (ExecuteNonQuery, bulk copy, литерал DML/DDL); **WR** — своего SQL записи нет, но по имени вызывается W/WR-владелец того же файла или типа; **U** — запись не разрешена синтаксическим анализом; это не доказательство чтения. Включает чтения, guards, previews и неразрешённые вызовы writers других типов. Имена `Execute`, `Add`, `Register` не используются как sinks: первые два встречаются у коллекций и параметров, `Register` — у `SqlReadCancellation`.

## Итог по назначениям

| Назначение | W | WR | U | Файлов |
|---|---:|---:|---:|---:|
| .23 Ячейки сметы/КП | 9 | 0 | 13 | 14 |
| .24 Материалы | 3 | 0 | 2 | 4 |
| .25 Сводная | 4 | 0 | 9 | 6 |
| .26 Итоги | 15 | 1 | 13 | 9 |
| .27 Закупки: прямые правки | 5 | 0 | 14 | 10 |
| .28 Закупки: групповые процессы | 21 | 0 | 22 | 7 |
| .29 Структура позиций (включая 3 CLI Bench) | 19 | 4 | 12 | 10 |
| .30 Разделы и системы | 10 | 0 | 5 | 5 |
| .31 Этапы | 23 | 5 | 28 | 10 |
| .32 КС-2/КС-3 | 29 | 1 | 40 | 24 |
| .33 Карточки и справочники | 49 | 3 | 84 | 25 |
| .34 Импорт и массовое обновление | 23 | 2 | 19 | 12 |
| .35 Вложения и технические writers | 17 | 1 | 20 | 8 |
| .36 Undo/Redo | 9 | 0 | 9 | 7 |
| .19 Чтения (общие помощники) | 0 | 0 | 12 | 6 |
| .21 Отдельный legacy-клиент (CLI live-проверки) | 0 | 0 | 8 | 1 |
| X-DEFERRED отключённые модули | 26 | 2 | 38 | 9 |
| X-TOOL инструменты | 9 | 3 | 23 | 11 |
| X-SCHEMA миграции | 5 | 0 | 11 | 6 |
| X-MECHANISM общий механизм протокола | 9 | 0 | 13 | 8 |
| X-FALSEPOSITIVE | 2 | 0 | 0 | 2 |
| **Всего** | **287** | **22** | **395** | 180 |

Пути записи продуктовых семейств (W+WR): 253, из них больше всего у карточек (53), актов (29), этапов (28), импорта (25) и структуры (22). Неразрешённые строки продуктовых семейств: 310 (среди них есть чтения и cross-type wrappers). Колонка `Cross` привязывает каждый путь записи к scoped readback (.19) и полноте Undo (.36), а также к смежной подзадаче: `.34` у импортов, `.29` у вставки/вставки из буфера, `.21` у CLI, `.22` у runtime-DDL.

## Обоснованные исключения

- **X-DEFERRED (66).** ПТО, паспорта, металл и склад отключены решением владельца от 01.12 ([DEFERRED_PTO_METAL](DEFERRED_PTO_METAL_20261201.md)). Точки входа инвентаризованы, не включаются и не развиваются; будущий допуск потребует нового протокола. Внутри есть runtime-DDL `EnsureSchema` (металл, ПТО, паспорта).
- **X-TOOL (35).** `tools/**` без миграций: RemoteSqlBench, f61-lab, KsPilotChecks, launcher, OfficeSqlCheck — диагностические и тестовые harness, не продуктовые клиенты; исключение из продуктовых операций не является разрешением на запуск: endpoint/lifecycle каждого инструмента нужно проверять отдельно (.21/.22).
- **X-SCHEMA (16).** `tools/sql-migrations/**` — технические миграции и репетиции схемы. Это не операции пользовательского сохранения; владелец — .22 (план схемы и отката) и .21, автоматический запуск запрещён.
- **X-MECHANISM (22).** Общий механизм scoped-протокола: `SqlWriteExecutor`, `SqlWritePreparation`, `SqlWriteProtocolAdmission`, `SqlWriteProtocolSchema`, `SqlWriteReceiptStore`, `SqlWriteScopeLocks`, `SqlWriteNotificationFeed`, `SqlDmlCount`. Не пользовательская операция; владельцы — .07–.22.
- **X-FALSEPOSITIVE (2).** `UpdateRestartCoordinator.Tick` и `EstimateView.BulkInsertPreview.RestoreRejectedBulkInsert`: слова Update, rollback и Close взяты из текстов трассировки. SQL в этих методах нет (проверено по исходнику; в файле координатора нет SQL-классов).
- **.21 (8).** `GmcSmeta.Cli/SqlLive` — отдельный legacy-клиент, его live-проверки вызывают Core writers. Допуск или отказ при переключении — .21. `Bench` того же CLI пишет positions/systems сам и отнесён к .29 с перекрёстной связью .21.

## Семейство ячеек (.23) — первая полная строка матрицы

Все 9 путей с write evidence и 13 неразрешённых строк семейства перечислены. Точки входа найдены поиском вызовов в `src` на `40faeea6`.

| Путь записи | Вход | Scoped-протокол | Проверки |
|---|---|---|---|
| `SaveCell`/`SaveCellCore`, поле note | WPF `EstimateView.QueueSave.cs`; CLI `Bench` | Кандидат `position_note` (одна строка и группа до 32), смешанная группа; в WPF не включён | SqlNoteAdapterChecks, SqlNoteBatchChecks, SqlNoteHistoryChecks, SqlMixedCellChecks, SqlWriteBurstChecks |
| `SaveCell`/`SaveCellCore`, поля purchase_price, qty, price, work_price | тот же вход | Кандидаты numeric: raw-map для purchase_price и логический ключ для четырёх формульных полей. Узкий охват: без parent/children, связанных этапов, актов, закупок и выдач; производные эффекты не реализованы | SqlPurchasePriceChecks, SqlPurchasePriceKeyChecks, SqlPositionNumericChecks |
| `SaveCell`, поля name/unit | тот же вход | Нет кандидата: меняется identity, пишется `catalog_items`, пересчитывается area parent | legacy |
| `SaveSpecialCell` + `RefreshAreaParent`, поля area_manual/basis | `SaveCell` делегирует; `RefreshAreaParent` также из `SqlServerNumericPaste` | Нет кандидата: area parent меняет `qty` сводных строк | legacy |
| `SetPriceLike` | WPF `EstimateView.Cells.cs` | Нет кандидата | legacy |
| `ClearFormula` | `SqlServerEditorOps` (price, work_price) | Нет кандидата | legacy |
| `SetWorkPrice` | **вызовов из продукта нет**, используется только `tests/GmcSmeta.Pilot.E2E/PilotBatchWriteEvidence.cs` | Нет кандидата | только test harness |

Межсемейная зависимость, найденная при сверке: `SyncActWork` (пересчёт `act_lines`/`acts` после цены работы) — не локальный помощник ячеек. У него 13 вызовов из 9 файлов: акты, каталог, сводная, групповые правки, числовая и обычная вставка. По домену записываемых данных он отнесён к .32 с перекрёстной связью .23. Так же широко используется `RefreshLinkedPrices` (6 файлов; этапы, .31). Оба требуют отдельного разбора в .02, пока запись ячейки нельзя считать независимой от актов и этапов.

Undo и readback по состоянию в [профильном TODO](SQL_CONCURRENCY_TODO_20261213.md): обратные команды по собственной квитанции есть для note, purchase_price и логических ключей (.16); ограниченные originals для note и шести numeric полей читаются в position bootstrap (.19). Для name/unit, area и `SetPriceLike` scoped-кандидата нет. Перечисленные компоненты SQL-проверок входят в ProtocolProbe. Проверен сохранённый отчёт GLM: 190/190 PASS, база `66db4259` + patch `40faeea6`; fixture retained/stopped. Повторно SQL в этом этапе не запускался. Unit-наборы Core.Tests в этом шаге не запускались.

Подтверждение границы внедрения: `ContractCellSaveQueue.EnqueueScoped` не вызывается нигде в `src`; единственный экземпляр очереди создаётся в `App/EstimateView.xaml.cs` в legacy-режиме. Рабочие WPF writers на scoped-протокол не переключены.

## Как воспроизвести

Из корня checkout:

```powershell
dotnet run --project tools/sql-concurrency/SqlWriteInventory -- --self-test
dotnet run --no-build --project tools/sql-concurrency/SqlWriteInventory -- . artifacts/sql-concurrency/inventory.json
Copy-Item artifacts/sql-concurrency/inventory.csv docs/SQL_CONCURRENCY_CANDIDATES_20261213.csv
python -m unittest discover -s tools/sql-concurrency -p test_build_coverage.py
python tools/sql-concurrency/build_coverage.py artifacts/sql-concurrency/inventory.json docs/SQL_CONCURRENCY_CANDIDATES_20261213.csv docs/S1_COVERAGE_20261213.csv
```

## Границы доказательства и остаток

- Правила назначают владельца по файлу и имени метода; семейство выбрано по домену записываемых данных, а не транзитивным разбором зависимостей — это остаток .02.
- **U — не доказательство «только чтение» для всей цепочки.** Вызовы writers другого типа не разрешаются (например, `MainWindow.ExcelImport.cs::ImportExcelForObjectAsync` → `SqlServerExcelImport.Import` остаётся U), перегрузки не различаются. Такие строки помечены U своего семейства и входят в остаток .01 «связать wrappers с sinks».
- Строки «вход / протокол / Undo / readback / проверки» разобраны для .23 и [закупок/структуры .27–.30](S1_PROCUREMENT_STRUCTURE_COVERAGE_20261213.md). Остальные9 семейств и транзитивный field-level разбор открыты.
- Внешние runtime-клиенты не открывались; отсутствие внешних writers не заявляется.
- SQL, WPF, измерения и полный прогон в этом шаге не выполнялись.

Следующая конечная часть: карточки/справочники .33, затем технические lifecycle .35; закупки/структура вынесены в отдельную полную таблицу входов.

## Проверка незавершённого этапа GLM

`40faeea6` найден на origin/main; исходный SQL-отчёт и retained/stopped flags проверены. Матрица и генератор оставались незакоммиченными в другом worktree. Они скопированы без изменения оригиналов, реестр воспроизведён заново. Исправлены устаревшие числа после переноса SyncActWork к актам, недоказанная метка read-only заменена U; сравнение реестра проверяет все поля/evidence, generic sinks исключены на каждом шаге транзитивного анализа. Product source не менялся. .03 начата PARTIAL, целиком S-1 не завершён.

Shared position copy snapshot704: [реализация/проверки](S1_SHARED_POSITION_COPY_20261213.md). Относительно706 исчезли дублирующие loaders/copiers, добавлен общий helper. Именованные family entry tables остаются в профильной карте; source inventory не является доказательством scope completeness.


14.12.2026 — delta mapping in generator (full inventory not regenerated): SqlPositionOrderCommand.cs and SqlScopedOrderWrite.cs → .29/.30; SqlSectionOrderCommand.cs → .30/.29; SqlActChargeCommand.cs → .32/.26. These are narrow owned-fixture candidates, not ordinary writer coverage. Historic generated counts above and CSV remain a historical snapshot. [Evidence](S1_SCHEMA32_REVIEW_20261214.md).

## R50.07 — замкнутая сверка исключений, 15.12.2026

Резерв [81b1299a](https://github.com/xBonkx/CsharpGMC/commit/81b1299a8f48226cc0f11c563227f947052b650f). [Генератор](https://github.com/xBonkx/CsharpGMC/commit/78828c988d9c62ee3781832aa91f90211d715e6b): полный CLI-отчёт теперь обязан содержать все reviewed identities в обе стороны; совпадающие JSON/CSV с пропущенным владельцем, duplicate (file, owner) даже с иной строкой и parse error не перезаписывают прежний отчёт. Малые unit fixtures явно отключают только требование присутствия всего реестра, CLI не имеет такого флага; exact evidence/duplicate проверки сохраняются. Прежние X-DEFERRED/X-FALSEPOSITIVE allowlists не расширены. [Расширение существующего Python test](https://github.com/xBonkx/CsharpGMC/commit/a69570986571b43e4678a22fb77673ba07987b40), [source test запуска модулей](https://github.com/xBonkx/CsharpGMC/commit/ea66e7788fa3deac96e0e981f4559fcf3dbad212).

**Полнота именно reviewed исключений:** 842/842 сохранённых строк coverage/compact registry, 66/66 X-DEFERRED (exact file/owner/tables/evidence) + 2/2 X-FALSEPOSITIVE, 0 дубликатов; все девять excluded source blobs побайтно совпадают со срезом прежнего аудита e9f6c130. Дополнительно между e9f6c130 и ea66e778 просмотрены все 119 изменённых C#/XAML/проектных/script файлов src/tools/.github (compare: 207 файлов, ниже лимита 300; 0 удалённых), по явным классам/окнам/feature gates/таблицам/schema locks: совпадения только в двух служебных Python файлах инвентаризации, новых прямых запусков/SQL-ссылок не найдено. Следующие четыре изменённых src файла до 39203437 также проверены, совпадений нет. Это проверка изменений относительно прежнего источника, не новый Roslyn scan и не semantic/reflection graph. По актуальным файлам проверены все штатные launch paths: глобальные PTO/metal commands, object buttons, passport context menu, document AOSR card/menu и guards перед созданием window; local persisted mode не включает отключённые модули. Внутренние окна PTO/metal запускаются только из отложенных owners; самостоятельный MetalLegacyImportPreviewWindow не найден среди штатных constructor calls. Не исключать Letters/Access/Orders.

**Активные зависимости не исключаются:** DeleteObject очищает metal_entries.object_id, object snapshot сохраняет metal_links, restore возвращает их с remap ID. TrashExternalDependencies проверяет семь retained PTO/passport tables, включая исторические записи и JSON object/document/agreements context; shared schema applocks + HOLDLOCK в транзакции остаются в активных capture/restore/forget/contract-discard. Не переносить исключение UI на эти данные, внешние API, ACL или DDL. Context7 /dotnet/wpf — CanExecute участвует в routed input; скрытие команды само по себе не защищает direct handler. Документация текущая; фактическое поведение проверено по исходникам, не WPF runtime.

**Проверки:** 48/48 адресных статических сверок, 68/68 retained exclusions, 9/9 unchanged blobs, 119+4 изменённых файлов; 79/79 изолированных Python сценариев извлечённого main/rule/match с двумя реальными deferred identities, двумя реальными false positives и 64 synthetic identities (включая поочерёдную потерю каждого из 68, повтор, parse error, registry mismatch и сохранение output). Это не полный репозиторный unittest/scan. Критерий обоснования и статической полноты исключений R50.07 закрыт для текущего набора; глобальный свежий Roslyn inventory, полный транзитивный/external граф, внешний Python остаются R50.06, фактическое UI/SQL/admission — R62/R63/R65–76; R50 открыт, повторная сверка при новом owner/изменении reviewed evidence обязательна. SDK/сборка/WPF/live SQL не запускались. Рабочая БД, продуктовые writers, релиз и версия без изменений.

### R50.06 — синтаксические транзитивные кандидаты (15.12.2026, PARTIAL)

- [Сканер](https://github.com/xBonkx/CsharpGMC/commit/b2c4d4ddd5b0a3f3119830f08bc6727ae0a82810), [отчёт](https://github.com/xBonkx/CsharpGMC/commit/e8f481ef35c43bd34252a45494db8ee182bb89fb), [существующие проверки](https://github.com/xBonkx/CsharpGMC/commit/836eb01ac51e9c720a000f93d9b043380177c5f9): прежний Roslyn inventory дополнительно собирает method declarations и вызовы, даже у владельцев без собственной SQL evidence. Reverse traversal от прямых DML/DDL/bulk/nonquery и reviewed CLI seeds до кандидатов: unqualified/this — namespace+type (включая partial), simple receiver — static declaration candidate. Циклы завершаются, generic Execute/Add/Register исключены, несколько подходящих деклараций помечаются Ambiguous. В JSON добавлен `TransitiveCallCandidates` с адресом вызова и одним возможным следующим звеном; прежние Methods/CSV и reviewed exclusions не изменены. Это список для дальнейшей ручной сверки, не автоматическое присвоение W/WR или разрешение записи.
- Context7 /dotnet/roslyn: syntax tree не определяет symbol identity/overload; для точного разрешения требуется SemanticModel.GetSymbolInfo и фактический compilation context. Поэтому совпадение receiver с именем типа не доказательство (shadowing, namespaces, generic arity), не покрыты локальные функции, method groups/delegates, instance chain, сложные qualified/alias calls, XAML bindings, reflection и внешний Python. Не считать непопавший owner read-only.
- 12/12 адресных статических признаков опубликованного main; независимая JS-модель графа дала 6/6 ожидаемых reachable candidates, включая 2 cycle nodes и ambiguous overload, без посторонних типов. Это не выполнение C# self-test. SDK в текущем окружении отсутствует: Roslyn self-test, полный scan/assignment, фактическое разрешение символов и внешний Python source не проверены. Product code, SQL, рабочая БД, версия и релиз не менялись. R50.06 остаётся открыт до полного инвентаря.


### R50.06 — внешний Python-клиент: startup, ORM, служебные входы (15.12.2026, PARTIAL)

Резерв [cb6d49cb](https://github.com/xBonkx/CsharpGMC/commit/cb6d49cb75b3d050f33bef8e603543222966cea2). Вместо предположения об отсутствии внешнего checkout получен отдельный репозиторий [xBonkx/gmcsmeta, фиксированный SHA 4879a30c](https://github.com/xBonkx/gmcsmeta/tree/4879a30cdf026561be89a81ea2be57c939e1a3f9). Recursive tree не усечён: 254 entries, 127 Python blobs в main.py/smeta/tools (включая инструментальные файлы). Адресно получены следующие 52 уникальных исходника, выполнен поиск явных вызовов и ручная проверка общей точки входа. Это не полный AST/semantic scan и не утверждение, что остальные файлы не пишут.

| Граница | Доказанный маршрут / source owners | Требование к S-01 |
|---|---|---|
| Startup штатного Python | [main.py](https://github.com/xBonkx/gmcsmeta/blob/4879a30cdf026561be89a81ea2be57c939e1a3f9/main.py#L84), smeta/startup_mode.py, smeta/ui/main_window.py: configured target → MainWindow → open_sql_server. [sql_server.py](https://github.com/xBonkx/gmcsmeta/blob/4879a30cdf026561be89a81ea2be57c939e1a3f9/smeta/sql_server.py#L33): mssql+pyodbc, SERIALIZABLE, sessionmaker, install_revision_stamp, install_parent_money; точный schema_version. [db.py](https://github.com/xBonkx/gmcsmeta/blob/4879a30cdf026561be89a81ea2be57c939e1a3f9/smeta/db.py#L45): SCHEMA_VERSION=31. | При новом подключении к schema32 штатный Python этого SHA откажет по версии. Это не гарантия для уже открытой сессии, изменённого клиента, raw ODBC, прежней сборки либо иной схемы с неполным footprint. R62.04/R74: проверять отдельно старый клиент, включая ранее открытый, а не только новый запуск. |
| Общая ORM-запись | [sync.py](https://github.com/xBonkx/gmcsmeta/blob/4879a30cdf026561be89a81ea2be57c939e1a3f9/smeta/sync.py#L44): before_flush меняет Meta.rev при новых/dirty/deleted business objects, кроме Meta/Presence; [transactions.py](https://github.com/xBonkx/gmcsmeta/blob/4879a30cdf026561be89a81ea2be57c939e1a3f9/smeta/transactions.py#L9): mssql SERIALIZABLE, UPDLOCK/HOLDLOCK на rev. [ui/common.py](https://github.com/xBonkx/gmcsmeta/blob/4879a30cdf026561be89a81ea2be57c939e1a3f9/smeta/ui/common.py#L82): общий commit(session,parent) вызывает session.commit и rollback при OperationalError. | Прямой поиск SQL literals либо только .commit() пропустит большинство UI writers. before_flush не доказывает покрытие bulk Core execute/raw ODBC; lock_write — отдельный вызов, нельзя считать его универсальным. Старый клиент не имеет штатного scoped admission. |
| Presence и обновление | sync.heartbeat: add/update Presence, delete expired, commit; sync.leave: delete/commit; sync.read_rev и main_window timer. Эти writes специально исключены из revision stamp. | Проверить отдельные права/guard/штатный режим presence и отказ старой уже открытой сессии; неизменный rev сам по себе не доказывает отсутствие записей. |
| КП, материалы, сводная, финансовые статьи | ui/kp_editor.py: _save_cell → lock_write + snapshot; _doc_session/_quick_update commit закрывает read transaction, не считать каждый commit записью; _sync_rest_doc отдельный кандидат. ui/cost_view.py, ui/cost_summary_view.py, ui/smr_view.py: общий commit; save_work/add_row/save_cell/delete_rows. smeta/rate_transfer.py: apply_transfer (lock_write). | R21–28/R54/R55/R63: внешний ORM входит в те же бизнес-таблицы; нельзя переносить старый global baseline или считать read-only commit бизнес writer без проверки. |
| КС и этапы | smeta/acts.py: create_act, delete_act, drop_extra_position; ui/ks_view.py: commit, lock_write в fill_proportional/accept_dates/_toggle_signed. smeta/stages.py: create_stage/set_qty/_drop_stage_position/_parent_money/sync_rest; ui/stage_mode.py: _change, lock_write; ui/stages_dialog.py. | R03–20/R55/R63: legacy parent_money hook и зависимые графы; проверять отказ старого ORM при попытке изменить данные, независимо от штатного UI. |
| Закупки и выдача | smeta/procurement.py: proc_of/supplier_by_name/add_movement/delete_movement/apply_plan; smeta/shipments.py: create/delete_list/fix/unfix/issue_via_list; ui/proc_view.py и ui/ship_view.py вызывают общий commit. | R29–34/R63: запрет обхода включает обычный ORM flush, движения и выдачу; отсутствие SQL literal не является исключением. |
| Структура, импорт и восстановление | smeta/services.py: create_object/save_blocks/transfer_contract/delete_object/delete_contract; importer.py/spec_update.py/ui/import_dialog.py — кандидаты, требуется точный граф применения; smeta/trash.py: delete_sql_document_tree/purge/restore; ui/trash_dialog.py restore/forget; undo.py: snapshot/restore/_apply с lock_write, commit/rollback. | R35–49/R57/R63: не принимать old undo/restore или importer по одному совпавшему имени. Внешний глобальный snapshot не является own inverse. |
| Справочники и вложения | attachments.py add_file/remove/mark_signed, ui/attach_dialog.py mark_signed/unmark_signed/add_files/remove_selected; people.py seed_if_empty/save_list, ui/people_dialog.py _person_changed/_car_changed/_move/_set_active/_delete/import_excel/make_list, ui/orders_dialog.py make; ui/catalog.py _rename/_delete, ui/tags_dialog.py _flush_pending_note/_save/add/delete. | R43/R47/R49/R63: остающиеся shared ORM owners, включая записи без явного lock_write в UI; проверить все business guards независимо от включения C# окон. |
| Металл / старые архивы | metal_warehouse.py migrate/post/add_lot/update_lot с lock_write; metal_migration.py — отдельный кандидат. letters/model.py, passports/model.py, pto/model.py используют локальные SQLite archives; backup.py — SQLite backup. | Не смешивать локальные архивы с dbo writes; не расширять исключение на ORM metal или активные междоменные каскады C#. Это классификация старого Python source, не разрешение использовать SQLite вместо SQL Server. |
| Внешние SQL tools | tools/create_demo_databases.py schema_commands/provision; prepare_sql_release.py migrate/identity/schema checks; sql_pilot_application.py prepare/backup_database/run; sql_pilot_quantity.py save; sql_pilot_write_check.py make_sql_backup/backup_and_restore/check_write; sql_pilot_undo_check.py main; sql_server_pilot.py copy_table/add_constraints/fingerprint/figures; sql_pilot_quantity_smoke.py — отдельно вызов harness. smeta/demo_sql.py и sql_connection_check.py — identity/connection probe. В tree также три tools/migrate_* SQL и test-sql-migration.ps1. | Не запускались. Не выдавать schema/admin и QA сценарии за штатных UI writers или безопасные read-only commands. R62/R74/R77–80: отдельная политика разрешений, миграций, запрет mixed mode. |

Список 52 просмотренных Python blobs (для воспроизводимости): main.py; smeta/{db,sql_server,sync,transactions,startup_mode,demo_sql,undo,acts,procurement,shipments,stages,trash,importer,spec_update,attachments,people,services,rate_transfer,metal_warehouse,metal_migration,backup,sql_connection_check}.py; smeta/{letters,passports,pto}/model.py; smeta/ui/{main_window,kp_editor,ks_view,proc_view,ship_view,stage_mode,stages_dialog,cost_view,cost_summary_view,common,attach_dialog,catalog,people_dialog,orders_dialog,tags_dialog,trash_dialog,import_dialog,smr_view}.py; tools/{create_demo_databases,prepare_sql_release,sql_pilot_application,sql_pilot_quantity,sql_pilot_write_check,sql_pilot_undo_check,sql_server_pilot,sql_pilot_quantity_smoke}.py.

Сопоставление C# main: SqlWriteProtocolSchema.cs blob 83ca02ae содержит server-side business guard (protocol=2, epoch/session/operation/kind, shared protocol admission и operation ownership; отказ 51005); SqlWriteProtocolAdmission.cs blob 79db116d проверяет active tracking, complete guard coverage и manifest. Это источник критерия запрета, не доказательство deployment либо фактических effective permissions. Context7 /microsoftdocs/sql-docs: видимость catalog зависит от разрешений, а внешний клиент действует в контексте SQL principal; индексированной версии 2016 нет, получена текущая документация. Не добавлять доверие по APP имени, Python UI flag или наличию schema_version. Проверки: фиксированный Python tree, адресная статическая выборка 52/127, сверены общие startup/flush/commit, presence и old-client boundary. Не запускались Python app, SDK/Roslyn, полный AST scan, полный C# semantic/external graph, реальные SQL/WPF, старые бинарники и live ACL/triggers; 75 Python blobs и точные динамические/транзитивные входы требуют дальнейшей сверки. R50.06/R50 остаются открыты. Изменения только доказательств, без правок внешнего Python, продуктового кода, рабочей БД, версии, релиза.

### R50.06 — дополнение внешнего Python-инвентаря: оставшиеся 75 файлов (15.12.2026, PARTIAL)

Резерв до начала: `e8dee7ec`. Срез внешнего репозитория `xBonkx/gmcsmeta@4879a30cdf026561be89a81ea2be57c939e1a3f9`: дерево GitHub recursive, 254 записи, truncated=false, 127 Python blobs в main.py/smeta/tools. Предыдущий пакет просмотрел 52 файла; здесь получены все остальные 75, без изменения внешнего репозитория. Итого 127/127 файлов получены и просмотрены на уровне предыдущей ручной и текущей лексической проверки. Это НЕ полный AST/semantic scan, не доказательство отсутствия других writers и не проверка фактических SQL permissions.

Дополнительные обнаруженные маршруты (ссылки на закрепленный срез):

| Источник | Обнаруженная запись / граница | Проверка для S-01 |
| --- | --- | --- |
| [area.py](https://github.com/xBonkx/gmcsmeta/blob/4879a30cdf026561be89a81ea2be57c939e1a3f9/smeta/area.py), [builder.py](https://github.com/xBonkx/gmcsmeta/blob/4879a30cdf026561be89a81ea2be57c939e1a3f9/smeta/builder.py) | collapse/expand, удаление итоговой строки; создание/копирование договоров и систем, добавление, перенос и удаление позиций, справочник, прямой insert ChangeLog, Core delete PriceRecord | Не считать lock_write универсальным барьером; проверять граф и все связанные записи |
| [position_links.py](https://github.com/xBonkx/gmcsmeta/blob/4879a30cdf026561be89a81ea2be57c939e1a3f9/smeta/position_links.py#L15-L18) | Core delete связанных procurement/movements/shipment_lines; guard_issued_positions отдельно | Атомарность и запрет удаления выданного |
| [kp_workflow.py](https://github.com/xBonkx/gmcsmeta/blob/4879a30cdf026561be89a81ea2be57c939e1a3f9/smeta/kp_workflow.py), [kp_clipboard.py](https://github.com/xBonkx/gmcsmeta/blob/4879a30cdf026561be89a81ea2be57c939e1a3f9/smeta/ui/kp_clipboard.py) | set_phase присваивает ORM-поле и пишет лог; paste_rows/flush_batch/replace_rows/_paste_numbers вызывают commit | Учитывать присваивания tracked objects, делегирование и пакетные записи |
| [contract_acts.py](https://github.com/xBonkx/gmcsmeta/blob/4879a30cdf026561be89a81ea2be57c939e1a3f9/smeta/ui/contract_acts.py#L322-L329), cost_totals_view.py | Session.execute(update(Act)) с условиями ID, договора, подписания и старых дат; лог/commit; update_contract из итогов | Не полагаться только на before_flush; проверять bulk/Core DML и конкурентную защиту |
| [summary_excel.py](https://github.com/xBonkx/gmcsmeta/blob/4879a30cdf026561be89a81ea2be57c939e1a3f9/smeta/summary_excel.py#L439-L498), summary_excel_dialog.py, spec_dialogs.py, rate_transfer_dialog.py | apply_excel, каталог/поставщики, flush; импорт, копирование и применение спецификации, перенос расценок, commit | Точная идентификация и защита цен, поставщиков и связанных строк |
| [kp_export.py](https://github.com/xBonkx/gmcsmeta/blob/4879a30cdf026561be89a81ea2be57c939e1a3f9/smeta/ui/kp_export.py#L58-L62) | Экспорт может изменить company_id и commit до формирования файла при проверке прежней организации и состояния документа | Не классифицировать весь экспорт как read-only |
| [request_dialog.py](https://github.com/xBonkx/gmcsmeta/blob/4879a30cdf026561be89a81ea2be57c939e1a3f9/smeta/ui/request_dialog.py#L170-L177) | После экспорта опционально set_proc меняет статус ordered/order_ref; log_change и commit всегда на этом пути | Отделять файловый результат от подтверждения бизнес-записи |
| [object_card.py](https://github.com/xBonkx/gmcsmeta/blob/4879a30cdf026561be89a81ea2be57c939e1a3f9/smeta/pto/object_card.py#L47-L57) | Общий services.update_object/commit, затем отдельная SQLite-запись object_profiles | Два разных хранилища и границы транзакций; отключение C# ПТО не доказывает отсутствие внешней общей записи |
| [metal_register.py](https://github.com/xBonkx/gmcsmeta/blob/4879a30cdf026561be89a81ea2be57c939e1a3f9/smeta/ui/metal_register.py#L332-L346), metal_warehouse.py | Legacy SQLite-dialect upsert Meta, audit/commit, миграция остатков, submit/_write; совместимость такого upsert с SQL Server не доказана | Внешний кандидат, не переносить SQLite-операции автоматически в общий SQL-контур |
| [demo_sql_fixtures.py](https://github.com/xBonkx/gmcsmeta/blob/4879a30cdf026561be89a81ea2be57c939e1a3f9/tools/demo_sql_fixtures.py#L78-L148), sql_pilot_application_check.py, sql_pilot_preview.py | Raw DML/DDL в QA, seed_trash удаляет договор; flush, msdb read, ORM update probe | Отдельная категория QA; не выполнять против рабочей БД |

Отдельно локальные архивы PTO/letters/passports, файловые экспорты и UI-кандидаты не смешиваются с общими SQL writers: отсутствие прямого совпадения в файле не доказывает read-only, возможны вызовы через делегаты; painter.restore и HTML flush не являются DB writes. Context7 SQLAlchemy 2.0: before_flush/mapper events покрывают flush, bulk ORM DML через Session.execute имеет отдельный do_orm_execute (выдача документации 2.0.55). Это подтверждает необходимость серверного контроля, а не только клиентских flush hooks.

75 дополнительно полученных файлов (путь относительно закрепленного дерева):
- smeta/: __init__.py, act_qty.py, area.py, builder.py, compare.py, config.py, document_context.py, errors.py, export_kp.py, export_kp_pos.py, export_ks.py, export_ks_dneprovsky.py, export_ks_dns.py, export_ks_pdf.py, export_ks_r4.py, export_pdf.py, export_proc.py, export_request.py, export_ship.py, export_vor.py, kp_workflow.py, links.py, paste.py, position_links.py, summary_excel.py, xl_image.py, xl_row_height.py, xl_safe.py.
- smeta/letters/: __init__.py, export.py, pdf_document.py, ui.py; smeta/passports/: __init__.py, pdf.py, ui.py; smeta/pto/: __init__.py, cert_ui.py, excel.py, object_card.py, pdf.py, release.py, ui.py, vor.py, vor_ui.py.
- smeta/ui/: __init__.py, about.py, compare_view.py, contract_acts.py, contract_documents.py, cost_totals_view.py, dialogs.py, director_view.py, estimate_tools.py, help.py, history_dialog.py, kp_clipboard.py, kp_columns.py, kp_export.py, kp_table.py, metal_register.py, metal_warehouse.py, object_view.py, proc_dialogs.py, quick_search.py, rate_transfer_dialog.py, replace_dialog.py, request_dialog.py, spec_dialogs.py, summary_excel_dialog.py, theme.py.
- tools/: check_samples.py, demo_sql_fixtures.py, make_icon.py, sql_pilot_application_check.py, sql_pilot_preview.py.

Пакет инвентаризации файлов завершен в указанном ограниченном объеме; R50.06 остается открытым: необходим полный запуск C# Roslyn scanner и семантическая сверка транзитивных путей, проверка старых клиентов и фактических SQL ACL/guards на разрешенном стенде. Сборка, SQL, WPF, QA-скрипты не запускались.

## Неподключённые команды S-01

Срез 729fcf431 от 20.12.2026 по запросу владельца. Проверены условия доступности WPF и переходы из меню в обработчики. Перечислены найденные ограничения. Это не новый TODO и не свидетельство полного обхода всех сочетаний данных, прав и состояний окон. Временное ожидание записи, блокировка подписанного документа и отсутствие прав сами по себе пропусками не считаются. Пути ниже относительно src/GmcSmeta.App.

### Смета, КП и импорт

- «Создать КП из остатка» — MainWindow.DocumentMutation.cs, CanCopyStageRest требует SqlWritesEnabled. Проверка источника остатка в Core ещё не открывает команду.
- «Копия строки» и дублирование выделенных (Ctrl+D), «Превратить в раздел», «Копировать систему», замена выделенных строками из Excel (Ctrl+Shift+V), «Развернуть эту строку м² обратно» — EstimateView.TemporaryView.cs, canWrite → CanAppendImport → CommandWriteCurrent → ActiveEstimateDeleteWriter требует старый режим. 20.12.2026 подключена одна обычная корневая позиция без комплектующих через Ctrl+D и «Копия строки» (`EstimateView.ScopedClipboardRoot.cs`, `DuplicateScopedRootAsync` → `InsertScopedClipboardRootAsync`); массовое дублирование и дублирование с комплектующими остаются legacy-маршрутом и не подключены. 20.12.2026 у недоступных пунктов «Копировать систему…», «Превратить в раздел» и «Дублировать выделенные (N)»/«Копия строки» добавлены подсказки с причиной (блокировка документа, ограничение S-01, сохранение/обновление, выделение) через существующий `ToolTipService.ShowOnDisabled`; доступность, SQL, сохранение и Undo не менялись.
- Ctrl+V — не вставляются несколько строк, дерево с комплектующими и внешняя таблица как новые строки. Есть числовой столбец и одна внутренняя позиция без детей у подходящей обычной строки. EstimateView.Clipboard.cs и EstimateView.ScopedClipboardRoot.cs, CanStartScopedClipboardRoot. 20.12.2026 сообщения и подсказки отказов актуализированы: причины (несколько строк, комплектующие, место вставки, формат буфера) используют прежние проверки доступности; сама доступность не менялась.
- Обе свёртки м² одной группой на всё КП, в том числе только прямоугольных, требуют CanChangeHeader. По системам есть отдельный маршрут, обратное разворачивание через CanExpandOwnScopedArea ограничено собственной операцией. EstimateView.DocumentActions.cs и EstimateView.Header.cs.
- Полное копирование расценок заменено переносом клиентской цены одной строки. Скидка допускается только на итог. EstimateView.DocumentActions.cs и EstimateView.Cells.cs, Discount_Click.
- Перестановка внутри системы не меняет принадлежность строк. Отдельная команда «Перенести в другую систему» существует для поддержанного выделения. EstimateView.ScopedStructure.cs и EstimateView.ScopedPositionTransfer.cs.
- Из номенклатуры в КП можно добавить одну позицию в подходящий раздел. Общий выбор нескольких позиций не подключён. EstimateView.ScopedCatalogInsert.cs.
- Создание объекта вместе с загрузкой Excel недоступно, нужна существующая карточка. Полное обновление существующей сметы по старому маршруту закрыто, есть сравнение и обновление объёмов обычного КП без этапов и связанных документов. MainWindow.ExcelImport.cs, MainWindow.ExcelExistingUpdate.cs, EstimateView.SpecificationUpdate.cs.

### Материалы и Сводная

- «Подставить закуп из справочника (где пусто)» доступно только в старом меню EstimateView.Materials.cs. Заполнение цен работ из справочника — отдельная команда.
- В Сводной назначение поставщика группе ограничено обычным самостоятельным КП и существующими строками закупки, без создания нового имени в группе. Для одной позиции доступно отдельное меню с 729fcf431. EstimateView.CostSummary.Supplier.cs, CaptureScopedSummarySupplierSelection и SubmitScopedSummarySupplierAsync.
- Очистка цен материала через меню относится к одной позиции КП, закуп при факте по счёту не очищается. Групповая очистка цен СМР требует подходящих строк одной системы без закупки. EstimateView.CostSummary.WorkClear.cs. 20.12.2026 добавлена массовая очистка закупочной цены материала в меню «Сводной» для 2–32 обычных корневых позиций одной системы неподписанного КП (та же полная проверка выделения, подтверждение количества, существующий групповой journal proof и собственная отмена/повтор); одиночная очистка и цена клиенту без изменений; факт по счёту, закупка, комплектующие/связанные формы и живая приёмка остаются ограничениями/открыты. 20.12.2026: при выделении нескольких позиций название команд очистки в меню показывает количество выбранных позиций («Очистить закуп СМР (5)», «Очистить розницу СМР (5)», «Очистить закупочную цену материала (5)»), при одной позиции названия прежние; число то же, что в подтверждении.

### Закупки и выдача

- Для складского прихода есть только первый приход, включая частичный. Нет повторной поставки той же позиции. В новом меню движений отсутствуют выдача на объект, возврат с объекта, возврат поставщику и отдельное «Изготовлено → на склад». «Отдать в цех» подключено отдельно. ProcurementPane.Navigation.cs, ProcurementMovementDialog.cs.
- Изменение и удаление движения из истории зависят от CanStartOperation и старого _snapshotCanWrite. ProcurementPane.xaml.cs и ProcurementPane.Loading.cs.
- Импорт контроля оборудования из Excel частичный. После предпросмотра возможна запись допущенного поля с подтверждением (например, номера счёта). Если PrepareOwnedSheetInvoicesAsync не формирует команду, остаётся только просмотр. ProcurementPane.SheetImport.cs, PreviewOwnedProcurementSheetAsync.
- Ведомости выдачи доступны для просмотра и экспорта. Недоступны создание, удаление, изменение номера, даты, получателя и выдавшего, правка количества, «Весь остаток», «Отметить всё, что на складе», «Убрать из ведомости», фиксация и снятие фиксации. ShipmentsPane.Loading.cs и ShipmentsPane.xaml.cs, ApplyShipment.

### Документы, КС и справочники

- В КС-2 переключатель «СМР по системам» подключён: SmrBySystem_Changed → SqlActAdjustmentCommand.BySystem записывает только флаг акта. Подписанный акт, заблокированный договор и ручные суммы по разделам защищены. В неподписанном акте обычной формы «Ещё → Добавить позицию вне сметы…» использует допуск выбранной КС-2 и систему из показанного листа, а не блокировку прежнего режима. Живая приёмка открыта. Для удаления доппозиции в особой финансовой форме нужен полный проверенный состав строк и сумм; сверка остальных случаев с прежней программой не закрыта.
- Копирование варианта ограничено самостоятельным КП. Отдельное архивирование КП со связанными этапами или документами отклоняется. MainWindow.KpCopy.cs и MainWindow.KpArchive.cs.
- Общий маршрут удаления документов в MainWindow.Deletion.cs допускает в S-01 только подходящее пустое ДС. Есть отдельные маршруты корзины, в том числе для КП. В TrashWindow.xaml.cs CanSelectScoped не допускает окончательное удаление парного пустого ДС и дочернего этапа. Не снимать эти защиты без проверки связей.
- Полное редактирование реквизитов договора недоступно. Тег, выбор организации и папки блокируются при readOnly. Есть отдельные допуски для предмета договора и создания первого юридического договора. AgreementCardView.xaml.cs.
- Справочники организаций и номенклатуры открываются для просмотра. Изменение организаций, номенклатуры и цен через эти окна не подключено. WorkspaceReferenceWindows.cs и WorkspaceQueryWindows.cs.
- Общее меню «Письма» показывает заголовки всех доступных активных объектов с колонкой «Объект»; кнопка карточки сохраняет список только своего объекта. Заголовки читаются в одном S‑01 снимке; редактор, отправка и вложения не подключены. MainWindow.Letters.cs, OpenScopedMenuLetterHeaders.

АОСР/ПТО, сертификаты и реестры ПТО, паспорта вентиляции, склад и учёт металла [отложены владельцем](DEFERRED_PTO_METAL_20261201.md). В остаток перехода они не включены.
