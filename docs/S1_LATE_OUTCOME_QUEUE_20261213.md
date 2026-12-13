# S-1.15/.39/.46 — сверка одновременно с живой SQL-транзакцией

13.12.2026 · PARTIAL. Base7092d2cb + test patch. Runtime приложения не менялся. `SqlLateOutcomeQueueChecks` добавлен до финального CT reset ProtocolProbe.

Две реальные note-команды в actual ContractCellSaveQueue; первая останавливается тестовым adapter после настоящих Validate/UPDATE/audit, до записи квитанции/COMMIT. Вторая стоит в том же FIFO и ещё не отправлена. Параллельный `SqlWriteExecutor.Reconcile` пытается получить exclusive operation lock.

Для обоих исходов SQL observer (sys.dm_exec_requests + sys.dm_tran_locks) подтверждает фактический запрос exclusive APPLICATION lock, ожидающий точный SPID живого worker в той же БД. Одного Task.IsCompleted не используется как доказательство достижения SQL. Только после этого исходная транзакция освобождается.

1. **Late COMMIT:** worker пишет журнал и фиксирует данные; test seam отбрасывает уже полученный ACK, очередь получает Unconfirmed. Reconcile после ожидания возвращает ConfirmedApplied/AlreadyRecorded с точными before/after, а не terminal fence. Повторный Reconcile подтверждает COMMIT. Note сохранена один раз, ApplyCount=1, trailing input не отправлен.
2. **Late rollback:** adapter бросает исключение после реального DML; executor подтверждает rollback. Reconcile получает operation lock после rollback и фиксирует terminal fence. Note осталась исходной; поздний ExecutePrepared возвращает ConfirmedFenced без повторного вызова адаптера. Очередь остановлена, trailing input сохранён.

Каждый immutable intent остаётся тем же объектом в receipt, последовательность dispatch содержит только первый operation ID. Очередь не переоткрывается тестом. Наблюдатель читает только метаданные собственной изолированной fixture; SPID не публикуется и KILL здесь не используется.

**194/194 combined protocol SQL PASS** (192 предыдущих +2 новых), сборка Pilot PASS. Артефакты `artifacts/sql-concurrency/baseline-20261213T125912Z/`: baseline.json, instance.json; общий лог `late-outcome-queue-final.log`. LocalDB `GmcSqlConcur_92bad0bf`, БД `GmcSmetaPilot_SqlConcur_fbad0ff3a674`. Retained/stopped=true, deleted/hosts=false.

Первый новый прогон125841 подтвердил SQL waiting, но новый test assertion сравнил два SqlWriteValue по ссылке вместо Equals после декодирования квитанции. Исправлен тест, продуктовый протокол не менялся. Промежуточная БД также retained/stopped.

Границы: намеренно удерживается backend-транзакция, ACK теряется в test result seam. Настоящая потеря ACK уже совершённого COMMIT в сети, deadlock, reconnect/restart приложения, cancellation до записи и WPF восстановление открыты. [Реальный разрыв до COMMIT/timeout](S1_TRANSPORT_FAILURE_QUEUE_20261213.md) проверен отдельно. Schema28 plain KP; scoped UI не включён, full suite/release не выполнялись.39 PARTIAL/15 NOT STARTED без изменения.
