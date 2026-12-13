# S-1 — возобновлённая ревизия реализации

13.12.2026 · IN PROGRESS, по прямому указанию владельца продолжать без остановки. Во время паузы origin/main получил297 commits после b3d19430; текущая проверяемая база42b200a9. [План](SQL_CONCURRENCY_TODO_20261213.md). Счётчики остаются34 PARTIAL/20 NOT STARTED/0 CODE READY/0 DONE.

Первый ограниченный проход — сборка и исполнение уже подготовленных candidate protocol checks, затем всех28 изменённых классов Core unit tests между b3d19430 и42b200a9. Это адресная проверка S-1, не полный release suite.

Исправлены реальные blockers: SqlProcurementFieldSql ссылался на ChangeLog без namespace Domain; новые тесты feed/financial snapshot имели неоднозначный target typing одиночного params argument и overloads HashSet у xUnit; два Task-returning вызова проверялись через запрещённый analyzer-ом Assert.Throws вместо ThrowsAsync. Смысл проверок, точные expected values, проверки identity/reused pending snapshot сохранены.

Результат: **314/314 targeted Core PASS** (`artifacts/sql-concurrency/resume-review-unit.log`), **181/181 combined SQL candidate protocol PASS** (`baseline-20261213T113316Z`, `resume-review-protocol.log`). SQL fixture `GmcSmetaPilot_SqlConcur_415b454e5a89`, LocalDB `GmcSqlConcur_c5fb4c4d`: сохранена и остановлена, hosts не менялись. Source report — база42b200a9 плюс один исправленный import; затем unit fixes проверены отдельно. Отрицательные compile attempts не засчитаны PASS. Промежуточный Assert.Same failure возник из-за механической правки самого теста на ToArray; исправлен сохранением исходной reference assertion, итоговый набор полностью PASS.

Проход включает новый scoped FIFO/receipt/feed, purchase/numeric/mixed/procurement/financial/system-transfer/section candidates согласно подключённому harness. Он не означает review всех297 commits и не проверяет все старые пакетные writers. Действующие WPF writers ещё не переведены на новый протокол, схемы31/32 и cutover открыты. Следующий проход — безопасные retained проверки legacy stage/KS/procurement batch и анализ финансовых/структурных инвариантов. Полный suite, релиз и изменение существующей пользовательской БД не выполнялись.
