# S-01 — матрица обратимости и локальной истории R51.03

15.12.2026 · исходный срез [1431d732](https://github.com/xBonkx/CsharpGMC/commit/1431d732e550b5622009e173fe3a98ac1b866c5e). Это конечная классификация существующих маршрутов и требований к ещё не подключённым маршрутам, **не** утверждение, что все операции уже перенесены. Основа: [R50.01/.02](https://github.com/xBonkx/CsharpGMC/blob/5badfd7698800e3e84d62b94a0dd390656aa4622/docs/S1_ESTIMATE_KS_STAGE_COVERAGE_20261215.md), [R50.03/.04](S1_PROCUREMENT_STRUCTURE_COVERAGE_20261213.md), [R50.05](https://github.com/xBonkx/CsharpGMC/blob/5badfd7698800e3e84d62b94a0dd390656aa4622/docs/S1_IMPORT_SERVICE_COVERAGE_20261215.md). R50.06/.07, R51.02/.04/.05 и реализация R57 остаются самостоятельными.

## Общий контракт

- **I** — существует локальный exact inverse в соответствующем owner. Обратная команда берёт собственную подтверждённую квитанцию (session, operation, fingerprint, protocol epoch, точные native after/before, неизменённые зависимости), новый operation ID и обычные locks/CAS. Не снимок до чужой записи. `SqlWriteUndoStep.FromConfirmed` / `CreateInverse`; неизменённый результат не создаёт ступень, исключение — неизменённый guard внутри изменившейся атомарной группы. Redo — обратная команда собственной подтверждённой Undo, не replay исходной.
- **C** — условно обратимо: нужен exact adapter inverse, дополнительные native postimages, идентичность/состав или собственный созданный ID. Если не подтверждены, барьер; нельзя подставить новый SQL baseline для изготовления inverse.
- **B** — явный барьер текущей локальной истории при подтверждённом изменении затронутого owner. Причина указывается отдельно. Барьер переходного этапа не означает, что пользователь отказался от обратимости навсегда; если прежняя функция обратима, остаток остаётся у R57.
- **S** — отдельный owner без универсального Ctrl+Z; восстановление только отдельной разрешённой операцией либо journal-only reconciliation исходной команды. Это не inverse и не обещание отмены; не сбрасывать чужие/незатронутые history stacks.
- **L** — штатная операция пока legacy либо не допускается в owned; будущая обратимость назначена, не объявлена реализованной.

На всех маршрутах требуются одинаковая область/owner и актуальный полный cursor; конфликт точного after или read dependency запрещает inverse целиком, не перезаписывает peers. Потеря history/смена epoch, superseded readback и неполное подтверждение не создают новую ступень. Неизвестный COMMIT сохраняет pending intent и блокирует повторную запись, но не создаёт ступень; сначала исходная сверка журнала. Полная реализация этих требований — R56/R57.07/R58, не результат одной матрицы.

## Все зарегистрированные schema32 adapters

Перечень взят из закрытого `Fixture32` в `SqlWriteProtocolAdmission.cs`, включая note CommandKind. Типы перечислены один раз. Фактический допуск всё ещё только owned fixture.

| Adapter | Owner, обратимость | Основание/остаток |
|---|---|---|
| SqlSchema32NoteCommand | EstimateView I | Точный note/color/групповой native inverse, NULL не нормализовать. R21/R22/R57.01 |
| SqlPurchasePriceKeyCommand | EstimateView I | Числа, формулы, price-like, group; исходный graph/dependencies, отказ при изменении точного baseline. R21–28/R57.01 |
| SqlProcurementFieldCommand | EstimateView / ProcurementPane I | Существующие допустимые поля, supplier ID/links и групповой inverse; не повторять создание новой записи. R25/R30/R32/R57.01/.04 |
| SqlServerProcurement.OwnedExtraDelete | ProcurementPane B | Удаление физических ID и зависимостей/порядка; точная квитанция не является воспроизводимым inverse. R31/R57.04/.06 |
| SqlServerProcurement.OwnedExtraCreate | ProcurementPane B | Новые ID вне КП; штатная обратная операция не подключена, не удалять запись по старому snapshot. R31/R57.04/.06 |
| SqlServerProcurement.OwnedExtraEdit | ProcurementPane I | Правка существующей доппозиции закупки: explicit CreateInverse, own receipt и native dependencies; CompleteScopedBuyReadback сохраняет шаг только при точном continuation/readback. R31/R57.04 |
| SqlServerProcurement.OwnedSheetInvoiceWrite | ProcurementPane I | Только допущенные существующие invoice поля с точным original и native after. R46/R57.04 |
| SqlTotalsArticleCommand | EstimateView I | Финансовая статья и companion values, соответствующий режим СМР и подпись; точный inverse. R09/R57.01 |
| SqlSmrModeCommand | EstimateView I | Лишь допущенные metadata/financial transitions с exact inverse; неподдержанные режимы R10. |
| SqlSystemSmrTransferCommand | EstimateView I | Связанные суммы, exact dependencies; применять тот же финансовый расчёт. R10/R11/R57.01 |
| SqlSectionRenameCommand | EstimateView I | Native имя и owner/parent, точный inverse. R39/R57.05 |
| SqlMixedCellWriteCommand | ProcurementPane I | Общая атомарная группа, собственные sub-receipts, unchanged guards; не дробить Undo. Другие hosts не считать подключёнными по одному типу. R32/R57.04 |
| SqlSectionOrderCommand | EstimateView I | Полный порядок/допущенный reparent; exact siblings/parents. R39/R40/R57.05 |
| SqlPositionOrderCommand | EstimateView I | Exact order/identity, состав и связанные строки. R37/R57.05 |
| SqlPositionTransferCommand | EstimateView I | Допущенный перенос внутри КП, полный состав и native owner. R38/R57.05 |
| SqlPositionIndentCommand | EstimateView I | Точный parent/order и тот же structural planner. R37/R57.05 |
| SqlRootPositionInsertCommand | EstimateView C | Undo только своей подтверждённой созданной строки/комплектующей с проверенным native ID и отсутствием новых связей; Redo создаёт новый ID, не resurrect старый. R36/R57.05 |
| SqlExcelAppendCommand | EstimateView B | Структурный импорт с множеством новых ID и зависимостей. Нет подключённого exact inverse; R44/R57.05/.06. |
| SqlActChargeCommand | ActsEditorView I | Исторические финансовые величины, scope акта/связей. R06/R07/R57.02 |
| SqlActQuantityCommand | ActsEditorView I | Допущенные quantity/formula/full-rest graphs; inverse из собственного receipt, старые цены и peer dependencies. R03–07/R57.02 |
| SqlActExtraCommand | ActsEditorView C/B | Неструктурные edit/move/quantity и обычный shared copy-on-write clone только при `CreateInverse` с собственным native postimage. Undo clone возвращает исходную привязку и цену act_line, удаляет только подтверждённую свободную копию; Redo получает новый ID. Add/delete или потеря подтверждённого postimage — барьер. Quantity=0, удалившее строку, не превращать в обычное изменение ячейки. R03–05/R57.02 |
| SqlActSignatureCommand | ActsEditorView B | Подпись/снятие подписи — явный lifecycle с новым доказательством и подтверждением. Не Ctrl+Z. R08 |
| SqlActLifecycleCommand | ActsEditorView B | Create/delete акта меняет ID и ledger; отдельное подтверждение/перечитывание списка. R08 |
| SqlKsGroupCommand | AllContractActsWindow S | Merge/dissolve/reassign/order/deductions/initial costs через самостоятельный group owner; не прикладывать чужой полный snapshot. Точные обратимые действия требуют отдельного подключения R08/R57.02/.06. |
| SqlActPropertiesCommand | ActsEditorView C/B | Реквизиты ДС без структуры обратимы; даты/состав/перенос группы structural barrier. R08/R57.02 |
| SqlActAdjustmentCommand | ActsEditorView B | Корректировка итога/разделов меняет зависимые суммы; exact inverse UI отсутствует, переходный барьер R06/R57.02. |
| SqlContractDiscountCommand | EstimateView B | Общая скидка и связанные КС, существующий adapter без inverse; не подменять полным снимком. R11/R57.01 |
| SqlStageRenameCommand | EstimateView I | Native name + stage owner, собственный inverse. R17/R57.03 |
| SqlStageTargetCommand | EstimateView C/B | `CreateInverse` только с confirmedReadback, безопасная финансовая форма; signed target — lifecycle, нельзя отменить как обычную ячейку. R18/R57.03 |
| SqlStageCreationCommand | EstimateView B | Создание этапа/остатка, новый ID и структура. Удаление отдельным штатным действием. R17/R57.03 |
| SqlStageAllocationCommand | EstimateView C | `CreateInverse` сверяет exact receipt changes, native before/after граф, восстановление только допустимых копий, own prune plan и неизменённые зависимости. Несовпавший граф/нет postimage — B. R15/R16/R57.03 |
| SqlStageDeleteCommand | EstimateView B | Удаление этапа меняет структуру и остатки; восстановление через корзину, не Ctrl+Z. R20/R48 |
| SqlStageRestoreCommand | EstimateView / shell S/B | Восстановление snapshot из корзины; barrier только affected live contract, отдельная навигация, pending/close guard. R48/R57.05 |
| SqlTrashForgetCommand | EstimateView / shell S | Необратимое удаление отдельной архивной копии; live estimate history сохраняется, нет inverse. R48 |
| SqlStandaloneTrashRestoreCommand | EstimateView / shell S/B | Новые/восстановленные IDs и exact owner; барьер только затронутого живого договора. R48/R57.05 |
| SqlAttachmentRegisterCommand | AttachmentWindow S | Файл + SQL, точная регистрация/recovery; отдельное удаление metadata, не общий Undo файлов. R47 |
| SqlAttachmentMetadataCommand | AttachmentWindow S | Role/signed/delete metadata, primary и связи; нет общего inverse, не удалять физический файл при Undo. R47/R57.05 |
| SqlAgreementPdfRegisterCommand | AgreementCardView S | Файловая публикация и юридическая история/primary; отдельный recovery. R47/R57.05 |
| SqlTagUpdateCommand | Tags window S | Create/edit/delete с точной связностью; отдельные действия и recovery, общего inverse нет. R43/R57.05 |
| SqlServerWorkspace.SqlObjectHeaderCommand | MainWindow I | Rename/properties: отдельная локальная история объекта, собственный exact inverse и общий FIFO; только proof cursor, не прежний снимок карточки. R41/R57.05/.06 |
| SqlOwnedEmptyAgreementCreate | AgreementCardView S | Первый юридический договор с новым ID, подтверждение ID и карточки; нет общей отмены. R42/R57.05 |

## Остальные штатные семейства — назначение обратимости, а не новые допуски

| Семейство по R50 | Требование к оставшемуся маршруту |
|---|---|
| КП: текст/формулы/цвет/очистка, группы, связанные цены, Материалы/Сводная/Итоги | L→I при точном native after, включая NULL, поля цен, исторические формулы, связанные строки; группа атомарна. R21–28/R57.01. |
| Закупки: создание/изменение связи, массовые реквизиты/импорт; движение и выдача | L→I для обратимых полей и точных независимых движений; создание/удаление с identity и links — C/B до доказанного inverse. Fix/Unfix только штатные подтверждённые операции с точным реестром, не rollback чужих выдач. R31–34/R46/R57.04. |
| КС: полный граф доппозиций, особые формы, КС на этапах, реквизиты | L→I/C для quantities/formulas/charge/обычных реквизитов; B для подписи/смены состава/удаления без exact inverse. R03–08/R57.02. |
| Этапы: оставшиеся распределения/СМР/связанные расчёты | L→C: весь граф исходного распределения и финансовая dependency closure, не прошлый полный документ. Lifecycle B/S. R15–20/R57.03. |
| Структура КП: paste/replace/catalog, delete/insert/copy, drag/indent, m², преобразование в разделы | L→C при сохранении точного графа и собственных ID; физическое удаление или смена типа/связей без доказанного inverse — B, отдельный restore только из допустимого snapshot. R36–40/R57.05. |
| Карточки/договоры/соглашения/справочники | L→I/C для редактируемых scalar fields и связей при exact CAS, S/B для подписи, архива, создания/переноса/удаления документов и юридических ID; не разрешать старый глобальный Undo в owned. R41–43/R57.05. |
| Новый Excel и повторная спецификация, редактируемый round-trip, другие импорты | L→C для существующего reversible apply только с точным native before/after и неизменённым supplier/price/owner; structural create/delete/import без exact inverse B. R44–46/R57.05. |
| Письма/допуски/приказы, backup/restore, workspace metadata | L→I для доказанно обратимых scalar settings, S/B для выдачи файла/регистрации, отправки/истории, backup restore и side effects. Не изобретать rollback внешнего файла/выданного документа. R49/R57.05. |
| Отложенные ПТО/паспорта/металл | X-DEFERRED, не открывать ради матрицы Undo. Внешние вызовы R50.06/.07. |

## Проверенные owners и оставшиеся барьеры

- `EstimateView.ScopedDiscount.cs:ScopedUndoRedoAsync/RecordScopedFinancialHistory`, `EstimateView.ScopedRootInsert.cs:TryRunScopedRootHistoryAsync`, `EstimateView.ScopedStages.cs:CanReverseScopedStage`: явный reversible list, stage conditional inverse; unknown adapter — barrier; unrelated trash forget/restore не уничтожает историю. `RecordScopedFinancialHistory` сохраняет подтверждённую запись перед fallible readback; итоговая проверка continuation и peer supersession отдельно.
- `ActsEditorView.ScopedWrites.cs:ApplyScopedHistoryAsync/RunScopedActWriteAsync`: подтверждённая own receipt, act/cursor match; подпись, lifecycle, structural properties/extras и adjustment очищают обе стопки. Неструктурная extra без воспроизводимого inverse также очищает историю, не объявляет подтверждённый save отказом. Активный draft #93 меняет этот граф; не дублировать и не считать принятым.
- `ProcurementPane.ScopedCells.cs:CanScopedBuyHistory/RunScopedBuyHistory/CompleteScopedBuyReadback`: три явных reversible types, complete continuation + matches, точная own receipt; extra create/delete barrier. Дополнительная правка: общий `HasScopedBuyInverse` используется в availability и settlement, будущий неизвестный adapter не получает ложный Undo, а eligibility подтверждает own receipt. Нет нового SQL/снимка.
- `MainWindow.Trash.cs`, `AllContractActsWindow.ScopedWrites.cs`, `AttachmentWindow.cs`, `AgreementCardView.Legal.cs`/`OwnedLegalCreate.cs`, `WorkspaceReferenceWindows.cs`, `MainWindow.OwnedObjectHeader.cs`: самостоятельные recovery owners без общего Ctrl+Z. Факт существования отдельной операции не доказывает полноценный inverse. Cross-owner barriers, все legacy guards и runtime acceptance остаются R57.06/R63/R70/R74.

Итог: R51.03 — матрица существующих 40 зарегистрированных adapter types и оставшихся штатных семейств заполнена; причины условной/необратимой формы и владельцы остатка указаны. Не закрывать R57.06 как реализованный барьер для всех будущих writers; полный аудит внешних входов R50.06/.07 и последующие adapters должны актуализировать матрицу. Context7 /dotnet/wpf v10.0.105: routed events имеют собственный lifecycle; обработчики/программные команды и их eligibility проверяются в source, не только разметка. Без SDK/SQL/WPF/runtime измерений; рабочая БД/версия/релиз без изменений.


### Дополнение R57.06 — барьер повторной операции

15.12.2026 — R57.06 PARTIAL: в EstimateView одна проверка exact own receipt и обратимости используется до изменения истории во всех направлениях (первый ввод, Undo, Redo); stage allocation/target с отсутствующим собственным postimage после journal-only reconciliation очищают обе стопки, а не создают неподтверждённый повтор. При несовпадении авторитетного readback live owner история очищается, повтор DML запрещён; отдельный trash не сбрасывает независимую историю, совпадающий readback после чужой независимой правки сохраняет её. Пустой исходный стек безопасно сбрасывается, не превращая подтверждённый COMMIT в ошибку. Переиспользованы CanReverseScopedStage, SqlWriteReceipt.RequireConfirmed и прежний FIFO; новые SQL round trips отсутствуют. Сверена существующая матрица R51.03 (40 типов), не дублирована. Context7 SQL Server ROLLBACK TRANSACTION: после outer COMMIT возможна только новая обратная транзакция, не rollback прежней. Расширена существующая source regression; 21 статическая сверка исходного пакета, SDK/xUnit/SQL/WPF не выполнялись. Cross-owner barriers, будущие writers и R57.01–.05/.07 остаются открыты; R57.06 не закрывать.

15.12.2026 — R57.06 PARTIAL: закупки: точный source step закреплён в меню и pending inverse; полный observed cursor, unsettled details, owner и receipt проверяются перед Undo/Redo, обе стопки сбрасываются только при недоказанном inverse/readback или структурном барьере. [Код](https://github.com/xBonkx/CsharpGMC/commit/addec9dc2d1a6e54b5152a2882d4bb0bfc6d3fa8), [cursor](https://github.com/xBonkx/CsharpGMC/commit/027aa5bfce8d6af35fa6c9028dcccc6b700aea29), [menu](https://github.com/xBonkx/CsharpGMC/commit/fcf600b02cf422f9ed70d4223fa988ea49ac22d1), [existing regression](https://github.com/xBonkx/CsharpGMC/commit/8735d6e9bf7502c5878477b587315ee1b5d015d1). Общий ClearScopedBuyHistory для load/patch/barrier; 39/39 статических сверок, без SQL round trips/очередей/новых снимков. Context7 SQL Server: confirmed COMMIT не rollback, inverse — отдельная CAS-транзакция. Отдельные group/trash/file/legal/tag/object owners сверены по исходникам, affected trash caches изолированы. PR #93/#89/#114 затрагивают КС/КП, cross-owner barrier сверить после их принятия; их файлы не изменены. R57.06 открыт; собственный claim снят. SDK/xUnit/live SQL/WPF не выполнялись. Рабочая БД/версия/релиз без изменений. [Декомпозиция](S1_REMAINING_STEPS_20261214.md).

### R57.07 — точный baseline обратной операции (15.12.2026)

Сверка существующих обратимых адаптеров main, без изменения допуска и без переноса ещё отсутствующих маршрутов. Общее доказательство: [SqlWriteUndoStep](../src/GmcSmeta.Core/Db/SqlWriteUndoStep.cs) получает только собственный confirmed receipt (operation/session/fingerprint, точные native before/after), сохраняет read-only dependencies, epoch и группу, меняет before/after местами и создаёт новый operation ID. [SqlWriteExecutor](../src/GmcSmeta.Core/Db/SqlWriteExecutor.cs) проверяет журнал и захватывает scopes до Validate/Apply; любая несовместимость ведёт к rollback, receipt записывается только в той же успешной транзакции. Повтор терминально fenced операции не выполняет DML. Не проверять общую ревизию и не строить inverse из нового read.

| Существующий маршрут | Проверка после чужой правки, до принятия обратного DML |
|---|---|
| КП note/color/name/unit | SqlSchema32NoteCommand → SqlNoteWriteBatchAdapter.Validate: owner/dependencies/group + native text; SqlNoteWriteSql exact text CAS и affected count |
| КП/Материалы/Сводная numeric/formula/markup | SqlPurchasePriceKeyCommand.AdvanceBasis только из ACK; Apply сверяет identity, markup source, selected logical formula и native price; общий physical CAS сохраняет соседние JSON keys |
| Закупки и supplier | SqlProcurementFieldCommand.AdvanceConfirmed, Validate: exact ownership, companion, supplier/group/request proof, native field; guarded SQL и native after |
| Счета Excel | OwnedSheetInvoiceWrite.ConfirmInner только из own outer ACK; inverse writer.Validate сравнивает каждую invoice, Apply проверяет текущие независимые поля без возврата старого sheet snapshot |
| Mixed | SqlMixedCellWriteCommand.ConfirmPart из outer receipt; все parts в одной tx, конфликт non-isolated, rollback всей группы |
| Финансовые статьи | SqlTotalsArticleCommand.Advance, SameIdentity, exact selected/companion values; transport supplier input-only proof сознательно не переносится в inverse — восстанавливаются подтверждённые суммы, а не пересчитывается закуп |
| Режим СМР и суммы систем | SqlSmrModeCommand.WithConfirmedMode + SameEvidence; SqlSystemSmrTransferCommand.SameSource + CAS mode/amount, direct проверяет identity/parent/name/mode, aggregate — точный рассчитанный набор |
| Имя раздела/этапа | SqlSectionRenameCommand.WithName / SqlStageRenameCommand original with own desired name; owner/parent/links + exact native name |
| Порядок разделов и позиций | SqlSectionOrderCommand / SqlPositionOrderCommand Advance только receipt; SameScope и полный native order CAS |
| Перенос/вложенность | SqlPositionTransferCommand.Advance и SameScope, SqlPositionIndentCommand.AdvanceHierarchy → SqlScopedPositionIndentWrite.Apply: полный состав, parent/order, nullable CAS |
| Созданная позиция | SqlRootPositionInsertCommand.CreateUndo/Redo: own created ID + marker, blank native fields, no later peer audit, no dependencies; RequireInsertedTree перед удалением, точный current membership и order; Redo новый ID |
| КС начисления/количество/формула | SqlActChargeCommand.Advance и ApplySelected exact legal identity/value; SqlActQuantityCommand inverse receipt, OtherLines/FixedExtras/positional SMR/quantity/formula/historical price/full-rest checks |
| КС доппозиция/реквизиты | SqlActExtraCommand только собственный confirmedReadback и равенство inverse changes, Digest текущего графа; SqlActPropertiesCommand native preimage, exact reverse fingerprint; структурные формы без inverse — барьер |
| Деньги/распределение этапов | SqlStageTargetCommand / SqlStageAllocationCommand: собственный transaction-local postimage, current Digest/GroupEvidence/row Evidence, no fresh baseline; нет postimage — нет допустимой inverse |
| Карточка объекта (внутренний adapter, не общий Ctrl+Z) | SqlObjectHeaderCommand inverse из receipt, swapped tag evidence, Read with UPDLOCK/HOLDLOCK, exact native selected fields и tags |

Новые продуктовые механизмы не добавлялись: общий CAS уже реализован; повторный writer или универсальный rebuild baseline был бы нарушением. Расширены прежние тесты: [native group inverse/redo](https://github.com/xBonkx/CsharpGMC/commit/39298bea4c71ea378fcbe7b9be16f8d8aa41ed08), [SMR stale source inverse + fence](https://github.com/xBonkx/CsharpGMC/commit/f409cf09cb24cf0be05220e8374533b375a6b437), [invoice group stale target + unchanged business/audit + fence](https://github.com/xBonkx/CsharpGMC/commit/51f7562ea86dcbf0aa131111cb77c7c6e38bc837). Context7 /microsoftdocs/sql-docs: original-value optimistic concurrency, unique key, NULL-safe predicate; SQL 2016 отдельно не индексирована. 18/18 адресных статических сверок опубликованных источников. SDK отсутствует; xUnit/Pilot/SQL/WPF и реальные гонки не запускались. Не переносить это доказательство на неподключённые операции R57.01–.06 или незамерженные PR #93/#114; повторно сверить после их подключения в R64.A13, физическая приёмка R70.03/R74. Рабочая БД/версия/релиз без изменений.


### R57.06 — актуализация cross-owner evidence (15.12.2026)

[PR #181 / main 7848f029](https://github.com/xBonkx/CsharpGMC/commit/7848f029450835ea979c3c8d491a2ce8b8195b7b): при подтверждённой записи свойств объекта вне исходной карточки штатная навигация обновляется первой; та же существующая SQL Snapshot проверка квитанции закрепляет фактический proof cursor, а не произвольный более новый курсор навигации. Если proof опережает отображённый курсор, собственный Undo/Redo недоступен до совместимого обновления; при несовпадении native after либо потере продолжения история только этого объекта сбрасывается, COMMIT не повторяется. Для текущей карточки остаётся единый Snapshot с её проекцией. Новых очередей, SQL-команд и дополнительных round trips нет. RED 6/12, GREEN 12/12 адресных статических признаков, 2/2 main blobs совпали; расширена существующая xUnit source regression, не запускалась. Context7: месячный лимит; [Microsoft Learn SNAPSHOT](https://learn.microsoft.com/en-us/sql/t-sql/statements/set-transaction-isolation-level-transact-sql#snapshot) подтверждает согласованность внутри одной транзакции, но не между двумя. Версия 2012 отдельно не проверена.

Сверен текущий реестр 41 adapter types, добавлен отсутствующий OwnedExtraEdit и обновлена классификация object header. PR #93, #89, #114 влиты; текущие EstimateView и ActsEditorView сохраняют явный список inverse/условный postimage и очищают собственную историю при барьере; ProcurementPane допускает четыре явных inverse types, всё остальное — барьер. КС-3, теги, вложения, юридический PDF/создание — отдельные confirmed/recovery owners; корзина уведомляет только affected live contract caches (standalone restore выдаёт новый ID объекта/КП, не восстанавливает прежний объектный ID). Это статическая сверка существующих owned routes, не полная приёмка всех cross-owner сценариев: оставшиеся штатные structural/service writers и проверка R70/R74 ещё открыты. R57.06 остаётся PARTIAL. SDK/сборка/xUnit/live SQL/WPF не выполнялись; рабочая БД/версия/релиз без изменений.
