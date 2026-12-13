# S-1.46 — настоящие отказы SqlClient в существующей очереди

13.12.2026 · PARTIAL. Код приложения не менялся. Новый test component `SqlTransportFailureQueueChecks` (131 строк) вызывается до финального CT reset из общей ProtocolProbe.

## Проверенные сценарии

Два burst по три реальных note-команды в `ContractCellSaveQueue` и `SqlWriteExecutor`. Первая подтверждается, вторая проходит реальные Validate/UPDATE/audit, третья остаётся неотправленной. Точная ссылка на каждый immutable intent сохранена.

- **connection_killed:** test-only adapter получает SPID именно своего активного executor connection и синхронно закрывает его через KILL из control connection. Оба соединения nonpooled, ConnectRetryCount=0; KILL вызывается один раз, без поиска чужих сессий/повтора по старому SPID. Executor пытается COMMIT на оборванном соединении и возвращает Unconfirmed. Очередь останавливается; простой readback не разрешает resume.
- **command_timeout:** после реального DML test-only WAITFOR с CommandTimeout=1 порождает настоящий SqlException -2. Executor подтверждает rollback, результат Rejected без isolated-conflict; очередь останавливается. Это отмена команды после DML, не отмена пользовательского ввода до записи.

Для обоих случаев authoritative readback доказывает: первая note и один audit сохранены, вторая/третья note неизменны, их audit и journal отсутствуют. Reconcile ставит durable terminal fence; поздняя попытка с исходным prepared command не вызывает адаптер снова. Новая явно введённая операция с новым operation ID выполняется один раз. Контекст WPF recovery здесь не создаётся.

Перед инъекцией проверены точный LocalDB `GmcSqlConcur_<8hex>`, Integrated Security, имя БД от nonce и nonce/server/database provenance. SQL KILL допустим только внутри этого свежего fixture. Документация Microsoft проверена через Context7: [KILL](https://learn.microsoft.com/en-us/sql/t-sql/language-elements/kill-transact-sql).

## Результат

**192/192 combined protocol SQL PASS** (190 предыдущих +2 новых). Сборка Pilot в этом прогоне успешна. Base `facd219d` + этот test patch; не приписывать финальному SHA запуск без изменений.

`artifacts/sql-concurrency/baseline-20261213T124530Z/baseline.json`, общий лог `artifacts/sql-concurrency/transport-queue.log`, `instance.json`. LocalDB `GmcSqlConcur_5b709deb`, БД `GmcSmetaPilot_SqlConcur_4c4cf5ef6799` (точное имя см. baseline.json). Retained=true, stopped=true, deleted=false, hosts=false.

## Остаток

Это реальный серверный разрыв **до отправки COMMIT**, а не потеря ACK уже зафиксированного SQL-транзакционного COMMIT. Последняя отдельно моделировалась в [предыдущем этапе](S1_UNKNOWN_COMMIT_QUEUE_20261213.md). Настоящая потеря ACK в сети, deadlock, поздний COMMIT во время reconciliation, cancel до записи, reconnect/повторный запуск приложения и две WPF-сессии ещё открыты. Schema28 plain KP, scoped WPF не включён; полный suite/релиз не запускались. Счётчики остаются39 PARTIAL/15 NOT STARTED.
