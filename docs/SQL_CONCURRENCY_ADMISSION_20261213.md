# SQL-CONCUR-01.21 — общий исполнитель и допуск протокола

13.12.2026 · PARTIAL. [План](SQL_CONCURRENCY_TODO_20261213.md), [квитанции/сверка](SQL_CONCURRENCY_RECEIPTS_20261213.md). Готовая реализация общей транзакционной части; действующие WPF writers ещё не подключены, готовность всей программы не объявляется.

## Общий путь

SqlWriteExecutor.Execute вызывается существующим ordered SQL worker, не создаёт вторую очередь. Он подготавливает domain plan, добавляет reserved Exclusive operation и **совместимый Shared protocol scope**, открывает ReadCommitted transaction, захватывает единый plan, проверяет журнал и либо возвращает прежнюю квитанцию/fence, либо выполняет admission → domain Validate → Apply → Record → COMMIT. ConfirmedApplied/ConfirmedFenced возвращаются только после ACK; сбой возможного COMMIT даёт Unconfirmed без автоматического повтора. До COMMIT — Rejected только после подтверждённого rollback; при неопределённом rollback также Unconfirmed. Один внутренний Run используется Execute и Reconcile.

Reconcile не повторяет мутацию: возвращает recorded evidence либо фиксирует terminal fence для ещё не записанного ID. Missing history при несовпадении epoch остаётся Unconfirmed — это может быть истёкшее доказательство, а не неуспешная запись. Модель SqlWriteIntent поддерживает epoch-bound fingerprint v2, сохраняя encoding/golden vector v1 для прежнего test-only scaffolding. Исполнитель требует v2/epoch; повторно использованный operation ID не переосмысливается под свежий epoch.

Session context устанавливается только после admission и очищается после транзакции; cleanup не превращает уже полученный ACK в ложный отказ. Transaction-owned operation lock обязательно проверяется SQL guard, поэтому остаточный context без нового lock сам по себе не допускает старую запись. Ошибки возвращают тип и SQL number без SQL-текстов, значений параметров или connection strings. Client session/context — идентичность протокола, **не аутентификация и не права**; SQL/доменная проверка прав обязательна отдельно.

## Candidate schema: применена только к новому fixture

SqlWriteProtocolSchema содержит reviewable templates, не выполняет DDL автоматически. Metadata: protocol version/epoch, разрешённые kind/version adapters, manifest триггеров с SHA256 definitions. Для всех текущих dbo business tables fixture поставлены DML guards; исключены только собственные protocol/journal tables и __pilot_provenance. Admission сверяет реальное покрытие/disabled/definition hash; неподключённый adapter и неверный epoch не доходят до мутации.

Guard отвергает DML старого клиента без protocol/epoch/session/operation context, без собственного Transaction operation lock и под terminal operation ID. Проверен настоящий старый SqlServerDatabase.SaveCell: он получил отказ, значение нового writer сохранилось. Это предотвращает конкретный unsafe mixed-writer path, но не закрывает весь .21: нужно проверить все известные external/CLI writers, роли/DDL-права, новые/optional tables, cutover открытых соединений и rollback. DBA с правом изменить schema/context не рассматривается как защищённый этим механизмом противник; это compatibility fence, не новая security boundary.

Миграция существующей базы/включение на пользовательской базе не выполнялись. Полная SQL-role/DDL политика и runbook — отдельный остаток .22. Большие datasets, существующие triggers/FKs, production schema и версия 31/32 нуждаются в отдельной совместимости. Epoch/manifest не обновляются на каждой записи; Shared protocol scope не выстраивает независимые записи в одну очередь.

## Проверки

**35/35 targeted xUnit PASS**: предыдущие intent/scope/fingerprint/receipt cases, epoch identity, executor policy (нет epoch, wrong adapter, reserved protocol/other-operation scopes, non-Pilot admission). Полный набор не запускался.

**31/31 combined SQL probe PASS**. Дополнительно к 20 предыдущим:

- Допущенный executor сохранил SQL actual receipt; duplicate/reconciliation не вызвали повторный Apply.
- Reconcile/fence остановил позднюю ещё не начавшуюся попытку.
- Реальный legacy SaveCell отвергнут SQL, данные сохранены.
- Неверный/истёкший epoch, незарегистрированный adapter и disabled guard отвергнуты до domain mutation.
- Сбой adapter после UPDATE дал подтверждённый rollback, поле восстановлено.
- Первый writer намеренно удерживал logical scopes после Validate до UPDATE; второй **завершил COMMIT до его освобождения**: разные строки одной сметы и разные поля одной строки. Проверены оба конечных SQL значения.
- Два самостоятельных session IDs одновременно меняли одну ячейку по одному original: ровно один ConfirmedApplied и один Rejected, winner value не потерялось.

Артефакты: `artifacts/sql-concurrency/baseline-20261213T064823Z`, LocalDB `GmcSqlConcur_0eb6055a`, БД `GmcSmetaPilot_SqlConcur_fb75aa59b9f1`; base `8a7ce454` + новые компоненты этого блока. Предварительные отказы найдены и исправлены: OUTPUT на guarded table заменён на OUTPUT INTO table variable; probe purchase допускает штатную пустую formula map N'' и {}. Неудачные прогоны не посчитаны PASS, их fixtures сохранены/остановлены.

Это два worker/SQL-соединения одного процесса, не две WPF-сессии/сетевых машины. Note/purchase adapters в этом probe синтетические и **не заменяют** реальные domain guards/формулы/Undo. Измеренное прохождение peer — доказательство логической независимости на этом пути, не SLA и не отсутствие коротких SQL row locks. Задержки полного приложения/количество запросов нового полного writer ещё не приняты. Следующая часть — реальный ограниченный adapter примечания, original snapshot и штатные проверки принадлежности/архива/подписи/identity; unsupported scopes будут отклоняться, а не идти обходным старым writer.

## Пакет служебной подготовки — 13.12.2026

SqlWritePreparation объединяет ordered locks, journal lookup и admission только отсутствующей операции в один SQL batch. Публичные самостоятельные helpers и executor используют общие SQL builders/decoder: параллельной реализации протокола нет. Финальный completion result обязательно дочитывается; journal row сам по себе не доказывает успешный admission. Отрицательный sp_getapplock прекращает batch и требует rollback, до Validate/Apply управление не доходит.

45/45 combined SQL PASS, включая два новых cases: recorded evidence доступна после отключения adapter, новая операция получает поздний admission error51006; повтор ID с другим payload отклоняется до domain mutation. Полный suite не запускался. Итоговый fixture `baseline-20261213T073512Z`, LocalDB `GmcSqlConcur_b24fea9d`, БД `GmcSmetaPilot_SqlConcur_6567ec4f38a4`, base a58e3571 + этот блок; retained/stopped, hosts untouched.

Provider trace адресного реального note пути: до `baseline-20261213T073318Z` — 9 commands +1 COMMIT, после `baseline-20261213T073512Z` — 7 commands +1 COMMIT (−2 commands, 22%). Original-load неизменно 2 commands +1 Snapshot COMMIT. Trace считает provider commands, не TCP packets; один успешный образец — проверка числа команд, не latency/SLA. Старый uncached baseline8 и cached UI-path сравниваются отдельно; победа по end-to-end времени приложения пока не заявлена. Текущее значение7 — регрессионный бюджет данного ограниченного writer, не финальный бюджет всего .05. Пакеты нескольких пользовательских правок ещё не реализованы.
