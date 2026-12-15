# SQL-CONCUR-01.16 — точная отмена собственных квитанций

13.12.2026 · PARTIAL. Владелец уточнил прежнее сообщение: архитектуру и основную реализацию продолжает текущий исполнитель. [План](SQL_CONCURRENCY_TODO_20261213.md). UI history/FIFO пока не переключены.

Общий SqlWriteUndoStep строит immutable inverse только по собственной ConfirmedApplied receipt с точными operation/session/fingerprint. Rejected, Unconfirmed, Fenced, чужая session/receipt и полностью no-op операция историей не становятся. Inverse имеет новый operation ID, ожидает собственный actual after и записывает точный actual before; metadata dependencies/epoch/atomic group сохраняются. Полный старый документ не восстанавливается. Это чистый builder, не второй writer/queue/history stack.

SqlNoteWriteHistoryCommand проверяет supported source kind и все frozen originals, переносит только свою подтверждённую receipt и подготавливает inverse без чтения свежего SQL. Exact history kind явно отделяет нормализацию нового пользовательского ввода от восстановления SQL NULL/empty/whitespace. Single, batch, Undo и Redo используют один SqlNoteWriteBatchAdapter, одни scopes/validation/DML/audit/journal/COMMIT. Исторический adapter принимает только fingerprint конкретной подготовленной команды. Redo — inverse подтверждённого Undo через тот же factory.

7/7 targeted xUnit PASS: точные null/empty/whitespace, inverse/redo и сохранение dependencies/epoch/group, неподтверждённые состояния, foreign owner/receipt, no-op и reuse operation ID. 59/59 combined SQL PASS: прежние54 и5 новых — atomic32 Undo с exact originals и чужой ценой, duplicate без второй отмены, Redo, foreign same-cell conflict без частичного Undo, подпись при уже существующем cell conflict даёт dependency rejection. Успех подтверждён SQL ACK; physical uncertain network COMMIT остаётся отдельной приёмкой.

Артефакты: `artifacts/sql-concurrency/undo-step-tests.log`, `baseline-20261213T074725Z`; LocalDB `GmcSqlConcur_8374d607`, БД `GmcSmetaPilot_SqlConcur_99c1017f0de1`, base `5d247eec` + данный блок. Fixtures retained/stopped, hosts untouched; полный suite не запускался. Промежуточный compile error default object argument в новом unit helper исправлен до PASS.

Открыто: подключение к существующей локальной истории и FIFO, dedup при повторной публикации reconciliation, history cursor/close/document generation, сохранность pending input, отмена связанных финансовых/структурных операций и реальные схемы31/32. Factory сам не доказывает актуальность UI и не даёт разрешения обойти ordered worker. Набросок, ранее сохранённый в artifacts, переработан и проверен этим блоком; его исходная копия остаётся UNVERIFIED историческим артефактом.

## 15.12 — локальная история КС-2

15.12.2026 — R57.02 PARTIAL: Undo/Redo КС-2 требует текущий акт, полный курсор истории и точную собственную подтверждённую квитанцию. Неструктурная доппозиция без воспроизводимого точного inverse не создаёт ложную ступень Undo; обе стопки сбрасываются без повторной записи или нового baseline, подтверждённое сохранение не объявляется отказом. [PR #125](https://github.com/xBonkx/CsharpGMC/pull/125). 19 статических сверок, расширены source/WPF регрессии. Сборка, SQL/WPF не выполнялись; связанный граф в draft #93 и фактическая приёмка остаются.
