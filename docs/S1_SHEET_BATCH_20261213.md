# S-1 — пакетный импорт закупочной ведомости и общая проверка DML

13.12.2026 · .27/.28/.34/.37/.38/.40 PARTIAL. Base c950054d + этот patch. Переходная оптимизация действующих legacy writers; meta.rev/Serializable и существующий WPF-вход сохранены. Независимость этого импорта от других документов не заявляется.

## Реализация

- `SqlDmlCount.ExecuteBatch` расширяет существующий общий механизм точного подсчёта: 1–128 distinct SQL-команд, caller-owned connection/transaction, после последнего DML каждой команды явный int @@ROWCOUNT. Читаются все результаты вплоть до NextResult=false; неожиданные/лишние результаты и поздние ошибки отвергаются, исходный CommandText восстанавливается в finally. Helper не владеет очередью, транзакцией, COMMIT или retry. Предшествующий setup разрешён, его count не используется.
- `SetProc`, `AddMovements` и `ApplySheet` используют один механизм. Для всех DML и audit требуется ровно одна строка; зависимость от provider RecordsAffected и NOCOUNT снята. Предел остаётся64 пары row/audit на пакет.
- `ApplySheet` больше не делает отдельные provider-вызовы UPDATE/INSERT и audit на каждую строку. Поиск/создание поставщика находится в том же SQL-команде непосредственно перед соответствующей правкой; последующие строки видят созданного поставщика в прежнем FIFO-порядке. Exact duplicate name даёт ошибку скалярного подзапроса, весь импорт откатывается, произвольный ID не выбирается.
- Preview/PlanSheet, запрет переписывать ручные значения, принадлежность, зависимости движений/актов/ведомостей и единая Serializable транзакция сохранены. Supplier creation и audit откатываются вместе с данными, до SQL COMMIT успех не возвращается. Для этого legacy import локальный scoped Undo и durable unknown-COMMIT journal ещё отсутствуют; WPF уже выполняет запись через Task.Run, при исключении не повторяет её автоматически и требует reload. Это ограничение, не принятая .36/.46.

## Проверки и измерение

- **91/91 procurement SQL PASS**, включая прежние81 и новый Sheet257 mixed create/update, реального одного supplier ID для257 строк, exact manual note (пробелы/регистр), неизменные responsible/buy_name, no-op без нового audit/revision и отказ по stale preview.
- Последняя строка с invoice129 вызывает настоящий SQL storage failure на fixture с nvarchar128 после четырёх уже выполненных provider-пакетов. Полностью откатываются предыдущие строки, созданный в первом пакете supplier, audit и revision. Это проверка отказа, не расширение лимита строки: прежний PlanSheet допускает255, фактическое поле этого fixture128; корректировка соответствия схемы остаётся в .22/.34.
- **16/16 retained legacy SQL PASS**: прежние15 и новый общий count-helper case. При NOCOUNT ON получены точные counts1/0/1; после ошибки51073 в последнем SqlBatchCommand helper не объявляет успех, тексты команд восстановлены; caller rollback возвращает исходные три строки/сумму6.
- **31/31 targeted Core xUnit PASS**: ProcurementWriteIntegrity, ProcurementSheetImport, ProcurementCommandScopeSource, SqlRevisionTraceSource. Старые source assertions обновлены на общий count-helper; SQL-проверки подтверждают фактическое поведение отдельно.
- Общий существующий `F61NetworkSqlTrace` переиспользован в Procurement runner (один linked source, без копии). В успешном Sheet257 save измерены **10 provider commands +1 COMMIT** (`sheet-provider.json`). В том числе5 bounded write batches вместо514 отдельных row/audit ExecuteNonQuery в прежнем source; supplier lookup/create включены в эти batches. Старый тот же сценарий отдельно не измерялся; это count по источнику, не доказанное ускорение p95/UI/сетевых пакетов.

Сборки соответствующих harness успешны; полная suite/релиз/WPF не запускались. Имеющиеся nullable/analyzer warnings не скрывались.

## Артефакты

- `baseline-20261213T125519Z`: procurement.json91 PASS, sheet-provider.json10/1, instance.json; LocalDB `GmcSqlConcur_08383dea`, БД `GmcSmetaPilot_ProcurementCI_f7b86de595`. Общий лог `sheet-batch-provider-final.log`.
- `baseline-20261213T125532Z`: report.json16 PASS; LocalDB `GmcSqlConcur_142411c1`, БД `GmcSmetaPilot_E2E_ca800a380a2f`; лог `sheet-batch-counts-legacy.log`.
- Unit `sheet-batch-unit-2.log`. Все пути внутри artifacts/sql-concurrency; новые fixtures retained/stopped, базы/регистрации/hosts не удалялись и не менялись.

Первые два новых прогона завершились на82 checks до импорта: в test input ошибочно использован неподдерживаемый importer status plan; диагностический прогон показал причину, input исправлен на ordered. Прогон125304 дал90/90, затем добавлен provider trace. Прогон125436 отклонён только из-за исходной оценки budget9 вместо измеренных10 (служебная проверка также входит в trace); budget уточнён, финальный91/91. Все промежуточные БД сохранены/остановлены. Первый unit-прогон28/31 поймал старые assertions о локальном SqlBatch/tuple-list, обновлены на новый общий механизм.

Размеры Core физических строк: SqlDmlCount20→60, SqlServerProcurement873→869, Movements403→399, SheetImport310→311. Крупные классы не растут; helper остаётся внутренним компонентом SQL, не новым writer pipeline. S-1 остаётся39 PARTIAL/15 NOT STARTED; schema31/32, scoped admission всех writers, UI, собственный Undo импорта и SLA открыты.
