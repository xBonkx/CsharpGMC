# S-1 — потеря подтверждения COMMIT в реальном FIFO и сверка по журналу

13.12.2026 · S-1.15/.39/.44/.46 · PARTIAL. Возобновление после [паузы](https://github.com/xBonkx/CsharpGMC/blob/7e7dab0957a0a60631027af6185f377c9c06a100/docs/S1_HUNDRED_QUEUE_CHECKPOINT_20261213.md): выполнен предложенный там этап «unknown-COMMIT recovery через actual FIFO + durable journal». Очередь, writer и журнал в этом этапе не менялись; добавлены только test component `tests/GmcSmeta.Pilot.E2E/SqlUnknownCommitQueueChecks.cs` и его вызов в `SqlWriteAdmissionChecks`.

## Что проверено

Существующие `ContractCellSaveQueue` scoped mode, `SqlWriteQueueMode`, `SqlWriteBurstPolicy`, `SqlWriteExecutor` и реальные note / purchase_price key adapters на fixture schema28. 20 строк (row+2000…+2019), исходные originals прочитаны до правок; после каждого случая всё состояние строк сверяется с ожидаемым по полям.

1. `actual_fifo_lost_commit_ack_stops_burst_retains_unsent_inputs_and_blocks_reload_resume`. 12 mixed commands. Пятая (note) реально фиксируется в SQL; делегат возвращает `Unconfirmed` вместо подтверждения — единственная точка инъекции. Итог: 4 подтверждены; пятая не Saved, `UnknownCommit`, сохранены точный `ScopedIntent` и `Unconfirmed` результат; 7 последующих не отправлены (`ScopedResult` null), их immutable intents сохранены по ссылке; отправлены ровно первые 5 operation IDs. Очередь Blocked, `FirstFailure.UnknownCommit`; новый input отклонён до SQL; `ResumeAfterReadback()` бросает. SQL: note пятой строки равна введённой (COMMIT был), 7 неотправленных строк не изменены; журнал: outcome 1 у 5 отправленных, отсутствует у 7 неотправленных.
2. `journal_reconcile_proves_lost_commit_without_replay_and_new_queue_context_undoes_only_own_note`. `SqlWriteExecutor.Reconcile` по сохранённому intent: ConfirmedApplied, `AlreadyRecorded`, receipt равен фактическому before/after. Число строк `change_log` этой позиции и `created_at` записи журнала не изменились — повтора DML нет. Прежний контекст очереди остаётся заблокированным. Другой session меняет независимое поле (purchase_price) той же строки. После явного readback новый экземпляр очереди (те же session/epoch) проводит через того же worker повторно введённый неотправленный input и inverse собственной note по reconciled receipt (`SqlNoteWriteHistoryCommand`); note возвращена к исходной, чужая цена сохранена.
3. `uncommitted_unknown_outcome_is_fenced_without_late_mutation_and_recovers_only_as_new_input` — два шва: результат `Unconfirmed` без отправки и исключение делегата (catch очереди). Из 3 note-команд вторая не дошла до сервера; клиент не может этого узнать. Первая подтверждена, третья не отправлена, отправлена ровно одна. `Reconcile` дважды даёт ConfirmedFenced, журнал outcome 2; поздняя исходная попытка того же prepared command даёт ConfirmedFenced без DML (аудит и значение не изменились). Input восстанавливается только как новая явная команда с новым operation ID.

190/190 combined protocol SQL PASS (187 прежних + 3 новых). Артефакты: `artifacts/sql-concurrency/baseline-20261213T121433Z/` (`baseline.json`, `unknown-commit-queue.log`, `instance.json`); LocalDB `GmcSqlConcur_5c4e5276`, БД `GmcSmetaPilot_SqlConcur_ca495db489fe`, base 66db4259 + этот patch. Fixture retained/stopped, hosts не тронуты, полная suite не запускалась.

## Первый прогон

`baseline-20261213T121051Z` (LocalDB `GmcSqlConcur_412bcc4f`, БД `GmcSmetaPilot_SqlConcur_bbf07ab88cb6`): 187 PASS, новый сценарий отклонён с 51006. Причина — порядок в харнессе: сценарий стоял после feed-проверок, которые намеренно завершаются сбросом tracking generation журнала и не восстанавливают допуск. Сценарий перенесён до feed-проверок; дефекта продукта нет. Инстанс сохранён и остановлен. Харнесс сообщает только тип исключения, поэтому тексты утверждений нового компонента выводятся в stderr (`ASSERT …`); они не содержат SQL и данных подключения.

## Границы доказательства и остаток

- Физическая потеря сети/ACK при COMMIT не моделировалась: инъекция только на результате executor'а после реального COMMIT или вместо отправки. Настоящее `Unconfirmed` из `SqlWriteExecutor` при обрыве соединения, deadlock, отмена до записи, поздний COMMIT и reconnect открыты (.46).
- Это backend-цепочка в одном процессе: новый контекст очереди создаёт тест. Владельца UI нет — восстановление ввода, показ исходное/текущее/введённое и создание новой очереди после сверки не проверены; WPF-активация scoped writers не выполнена (.20, .47).
- Только schema28 plain KP; schema31/32 и ownership не проверялись.
- Полный набор xUnit/WPF и релизный прогон не выполнялись — отдельное разрешение.

Следующий небольшой этап: конечная матрица coverage .03 — каждая операция из .01 получает владельца .23–.36 либо обоснованное исключение.
