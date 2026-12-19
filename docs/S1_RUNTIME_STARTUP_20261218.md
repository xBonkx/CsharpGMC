# R62 — штатный запуск S-01 (18.12.2026)

Уточнение владельца 19.12.2026: у всех подключённых пользователей полный SQL-доступ; прикладной функционал прав не нужен. Прежние требования restricted Windows/SQL principal, роли и SID allowlist ниже — история, отменены. Runtime, schema28 admission, schema-review, installer и launcher переведены на доверенного пользователя; установщик больше не создаёт SQL accounts/grants. Существующие account/role на стенде автоматически не менялись. Точная установка/epoch, concurrency, receipt/Undo сохранены. [Актуальная реализация и проверки](PERFORMANCE_TODO_20261124.md#tab-perf-20261219--открытие-вкладок-и-модель-полного-sql-доступа).

19.12.2026: по отдельному разрешению владельца выполнены установка в существующую домашнюю тестовую БД схемы 32 и реальный ordinary WPF startup под restricted Windows login. Добавлен отдельный admin installer без расширения fixture gates; обнаруженный unsupported permission исправлен effective USER IMPERSONATE proof. [Точные границы, проверки и способ запуска](S1_HOME_RUNTIME_SETUP_20261219.md). Исторические результаты ниже сохранены; функциональная приёмка №657–659 открыта.

Статус: **CODE DONE / CODE READY, приёмка №657 открыта**; исходный main `02120e51c`. Рабочая БД, права, установка и версия не меняются. Отдельный Pilot не разрабатывается и не запускается.

## Карта старого и нового маршрута до реализации

Legacy: `StartupEntryPoint.Main` → обычный `MainWindow` → `ReadStartupData` → `SqlServerDatabase.Open`/`RequireLegacyWorkspace`; запись через `meta.rev`. Уже имеющийся новый маршрут: `OwnedStartupLease.ReadForLaunchAsync` → `App(lease)` → `MainWindow(lease)` → общий scoped owner/FIFO/executor/journal/readback/Undo. Расчёты и DML адаптеров не меняются.

Разрыв: новый маршрут допускает только nonce-owned LocalDB, `RequireOwnedFixtureTarget`/`OwnedFixturePredicate`; диагностика прав не является штатным admission. Поэтому R62.01/.06 в 1000+ описывают только прежнюю тестовую границу. Требуется штатный режим с отдельной проверкой deployment/principal, без ослабления fixture gate и без legacy fallback.

## План реализации и проверки

- [x] Явный `--s01-runtime <deployment N> <epoch N>` до WPF, одна неизменяемая привязка процесса. Ошибочные зарезервированные аргументы завершают запуск.
- [x] Общая retained startup lease и навигационный Snapshot; обычный профиль программы, существующие owned owner/очередь/Undo. Повторные соединения проверяют тот же endpoint, deployment, principal contract и поколение.
- [x] SQL contract для штатного ограниченного principal: exact deployment/database/server, approved SID, effective DB/server privileges, отсутствие обходного EXECUTE/имперсонации и защиты протокола. Подготовить только SQL-шаблон настройки; не выполнять DDL/GRANT.
- [x] Существующие business guards и protocol barrier запрещают старый DML; ALTER/TRUNCATE/bulk bypass закрыты restricted rights. Администратор SQL остаётся доверенным установщиком, не клиентом приложения.
- [x] Адресные no-SQL тесты селектора, pinning, admission/guard/permission templates, runtime integration; Release App.Checks. Полный suite и живые SQL/WPF/старые EXE/два клиента — отдельная приёмка, не объявлять выполненными.
- [x] Обновить канонический TODO, CURRENT_TASK, CHANGELOG, MASTER_TODO, MAP и DEVELOPMENT_PATTERNS; commit/push main после сверки результата.

Контроль review: ошибочные/смешанные args; подмена каталога или security options; смена epoch после reconnect; скрытые метаданные/NULL прав; elevated login, EXECUTE AS, column UPDATE, bulk без triggers. Для записи после неизвестного COMMIT сохранить существующий поиск terminal receipt до проверки живого нового поколения.

## Результат и соответствие критериям

Реализация — [d712bc360](https://github.com/xBonkx/CsharpGMC/commit/d712bc36037d098445fa1dc15359694f19ba7886), база main `02120e51c5cb86eef82433949bdb626dd41e5c62`. Получатель — основной агент чата владельца; известного отсутствующего кода в пределах R62 не оставлено. Общая готовность S-01/рабочего внедрения не заявляется.

| Критерий | Реализация и сохранённый маршрут |
|---|---|
| R62.01 — штатный выбор | `StartupEntryPoint.Main` выбирает `--s01-runtime <deployment N> <epoch N>` до App/WPF; `App.OnStartup` повторно проверяет selector/lease. Это тот же обычный EXE, обычный профиль, `DemoMode.Active=false`. Зарезервированные ошибочные/смешанные аргументы не входят в legacy. |
| R62.02 — версия/footprint | Переиспользованы RuntimeEnvironmentPredicate (SQL Server ≥2016, compatibility ≥130, Snapshot), Fixture32SchemaPredicate, точный manifest, guard/CT proof. Новые runtime tables включены в legacy footprint; они не бизнес-таблицы и недоступны на запись runtime principal. |
| R62.03 — principal | `SqlRuntimeSecurity.IdentityPredicate` связывает exact deployment/database/server с approved login SID и user SID; PermissionsPredicate включает существующие DB/server effective screens плюс запрет обходных user modules/имперсонации и права всех нужных таблиц. NULL/unknown — отказ. Dedicated mapped SQL/Windows user поддержан; групповая identity сама по себе не доказывает личный SID. |
| R62.04 — старые клиенты | Прежний GuardDdl отказывает без protocol context, shared barrier и operation ownership. Restricted runtime не имеет ALTER/TRUNCATE/bulk bypass и DML к policy/guard metadata; direct business bulk сохраняет FireTriggers. `DeploymentSql` готовит object grants без широкого DML/ALTER/CONTROL/EXECUTE. Sysadmin/db_owner — доверенные операторы, не поддержанные identities клиентов. |
| R62.05 — смешанный режим | Общий shared/exclusive protocol barrier прежний; шаблон роли требует caller transaction и exclusive barrier. Фактическое развёртывание/quiesce отдельных старых административных identities — приёмка и отдельное разрешение; клиент не устанавливает протокол. |
| R62.06 — reconnect/recovery | Общие RequireScopedPilot/RequireOwnedFixtureTarget/RequireOwnedFixture dispatch закрепляют runtime target/deployment. Same exact target comparator, pooling/reconnect/enlist/MARS policy, cursor epoch/begin/table/floor. ReadCommitted terminal lookup использует provenance/principal identity без live epoch; Snapshot и missing-operation/fence требуют живой полный contract. Legacy opener/guards и fixture installer/freeze отвергаются до SQL. |

Новый `LaunchBinding` использует прежний `OwnedSessionBinding.ComparableTarget`/`RequireTargetMatch`; сравнение не переписано. Startup Snapshot/проекция/COMMIT/handoff выделены в общий `ReadRetainedLaunchAsync`, а не скопированы. Нет новой очереди, калькулятора, DML адаптера, COMMIT или формата квитанции. Исторические названия owned/fixture у общего внутреннего фасада сохранены ради совместимости callers; runtime proof является отдельным SQL contract, а не переименованием LocalDB provenance.

## Подготовленный SQL contract и границы

[evidence/S01_R62_RUNTIME_RIGHTS_20261218.sql](evidence/S01_R62_RUNTIME_RIGHTS_20261218.sql) сгенерирован из `SqlRuntimeSecurity.DeploymentSql`, не выполнялся. Он требует уже установленного reviewed schema32 protocol/CT journal/guards, отдельной административной транзакции и явных параметров deployment/epoch/login/user. Не создаёт логины и секреты, не меняет schema version/adapter enablement, не делает COMMIT и не исправляет неизвестные существующие роли. Фактическая миграция и выбор/ограничение всех office identities остаются отдельно разрешаемым внедрением; запуск не выполняет DDL/GRANT/REVOKE.

Роль выдаёт объектные SELECT/VIEW CHANGE TRACKING, DML только бизнес-таблицам и INSERT только журналу; policy/manifest/runtime tables остаются read-only. Готовность допуска доказывается effective permissions каждого реального клиента, а не одним наличием роли. Ранее выданные elevated права дают отказ нового запуска: их нельзя скрыть membership новой роли. Не использовать административные credentials для старого EXE/Python; SQL-администратор технически может отключить любую DB-защиту. Подделка протокола человеком с допущенными runtime credentials не объявляется криптографически исключённой: сохраняется прежняя доверительная модель адаптеров. Для неподдержанного/повреждённого допуска показывается обычное сообщение без SQL-текста и секретов, без legacy retry.

Runtime требует прямого read-write подключения к user DB с проверяемым TLS, без attach/failover/MARS/ambient transaction и LocalDB fixture; TLS соответствует прежней сетевой политике приложения. Штатный Cutover catalog допускается только выбранным runtime и SQL contract; fixture gate по-прежнему отказывает. `S01StrictTest` остаётся отдельной fixture-only диагностической сборкой, её режим не расширен.

## Фактически выполнено

- Core Release: 9 предупреждений, 0 ошибок; итоговый App.Checks Release: 92 предупреждения, 0 ошибок. Это сборки, не запуск общего WPF-набора.
- 247/247 адресных xUnit, 0 skipped: SqlRuntimeAdmissionTests, SqlWriteClientAdmissionTests, OwnedWorkspaceStartupProbeSourceTests, SqlSchema32NoteAdmissionTests, SqlWriteSchemaReviewTests, EagerWorkspaceStartupSourceTests; два явно названных исходных случая исключены ниже.
- `App.Checks --s01-runtime-admission-contract`: 25/25 PASS отдельным фоновым процессом. Выбран только process contract: реальный runtime flag, обычный профиль, immutable target/epoch/cursor, отказ legacy opener и fixture admin, dynamic writer binding. SQL соединения/запросы и WPF Application не создавались; тестовый endpoint `.invalid` не открывался.
- TSql130Parser из уже установленного ScriptDom 180.154.0: 6/6 фрагментов без синтаксических ошибок (deployment, identity, permissions, active deployment, combined admission, actual missing-operation command). Это SQL Server 2016 grammar, не проверка SQL Server execution/permissions/plans. Новые NuGet зависимости не добавлялись.
- `git diff --check` PASS. Проверены единственность R62, перенос его истории/детей в №657 и отсутствие конфликтных маркеров.

В исходном main `02120e51c` отдельно фактически воспроизведены два прежних сбоя: `LogicalNumericGroupRequiresExplicitIdentityAndBoundsBeforeSql` (ожидание 33, фактически 10002) и `FinancialCaptureRejectsOrdinaryTargetsBeforeNetwork` (ожидание синхронного throw в async маршруте). Для этого использован чистый `git archive` исходников во временном каталоге, запущены только эти два теста. Они не изменены и не засчитаны. Затронутая source-проверка `OwnedProcessReusesIsolatedProfileAndRefusesLegacySqlOpener` обновлена под общий comparator и отдельный runtime/DEMO flag и прошла. Первое выполнение новых тестов остановилось на неверной синхронной xUnit lambda; исправлена на Action с `_ =`, итоговая компиляция/выполнение успешны.

Context7 `/microsoftdocs/sql-docs` использован для permissions/ownership и VIEW CHANGE TRACKING; отдельной индексированной версии 2016 нет, возвращена текущая официальная документация. SQL grammar дополнительно проверена TSql130Parser; фактическая среда проекта .NET 10 / Microsoft.Data.SqlClient 6.1.7 не менялась.

## Что ещё не принято

Не запускались live SQL, штатный WPF, старые EXE/Python, два клиента, raw/bulk/TRUNCATE под реальными identities, физический reconnect/COMMIT faults, runtime ACL/DDL и paired latency/locks/memory. Полный suite отложен до отдельно разрешённого релиза. R72.03/R74.05/R75.01–.04 сохраняют фактические критерии, но эта задача не разрабатывает/не запускает отдельный Pilot (актуальное указание 18.12 07:08). Существующие writer-задачи R21/R53–R60/R63 не объявлены готовыми за счёт R62.

## Размеры и документация

`SqlServerWorkspace.cs` 1419→1424: только dispatch существующего общего допуска, без новой ответственности; `App.Checks/Program.cs` 1487→1488: одна ветка на отдельный no-SQL checker. Независимая логика вынесена в `SqlRuntimeAdmission.cs` (153), `SqlRuntimeSecurity.cs` (117), `S01RuntimeAdmissionChecks.cs` (65); unit regression — 215 строк. Новых файлов >1000 и новых исключений >4000 нет. Точные additions/deletions по приложениям/тестам/документации и финальный SHA — в доказательстве передачи.

Повторяемые решения сохранены в [DEVELOPMENT_PATTERNS.md](DEVELOPMENT_PATTERNS.md); модули — [MAP.md](MAP.md). v1.35.31, **не опубликовано и не установлено**, рабочая БД не открывалась/не копировалась и не менялась.


## R63 — №2 P0, CODE READY 18.12.2026

Исходный №044 → приёмка №658. Свежий main `48107e9b464a0471d8b35cca39b598bf6f4d968d`. Владелец прямо назначил R63 этому чату; среди текущих локальных чатов других активных исполнителей проекта не найдено, активных чужих claims R63 нет. Изменены только документы; код, версия v1.35.31 и установка прежние.

### Карта соответствия и закрытие остатка

Legacy UI/CLI → `SqlServerDatabase.Open/OpenAsync`, `SqlWriteClientAdmission.ReadLegacyRevision/LockLegacyRevision/RequireLegacyWriteAdmission` → прежние DML/расчёты/Undo. В новом shell `RequireLegacyProcess` отказывает до SQL; старый процесс без shell проверяет отсутствие даже частичного footprint. Writer держит прежний Shared protocol applock в caller transaction до COMMIT; installer требует Exclusive. Independent technical stores используют тот же admission, без добавления meta.rev. Прямые CLI cleanup/restore и первичные чтения защищены коммитами `49e11099`, `ed0e5c9f`, `d857da47`.

Новый штатный маршрут: `StartupEntryPoint` → `OwnedStartupLease.ReadForLaunchAsync` → `SqlRuntimeAdmission` → тот же shell/FIFO/executor/journal/readback/own inverse. Прежний остаток R63.07: DB/server privilege predicates были диагностикой, внешний старый EXE/Python не обязан вызывать C# helper. В `d712bc36037d098445fa1dc15359694f19ba7886` R62 подключил `SqlRuntimeSecurity.IdentityPredicate/PermissionsPredicate` к обязательному `SqlRuntimeAdmission.IdentityPredicate` и полному admission/fence. Проверены exact deployment/SID, effective DB/server/column/module права и неизвестные значения; это устраняет известный кодовый остаток, новый writer не нужен.

`SqlWriteProtocolSchema.GuardDdl` проверяет protocol/epoch/session/operation/kind, enabled adapter, Shared protocol и Exclusive operation ownership; терминальный operation повторно не используется. Restricted principal не может ALTER/CONTROL/TRUNCATE, отключить guards или выполнить bulk без triggers. Для direct people bulk используется FireTriggers; Excel bulk пишет staging. Доверенный SQL administrator технически может отключать защиту: это граница модели, а не поддержанный клиент. Фактическое ограничение всех офисных identities и остановка ранее открытых административных клиентов — отдельное внедрение, не выполнено. Произвольная злонамеренная подделка протокола с разрешёнными credentials не объявляется исключённой.

R63.01/.02/.03/.04/.05/.06/.08 уже реализованы (история №1143–1147/1150/1153 сохранена в каноническом TODO); текущая сверка общего admission и source regressions подтверждает их разделение протоколов. R63 не включает реализацию ещё не подключённых бизнес-writers других R-ID: они остаются закрыты admission, обход к legacy отсутствует. Это не готовность S-01 целиком. Известного отсутствующего кода в критерии R63 не найдено; прежние PARTIAL заявления о незавершённых R62.03/.04 исторические.

### Фактические проверки и остаток приёмки

227/227 адресных xUnit, 0 failed/0 skipped: SqlRuntimeAdmissionTests, SqlWriteClientAdmissionTests, OwnedWorkspaceStartupProbeSourceTests, ReferenceWriteSafetyTests, SqlWriteSchemaReviewTests, ScopedExportSourceTests, PeopleWorkspaceSourceTests. Release Core и Core.Tests собраны как часть dotnet test, без ошибок, с существующими предупреждениями. Две ранее доказанные исходные ошибки FinancialCaptureRejectsOrdinaryTargetsBeforeNetwork и LogicalNumericGroupRequiresExplicitIdentityAndBoundsBeforeSql явно исключены, успешными не считаются (baseline evidence R62). Отдельная App/WPF сборка для изменения документации не выполнялась.

Context7 `/microsoftdocs/sql-docs`: transaction applock освобождается при COMMIT/rollback; bulk в таблицу с triggers без FIRE_TRIGGERS требует ALTER. Индекса SQL2016 нет, выдана текущая документация; это не runtime-проверка SQL2016. Источники: [bulk permissions](https://learn.microsoft.com/en-us/sql/t-sql/statements/bulk-insert-transact-sql#permissions), [applock](https://learn.microsoft.com/en-us/sql/relational-databases/system-stored-procedures/sp-getapplock-transact-sql).

Приёмка основным агентом: реальные SQL ACL/guards, старые EXE/Python/CLI и raw DML/bulk, два клиента, установка/частичный footprint/reconnect/cutover и сохранение ввода в живом WPF. Связанные общие кампании R50.06/R74.05/R75 остаются в 300+ без дублирования. Живые SQL/WPF, Pilot, рабочая БД, DDL/GRANT/REVOKE и нагрузка не запускались. Полный прогон отложен до отдельно разрешённого релиза; релиз/повышение версии/переключение не разрешены и не выполнялись.

При отправке интегрирован main `bc872eb4bad79746b5e61822a5f1a35fecbf3171`: адресная delta касается numeric post-journal proof R57.01, не меняет пять закреплённых admission/security файлов; их SHA256 сохранены в JSON. Чужие изменения и обе записи сохранены. Повторный запуск тех же тестов не требовался.
