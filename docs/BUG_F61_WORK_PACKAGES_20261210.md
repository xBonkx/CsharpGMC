# BUG-F61 — конечные рабочие пакеты

Дата: 10.12.2026. Срез main: `02d4b9e7c965fcf8018aadcee5eb5165a1149bd1`. Приоритет P0. Родитель: [BUG-F61](BUG_F61_CONCURRENT_CELLS_20261208.md), исходные критерии: [функциональный TODO](FUNCTIONAL_BUG_TODO_20261124.md), [EXECUTION_TODO](EXECUTION_TODO_20261128.md).

**37 дочерних пакетов**, 37 PARTIAL / 0 CODE READY / 0 DONE на момент декомпозиции. PARTIAL здесь означает, что есть историческая реализация/подготовка на уровне соответствующего блока либо необходима проверка актуального состояния; это не подтверждение реализации каждого подпункта. Существующую приёмку 08.12 и v1.35.21 не обнулять: она остаётся доказательством для покрытых сценариев, но после последующих изменений не заменяет проверку изменённого пути. Физический TCP-обрыв не проверен. Новых закрытий этим документом нет.

## Правила выполнения

- Четыре строки BUG-F61.01–.04 остаются родителями в EXECUTION_TODO. ID ниже — их детальные дети, не новые глобальные задачи. Считать их только здесь, не прибавлять к общим счётчикам MASTER/EXECUTION/ACCEPTANCE. Не суммировать один сценарий с родителем. CODE READY — полная реализация, осталась приёмка; DONE — все критерии данного пакета фактически выполнены. При переходе обновить строку, сводку этого файла и краткую ссылку в основных TODO одним коммитом; родитель повышается только по исходному критерию.
- За проход брать 2–3 связанных пакета (или один сложный). Для уже исправленного кода сначала искать точное доказательство и выполнить только недостающую проверку, не переписывать повторно. При отсутствии Windows/.NET/SQL не имитировать успешную приёмку; отметить точный остаток. Полный прогон/релиз только по отдельной команде владельца.
- Применять архитектурный контракт AGENTS.md. SQL только на изолированной GmcSmetaPilot_*, Cutover/рабочую БД не подключать. Никаких изменений DDL/настроек рабочего SQL без отдельного согласования. Не сужать исходный критерий ради DONE.
- C — код и аудит; T — адресные регрессии; A — живая приёмка. Кодовые пакеты требуют своих локальных регрессий, T отвечает за межмаршрутные матрицы, A — фактические интеграционные сценарии. Общий тест можно переиспользовать как доказательство без повторного запуска на неизменном коде.
- Порядок: сначала .03.01 (сборка/контракты), затем .02.04/.02.05/.02.07 (оставшиеся структурные операции и импорт), .02.12/.02.16 (неполностью охваченные редакторы), параллельно по смыслу .01.03/.01.04 и .02.17–.02.19; остальные реализации и приёмку закрывать по фактической готовности. .04.06 последняя. Подробный исторический отчёт остаётся в исходном документе.

## F61.01 — Архитектура и оптимизация SQL (6)

| ID | Приоритет | Тип | Статус | Пакет / границы | Критерий DONE |
|---|---|---|---|---|---|
| BUG-F61.01.01 | P0 | C | PARTIAL | **Инвентаризация всех путей записи.** Актуальная карта API → вызывающий экран → FIFO → baseline → SQL/зависимости → receipt → Undo; проверить legacy/Python и внешние вызовы; ни одного неучтённого writer. | Проверка всех вызовов и защитный source-тест против новых необозначенных writers. |
| BUG-F61.01.02 | P0 | C | PARTIAL | **Снимки и область CAS.** Свести полные/узкие сравнения и доказательства принадлежности, формул, подписей, архива, этапов; независимые документы не конфликтуют; неизвестные зависимости закрываются безопасно. | Сверка узкого/полного снимка с SQL, включая NULL/формулы/неизвестную схему. |
| BUG-F61.01.03 | P0 | C | PARTIAL | **Объём SQL-чтений.** Убрать повторные полные снимки и N+1 там, где есть эквивалентная проверка; переиспользовать квитанции и общие guard. | Профиль SQL-команд и прочитанных строк на тех же сценариях до/после; полная эквивалентность квитанций. |
| BUG-F61.01.04 | P0 | C | PARTIAL | **SQL-блокировки и RESOURCE_SEMAPHORE.** Исследовать планы, memory grants, ожидания блокировок, время удержания meta.rev; устранить доказанные горячие места без ослабления транзакций. | На изолированном SQL снять планы/ожидания/пиковые grants и сравнить до/после; зарегистрировать остаточные ограничения. Не менять настройки рабочей БД. |
| BUG-F61.01.05 | P0 | C | PARTIAL | **Аллокации и масштабирование.** Устранить избыточные копии/сериализацию baseline; сохранить точное сравнение и неизменяемость снимков. | Замер CPU/аллокаций/памяти для 100, 2500 и 10000 строк; одинаковые результаты CAS. |
| BUG-F61.01.06 | P0 | C | PARTIAL | **Совместимость и единый контракт новых функций.** Проверить старые вызовы без baseline, отсутствие DDL/миграции, централизованные правила writers/фоновой работы из AGENTS; зафиксировать границы обновления клиентов. | Сценарий смешанных старого/нового API и проверка, что старый клиент не может обойти CAS/права. |

## F61.02 — Операции редактирования, FIFO, Undo и загрузка (19)

| ID | Приоритет | Тип | Статус | Пакет / границы | Критерий DONE |
|---|---|---|---|---|---|
| BUG-F61.02.01 | P0 | C | PARTIAL | **Смета: обычные ячейки.** Довести qty/price/work_price/purchase_price/name/unit/note и формулы; независимые поля и строки сохраняются без потери расчётов. | Два клиента, разные поля/строки, та же ячейка; формулы и суммы, точный конфликт. |
| BUG-F61.02.02 | P0 | C | PARTIAL | **Смета: специальные и групповые изменения.** area_manual/basis, м², цвет, очистка, групповые цены/объёмы, numeric paste, заполнение СМР; атомарность и точный состав. | Устаревший состав группы, другая смета, этапы/КС, отказ целиком, no-op и собственная квитанция. |
| BUG-F61.02.03 | P0 | C | PARTIAL | **Смета: создание и переименование разделов.** AddSection/RenameSection уже переведены на исходный baseline; завершить сверку guard, FIFO, восстановления ввода и Undo. | Другая смета, та же секция, неверный baseline, архив/подпись, no-op; Undo/Redo не восстанавливает чужое. |
| BUG-F61.02.04 | P0 | C | PARTIAL | **Смета: удаление разделов и строк.** Закончить DeleteSection и legacy DeletePosition/DeletePositions; сверять полный состав, внешние дочерние ссылки, этапы, КС, выдачу; не делать частичного удаления. | Другая смета не мешает, stale target/архив/связи отвергаются, receipt и строгий Undo. |
| BUG-F61.02.05 | P0 | C | PARTIAL | **Смета: добавление строк и черновики.** AddPosition/AddFirstPosition, компоненты, локальные черновые ID и последующий ввод; scope фиксируется до записи; сопоставление ID только по receipt. | Параллельное добавление, пустой документ, 20 быстрых правок черновика, отказ/неизвестный COMMIT. |
| BUG-F61.02.06 | P0 | C | PARTIAL | **Смета: перенос, порядок и копирование.** Drag/Move и копирование системы/строк, включая междокументные цели; проверять обе области, связанные этапы и состав. | Независимый документ, смена источника/цели, порядок, компоненты; Undo сохраняет чужие цены. |
| BUG-F61.02.07 | P0 | C | PARTIAL | **Импорт и повторная актуализация.** Excel/буфер/Revit и остальные доступные импорты; исходная область до диалога, точное сопоставление, пакет атомарен, без дублирования при неизвестном COMMIT. | Параллельные правки, неизменность цены/поставщика вне scope, отказ после изменения цели, readback ID. |
| BUG-F61.02.08 | P0 | C | PARTIAL | **Материалы.** Все прямые и групповые поля, поставщики/заявки/себестоимость, очередь и readback; закрыть оставшиеся строгие маршруты. | Два клиента по группам/полям, конфликт одного участника группы, сохраняются независимые заявки и ввод. |
| BUG-F61.02.09 | P0 | C | PARTIAL | **Сводная.** Прямые поля, наценка и перенос СМР; точные зависимости и независимые уже принятые записи. | Другая смета, конфликт одной группы, пересчёт и точное совпадение итогов. |
| BUG-F61.02.10 | P0 | C | PARTIAL | **Итоги и себестоимость.** Прямые статьи, скидки, СМР/транспорт/маржа, режимы и массовые расчёты; scoped зависимости, точность копейка в копейку. | 100 смешанных записей, другой документ, конфликт зависимой статьи, Undo/Redo и контроль итогов. |
| BUG-F61.02.11 | P0 | C | PARTIAL | **Закупки.** Inline, массовые реквизиты, поставщики, заказ/оплата, заявки и передача в цех; все writer scopes, группы полей и очереди. | 20+ записей, независимые группы, конфликт заказа/оплаты, сохранение NULL и точных значений. |
| BUG-F61.02.12 | P0 | C | PARTIAL | **Выдача и движения.** Отдельная вкладка Выдача, фиксация/снятие, импорт и движения; не дублировать списание, защищать остаток и фиксированную ведомость. | Два клиента, другой документ, превышение остатка, повтор/отказ и потеря ACK. |
| BUG-F61.02.13 | P0 | C | PARTIAL | **Этапы и остатки.** Создание/удаление, объёмы, финансы, распределение и связи с полным КП; единый атомарный scope зависимых документов. | Разные этапы, чужой договор, превышение остатка, подпись, точное распределение и readback. |
| BUG-F61.02.14 | P0 | C | PARTIAL | **КС-2.** Объёмы, формулы, массовые операции, суммы, свойства, создание/подпись/удаление, доппозиции и специальные реквизиты. | Смета и КС другого договора, два акта, конфликт остатка/подписи, точные суммы и квитанции. |
| BUG-F61.02.15 | P0 | C | PARTIAL | **КС-3.** Состав, порядок, перенос актов, удержания, реквизиты и начальные суммы/скидки; проверка legal scope. | Другой договор не мешает; изменённый состав/удержание блокируется, подписи и итоговые суммы корректны. |
| BUG-F61.02.16 | P0 | C | PARTIAL | **Карточки и реквизиты документов.** Workspace, договоры/КП, архив, реквизиты и прочие доступные общие writers; локальный scope или явная необходимая глобальная зависимость. | Разные объекты/договоры, stale/archived/locked, права, без обходных writer. |
| BUG-F61.02.17 | P0 | C | PARTIAL | **FIFO и восстановление ввода.** Единая очередь на документ; доказанно независимые принятые команды продолжаются, зависимые пакеты отклоняются целиком; восстановление точного ввода по всем вкладкам. | Порядок, пересечение групп, барьеры резерваций, отказ, закрытие окна, неизвестный COMMIT и отсутствие повтора. |
| BUG-F61.02.18 | P0 | C | PARTIAL | **Локальный Undo/Redo.** Только свои подтверждённые операции; прямые поля и порядок — selective, зависимые/структурные — безопасный строгий guard, отдельно история Закупок и остаточные legacy. | Чужие изменения до/после отмены сохранены, конфликт того же поля отвергается, история двух документов независима. |
| BUG-F61.02.19 | P0 | C | PARTIAL | **Фоновая загрузка и публикация.** Устранить ложные отказы readback при непрерывных чужих записях; generation/cancellation, смена документа/вкладки, не затирать редактор и optimistic preview. | Задержанные ответы A→B→A, чужая ревизия, активный редактор, закрытие окна, нет блокирующего SQL/I/O на UI. |

## F61.03 — Регрессионные проверки (6)

| ID | Приоритет | Тип | Статус | Пакет / границы | Критерий DONE |
|---|---|---|---|---|---|
| BUG-F61.03.01 | P0 | T | PARTIAL | **Компиляция и source-контракты.** Собрать затронутые проекты, актуализировать точные source-guards без ослабления; проверить все изменения после последнего принятого релиза. | Точечная сборка и соответствующие тесты PASS; полный комплект только по отдельной команде. |
| BUG-F61.03.02 | P0 | T | PARTIAL | **Матрица CAS и финансовых зависимостей.** Покрыть разные документы/строки/поля, одну ячейку, формулы, NULL, м², этапы/КС, закупки, скидки. | Профильные unit/Pilot сценарии PASS, суммы/формулы проверены независимо. |
| BUG-F61.03.03 | P0 | T | PARTIAL | **Матрица структурных и массовых операций.** Добавление, переименование, удаление, перенос, копирование, вставка, импорт, групповые операции; точные IDs и принадлежность. | Успех независимой операции и отказ stale/archived/locked/foreign link с rollback; no-op не меняет ревизию. |
| BUG-F61.03.04 | P0 | T | PARTIAL | **Матрица FIFO и readback.** Детерминированные тесты очереди всех редакторов, смены поколения, неотправленных значений и собственного подтверждения. | Контролируемые порядки, задержки и конфликты PASS; нет переприсвоения чужого baseline. |
| BUG-F61.03.05 | P0 | T | PARTIAL | **Матрица Undo/Redo.** Все заявленные селективные поля/группы и структурные ограничения; параллельный доступ к истории. | Точные ожидаемые значения, отказ конфликтной отмены, чужие изменения сохранены, исключение не оставляет gate. |
| BUG-F61.03.06 | P0 | T | PARTIAL | **Отказы и права.** Rollback, потеря ACK, права, архив, подпись, повреждённый baseline, неизвестная схема и внешние ссылки. | Отказ до записи не выдаётся за неизвестный COMMIT, неоднозначный результат не повторяется, восстановление работает. |

## F61.04 — Фактическая приёмка и производительность (6)

| ID | Приоритет | Тип | Статус | Пакет / границы | Критерий DONE |
|---|---|---|---|---|---|
| BUG-F61.04.01 | P0 | A | PARTIAL | **Один сотрудник: длительная серия.** 100+ последовательных смешанных изменений, включая быстрый ввод, переключение вкладок, пересчёт, повторное открытие. | На текущих исходниках реальный WPF+SQL Pilot; 0 ложных конфликтов, все значения совпали. |
| BUG-F61.04.02 | P0 | A | PARTIAL | **Два сотрудника: разные документы.** Одновременно смета/Материалы/Сводная/Итоги/Закупки/Выдача/этапы/КС с независимыми соединениями. | 0 ложных отказов для независимых операций; точные данные обоих клиентов после reload. |
| BUG-F61.04.03 | P0 | A | PARTIAL | **Два сотрудника: одна смета.** Разные строки/поля, одна ячейка, формулы, зависимые группы, локальная отмена и повтор. | Независимые изменения сохранены; реальные конфликты показаны; чужие правки не отменяются. |
| BUG-F61.04.04 | P0 | A | PARTIAL | **Физический обрыв SQL-соединения.** Изолированный TCP-стенд: обрыв до COMMIT и после фактического COMMIT до ответа; не заменять симуляцией. | Фактический результат доказан новым соединением; нет повторных изменений, ввод и сверка доступны. |
| BUG-F61.04.05 | P0 | A | PARTIAL | **Нагрузочная приёмка.** 100/2500/10000 строк, один и два клиента, 100+ операций; фиксировать p50/p95, SQL waits/grants, память, UI задержки и ошибки. | Сопоставимый baseline и результат на разрешённом SQL; нет ухудшения безопасности/точности; зафиксировать численные результаты и явный критерий улучшения. |
| BUG-F61.04.06 | P0 | A | PARTIAL | **Итоговая приёмка и закрытие F61.** Свести доказательства по всем дочерним ID, проверкам безопасности, совместимости и нагрузке; отдельно оставить состояние установки/релиза. | Все обязательные дочерние DONE, нет известного открытого дефекта; приёмка зафиксирована, счётчики согласованы; релиз только отдельной командой. |

## Сводка (пересчитывать по строкам)

| Родитель | Пакетов | PARTIAL | CODE READY | DONE |
|---|---:|---:|---:|---:|
| BUG-F61.01 | 6 | 6 | 0 | 0 |
| BUG-F61.02 | 19 | 19 | 0 | 0 |
| BUG-F61.03 | 6 | 6 | 0 | 0 |
| BUG-F61.04 | 6 | 6 | 0 | 0 |
| Всего | 37 | 37 | 0 | 0 |

### 10.12.2026 — прогресс .02.04/.02.05/.03.01

10.12.2026 — F61.02.04/.02.05/.03.01 PARTIAL: DeleteSection and legacy DeletePosition now support original document CAS, separate KP archive protection, and own transaction before/after receipt. Deletion rejects surviving external children/stage sources; section guard also checks external subsection references and invalid parent topology. Section UI pins the displayed baseline before confirmation, queues receipt for strict local Undo, clears history on unknown COMMIT; nested deletion passes a matching baseline when available, otherwise retains strict global guard. AddFirstPosition and AddPosition SQL APIs support scoped CAS and receipt, first-row WPF route uses the pinned baseline, normal rapid draft insertion still uses legacy revision path pending safe receipt chaining and dependency checks. Added source/Pilot regressions; no SDK/Windows/SQL available, not run. Remaining draft queue, structural Undo/links acceptance and full writer audit open. No DDL/release/working DB.

### 10.12.2026 — прогресс .02.05/.02.17/.02.04

10.12.2026 — F61.02.05/.02.17/.02.04 PARTIAL: ordinary single-row/component insert now pins the original estimate instance, reserves the existing FIFO and resolves local anchor IDs only from confirmed insert receipts. Under the gate it requires the matching receipt-advanced document baseline (no revision-only fallback), uses scoped AddPosition, validates receipt/ID before advancing and flushing buffered cells. Hybrid cell baselines do not adopt unaccepted colleague changes; strict structural CAS rejects them. Mapped draft deletion uses its matching baseline and enqueues own transaction receipt when present; old bulk insert without matching baseline retains strict global CAS. Unknown insert/delete COMMIT stops and clears local Undo; unsent draft inputs retained. Added source guard and disposable Pilot 20 buffered edits + independent writes, next insertion/deletion and stale colleague refusal; not run (no dotnet/sqlcmd/Windows). Actual WPF rapid insert, bulk import and mixed queue acceptance remain open. No DDL/release/working DB.

### 10.12.2026 — прогресс .02.07/.02.06/.02.05/.02.17

10.12.2026 — F61.02.07/.02.06/.02.05/.02.17 PARTIAL: InsertCopiedRows and PastePositions accept original document baseline under existing SERIALIZABLE/meta.rev, reject separate KP archive, return transactional before/after plus exact ordered OUTPUT IDs before COMMIT; legacy no-baseline calls retain strict global CAS. Five WPF append routes (clipboard rows, duplicate, simple Excel file, TSV Excel, catalog) pin baseline before dialog/read, retain existing frozen target and gate, accept own receipt before mapping/flush of draft cells even without preview. Unknown insertion/queued draft-cell COMMIT stops and clears unpublished/published Undo for that document, retains recovery input; no repeat. Existing set-based insert and catalog side effects unchanged; strict structural Undo does not reverse catalog creation. Source checks and isolated Pilot copy with component/foreign revision/buffered edit/paste/stale/archived cases authored, not run. Structured Excel/Revit refresh, replace/other writers and live WPF/SQL/performance acceptance remain open. No DDL/release/working DB.

### 10.12.2026 — прогресс .02.07/.02.06/.02.17

10.12.2026 — F61.02.07/.02.06/.02.17 PARTIAL: clipboard ReplaceRows (same/different count) uses original document CAS, separate archive guard, atomic receipt and exact inserted IDs; unchanged update preserves rev, missing/locked target fails closed, destructive replacement blocks surviving children/stage sources, foreign act price propagation blocked. Structured append captures original baseline before file selection, checks published snapshot through confirmation, uses scoped CAS/active KP and creates its own revision/receipt before COMMIT instead of reading possibly foreign rev afterward; cancellation checked before COMMIT. WPF uses existing background gate and confirmed local Undo receipts; unknown outcome clears pending/history and requires reconciliation. Existing append-only settings, duplicate fingerprint and bulk SQL preserved. Added targeted source and disposable Pilot replace/no-op/stale/archive/price preservation/append scenarios, not run. Existing update/Revit refresh, complete replacement financial dependency audit, recovery of modal replace choices, structured append scalability and actual acceptance remain open. No DDL/release/working DB.
