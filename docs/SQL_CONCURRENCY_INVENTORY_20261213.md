# SQL-CONCUR-01.01–.03 — первый инвентарь и проверенная часть зависимостей

13.12.2026 · PARTIAL. Исходники src/tools на базе `c887641e`; текущая новая утилита исключена из собственного прохода. [План](SQL_CONCURRENCY_TODO_20261213.md), [команды и ограничения анализа](../tools/sql-concurrency/README.md), [компактный реестр кандидатов](SQL_CONCURRENCY_CANDIDATES_20261213.csv). Полный JSON доступен после воспроизводимого запуска в artifacts/sql-concurrency/inventory.json, в Git не включён.

## Выполненный проход

| Показатель | Факт |
|---|---|
| Разобранные C#-файлы src/tools | 751 |
| Методы/конструкторы/локальные функции и другие владельцы SQL-признаков | 661 в 156 файлах; это кандидаты, не число действующих writers |
| Владельцы с ExecuteNonQuery | 220; транзитивные helpers отдельно не разрешены |
| Владельцы с ExecuteScalar/Reader | 502; включает чтения и возможные записи через OUTPUT |
| Владельцы с bulk API | 8 |
| Владельцы с BeginTransaction | 179; read-only транзакции ещё не исключены |
| Владельцы с явными вызовами revision helpers | 141 |
| Владельцы с raw meta/rev/UPDLOCK в одной SQL-строке | 9; склейка строк/прочие wrappers требуют сверки |
| Скриптовые кандидаты | 10, классификация ниже |
| Ошибки C# parse | 0 |
| Неактивные #if-участки | 2; вручную просмотрены: StartupTrace — debug/release marker, RemoteSqlBench — строка BuildConfiguration; SQL-вызовов внутри нет |
| Проверки утилиты | 19/19 PASS, отдельная сборка утилиты успешна |
| Детерминизм | Два прохода на неизменном дереве: SHA256 JSON `F20E8E7A94815CC191B6E54E028BC278010B83BC4932EB79106CD9DD89154D98`, содержимое совпало |

Группы пересекаются: суммы по видам API не складывать в число writers. Path hints: 532 application-review, 12 cli-review, 66 deferred-name-hint-review, 51 tool-review. Эти категории не доказывают runtime reachability. CSV сохраняет каждый найденный owner с file/line/signature и evidence; ручной анализ должен привязывать к нему wrappers и фактические входы.

## Скрипты: начальная классификация, без выполнения

| Источник | Наблюдение | Дальнейшая проверка |
|---|---|---|
| schema_reference.sql | Справочная схема, не операция пользовательского сохранения | Проверить реальные constraints/indexes при проектировании, не выполнять reference schema |
| tools/sql-migrations/migrate_discount_v29.sql, migrate_ks_discount_v31.sql, migrate_ks_sections_v30.sql | Явные технические миграции | Включить в матрицу совместимости схемы/старого клиента; не запускать автоматически |
| tools/sql-migrations/proposals/agreements/expand_v32.sql, rollback_empty_v32.sql | Проекты расширения/отката схемы | Не считать принятыми миграциями; сверить фактическую схему только на разрешённом Pilot |
| tools/local-qa/Invoke-LocalAcceptance.ps1:193–200 | В найденном участке sqlcmd выполняет SELECT @@SERVERNAME/DB_NAME; это read-only identity check | Не считать writer по одному упоминанию sqlcmd; остальные вызовы инструментов разбирать по call graph |
| tools/local-qa/python_baseline.py | pyodbc и заявленный read-only reference producer | Проверить SQL guard/дальнейшие вызовы до исключения из внешних клиентов |
| tools/local-qa/test_legacy_storage_inventory.py | Найден CREATE TABLE внутри тестовой строки | Само совпадение не является SQL writer |
| tools/local-qa/test_python_baseline.py | Тестовые примеры baseline producer | Сверить fixture/guard; не относить к продуктовому writer по строковому поиску |

## Проверенная цепочка обычной ячейки

Это конечный первый участок ручного анализа, не готовая матрица всех 661 кандидатов.

- UI: [EstimateView.QueueSave.cs](../src/GmcSmeta.App/EstimateView.QueueSave.cs), WriteCellOnBackgroundAsync → WriteCellUnderLock → SaveCell. Работа на background writer; исходный `_cellWriteBaseline` отделён от подтверждённого `_cellCommittedImage`. Результат и Undo-квитанции возвращаются только после SaveCell.
- FIFO: [ContractCellSaveQueue](../src/GmcSmeta.Core/Db/ContractCellSaveQueue.cs), [OrderedWriteGate](../src/GmcSmeta.Core/Db/OrderedWriteGate.cs); ContractSqlWriteLock — локальный semaphore по серверу/БД/договору. Это внутрипроцессный порядок, не защита от другого SQL-клиента. Не удалять его без проверки всей очереди.
- SQL: [SaveCell/SaveCellCore](../src/GmcSmeta.Core/Db/SqlServerDatabase.cs) — ValidateCellInput → RequirePilotDatabase → SERIALIZABLE → meta.rev UPDLOCK/HOLDLOCK → FreshImage/CheckCellBaseline → SaveCellCore → bump rev → receipt → COMMIT. При no-op запись данных/rev не выполняется; COMMIT остаётся.
- Baseline: [ReadCellWriteBaseline](../src/GmcSmeta.Core/Db/SqlServerDatabase.CellConcurrency.cs), [SnapshotQueries/SnapshotCore](../src/GmcSmeta.Core/Db/SqlServerUndo.cs). До изменения может читаться полный документ; доказанно fenced image иногда переиспользуется. ReadCellReceiptBaseline пробует узкую проекцию и при неизвестной форме возвращается к полному baseline.
- CAS: [CellWriteBaseline.Conflict/SameDependencies](../src/GmcSmeta.Core/Db/CellWriteBaseline.cs) — своя ячейка, identity name/unit/catalog, Context и широкие зависимости документа; независимые редактируемые поля исключаются из части общего сравнения. Продолжение очереди после isolated conflict дополнительно проверяет SQL-зависимости.

### Начальная матрица по ветвям SaveCell

Общее для всех строк: точный positionId и expectedContractId; исходный CellWriteBaseline при поддерживаемом поле, иначе строгая глобальная ревизия. В текущей транзакции проверяются принадлежность, object archived, stage_rest, KP archive и c.locked (purchase_price имеет существующее исключение). Права/контекст могут дополнительно проверяться baseline; полная матрица permissions ещё не завершена. Все изменяющие ветви пишут change_log и meta.rev и готовят receipt до COMMIT.

| Путь | Прямые изменения и дополнительные зависимости | Undo/refresh/очередь | Целевые подзадачи и открытые проверки |
|---|---|---|---|
| note | positions.note; в просмотренной ветви нет catalog/area/act propagation | Собственная before/after-квитанция, isolated conflict continuation с дополнительной проверкой зависимостей; projection либо full fallback | .23, .36, .40, .42: первый простой образец. Отдельно доказать сохранность параллельной цены/примечания одной строки |
| purchase_price | positions.purchase_price и общий JSON formulas; формулу менять только на основании текущего согласованного состояния | Тот же receipt, возможна узкая проекция; original baseline не подменять after другой правки | .23/.24, .36, .42: разные поля не должны затирать общий JSON формул |
| price | positions.price/formulas; act_lines.price только unsigned acts; RefreshLinkedPrices по этапам/связанным документам | Возможен полный readback, зависимости helper ещё не раскрыты до конечных таблиц | .23, .31, .32: требуется транзитивный разбор RefreshLinkedPrices, нельзя объявить запись независимой по одному positions.id |
| work_price | positions.work_price/formulas, unsigned act_lines.work_price, TouchedUnsignedActs + SyncActWork | Общие квитанции/очередь; проверить связанный пересчёт КС | .23, .32: раскрыть SyncActWork и фактические цели пересчёта |
| qty | positions.qty/formulas, RefreshAreaParent | Проверить влияние на родителей/производные значения и корректную selective отмену | .23, .29: отдельный разбор area parent и групп |
| name/unit | positions.name/unit/catalog_item_id, lookup/insert catalog_items, RefreshAreaParent; identity меняется | Не входит в SupportsQueueContinuation, не выдавать за независимое текстовое поле | .23, .29, .33: защита общего catalog key и identity/area зависимостей |
| area_manual/basis | SaveCell сразу делегирует SaveSpecialCell | Этот writer ещё не разобран до полной цепочки | .23: отдельная обязательная строка охвата, не считать covered обычным SaveCell |

Общий before-контекст шире целевой ячейки: contract, systems, positions, procurement, movements, acts/act_lines, shipment_lines, smr_costs, spec_revisions, stage_context; плюс objects, tags, companies, suppliers, производные документы/этапы, внешние act_lines, fixed issuance/shipments и архивный meta-key. Это доказательство ширины **нынешнего** read/compare scope, не требование держать все эти данные заблокированными в целевом протоколе. Исключать зависимости можно только после предметного доказательства для конкретного поля.

Следствие: удаления LockRevision недостаточно. Полные SERIALIZABLE-чтения, общий formulas JSON, ключ каталога, связанные КС/этапы и клиентская история могут сохранить блокировки или нарушить корректность. Следующие .09–.13/.19 должны определить точные области, согласованные чтения и квитанции; этот блок поведения writers не меняет.

## Остаток и следующая конечная часть

- .01 PARTIAL: автоматический реестр готов, но требуется связать wrappers с sinks, исключить чистые чтения, проверить supported entry points/CLI/tools и известные внешние клиенты. Отсутствие runtime external discovery не выдаётся за отсутствие внешних writers.
- .02 PARTIAL: разобрана цепочка SaveCell и перечислены конкретные незавершённые helper-зависимости выше; остальные семейства ещё не разобраны.
- .03 NOT STARTED: полного конечного распределения каждой действующей операции по .23–.36 ещё нет. Частичные назначения в таблице не означают готовую матрицу охвата.
- Следующий участок: раскрыть SaveSpecialCell, RefreshAreaParent, RefreshLinkedPrices, SyncActWork; дописать для семейства ячеек точные таблицы/поля/права, затем сопоставить все entry points этого семейства и существующие unit/SQL/WPF cases. Это ограниченный результат, а не общая бесконечная «доработка инвентаря».
- Доказательство отключения отложенных модулей: [WorkspaceModules](../src/GmcSmeta.App/WorkspaceModules.cs) возвращает false для ПТО/паспортов/металла; все отдельные входы Core/CLI требуют дальнейшей сверки. Не включать эти модули ради охвата.

Изменены только инструмент анализа и документация; продуктовый writer, схема, рабочие данные и релиз не менялись. SQL/WPF и измерения скорости приложения не проводились; полный прогон отложен до отдельно разрешённого релиза. Ускорение этим блоком не заявляется.

## Продолжение .02/.04 — 13.12.2026

Отдельно просмотрены SaveSpecialCell, RefreshAreaParent, TouchedUnsignedActs/SyncActWork, RefreshLinkedPrices, RefreshMoney, RefreshSystemMoney и MaterialsOf. Уточнения текущего scope:

- area_manual/basis: RequireDocumentBaseline и DocumentWriteReceipt; positions.area_manual либо basis, signed/archive/stage_rest, form/tag rules и summary-row eligibility. area_manual дополнительно запускает area parent.
- Area parent читает parent_id/extra_json/qty и всех children name/unit/qty/area_manual; проверяет signed acts, fixed shipments, recorded issues, assigned stages. Меняет summary positions.qty и change_log. Это реальная общая зависимость соседних строк, не повод блокировать весь договор.
- work_price: unsigned act_lines и acts.smr_amount при режиме pos; сумма считается по всем строкам затронутого акта с прежним PythonRound. TouchedUnsignedActs ограничивает список актов договором; общий акт требует согласованного пересчёта.
- price: RefreshLinkedPrices обновляет positions.price в допустимых этапах и unsigned act_lines.price, затем RefreshMoney пересчитывает contracts.smr_amount/transport_amount/pnr_amount по material share. В systems-режиме дополнительно меняется systems.smr_amount; materials читаются по корневым in-KP позициям и tag round_rows. Следовательно, независимость цены определяется также производными этапами и денежными итогами.

Это завершает перечисленный первый просмотр helpers, но не закрывает полную матрицу .02: нужны точные области поддерживаемых structural/permission writers и входы всех семейств. .04 теперь имеет [фактический локальный SQL baseline](SQL_CONCURRENCY_BASELINE_20261213.md); первоначальное утверждение выше об отсутствии SQL относится только к первому инвентаризационному блоку. WPF и ускорение по-прежнему не заявляются.
