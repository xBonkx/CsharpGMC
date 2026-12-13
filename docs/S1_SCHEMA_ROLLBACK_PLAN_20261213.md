# S-1.22 — план добавления протокола и безопасного отката

13.12.2026 · PARTIAL · review candidate на d3f89c11. Это конкретный план реализации/репетиции, **не разрешение на миграцию и не deploy-ready SQL script**. Используются существующие templates SqlWriteProtocolSchema, SqlWriteReceiptStore и SqlWriteAdmissionChecks.InstallFixtureGuards. Ничего из этого документа не выполнялось на пользовательской/существующей БД.

## Что меняется в БД

Существующие сметы/позиции/цены/акты не переносятся и не пересоздаются. S-1 требует отдельного additive протокола:

| Изменение | Источник общей реализации | Условие |
|---|---|---|
| gmc_write_protocol(id/version/epoch/journal table identity/tracking begin) | SqlWriteProtocolSchema.MetadataDdl | Отдельный protocol_version=2, не подмена meta.schema_version |
| gmc_write_adapters(kind/version/enabled) | тот же template | Явный полный approved allowlist; наличие kind в исходниках не означает допуск |
| gmc_write_guard_manifest(table/trigger ID/definition SHA256) | тот же template | Каждый защищаемый business table и immutable journal guard присутствует и совпадает |
| gmc_write_operations(operation/session/hash/outcome/receipt/notification/created_at) | SqlWriteProtocolSchema.JournalDdl | Receipt и notification той же business-транзакции; recorded и terminal fence различаются |
| Change Tracking журнала + Snapshot чтения | текущий owned ProtocolProbe, SqlWriteNotificationFeed/SqlFeedSnapshot | Проверить SQL version/compatibility, права, существующие settings, min/current/begin и retention; не сбрасывать существующий tracking/cursor |
| DML guards business tables + UPDATE/DELETE guard журнала | GuardDdl/JournalGuardDdl и ProtectedTablePredicate | Existing extra triggers/cascades/computed side effects проанализированы; одних session_context значений для авторизации недостаточно |

Удаление meta.rev не требуется для первого переключения: старый счётчик можно оставить для инвентаризации/обратной совместимости чтений, но он не является механизмом конфликтов новых writers. Его зависимые consumers должны быть подключены к journal/readback до допуска новых writes. Не добавлять bump meta.rev на каждую scoped-команду: это вернёт глобальную сериализацию.

Общий template — одна реализация DDL/guards. Future migration tool должен использовать его, а не копировать тексты с отличающимися проверками. Test installer сейчас выполняет установку лишь в freshly created nonce fixture; переносить его как разрешённый production installer нельзя.

## Матрица схем

| Схема / режим | Что известно по source | Допуск S-1 |
|---|---|---|
| Synthetic28 plain KP | Все194 protocol checks на owned LocalDB, ограниченные adapters и frozen originals; no company/stage/base/act/structural links, где явно запрещены | Только тестовые candidates. Не допуск всей схемы28 |
| Legacy31 | Discount/act sections/manual totals и отдельные guarded test routes в SqlSchemaCompatibility | Scoped adapters требуют отдельного field/ownership/Undo/feed proof; в .22 не приняты |
| Legacy32 / agreements | WritableSchemaVersion=32 и approved-schema.txt=32; Open проверяет agreement tables/columns и AGR10 manifest | Эти markers относятся к существующей storage migration, **не включают S-1**. company/agreement/base ownership и все lifecycle writers ещё не покрыты |
| Другая версия/частичный manifest/неизвестные triggers/CT reset | Нет полного соответствия | Отказ до business DML, никакого автоматического «поправить marker» |

Комментарии некоторых старых migration proposals ещё называют32 непринятым: для чтения текущего допуска сверяться с SqlSchemaCompatibility/Open и actual manifest, а не переносить комментарий в новую политику. Этот source review не устанавливает актуальную схему какой-либо пользовательской БД.

## Шесть конечных частей .22

1. **Read-only preflight manifest.** На явно разрешённой отдельной копии собрать identity/nonce/server/database, schema version и все обязательные column types/lengths/nullability/defaults/PK/FK/cascade/indexes; существующие triggers/computed tables, SQL/compatibility/Snapshot/CT generation/retention, grants и список технических клиентов. Сравнить с coverage .01–.03. Ошибка/unknown означает отказ, не пропуск. На этом ПК продолжаются только fresh owned retained fixtures; существующие копии автоматически не выбирать.
2. **Additive installer и проверяемый пакет.** Сгенерировать reviewable SQL из общих templates; schema changes выполнять явно отдельным approved installer. Установка в transaction, все IDs/hash фиксируются после фактического CREATE; список tables точный. Нулевой approved adapter allowlist при неполном coverage. Настройки БД с отдельными ограничениями не считать частью атомарного CREATE без проверки. Не изменять business schema_version на основании protocol v2.
3. **Quiesce и переход.** Технически запретить новые writers всех старых/внешних клиентов, дождаться/разобрать уже начатые операции, сохранить immutable unsent inputs и сверить unknown outcomes. Взять exclusive protocol lock после реального drain; установить полный manifest/guards/adapters, новый epoch. Уже открытое старое соединение должно получать SQL rejection. Один новый UI owner публикует coherent bootstrap+cursor перед вводом. Удаление прежних safeguards и auto-fallback в legacy writer запрещены.
4. **Postchecks и отказ установки.** Atomic install failure не оставляет enabled kinds без guards или неполный manifest. Проверить invalid epoch/old client/direct legacy writer rejection, recorded receipt после adapter disable, независимые docs/rows/fields, exact conflicts/atomic groups/own inverse, complete journal windows, stale cursor/trigger/CT reset refusal. Операции установки не должны публиковаться как пользовательские команды. Сверить actual before/after business data и наличие all approved writers; full release/WPF checks отдельно разрешаются.
5. **Недеструктивный rollback протокола.** После freeze всех клиентов и exact journal reconciliation запретить новые scoped operations, дождаться открытых shared protocol transactions, сохранить journal/receipts/fences/manifest и снимок epoch. Подтверждённые business changes остаются, не восстанавливать старую backup поверх новых данных. Возврат legacy возможен только при доказанной совместимости всех новых business values и техническом исключении нового/старого concurrent writer race. Все legacy clients получают новую revision/baseline/history context до записи; старые Undo не становятся автоматически допустимыми. Нельзя просто выключить UI flag или удалить DML guards, пока pending old transactions могут продолжиться.
6. **Репетиции и критерий закрытия.** Fresh owned fixture: install, repeat install/explicit refusal, interrupted install, mixed old/new rejection, commit then rollback-to-legacy без потери receipt/data, crash/restart/late original attempt, guard/CT changes, retained artifacts. Затем отдельно согласованная restored copy с actual31/32 и два WPF процесса. .22 остаётся PARTIAL до installer/runbook+реальной репетиции rollback, а .21/.47 — до полной клиентской приёмки.

## Что сохраняется при rollback

- Journal никогда не DROP/TRUNCATE/UPDATE/DELETE ради отката. Terminal fences сохраняют силу для поздних попыток.
- Известная recorded operation остаётся доказуемой по exact operation/session/fingerprint/receipt; текущий Reconcile читает terminal evidence до missing-operation admission и не требует повторного включения adapter.
- Неизвестный исход не превращается в «не было COMMIT» из-за отсутствия строки после смены epoch/retention. Missing old-epoch evidence остаётся непроверенным; порядок quiesce/reconcile/retire должен быть реализован и проверен отдельно.
- CT retention и retention журнала — разные вещи. Устаревший cursor требует bootstrap, а не удаления квитанций/обнуления history. Политика размера/архива durable journal, active session/Undo retention и observability ещё не реализована (.05/.17/.18/.22/.48).
- Backup и restore служат аварийному восстановлению по отдельно утверждённому плану; rollback протокола после пользовательских COMMIT не является restore старых данных. Разрешение на backup/DDL/cutover не следует из этого документа.

## Почему нельзя включить новый writer частично сегодня

Код и тесты можно реализовывать небольшими частями. В одной БД смешанный рабочий режим допустим только после доказанного участия **каждого** активного writer в одном протоколе защиты. Сейчас guard installation блокирует legacy DML; если включить WPF scoped note, остальные legacy actions в этой же БД начнут отклоняться. Если снять guards, старые writers смогут обходить scoped protection. Поэтому полный coverage/admission/owner UI — обязательная граница включения, а не дополнительная оптимизация после релиза.

## Проверенный фундамент и открытое

194/194 SQL protocol (включая two-process independence, actual100 FIFO, own Undo, real connection kill/timeout и late-transaction reconciliation),95/95 procurement SQL и16/16 legacy SQL — прежние адресные результаты, здесь не повторялись. Они не являются репетицией существующей БД/schema32 или rollback cutover.

Открыты: точный manifest supported31/32, all writer mapping/authorization, finite required adapter kinds, installer и его explicit endpoint approval, CT/journal retention policies, crash recovery UI, admission drain/rollback transaction implementation и две WPF-сессии. Новых проверок/миграций/релиза в этом документационном этапе не выполнялось.
