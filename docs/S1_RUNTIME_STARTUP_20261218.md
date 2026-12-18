# R62 — штатный запуск S-01 (18.12.2026)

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
