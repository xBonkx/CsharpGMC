# ACCEPTANCE CTX — приёмка семейства контекстных меню (CTX-001…035), 29.11.2026

Бронь: zcode-acc-ctx-20261129 (коммит брони `90c915c4`), ветка work/zcode-acc-ctx-20261129, 29 ID из [ACCEPTANCE_TODO](ACCEPTANCE_TODO.md) — всё семейство «Контекстные меню» целиком. C#-код приёмки: `90c915c4` (код идентичен `62df60ec`; бронь меняла только docs). Python-эталон: xBonkx/gmcsmeta `4879a30` (sparse-клон smeta/).

## Итог

**29/29 остаются CODE READY, 0 DONE, 0 PARTIAL, 0 BLOCKED, дефектов не найдено.** Реализация каждого ID сверена с исходным критерием в коде и подтверждена исполненными проверками; непокрытым остатком у всех является физический интерактив (ПКМ/клавиатура/DPI/двухклиентские проходки по матрице состояний), который не исполнен в этом проходе. По правилу очереди при неполной приёмке без дефекта родитель остаётся CODE READY — ниже per-ID доказательства и точный остаток.

## Что фактически исполнено (все на Release, SHA 90c915c4)

1. **Полный базис**: `dotnet test GmcSmeta.slnx -c Release` — **4039/4039**, exit 0 (~13 с).
2. **Профильные контракт-тесты CTX** (фильтр ContextTarget/ContextNavigation/DocumentMenuMutation/MainAndAddMenuParity/EstimateHeaderMutation/MaterialsPalette/StageAndPaletteMenu/PeopleEntrySelection/KsExtraAsync/SystemCopy/EstimateClipboard/PriceLike/IndentHierarchy/EstimateNestedVisibility/CardImportTarget): **123/123**. Ранее в MASTER эти тесты значились «authored, not run» — теперь реально исполнены.
3. **App.Checks SQL+GUI на живой demo-БД** `GmcSmetaPilot_Test_Agreement_Demo_e390aff745b0` (`--demo`, read-only, exit 0): WPF-окна 1366/1920 px на 2504 строках, editor WPF smoke, «Settings menu and font scale OK», Materials 25 000 позиций — filter parity + nested disclosure + reference checks OK; гварды отказов (справочники, ПТО, паспорта, металл, Excel fingerprint, корзина/undo) не меняют базу.
4. **E2E Pilot** (собственная одноразовая БД): **pass=48 fail=0 skip=6** — undo/replace/trash/procurement acceptance, финансовые scope и деньги двух договоров, SQL reader parity, cleanup; из skip: монетарные экспорты и supplier requests («owned by other agents»), два реальных ПК, физический relaunch, полная v28-схема.
5. **KsGoldenChecks**: **pass=36 fail=0** (КС-2 разделы/остатки, DNS-формулы с полукопейками round_rows, Р4 позиционные работы, fail-closed внешнего шаблона).
6. **Сверка пунктов меню с Python-эталоном** `4879a30`: proc_view.py:1616–1632 (закупки), ship_view.py:242–243 («Удалить ведомость…»), people_dialog.py:545–555 (люди), object_view.py:254–262 (карточка объекта), ks_view.py:505–534 (КС), common.view_button (группировка/сортировка), main_window.py (дерево и главное меню).

## Общий инженерный итог (P0-группа)

- `src/GmcSmeta.App/ContextMenuTarget.cs` — единый хелпер: мышь → точная ячейка/строка под курсором через `InputHitTest` без stale-fallback; пустая область/заголовок/скроллбар → null; клавиатура → только фокусированная строка/ячейка с проверкой владения и видимости колонки; клик вне выделения пере-выбирает строку (паритет ks_view.py:1579).
- Замена `SelectedItem` на hit-test подтверждена во всех указанных критериями точках: StagesDialog (CTX-001), MainWindow дерево (CTX-002), ActsEditorView (CTX-003), ProcurementPane + Materials (CTX-004), TemporaryView (CTX-005), PeopleWindow (CTX-035).

## Per-ID доказательства и остаток

| ID | Сверено в коде (90c915c4) | Исполнено | Остаток приёмки |
|---|---|---|---|
| CTX-001 | `StagesDialog.xaml.cs:470` ColumnUnderMouse — настоящий InputHitTest до DataGridCell/DataGridColumnHeader; keyboard → CurrentColumn только при клавиатуре; BuildStageRowsMenu — захваченные ids/rev + CanExecute на актуальность | 123-тесты; App.Checks | mouse/keyboard/empty/locked по этапам |
| CTX-002 | `MainWindow.xaml.cs:1182` InputHitTest → HeaderBorder(TreeViewItem); захват цели в NavigationTree_ContextMenuOpening:997; «Объект изменился…» guards | 123-тесты; App.Checks | mouse/F2/keyboard, archive/year/empty, two-client import/create/delete |
| CTX-003 | `ActsEditorView.xaml.cs:971` SelectCellRow\<KsRowVm\>; guards `_signed`/`_contractLocked`, menuContractId, SequenceEqual(menuRows) | 123-тесты | mouse/empty/locked, SQL Pilot |
| CTX-004 | `ProcurementPane.xaml.cs:1031` SelectCellRow\<ProcurementPreviewRow\>; `EstimateView.Materials.cs:1046` TargetCell+SelectCellRow\<MaterialsRow\> | 123-тесты | mixed/virtual/empty/history, SQL Pilot |
| CTX-005 | `EstimateView.TemporaryView.cs:35–56`: клавиатура без фокуса/цели → e.Handled; hit null при непустой таблице → меню не открывается (пустая область не сохраняет старый выбор); SelectionCurrent захват | 123-тесты | virtual/mixed/filtered/pending/large, SQL Pilot stale/ownership/archive/rest/locked |
| CTX-006 | `PriceLikeBatchPlan.CanStart`: `locked == false` (баг «пропуск заблокированной сметы» устранён) + conflict/unsettled/detached/rev; SavePriceLikeAsync — захваченный план/rev, единая очередь, CommandWriteCurrent, транзакция SqlServerPriceLike | PriceLike/domain тесты; E2E write-integrity | живой SQL Pilot bulk: queue/locked/stale/rollback |
| CTX-007 | `MainWindow.xaml.cs:1118–1134`: 8 экспортов с явными pdf/vatLine/internalPrices/positional («КП / смета — PDF» теперь pdf: true); 8 InlineData-тестов | 123-тесты | 8 фактических XLSX/PDF с паритетом денег не исполнены (E2E явно скипает монетарные экспорты) |
| CTX-010 | ItemMenu дерева: Новое КП/Переименовать F2/Свойства/Допуск/Приказы/Вернуть-Завершить/Изменить год/Удалить; captured-target guards | 123-тесты | mouse/F2/keyboard, two-client import/create/delete |
| CTX-011 | DocumentCard_ContextMenuOpening:751 — этапы, экспорты, закупки/выдача/КС, вложения, письма, PDF, ссылка; C# длиннее и группирует иначе (документированное отличие критерия) | 123-тесты | 8+1 экспортов, .gmcs, stale/rollback двухклиентские |
| CTX-012 | `MainWindow.xaml.cs:542+` — «Загрузить КП / смету из Excel…» (SqlWritesEnabled && !Archived), Завершить/Изменить год/Удалить — совпадает с object_view.py:254–262 | CardImportTargetSourceTests; App.Checks | active/archive, PDF selection/open, import/cancel, passport интерактив |
| CTX-013 | MainWindow.Navigation.cs + XAML главного/добавить меню; MainAndAddMenuParitySourceTests | App.Checks: «Settings menu and font scale OK» на живом SQL | Ctrl+P/F1/F5 физически, PTO on/off, server backup info |
| CTX-015 | `TemporaryView.cs:176–182` «Сделать комплектующим строки выше»/«Сделать обычной строкой» → IndentSelectedAsync; IndentHierarchyPlan | IndentHierarchy тесты | Ctrl+]/Ctrl+[ физически, SQL Pilot round-trip/финансовый паритет |
| CTX-016 | `TemporaryView.cs:184–198` «Цену X ₽ — всем таким же строкам (N)» — preview только при canWrite+CanStartPriceLike+ordinary+same anchors, PositivePrice, MaxChanges; клиент/закупочные варианты | PriceLike тесты | SQL Pilot stale/rollback, 2500+ живьём |
| CTX-017 | `TemporaryView.cs:203` «Копировать систему…» доступна любой строке с разрешимой владеющей системой (CopySourceSystem), «Переименовать систему» — только IsSystem | SystemCopySource/Transaction тесты | mouse/keyboard, SQL Pilot copy |
| CTX-018 | `EstimateView.Clipboard.cs` — общий буфер _ROWS_CLIP (паритет kp_clipboard), маркеры и снимки | EstimateClipboardPolicyTests | identical/external/internal/busy clipboard физически, SQL Pilot |
| CTX-019 | `TemporaryView.cs:129–139` «Добавить строку» (Insert), «Из справочника…» (Ctrl+K), «Добавить систему»/«Добавить подраздел в систему» | SystemCopy тесты | picker/cancel, SQL Pilot same/cross document copy |
| CTX-020 | `EstimateView.DocumentActions.cs` — «Сохранить ссылку на расчёт в папку…» присутствует; «Действия» построено как меню | 123-тесты | native menu keyboard/DPI, cache navigation, link/export интерактив |
| CTX-021 | `TemporaryView.cs:232–266` — Группировка и Сортировка раздельные меню (common.view_button), «Вернуть как в КП» (ResetView), «Развернуть всё» (ExpandAllRows), пояснение одноразовой сортировки (:350,417–420) | EstimateNestedVisibility тесты | view-only collapse/expand, same/type/flat, DPI физически |
| CTX-023 | `EstimateView.Header.cs:34–81` меню номера этапа: IsChecked по снимку, SaveKpPhaseAsync(snapshot, revision, phaseKey) — захват rev | EstimateHeaderMutationSourceTests | phase select/clear физически, SQL Pilot stale/concurrent |
| CTX-024 | `Materials.cs:1084` «Очистить {label}» с glyph Backspace для CLEARABLE-полей, подтверждение на N позиций (:1154) | MaterialsPaletteSourceTests | five fields, multi/group/locked/cancel, SQL Pilot |
| CTX-025 | `Materials.cs:1185` swatch 16×16 CornerRadius(0) — паритет Python 16×16 (было 14×14/3) | MaterialsPalette + StageAndPaletteMenu тесты | palette hover/DPI, SQL Pilot apply/clear/rollback |
| CTX-026 | `Materials.cs:1030–1109` группа: группировка/сортировка/цвет/reset/чекбоксы; view-only без записи | App.Checks: Materials 25 000 filter parity + nested disclosure OK | повторный выбор после правки, состояние кнопок, 2500+ физически |
| CTX-028 | `ProcurementPane.xaml.cs:1065–1076` — полный список proc_view.py:1616–1632 (Поставщик для выделенных…, Заявка поставщику…, Заказ / оплата… F4, Отдать в цех…, Не заказываем, По факту / монтажники) + движения | E2E procurement acceptance PASS; 123-тесты | WPF меню/клавиатура/DPI, two clients |
| CTX-029 | `ProcurementPane.Navigation.cs:204–207` MenuAction с Guard и F4 | E2E; 123-тесты | те же интерактивные проходки |
| CTX-030 | `ShipmentsPane.xaml.cs:477` «Удалить ведомость…» Trash/danger/canDelete (ship_view.py:242–243) | E2E shipment scope/money PASS | черновик/фиксация/отмена/реквизиты/массовое удаление интерактивно |
| CTX-031 | `ActsEditorView.xaml.cs:971` ПКМ + подпись/lock guards, shared clone | KsExtraAsyncAndStagePermissionSourceTests | copy in signed act, async save/cancel физически |
| CTX-032 | `ActsEditorView.xaml:103–152` — Свойства акта…, Проверить КС-2 перед подписанием…, ВОР, Сохранить все акты, Общая КС-3, Добавить позицию вне сметы, Удалить акт, Корректировка итога, СМР и транспорт по разделам | Golden 36/36 (КС-2/Р4/DNS) | все акты/ДС/Р4/НДС живые проходки, обе команды меню |
| CTX-033 | StagesDialog BuildStageRowsMenu — выделенные строки с захваченными ids/rev и проверкой актуальности выборки | StageAndPaletteMenuSnapshotSourceTests | selected rows across systems физически, SQL Pilot rollback |
| CTX-035 | `PeopleWindow.xaml.cs:417–444` — «Не работает у нас (скрыть из новых списков)», «Снова работает» (только при показе скрытых), «Удалить из базы…» danger; captured rev | PeopleEntrySelectionTests; App.Checks people/cars PASS | both modes, mixed/filtered selection, SQL Pilot history/rollback |

## Остаток семейства (единый для всех ID)

Физический интерактив: реальные ПКМ-проходки по матрице состояний (пусто/заблокировано/подписано/архив/смешанное и виртуализированное выделение, 2500+ строк), физические клавиши (F2/F4/Ctrl+P/Ctrl+K/Ctrl+]/Ctrl+[/Insert/Del), DPI-снимки меню и двухклиентские SQL Pilot сценарии по командам меню. Эти пункты — компетенция EXECUTION A-детей (CTX-049.02/.03, CTX-041.04, CTX-022.03, CTX-009.05 и профильные A-строки); приёмочный агент не создаёт новый тестовый инвентарь самовольно. Отдельно: 8 KP-экспортов CTX-007 и «server backup info» CTX-013 требуют живых прогонов.

## Ограничения прохода

- Файловые правки в проходе ограничены docs (бронь — read-only исходники); наблюдаемых дефектов кода нет, поэтому никакие правки не требовались.
- App.Checks выполнял read-only проверку demo-БД; E2E использовал собственную одноразовую базу и удалил её (owned-database-cleanup PASS).

## Интерактивная фаза (второй проход, 29.11, указание владельца «довести до живого интерактива»)

Отдельный инстанс сборки `90c915c4` (v1.12.0, demo-режим `GmcSmetaPilot_Test_Agreement_Demo_e390aff745b0`) управлялся UIA-харнессом (PowerShell + UIAutomation + SendInput, таргетинг строго по PID; открытые экземпляры владельца C# TEST/Python TEST не затронуты). Живые результаты:

1. **Меню дерева и документов (CTX-010/011)**: ПКМ по объекту → {Новое КП…, Импорт КП в эту группу…, Переименовать, Свойства карточки…, Список людей на допуск…, Приказы об ответственных…, Завершить карточку (в архив)…, Удалить карточку и все документы…}; ПКМ по документу → 15 пунктов (этапы/экспорт/сравнение/история/закупки/выдача/КС-2/файлы/.gmcs/свойства/удалить) с корректными disabled-состояниями (КП: закупки/выдача/КС-2 disabled). Клик по заголовку объекта даёт меню объекта, по документу — меню документа (hit-test CTX-002 подтверждён живьём).
2. **Строки сметы (CTX-004/005/015/016/017/019)**: ПКМ системной и обычной строки + Shift+F10 (клавиатурный путь) — «Добавить строку», «Из справочника…», «Добавить систему/подраздел», «Копировать/Копия строки», взаимоисключающие «Сделать комплектующим строки выше»/«Сделать обычной строкой» по ParentPositionId (паритет ks_editor), «Превратить в раздел», «Перенести в другую систему…», «Копировать систему…» для любой строки, «Переименовать систему» только IsSystem. Пустая область меню не открывает (проверено вместе с хит-тестом). На КП-2 (2500 позиций): «Цену 142,50 ₽ — всем таким же строкам (413)» и «Закупочную цену 85,50 ₽ — всем таким же строкам (413)» — enabled, точный Python-паритет CTX-016 живьём.
3. **«Действия» (CTX-020)**: полный дамп — группы Документ/Цены/Изменения проекта/Объект/Прочее, включая «Сохранить ссылку на расчёт в папку…» и «Заблокировать — смета подписана».
4. **Экспортные подменю (CTX-007)**: в дереве «Сохранить в Excel / PDF…» — все 8 форматов; тулбар-кнопка — 4 пункта с питонскими названиями («Excel — КП для заказчика», «PDF…», «Excel — закуп-розница (для нас)», «Excel — по позициям (СМР <по поз.>)» — последний disabled при СМР-суммой, скриншот).
5. **Фактические экспорты (CTX-007)**: SaveFileDialog автоматизирован (ловля `#32770` по EnumWindows, путь SendKeys) — **6/8 файлов созданы** приложением на КП-2: kp_excel_python.xlsx (102 750 Б), kp_excel_vat.xlsx (102 827), kp_pdf.pdf (284 662), kp_pdf_vat.pdf (284 781), int_excel.xlsx (161 326), int_pdf.pdf (414 582). «Позиционная смета» (Excel/PDF): диалог открывается, файл не создаётся — режимный no-op для сметы с СМР-суммой (согласуется с disabled тулбар-пунктом), не дефект.
6. **Денежный паритет экспорта (CTX-007)**: разбор kp_excel_python.xlsx (XML): «ИТОГО ЗА МАТЕРИАЛ» = живая формула SUM(F10:F2513); Транспорт = 2500 (SQL/App: 2 500,00 ✓); СМР = 15000 (SQL contracts.smr_amount=15000, smr_mode=sum ✓); «ИТОГО, с учетом НДС 22%» = сумма трёх; формулы строк сохранены (E×D). Полный поячеечный паритет с Python-эталоном остаётся на PERF-053.03-оракул.
7. **Закупки (CTX-028/029)**: ПКМ в «Закупки — контроль оборудования» — все 12 пунктов proc_view.py:1616–1632 (поставщик/заявка/заказ F4/пришло/выдано/цех/изготовлено/статусы/возвраты); меню «Ещё» — Докупили…/Изменить/Удалить докупленное…/Допсоглашение из докупленного…/Отдать в цех…/Заявка в цех (печать)…/Загрузить из Excel…/Сохранить в Excel/PDF…/Обновить + фильтры (скриншоты). Форма движения «Выдано на объект (через ведомость)…» открылась (Провести/Отмена/календарь).
8. **Люди (CTX-035)**: окно «Список на допуск» живьём — таблицы людей/автомобилей, «Не работает / Снова работает», «Удалить…», «От организации», «Приказы…», «Сформировать список (Excel)».
9. **Клавиатура (CTX-010/013)**: F2 на дереве → «Переименовать объект» (живой диалог); Shift+F10 → строковое меню; Ctrl+P/F5 отправлены (отдельного окна «Найти везде» не зафиксировано — быстрый поиск инлайн, кадр сохранён); Ctrl+]/[ отправлены на строке.
10. **Этапы (CTX-033)**: «Этапы (разбивка)…» открывает встроенный режим этапов («Этапов пока нет», «Не распределено строк 2500 · на 7 351 631,25 ₽», «Выйти из режима») — не диалог StagesDialog; диалог с сеткой в этом проходе не достигнут.
11. **КС-2 (CTX-031/032)**: у ДЕМО-001 актов нет («Актов по этому документу ещё нет») — тулбар редактора КС с меню появляется только при наличии акта; живые проходки по актам требуют создания акта (demo-запись) — не выполнено в этом проходе.
12. **Two-client**: второй собственный инстанс поднят и вошёл в demo-БД; сценарий stale-guard по команде меню прерван (сетка второго инстанса не поймана) — остаётся на E2E-покрытии (48/48, два клиента, конфликты).

### Честный остаток до DONE (по всем 29 ID)

- Матрицы состояний «пусто/заблокировано/подписано/архив» в demo-БД частично отсутствуют (архивные объекты, подписанные сметы, акты) — их можно создать demo-записью в следующем проходе и пройти ПКМ-матрицу.
- SQL-сценарии команд меню (массовые записи: цена-как-у-этой, indent round-trip с проверкой денег, применить/очистить палитру) — исполняемы в demo-режиме, не выполнялись, чтобы не менять демо-данные массово; write-integrity закрыта E2E/контракт-тестами.
- Двухклиентский stale-guard на уровне команды меню — не завершён (E2E покрывает уровень SQL/двух клиентов на мутациях).
- DPI-кадры меню (100/125/150%) и физическая приёмка — системный DPI не менялся.
- Полный поячеечный денежный паритет с Python-экспортом — оракул PERF-053.03.

## r2 — третий проход, доведение остатков (29.11, zcode-acc-ctx-r2-20261129, base fc6fc8f0)

Бронь: коммит `fc6fc8f0` (29 ID CTX → IN PROGRESS, prior=CODE READY), снята в финальном коммите. Базис на fc6fc8f0: `dotnet test GmcSmeta.slnx -c Release` — **4039/4039, exit 0**; E2E **48/48** (skip=6, своя БД, cleanup PASS); Golden **36/36** (повтор после закрытия инстанса приёмки). Живой интерактив — UIA на собственном инстансе v1.12.0 (`--demo GmcSmetaPilot_Test_Agreement_Demo_e390aff745b0`, таргетинг по PID; чужие инстансы не затронуты). Логи/скриншоты: локальные артефакты агента (не коммитятся).

### Исполнено живьём (новое)
1. **Блокировка (CTX-020/005/006/019)**: «Действия» → «Заблокировать — смета подписана» → MessageBox-подтверждение «Заблокировать смету?…» → «Да» → SQL `contracts.locked=True` + change_log («смета подписана — заблокирована»). Полный дамп меню «Действия» — 30 пунктов / 5 групп (Документ/Цены/Изменения проекта/Объект/Прочее), enabled-состояния соответствуют коду.
2. **Гварды locked (CTX-005/006/019)**: ПКМ по строке заблокированного КП-2 — price-like пункты **скрыты** (CanStartPriceLike locked==false ✓), «Добавить строку» и записи **disabled** ✓; скриншот.
3. **Массовая цена (CTX-006/016)** на КП-1: «Цену 142,50 ₽ — всем таким же строкам (16)» → SQL `c142: 2→18` (=2+16; деньги 292 217,50→252 850) → «Отменить» → SQL возврат `c142=2, money=292 217,50` ✓ — полный round-trip.
4. **Indent (CTX-015)**: «Сделать комплектующим строки выше» → SQL parent_id `0→1` (деньги неизменны) → «Сделать обычной строкой» → `1→0` ✓.
5. **Материалы (CTX-024/025/026)**: чипы — RadioButton (Смета/Материалы/Сводная/Итоги), переключение кликом; грид материалов; ПКМ — групповое меню (Наценка для выделенных…, Подставить закуп из справочника (где пусто), Поставщик для выделенных… (N), Заявка поставщику…, Цвет строки) enabled; скриншоты. «Очистить {поле}» на видимых строках КП-1 не появился (нет заполненных clearable-полей) — остаток CTX-024.
6. **Акты (CTX-031/032)**: ДЕМО-001 → вкладка «КС-2 / КС-3» → «Новый акт» → акт **«КС-2 № ДЕМО-КС-1 от 28.11.2026»** создан живьём (demo-запись, Материалы в акте 559,37); ПКМ по строке акта — «Закрыть выделенное»/«Убрать выделенное» enabled; меню «Ещё» тулбара — **все 6 команд enabled**: Проверить КС-2 перед подписанием…, ВОР по этому акту…, Сохранить все акты в один Excel…, Общая КС-3…, Добавить позицию вне сметы…, Удалить акт… (скриншот). Сами команды живьём не запускались — остаток.
7. **Two-client (CTX-002/010)**: второй собственный инстанс открыл КП-1 и добавил строку («Добавить строку» persist ✓). Полный stale-guard (правка A → команда записи B → сообщение) не завершён: правка A в проходе ушла мимо грида сметы (ошибка автоматизации, не приложения) — остаётся на E2E (48/48, два клиента) и следующий проход.

### ДЕФЕКТ (найден живьём, repro 6×, свежие инстансы)
**«Снять блокировку сметы» и «Удалить» (строка сметы) молча не сохраняются в SQL**: подтверждение отрабатывается, записи в БД нет (`locked=True` / строка на месте), meta.rev не меняется, change_log не пополняется, сообщение об ошибке не показывается. При этом «Заблокировать…», «Добавить строку», price-batch, indent — persist нормально. Следствие для demo: КП-2 остаётся `locked=True`, вставленная two-client строка (id=2822, пустая) в КП-1 не удаляется — вернуть через приложение невозможно до исправления, прямые SQL-записи в demo запрещены. По правилу очереди **CTX-020 → PARTIAL**; в EXECUTION_TODO добавлен конечный пакет **CTX-020.01**.

### Итог r2 и остаток до DONE
**28/29 CODE READY (evidence расширен), 1/29 PARTIAL (CTX-020), 0 DONE.** Остаток: дефект silent-write → исправление CTX-020.01 + живой повтор unlock/удаления с SQL; two-client stale-guard по команде; «Очистить {поле}» на подходящей строке материалов; DPI-кадры — `tools/local-qa/audit_snap.ps1` принимает `-Dpi 96/120/144`, но валидирует фактический DPI монитора (GetDpiForMonitor) — без смены системного DPI невозможно (BLOCKED «требует смены DPI»); поячеечный денежный паритет — оракул PERF-053.03 требует живого python_qt_campaign (Qt GUI эталона, не запускается агентом) — BLOCKED; StagesDialog (CTX-033) — диалог с сеткой не инстанцируется нигде (0 `new StagesDialog(`, StagesDialogLifecycleTests закрепляет отсутствие) — inline-режим и есть реализация, «живой диалог» недостижим by design.

## r3 — фикс silent-write CTX-020.01 (29.11, zcode-acc-ctx-r3-20261129, base b7c6c36f) — В РАБОТЕ, приёмка продолжится следующим проходом

Бронь: коммиты `5462ae8e` (EXECUTION CTX-020.01) + `6d4097be` (ACCEPTANCE CTX-002/010/020/024 → IN PROGRESS), остаётся активной. Базис на `b7c6c36f`: **4039/4039 Release** подтверждён.

### Диагностика дефекта (живые репро на demo, FG-режим, реальные клики)

1. **Удаление строки: confirm — кастомный диалог, не MessageBox.** Путь: TemporaryView.cs:215 «Удалить» → `EstimateView.Sections.cs:583` DeletePosition_Click → `DeletePositionsDialog` (окно класса HwndWrapper, НЕ #32770) → `ShowDialog()!=true` → тихий выход (Sections.cs:619). Харнесс r2 ловил только #32770 (`tour_delrow3.log`: `DEL-INVOKED` → `NO-BOX-IN-RETRY` → cnt=101) — диалог удаления харнесс вообще не видел, «Да» не нажималось. Отмена диалога = молчаливый cancel by design.
2. **Unlock: дефект воспроизведён живьём в FG и корень найден точно.** tour_r3_restore: меню invoke → диалог «Снять блокировку» → «Да» → **locked=True, meta.rev не изменился, change_log пуст**; повторено с реальным кликом мыши по «Да» — то же. **Причина (доказана E2E): `contracts.locked_by` — NOT NULL** (demo: AllowsNull=0; schema_reference.sql:142; PilotSchema.cs:49), а `SqlServerWorkspace.SetContractLocked` на unlock писал `locked_by=NULL` → **SqlException «Не удалось вставить значение NULL в столбец locked_by» → откат всей записи** (SQL/rev/log без изменений), catch в SaveHeaderMutationAsync до фикса показывал только transient-статус, который readback стирал. LOCK работал (locked_by=user, не NULL). Каноническое значение неподписанного документа — `''` (КП-1/ДЕМО-001 в demo: locked_by='').
3. **change_log окончательно**: единственная успешная lock-запись — id=5 (18:58:52, round 1); в сессии r2 (19:39–20:02) contract-записей нет вообще — «успешный» lock r2 (§r2 п.1) ссылался на чужую запись id=5. Все подтверждения через InvokePattern-«Да» закрывали диалог без persist.
4. **Мелкие факторы харнесса r2/r3 (устранять следующим проходом):** (а) PowerShell-парсер: `T @(0x041A,0x041F) + "-2"` съедает `+ "-2"` как аргумент функции — needle был «КП» (hexdump лога); (б) Confirm через InvokePattern на WPF MessageBox ненадёжен; (в) дерево: дети видны только после Expand; клик по TreeItem в максимизированном окне ненадёжен — **`SelectionItemPattern.Select()` открывает редактор мгновенно** (проверено на КП-2); кнопка «Действия» — искать строго (Name+ControlType.Button), InvokePattern поддерживается; (г) меню кнопки — дампить ВСЕ HwndWrapper-попапы без known-фильтра; готовый тур `gmc-acc-ctx-r3/uia/unlock_final.ps1` (UIA-паттерны + SQL-поллинг), не добежал до подтверждения из-за прерывания.

### Исправление (в этом проходе, код в main)

- **`SqlServerWorkspace.SetContractLocked` — корень дефекта**: unlock пишет `locked_by=''` (каноническое значение неподписанного документа из CreateEmptyContract), а не NULL — NULL ронял UPDATE по NOT NULL-констрейнту и откатывал запись целиком.
- **EstimateView.Header.cs**: беззвучный guard `LockToggle_Click` (`CanChangeHeader(...allowLocked:true)) return`) → `SetStatus("Блокировка: документ изменился или занят сохранением. Откройте меню заново.", true)`; отказ `SaveHeaderMutationAsync` (pre-write reject и исключение записи) теперь показывается **модально** («Запись не подтверждена… данные перечитаны…») — readback стирал transient-статус, отказ был фактически невидим.
- **EstimateView.Sections.cs**: беззвучные `return` в `DeletePosition_Click`/`DeleteSection_Click` (locked-смета, CommitEdit) → `SetStatus("Удаление: смета заблокирована. Сними блокировку («Действия»).")` / «Заверши редактирование ячейки…».
- **Регресс-тесты**: `tests/GmcSmeta.Core.Tests/EstimateMutationGuardFeedbackSourceTests.cs` (2 теста: пины беззвучных guard'ов + пин модального отказа записи + пин записи с зафиксированной ревизией); E2E `PilotCases.cs`: **persist unlock** (lock → unlock → locked=0 + meta.rev bumped + change_log «блокировка снята») — раньше unlock в E2E не покрывался вообще, и именно новый кейс поймал SqlException NULL-locked_by; delete round-trip уже был (single/batch/stale).
- **Прогон**: Core.Tests Release **4041/4041** (4039 базис + 2); E2E **pass=48 fail=0 skip=6** — до фикса `stage-linked-price-writers` падал именно на unlock (SqlException NULL locked_by), после фикса 48/48.
- **Прогон**: Core.Tests Release 4041/4041 (4039+2); E2E — см. строку проверки ниже.

### Остаток до DONE CTX-020 (следующий проход)

1. Живой unlock КП-2 + удаление строки 2822 через приложение (тур `unlock_final.ps1` по UIA-паттернам: SelectionItemPattern на TreeItem открывает редактор мгновенно; «Действия» — InvokePattern на Button(Name+ControlType); confirm — реальный клик) → SQL-верификация (locked=False, cnt=100, money пересчитан) → восстановление demo; только после этого CTX-020.01 → DONE и решение по статусу CTX-020 (unlock-путь теперь закрыт тестами и корнем, delete — проверить живым кликом).
2. Two-client stale-guard живьём (A правит «Кол-во» строки 2 КП-1 rect.x≈558; B ПКМ → «Смета изменилась…»).
3. «Очистить {поле}» (CTX-024) живьём: заполнить clearable-поле строки материалов → ПКМ → Очистить → SQL → undo.
4. Снятие брони, статусы per ID, пересчёт сводок.

