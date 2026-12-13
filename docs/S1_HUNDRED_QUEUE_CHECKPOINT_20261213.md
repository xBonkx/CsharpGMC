# S-1 — checkpoint перед сжатием чата

13.12.2026 · ПАУЗА по прямому указанию владельца. [План](SQL_CONCURRENCY_TODO_20261213.md):54 уникальные строки,37 PARTIAL/17 NOT STARTED/0 CODE READY/0 DONE.

Последний законченный этап: SqlHundredEditQueueChecks использует существующие ContractCellSaveQueue/OrderedWriteGate/SqlWriteQueueMode и реальные note/numeric key adapters.100 mixed commands заранее резервируются в FIFO; foreign edit после frozen originals вызывает1 isolated conflict и1 unsent overlapping input, остальные98 команд получают ACK в исходном порядке. Проверены exact immutable input identity каждого результата,99 реально отправленных operation IDs, окончательные note/purchase_price всех50 строк и запрет новых submissions до readback. Затем явный authoritative reload позволяет новый input/новый burst; inverse собственной подтверждённой note через тот же FIFO сохраняет позднее изменённую цену той же строки. Это не UI paste/import и не автоматическое SQL batch merging.

187/187 combined protocol SQL PASS (185 прежних +2 actual FIFO cases). Артефакты: `artifacts/sql-concurrency/baseline-20261213T115836Z/baseline.json`, `hundred-mixed-queue.log`; LocalDB `GmcSqlConcur_8c041d8e`, DB `GmcSmetaPilot_SqlConcur_0ace20095dee`, base030adac8 + этот patch. Fixture retained/stopped, hosts untouched, полный suite не запускался. Новый test component меньше150 строк; runtime queue/writer в этом этапе не менялся.

## Что сделано после предыдущей паузы

- d30aa879: fresh main42b200a9, исправлены compile blockers procurement writer/new tests;314/314 targeted unit и181/181 protocol SQL PASS. [Ревизия](S1_RESUME_REVIEW_20261213.md).
-69ebb05d: реальный NOCOUNT regression старых batched writers — общий SqlDmlCount с явным @@ROWCOUNT, прежние exact guards сохранены.15/15 retained legacy SQL cases,314/314 targeted и223/223 source/policy tests PASS (unit наборы пересекаются, не суммировать). [Доказательства](S1_LEGACY_DML_COUNT_REVIEW_20261213.md).
- f96131f7:81/81 procurement/shipment SQL checks на общей PilotSchema, standalone obsolete schema удалена; retained mode без DROP. [Отчёт](S1_PROCUREMENT_BATCH_REVIEW_20261213.md).
-030adac8: два отдельных dotnet процесса; different docs/rows/independent fields peer ACK до release parent, same-cell precise conflict.185/185 SQL PASS. [Отчёт](S1_SEPARATE_PROCESS_20261213.md).

## Остаток и условия продолжения

Проверка всех297 commits, полученных после первой паузы, не завершена. Рабочие WPF writers не переключены на scoped protocol; универсальная матрица writers (.03), схемы31/32/ownership, миграция/permissions/rollback, фактические две WPF-сессии/сеть и performance budgets остаются открыты. Существующие legacy оптимизации сохраняют meta.rev; новые ограниченные handlers требуют отдельного admitted fixture. Не объявлять весь S-1 готовым по этим тестам.

Далее разумно проверить unknown-COMMIT recovery через actual FIFO + durable journal (предыдущий единичный SQL journal и unit policy не заменяют всю цепочку), затем конечную матрицу coverage и границы UI/schema integration. Это предлагаемый следующий этап, ещё не реализован. Не возобновлять до команды владельца.

Рабочий checkout: `C:/Users/user/Documents/ChatGPT/GMC-vent/CsharpGMC`, detached HEAD свежего main. Каждый завершённый commit отправляется HEAD:main без force. На ПК только тестовая БД; все проверки делались на свежих owned LocalDB, которые сохраняются и останавливаются; DB deletion/hosts mutations запрещены. Не использовать default CI DROP paths. Полный suite только для отдельно разрешённого релиза. Один агент, subagents не запускать. Чужой untracked `tools/f61-lab/.packages/` сохранить, не stage/delete. Serena session9a05b099 активирован на этом проекте; initial manual уже читался.
