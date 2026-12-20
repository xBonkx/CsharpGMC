# S‑01 · Сначала подключить недоступные команды

По поручению владельца от 20.12.2026 этот список идёт перед очередью P0–P2. Выполнять сверху вниз в рамках существующих задач. Номера, статусы и claims сохраняются. Галочки ниже показывают сценарии и в счётчики R-ID повторно не входят. [Где проверять команды и что уже работает](S1_COVERAGE_MATRIX_20261213.md#неподключённые-команды-s-01).

## В первую очередь

- [ ] **Ctrl+D** — дублировать одну строку и выделенные позиции с комплектующими. [R36](S1_R36.md#s01-queue-r36)
  - 20.12.2026, main `cdc88e9bd`: подключена копия одной обычной корневой позиции без комплектующих через Ctrl+D и пункт «Копия строки»; переиспользован существующий scoped-маршрут вставки Ctrl+V, системный и внутренний буфер не изменяются. Массовое дублирование, комплектующие и живая SQL/WPF-приёмка остаются; галочка не закрыта. [R36](S1_R36.md#s01-queue-r36)
- [ ] **Копировать систему** со структурой и позициями. [R38](S1_R38.md#s01-queue-r38)
- [ ] **Ctrl+V** — вставлять несколько строк, строки с комплектующими и таблицу из Excel. Сохранить уже подключённую вставку одной позиции и числового столбца. [R36](S1_R36.md#s01-queue-r36) · [R44](S1_R44.md#s01-queue-r44)
  - 20.12.2026: сообщения Ctrl+V актуализированы — убрано «Вставка новых строк пока недоступна», отказы называют причину (несколько строк, комплектующие, неподходящее место, формат буфера) через прежние проверки доступности; недоступные пункты меню получили подсказки. SQL, сохранение, Undo и доступность не менялись; массовая вставка, комплектующие, Excel-строки и живая SQL/WPF-приёмка открыты. [R36](S1_R36.md#s01-queue-r36)
- [ ] **Материалы → Подставить закуп из справочника** — заполнять только пустые цены. [R24](S1_R24.md#s01-queue-r24)

## Смета, КП и импорт

- [ ] Создать КП из остатка этапов. [R18](S1_R18.md#s01-queue-r18) · [R38](S1_R38.md#s01-queue-r38)
- [ ] Заменить выделенные позиции строками из Excel по Ctrl+Shift+V. [R44](S1_R44.md#s01-queue-r44)
- [ ] Превратить позиции в раздел. [R40](S1_R40.md#s01-queue-r40)
- [ ] Проверить перенос между системами через перетаскивание с учётом уже работающей отдельной команды. [R38](S1_R38.md#s01-queue-r38)
- [ ] Свернуть м² на всё КП в обоих вариантах, включая только прямоугольные воздуховоды. Развернуть отдельную строку м². [R36](S1_R36.md#s01-queue-r36)
- [ ] Копировать расценки в полном объёме прежней команды. [R38](S1_R38.md#s01-queue-r38)
- [ ] Применять скидку к позициям. Скидка на итог уже доступна.
- [ ] Добавлять в КП несколько позиций из справочника за один раз. [R36](S1_R36.md#s01-queue-r36)
- [ ] Создавать объект одновременно с импортом новой сметы из Excel. [R44](S1_R44.md#s01-queue-r44)
- [ ] Подключить оставшиеся варианты обновления существующей сметы по спецификации. Сравнение и обновление объёмов обычного КП уже есть. [R45](S1_R45.md#s01-queue-r45)

## Материалы и Сводная

20.12.2026 · R27.02 · codex/r27-summary-clear-1220 · main 879741469c6a89c9d21f9c44cb88e3650f11d546. Карта: CostSummaryPane.Smr.ClearWork → SqlServerSmrExpenses.SetWorkUnitPrices(null, ServerRevision), EstimateView.CostSummary → ValidateCellInput для price. В WorkClear отсутствуют пункты СМР позиции с поставщиком и price нескольких строк. Подключить SummaryRatePlan/PrepareScopedSummaryRateCommand и CreateOwnedLogicalGroup(System) → SqlWriteExecutor (одна транзакция, selector, журнал, readback), CreateInverse вместо глобальной ревизии. Проверить состав, формулу, конфликт и Undo.

20.12.2026 · R27.02 PARTIAL · 6535b132d. Сводная КП: очистка price для 2–32 обычных корневых позиций одной системы без закупки и очистка work_cost/work_sell одной позиции с поставщиком при допуске ячейки и полном составе. Release App с предупреждениями, 126/126 адресных Core.Tests (SummarySystemPriceJournalProofTests, SqlScopedPurchasePriceTests, SummaryCommandPolicyTests, ScopedSummarySupplierMarkupRoutingTests): формулы, ноль/NULL, состав, отказ при изменённом readback, собственный inverse. Context7 WPF 10 не дал применимого уточнения. Остались группы СМР с закупкой и разные системы (System не подтверждает межсистемный состав, Supplier требует общего поставщика), живые SQL/WPF, конфликт двух клиентов, Undo на стенде и полный прогон при выпуске.

- [ ] Назначать нового поставщика группе позиций, включая первое назначение. Одиночное меню подключено в 729fcf431. [R27](S1_R27.md#s01-queue-r27)
- [ ] Очищать закупочную и клиентскую цены материала для выделенных строк. [R27](S1_R27.md#s01-queue-r27)
  - 20.12.2026, main `cdc88e9bd`: массовая очистка закупочной цены материала (`purchase_price`) для нескольких обычных корневых позиций одной системы в неподписанном КП подключена в меню «Сводной» через существующий `AddScopedSummaryWorkClearItems` с проверкой всей выборки и подтверждением количества. Одиночная очистка, цена клиенту, факт по счёту, закупка, комплектующие, связанные/подписанные формы и живая SQL/WPF-приёмка остаются; `R27` открыт. [R27](S1_R27.md#s01-queue-r27)
- [ ] Проверить групповые очистки цен СМР для строк с закупкой и разных систем. Подключить поддержанные старым маршрутом варианты с проверкой полного состава. [R27](S1_R27.md#s01-queue-r27)
  - 20.12.2026: названия команд очистки в меню «Сводной» при выделении нескольких позиций показывают количество выбранных позиций — «Очистить закуп СМР (5)», «Очистить розницу СМР (5)», «Очистить закупочную цену материала (5)»; при одной позиции названия прежние. Количество берётся из той же полной выборки `targets`, что и в подтверждении; SQL, бизнес-логика, доступность, сохранение и Undo не менялись; сами групповые очистки СМР для строк с закупкой и разных систем остаются открытыми. [R27](S1_R27.md#s01-queue-r27)

## Закупки и выдача

- [ ] Провести повторный приход после частичной поставки. [R33](S1_R33.md#s01-queue-r33)
- [ ] Провести выдачу на объект, возврат с объекта и возврат поставщику. [R33](S1_R33.md#s01-queue-r33)
- [ ] Подключить «Изготовлено → на склад». [R33](S1_R33.md#s01-queue-r33)
- [ ] Изменять и удалять движения из истории с пересчётом остатков. [R33](S1_R33.md#s01-queue-r33)
- [ ] Довести импорт контроля оборудования из Excel сверх уже разрешённой записи полей после предпросмотра. [R46](S1_R46.md#s01-queue-r46)
- [ ] Создавать и удалять ведомости, менять номер, дату, получателя и выдавшего. [R34](S1_R34.md#s01-queue-r34)
- [ ] Менять количество и состав ведомости, добавлять весь остаток, отмечать складские позиции и убирать строки. [R34](S1_R34.md#s01-queue-r34)
- [ ] Фиксировать ведомость и снимать фиксацию. [R34](S1_R34.md#s01-queue-r34)

## КС, договоры и справочники

- [ ] Подключить переключатель «СМР по системам» в КС. Сверить отказ удаления доппозиции в отдельных финансовых формах с прежними правилами КС.
- [ ] Довести редактирование реквизитов договора, включая тег, организацию и папку. [R41](S1_R41.md#s01-queue-r41)
- [ ] Сверить допустимые варианты копирования связанных документов, архивирования КП, удаления и восстановления через корзину. Сохранить защиту связей этапов и парных ДС. [R41](S1_R41.md#s01-queue-r41) · [R42](S1_R42.md#s01-queue-r42)
- [ ] Редактировать организации, номенклатуру и цены в справочниках. [R43](S1_R43.md#s01-queue-r43)
- [ ] Открывать общий список писем по всем доступным объектам. [R49](S1_R49.md#s01-queue-r49)

Для каждого сценария сверить старый и новый маршруты, сохранить правила отказа, проверить конфликт и свою отмену. Для 500+ возвращать исходный ID в реализацию только при подтверждённом дефекте. Отложенные владельцем модули не включены.

---

# Рабочая очередь S‑01

[Отчёты перед очередью за 18–20 декабря](https://github.com/xBonkx/CsharpGMC/blob/7c26a7f0600f77f8fb3c4ee8816fafb378d65fc5/docs/S1_REMAINING_STEPS_20261214.md#L61-L129). Результат записывать в связанной карточке по R-ID.

**Нумерация открытых задач идёт с №1: сначала P0, затем P1, затем P2.** Номера здесь обозначают порядок работы. Готовые по коду вынесены из этой нумерации, но остаются в приёмке. Номера и ссылки карточек приёмки, статусы и внутренние R-ID не меняются.

## P0 · До первого рабочего запуска

**Пять вкладок:** КП, Материалы, Сводная, Итоги, КС‑2 / КС‑3. Для смешанных блоков P0 относится к основным рабочим сценариям этих вкладок, а не ко всем вариантам. Закупки как отдельная вкладка, справочник машин, списки на допуск и письма запуск не блокируют.

**КП, критерий первого запуска:** на обычном договоре собрать коммерческое от начала до файла: открыть или создать КП, внести объёмы и цены, сверить Материалы, Сводную и Итоги, сохранить, переоткрыть и сформировать КП. Вкладка «Закупки» для этого не нужна.

**КС, отдельный обязательный сценарий:** открыть прежний акт, создать обычные КС‑2 / КС‑3, сверить объёмы и суммы, выгрузить рабочий Excel. Уже готовый код проверяется в приёмке, не назначается заново без дефекта.

1. [Общая очередь сохранения и смена документа](S1_R53.md#s01-queue-r53)
2. [Подтверждение записи и восстановление после обрыва](S1_R56.md#s01-queue-r56)
3. [Прямой ввод количества и цены в КП](S1_R21.md#s01-queue-r21)
4. [Атомарный пересчёт итогов](S1_R55.md#s01-queue-r55)
5. [Обновление после правок коллеги и переподключения](S1_R58.md#s01-queue-r58)
6. [Отмена и повтор только своей правки](S1_R57.md#s01-queue-r57)
7. [Материалы: обычные правки цен и примечаний](S1_R24.md#s01-queue-r24)
8. [Материалы: обычная работа с группами и комплектующими](S1_R26.md#s01-queue-r26)
9. [Сводная: обычные правки](S1_R27.md#s01-queue-r27)
10. [Итоги и Сводная: согласованный пересчёт цен, наценок и сумм](S1_R28.md#s01-queue-r28)

## P1 · Следующие рабочие функции

Письма и списки людей/допуска — **P1**: брать эти сценарии из [служебных операций](S1_R49.md#s01-queue-r49), не повышая весь блок и остальные служебные функции. Это не новые пункты и не меняет номера.

11. [Согласованный пересчёт этапов и остатков](S1_R18.md#s01-queue-r18)
12. [Правка распределённых количеств и формул](S1_R15.md#s01-queue-r15)
13. [Добавление и удаление строк Закупок](S1_R31.md#s01-queue-r31)
14. [Приход, возврат и учёт движений](S1_R33.md#s01-queue-r33)
15. [Состав и фиксация ведомостей выдачи](S1_R34.md#s01-queue-r34)
16. [Добавление, вставка и удаление позиций](S1_R36.md#s01-queue-r36)
17. [Структура разделов и систем](S1_R40.md#s01-queue-r40)
18. [Правки карточек объектов, договоров и соглашений](S1_R41.md#s01-queue-r41)
19. [Создание и структура договоров и соглашений](S1_R42.md#s01-queue-r42)
20. [Справочники и поставщики](S1_R43.md#s01-queue-r43)
21. [Импорт новой сметы и добавление Excel](S1_R44.md#s01-queue-r44)
22. [Обновление существующей сметы по спецификации](S1_R45.md#s01-queue-r45)

## P2 · Отложенные задачи

23. [Массовое распределение и очистка этапов](S1_R16.md#s01-queue-r16)
24. [Массовые реквизиты и статусы Закупок](S1_R32.md#s01-queue-r32)
25. [Копирование и перенос между разделами и документами](S1_R38.md#s01-queue-r38)
26. [Импорт Закупок и другие пакетные импорты](S1_R46.md#s01-queue-r46)
27. [Служебные записи и метаданные](S1_R49.md#s01-queue-r49)
28. [Крупные атомарные пакеты и ограничения SQL](S1_R60.md#s01-queue-r60)

## Готово по коду · Не входит в нумерацию открытых задач

- Штатный запуск, отсутствие обхода старым режимом, открытие КП и защита от перезаписи: приёмка №657–661 (№660 — отдельный сценарий ввода).
- КС‑2 / КС‑3 остаются обязательными для первого запуска: обычная работа с актами передана на [приёмку №535](S1_ACCEPTANCE.md#s01-accept-535), отдельные связанные проверки — [№529](S1_ACCEPTANCE.md#s01-accept-529), [№533](S1_ACCEPTANCE.md#s01-accept-533), [№534](S1_ACCEPTANCE.md#s01-accept-534). Новую задачу реализации не добавляем без обнаруженного дефекта.
- Готовые части Итогов: [приёмка №536](S1_ACCEPTANCE.md#s01-accept-536), [№575](S1_ACCEPTANCE.md#s01-accept-575), [№577](S1_ACCEPTANCE.md#s01-accept-577). Незавершённый пересчёт остаётся в P0.
- Отмена и повтор только своей правки (№6/R57.01, КП/Материалы/Сводная/Итоги, основные сценарии P0): CODE DONE / CODE READY 19.12.2026; живая приёмка владельцем отдельно. R57.02–.07 (КС, этапы, закупки, структура, cross-owner) открыты.

## Карточки 000–099

Выше — порядок работы. Здесь — указатель по номеру. Статус, зависимости, claims и доказательства хранить в самой карточке. Перед выбором сверить [исходные критерии](S1_BASELINE.md) по своему сценарию. Для поиска микро-ID без вывода длинных строк использовать `rg -n --max-columns 180 --max-columns-preview 'R27[.]02\b' docs/S1_R27.md`. Читать целиком только нужную запись и её зависимости.

- <a id="s01-queue-r15"></a>[R15 · №009](S1_R15.md)
- <a id="s01-queue-r16"></a>[R16 · №010](S1_R16.md)
- <a id="s01-queue-r18"></a>[R18 · №011](S1_R18.md)
- <a id="s01-queue-r21"></a>[R21 · №012](S1_R21.md)
- <a id="s01-queue-r24"></a>[R24 · №014](S1_R24.md)
- <a id="s01-queue-r26"></a>[R26 · №016](S1_R26.md)
- <a id="s01-queue-r27"></a>[R27 · №017](S1_R27.md)
- <a id="s01-queue-r28"></a>[R28 · №018](S1_R28.md)
- <a id="s01-queue-r31"></a>[R31 · №020](S1_R31.md)
- <a id="s01-queue-r32"></a>[R32 · №021](S1_R32.md)
- <a id="s01-queue-r33"></a>[R33 · №022](S1_R33.md)
- <a id="s01-queue-r34"></a>[R34 · №023](S1_R34.md)
- <a id="s01-queue-r36"></a>[R36 · №024](S1_R36.md)
- <a id="s01-queue-r38"></a>[R38 · №025](S1_R38.md)
- <a id="s01-queue-r40"></a>[R40 · №027](S1_R40.md)
- <a id="s01-queue-r41"></a>[R41 · №028](S1_R41.md)
- <a id="s01-queue-r42"></a>[R42 · №029](S1_R42.md)
- <a id="s01-queue-r43"></a>[R43 · №030](S1_R43.md)
- <a id="s01-queue-r44"></a>[R44 · №031](S1_R44.md)
- <a id="s01-queue-r45"></a>[R45 · №032](S1_R45.md)
- <a id="s01-queue-r46"></a>[R46 · №033](S1_R46.md)
- <a id="s01-queue-r49"></a>[R49 · №034](S1_R49.md)
- <a id="s01-queue-r53"></a>[R53 · №035](S1_R53.md)
- <a id="s01-queue-r55"></a>[R55 · №037](S1_R55.md)
- <a id="s01-queue-r56"></a>[R56 · №038](S1_R56.md)
- <a id="s01-queue-r57"></a>[R57 · №039](S1_R57.md)
- <a id="s01-queue-r58"></a>[R58 · №040](S1_R58.md)
- <a id="s01-queue-r60"></a>[R60 · №042](S1_R60.md)

## Остальные разделы

- [100–499 · Улучшения, аудит, проверки, внедрение](S1_CHECKS.md)
- [500–999 · Реализации на приёмке](S1_ACCEPTANCE.md) · [Как передавать](S1_HANDOFF.md)
- [1000+ · Выполненное и доказательства](S1_COMPLETED.md)
- [История работ](S1_LOG_20261218.md) · [Снимок до разделения](https://github.com/xBonkx/CsharpGMC/blob/e4c5bc03e30a3b493794c50e22cbbc3df6716f02/docs/S1_REMAINING_STEPS_20261214.md)

При переносе записи менять ссылки на неё и сохранять её ID. Счётчики вести по исходным записям, без указателя и верхнего списка команд.

<details>
<summary>Переходы по прежним ссылкам на приёмку и проверки</summary>

- <a id="s01-audit-six-1812"></a>[s01-audit-six-1812](S1_LOG_20261218.md#s01-audit-six-1812)
- <a id="s01-check-1612-03-00-a"></a>[s01-check-1612-03-00-a](S1_CHECKS.md#s01-check-1612-03-00-a)
- <a id="s01-check-1612-03-00-b"></a>[s01-check-1612-03-00-b](S1_CHECKS.md#s01-check-1612-03-00-b)
- <a id="s01-check-1612-03-30-a"></a>[s01-check-1612-03-30-a](S1_CHECKS.md#s01-check-1612-03-30-a)
- <a id="s01-check-1612-03-30-b"></a>[s01-check-1612-03-30-b](S1_CHECKS.md#s01-check-1612-03-30-b)
- <a id="s01-check-1612-03-30-c"></a>[s01-check-1612-03-30-c](S1_CHECKS.md#s01-check-1612-03-30-c)
- <a id="s01-check-1612-03-30-d"></a>[s01-check-1612-03-30-d](S1_CHECKS.md#s01-check-1612-03-30-d)
- <a id="s01-check-1612-03-30-e"></a>[s01-check-1612-03-30-e](S1_CHECKS.md#s01-check-1612-03-30-e)
- <a id="s01-check-1612-04-00-a"></a>[s01-check-1612-04-00-a](S1_CHECKS.md#s01-check-1612-04-00-a)
- <a id="s01-check-1612-04-00-b"></a>[s01-check-1612-04-00-b](S1_CHECKS.md#s01-check-1612-04-00-b)
- <a id="s01-check-1612-04-00-c"></a>[s01-check-1612-04-00-c](S1_CHECKS.md#s01-check-1612-04-00-c)
- <a id="s01-check-1612-04-30-a"></a>[s01-check-1612-04-30-a](S1_CHECKS.md#s01-check-1612-04-30-a)
- <a id="s01-check-1612-04-30-b"></a>[s01-check-1612-04-30-b](S1_CHECKS.md#s01-check-1612-04-30-b)
- <a id="s01-check-1612-04-30-c"></a>[s01-check-1612-04-30-c](S1_CHECKS.md#s01-check-1612-04-30-c)
- <a id="s01-check-1612-05-00-a"></a>[s01-check-1612-05-00-a](S1_CHECKS.md#s01-check-1612-05-00-a)
- <a id="s01-check-1612-05-00-b"></a>[s01-check-1612-05-00-b](S1_CHECKS.md#s01-check-1612-05-00-b)
- <a id="s01-check-1612-05-00-c"></a>[s01-check-1612-05-00-c](S1_CHECKS.md#s01-check-1612-05-00-c)
- <a id="s01-check-1612-05-30-a"></a>[s01-check-1612-05-30-a](S1_CHECKS.md#s01-check-1612-05-30-a)
- <a id="s01-check-1612-05-30-b"></a>[s01-check-1612-05-30-b](S1_CHECKS.md#s01-check-1612-05-30-b)
- <a id="s01-check-1612-05-30-c"></a>[s01-check-1612-05-30-c](S1_CHECKS.md#s01-check-1612-05-30-c)
- <a id="s01-check-1612-06-00-a"></a>[s01-check-1612-06-00-a](S1_CHECKS.md#s01-check-1612-06-00-a)
- <a id="s01-check-1612-06-00-b"></a>[s01-check-1612-06-00-b](S1_CHECKS.md#s01-check-1612-06-00-b)
- <a id="s01-check-1612-06-00-c"></a>[s01-check-1612-06-00-c](S1_CHECKS.md#s01-check-1612-06-00-c)
- <a id="s01-check-1612-06-30-a"></a>[s01-check-1612-06-30-a](S1_CHECKS.md#s01-check-1612-06-30-a)
- <a id="s01-check-1612-06-30-b"></a>[s01-check-1612-06-30-b](S1_CHECKS.md#s01-check-1612-06-30-b)
- <a id="s01-check-1612-06-30-c"></a>[s01-check-1612-06-30-c](S1_CHECKS.md#s01-check-1612-06-30-c)
- <a id="s01-check-1612-06-30-d"></a>[s01-check-1612-06-30-d](S1_CHECKS.md#s01-check-1612-06-30-d)
- <a id="s01-check-1612-07-00-hold"></a>[s01-check-1612-07-00-hold](S1_CHECKS.md#s01-check-1612-07-00-hold)
- <a id="s01-check-1612-07-00-wait"></a>[s01-check-1612-07-00-wait](S1_CHECKS.md#s01-check-1612-07-00-wait)
- <a id="s01-accept-508"></a>[№508](S1_ACCEPTANCE.md#s01-accept-508)
- <a id="s01-accept-509"></a>[№509](S1_ACCEPTANCE.md#s01-accept-509)
- <a id="s01-accept-510"></a>[№510](S1_ACCEPTANCE.md#s01-accept-510)
- <a id="s01-accept-511"></a>[№511](S1_ACCEPTANCE.md#s01-accept-511)
- <a id="s01-accept-512"></a>[№512](S1_ACCEPTANCE.md#s01-accept-512)
- <a id="s01-accept-513"></a>[№513](S1_ACCEPTANCE.md#s01-accept-513)
- <a id="s01-accept-514"></a>[№514](S1_ACCEPTANCE.md#s01-accept-514)
- <a id="s01-accept-515"></a>[№515](S1_ACCEPTANCE.md#s01-accept-515)
- <a id="s01-accept-516"></a>[№516](S1_ACCEPTANCE.md#s01-accept-516)
- <a id="s01-accept-517"></a>[№517](S1_ACCEPTANCE.md#s01-accept-517)
- <a id="s01-accept-518"></a>[№518](S1_ACCEPTANCE.md#s01-accept-518)
- <a id="s01-accept-519"></a>[№519](S1_ACCEPTANCE.md#s01-accept-519)
- <a id="s01-accept-520"></a>[№520](S1_ACCEPTANCE.md#s01-accept-520)
- <a id="s01-accept-521"></a>[№521](S1_ACCEPTANCE.md#s01-accept-521)
- <a id="s01-accept-522"></a>[№522](S1_ACCEPTANCE.md#s01-accept-522)
- <a id="s01-accept-523"></a>[№523](S1_ACCEPTANCE.md#s01-accept-523)
- <a id="s01-accept-524"></a>[№524](S1_ACCEPTANCE.md#s01-accept-524)
- <a id="s01-accept-525"></a>[№525](S1_ACCEPTANCE.md#s01-accept-525)
- <a id="s01-accept-526"></a>[№526](S1_ACCEPTANCE.md#s01-accept-526)
- <a id="s01-accept-527"></a>[№527](S1_ACCEPTANCE.md#s01-accept-527)
- <a id="s01-accept-528"></a>[№528](S1_ACCEPTANCE.md#s01-accept-528)
- <a id="s01-accept-529"></a>[№529](S1_ACCEPTANCE.md#s01-accept-529)
- <a id="s01-accept-530"></a>[№530](S1_ACCEPTANCE.md#s01-accept-530)
- <a id="s01-accept-531"></a>[№531](S1_ACCEPTANCE.md#s01-accept-531)
- <a id="s01-accept-532"></a>[№532](S1_ACCEPTANCE.md#s01-accept-532)
- <a id="s01-accept-533"></a>[№533](S1_ACCEPTANCE.md#s01-accept-533)
- <a id="s01-accept-534"></a>[№534](S1_ACCEPTANCE.md#s01-accept-534)
- <a id="s01-accept-535"></a>[№535](S1_ACCEPTANCE.md#s01-accept-535)
- <a id="s01-accept-536"></a>[№536](S1_ACCEPTANCE.md#s01-accept-536)
- <a id="s01-accept-537"></a>[№537](S1_ACCEPTANCE.md#s01-accept-537)
- <a id="s01-accept-538"></a>[№538](S1_ACCEPTANCE.md#s01-accept-538)
- <a id="s01-accept-539"></a>[№539](S1_ACCEPTANCE.md#s01-accept-539)
- <a id="s01-accept-540"></a>[№540](S1_ACCEPTANCE.md#s01-accept-540)
- <a id="s01-accept-541"></a>[№541](S1_ACCEPTANCE.md#s01-accept-541)
- <a id="s01-accept-542"></a>[№542](S1_ACCEPTANCE.md#s01-accept-542)
- <a id="s01-accept-543"></a>[№543](S1_ACCEPTANCE.md#s01-accept-543)
- <a id="s01-accept-544"></a>[№544](S1_ACCEPTANCE.md#s01-accept-544)
- <a id="s01-accept-545"></a>[№545](S1_ACCEPTANCE.md#s01-accept-545)
- <a id="s01-accept-546"></a>[№546](S1_ACCEPTANCE.md#s01-accept-546)
- <a id="s01-accept-547"></a>[№547](S1_ACCEPTANCE.md#s01-accept-547)
- <a id="s01-accept-548"></a>[№548](S1_ACCEPTANCE.md#s01-accept-548)
- <a id="s01-accept-549"></a>[№549](S1_ACCEPTANCE.md#s01-accept-549)
- <a id="s01-accept-550"></a>[№550](S1_ACCEPTANCE.md#s01-accept-550)
- <a id="s01-accept-551"></a>[№551](S1_ACCEPTANCE.md#s01-accept-551)
- <a id="s01-accept-552"></a>[№552](S1_ACCEPTANCE.md#s01-accept-552)
- <a id="s01-accept-553"></a>[№553](S1_ACCEPTANCE.md#s01-accept-553)
- <a id="s01-accept-554"></a>[№554](S1_ACCEPTANCE.md#s01-accept-554)
- <a id="s01-accept-555"></a>[№555](S1_ACCEPTANCE.md#s01-accept-555)
- <a id="s01-accept-556"></a>[№556](S1_ACCEPTANCE.md#s01-accept-556)
- <a id="s01-accept-557"></a>[№557](S1_ACCEPTANCE.md#s01-accept-557)
- <a id="s01-accept-558"></a>[№558](S1_ACCEPTANCE.md#s01-accept-558)
- <a id="s01-accept-559"></a>[№559](S1_ACCEPTANCE.md#s01-accept-559)
- <a id="s01-accept-560"></a>[№560](S1_ACCEPTANCE.md#s01-accept-560)
- <a id="s01-accept-561"></a>[№561](S1_ACCEPTANCE.md#s01-accept-561)
- <a id="s01-accept-562"></a>[№562](S1_ACCEPTANCE.md#s01-accept-562)
- <a id="s01-accept-563"></a>[№563](S1_ACCEPTANCE.md#s01-accept-563)
- <a id="s01-accept-564"></a>[№564](S1_ACCEPTANCE.md#s01-accept-564)
- <a id="s01-accept-565"></a>[№565](S1_ACCEPTANCE.md#s01-accept-565)
- <a id="s01-accept-566"></a>[№566](S1_ACCEPTANCE.md#s01-accept-566)
- <a id="s01-accept-567"></a>[№567](S1_ACCEPTANCE.md#s01-accept-567)
- <a id="s01-accept-568"></a>[№568](S1_ACCEPTANCE.md#s01-accept-568)
- <a id="s01-accept-569"></a>[№569](S1_ACCEPTANCE.md#s01-accept-569)
- <a id="s01-accept-570"></a>[№570](S1_ACCEPTANCE.md#s01-accept-570)
- <a id="s01-accept-571"></a>[№571](S1_ACCEPTANCE.md#s01-accept-571)
- <a id="s01-accept-572"></a>[№572](S1_ACCEPTANCE.md#s01-accept-572)
- <a id="s01-accept-573"></a>[№573](S1_ACCEPTANCE.md#s01-accept-573)
- <a id="s01-accept-574"></a>[№574](S1_ACCEPTANCE.md#s01-accept-574)
- <a id="s01-accept-575"></a>[№575](S1_ACCEPTANCE.md#s01-accept-575)
- <a id="s01-accept-577"></a>[№577](S1_ACCEPTANCE.md#s01-accept-577)
- <a id="s01-accept-578"></a>[№578](S1_ACCEPTANCE.md#s01-accept-578)
- <a id="s01-accept-579"></a>[№579](S1_ACCEPTANCE.md#s01-accept-579)
- <a id="s01-accept-580"></a>[№580](S1_ACCEPTANCE.md#s01-accept-580)
- <a id="s01-accept-581"></a>[№581](S1_ACCEPTANCE.md#s01-accept-581)
- <a id="s01-accept-582"></a>[№582](S1_ACCEPTANCE.md#s01-accept-582)
- <a id="s01-accept-583"></a>[№583](S1_ACCEPTANCE.md#s01-accept-583)
- <a id="s01-accept-584"></a>[№584](S1_ACCEPTANCE.md#s01-accept-584)
- <a id="s01-accept-585"></a>[№585](S1_ACCEPTANCE.md#s01-accept-585)
- <a id="s01-accept-586"></a>[№586](S1_ACCEPTANCE.md#s01-accept-586)
- <a id="s01-accept-587"></a>[№587](S1_ACCEPTANCE.md#s01-accept-587)
- <a id="s01-accept-588"></a>[№588](S1_ACCEPTANCE.md#s01-accept-588)
- <a id="s01-accept-589"></a>[№589](S1_ACCEPTANCE.md#s01-accept-589)
- <a id="s01-accept-590"></a>[№590](S1_ACCEPTANCE.md#s01-accept-590)
- <a id="s01-accept-591"></a>[№591](S1_ACCEPTANCE.md#s01-accept-591)
- <a id="s01-accept-592"></a>[№592](S1_ACCEPTANCE.md#s01-accept-592)
- <a id="s01-accept-593"></a>[№593](S1_ACCEPTANCE.md#s01-accept-593)
- <a id="s01-accept-594"></a>[№594](S1_ACCEPTANCE.md#s01-accept-594)
- <a id="s01-accept-595"></a>[№595](S1_ACCEPTANCE.md#s01-accept-595)
- <a id="s01-accept-596"></a>[№596](S1_ACCEPTANCE.md#s01-accept-596)
- <a id="s01-accept-597"></a>[№597](S1_ACCEPTANCE.md#s01-accept-597)
- <a id="s01-accept-598"></a>[№598](S1_ACCEPTANCE.md#s01-accept-598)
- <a id="s01-accept-599"></a>[№599](S1_ACCEPTANCE.md#s01-accept-599)
- <a id="s01-accept-600"></a>[№600](S1_ACCEPTANCE.md#s01-accept-600)
- <a id="s01-accept-601"></a>[№601](S1_ACCEPTANCE.md#s01-accept-601)
- <a id="s01-accept-602"></a>[№602](S1_ACCEPTANCE.md#s01-accept-602)
- <a id="s01-accept-603"></a>[№603](S1_ACCEPTANCE.md#s01-accept-603)
- <a id="s01-accept-604"></a>[№604](S1_ACCEPTANCE.md#s01-accept-604)
- <a id="s01-accept-605"></a>[№605](S1_ACCEPTANCE.md#s01-accept-605)
- <a id="s01-accept-606"></a>[№606](S1_ACCEPTANCE.md#s01-accept-606)
- <a id="s01-accept-607"></a>[№607](S1_ACCEPTANCE.md#s01-accept-607)
- <a id="s01-accept-608"></a>[№608](S1_ACCEPTANCE.md#s01-accept-608)
- <a id="s01-accept-609"></a>[№609](S1_ACCEPTANCE.md#s01-accept-609)
- <a id="s01-accept-610"></a>[№610](S1_ACCEPTANCE.md#s01-accept-610)
- <a id="s01-accept-611"></a>[№611](S1_ACCEPTANCE.md#s01-accept-611)
- <a id="s01-accept-612"></a>[№612](S1_ACCEPTANCE.md#s01-accept-612)
- <a id="s01-accept-613"></a>[№613](S1_ACCEPTANCE.md#s01-accept-613)
- <a id="s01-accept-614"></a>[№614](S1_ACCEPTANCE.md#s01-accept-614)
- <a id="s01-accept-615"></a>[№615](S1_ACCEPTANCE.md#s01-accept-615)
- <a id="s01-accept-616"></a>[№616](S1_ACCEPTANCE.md#s01-accept-616)
- <a id="s01-accept-617"></a>[№617](S1_ACCEPTANCE.md#s01-accept-617)
- <a id="s01-accept-618"></a>[№618](S1_ACCEPTANCE.md#s01-accept-618)
- <a id="s01-accept-619"></a>[№619](S1_ACCEPTANCE.md#s01-accept-619)
- <a id="s01-accept-620"></a>[№620](S1_ACCEPTANCE.md#s01-accept-620)
- <a id="s01-accept-621"></a>[№621](S1_ACCEPTANCE.md#s01-accept-621)
- <a id="s01-accept-622"></a>[№622](S1_ACCEPTANCE.md#s01-accept-622)
- <a id="s01-accept-623"></a>[№623](S1_ACCEPTANCE.md#s01-accept-623)
- <a id="s01-accept-624"></a>[№624](S1_ACCEPTANCE.md#s01-accept-624)
- <a id="s01-accept-625"></a>[№625](S1_ACCEPTANCE.md#s01-accept-625)
- <a id="s01-accept-626"></a>[№626](S1_ACCEPTANCE.md#s01-accept-626)
- <a id="s01-accept-627"></a>[№627](S1_ACCEPTANCE.md#s01-accept-627)
- <a id="s01-accept-628"></a>[№628](S1_ACCEPTANCE.md#s01-accept-628)
- <a id="s01-accept-629"></a>[№629](S1_ACCEPTANCE.md#s01-accept-629)
- <a id="s01-accept-630"></a>[№630](S1_ACCEPTANCE.md#s01-accept-630)
- <a id="s01-accept-631"></a>[№631](S1_ACCEPTANCE.md#s01-accept-631)
- <a id="s01-accept-632"></a>[№632](S1_ACCEPTANCE.md#s01-accept-632)
- <a id="s01-accept-633"></a>[№633](S1_ACCEPTANCE.md#s01-accept-633)
- <a id="s01-accept-634"></a>[№634](S1_ACCEPTANCE.md#s01-accept-634)
- <a id="s01-accept-635"></a>[№635](S1_ACCEPTANCE.md#s01-accept-635)
- <a id="s01-accept-636"></a>[№636](S1_ACCEPTANCE.md#s01-accept-636)
- <a id="s01-accept-637"></a>[№637](S1_ACCEPTANCE.md#s01-accept-637)
- <a id="s01-accept-638"></a>[№638](S1_ACCEPTANCE.md#s01-accept-638)
- <a id="s01-accept-639"></a>[№639](S1_ACCEPTANCE.md#s01-accept-639)
- <a id="s01-accept-640"></a>[№640](S1_ACCEPTANCE.md#s01-accept-640)
- <a id="s01-accept-641"></a>[№641](S1_ACCEPTANCE.md#s01-accept-641)
- <a id="s01-accept-642"></a>[№642](S1_ACCEPTANCE.md#s01-accept-642)
- <a id="s01-accept-643"></a>[№643](S1_ACCEPTANCE.md#s01-accept-643)
- <a id="s01-accept-644"></a>[№644](S1_ACCEPTANCE.md#s01-accept-644)
- <a id="s01-accept-645"></a>[№645](S1_ACCEPTANCE.md#s01-accept-645)
- <a id="s01-accept-646"></a>[№646](S1_ACCEPTANCE.md#s01-accept-646)
- <a id="s01-accept-647"></a>[№647](S1_ACCEPTANCE.md#s01-accept-647)
- <a id="s01-accept-648"></a>[№648](S1_ACCEPTANCE.md#s01-accept-648)
- <a id="s01-accept-649"></a>[№649](S1_ACCEPTANCE.md#s01-accept-649)
- <a id="s01-accept-650"></a>[№650](S1_ACCEPTANCE.md#s01-accept-650)
- <a id="s01-accept-651"></a>[№651](S1_ACCEPTANCE.md#s01-accept-651)
- <a id="s01-accept-652"></a>[№652](S1_ACCEPTANCE.md#s01-accept-652)
- <a id="s01-accept-653"></a>[№653](S1_ACCEPTANCE.md#s01-accept-653)
- <a id="s01-accept-654"></a>[№654](S1_ACCEPTANCE.md#s01-accept-654)
- <a id="s01-accept-655"></a>[№655](S1_ACCEPTANCE.md#s01-accept-655)
- <a id="s01-accept-656"></a>[№656](S1_ACCEPTANCE.md#s01-accept-656)
- <a id="s01-queue-r62"></a>[s01-queue-r62](S1_ACCEPTANCE.md#s01-queue-r62)
- <a id="s01-queue-r63"></a>[s01-queue-r63](S1_ACCEPTANCE.md#s01-queue-r63)
- <a id="s01-queue-r59"></a>[s01-queue-r59](S1_ACCEPTANCE.md#s01-queue-r59)
- <a id="s01-accept-659"></a>[№659](S1_ACCEPTANCE.md#s01-accept-659)
- <a id="s01-accept-660"></a>[№660](S1_ACCEPTANCE.md#s01-accept-660)
- <a id="s01-queue-r54"></a>[s01-queue-r54](S1_ACCEPTANCE.md#s01-queue-r54)
- <a id="s01-accept-661"></a>[№661](S1_ACCEPTANCE.md#s01-accept-661)
- <a id="s01-not-applicable-1155"></a>[s01-not-applicable-1155](S1_COMPLETED.md#s01-not-applicable-1155)
- <a id="s01-not-applicable-1156"></a>[s01-not-applicable-1156](S1_COMPLETED.md#s01-not-applicable-1156)
- <a id="s01-not-applicable-1157"></a>[s01-not-applicable-1157](S1_COMPLETED.md#s01-not-applicable-1157)
- <a id="s01-check-1612-08-00"></a>[s01-check-1612-08-00](S1_COMPLETED.md#s01-check-1612-08-00)
- <a id="s01-check-1612-08-00-issue"></a>[s01-check-1612-08-00-issue](S1_COMPLETED.md#s01-check-1612-08-00-issue)
- <a id="s01-check-1612-0830"></a>[s01-check-1612-0830](S1_COMPLETED.md#s01-check-1612-0830)
- <a id="s01-check-1612-0830-materials"></a>[s01-check-1612-0830-materials](S1_COMPLETED.md#s01-check-1612-0830-materials)
- <a id="s01-check-1612-0900"></a>[s01-check-1612-0900](S1_COMPLETED.md#s01-check-1612-0900)
- <a id="s01-check-1612-0913"></a>[s01-check-1612-0913](S1_COMPLETED.md#s01-check-1612-0913)
- <a id="s01-check-1612-0930"></a>[s01-check-1612-0930](S1_COMPLETED.md#s01-check-1612-0930)
- <a id="s01-check-1612-0930-clone-system"></a>[s01-check-1612-0930-clone-system](S1_COMPLETED.md#s01-check-1612-0930-clone-system)
- <a id="s01-check-1612-0930-act-export"></a>[s01-check-1612-0930-act-export](S1_COMPLETED.md#s01-check-1612-0930-act-export)

</details>
