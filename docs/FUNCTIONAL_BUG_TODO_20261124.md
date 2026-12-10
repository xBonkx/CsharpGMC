10.12.2026 — BUG-F61.02/.03 PARTIAL: removed implicit Undo step creation from all Checkpoint/CheckpointSnapshot readbacks. Confirmed RecordChange is the only history admission path; read-only refresh prunes unproven strict history while retaining safe selective local deltas. Materials supplier-request mark now uses the original revision-fenced materials baseline and SetProc transaction receipt, not separate before/after reads. Missing baseline refuses mark (Excel remains); unknown SQL outcome stops/reconciles. Four new unit theory cases plus adapted receipt-driven legacy tests authored, not run; legacy writers without receipts intentionally cannot offer Undo until migrated. SQL/WPF acceptance and remaining writer audit open. No release/DDL/working DB.

10.12.2026 — BUG-F61.03 PARTIAL: selective procurement Undo/Redo now checks order/invoice/payment and delivery date when replay changes stage, and delivery date when replay changes order_ref. The existing stage/source/supplier/cost guard for order replay remains. Refuse linked conflicts before projecting any field; preserve independent colleague notes. Five unit cases exercise both directions and independent changes; authored, not run. SQL/WPF Pilot, other writers and performance acceptance remain open. No release/DDL/working DB.

10.12.2026 — BUG-F61.02/.03 PARTIAL: existing Procurement inline order_ref now compares original stage/invoice/payment context and atomically advances order+implicit stage; disjoint queued orders eligible. Supplier-only SetProc preserves raw invoice price, rejects ambiguous names under serializable lookup, reuses existing supplier; supplier creation/change still strict. Existing-row receipt proof gates local Undo (no structural creation snapshot), selective order replay checks stage group. 8 unit theory/fact cases, source regression and SQL Pilot extension authored, not run; other routes/acceptance remain. No release/DDL/working DB.

10.12.2026 — BUG-F61.02/.03 PARTIAL: existing Procurement inline cost_price/stage now join shared scoped FIFO; supplier/source/stage/cost are checked as same-row dependencies, stage+shop source written atomically, unrelated existing row edits may merge, exact costs/NULL/Undo receipts preserved. Supplier creation/change, order_ref and structural routes remain strict; merged receipts force full background readback. 3 unit + SQL Pilot extension + source regression authored, not run. No release/DDL/working DB.

10.12.2026 — BUG-F61.02/.03 PARTIAL: existing Procurement inline note/due_date use exact field CAS, shared writer semaphore, confirmed receipts/local history and disjoint FIFO continuation after typed conflict; merged receipts force full background readback; recovery distinguishes skipped and uncertain edits. Other fields/row creation remain strict. 2 unit + source regression + SQL Pilot authored, not run. No release/DDL/working DB.

10.12.2026 — BUG-F61.02/.03 PARTIAL: owner-mandated concurrency/local Undo/background-loading architecture contract added to AGENTS.md; Summary direct purchase groups use pinned purchase CAS, explicit continuation only for disjoint queued groups, preserve grouping even singleton, full readback after conflict. Two unit + one source regression authored, not run; SQL/WPF acceptance and other queues remain. No release/DDL/working DB.

10.12.2026 — BUG-F61.02/.03 PARTIAL: Materials purchase FIFO now continues only explicitly scoped disjoint direct purchase groups after a proven pre-write CAS conflict; entire failed/overlapping group recovered, no new edits until full refresh, other commands/unknown COMMIT hard stop. 2 unit cases + SQL Pilot scenario authored, not run; other queues and acceptance remain. No release/DDL/working DB.

10.12.2026 — BUG-F61.02/.03 PARTIAL: expanded isolated FIFO candidates to qty/price/work_price for ordinary top-level leaf positions, with original baseline and live SQL checks for stage/act links and schema side effects before every continued write; dependent rows remain hard stop. 3 unit theory cases + existing queue regression updated + SQL Pilot scenario authored, not run. No release/DDL/working DB.

10.12.2026 — BUG-F61.02/.03 PARTIAL: narrow FIFO continuation after proven pre-write CAS conflict (note/purchase_price, different rows, contiguous reservations, original baseline); conflicted rows preserved in recovery, no new input until full readback, unknown COMMIT still hard stop. 5 unit cases authored, not run; other fields/writers, SQL/WPF/perf acceptance remain. No release/DDL/working DB.

10.12.2026 — BUG-F61.02/.03 PARTIAL: synchronized shared UndoManager state; per-document restore flight, no state lock across SQL, duplicate same-document restore rejected; ambiguous concurrent same-document publication clears only its history, preserves actual commit status/revision. 3 unit regressions authored, not run; legacy provenance, SQL/WPF/perf acceptance remain. No release/DDL/working DB.

09.12.2026 — FIN-COLUMNS-01 PARTIAL: материалы/СМР считаются по столбцам без переклассификации по названию; общие суммы Сводной включают отдельные расходы. Сборка 0 ошибок, 112 профильных xUnit PASS, SQL-суммы ДЕМО-КП-1 совпали. WPF/Excel-приёмка не завершена; без релиза. [Отчёт](FINANCIAL_COLUMNS_FIX_20261209.md).

## BUG-F63 — P0 — IN PROGRESS: исчезло окно у второго пользователя

08.12.2026 — окно закрылось без сообщения. На DIMA свежего события нет; единственный видимый клиент ALEXANDR не отождествлён с аварийным ПК, Windows закрывает удалённый доступ. Причина и связь с общей нагрузкой SQL не установлены. Новая исходная диагностика ERR-JOURNAL-01 не исправляет старый вылет задним числом. [Факты, ограничения доступа и сборщик отчёта](ERROR_JOURNAL_AND_CRASH_20261208.md). SQL-нагрузка остановлена, рабочая БД не открывалась/не копировалась.

## BUG-F62 — P0 — PARTIAL: ручной ввод наценки СМР и повторное открытие Сводной

08.12.2026 — регрессия после ввода процента: исправлена вероятная блокировка оставшимся редактором WPF; точный клиентский исход и Windows/SQL-приёмка открыты. [Подробности](BUG_F62_DIRECT_SUMMARY_MARKUP_20261208.md).

08.12.2026 — по уточнению владельца ПКМ работает, ячейка не редактируется. Разрешён прямой процент через тот же расчёт/очередь, единый парсер и сохранённые guards. Release 0 ошибок, 87/87 адресных xUnit и WPF без SQL PASS; живая SQL-приёмка отложена после вылета у коллеги. v1.35.1, не опубликовано/не установлено. [Отчёт и отдельное объяснение переноса СМР](BUG_F62_DIRECT_SUMMARY_MARKUP_20261208.md).

<a id="bug-f61--p0--not-started-ложные-конфликты-при-одновременном-редактировании"></a>
## BUG-F61 — P0 — PARTIAL: ложные конфликты при одновременном редактировании

- 10.12: локальная отмена перестановок с неизменной принадлежностью строки/раздела, транзакционные квитанции перемещения, документный CAS; тесты добавлены, приёмка впереди. [Отчёт](BUG_F61_CONCURRENT_CELLS_20261208.md).

- 10.12: выборочная отмена подтверждённых полей существующих записей закупки; зависимые группы проверяются целиком, новые строки/выдача strict. Unit/SQL Pilot добавлены, не запускались. [Отчёт](BUG_F61_CONCURRENT_CELLS_20261208.md).

- 10.12 после v1.35.22: локальная отмена прямых work_cost/work_sell/cost_color/cost_note (в том числе пакет); SQL/Unit regression authored, следующая приёмка. [Подробности](BUG_F61_CONCURRENT_CELLS_20261208.md). PARTIAL.

10.12.2026 — BUG-F61 P0/PARTIAL: для обычных note/purchase_price в неэтапном документе повторный полный SQL-снимок заменён чтением фактической изменённой строки при безопасной схеме; before/CAS остаются полными, при неизвестных зависимостях/триггерах — прежний полный readback. Квитанция формируется до COMMIT. 3 unit и Pilot parity/fallback подготовлены, не запускались. [Отчёт](BUG_F61_CONCURRENT_CELLS_20261208.md).

10.12.2026 — BUG-F61 P0/PARTIAL: первая оптимизация горячего пути CAS — снимок и связанный контекст читаются одним SQL batch вместо двух; проверка зависимостей сравнивает строки без двух полных JSON-проекций. 3 unit и дополнение Pilot-сценария подготовлены, не запускались. Полные снимки и глобальный lock пока сохранены, фактические замеры/узкие SQL-проекции остаются. [Отчёт](BUG_F61_CONCURRENT_CELLS_20261208.md).

08.12.2026 — обычные ячейки исправлены: CAS исходного поля/формулы и зависимостей под прежним SERIALIZABLE/meta.rev guard, receipt baseline/FIFO/readback/Undo. Изолированные SQL 2501 строка и два WPF-процесса проверены; общий полный контроль разрешён владельцем отдельно. Массовые/специальные редакторы сохраняют консервативный global guard; физический TCP-разрыв в COMMIT и полный расширенный критерий остаются открыты, поэтому родитель не DONE. [Реализация и фактические проверки](BUG_F61_CONCURRENT_CELLS_20261208.md). v1.35.1, не опубликовано/не установлено, рабочая БД не открывалась/не копировалась.

08.12.2026, прямой запрос владельца: критическая задача, брать первой из новых функциональных задач. При вводе количества 25 в позиции «Дренажный трубопровод» программа показала «Несохранённые правки» с отказом из-за серверной ревизии. Точный инициатор изменения ревизии не установлен (серверный журнал не читался). В коде `SqlServerPositions.LockRevision/BumpPositionRevision` используют единую `dbo.meta.rev`; `SqlServerDatabase.SaveCell` отклоняет несовпадающую ревизию до записи, `EstimateView.QueueSave` останавливает очередь. PERF-010 был принят с допустимым глобальным fallback; не переотмечать его как новое исправление. BUG-F61 устраняет пользовательский дефект, а не только оптимизирует чтение.

10.12.2026 — повторное проявление, владелец назначил критический приоритет P0. Вкладка «Материалы», КП 20066, групповой ввод закупа 7 741,66 (позиции 57542/57543): окно «Несохранённые правки», запись отклонена/не отправлена. `EstimateView.CostTabQueue` до записи требует совпадения глобальной `meta.rev` через `SqlServerUndo.ReadConsistent`; `SaveSummaryCells` и специализированные writers также требуют её. Обычный CAS из v1.35.2 этот путь не покрывает. Инициатор конкретной ревизии неизвестен. **Не закрывать BUG-F61 до расширения на все применимые редакторы**: сначала материалы (включая групповые цены), затем сводная, итоги, закупки, этапы/КС и прочие очереди. Непересекающиеся правки сохранять, реальный конфликт показывать с исходным/серверным/введённым значениями, независимые последующие элементы FIFO не терять; неизвестный COMMIT не повторять. Для вычисляемых/массовых правок сравнивать все входы, состав группы и затронутые поля атомарно; структурные/подписанные операции fail closed. Без DDL и рабочей БД; проверка двумя клиентами на изолированной SQL-базе, в том числе повтор именно этого сценария.

10.12.2026 — первый узкий этап расширения: прямой ввод `purchase_price` в Материалах (одна строка или группа) подключён к исходному снимку и атомарному CAS. Остальные поля/специализированные очереди остаются на строгом guard; реальный конфликт пока останавливает очередь с восстановлением ввода, readback после чужой ревизии остаётся строгим. Добавлены 4 unit-регрессии, не запускались: нет .NET/Windows/SQL Pilot в среде. Не объявлять исправленным весь BUG-F61. [Подробности](BUG_F61_CONCURRENT_CELLS_20261208.md#10122026--повтор-в-материалах).

10.12.2026 — уточнение владельца: мешают друг другу даже разные сметы/договоры (другая смета + КС). Приоритет P0 сохраняется. В исходниках добавлена документная проверка КС-2 (объёмы/пакет/суммы/свойства) и сравнение legal scope КС-3 (состав/перенос/порядок/удержания). [Подробности и остаток](BUG_F61_CONCURRENT_CELLS_20261208.md#10122026--разные-сметы-и-кс-уточнение-владельца). Приёмка не выполнена, создание/удаление/подпись, доппозиции, специальные реквизиты, strict read fence и другие редакторы не закрыты. Обязательный сценарий: два сотрудника в совершенно разных сметах, один в КС-2/КС-3, многократное сохранение обоими без ложного конфликта/потери ввода, и отдельный контроль реального конфликта внутри одной области.

10.12.2026 — прямой приоритет владельца: **BUG-F61 P0, задача №1 стабилизации**, ошибки также у одного сотрудника при последовательной работе в одной смете. До фактической приёмки не переключаться на второстепенные улучшения. Обязательные сценарии: 100+ собственных смешанных последовательных правок без ложного конфликта; независимые документы (смета/материалы/закупки/КС), независимые поля одной сметы, реальный конфликт/сохранность ввода и неизвестный COMMIT. В main добавлены фактические снимки собственной транзакции, scoped writers прямых полей материалов/м²/обоснования/очистки/цвета и readback с проверкой документа; SQL-сценарий написан, не запущен. [Отчёт, ограничения и остаток](BUG_F61_CONCURRENT_CELLS_20261208.md#10122026--приоритет-1-стабильность-одиночной-и-совместной-работы).

10.12.2026 — Сводная/Итоги: прямые ячейки, поставщик, транспорт, наценка/перенос СМР, статьи Итогов и FIFO переведены на scoped receipts и сверку результата. Добавлен Pilot-сценарий 100 последовательных финансовых записей с изменениями другого документа и защитой реального конфликта; не запускался. Не закрывать BUG-F61: остаются прочие writers, независимые поля одной сметы, загрузочные fences, реальный SQL/WPF, нагрузка/память и неизвестный COMMIT. [Отчёт](BUG_F61_CONCURRENT_CELLS_20261208.md#10122026--сводная-и-итоги).

10.12.2026 — Закупки: scoped исходный снимок таблицы, inline FIFO, массовый поставщик/статус/срок, детали, заказ/оплата, заявки и цех. Sparse readback сохраняет подтверждённый снимок только при точной ревизии, при чужой записи — полный reload, без повтора COMMIT. Добавлен Pilot-сценарий 20 последовательных правок с чужими записями и реальным конфликтом; не запускался. Legacy движения/выдача/импорт/доппозиции, прочие writers, строгие загрузочные fences, независимые поля и реальная приёмка остаются открыты. [Отчёт](BUG_F61_CONCURRENT_CELLS_20261208.md#10122026--закупки-прямой-ввод-и-заказоплата).

10.12.2026 — движения из Закупок: приход/возвраты, корректировка/удаление, выдача через закреплённую ведомость и история используют исходный документ и подтверждённую квитанцию; добавлены Pilot-сценарий защиты от устаревшего повтора и source guard. Новые тесты не запускались. Отдельная вкладка «Выдача», импорт/доппозиции, прочие writers, независимые поля, загрузочные fences и приёмка открыты. [Отчёт](BUG_F61_CONCURRENT_CELLS_20261208.md#10122026--движения-из-закупок).

10.12.2026 — этапы: объёмы/FIFO, выделенный и весь остаток, очистка, создание/переименование/удаление, договорные суммы и СМР/транспорт используют исходное полное КП с семейством этапов. Pilot-сценарии и статическая сверка добавлены; сборка/SQL/WPF не запускались. Независимые поля одного семейства, загрузочные fences, остальные writers, память и реальная приёмка открыты. [Отчёт](BUG_F61_CONCURRENT_CELLS_20261208.md#10122026--этапы-и-распределение-полного-кп).

10.12.2026 — создание/удаление/подписание КС-2 и предварительный аудит: исходный документ и, для создания/удаления, юридический состав КС проверяются до записи. Pilot-сценарий lifecycle и обновлённые source guards добавлены; 13 статических проверок пройдены, сборка/SQL/WPF не запускались. Остались специальные операции КС и прочие непокрытые writers, независимые поля, загрузочные fences, perf/память и приёмка. [Отчёт](BUG_F61_CONCURRENT_CELLS_20261208.md#10122026--создание-подпись-и-удаление-кс-2).

10.12.2026 — аудит Undo/Redo: убраны ложные сбросы истории по глобальной ревизии, цепочка подтверждённых транзакций сверяется с фактическим снимком документа; чужие изменения не становятся локальным шагом. Добавлены 4 unit и SQL Pilot сценарий, 10 статических проверок пройдены. Открыты field-level Undo при независимых изменениях одной сметы, legacy/readback, потокобезопасность, нагрузка и реальная приёмка. [Отчёт](BUG_F61_CONCURRENT_CELLS_20261208.md#10122026--аудит-отмены-и-повтора-undoredo).

10.12.2026 — прямое требование владельца: **отмена только собственных локальных действий**. В main пары before/after, независимые qty/price/purchase_price/work_price/note и формулы отменяются точечно через SQL, чужие поля сохраняются; конфликт конкретной ячейки не затирает чужую запись. Остальные операции пока только строгая отмена при полном совпадении снимка; расширение на зависимые/структурные операции и legacy-квитанции, потокобезопасность и реальная приёмка открыты. 6 unit + Pilot сценарий написаны, 14 статических проверок, тесты не запускались. [Отчёт](BUG_F61_CONCURRENT_CELLS_20261208.md).

10.12.2026 — локальная отмена расширена на 7 независимых прямых статей Итогов; доппозиции КС-2 (добавление/редактирование/перемещение/удаление) проверяют исходный договор. 3 unit и 2 Pilot сценария добавлены, 15 статических условий проверены; новые тесты не запускались. Остались специальные операции КС и прочие writers, зависимая/структурная отмена, legacy/readback/perf/приёмка. [Отчёт](BUG_F61_CONCURRENT_CELLS_20261208.md).

### Критерий результата
- Разные независимые договоры, разные позиции одной сметы и независимые поля одной позиции: обе правки сохраняются без ложного конфликта и ручного повторного ввода. Пример: один сотрудник меняет объём, другой цену. Проверять зависимости формул, этапов, связанных документов и денежных итогов; разные поля не всегда независимы.
- Одна и та же ячейка с конкурирующими изменениями, удаление/перенос строки, изменение прав/подписи/архива или зависимых расчётов: реальный конфликт обнаруживается до записи, чужое значение не перезаписывается. Показать исходное, актуальное и введённое значение понятным языком, предложить осознанное разрешение.
- Проектировать scoped revision и/или compare-and-set исходных значений и зависимостей внутри транзакции. Не обходить глобальный guard простой подстановкой свежей ревизии; совместимость legacy Python/старых клиентов и все маршруты записи обязательны. DDL и миграция отдельно согласовываются; только тестовые GmcSmetaPilot_*; никаких production/Cutover.
- Безопасный ограниченный повтор только при доказанном отсутствии пересечения и подтверждённом отказе до commit; при неизвестном COMMIT — авторитетная сверка без слепого повторения. Сохранить исходный пользовательский ввод, FIFO, Undo/Redo, revision receipts, атомарность, блокировки и журнал. Не терять последующие правки; синхронизировать кэш и видимые итоги.
- DONE: реальные независимые SQL-соединения и два WPF-клиента, одновременные объёмы/цены/поля/договоры, конфликт одной ячейки, формулы, этапы/остатки, КС, закупки, права/архив, сетевой обрыв до/после commit, повторное открытие, точность финансовых итогов и отсутствие потерь. Сборка и адресные регрессии; полный прогон только при отдельно согласованном релизе или новом прямом разрешении владельца на полный контроль. Состояние реализации и остаток — в отчёте выше; исходные критерии не сужены.

## BUG-F60 · P1 · DONE — ложный запрет удаления КП из-за ссылки независимого производного документа

04.12.2026, прямой запрос владельца. Критерий: допустимая ссылка на исходное КП не мешает удалению в корзину; самостоятельный kp/main того же объекта, его строки и суммы сохраняются; восстановление возвращает ссылку на новый ID КП. Чужие/изменённые связи, этапы, ДС, блокировки и акты защищены, ошибки откатываются. Новый глобальный ID добавлен в основной MASTER, без искусственных дочерних пакетов. Точное воспроизведение до / SQL 2501 строка после, 147 профильных тестов и сборка PASS. Полный прогон отложен до релиза, не опубликовано. [Доказательства](BUG_F60_KP_SOURCE_DELETE_20261204.md).

01.12.2026 — Область активного TODO: АОСР/ПТО, его сертификаты/реестры, паспорта, склад и учёт/реестр металла отложены по прямому решению владельца. Их отдельные задачи сняты с активных списков; из смешанных критериев исключены эти механики. Не брать их в работу и не возвращать до отдельного запроса. Прежние статусы и критерии: [архив области](DEFERRED_PTO_METAL_20261201.md). Исторические упоминания ниже не являются новым поручением.

01.12.2026 — RATE-CRASH-01 DONE: локальный WER подтвердил StackOverflowException v1.22.0; выбор источника больше не перестраивает собственный список, исправлен обратный фильтр объектов. Release 0 ошибок/316 предупреждений; загруженный WPF-диалог (100 выборов) и полный offline WPF PASS на отдельном рабочем столе без SQL/переключения окон. xUnit: 4178 PASS, 2 прежних FAIL проверок заголовка на текущем main. v1.22.0 сохранена, не опубликовано/не установлено. [Отчёт](RATE_TRANSFER_CRASH_20261201.md).

28.11.2026 zcode-sess-f54x/main (вечер, base f452a04f) — BUG-F54 **DONE** (повторная приёмка BUG-F54.07 по требованию владельца «полное закрытие»). Новый приёмочный модуль `tests/GmcSmeta.App.Checks/SqlRouteAcceptanceChecks.cs` в SQL-режиме App.Checks живьём на демо-БД: справочники (6 позиций, decimal-цены), ПТО (пакет создан штатным Save и прочитан), паспорта (запись создана SaveBatch и прочитана), металл (штатная ImportOpening → initialized=True, чтение материалов), Excel (2500 строк снимка), корзина/undo (ReadSnapshot + ReadConsistent). Каждый маршрут — отказ-сценарий с заведомо неверной ревизией/файлом: гвард отклоняет до изменений, `dbo.meta.rev` сверён до/после — не изменился. Записи в БД — только штатные API в изолированных таблицах маршрутов (gmc_pto_*, паспорта, gmc_metal_*), демо-контракты/сметы не мутировались; непустой цикл удаления/восстановления корзины — ручная приёмка CTX-049.02. Прогон SQL-режима целиком exit 0; build 0 ошибок; тесты 3096/3096; --offline-check exit 0. Подробности: [BUG_F54_SCALAR_PASS_20261128](BUG_F54_SCALAR_PASS_20261128.md), дополнение вечера 28.11.

28.11.2026 zcode-sess-f54x/main (base 435081d7) — BUG-F54 CODE READY: закрыт полный обход исходников (родительский остаток). Все ~100 scalar-чтений ExecuteScalar в src переведены на SqlInteger.RequireInt64/RequireInt32/SqlFlag.Require: NULL больше не превращается в 0 (sp_getapplock — SqlServerLetters/MetalLegacyImport/PeopleAccess, OUTPUT-ids, COUNT/CASE/@@ROWCOUNT-аналоги); nullable-ветви сохранены явно (?? contractId/0L/1L); reader-инвентарь закрыт классификацией по схеме демо-БД (флаг-BIT NOT NULL, nullable bigint через явные ветви; денежные/текстовые не тронуты); Domain/App/CLI решены; границы Int32 — SqlInteger.RequireInt32 (checked, OverflowException), 46 параметров SqlDbType.Int с int-источниками, BIGINT-модели по всей программе не обещаются. Запросы, бизнес-правила, деньги и JSON не менялись; БД только читалась (dbo.meta.rev не изменился). 37 новых адресных тестов; dotnet build 0 ошибок; dotnet test 3096/3096; SQL Pilot живьём: App.Checks SQL-режим exit 0 (2504 строки, фильтр, 1366/1920, smoke OK), продакшн EXE --demo --smoke-test exit 0, --offline-check exit 0. Подробности: [BUG_F54_SCALAR_PASS_20261128](BUG_F54_SCALAR_PASS_20261128.md).

28.11.2026 ChatGPT/main (base dac0985) — BUG-F54 PARTIAL: 51 required SQL scalar integer conversions in 16 reviewed production files hardened. COUNT_BIG, INSERT OUTPUT id, sp_getapplock int return codes and CASE integer results require actual SQL integer values; checked narrowing for deletion preview counts, lock/status codes and Excel import order increment. Missing scalar cannot silently become zero (lock success, empty count or new ID). Explicit optional metal-register concurrency fallback preserved. Query text, business rules and money unchanged. Two source test classes with 18 cases added; static replacement count verification only, .NET/xUnit/SQL Pilot not run. Remaining scalar calls, complete repository audit and Int32 model boundaries remain PARTIAL. No design, DDL, working DB or release changes. No canonical promotion.

28.11.2026 ChatGPT/main (base 213e4f4) — BUG-F54 PARTIAL: 65 direct SQL reader integer/flag conversions in 8 reviewed production files: director navigation, rate-transfer dialog, sections, specification revisions/update, area collapse, bulk extra deletion, existing Excel update and procurement sheet import. CASE flags use SqlFlag, IDs/order/source rows use SqlInteger with checked Int32 where existing model requires it; nullable branches, query text and monetary conversions unchanged. Eight source regression cases added, not run; prior Convert already supported compatible integer widths, this prevents unrelated CLR coercion, not a newly reproduced crash. Scalar conversions and full repository/model-width audit still pending. No schema, DB, design, calculation or release changes.

# Функциональный аудит — 24.11.2026, этап 1

28.11.2026 ChatGPT/main (base fa912f2) — BUG-F54 PARTIAL: remaining indexed direct SQL Server typed-reader calls in 12 DB files hardened: PTO/package backup, letter/history backup, passports, metal warehouse reads/writes, procurement request, existing Excel update, SMR recovery, schema31 identity check and cost batch. Width-independent strict integer/flag reads, explicit NULL branches and exact schema identity comparison (=1) retained; checked metal lot count narrowing retained. 51 changed source lines, 12 source regression cases added. Static per-file checks only; no .NET/xUnit/SQL execution. Remaining: full repository scan including scalar conversions and int-based model boundaries; no status promotion, no DDL, database, design or release changes.


28.11.2026 ChatGPT/main (base 3497de0) — BUG-F54 and CTX-008/009 PARTIAL: strict SQL integer/flag reader conversions in 10 source files (102 direct reader conversions; explicit NULL branches retained), shipment COUNT_BIG narrowing now checked, extra KS clone ID required. Added archive/computed-rest guards in the existing serializable KS extra add/update/move/delete transactions (shared LoadExtra for the last three), same ownership and signature/lock checks retained. No SQL DDL, financial formulas, design, production access or release changes. Added 8 source projection cases, one count overflow case and one extra mutation source case; static source checks only, .NET build/xUnit/SQL Pilot not run. BUG-F54 still requires full repository scan and remaining model-width audit; CTX-008/009 still require other legacy writers and dependency/confirmation audit. No status promotion.

28.11.2026 ChatGPT/main (base 38f2bea) — PERF-022/023 PARTIAL; BUG-F15 CODE READY unchanged: requisites controls disabled before coherent snapshot/during write, duplicate save and normal window close blocked during acknowledgement; failure clears revision and keeps form disabled until reopen. Late closed-window updates suppressed. Financial KS-3 overview retains period caption; financial/group report reads use lifetime token for queued work, group export staging and publication cancel if closed before worker commit check. In-flight synchronous SQL/render and publication after commit check are not interrupted. Source regression cases updated/added; no .NET/Windows/SQL/Pilot execution or timing measurements. No database/schema, financial calculation, icons or release changes. Remaining Windows close/save, conflict, failed read, close-before-publication and real export acceptance.

27.11.2026 ChatGPT/main (base 3a62c2e) — SORT-01 / QA-16 PARTIAL: заголовок № не имел SortMemberPath; нативная WPF сортировка обходила временную проекцию. Смета: все постоянные столбцы направлены в read-only projection, цикл ASC/DESC/исходный, меню номера и сброса, единые индикаторы, сохраняются системы/комплектующие, фильтры, исходные Num/SortKey, SQL/экспорт без изменений. Номер естественный числовой; в группах сортируется по первому участнику, типовые секции сохраняются. Обычные негруппированные WPF ListCollectionView: сброс третьим нажатием только при единственном совпадающем нативном критерии; custom/multi-sort не трогаем. Добавлены Core regression scenarios; Windows build/test/GUI и SQL Pilot не запускались. Приёмка: три клика, меню и стрелки, группировка/поиск/редактирование, 2500+ строк, исходные номера/порядок и экспорт до/после; проверить прочие таблицы отдельно. Не DONE.

### 29.11.2026 — живая приёмка BUG-F01..F25 (zcode-sess-bugf125) — 25/25 DONE
[Полный отчёт с сопоставлением критериев и evidence](ACCEPTANCE_BUGF01_F25_20261129.md). Прогоны: build 0 ошибок; xUnit 3160/3162 (2 падения — свежие регрессии параллельных коммитов вне этого scope: dc143141 заголовок поиска, f97f09f9 StagesDialog-контракт 8d03c5dc); SQL Pilot E2E 41 PASS/0 FAIL на одноразовой `GmcSmetaPilot_E2E_*` (2–3 клиента, rollback, unknown COMMIT, КС-3, этапы, undo, замена, корзина, OUTPUT-вставка); SQL-режим App.Checks на демо-БД exit 0, read-only, meta.rev постоянен. **Найден и исправлен реальный дефект фикса F12**: SetProc выполнял UPDATE при открытом reader (MARS off) — любая правка существующей строки закупки падала; строка читается до закрытия reader (коммит 68dc3b10). Фикстура E2E дополнена таблицами spec_revisions/attachments/price_history/agreements/agreement_files/access_lists/trash.

Срез main: 4c16464ecba4f5b6853cb61d67863a81b337418d. Статический аудит C#; эталон Python 0.66.4 (python/sql-server-current/smeta/ui/cost_summary_view.py). Рабочая БД не использовалась, Windows build и SQL live не запускались. Ниже дефекты кода и воспроизводимые сценарии, не отметки о пройденных тестах. При исправлении перепроверить свежий main, чтобы не дублировать параллельные задачи.

## BUG-F01 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: три пустые вкладки себестоимости в договоре/ДС
- EstimateView.xaml.cs:333–375, 412–450: договор переходит на общие панели КП.
- EstimateView.Materials.cs:109, EstimateView.CostSummary.cs:148, EstimateView.CostTotals.cs:64: early return по _isContract блокирует запрос.
- Воспроизведение: подписанный Д23-01-25-ОВ, 2с, 74 позиции, 11 систем; открыть себестоимость. Ожидание: данные и суммы независимо от locked, ограничения редактирования как в Python. Факт: пустая сетка и плитки.
- Исправление: устранить устаревший запрет во всех трех загрузчиках; проверить доступность команд, SQL-политику locked и чтение архива/ДС.
- Приемка: непустые КП, main, dop, подписанные/неподписанные; нулевая смета; возврат с закупок/выдачи; быстрый переход между документами; равенство Python на одной БД.

## BUG-F02 — P0 — исправлено в коде, Windows/SQL-приёмка открыта: свернутая система исключается из денежных итогов
- EstimateView.CostSummary.cs:312–322, 365–381. continue стоит перед накоплением четырех сумм.
- Воспроизведение: в Сводной по системам записать итог материалов/работ, свернуть одну группу. Факт по коду: ее суммы исчезают из итоговой строки и плиток. Ожидание: сворачивание меняет только видимость деталей.
- Исправление: накопить суммы независимо от свернутости. Не менять смысл фильтра.
- Приемка: все 4 суммы, общая маржа и итог идентичны при раскрытии/сворачивании одной/всех систем, с фильтром и без, с транспортом и доп. расходами. Проверить Excel-экспорт свернутого вида на соответствие Python.

## BUG-F03 — P1 — исправлено в коде сводной, Windows/SQL-приёмка открыта: свежая ревизия вместо ревизии отображенного снимка
- EstimateView.CostSummary.cs:146–169, 875–881, 1074–1081, 1118–1125. Загрузка не сохраняет ревизию снимка, изменение перечитывает meta.rev прямо перед записью. SqlServerCostSummary.cs:240–334 проверяет переданную ревизию, но не знает, на какой версии основана команда пользователя.
- Сценарий: A открывает сводную, B меняет ту же позицию, A вводит цену по старой строке. При чтении новой ревизии до записи A может перезаписать B без предупреждения. Проверить на двух клиентах.
- Исправление: чтение согласованного снимка с ревизией (сверить подход MaterialsSnapshotReady в EstimateView.Materials.cs:89–143); проверять именно ревизию снимка, общий механизм очереди записи, отказ и сверка при конфликте. Не присваивать произвольную свежую ревизию после операции.
- Приемка: конфликт двух клиентов, смена контекста в диалоге, изменение базы между чтением и записью, ошибка readback.

## BUG-F04 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: частичное сохранение групповых правок
- EstimateView.CostSummary.cs:889–951 и EstimateView.Materials.cs:895–961: циклы SaveSummaryCell по ids, каждый вызов записывает самостоятельно (SqlServerCostSummary.cs:240–334). При ошибке в середине предыдущие строки уже сохранены. Противоречит csharp/AGENTS.md:15.
- Сценарий: отредактировать группу из нескольких строк, вызвать конфликт/ошибку на второй записи; проверить первую запись, статус, откат и undo.
- Исправление: одна атомарная пакетная SQL-транзакция, проверка всех ID/locked/rev, журнал/undo одной операции. Отдельно проверить qty для объединенных строк, сверить смысл с Python.
- Приемка: отказ на любой строке оставляет все исходные значения, успех изменяет все целевые строки; Ctrl+Z возвращает весь пакет; обновление UI после отказа.

## BUG-F05 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: ложный успех сохранения транспорта
- EstimateView.CostSummary.cs:973–983 вызывает SaveTotalsFieldAsync, затем без проверки результата выводит «Транспорт сохранён».
- EstimateView.Header.cs:344–378 ловит исключение и выставляет _saveError, при Saved=false выставляет _serverConflict, но возвращает Task без результата.
- Сценарий: конфликт ревизии или отказ SQL на изменении розницы транспорта. Факт по коду: статус отказа может быть затерт сообщением успеха.
- Исправление: возвращать явное подтверждение (SaveResult/типизированный outcome), не выводить успех до подтверждения; неизвестный COMMIT — сверка, без автоповтора.
- Приемка: отказ, исключение до COMMIT, потеря подтверждения COMMIT, успешная запись, статус и актуальное значение после перечитывания.

## BUG-F06 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: ложный успех в Итогах при исключении SQL
- EstimateView.CostTotals.cs:265–291 проверяет _serverConflict после SaveTotalsFieldAsync; исключение в EstimateView.Header.cs:365–368 меняет только _saveError, поэтому возможно безусловное «Сохранено».
- Сценарий: отказ соединения при сохранении расхода; после восстановления чтения проверить сумму и статус.
- Исправление и приемка совместно с F05; проверить также защиту закрытия окна и блокировку следующей записи при неизвестном COMMIT.

## BUG-F07 — P2 — исправлено в коде, Windows/SQL-приёмка открыта: SQL-соединения без детерминированного освобождения
- EstimateView.CostSummary.cs:1081,1125: Revision(Open(...)) без using, в отличие от соседнего чтения revision. Риск удержания соединений до GC.
- Исправление: не перечитывать чужую ревизию вместо результата транзакции (F03); где чтение необходимо — using. Проверка повторных операций и числа активных соединений.

## Следующая очередь проверки (гипотезы, не подтвержденные дефекты)
- КС-2/КС-3: смена акта во время сохранения; подпись/отмена; групповые акты, скидки, НДС, сверхобъемы, печать/экспорт.
- Закупки и выдача: договор/ДС, одна позиция в нескольких движениях, отмена и повторная выдача, ошибки и потеря COMMIT, суммы и остатки.
- Смета/импорт/экспорт: обновление существующей сметы, откат, сопоставление одинаковых позиций, цены с НДС, сохранение этапов, защита подписанных договоров.
- Архив/корзина/восстановление: ссылки на акты, выдачу, зависимости, повторное удаление/восстановление.
- Навигация: смена объекта, отмена старых асинхронных загрузок, stale cache, ошибки загрузки, закрытие при несохраненных правках.
- Реквизиты, документы, склад, ПТО: сверка с Python; отдельные тесты на ошибку SQL, конкуренцию и неполные записи.

Прогон после исправлений: dotnet build csharp/GmcSmeta.slnx; dotnet test csharp/GmcSmeta.slnx; Windows UI на отдельной GmcSmetaPilot_*; сравнение с Python на одной и той же тестовой БД. Не считать статическую проверку runtime-приемкой.

### 24.11.2026 — исправление F01/F02
Убраны только устаревшие ограничения чтения _isContract в трех загрузчиках. Существующие ограничения редактирования locked и SQL-политики не изменены. Суммы группы накапливаются до проверки свёрнутости. Добавлены source-level регрессии; статические проверки измененных блоков выполнены. Windows build, xUnit, SQL Pilot и визуальная приёмка не выполнены. F03–F07 остаются открытыми.

### 24.11.2026 — исправление F05/F06
SaveTotalsFieldAsync возвращает bool, потребители прекращают сценарий успеха при false, SQL-исключение блокирует очередную запись до сверки и сохраняет guard закрытия. Убраны безусловные надписи успеха из сводной/итогов после записи. Добавлены статические регрессии. Windows build, xUnit, SQL Pilot и GUI не запускались. F03, F04, F07 открыты (снимок ревизии и массовые транзакции требуют отдельного блока).

### 24.11.2026 — F03/F07
Сводная читает согласованный снимок через одно using-соединение, сохраняет его revision, проверяет актуальность перед правкой/после диалога, использует общий writeLock, pendingWrites и guard закрытия. Транспорт также пишет с revision снимка. Наценка/перенос СМР возвращают ревизию собственной транзакции, прежние методы-обёртки сохранены. Отказ/исключение ведёт к обязательной сверке, без повторной записи. F04 ещё открыт: группы пока пишутся последовательно. Проверить аналогичную привязку снимка вкладки «Итоги» отдельно. Статические проверки изменённых блоков выполнены; Windows build/xUnit/SQL Pilot не запускались.

### 24.11.2026 — F04
Общие панели Materials/Summary используют SaveSummaryCells вместо циклов отдельных COMMIT, включая индивидуальные цены по наценке. Вынесена общая SaveCellCore без собственной транзакции: формулы, каталог, area-parent, история и неподписанные акты остаются по прежнему алгоритму. Проверка принадлежности теперь внутри общей транзакции. При отказе любой строки Dispose откатывает пакет, один bump/COMMIT при успехе. Добавлены source-level проверки и SQL Pilot сценарий отката. Сборка, xUnit и SQL Pilot не запускались. Проверить отдельно историческое окно CostSummaryPane и реальный Ctrl+Z/массовые правки 2500+ на тестовой БД.

## BUG-F08 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: устаревшие данные модальных команд КС-2
- ActsEditorView.xaml.cs: DeleteAct_Click, Props_Click/SavePropsAsync, AddExtra_Click, EditExtraDialog: диалог захватывал реквизиты/строки, а запись использовала текущие ID и ServerRevision после диалога. При обновлении в период подтверждения возможна запись по другому снимку. Пакет SaveBatchAsync не проверял ActWritePending.
- Исправление: захват connection/contract/act/revision, повторная проверка перед записью, запрет старой команды, SQL получает захваченные значения. Пакет объёмов отказывается при занятом редакторе.
- Приёмка: открыть свойства/добавление/редактирование/удаление, изменить ревизию/акт до подтверждения, убедиться в отказе без SQL-записи. Повторить на двух клиентах.

## BUG-F09 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: редактирование строки вне сметы читает WPF контролы из worker
- EditExtraDialog: nameBox.Text и unitBox.Text читались внутри Task.Run, что нарушает thread affinity WPF и может привести к InvalidOperationException.
- Исправление: захватить текст на UI-потоке, передать только значения в SQL worker. В AddExtra_Click дополнительно восстановлен выбор системы из текущей строки (ранее всегда первая).
- Приёмка: изменить название/единицу/цену строки вне сметы; добавить строку в непервую выбранную систему; проверить подписанные акты и принадлежность.

## BUG-F10 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: неполное перечитывание после сохранения КС-2
- RefreshChangedRowsAsync и ReloadActAfterSave перечитывают только лист/список актов без проверки meta.rev до/после, не обновляют _details/_totals/_sharedExtraIds. Возможны устаревшие суммы СМР в последующей записи SaveDraft и несогласованный снимок.
- Исправить через согласованный ReadActSnapshot или проверенное точечное чтение той же ревизии; сохранить позицию/выделение и не перезаписывать чужие изменения. Сценарий: изменить объём при СМР по позициям, затем транспорт/свойства; проверить итог; конкурентное изменение во время readback.

Статические проверки F08/F09 выполнены; Windows build/xUnit/SQL Pilot не запускались. Рабочая БД не затронута.

### 24.11.2026 — F10
После одиночного сохранения объёма readback выполняет ReadActSnapshot на worker, требует совпадения ревизии собственного COMMIT, обновляет _details, _totals, _actsRevision и общие extra ID вместе с листом, сохраняет точечное обновление сетки. При конфликте запрещает новые записи и переход к следующей строке до обновления. После массовой/структурной правки используется полноценный ReloadAsync с восстановлением выделения (в том числе после extra с пустой ревизией). Статические проверки выполнены; Windows build/xUnit/SQL Pilot не запускались. Проверить время перечитывания на 2500+ строках.

## BUG-F11 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: закупки принимают пустой список позиций
- SqlServerProcurement.SetProc: при пустом списке проходил scope-цикл, мог создаться новый поставщик, затем COMMIT с неизменённой meta.rev и статусом Saved=true. Нет выбранных позиций — записи не должно быть.
- Исправлено: отказ до открытия SQL при пустом/невалидном списке, проверка лимита 2500 до SQL, сохранён Pilot guard. Добавлен xUnit сценарий с недоступным сервером для проверки раннего отказа.
- Приёмка: пустой список с новым поставщиком не меняет поставщиков, закупки, журнал и ревизию. Проверить корректный пакет и лимит.

## BUG-F12 — P2 — исправлено в коде, Windows/SQL-приёмка открыта: источник закупки не меняется при неизменном поставщике/этапе
- SqlServerProcurement.SetProc: changes.Count == 0 проверялся до вычисления производного source, поэтому повторный выбор того же поставщика/цехового этапа не исправлял устаревший buy/shop. В Python supplier/source обновляются отдельно.
- Исправлено: вычисление source и регистрация его изменения до no-op, проверка числа обновлённых записей. Правила определения buy/shop не изменены.
- Приёмка: существующая строка с supplier=Цех, source=buy; повторно установить Цех, проверить source=shop и новую ревизию; аналогично обычный поставщик, явный source и неизменённая корректная строка.

Статические проверки F11/F12 выполнены, xUnit/SQL Pilot/Windows build не запускались. Рабочая БД не затронута.

## BUG-F13 — P0 — исправлено в коде, Windows/SQL-приёмка открыта: одиночная КС-3 включает суммы соседних актов группы
- ActsEditorView.SingleActPackage: после расчёта полной группы заменялись только PeriodNet/Vat/Gross/Acts, но YearNet/SinceStartNet и Key сохранялись от группы. Использовался старый ActInfo из UI с новыми строками из SQL.
- Исправлено: отдельный CalculateSingle, обычные накопительные суммы по актам выбранного документа до текущего, импортированный gross opening по предыдущим группам и только выбранному текущему акту (Python acts.ks3_figures/ks3_gross_cumulative). Номер одиночной КС-3 — номер акта. Общий отчёт и одиночная выгрузка используют одну функцию. Чужой ID отклоняется.
- Приёмка: акты 2.1 и 2.2 в договоре/ДС, одиночная и групповая КС-3, начальный остаток, год, НДС; сравнить экран/Excel/PDF с Python. Добавлены два xUnit сценария.
26.11.2026: прошли целевые xUnit для CalculateSingle и синтетические проверки
КС-3. Остаётся парная приёмка экрана и экспорта на изолированной SQL.
[Результаты](KS_EXPORT_PARITY.md#сверка-скидок-и-разбивки--26112026).

## BUG-F14 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: несогласованный снимок экспорта КС
- SqlServerKsPrintData.Read: scope, суммы, реквизиты, строки читались разными соединениями без проверки meta.rev; возможен смешанный финансовый документ при изменении коллегой. Аналогично Ks3Figures.
- Исправлено: общий connection и проверка непустой ревизии до/после всех чтений; для группового отчёта максимум два чтения, для одиночной выгрузки обязательна исходная ревизия отображённого акта (после диалога повторная проверка). При конфликте файл не записывается. Scope.Read также проверяет согласованность для общего списка.
- Приёмка: изменить цену/объём/реквизиты вторым клиентом во время чтения или открытого SaveFileDialog. Не допустить смешанной выгрузки; сверить XLSX/PDF/ВОР.

Историческая запись 24.11.2026: выполнены статические проверки F13/F14. Для F14 приёмка с двумя SQL-клиентами ещё открыта. Рабочая БД не затронута.

## BUG-F15 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: устаревшие реквизиты КС получают свежую ревизию
- KsRequisitesWindow.OnLoaded сначала читал Values, затем открывал другое соединение и получал текущую meta.rev. При параллельной записи между этими чтениями Save мог перезаписать чужие реквизиты.
- Исправлено: ReadSnapshot на одном соединении с проверкой meta.rev до/после, повтор чтения не более одного раза. Запись использует захваченную revision, при отказе/неизвестном исходе блокируется до повторного открытия окна. Ввод не перезаписывается автоматически.
- Приёмка: два окна реквизитов, изменить заказчика в первом при загрузке второго, затем сохранить второй; отказ либо согласованный снимок, нет тихой перезаписи. Проверить ошибку соединения после COMMIT и повторное открытие.

Статические проверки F15 выполнены; Windows build/xUnit/SQL Pilot не запускались. Рабочая БД не затронута.

## BUG-F16 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: Ctrl+Y теряет историю после успешного Ctrl+Z
- SqlServerUndo.Apply изменял meta.rev, но возвращал только снимок. EstimateView.UndoRedoAsync не обновлял _serverRevision; ReloadDocumentAsync ошибочно распознавал собственный COMMIT как чужой и очищал историю Undo/Redo.
- Исправлено: результат собственной транзакции содержит committedRevision, UndoManager передаёт её UI до readback, без дополнительного чтения свежей meta.rev. Сохранены предыдущие сигнатуры DoUndo/DoRedo. При чужой ревизии история по-прежнему очищается.
- Приёмка: изменить цену, Ctrl+Z, Ctrl+Y, несколько шагов; затем правка вторым клиентом. Добавлен xUnit тест передачи ревизии и проверки чужого изменения.

## BUG-F17 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: неизвестный результат Undo не защищает закрытие и не запускает сверку
- EstimateView.UndoRedoAsync при исключении возвращался до ReloadDocumentAsync и без guard закрытия; UndoAwareWriteLock также создавал лишний undo-baseline перед самой отменой. SaveHost_Closing игнорировал некоторые ошибки записи.
- Исправлено: закрытие блокируется во время Undo/Redo, после неизвестного исхода сохраняются _saveError/_saveAwaitingReadback, история сбрасывается, readback и таймер запускаются. Для Undo используется тот же semaphore без создания снимка. Guard учитывает ошибки/конфликт.
- Приёмка: потеря соединения перед/во время COMMIT, попытка закрыть окно и повторить Undo; успешное обновление сбрасывает блокировку. Рабочая БД не затронута.

Статические проверки F16/F17 выполнены; Windows build, xUnit и SQL Pilot не запускались.

## BUG-F18 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: режим этапов пишет по ревизии не своего снимка
- EstimateView.InlineStages.cs / .Batch.cs: StageTable проверял изменение meta.rev во время чтения, но выбрасывал её; запись после модального подтверждения использовала текущую _serverRevision. При неудаче чтения старый снимок оставался доступен. SQL сравнивал выбранные объёмы, но свежая ревизия не гарантировала соответствие остальных данных предпросмотра.
- Исправлено: снимок содержит непустую Revision; разрешение правки только при совпадении с _serverRevision; старый снимок инвалидируется до чтения. После подтверждения проверяются тот же снимок, колонка/выделение и актуальность; SQL получает revision снимка.
- Приёмка: изменение соседней системы, блокировка этапа, смена состава этапов или выделения во время диалога — отказ без записи; проверить одиночный ввод, распределение/возврат 2500 строк, остатки.

## BUG-F19 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: распределение этапов не блокирует записи после неизвестного COMMIT
- SaveInlineStageCell / RunSelectedStageBatchAsync останавливают таймер, не подключают guard закрытия, исключение только показывает статус. После успеха перечитывают только этапы, но не общий документ и историю. После ошибки чтения batch может показать «Готово».
- Исправлено: общий writeLock, guard закрытия, pendingWrites, ошибки блокируют новые записи, штатный ReloadDocumentAsync запускается таймером при завершении очереди; до сверки нет подтверждения окончательного успеха. Расчёт и SQL-транзакции этапов не изменены.
- Приёмка: SQL отказ/таймаут/потеря COMMIT, закрытие и повтор записи, смена окна; успешное обновление общей сметы и этапов, сверка остатков.

Статические проверки F18/F19 выполнены, Windows build/xUnit/SQL Pilot не запускались. Рабочая БД не затронута.

## BUG-F20 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: добавление Excel в открытую смету использует новую ревизию вместо подтверждённой
- EstimateView.Import.cs и .Import.Structured.cs: после чтения файла и подтверждения использовалась текущая _serverRevision, без проверки смены снимка/закрытия окна и успешного завершения редактирования; при исключении не блокировались следующие записи. Старый импорт не обрабатывал пустой лист RangeUsed=null.
- Исправлено: ревизия захватывается после успешного завершения редактирования, проверяется перед/после предпросмотра и внутри общего writeLock; прежняя целевая строка должна оставаться в _rows. Обе ветки используют guard закрытия, отказ/неизвестный исход блокируют запись и запускают общий readback. Пустой лист не вызывает NullReferenceException. Существующие алгоритмы импорта, финансовые формулы и SQL-транзакции не изменены.
- Приёмка: обычная и структурная вставка, пустой лист, отмена, смена/закрытие документа, изменение сметы другим клиентом при чтении Excel, SQL таймаут, 2500+ строк. Отдельный сценарий обновления существующих позиций (не append) остаётся в очереди аудита.

Статические проверки F20 выполнены; Windows build/xUnit/SQL Pilot не запускались. Рабочая БД не затронута.

## BUG-F21 — P0 — исправлено в коде, Windows/SQL-приёмка открыта: замена строк могла удалить чужие позиции и падала на неверной SQL-колонке
- SqlServerPaste.ReplaceRows: проверялся только первый ID удаления, остальные передавались в DeleteReplaced без contract scope; обновление 1:1 могло молча пропускать отсутствующую строку. SectionOfFirstDelete выбирал sy.system_id вместо p.system_id. SectionsOf создавал до 5000 параметров при лимите SQL Server 2100.
- Исправлено: до записи валидируются ВСЕ уникальные верхние позиции текущего договора, вне КП исключены, выборка по 500 ID; разделы берутся из подтверждённой карты. Дополнительная проверка scope/родителя детей в DeleteReplaced, отказ откатывает всю транзакцию. Старый ошибочный запрос исключён.
- Приёмка: 1:1, замена с другим числом, 2500+ позиций, чужой/удалённый ID, комплектующие, КС и фиксированные выдачи. Не допустить изменения чужого договора.

## BUG-F22 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: буфер и замена используют изменившийся снимок; замена теряет ревизию COMMIT
- EstimateView.Clipboard: общая ClipboardRows читалась на worker после ожидания writeLock, замена после диалога использовала текущую ревизию; обе ветки ReplaceRows не обновляли _serverRevision. Нет close guard, исключения не блокировали дальнейшие записи.
- Исправлено: фиксированный массив буфера и исходная revision, проверка состояния до/после подтверждения и внутри общей очереди, подтверждённая revision обеих веток ReplaceRows, guard и readback. История Ctrl+Z не должна ошибочно сбрасываться. Восстановление формул/СМР при копировании — отдельная задача, в этом блоке не менялось.
- Приёмка: Ctrl+C/V/D/Shift+V, смена буфера/выделения во время ожидания, конкурентное изменение, неизвестный COMMIT, Undo/Redo. Статические проверки выполнены; Windows/SQL не запускались.

## BUG-F23 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: команды корзины используют свежую ревизию вместо списка, неизвестный COMMIT допускает повтор
- TrashWindow: List и ReadRevision не связаны; при неудачном обновлении оставались доступными старые кнопки, Forget игнорировал false; двойной щелчок по пустой области/заголовку мог восстановить ранее выбранную строку. Forget не различал неизвестный COMMIT.
- Исправлено: ReadSnapshot на одном соединении, revision до/после; обе команды используют ревизию отображаемого списка. Неудачная загрузка отключает кнопки; неизвестный COMMIT блокирует операции в текущем окне даже после перечитывания. Forget обрабатывает отсутствие записи и проверяет число удалённых строк; подтверждение содержит название. DoubleClick только по строке.
- Приёмка: параллельное восстановление/удаление, ошибка чтения, сбой COMMIT, пустая область/заголовок, сохранность защищённых снимков. Повторное открытие окна — только после ручной проверки неизвестного исхода. SQL-алгоритм восстановления не изменён.

Статические проверки F23 выполнены; Windows build/xUnit/SQL Pilot не запускались. Рабочая БД не затронута.

## BUG-F24 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: Ctrl+C/V/D теряет формулы и цену СМР по позиции
- EstimateReader не читал p.formulas, RowToCopied всегда передавал пустую строку формул. CopiedRow не имел WorkPrice, InsertRowsAt записывал work_price=NULL даже в режиме СМР по позициям.
- Исправлено: formulas читаются в том же батче сметы, передаются в CopiedRow и SQL; отдельное копирование комплектующей сохраняет её formulas, вложенные комплектующие сохраняют прежнюю семантику Python (без собственных цен/формул). WorkPrice добавлен как необязательное поле внутренней копии, SQL переносит исходное значение. В отличие от Python 0.66.4, цена СМР намеренно сохраняется — чтобы дубликат не менял финансовый смысл. Внешний TSV не получает автоматически цену СМР. Другие дополнительные поля (basis, area, work_sell/work_cost и т.п.) пока не менялись.
- Приёмка: КП с формулой qty/price/work_price, ненулевой СМР, Ctrl+C/V между документами и Ctrl+D, проверить числа, формулы SQL, итог СМР и Undo/Redo.

## BUG-F25 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: неверный OUTPUT пакетной вставки
- SqlServerPaste.InsertRowsAt: INSERT ... SELECT использовал OUTPUT INSERTED.id, p.idx; источник SELECT недоступен в OUTPUT обычного INSERT SQL Server. Это препятствует сопоставлению новой строки с её комплектующими.
- Исправлено: insert-only MERGE ON 1=0 с OUTPUT source.idx, INSERTED.id, по существующему шаблону SqlServerExcelExistingUpdate. Сохранены порядок, транзакция и каталог; проверяется также число вставленных комплектующих, иначе полный откат.
- Приёмка: копирование 1/2500 позиций, дубли имён, по несколько комплектующих, пустой набор детей, ошибка вставки; проверить parent_id, order, итог и отсутствие частичной записи.

Статические проверки F24/F25 выполнены; Windows build, xUnit, SQL Pilot не запускались. Рабочая БД не затронута.

## BUG-F26 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: повтор Excel safe-update проверял COMMIT и Undo разными соединениями
- SqlServerExcelExistingUpdate.Apply: fast path WasCommitted → WasUndone → Revision выполнялся вне общей блокировки; конкурентная отмена могла попасть между чтениями, а возвращённая свежая ревизия не принадлежала исходной операции. Вторая ветка точного повтора не проверяла Undo и читала revision после COMMIT.
- Исправлено: lock meta.rev → проверка журнала → проверка Undo и версионированного evidence в одной serializable-транзакции. Для точного повтора возвращается исходная AfterRevision без новых записей; чужая ревизия не подменяет receipt. Для новой операции проверяется plan.Revision до записи. Неоднозначные/дублирующиеся записи и старые операции без доказуемого snapshot отклоняются (требуют ручной сверки); другой план по тому же файлу по-прежнему запрещён. UI проверяет Saved и различает подтверждение операции от утверждения о новом импорте.
- Приёмка: применить план, повторить тот же, проверить отсутствие новых строк/записей журнала, изменить сторонний документ (receipt остаётся исходным), Undo и повтор старого плана, два клиента одновременно, отказ при старом журнале без snapshot. Сверка фактического результата COMMIT на SQL Pilot обязательна.

Статические проверки F26 выполнены; Windows build/xUnit/SQL Pilot не запускались. Рабочая БД не затронута.

## BUG-F27 — P1 — DONE (30.11.2026): изменение реквизитов допускает некорректные связи ДС
- UpdateContract не проверял исходный договор, self-link, тип, дату, НДС. Возможна привязка к чужому объекту, ДС, этапу, самому себе или перенос подписанных КС при смене типа/привязки.
- Исправлено: проверка формата до SQL; при изменении связи — EnsureBaseContract в транзакции, как при создании; запрет превращения родителя с зависимыми документами в ДС; запрет смены типа/связи при подписанных актах самого документа. Не изменён существующий вариант выбора полного КП в качестве основы. Старые непривязанные ДС допускают редактирование прочих полей без принудительной миграции. Перенос между корректными родителями разрешён для неподписанного документа без подписанных КС.
- Приёмка: перепривязка ДС к другому договору объекта; чужой/self/этап/ДС; документ с подписанным КС; создание пустого ДС; legacy без связи; сверка КС-3. Добавлен xUnit тест ранней валидации.

Приёмка 30.11.2026: DONE — [Приёмка SQL/WPF, исправлены два отсутствующих @id](ACCEPTANCE_BUGF27_F28_20261130.md). Все исходные сценарии выполнены на одноразовом SQL Pilot; Release/xUnit/offline WPF PASS.

## BUG-F28 — P1 — DONE (30.11.2026): серверные команды меняют архивный объект и его этапы
- UpdateObject, UpdateContract, SetKpPhase, SetContractLocked полагались на UI; StageGuardProblem/RequireEditableFull не проверяли архив; CreateStage не проверял kind полного документа. Повтор архивирования сбрасывал архивную дату. Rename читал реквизиты до ревизии. CheckRevision принимал пустой meta.rev.
- Исправлено: запрет этих изменений в архиве на SQL-слое, проверка принадлежности этапа объекту родителя, CreateStage использует RequireEditableFull; повтор archive/unarchive без изменений не меняет дату/журнал/rev. Rename захватывает revision до чтения. Пустая ревизия отклоняется.
- Приёмка: прямые вызовы на архивном объекте, создание этапа договора/ДС, повреждённая связь этапа, повтор архивирования после смены года, восстановление из архива и обычные операции. Остальные сервисы архива требуют отдельного аудита; глобальная блокировка всех операций не заявляется.

Исторически до 30.11 были выполнены только статические проверки; фактическая приёмка теперь завершена, см. отчёт выше. Рабочая БД не затронута.

Приёмка 30.11.2026: DONE — [Приёмка SQL/WPF, исправлены два отсутствующих @id](ACCEPTANCE_BUGF27_F28_20261130.md). Все исходные сценарии выполнены на одноразовом SQL Pilot; Release/xUnit/offline WPF PASS.

## BUG-F29 — P0 — исправлено в коде, Windows/SQL-приёмка открыта: отмена выдачи удаляет несогласованные движения
- 29.11.2026: добавлена адресная регрессионная проверка; фактическая приёмка не выполнена. [Отчёт](ACCEPTANCE_PROCUREMENT_SHIPMENT_20261129.md).
- Unfix проверял лишь kind движения, затем удалял все out по shipment_id; при дублирующих, отсутствующих, отличающихся по количеству или чужих движениях мог изменить склад на неверную величину. Повтор Fix уже проведённой ведомости не проверял целостность.
- Исправлено: FixedLedgerProblem в той же serializable-транзакции проверяет полное соответствие строк и движений (1:1, qty, kind, принадлежность объекту, нет orphan, нет пустой ведомости). При несоответствии отказ без записи. Unfix очищает fixed_by вместе с fixed_at. Существующее разрешение пользователем сверхостатка не менялось.
- Приёмка: обычное Fix/Unfix, повреждённый/лишний/отсутствующий out, дубли, qty mismatch, чужая позиция, пустой fixed; сверить движения и остаток до/после отказа. Рабочую БД не использовать.

## BUG-F30 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: экспорт ведомости смешивает ревизии и пропускает чужие строки
- 29.11.2026: добавлена адресная регрессионная проверка; фактическая приёмка не выполнена. [Отчёт](ACCEPTANCE_PROCUREMENT_SHIPMENT_20261129.md).
- SqlServerShipmentPrintData.Read читал шапку и строки отдельно без проверки meta.rev, фильтр c.object_id мог молча убрать повреждённую строку. UI использовал свежий SQL-снимок вместо ревизии выбранной ведомости после диалога сохранения.
- Исправлено: revision до/после чтения, проверка ожидаемой ревизии для XLSX/PDF, сверка полного числа строк. При несоответствии экспорт прекращается до записи файла. Сигнатура старого вызова остаётся совместимой (опциональная revision).
- Приёмка: изменение шапки/строк вторым клиентом при открытом SaveFileDialog, повреждённая ссылка, сравнение XLSX/PDF и экрана. Статические проверки выполнены; Windows/SQL не запускались.

## BUG-F33 — P1 — DONE (01.12.2026): заполнение СМР из справочника сбрасывает историю отмены и меняет revision без фактических правок
- FillWorkFromCatalog не возвращал revision собственной транзакции, всегда менял meta.rev, пропускал неуспешный UPDATE, не имел Pilot guard. UI не фиксировал исходную ревизию, не защищал закрытие и неопределённую запись.
- Исправлено: совместимый wrapper + FillWorkFromCatalogWithRevision с обработанными/изменёнными строками, собственная revision, без bump при отсутствии изменений. SQL проверяет Pilot, архив, locked, полноту UPDATE; синхронизация неподписанных актов ограничена договором. UI использует исходную revision и общий readback/close guard.
- Приёмка: заполнение только пустых цен, повтор без изменений, Ctrl+Z/Y, подписанный/архивный документ, чужое изменение и сбой COMMIT; сверить цены и неподписанные КС.

Приёмка 01.12.2026: DONE — [SQL, штатный WPF, Undo/Redo, guards и отказ COMMIT](ACCEPTANCE_BUGF33_20261201.md). Прикладной код/v1.22.0 не менялись; релиз/установка не выполнялись.

## BUG-F34 — P1 — DONE (30.11.2026): перенос СМР по системам округлял каждую строку вместо итога
- Python cost_summary_view._transfer_smr использует SUM(work_sell*qty) и round(total,2), C# — SUM(ROUND(work_sell*qty,2)). На дробных объёмах возникает финансовое расхождение, например три строки по 0,333 × 1 руб. дают 0,99 вместо 1,00.
- Исправлено: сумма без промежуточного округления, PythonRound итога каждой системы, проверка числа записей системы/документа. Системы без рассчитанных цен сохраняют прежние суммы, как в Python. Режим и существующие правила этапов не менялись.
- Приёмка: дробные количества, цены с более чем двумя знаками, несколько систем и системы без цен; сравнить итог SQL с эталоном Python.

Историческая запись до приёмки (F33 закрыт 01.12.2026, см. отчёт выше): F33 оставался открыт; для F34 SQL-приёмка завершена 30.11.2026 (см. отчёт). Рабочая БД не затронута.

Приёмка 30.11.2026: DONE — [SQL: Python rounding, 501 строка, rollback, NULL/0 и Undo/Redo](ACCEPTANCE_BUGF34_F35_20261130.md). Прикладной код уже реализован, подтверждён реальными SQL-сценариями.

## BUG-F35 — P1 — DONE (30.11.2026): массовая наценка/очистка СМР молча пропускала чужие ID и не различала NULL/0
- ApplySmrMarkupWithRevision: отсутствующие/чужие позиции отфильтровывались без отказа, NULL work_sell превращался в 0 и наценка -100% не устанавливала явный ноль; meta.rev менялась без изменения цены. Серверная проверка locked/архива отсутствовала.
- SetWorkUnitPrices: некорректные ID удалялись из входного набора, чужие строки молча игнорировались. Исправлено: строгая валидация набора и диапазона, проверка всех целей каждого чанка в той же транзакции, отказ с полным откатом, корректное различение NULL/0, отсутствие bump при no-op. Для внутреннего учёта work_cost/work_sell в SetWorkUnitPrices сохранена существующая возможность работы с подписанными сметами; архив запрещён. Используется единая Pilot-проверка.
- Приёмка: наценка -100% с NULL sell, повтор без изменений, чужой/пропавший ID в последнем чанке, >500 строк, архив/подписанная наценка, обычная очистка внутренних цен подписанного документа, сверка undo.

Приёмка 30.11.2026: DONE — [SQL: Python rounding, 501 строка, rollback, NULL/0 и Undo/Redo](ACCEPTANCE_BUGF34_F35_20261130.md). Прикладной код уже реализован, подтверждён реальными SQL-сценариями.

## BUG-F36 — P2 — DONE (30.11.2026): переименование справочника допускает пустое имя, усечение единицы и ложную ревизию
- UpdateCatalogItem передавал единицу как NVARCHAR(32), но ключ вычислялся по неограниченной строке. Возможен ключ, не соответствующий сохранённой единице, а также пустое имя. Исправлено: проверка перед SQL, обрезка внешних пробелов и отказ при длине единицы >32, корректная обработка неизменившегося имени/единицы. Слияние и сохранение истории не менялись.
- Приёмка: пустое имя, 33 символа в единице, повтор сохранения без правок, обычное переименование и слияние с сохранением истории.

Историческая запись до фактической приёмки; F35 принят предыдущим блоком, F36 принят 30.11.2026, см. профильные отчёты. Рабочая БД не затронута.

Приёмка 30.11.2026: DONE — [SQL: имя/32–33 символа/no-op/слияние и история](ACCEPTANCE_BUGF36_20261130.md).

## BUG-F41 — P0 — исправлено в коде, Windows/SQL-приёмка открыта: при конфликте имён приказ мог удалить чужой файл
- 29.11.2026: статическая сверка и конкретные сценарии отказа SQL/файлов; фактическая приёмка не выполнена. [Отчёт](ACCEPTANCE_FILE_RECOVERY_20261129.md).
- UniquePath выбирал свободное имя до создания. Если другой клиент занимал имя до FileMode.CreateNew, catch OrdersWindow удалял current, хотя файл не принадлежал текущему выпуску. FillDocx также публиковал неполный DOCX до окончания записи.
- Исправлено: FillDocx формирует временный файл в той же папке, фиксирует владение, публикует без перезаписи только после успешной записи. Cleanup приказов касается исключительно успешно опубликованных этим выпуском файлов. При неизвестной регистрации файлы сохраняются, кнопка выпуска блокируется до повторного открытия окна.
- Приёмка: два клиента одновременно выбирают одно имя, конфликт Move/CreateNew, сбой заполнения шаблона, ошибка второго приказа в пачке, обрыв при COMMIT. Чужие файлы должны остаться неизменными.

## BUG-F42 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: допуски и приказы использовали устаревшие реквизиты и допускали повтор после неопределённой регистрации
- Приказы читали объект и организации отдельно от сотрудников; окно допуска после Reload могло иметь актуальную revision со старыми реквизитами. Export_Click игнорировал результат CommitEdit. Предупреждение о неопределённом COMMIT не запрещало повтор.
- Исправлено: перед генерацией сравнивается revision отображённых данных, реквизиты объекта и компаний с текущими; регистрация списка использует захваченную revision. Проверяются CommitEdit ячейки/строки; при неподтверждённой записи повторный экспорт блокируется в текущем окне. Это консервативная блокировка: перед повторным открытием необходимо сверить историю и файл. SQL проверяет revision при регистрации.
- Приёмка: редактирование компании/объекта вторым клиентом, смена данных после диалога, невалидное редактирование таблицы, неопределённая регистрация и повторное открытие. Статические проверки выполнены; Windows и SQL Pilot не запускались. Рабочая БД не затронута.

## BUG-F43 — P0 — исправлено в коде, Windows/SQL-приёмка открыта: потеря файлов писем при неопределённом COMMIT
- 29.11.2026: статическая сверка и конкретные сценарии отказа SQL/файлов; фактическая приёмка не выполнена. [Отчёт](ACCEPTANCE_FILE_RECOVERY_20261129.md).
- AddFile/Build удаляли оригинал или выпуск при любом исключении SQL, даже после возможной фиксации. AddFile мог удалить чужой файл при коллизии пути. MarkSent сбрасывал состояние отправки даже при неизвестном исходе.
- Исправлено: отдельное LetterCommitUncertainException на фазе COMMIT записи; сохранение опубликованных оригиналов/выпусков, учёт владения временным и опубликованным файлом. При неизвестном исходе редактор прекращает пакет вложений и блокирует повтор Save/Build/Send через TrySave; закрытие разрешено для сверки. При обычном отказе до COMMIT прежняя очистка сохранена; статус отправки восстанавливается до исходного.
- Приёмка: обрыв сети при COMMIT вложения/выпуска/отправки, проверка истории и файлов, коллизия имени, обычный rollback, закрытие и повторное открытие. Потенциальные сиротские файлы оставлены намеренно.

## BUG-F44 — P0 — исправлено в коде, Windows/SQL-приёмка открыта: восстановление архива писем могло удалить восстановленные файлы после фиксации SQL
- 29.11.2026: статическая сверка и конкретные сценарии отказа SQL/файлов; фактическая приёмка не выполнена. [Отчёт](ACCEPTANCE_FILE_RECOVERY_20261129.md).
- RestoreBackup удалял каталог при любом исключении, включая неизвестный COMMIT и ошибку конструктора LettersArchive после подтверждённой записи SQL.
- Исправлено: отдельное исключение COMMIT восстановления и флаг подтверждённого SQL; восстановленные файлы не удаляются в обоих случаях, путь выводится пользователю. При ошибке до COMMIT прежняя очистка сохранена. Приёмка: пустой Pilot архив, потеря сети при COMMIT, ошибка повторного открытия после успешного восстановления, обычный rollback. Статические проверки выполнены; Windows build и SQL Pilot не запускались. Рабочая БД не затронута.

## BUG-F46 — P1 — исправлено в коде, Windows-приёмка открыта: настройки теряли резервную копию после повторного запуска и пропускали некорректные значения
- 29.11.2026: 6 дополнительных xUnit-сценариев восстановления; фактическая приёмка не выполнена. [Отчёт](ACCEPTANCE_FILE_RECOVERY_20261129.md).
- После карантина повреждённого settings.json следующий Load возвращал defaults вместо существующего .bak. JSON с export_directory:null вызывал NullReferenceException вместо штатной обработки повреждения; NaN геометрии не отклонялся сравнениями диапазона.
- Исправлено: восстановление из .bak при отсутствии основного файла, явная проверка null и конечности размеров, преобразование ошибок синтаксиса пути в InvalidDataException. Добавлены два xUnit теста. Приёмка: повторный запуск без Save после карантина, повреждённый JSON, null, NaN, корректная запись, отсутствие обеих копий. Статические проверки выполнены; dotnet/Windows/SQL Pilot не запускались. Рабочая БД не затронута.

## BUG-F47 — P2 — DONE (30.11.2026): освобождение SqlConnection при ошибке Open()
- Агент: функциональный аудит ChatGPT; ветка main, 25.11.2026.
- SqlServerDatabase.Open создаёт SqlConnection и вызывает conn.Open() до try/catch, поэтому при ошибке подключения не выполняется Dispose. Не дублирует F07 (два вызова Revision с открытым соединением в сводной).
- Критерий: Open и все проверки после открытия в одном защищённом блоке, Dispose при исключении, успешный Open возвращает живое соединение; сохранить все проверки базы, не менять пул/тайм-ауты. Регрессия: повторные ошибки подключения только к изолированной тестовой БД, затем штатное подключение; source guard и Windows build.

- Реализация 25.11.2026: conn.Open() перенесён внутрь существующего try/catch, освобождение через Dispose при любом отказе подключения или проверки. Все проверки безопасности, тайм-аут, кэш схемы и возврат открытого соединения сохранены. Добавлен source guard test_functional_connection_lifetime.py. Статическая проверка последовательности пройдена. Windows build, офлайн xUnit и реальные проверки подключения к Pilot не выполнялись; статус CODE READY, не DONE.

Приёмка 30.11.2026: DONE — [SQL: повторные ошибки Open/scheme, пул 1 и recovery](ACCEPTANCE_BUGF47_20261130.md). Два source-контракта, повторные SQL-ошибки/восстановление, Windows Release и 4118 xUnit PASS; прежняя запись о незапущенной приёмке выше историческая.

## BUG-F48 — P1 — CODE READY: гонки загрузки каталога и истории цен
- Агент: функциональный аудит ChatGPT / main / 25.11.2026. Файл WorkspaceQueryWindows.cs, класс CatalogWindow (не изменять ПКМ/столбцы CTX-022).
- ReloadAsync оставляет прежнюю revision во время поиска и после ошибки, catch отображает ошибки устаревших запросов, Closed только останавливает таймер. LoadHistoryAsync проверяет только ID: при A→B→A старый ответ A может заменить новый, при закрытии продолжает работу с окном. Rename/Delete берут revision после модального диалога и допускают параллельные операции.
- Критерий: инвалидация revision/запросов при смене поиска, страницы и закрытии; только актуальные результаты истории; запрет записи до согласованного снимка, исходная revision до диалога, взаимное исключение записей, закрытие во время записи защищено. Проверка: задержанные A→B→A, быстрый поиск, ошибка чтения, закрытие при чтении/записи и конфликт двух клиентов. Связано с инвентаризацией PERF-047, не закрывает её и не подменяет замеры.

- Реализация 25.11.2026: CatalogWindow инвалидирует revision/поколения при поиске, загрузке, записи и закрытии; отдельное поколение истории исключает A→B→A; устаревшие ошибки не показываются. Rename/Delete используют исходный снимок до диалогов, проверяют цель перед записью, защищают закрытие, исключают параллельные записи; после любого исхода выполняется перечитывание без автоповтора. Старые строки после ошибки удаляются. SQL API, столбцы и ПКМ не менялись. Добавлен source guard. Статические проверки выполнены; Windows build, xUnit, SQL Pilot и замеры памяти не выполнялись. CODE READY, не DONE.

## BUG-F49 — P1 — CODE READY: устаревший выбор из каталога и вставка по чужой ревизии
- Агент: функциональный аудит ChatGPT / main / 25.11.2026. CatalogPickerWindow.cs и EstimateView.Sections.cs (AddFromCatalog_Click). Не менять столбцы/ПКМ CTX-022.
- При смене поиска generation увеличивался только после debounce, закрытие не инвалидировало запрос, ошибки старого запроса могли появиться после закрытия. Выбор и подтверждение оставались доступны на устаревшей странице; CommitEdit игнорировался. Вставка после диалога использовала текущую _serverRevision вместо исходной. Python catalog.py / kp_editor.add_from_catalog — эталон выбора/вставки; C# сохраняет отметки по страницам.
- Критерий: исходная revision сметы захватывается до диалога, каталог читает страницы с проверкой этой revision до/после, отказ при конфликте; инвалидация загрузки немедленно, защита закрытия, сохранение отметок и проверка CommitEdit. Вставка использует исходную revision/цель под общей блокировкой и readback, без автоповтора. Приёмка: задержанный поиск, закрытие, 2 страницы, невалидное количество, изменение каталога/сметы вторым клиентом, потеря связи при COMMIT. Связано с PERF-047, но не закрывает его.

- Реализация 25.11.2026: CatalogPickerWindow инвалидирует запрос сразу при изменении поиска, при закрытии очищает подписки строк и отменяет публикацию ответов; проверяет CommitEdit и готовность страницы, сохраняет отметки между страницами. Все страницы читаются с исходной revision сметы до/после; при глобальном изменении meta.rev требуется повторно открыть справочник (консервативное решение вместо смешивания цен). AddFromCatalog_Click захватывает revision до диалога, проверяет сохранение/целевой объект после диалога и под общей блокировкой, передаёт исходную revision в InsertCopiedRows и выполняет обязательную сверку. SQL API, Python, столбцы/ПКМ не менялись. Глобальный поиск уже инвалидирует запросы при смене текста/закрытии; отдельного нового дефекта в нём не подтверждено. Добавлен source guard; Windows build, xUnit, SQL Pilot не запускались. CODE READY, не DONE.

## BUG-F50 — P1 — CODE READY: несогласованный снимок карточек объекта
- Агент: функциональный аудит ChatGPT / main / 25.11.2026. MainWindow.xaml.cs (ShowObject), Domain/Workspace.cs. Не менять оформление/ПКМ CTX-022.
- ShowObject передаёт старый список _docs в ReadObjectDocuments, который читает финансовые данные и сметы несколькими SQL-командами без сверки revision. Изменённый состав договоров, свойства объекта и суммы могут не соответствовать друг другу. После закрытия главного окна ответ может обратиться к UI.
- Критерий: лёгкая проверка актуальности метаданных объекта и состава документов внутри одной revision, ревизия до/после чтения карточек, отмена публикации/ошибки при уходе со страницы или закрытии. При конфликте предложить F5; расчёты и порядок карточек не менять. Приёмка: две сессии Pilot, изменение состава/сумм во время чтения, A→B→A, смена режима, закрытие. Связано с производительностью, но замеры не подменяет.

- Реализация 25.11.2026: ShowObject захватывает подключение, поколение навигации и режим, проверяет их и закрытие перед публикацией результата/ошибки. ObjectCardMetadataMatches читает реквизиты объекта и метаданные его договоров по параметризованному ID без повторного глобального Totals.ReadAll; сравнивает структуру/реквизиты с деревом, не сравнивает старые денежные суммы. meta.rev проверяется до и после всего чтения. При расхождении отображается отказ с F5, не смешанные итоги. Формулы/порядок/дизайн не изменены. Добавлен source guard; Windows build, xUnit, GUI, SQL Pilot и замеры производительности не выполнялись. CODE READY, не DONE.

## BUG-F51 — P0 — CODE READY: ложное покрытие закупа 100% в сводке руководителя
- 29.11.2026: добавлена адресная регрессионная проверка; фактическая приёмка не выполнена. [Отчёт](ACCEPTANCE_PROCUREMENT_SHIPMENT_20261129.md).
- Агент: функциональный аудит ChatGPT / main / 25.11.2026. Finance.cs, SqlServerDirector.cs. Эталон: python/sql-server-current/smeta/db.py Contract.cost_summary и procurement.py director_rows.
- DirectorRows складывает CoveredRevenue в revenue и covered, поэтому coverage=100% при любой ненулевой покрытой выручке; отсутствующие цены скрываются от директора. FinanceReader не сохраняет полную выручку материалов.
- Критерий: независимо агрегировать полную выручку материалов до проверки закупочной цены, сохранять покрытую выручку/маржу как раньше. Сравнение с Python: покрытие known/all, нулевой закуп — известная цена, отсутствие закупа — неизвестная; работы, компоненты и вне КП по правилам эталона. Проверить 0%, частичное, 100%, нулевую выручку и несколько договоров. Связь PERF-036/037 — не закрывает их приёмку.

- Реализация 25.11.2026: FinanceReader накапливает MaterialRevenue независимо от CoveredRevenue до проверки закупочной цены, после прежних исключений вне КП/работ/компонентов; используется прежнее округление и компенсированное суммирование. ContractFinance.Sum сохраняет полную выручку. DirectorRows считает покрытие от полной выручки; формула маржи, затраты, signed KS, порядок/режимы не изменены. Добавлены чистые xUnit проверки 0/частичного/100%/нет выручки и объединения договоров, source guard привязки к читателю. Статические проверки выполнены; xUnit, Windows/SQL Pilot и сверка живых данных Python/C# не запускались. CODE READY, не DONE. F5 остаётся отдельным следующим этапом.

## BUG-F52 — P1 — CODE READY: Int64 → Int32 при открытии «Люди и автомобили (для допуска)»
- 29.11.2026: BUG-F52/F53/F58 — добавлена read-only SQL-сверка справочников и истории в App.Checks; запуск/GUI ещё нужны, статус CODE READY. [Отчёт](ACCEPTANCE_PEOPLE_SQL_20261129.md).
- 26.11.2026, пользовательский скриншот v1.0.3: Unable to cast object of type 'System.Int64' to type 'System.Int32'. В SqlServerPeopleAccess.Load обе проекции sort_order используют GetInt32, который не принимает SQL BIGINT; идентификаторы уже читаются как Int64.
- Исправление: выделены два маппера IDataRecord, sort_order читается через Convert.ToInt32(GetValue), с проверкой диапазона, без изменения модели, сортировки, SQL-схемы и данных. Других GetInt32 в данном классе нет.
- Регрессия: пять параметризованных сценариев обоих мапперов с INT/BIGINT, нулевым и ручным порядком, большим ID. Windows build, xUnit, SQL Pilot и GUI ещё не запускались. CODE READY, не DONE.

## BUG-F53 — P1 — CODE READY: Int64 → Int32 при открытии «Наши организации»
- 29.11.2026: BUG-F52/F53/F58 — добавлена read-only SQL-сверка справочников и истории в App.Checks; запуск/GUI ещё нужны, статус CODE READY. [Отчёт](ACCEPTANCE_PEOPLE_SQL_20261129.md).
- 26.11.2026, пользовательский скриншот v1.0.3: диалог «Организации» падает при загрузке. CompanyWindow.LoadAsync вызывает SqlServerWorkspaceNavigation.Companies; проекция c.[order] читалась через GetInt32(10), несовместимый с BIGINT. ID и COUNT_BIG уже корректно читаются как Int64.
- Исправление: выделен ReadCompany(IDataRecord), для [order] используется Convert.ToInt32(GetValue) с контролем диапазона и прежним поведением NULL=0; остальные реквизиты, НДС, логотип, защита удаления и схема неизменны. Добавлено шесть сценариев INT/BIGINT/NULL с большим ID и числом использований.
- Статическая проверка; Windows build, xUnit, SQL Pilot и GUI не запускались. CODE READY, не DONE. Связано с BUG-F52; нужен отдельный общий аудит строгих числовых геттеров SQL Server.

## BUG-F54 — P1 — DONE: аудит несовместимости целочисленных CLR-типов SQL Server
- ChatGPT / main / 26.11.2026, база 7d2080f87ee6596cc17eecb7201f5763997e23da. По указанию владельца после BUG-F52/F53 проверены все 79 SqlServer*.cs в Core/Db и выборочно общие Db/Domain-читатели, WPF, PtoSqlSource и CLI на срезе ea873b4; параллельные изменения редактора КС не пересекались. Поиск GitHub неполный, файлы читались непосредственно; полный обход всех 371 C# исходников не выполнен.
- Устранены строгие целочисленные чтения для количества в металле (чтение, запись, маркер импорта), числа страниц паспорта, ID раздела обновления Excel, ID объектов/договоров/актов/позиций ПТО; прямые unbox-приведения ID в корзине и undo заменены на SqlInteger.RequireInt64. Всего 23 мест в восьми существующих файлах. Часть собственных таблиц по DDL уже INT/BIGINT: исправления профилактические, не подтверждённые аварии.
- SqlInteger принимает TINYINT/SMALLINT/INT/BIGINT, не обнуляет отсутствующие обязательные значения, проверяет overflow при сужении. Не менялись явно типизированные SQL CASE/COUNT и временная BIGINT-таблица, собственные BIGINT-ревизии, JSON и SQLite-only код. BIT/float/decimal и весь оставшийся UI — отдельные проверки, не объявлены закрытыми.
- Добавлены семь xUnit сценариев ширины, переполнения и boxed snapshot ID. Нужны dotnet build/test и Windows/SQL Pilot: оба справочника, ПТО, паспорт, металл, Excel, корзина/undo с реальными INT/BIGINT. Рабочая БД, схема и релиз не менялись. Статический аудит, тесты не запускались. Добавлять новые SQL-читатели с контролируемым преобразованием целых типов.

- 27.11.2026 ChatGPT/main (base 5f61909) — BUG-F54 PARTIAL. Reviewed shared DbDataReader projections for estimate, cards, totals, finance, workspace, 15 selected WPF files and SQLite-only CatalogRead/Acts (left unchanged). 33 integer reads in eight files now use SqlInteger: all SQL integer CLR widths accepted, checked Int32 narrowing where current models require int, null branches preserved. Previous Convert.ToInt32/Int64 already accepted width variations; this is preventive strictness against silent rounding/coercion, not a reproduced crash. Letter object/company picker now uses long throughout (LetterDocument.ObjectId is long?), no unnecessary narrowing. No changes to BIT, decimal, monetary formulas, JSON link parser or SQL schema; no claim that all app IDs support BIGINT beyond Int32. Added 13 parameterized/source cases (3 coercion, decimal, mixed reader, 8 source checks); existing shared-reader SQLite fixture retained, not run. Remaining full source audit, Windows build/xUnit, SQL Pilot and large-ID compatibility of int-based main workspace. No production DB/release.

- 27.11.2026 ChatGPT/main (base 05c7f43) — BUG-F54 PARTIAL. Static scan of 50 selected SQL Server Db files for strict GetBoolean and nearby conversions. Replaced 14 strict Boolean reads across seven files (KS detail/edit, shipment unfix, stage money, cost operations, global search, employee/car readers and passport archive). SqlFlag accepts BIT and TINYINT/SMALLINT/INT/BIGINT with existing nonzero=true semantics; required NULL and unrelated CLR values rejected, explicit nullable branches unchanged. People readers also use SqlInteger for IDs/sort order. BIT-only own tables included as preventive hardening; no reproduced failure claimed. Added seven SqlFlag cases plus two mixed integer-flag People cases; static checks only, tests and Windows/SQL Pilot not run. Existing Convert.ToBoolean calls, other providers and full repository scan remain outside this block. No DDL, production access, calculation or release changes.

- 28.11.2026 ChatGPT/main (base e8c9dc6) — BUG-F54 PARTIAL: reviewed SELECT projections for copy/move/delete sections, rate transfer, drag/drop, stage permissions and links, contract transfer, cost totals/summary and history. 68 integer/flag reader conversions in 10 files now use SqlInteger/SqlFlag; preserve nullable branches and current checked Int32 limits, reject unrelated/coerced CLR values. Existing Convert already accepted compatible SQL widths, so most changes are preventive, not reproduced crashes. SQL scalar conversions, monetary/decimal reads, JSON and legacy provider code unchanged. Added 10 source regression cases, static replacement checks only; .NET build/xUnit, SQL Pilot and full remaining source audit not run. No schema, DB, design or release changes. No canonical status promotion.

- 28.11.2026 ChatGPT/main (base bed327c) — BUG-F54 follow-up PARTIAL: 14 additional strict reader conversions in 5 files (KS legal scope, editor operations, special columns, bulk edits, CLI Pilot benchmark). SQL IDs, flags and explicit NULL handling reviewed; no changes to finance, query shape, schema, design, legacy provider, DB or release. 5 additional source regression cases, static replacement checks only; .NET/SQL Pilot not run. Remaining full audit and current Int32 model boundary.

## BUG-F55 — P1 — CODE READY: завершающий десятичный разделитель в Excel ВОР
- 29.11.2026: подготовлены дополнительные проверки и образцы приёмки, без фактического запуска. [Отчёт](ACCEPTANCE_VOR_EXPORT_20261129.md).

- 27.11.2026 ChatGPT / main (база c1bb96f) — BUG-F55 CODE READY: пользователь сообщил о завершающей точке в Excel ВОР (648., 680., 562., 344., 1.). KsVorForms.SetQuantity уже записывал число, но общий формат #,##0.#### оставляет десятичный разделитель у целых. Для всех стандартного/DNS/R4 шаблонов выбирается #,##0 для целого результата после существующего округления до 4 знаков AwayFromZero и #,##0.#### для дробного. Тип ячейки числовой, группировка разрядов, шаблоны, исходные данные и расчёты сохранены. Python export_vor.py aa6b34d: standard/DNS round(qty,4), R4 numeric write; правила C# округления не изменены. Добавлены три offline golden сценария (10 значений на форму), XLSX save/reopen, числовой тип, значение, формат и GetFormattedString, включая 993.6, 1142.64, округление до целого/нуля. Статическая сверка исходников; .NET/ClosedXML golden, Excel desktop и печать не запускались. Проверить новую выгрузку всех форм в Excel; уже созданные файлы автоматически не исправляются. SQL/БД и релиз не менялись.

## BUG-F56 — P1 — CODE READY: нулевая страница и лишний номер на одностраничной ВОР
- 29.11.2026: подготовлены дополнительные проверки и образцы приёмки, без фактического запуска. [Отчёт](ACCEPTANCE_VOR_EXPORT_20261129.md).

- 27.11.2026 ChatGPT / main (база 4f88728) — BUG-F56 CODE READY: владелец сообщил «Страница 0» при печати ВОР и попросил убрать номер на единственной странице. Проверен XML трёх embedded XLSX: standard sheet1 pageSetup firstPageNumber="0", oddFooter &RСтраница &P; R4 oddFooter &C (Times New Roman 8) Страница &P из &N; DNS footer отсутствует. KsVorForms.Print вызывает ConfigurePageNumbers: start=1, numbered forms differentFirst=true/differentOddEven=false, blank firstFooter and original odd footer for every subsequent page; DNS remains without footer. Excel determines pagination at print time; deliberately first page is unnumbered also in multi-page output (no unreliable row-count/height heuristic, no forced one-page scaling). Existing print area, FitToPages(1,0), signatures in cells and templates preserved. ClosedXML 0.104.2 IXLPageSetup/XLHFItem/WorksheetPartWriter checked: AddText marks footer changed so flags serialized. Six golden scenarios (standard/DNS/R4 × 2/300 rows) verify serialized sheet XML flags/number/empty first/odd alignment and R4 &N, not actual pagination. Static inspection only; Windows build/golden/Excel preview not run. Verify single/multiple printed pages and regenerated exports; existing XLSX unaffected. SQL, DB, calculations, release unchanged.

## BUG-F57 — P1 — CODE READY: защита существующих файлов выгрузки при ошибке
- 29.11.2026: подготовлены дополнительные проверки и образцы приёмки, без фактического запуска. [Отчёт](ACCEPTANCE_VOR_EXPORT_20261129.md).

- 27.11.2026 ChatGPT / main (база 076912e) — BUG-F57 CODE READY / PERF-026 PARTIAL. Confirmed direct writes to selected destination in XlsxExport.SaveWorkbook/SaveCreatedWorkbook (shared simple XLSX/report routes), procurement control XLSX/PDF and shop PDF. New Core ExportFilePublication uses CreateNew owned sibling FileStream, renderer writes only there, non-empty check, Flush(true), closes before same-directory File.Move(overwrite:true), cleans only owned temp on failures, never pre-deletes destination. Shared XLSX APIs, templates, dialog/format/autofit/handlers unchanged; procurement renders and saves on worker instead of workbook SaveAs and PDF write on dispatcher, status/open after success. Metal report existing revision checks retained, same publication helper replaces duplicated implementation. Existing guarded ContractDocumentSave/ActsEditor/KsGroupReport paths deliberately unchanged; no claim all exporters migrated or network/OS crash atomicity. Added seven xUnit cases (new/replacement, partial failure with/without destination, empty output, directory collision) not run; file bytes not validated as XLSX/PDF by helper, renderers unchanged. Also unchanged system-picker selection in embedded summary skips rebuild, source guard added. No SQL, DB, money, icons or release changes. Static inspection only; Windows build/xUnit, Excel/PDF reopen, real locked destination/network/disk-full and UI responsiveness not run. Verify existing file preserved on failed write, lock, temp cleanup, successful overwrite and new path, procurement controls and summary, compare outputs. Other direct writers remain separate audit.

- Дополнение BUG-F57: 27.11.2026 ChatGPT / main (база 064a46e) — BUG-F57 CODE READY / PERF-022 related report audit (existing KS status unchanged). Specification history report sorted entire history twice and OrderBy.ElementAt per revision; now one ordered array shared by both sheets, preserved order/values/formats. SpecUpdateHistoryWindow captures rows before dialog, exports on worker, disables repeat click until completion, no modal after close; chosen report may finish after window closes. Spec report and legacy KsPdfForms.Save (no live caller found) use ExportFilePublication, existing PDF validation retained. MetalRegister live editable XLWorkbook.SaveAs(file) bound its internal originalFile to user export; directly saving to disposed staging stream would break subsequent SaveAs. ClosedXML 0.104.2 XLWorkbook.SaveAs(Stream) verified (_loadSource/_originalStream retained); LiveWorkbookSnapshot captures memory stream retained by workbook and separate bytes for safe export, same helper used for existing SQL save byte preparation, no DB API/revision/SQL changes. Metal export serialization remains synchronous to avoid racing live UI edits. Existing PtoExcel.Generate/CleanCustomTemplate callers already stage package/create-only template; do not change archive, PeopleDocuments create-only/register or guarded KS async paths. Added 3 source tests and App.Checks repeated snapshots/delete output/failed publication/formula preservation, not run. Static inspection only; Windows build/xUnit/App.Checks/Excel preview/disk-full/network errors not run; verify history with 2500+ revisions, close/repeat, metal export then edit/save/export, output deletion/lock, existing destination protection. Remaining other specialized exporters and actual measurements open; no production DB or release changes.

- 27.11.2026 ChatGPT / main (база 9dda5d5) — BUG-F57 CODE READY / PERF-022/023 PARTIAL. Unified two-phase export staging in ExportFilePublication.Stage/PreparedExport; CreateNew, nonempty check, Flush(true), owned cleanup, same-directory publication. Existing Write/WriteBytes delegate to it. ActsEditorView single/all/VOR XLSX writes directly to staged stream, removing MemoryStream + ToArray copies; PDF byte renderer unchanged. UI context/revision checks before SQL, after read and after stage remain; navigation during rendering prevents publication until commit point. KsGroupReportWindow XLSX/PDF/VOR and ContractDocumentSave share staging, preserve captured act, close/cancellation guards, worker and viewer behavior; contract XLSX reopens staged stream to validate worksheet count. Four extra domain test cases and updated source guards; static substitution/order inspection only, no Windows build/xUnit/ClosedXML roundtrip/SQL Pilot or memory timings. Verify cancellation before publication, existing/locked destination, large all-act export, valid XLSX/PDF reopen and contract template checks. No change to forms, quantities, SQL or DB; no DONE, no release.

## BUG-F58 — P1 — CODE READY: синтаксис SQL истории допусков и приказов
- 29.11.2026: BUG-F52/F53/F58 — добавлена read-only SQL-сверка справочников и истории в App.Checks; запуск/GUI ещё нужны, статус CODE READY. [Отчёт](ACCEPTANCE_PEOPLE_SQL_20261129.md).

- 27.11.2026 ChatGPT/main (base 31954ce) — BUG-F58 CODE READY. Скрин владельца: «Неправильный синтаксис около ключевого слова 'file'» при открытии списка на допуск. SqlServerPeopleAccess.History: a.file → a.[file], a.[data]; согласовано с уже экранированным INSERT и WasRegistered; JSON lookup также использует [data]. Один метод обслуживает историю списков и приказов. Проверены обращения к access_lists в PeopleAccess, Trash, TrashRestore, Workspace и CLI, а также [file] в SpecUpdate; других неэкранированных file в этих проверенных SQL не обнаружено. Добавлен source regression и SQL Pilot smoke (list/order до записей, file/JSON roundtrip после экспорта). Static only, Windows build/xUnit/SQL Pilot not run. No schema or DB changes; no release/DONE.

## BUG-F59 — P1 — DONE: падение при сортировке в сводных таблицах
- 03.12.2026 — Закрыто по результатам [приёмки WPF и SQL Pilot](BUG_F59_SUMMARY_SORT_20261202.md#приёмка-03122026).
- 02.12.2026 ChatGPT/main (base 4a2a871f) — по аудиту кода устранены два потенциально реентерабельных пути: явная сортировка EstimateView.CostSummary больше не переставляет живую ObservableCollection серией Move; третий щелчок DataGrid больше не очищает SortDescriptions внутри Sorting event. Добавлены guards на активное редактирование/запись и source regression tests. Диагностика основана на кодовом пути, runtime dump не предоставлен. Build/xUnit/App.Checks/Windows WPF не запускались; статус CODE READY, не DONE. SQL/БД/схема/версия/release без изменений. [Отчёт](BUG_F59_SUMMARY_SORT_20261202.md).
