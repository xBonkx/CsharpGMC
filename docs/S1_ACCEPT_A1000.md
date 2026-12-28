# S-01 / CODE READY - A1000+

[S1_ACCEPTANCE](S1_ACCEPTANCE.md) | [S1_START](S1_START.md)

<a id="s01-accept-a1000"></a>

- [ ] **№A1000 Настоящий первый экран КП вместо отдельного предпросмотра (№13) - CODE READY, live acceptance NOT RUN.** Cold ordinary standalone КП: проверенные настоящие строки по фактической высоте +4, затем по 64 в том же EstimateGrid/BatchRows через общий BindOpeningRows. Убирается второй DataGrid и клоны колонок, row index переиспользует неизменяемые объекты префикса, владелец/cursor/visit/folds/HistoryLost контролируются. Selection/scroll сохраняются; запись и shortcuts закрыты до штатного подтверждения. Проверка 2601 строк; SQL/WPF тайминг отдельно.


<a id="s01-accept-a1002"></a>

- [ ] **№A1002 Независимая пометка после скидки с фиксированной СМР (№11/17.3) - CODE READY, live acceptance NOT RUN.** КП → тёплые Материалы: одна пометка другой неизменённой ordinary корневой позиции допускается пока выполняется forward fixed-sum graph. AcceptedMoneyImage проверяет native original/intent/владельца, общий FIFO резервирует отдельную запись сразу, штатный collector и две квитанции/свой Undo в порядке. При отказе/unknown нет повторного COMMIT, фактический ввод сохранён для восстановления. Денежные, холодные/другие режимы не расширены.

<a id="s01-accept-a1003"></a>

- [ ] **№A1003 Ctrl+V доказанной формульной семьи в существующий раздел КП (№15) - CODE READY, live acceptance NOT RUN.** Одна полная семья из собственного буфера с прямой комплектующей, локальной qty и/или закупочной формулой, в свой или другой обычный КП после обычной строки. Свой источник подтверждён точным native family/ordered children/map; существующий protected family batch, receipt и собственные Undo/Redo с денежной основой; предварительные строки и сумма до каталога. Неполные, несколько формульных семейств, ссылки, child sale/work и неподтверждённое запрещены.

<a id="s01-accept-a1004"></a>

- [ ] **№A1004 Повторный импорт новых разделов рядом с неизменёнными ручными строками (№03) - CODE READY, live acceptance NOT RUN.** Целые новые корни одного Excel-блока вместе с однозначным совпадением существующих ручных строк. Точный native FLOAT/NULL, physical ID/section/ordinal, полный Original.Digest до и после записи; старые ID не входят в DML-карту, preview отделяет добавления и «останется без записи». Один append/receipt/import audit, typed Undo/Redo. Неоднозначные или изменённые строки, компоненты и новые ключи каталога не открыты.

<a id="s01-accept-a1005"></a>

- [ ] **№A1005 Организация подписанта заказчика в карточке договора (№07) - CODE READY, live acceptance NOT RUN.** CustOrgBox → существующий SqlKsCustomerSignerCommand.Organization, только при обоих действующих optional #873 address-owner и signer admissions, совпадении owner и rowversion standalone неподписанного MAIN. Полные legal ranges и повторная сверка, очередь/terminal rowversion/own Undo; чужой/unknown не создаёт Undo. Подрядчик company_id, связанные документы и обычная схема без допусков остаются read-only.

Windows Release: первичная общая сборка выявила ошибку bool в AgreementCardView.Legal.cs, исправлена; итоговая сборка 137 предупреждений / 0 ошибок. Адресные xUnit 181/185 PASS, 0 пропусков. Четыре прежних source-сбоя (MaterialsNoteClearSourceTests: NoteAndSalePriceClearRequireSameVisitCursorAndDisplayedRowsAfterConfirmation, InlineNoteEditRequiresSameVisitAndSnapshotBeforeEvenTreatingTheEditAsNoOp, LinkedLegalNotesUseOwnedScalarProofWithoutAdmittingOtherFieldsOrStages; ScopedMaterialsFeedSourceTests.SupplierRequestUsesTheEstimateOwnerAndChecksExactAckAndUndo) воспроизведены на исходных src fc4e7d5 тем же бинарником. --materials-prewarm-check PASS (включает KpCheckedOpeningChecks на 2601 строке). Живая двухклиентская SQL/WPF, тестовый E2E agreement, замер №785, полный прогон и релиз отдельно.

<a id="s01-accept-a1006"></a>

- [ ] **№A1006 Настоящий первый экран КС-2 через общий OpeningGridRows (№13) - CODE READY, live acceptance NOT RUN.** После полного штатного SQL, юридической принадлежности, NativeOwner, деталей/подписи, непрерывного курсора и проверки выбора обычный unsigned standalone КС-2 показывает реальные видимые строки +4, затем по 64 в том же ActGrid/BatchRows. Одна общая реализация OpeningGridRows для КП/Материалов/Сводной/КС, строка готовится один раз. Фокус/selection сохранены; запись, меню и сортировка закрыты до штатной передачи прав. Signed/linked, история с разрывом, фильтр, сохранённый viewport и неоднозначные случаи остаются на полном пути; SQL/права не сокращались.


<a id="s01-accept-a1008"></a>

- [ ] **№A1008 Независимая пометка той же строки после скидки с фиксированной СМР (№11/17.3) - CODE READY, live acceptance NOT RUN.** Forward fixed-sum → тёплые Материалы → собственная пометка на той же переоценённой обычной строке без ожидания первой квитанции. Проверяются точный WPF LinkMoney публикации, native qty/price, только price в postimage, note identity и disjoint domain scopes. Общий FIFO, отдельные CAS, квитанции, terminal readback и own Undo. При отказе/unknown нет повторного COMMIT. Сводная не имеет поля пометки; money→money, linked/group/signed и отсутствие native proof остаются закрыты.

<a id="s01-accept-a1009"></a>

- [ ] **№A1009 Ctrl+D одной полной семьи с локальными формулами (№15) - CODE READY, live acceptance NOT RUN.** Одна ordinary complete family с локальной qty и/или закупочной формулой прямой комплектующей дублируется после последней комплектующей без изменения Windows-буфера. Тот же Ctrl+C proof, Ctrl+V batch, предварительные суммы, защищённые IDs, Undo/Redo; FamilyPositionMatchesSql побайтно сверяет native FLOAT/maps, каталог, членство, обычные свойства и отсутствие внешних зависимостей до INSERT и после триггеров той же транзакции. Не включены несколько, скрытые неполные, чужие/сложные/устаревшие семейства.

<a id="s01-accept-a1010"></a>

- [ ] **№A1010 Прямые комплектующие в новых разделах повторного импорта (№03) - CODE READY, live acceptance NOT RUN.** Полный новый ordinary раздел с несколькими прямыми семьями, включая смешанный блок с прежними неизменёнными ручными строками. Тот же #excel_ids/#excel_child_ids, SqlServerExcelPositionBatch.Verify и SystemRemovalSql child→root→section. Квитанция связывает канонические parent ordinals с действительными parent_id, rank, section и всеми native значениями. Undo/Redo проверяют все связи и отсутствие старого графа. Вложенность, неизвестный ключ, дубль родителя/компонента, внешний ID и изменение старой ручной строки отклоняют пакет.

<a id="s01-accept-a1011"></a>

- [ ] **№A1011 Должность и ФИО подписанта заказчика через единый legal route (№07) - CODE READY, live acceptance NOT RUN.** CustPostBox/CustNameBox/CustOrgBox используют один CreateCardSigner → Prepare/FIFO/ExecutePrepared → native terminal, собственная квитанция и exact inverse rowversion. Сохраняются пробелы, одна правка за раз; актуальность выбранного поля, текста, visit/cursor. Исправление A1005: enabled signer-kind теперь в одном SQL shape адреса, проверка до/после journal, без новой SQL поездки. Отдельные address/owner/linked/signed guards сохранены. Профиль только opt-in, стандартная схема и связанная форма/компания не открыты.

Windows Release: первичная общая сборка выявила C# 14 contextual field в signer, исправлено this.field; итоговая сборка 477 предупреждений / 0 ошибок. Адресные xUnit 251/253 PASS, 0 пропусков. Два прежних source-сбоя (KsActTransitionSourceTests.FullActPublicationRechecksOwnerInsideSynchronousGridRebind, AgreementPdfHistorySourceTests.ReenteringThePdfCardRepaintsTheExistingRecoveryControlWithoutReplayOrReread) воспроизведены на исходных src 928f9f4 тем же бинарником. --ks-opening-grid-check PASS (2601 строка, no SQL); --materials-prewarm-check PASS. --ui-response-check: новые проверки display/rollback same-row note прошли до прежнего CheckOrder, который остановился на MissingMethodException MaterialsOrderBasis; старый reflection вызов и действующий тип не менялись. Живой SQL/WPF, E2E opt-in agreement, двухклиентская приёмка, №785, полный прогон и релиз отдельно.

<a id="s01-accept-a1012"></a>

- [ ] **№A1012 Стабильная ширина колонок Сводной при открытии (№13) - CODE READY, live acceptance NOT RUN.** При tail Add каскада SummaryColumnFit больше не сбрасывает измерения каждой невидимой строки. Фактическое изменение видимого viewport собирается после layout (один запрос), прежний минимум удерживается только на той же верхней строке/источнике/offset/размере окна; широкое значение на нижней границе не раскручивает обратный reflow. Скролл, новый источник, реальные правки, resize/DPI/шрифт и ручная настройка допускают измерение. SQL poll каждые 10 сек. и блок на открытии не менялись. Отдельно обнаружено очищение grid при поиске/сворачивании в начальном кадре, затем полный UI rebuild; не исправляли в этом срезе. Живое дёрганье у владельца до взаимодействия требует повторной проверки после обновления.


<a id="s01-accept-a1014"></a>

- [ ] **№A1014 Независимый первый факт по счёту после скидки с фиксированной СМР (№11/16) - CODE READY, live acceptance NOT RUN.** Forward fixed-SMR КП → тёплые Материалы → первый положительный Факт по счёту другой неизменённой ordinary корневой позиции с существующей закупкой. Две настоящие FIFO ticket и отдельные собственные Undo. Exact native plan/qty/price+procurement ID/NULL/field, disjoint scopes; старые Prepare/ApplyAndRecord/ReadRequestReceiptValues, MaterialMoneyBatch/ProjectMaterialsAggregate и collector. Общий граф+факт для видимых сумм, оба native readback в одной Snapshot. Отказ/unknown без replay. PLAN не независим (входит в financial_graph), остаётся запрещён.

<a id="s01-accept-a1015"></a>

- [ ] **№A1015 Точечная сверка собственного Undo/Redo клиентских ПНР и транспорта (№14) - CODE READY, live acceptance NOT RUN.** Одна собственная обратная/повторная запись из видимых Итогов ordinary unsigned standalone sum КП использует существующие TryReadOwnArticle→ProjectPublication и PublishScopedTotals без двух полных чтений. Точный history-top, исходные snapshot/native owner/cursor и nonce, собственная прямая квитанция, полный журнал без peer и raw postimage обязательны. Unknown/несовпадение или иной сложный граф — прежний полный путь.

<a id="s01-accept-a1016"></a>

- [ ] **№A1016 Ctrl+V нескольких полных формульных семейств в существующий раздел (№15) - CODE READY, live acceptance NOT RUN.** Несколько complete native families одного Ctrl+C, в том числе из разных исходных разделов; локальные формулы прямых детей. Один существующий batch/receipt/Undo/Redo, per-family actual source IDs+ordinal и generated target indices связаны в intent. При том же документе заново сверяются родственные связи и native значения. Чужой снимок, устаревшие/перекрывающиеся семейства, межстрочные ссылки и перестановка детей отклоняются. Старые формат/route без изменений; multi Ctrl+D остаётся.

<a id="s01-accept-a1017"></a>

- [ ] **№A1017 Недостающие ключи каталога при повторном импорте новых разделов (№03) - CODE READY, live acceptance NOT RUN.** Целые новые разделы, ordinary root и прямые компоненты; отсутствующие ключи, в том числе повтор между семьями. Preview показывает число общих записей и что Undo их оставит. Проверенный уникальный key-gap + точное отсутствие перед записью; старый append actual OUTPUT и VerifyCreatedExcelCatalog после journal, полный native образ catalog IDs привязан к audit/receipt при удалении/повторе и чтении квитанции. Чужой новый ключ/переименование/двусмысленная метка отказывают; без удаления общего каталога или старой истории. Смешанные изменённые старые строки, неоднозначное ручное сопоставление остаются.

Windows Release: первичная общая сборка выявила namespace синтетического теста, исправлено; итоговая сборка 17 предупреждений / 0 ошибок. Адресные xUnit 205/207 PASS, 0 пропусков. Два прежних source-сбоя (ColumnFitLayoutLifecycleSourceTests.HiddenTotalsDoNotPollOnUnrelatedLayoutAndVisibleGuardIsPreserved; ScopedEstimateHistorySourceTests.ToolbarAndShortcutsRequireOwnCurrentEpochAndRespectSignedNumericPolicy) воспроизведены на исходных src 1048a56 тем же бинарником. --summary-opening-stability-check PASS: 3300 строк, 0 tail invalidations, bounded fitting, stable selection без SQL; --tab-column-fit-check PASS (2500 строк/13 visible, scroll/edit/hidden); --materials-prewarm-check PASS. Живую проблему владелец сообщил на открытии; исправление подтверждено синтетикой, пользовательскую сборку не заменяли. Живая двухклиентская SQL/WPF, №785, полный прогон и релиз отдельно.



<a id="s01-accept-a1020"></a>

- [ ] **№A1020 Холодные Материалы и Сводная после accepted fixed-SMR скидки (№11/17.3) - CODE READY, live acceptance NOT RUN.** При принятой forward скидке КП→ещё не открытая вкладка не ждёт SQL writer при точном полном исходном owner/doc/writer/nonce/session/epoch/table/start/version/command set. Один прежний AcceptedMoneyImage, existing BindOpeningRows только для пустого грида; Totals→Summary только BorrowSummary того же checkpoint. Несовпадение оставляет подтверждённое и обычный readback; второй принятый invoice не блокирует переход, но устаревший discount-only кадр не рисуется. Остальные режимы, cold Undo и совмещённая Сводная по двум незавершённым командам остаются.

<a id="s01-accept-a1021"></a>

- [ ] **№A1021 Точечная сверка Undo/Redo всех восьми прямых статей Итогов (№14) - CODE READY, live acceptance NOT RUN.** Пять внутренних расходов (ПНР, транспорт, расходные, прочие, непредвиденные) и прямую продажу СМР включили в прежний native OwnExpense для обратной/повторной записи. Вместе с A1015 это 8 известных прямых полей ordinary standalone unsigned sum КП. Себестоимость сохраняет родительскую смету/клиентский итог; СМР корректирует статистику, НДС и видимую сумму. Отдельные native owner/receipt/checkpoint guard, full fallback при peer/проценте/linked/unknown, SQL и Core прежние.

<a id="s01-accept-a1022"></a>

- [ ] **№A1022 Ctrl+D нескольких смежных полных формульных семейств (№15) - CODE READY, live acceptance NOT RUN.** Смежный блок complete roots одной ordinary секции дублируется после последней семьи, Windows clipboard не меняется. Тот же frozen native source, exact publication instance, один RequireBatchRowValues на весь упорядоченный native блок до/после DML; per-family local qty/план формула и child IDs, один existing batch/receipt/Undo/Redo. Не включены несмежные, межсекционные, устаревшие, неполные, перекрёстные или сложные семьи.

<a id="s01-accept-a1023"></a>

- [ ] **№A1023 Явное сопоставление одной неоднозначной импортированной позиции (№03) - CODE READY, live acceptance NOT RUN.** Кнопка «Сопоставить 1:1…» для ровно одной неоднозначной позиции обычного КП показывает SQL IDs без предвыбора; актуальные книга/PlanId/состав/native owner/прежний исходный объём проверяются. Отдельный выбор и подтверждение qty+provenance для одной выбранной строки; старые MappingCandidates/WithExplicitMapping/SqlEstimateIdentityCommand.CreateExcelQuantityBatch, прежняя одна квитанция и Undo/Redo. Ручной объём, название, цены, примечания, другие одинаковые строки не перезаписываются. Чужой ID, устаревший кандидат и arbitrary mapping запрещены. Смешанные real qty edit + append остаются без общей квитанции.

Windows Release: общая сборка 478 предупреждений / 0 ошибок; синтетический тест раннего ввода поправлен до корректного RoutedEventArgs(Button.ClickEvent), повторная инкрементальная сборка теста 17 предупреждений/0 ошибок. Адресные xUnit 291/295 PASS, 0 пропусков. Четыре прежних source-сбоя (SpecificationUpdateEntrySourceTests.ScopedSpecificationApprovalRechecksPinnedInputAndNeverReturnsALegacyWritePlan и ScopedExcelHistoryRevalidatesItsExactOwnedStepBeforeFifoAndUsesCanonicalReadback; CostSummaryReadCancellationSourceTests.DetachedOrSupersededSummaryCannotPublishAndCancellationDoesNotTouchWrites и StandaloneCostRefreshAndFiltersPreserveLiveEditorsAndMandatoryReadback) воспроизведены на прежних src 63716e3 тем же бинарником. --summary-opening-input-check PASS: реальные 3300, сохранённый prefix, latest filter+fold, точная сумма, отмена owner без SQL; --summary-opening-stability-check PASS (3300/0 tail invalidations); --materials-prewarm-check PASS. Живая SQL/WPF, пользовательский баг после новой сборки, №785, полный прогон и релиз отдельно.




<a id="s01-accept-a1027"></a>

- [ ] **№A1027 Реальное переключение вкладок сохраняет действительную принятую скидку (№11/17.3) - CODE READY, live acceptance NOT RUN.** Исправление обрыва при WPF IsVisibleChanged: локальная scope вокруг собственных синхронных Visibility setters признаёт только ожидаемые два перехода n→n+1 source/destination, тот же doc/cursor/writer/session/nonce, реальный source/target и никаких extra/missing/foreign/detach. Native feed counters непрерывны, guard не снят. Actual accepted Money lease больше не теряется при собственном переключении; SQL/Undo прежние. Комбинированная Summary скидка+invoice не включена, запрет устаревшего graph-only сохранён.

<a id="s01-accept-a1028"></a>

- [ ] **№A1028 Точечная сверка Undo/Redo рублёвых статей при процентной СМР (№14) - CODE READY, live acceptance NOT RUN.** 7 рублёвых статей (5 расходов, клиентские ПНР/транспорт) при percent СМР используют тот же CanRetainParent→MatchesPublishedPercent→TryReadOwnArticle. Native режим, процент, прежняя СМР и материальная база, без подстановки прямой суммы. При смене режима/owner, чужом событии, подписании, несоответствии raw FLOAT или неизвестном COMMIT — старый полный путь. Сам процент или прямой СМР при percent не включены, Core/SQL/квитанции не менялись.

<a id="s01-accept-a1029"></a>

- [ ] **№A1029 Ctrl+D несмежных полных формульных семей (№15) - CODE READY, live acceptance NOT RUN.** Старый Duplicate_Click вставляет копии после последней выбранной семьи; промежуточные строки не копирует. Новый protected noncontiguous exact selection одной ordinary секции сохраняет source native order каждой выбранной строки, сверяет под SQL-локами до/после INSERT, created IDs/parents по одному плотному receipt. Переиспользованы writer, селекция, SQL native predicate, квитанция и Undo/Redo. Mixed/foreign or stale native tree отклоняет весь пакет. First-section formula+new catalog остаётся без единого envelope секции/позиций/catalog IDs.

<a id="s01-accept-a1030"></a>

- [ ] **№A1030 Явное сопоставление нескольких неоднозначных строк импорта (№03) - CODE READY, live acceptance NOT RUN.** Пользователь выбирает 1:1 физические SQL IDs в любом порядке, никаких предвыборов или автоматической последней пары. До заполнения всего набора нет SQL; занятые ID исключены, невозможный тупик отказывается. Затем одно повторное чтение с исходными PlanId/owner/файлом, один штатный matcher, отдельное подтверждение целевых объёмов, один CreateExcelQuantityBatch/receipt/Undo/Redo. Однозначно сопоставленные existing строки также допустимы без ручной перезаписи. Совместное append+изменения остаются без общей квитанции.

Windows Release: первичная общая сборка выявила ошибку типа visit int/long, исправлены long-счётчики; итоговая сборка 143 предупреждения / 0 ошибок. Адресные xUnit 283/289 PASS, 0 пропусков. Шесть прежних source-сбоев (ColumnFitLayoutLifecycleSourceTests.HiddenTotalsDoNotPollOnUnrelatedLayoutAndVisibleGuardIsPreserved; SummaryViewSourceTests.LegacySummaryPreservesVisibleIdentityAnchorAndSelectedCellRange, SummaryCacheReopenSettlesEditorBeforeReadbackWithoutReplayingWrites, SummaryStructuralRefreshClearsOldIndicesAndRestoresActualRowsAfterLayout; SpecificationUpdateEntrySourceTests.ScopedSpecificationApprovalRechecksPinnedInputAndNeverReturnsALegacyWritePlan и ScopedExcelHistoryRevalidatesItsExactOwnedStepBeforeFifoAndUsesCanonicalReadback) воспроизведены на прежних src 690b896 тем же бинарником. 5 синтетических WPF проверок PASS: --tab-column-fit-check (2500, 6 скроллов, те же ширины), --summary-opening-stability-check (3300/0 tail invalidations), --summary-retail-opening-check (3300, menu/ties/subtree/fallback), --accepted-cost-visits-check (3 panels, own/extra/hidden transitions), --summary-opening-input-check (latest search/fold/owner). Живая SQL/WPF, пользовательская проверка ширин, №785, полный прогон и релиз отдельно.

<a id="s01-accept-a1031"></a>

- [ ] **№A1031 Единый допуск независимого ввода после Enter во время собственной сверки (№11/16/17.3) - CODE READY, live two-client acceptance NOT RUN.** Баг владельца: первая правка сохраняется, следующая ячейка после Enter не открывается во всех вкладках. Вместо отдельной очереди на поле: прежние ContractCellSaveQueue/OrderedWriteGate/ScopedCellBurst, exact owner/nonce/session/epoch/cursor and immutable native domain scopes/expected/receipt. При полностью подтверждённой собственной FIFO серии новый независимый редактор может отозвать только ещё не опубликованный read-only Snapshot; старый request/lease не публикуется, обе/несколько квитанций остаются для общей обязательной сверки. Новый writer получает настоящий ticket; неизвестный COMMIT не повторяется, peer/foreign/stale/conflicting/exclusive/unsigned check не сняты, close guards/Undo прежние. Единый ScopedInputLaneReady/Allows/ArmScopedInputReadback/TryContinue; private test pause не производит fake SQL result. Материалы/Сводная используют общий readonly native literal predicate без изменения writer; legacy/schema31 не открывались.

<a id="s01-accept-a1032"></a>

- [ ] **№A1032 КП: повторный реальный Enter до записи и до завершения readback (№11/16) - CODE READY, live two-client acceptance NOT RUN.** Обычная qty A → price B при удержании первого SQL и qty A → qty/price B при удержанной реальной ReloadDocumentAsync. Виден результат A и зависимая сумма, следующая независимая ячейка открывается с настоящим WPF редактором; существующий общий FIFO/common gate/own receipts и required readback. Имя/единица требуют exclusive Contract/Membership, конфликтующую правку и unknown не прерываем. Signed/linked/formulas/structural остаются на штатных доказанных путях.

<a id="s01-accept-a1033"></a>

- [ ] **№A1033 Материалы: независимые пометки и цены/количества в той же FIFO (№11/16) - CODE READY, live two-client acceptance NOT RUN.** Ordinary isolated root note A → qty B → note C при удержанном первом writer, затем price D при удержанном own read после трёх ACK. ScopedMaterialsTargets и exact displayed native originals, distinct row and null formula, common literal predicate/DomainScope and EnqueueScopedBurstInput. Несколько note receipts проверяются в общей native Snapshot по каждому operation. Мгновенные row/tile, смена владельца/конфликт/unknown не расширены; сложные groups/linked graphs остаются.

<a id="s01-accept-a1034"></a>

- [ ] **№A1034 Сводная: независимые буквальные qty/price/plan в двух режимах (№11/16) - CODE READY, live two-client acceptance NOT RUN.** Реальные WPF Enter в «Как в КП» и «По поставщику»: qty A→price B и зависимая сумма до first ACK, plan C при held mandatory readback. Existing native quantity/direct root rate, shared FIFO, existing PreparedMoneyRows/WithSummaryAggregate and common owned read gate; не новый расчёт. В режиме «По поставщику» допускается только одиночный unsigned physical ordinary material root с exact native supplier owner, не заголовок/связанный контрагент/закупка с fact/dependent field. Unknown не повторяется, чужой лист без witness не прерывает reader.

<a id="s01-accept-a1035"></a>

- [ ] **№A1035 Итоги: следующий независимый ввод и первый символ/клик (№11/16) - CODE READY, live two-client acceptance NOT RUN.** GridEditInteraction.BeginOnTyping/BeginOnDoubleClick общий маршрут cost/sell теперь включает TotalsGrid; первый символ после Enter не теряется. Другая обычная direct article в same owner/receipt-burst использует ту же общую lane/readback marker, отдельный exact reader-only CostTabReadOwner. Totals pending same article не отбирает readback; настоящая клавиша/клик и held FIFO A/B→held readback→C, signed/conflicting/unknown отклонены.

<a id="s01-accept-a1036"></a>

- [ ] **№A1036 КС-2: независимый Enter и проверка серии количеств/сумм (№11/16) - CODE READY, live two-client acceptance NOT RUN.** Реальный WPF Enter A→B при удержанном writer, C при held reader, ПНР во время следующего readback; один existing ContractCellSaveQueue/OrderedWriteGate с actual act-specific PrepareScopedQuantityEdits/CreateOwnedSchema32, original journal-only reconcile+Undo. UI-серия КС связывает отдельные act receipts, устаревшие SELECT отменяются, все 4 проверяются SqlActReceiptReadback.Matches в одном Snapshot, KsFinancialPolicy/StepRow/FocusTextEditor переиспользованы. Точный итоговый постобраз сохраняет 4 Undo, чужой постобраз сбрасывает историю. Формулы, превышение, signed/linked и неизвестный COMMIT остаются на прежних защитах; hard unknown покрыт общими FIFO/journal тестами, не новым КС WPF.

Windows Release общая сборка: ошибка проверки nullable InputReadback в Итогах исправлена, итог 149 предупреждений / 0 ошибок. WPF --scoped-enter-check kp/materials/summary/totals/ks: 5/5 PASS; Summary kp+sup, actual Enter, удержанный writer и реально вызванный ReloadDocumentAsync delayed before SQL, native receipts/visible sums, conflict/unknown where applicable. 14 дополнительных синтетических checks: 13 PASS (estimate-frame, tab-column-fit, totals-rows, materials-prewarm, ks-embedded, materials-visible 25k, materials-snapshot, process admission 25/25, accepted-cost-visits, retail, early input, stability, ks-opening), 1 прежний --ui-response-check MissingMethodException MaterialsOrderBasis (CheckOrder). Адресные xUnit 254/269 PASS без пропусков. Все 15 прежних source-сбоев подтверждены на src 83cbf4a тем же бинарником (KsActReadLifecycleSourceTests.NavigationCancelsOnlyOrdinaryReadsAndResumesRequestedAct; ScopedEstimateHistorySourceTests.ToolbarAndShortcutsRequireOwnCurrentEpochAndRespectSignedNumericPolicy; CostSummaryCommandScopeSourceTests 6; GridEditInteractionSourceTests 2; EstimateMutationGateCompletionSourceTests 5). По отдельному разрешению владельца дополнительно собран тестовый Pilot (10 предупреждений/0 ошибок, не release), запущен на новом isolated LocalDB: --s01-r11-financial-graph 6/6 PASS (signed witness/own inverse, stage money, markup act work, stale same-cell rejection, unrelated note survives, rollback postjournal). Более широкий legacy synthetic Pilot остановился на штатном запрете DecodeLegacyRevision; защита не ослаблялась. --s01-owned-tab-check отказан «An isolated owned S-01 installation is required»; installation/release запрещены, не обходили. Оба новые тестовые LocalDB остановлены без удаления. SQL/WPF вместе в двух реальных клиентах, живой elapsed №785 и пользовательская приёмка отдельно. Рабочие данные и MSSQLSERVER не трогались.


<a id="s01-accept-a1038"></a>

- [ ] **№A1038 Pos-СМР без изменения цены: общий принятый снимок (№17.3) - CODE READY, live two-client acceptance NOT RUN.** Если скидка меняет только work_price, существующий точный AcceptedMoneyImage/lease после фактического admission переносится в тёплые Материалы/Сводную; own Undo/Redo. Материалы сохраняют исходные строки; Сводная обновляет договорные плитки, не retail work price. 0 повторных SQL, 0 полных UI-проекций строк. Cold pos, другие режимы и два принятых графа остаются.



<a id="s01-accept-a1041"></a>

- [ ] **№A1041 Итоги: собственная инверсия процентной СМР (№14) - CODE READY, live two-client acceptance NOT RUN.** Одиночный собственный Undo/Redo % СМР, ранее введённого в подвале обычного КП, при открытых Итогах использует общую OwnExpense с точной terminal receipt, mode/base и native preimage. Два полных чтения/проекции заменены точечной сверкой; КП и Итоги используют один postimage. При foreign/unknown/linked/change mode сохраняется полный fallback.

Windows-проверка общего пакета A1037–A1041 на изолированной копии базового main `c976e030eeee093d2ee8279ef8a122b17842b725`: Release 0 ошибок / 485 предупреждений (53.06 с), адресный xUnit 124/124 PASS (0 пропусков), WPF `--ks-opening-grid-check` PASS (2601 строка, viewport+4, выбор, cursor, отмена), `--scoped-enter-check totals` PASS (accept/reject/unknown/locked/linked с тестовым writer). Без тестов/документации +118/−48 строк; git diff --check PASS. Живой SQL, два клиента и релиз отдельно, версия не менялась.

<a id="s01-accept-a1042"></a>

- [ ] **№A1042 Единый выбор ячейки и открытие редактора (№11-UI) - CODE READY, live two-client acceptance NOT RUN.** GridEditInteraction оставляет WPF одно нажатие мыши для выделения; повторный single mouse BeginEditCommand не открывает editor. Двойной click и первый символ используют штатный BeginningEdit и сохранение первого символа. Удалены особые маршруты singleClickPrice/supplier и дублирующий Summary guard. CheckBox/ComboBox и interactive child controls не перехвачены.

<a id="s01-accept-a1043"></a>

- [ ] **№A1043 Материалы: один editor guard при хвостовом добавлении (№13/11) - CODE READY, live two-client acceptance NOT RUN.** Три источника opening передают ownerAndEditorIdle; в scoped хвосте HasGridEdit 2→1 на каждый вызов owner. Любая смена owner/editor/visit отменяет прежнюю порцию, раннее редактирование не разрешено, отдельная native publication/readback сохранена.

<a id="s01-accept-a1044"></a>

- [ ] **№A1044 КС-2: независимый ПНР после подготовленного quantity-prefix (№11/16) - CODE READY, live two-client acceptance NOT RUN.** Точный immutable Current/ActCellBurst/Sheet и предыдущий accepted through-index позволяют независимому ПНР использовать подготовленную сумму материалов через штатный KsQuantityPreview.PendingTotals. На 2500 rows 1→0 полных обходов и 2→0 повторных accumulators, видимый итог до ACK; другой prefix/new qty сохраняет штатный полный фон. FIFO/guards/receipt/Undo прежние.



<a id="s01-accept-a1047"></a>

- [ ] **№A1047 КП qty A → тёплые Материалы price B до ACK (№11/16) - CODE READY, live two-client acceptance NOT RUN.** Узкий ordinary standalone round_rows=true, два независимых native root; существующий AcceptedCellTab, общий ScopedInputLane/ContractCellSaveQueue, один настоящий новый ticket. Передача exact warm prefix A в тот же MaterialMoneyBatch/aggregate с фактическим admission B, оба видимых результата до первой квитанции. Сохранены owner/receipt/conflict/unknown и полная сверка; third input, прочие виды, cold/другой checkpoint отдельно.

Windows-проверка общего пакета A1042–A1047 на изолированной копии main `ea7ae8698f2ce626d4d93a906d500fdf7a060cf2`: Release 0 ошибок / 485 предупреждений (47.86 с); xUnit 61/64 PASS (0 пропусков), 3 устаревшие source assertions отсутствуют также в base: GridEditInteractionSourceTests.OrdinaryAreaTypingAndClearingRecheckThePinnedEditorBeforeFifoAndDoNotClearItsReplacement, GridEditInteractionSourceTests.UnchangedFinancialEditorsDoNotWriteAndCacheDoesNotResetMaterialEdit, MaterialsPrewarmSourceTests.PrewarmReadsTheSameOwnedSnapshotAndLaysOutOnlyWhileTheEstimateIsShown. WPF `--scoped-enter-check` 5/5 PASS, в т.ч. тёплый КП qty→Материалы price (94 до ACK, unknown true/false), КС-2 2500; `--materials-prewarm-check` PASS. Первичный `--grid-edit-entry-check` остановился на прежнем сценарии вставки RunPasteAfterOwnershipChange (Unchanged target did not receive paste); исполнение этой проверки на base не подтверждено. После выделения адресного entry route без удаления старых проверок и стабилизации теста paste пересобран только App.Checks (0 ошибок/16 предупреждений, 1.77 с), `--grid-edit-entry-check` PASS; legacy paste отдельно не перепроверен. Рабочий код между проверками идентичен. Код +211/−93 без тестов/документации. Живой SQL и двухклиентская приёмка отдельно; рабочую БД не открывали, версию/релиз не меняли.

<a id="s01-accept-a1048"></a>

- [ ] **№A1048 КП→Материалы: третья независимая цена до ACK (№11/16) - CODE READY, live two-client acceptance NOT RUN.** После принятой qty A и тёплой цены B следующая цена C другого корня допускается прежним FIFO/ScopedInputLane на том же owner/visit и двух активных paint-токенах. Prefix A/B не пересчитывается при передаче, C получает собственный native ticket, общий projector/receipt/Undo. 0 дополнительных SELECT; conflict/unknown отказ сохранён. Другие направления/более широкая серия остаются.




<a id="s01-accept-a1052"></a>

- [ ] **№A1052 Повторный импорт с точным «Обоснованием» (№03/R45) - CODE READY, live two-client acceptance NOT RUN.** Штатный basis 1–64 без других Extra разрешён через общий SelectNewSections, parser/matcher/stage, native commit/receipt/InvertSpecification. AttestKeptRows физически сверяет basis сохраняемой соседней строки, stage/readback защищают basis/extra_json новых корней и прямых комплектующих. Mixed real qty+append неатомарен и закрыт, произвольные Extra/длинное значение отклонены. Новых SQL нет.

Windows-проверка общего пакета A1048–A1052 на изолированной копии main `d40291741c73b116c4db8f68405f29dff1208cab`: Release 0 ошибок / 485 предупреждений (21.87 с); xUnit 115/115 PASS (0 пропусков); WPF `--scoped-enter-check materials` PASS (5 вариантов: native notes/qty/price, warm КП→Материалы 2/3 правки, early receipt, unknown и reject среднего ввода), `--scoped-enter-check ks` PASS (2500 строк/ПНР/held readback), `--grid-paste-ownership-check` PASS (range, однократная вставка в active editor, смена владельца — отказ); тем самым отдельный прежний paste runtime воспроизведён в адресном проверяемом маршруте и прошёл. Git diff --check PASS; код +130/−75 без тестов/док.

Отдельный живой SQL timing (предыдущий SHA d402917, `tools/local-qa/Invoke-F61Timing.ps1`, `--f61-timing`): PASS, 2 синтетических документа по 2501 строке, 8 операций на клиента, private LocalDB harness, временный созданный instance очищен/удалён. Медианы baseline/save/full EstimateReader readback, мс: один клиент 22.79/32.58/23.19; два разных документа 25.48/36.46/16.50; два разных row одного документа 21.76/35.78/13.38; максимумы save 68.05/59.39, независимые записи подтверждены, устаревшая запись той же ячейки отклонена. Это SQL API, не WPF Enter latency, не UI FIFO ACK и не офисная сеть; живые два WPF-клиента отдельно. Рабочая БД/версия/релиз не затронуты.

<a id="s01-accept-a1053"></a>

- [ ] **№A1053 Единая тёплая bounded серия цен после КП qty (№11/16) - CODE READY, live two-client acceptance NOT RUN.** Один stable индекс active paint tokens + общий FIFO proof вместо особой ветки на 2 предшественника. От 2 до 128 tickets (A qty + до 127 независимых price Материалов) в existing queue при том же owner/visit и до первого ACK, 0 дополнительных SELECT, общий агрегат, прежний byte budget. После ACK и при несовпадении/пересечении требуется штатная сверка. WPF 9 вводов, 10 строк 200→298, проверка invalid/unknown/own history.

<a id="s01-accept-a1054"></a>

- [ ] **№A1054 Materials graph+markup: общий физический owner header (№17.2) - CODE READY, live two-client acceptance NOT RUN.** SqlMaterialsSnapshotRead и SqlLinkedFinancialGraph.BatchSql повторно не читают dbo.contracts(@owner): общий набор точных transport_amount+locked, display cost/note/четыре старых predicates. Отдельный DocumentSql 1→0, batch 8→7 sets, command 1→1; owner-only fields не попадают в native graph. Неизвестный shape/пропавший owner→авторитетный display-only в той же tx без частичной публикации; duplicate owner отклонён.



<a id="s01-accept-a1057"></a>

- [ ] **№A1057 Повторный импорт: ручная маркировка КП остаётся неизменной (№03/R45) - CODE READY, live two-client acceptance NOT RUN.** Штатный matcher уже различает закреплённое Excel имя и видимое КП имя. Новый append допускает только ранее импортированную неизменную строку с sourceRow, точным original Excel name и без alias collision, где physical numerics/metadata прежние. Новый раздел через native append/receipt/Undo; ручная маркировка не записывается. Alias/real qty/price/note/signature/genuine mixed reject. SQL +0.

Windows-проверка общего пакета A1053–A1057 на изолированной копии main `349a90c6505c600b9ae39bcc3e343427b41bbbd2`: Release 0 ошибок/486 предупреждений (20.63 с), адресные xUnit 176/176 PASS, 0 пропусков. WPF 3/3 PASS: `--scoped-enter-check materials` (native Enter + warm 2/3/9 tickets, 9 success/unknown/reject-middle, FIFO/own receipt), `--materials-prewarm-check` (10/324 скрытых строк, те же containers, +5 при открытии), `--scoped-enter-check ks` (2500 строк, Enter A→B/C при удержанных SQL/readback и чужой postimage). 2–128 native budget доказан кодом, фактически WPF 9 вводов. Код +136/−71 без тестов/док. Git diff --check PASS. Без живого SQL в этих проверках; live two WPF client acceptance отдельно. Версия и релиз не менялись.

<a id="s01-accept-a1058"></a>

- [ ] **№A1058 КП→Материалы: следующий ввод во время собственной обязательной сверки (№11/16) - CODE READY, live two-client acceptance NOT RUN.** Только полностью подтверждённый 2…127 own-prefix и тот же warm publication, реально удержанный собственный reader lease, полный exact paint/ACK для каждой операции. Общий ScopedInputLane/ContractCellSaveQueue отменяет только собственный reader, новый независимый корень получает один ticket и дельту на готовом образе A…N для суммы договора без повторного полного расчёта. Частичный ACK/чужая публикация остаются закрыты.

<a id="s01-accept-a1059"></a>

- [ ] **№A1059 Спецификация: один enabled-kind set на сравнение (№03/R45) - CODE READY, live two-client acceptance NOT RUN.** Ленивый common capability set одного CompareOwnedSpecificationAsync/Snapshot обслуживает qty→append и append→mapping; одинаковый SELECT kind 2→1 (если не используется 0). Кэш не покидает transaction callback, отдельный SQL на наличие колонки квитанции оставлен, write-time credentials/guards читаются заново.



<a id="s01-accept-a1062"></a>

- [ ] **№A1062 Переименование каталога: обратимый padded native name (№10/R43) - CODE READY, live two-client acceptance NOT RUN.** Только ранее admitted optional rename, одна exact non-NULL name/unit запись с краевыми пробелами и canonical key, bounded links/prices. Обычный ввод trim, нетронутое имя сохраняется; только exact confirmed inverse возвращает исходную строку без нормализации, прежний target key/identity/links/terminal/receipt. Standard schema, company/price history/merge не открыты.

<a id="s01-accept-a1063"></a>

- [ ] **№A1063 КП Ctrl+D: полные формульные семьи разных корневых разделов (№15) - CODE READY, live two-client acceptance NOT RUN.** Прежний Batched native source proof/receipt с точными section/parent/order и pin каждой группы до и после INSERT. Один пакет вставки после последнего выбранного корня; копии формул/цен и собственная inverse/Redo по созданным ID. Вложенные/неоднозначный порядок, mixed/unproved/foreign source закрыты.

<a id="s01-accept-a1064"></a>

- [ ] **№A1064 Сводная: видимые цены XLSX до SQL (№05) - CODE READY, live two-client acceptance NOT RUN.** Уже admitted sale-only XLSX: после подтверждения до SQL видимые цены и суммы по прежнему PreparedMoneyRows → BeginSummaryDisplay/WithSummaryAggregate в неизменном владельце и при полном before-image. Неполный preview не блокирует корректную запись; zero sale отображается как readback. PendingCellOutcome отказ восстанавливает, uncertain не повторяется. Company-id и mixed sale+plan не расширены.

Windows-проверка общего пакета A1058–A1064 на изолированной копии main `16916eb59dfb0b02b882320a780054fd067a1333`: Release 0 ошибок/486 предупреждений (21.04 с); адресные xUnit 147/147 PASS (212 ms, 0 skipped); WPF 3/3 без БД: `--scoped-enter-check materials` 9 warm-вариантов, resumed 2/9 ACK при удержанной обязательной сверке и 9-entry reject/unknown; `--scoped-enter-check ks` 2500 строк с независимым ПНР и чужим постобразом; `--summary-price-exchange-check` PASS. Код +270/−110 без тестов/док. Git diff --check PASS. Рабочая БД/версия/релиз не затронуты, живая двухклиентская WPF-приёмка отдельно.

<a id="s01-accept-a1065"></a>

- [ ] **№A1065 КП→Материалы: независимая правка при частичном ACK (№11/16) - CODE READY, live two-client acceptance NOT RUN.** Один WarmPaintPrefix сверяет реальный ordered ACK-prefix, ещё незавершившийся FIFO tail и точные paint tokens того же owner. Независимый новый price до_ACK очередной записи получает один native ticket; договор использует последний валидный готовый образ и только ещё не обработанные native deltas. Незарегистрированный result, foreign epoch/receipt, отказ/unknown закрыты; full ACK прежний own-reader route.

<a id="s01-accept-a1066"></a>

- [ ] **№A1066 Повторный импорт: неизменный корень с прямой комплектующей (№03/R45) - CODE READY, live two-client acceptance NOT RUN.** Из точной физической модели scope подтверждается read-only пара ID root и единственной прямой дочерней строки, взаимный parent/membership, source_row, имена/система/qty/цены/notes/basis. HasDependencies остаётся для writers, AttestKeptRows тем же SELECT сравнивает native parent_id. New append/receipt/Undo касаются только новых ID. Внешние зависимости, подписи, extra/formulas/actual mixed changes закрыты.




<a id="s01-accept-a1070"></a>

- [ ] **№A1070 КП Ctrl+D: формульные семьи между подразделами одного родителя (№15) - CODE READY, live two-client acceptance NOT RUN.** Используются подтверждённые OpeningPositions/Rows заголовки того же native source, pin общего parent и состава/order до и после INSERT. Один существующий batch predicate, без дополнительных SQL, одна квитанция и own Undo/Redo. Разные родители, foreign/этапный/отвязанный source остаются закрыты.

<a id="s01-accept-a1071"></a>

- [ ] **№A1071 BUG: Новое КП, ошибка folder FORCESEEK 8622 - CODE READY, live two-client acceptance NOT RUN.** RuntimeInstaller гарантирует enabled unfiltered leading dbo.contracts(object_id) index. Для существующей установки отдельный RuntimeSetup `--empty-kp-folder-status <approved-target.json> <deployment> <epoch>` metadata и `--prepare-empty-kp-folder …` в авторизованной admin процедуре с exact target/runtime, idle+protocol lock, verified backup. DDL не на кнопке, FORCESEEK/HOLDLOCK/TOP, native CAS/owner/receipt/reconciliation сохранены. Схема со скриншота не идентифицирована, существующую DEMO не меняли; код и отдельная maintenance, не релиз.

Windows-проверка общего пакета A1065–A1071 на изолированной копии main `14969b0fcf2f19480e81cd25002bdd8e8714b3a4`: Release 0 ошибок/486 предупреждений (46.63 с); отдельная целевая сборка RuntimeSetup 0 ошибок/2 предупреждения (1.61 с). xUnit первично 198/206 PASS, 8 FAIL, 0 skipped: один live LocalDB regression при попытке DDL в транзакции после 8622, семь старых source assertions (CostSummaryCommandScopeSourceTests: EmbeddedOwnedSummaryUsesExactNativeNumericOriginalsAndFullSelectors, SummaryGroupedClientPriceUsesOwnedJournalBeforeTerminalEvidence, ProcurementBackedSupplierWorkScalarsKeepExactMembersAcrossCaptureWriteAndReadback, TransportPinsTheFilterVisitEvenWhenBothProjectionsKeepTheSameRows, EmbeddedSummaryUsesStyledConfirmationAndExplainsStaleOrBlockedCommands, MountedSupplierMarkupSharesScalarProofOnlyInInlineSupplierGroup; SqlScopedPurchasePriceTests.MaterialsSaleClearUsesTerminalProofEvenForStandaloneNoOpsAndInverse); все семь строк ожидания отсутствуют и в base, assertions не менялись. Уточнён только SQL regression harness: уникальная dbo table в tempdb, separate rollback-only transactions; Core.Tests incremental 0 ошибок/328 предупреждений (6.08 с), EmptyKpFolderIndexTests 2/2 PASS (209 ms, 0 skipped). Эффективно 199/206 по результатам двух запусков, не единый чистый прогон. WPF 3/3 PASS: materials 2/3/9, mixedAfter=1/2, prewarm 10/324 +5 при открытии, KS 2500. Код +320/−84 (src+RuntimeSetup без тестов/docs), git diff --check PASS.

Отдельный 8622 proof private GUID LocalDB: PK(id) без leading object_id дал ровно 8622 при том же FORCESEEK; ошибочная txn XACT_STATE=-1, отдельно в новой транзакции утверждённый guard+CREATE INDEX(object_id) дал precise 2 current-folder records, в т.ч. этап, и не захватил чужую строку; FORCESEEK и HOLDLOCK/rollback сохранены. Синтетическая база/instance удалены. Local shared-memory metadata двух E2E-баз GMCF61 подтверждает только PK(id), object_id BIGINT и отсутствующий leading index. Активная DEMO на скриншоте не идентифицирована (app process закрыт), существующие БД не изменялись. Maintenance только после точной идентификации и согласования target/backup, релиз/версия отдельно.

<a id="s01-accept-a1072"></a>

- [ ] **№A1072 Материалы price → тёплый КП qty до ACK (№11/16) - CODE READY, live two-client acceptance NOT RUN.** Точная ранее принятая обычная клиентская цена A в Материалах передаётся существующим ShareCostPriceWithEstimate и полным AcceptedCellTab.Image при переключении в КП. Независимое native quantity B проходит общий ScopedInputLaneAllows/DomainScope и FIFO; один новый ticket, та же цена/готовый образ, 0 дополнительных SQL. WPF 80→84→94, строки 24/30 до ACK A. Foreign checkpoint/conflict/overlapping/unknown и own Undo защищены; более широкие reverse flows отдельно.

<a id="s01-accept-a1073"></a>

- [ ] **№A1073 Спецификация: один OwnedIdentitySql в Compare Snapshot (№03/R45) - CODE READY, live two-client acceptance NOT RUN.** При действительно допустимом append ReadOwnedIdentity передаёт точное доказательство внутри того же conn/tx/nonce/physical contract в ReadIndependentIdentity. 2 одинаковых SELECT→1, count roundtrip прежний (остальной append-specific batch хвост выполняется). Связи/архив/подписи/FK/schema/receipt/audit/digest сохранены. Write-time/Undo/Redo прежние свежие SQL.

<a id="s01-accept-a1074"></a>

- [ ] **№A1074 Materials graph+: одна физическая пара object identity/archive (№17.2) - CODE READY, live two-client acceptance NOT RUN.** Из того же LEFT JOIN по contracts.object_id берётся physical mo.id/mo.archived для всех contract rows, проверяется точный FK и консолидируются совпадающие native id/value. ObjectsSql 1→0, batch 7→6, 1 roundtrip. Missing/NULL/duplicate mismatch/foreign id приводят к прежнему DisplayOnly fallback до first frame. Native graph budget/ordered object step и guards сохраняются.


<a id="s01-accept-a1076"></a>

- [ ] **№A1076 КП Ctrl+D: формульные семьи между подразделами разных корней (№15) - CODE READY, live two-client acceptance NOT RUN.** Общий двухуровневый native order родителя и подраздела до/после INSERT в том же batch; одна protected receipt и own Undo/Redo по созданным ID. Null/equal parent order, mixed root+child, повторная/неупорядоченная ветка и неподтверждённое ownership закрыты. Никаких дополнительных SQL-запросов.

Windows-проверка общего пакета A1072–A1076 на изолированной копии main `cf16b92a37d89160a6ab6f9d615abec509beefba`: Release 0 ошибок/486 предупреждений (20.30 с); xUnit первично 261/262 PASS, 1 source assert `ExcelLargeImportTerminalSourceTests.ScopedAppendBaselineAndTerminalOriginalRowsUseExactText` ожидал прежний variable-specific вызов ExistingDigest. После обновления только теста с проверкой обеих точек входа в общий OriginalWithDigest и точного identity.ContractId (terminal digest прежний), Core.Tests incremental 0 ошибок/328 предупреждений (6.33 с), адресный 1/1 PASS (37 ms). По двум запускам 262/262, 0 skipped; не повторяли прочие PASS. WPF 3/3 без БД: Materials reverse unknown=False/True и own Undo, 12 прежних FIFO-вариантов до 9 tickets; prewarm 10/324 +5; КС 2500 строк/held ACK/readback. +266/−98 source lines без тестов/docs; git diff --check PASS. Живой SQL/двухклиентская WPF отдельно, версии/релиза нет.

<a id="s01-accept-a1077"></a>

- [ ] **№A1077 Сводная price → тёплый КП qty до ACK (№11/16) - CODE READY, live two-client acceptance NOT RUN.** Тот же WarmEstimateSale, общая ScopedInputLaneAllows/DomainScope и FIFO; полного postimage, destination visit и native price/qty originals независимого корня достаточно для единственного нового ticket. UI adapter выбирает источник Summary. 0 новых SQL/расчётов, WPF 80→84→94, строки 24/30 до ACK A. Missing witness, foreign/conflict/unknown и own Undo защищены.

<a id="s01-accept-a1078"></a>

- [ ] **№A1078 Спецификация: полный ComparisonSnapshot вместо 2 COUNT_BIG (№03/R45) - CODE READY, live two-client acceptance NOT RUN.** При qty read-only preview тот же conn/tx/nonce/ordinary owner и точные NativeSections+Rows уже проверяют 1+sections+rows≤512. Убран один SQL command с 2 COUNT_BIG на этой стадии; fresh preparation, native pre-DML и after journal считают отдельно. Скрытые/защищённые/foreign sources отвергаются. Qty+append composite не открыт: marker+new section envelope не содержит native before/after qty+extra_json, обратная пара отсутствует.

<a id="s01-accept-a1079"></a>

- [ ] **№A1079 КП Ctrl+D: формульные семьи смешанных корневых и подразделов (№15) - CODE READY, live two-client acceptance NOT RUN.** Общий two-level native order, позиции родителя перед подразделами, null parent только от сверенного заголовка same snapshot, root ranks compare between branches. Три сценария root→own child, root→other child, child→next root; missing proof/duplicate/foreign receipt закрыты. Одна DML/receipt, own Undo/Redo, SQL +0.


<a id="s01-accept-a1081"></a>

- [ ] **№A1081 Каталог: обратимая точная единица с краевыми пробелами (№10/R43) - CODE READY, live two-client acceptance NOT RUN.** Только прежнее opt-in fixture32_catalog_rename. Изменение имени сохраняет native unit с пробелами; изменение единицы сохраняет legacy name; own inverse возвращает exact tuple, same-looking foreign unit отвергается, пустое подтверждение не пишет. Exact canonical key, links/prices/receipt/terminal; стандартная схема/merge/company/history закрыты.

<a id="s01-accept-a1082"></a>

- [ ] **№A1082 Sale-only XLSX: нет пустого stage refresh (№05/17.2) - CODE READY, live two-client acceptance NOT RUN.** Общий OnlyOrdinaryOwner из native header + full membership без CompanyId/foreign contract применяется в existing CreateCellsCore при sale-only no-stage. Пустая RefreshLinkedPrices 1 SQL command→0; exact pre/post Graph и membership scopes остаются, появившийся stage вызывает CAS отказ или прежний полный путь, own Undo сохранён. Workbook-wide graph всё ещё не заменяется weaker target-limited clipboard commands.

Windows-проверка общего пакета A1077–A1082 на изолированной копии main `2af52e065000cfbf9d84ba82d1f593094c27b515`: Release 0 ошибок/486 предупреждений (20.28 с); адресные xUnit 220/222 PASS, 0 skipped. Два старых source assertions в неизменённых base-файлах: SpecificationUpdateEntrySourceTests.ScopedSpecificationApprovalRechecksPinnedInputAndNeverReturnsALegacyWritePlan (:66 LF vs Windows CRLF), ScopedExcelHistoryRevalidatesItsExactOwnedStepBeforeFifoAndUsesCanonicalReadback (:155 ожидает catch when IsExcelQuantityBatch, base уже объединяет resize/quantity/replacement). Не ослабляли. WPF 4/4 PASS без БД: Сводная КП/поставщик и две new reverse (unknown False/True), Материалы 12 FIFO variants до 9 + две reverse, КС 2500, summary-price-exchange-check. +175/−103 строк кода без тестов/docs; git diff --check PASS. Рабочая БД/версия/релиз не затронуты.

<a id="s01-accept-a1083"></a>

- [ ] **№A1083 КП qty → тёплая Сводная price до ACK (№11/16) - CODE READY, live two-client acceptance NOT RUN.** Тот же WarmQtyArrival/ScopedInputLane/нативный FIFO и общий SameSummarySalePeer для обеих сторон. Summary использует рассчитанный документ и точные суммы A, применяет B один раз через existing projection. 0 новых SQL/отдельных очередей. WPF A=30, B=24, группа/договор 80→90→94, конфликт, unknown и own Undo; C/readback нового направления остаются.

<a id="s01-accept-a1084"></a>

- [ ] **№A1084 Повторный импорт: неизменная полная прямая семья (№03/R45) - CODE READY, live two-client acceptance NOT RUN.** Из exact physical lookup проверяется число ВСЕХ непосредственных детей, 0 только для проверенного листа, null при запрете. Количество семьи должно совпасть с файлом; уникальные source IDs, parent_id/system/scalars/basis/source row/имена/qty/prices. Общий проход по child rows для существующих и новых семей, HasDependencies остаётся для writers, old rows не изменяются; append receipt/Undo только new IDs. Отказы missing/substituted/nested/foreign/changed; SQL +0.



<a id="s01-accept-a1087"></a>

- [ ] **№A1087 Ctrl+V: общий mixed root/component formula family batch (№15) - CODE READY, live two-client acceptance NOT RUN.** У одной подтверждённой полной семьи только локальная формула корня, у другой qty/purchase formula комплектующей. Общий Core и WPF native predicate допускает хотя бы одну component formula в пакете, но отдельные exact native stamp/member order для каждой семьи и общий image/nonce/epoch обязательны. Same/cross confirmed KP append, provisional sums, receipt и own Undo/Redo прежние; сырой/неполный/modified и replacement остаются.

<a id="s01-accept-a1088"></a>

- [ ] **№A1088 Обычный financial Capture: identity+graph один сетевой пакет (№17.2) - CODE READY, live two-client acceptance NOT RUN.** SqlFinancialGraphOriginal.Capture (вкл fresh XLSX) отправляет прежние identity SELECT и полный graph batch сразу в одном Snapshot. 2→1 roundtrips; отдельные SELECT/CAS/permissions не удалены. Server IF @@ROWCOUNT<>1 RETURN; оба прежних decoders и extra-resultset guard, missing/duplicate owner reject, write/Undo/journal unchanged.

Windows-проверка общего пакета A1083–A1088 на изолированной копии main `edf03c0c405e1cbdba105b976831f027f6ce3e5f`: Release 0 ошибок/486 предупреждений (20.48 с); xUnit 128/128 PASS (260 ms, 0 skipped); WPF 3/3 без БД: Сводная КП⇄Сводная unknown=False/True, суммы строки/раздела/КП до ACK, FIFO/own Undo; Материалы 2/3/9 и обратные направления; КС 2500/held write/readback. +209/−90 source lines без тестов/docs; git diff --check PASS. Рабочая БД/версия/релиз не затронуты. Live WPF acceptance и DEMO maintenance отдельно.

<a id="s01-accept-a1089"></a>

- [ ] **№A1089 КП→Сводная: единая bounded серия до ACK (№11/16) - CODE READY, live two-client acceptance NOT RUN.** Тёплый КП qty A→Сводная «Как в КП» 1–127 independent client prices (2–128 tickets) через один common indexed native paint/token/receipt/FIFO proof с уже готовым Materials path. UI adapters только свои native values/row identity; предшествующий денежный результат + одна новая дельта, SQL +0. WPF 9 inputs, 220→318, tamper/conflict/reject/unknown/own Undo; Summary post-ACK ещё закрыт.

<a id="s01-accept-a1090"></a>

- [ ] **№A1090 Financial Capture estimateCells: один batch MAIN/ДС/этап (№17.2) - CODE READY, live two-client acceptance NOT RUN.** Штатный EstimateCellIdentitySql с native agreement/base/parent/act-line predicates и unlocked check упакован с полным graph SQL общим helper A1088. 2→1 trips, ни одного SELECT/guard не удалено; SummaryLink, write/Undo/CAS unchanged.


<a id="s01-accept-a1092"></a>

- [ ] **№A1092 Спецификация: готовые кандидаты для неоднозначных строк (№13/17.2) - CODE READY, live two-client acceptance NOT RUN.** В одном Build exact group, source-key и Excel key/ordinal уже подготовлены. MappingCandidates использует группу текущего плана: 16×482=7712 повторных вычислений имени/ключа КП и 16 построений Excel key set→0. Locked/used IDs и повторная сверка файла/SHA/owner/SQL перед записью сохранены; новый compare получает свой индекс. Никакого межвладельческого cache.


<a id="s01-accept-a1094"></a>

- [ ] **№A1094 Ctrl+V: полная plain+formula mix с точным native source (№15) - CODE READY, live two-client acceptance NOT RUN.** Прежний bit-exact native ReadPositionCurrent pass сохраняет компактное подтверждение обычных семей у formula-containing opening (≤1 bit на позицию, no raw copy), точный child count/owner/native parent/roundtrip/row instance. Common stamp checker для обеих семей, one native append/receipt/Undo/Redo; 0 новых SQL. Same/cross KP × root/component formula, loss of bit/foreign nonce/changed source rejects; raw mixed/replacement по-прежнему закрыты.

Windows-проверка общего пакета A1089–A1094 на изолированной копии main `834c42c4c382a175a75e8433d036ac973274b919`: Release 0 ошибок/486 предупреждений (20.54 с); xUnit 152/152 PASS (494 ms, 0 skipped); WPF 4/4 PASS: Сводная warm forward 2 и 9 tickets + обе unknown, обратная ветвь; Материалы 2/3/9 и оба направления; КС 2500; `--ks-requisites-spacing-check` PASS, реальный prepare exact signer и own inverse с модельным terminal witness, isolated scratch. Native budget 2–128 by code; 9 actual WPF. +233/−105 source lines без тестов/docs; git diff --check PASS. Без БД в этих проверках, версия и релиз отдельно.

<a id="s01-accept-a1095"></a>

- [ ] **№A1095 Сводная: независимая правка при частичном или полном ACK (№11/16) - CODE READY, live two-client acceptance NOT RUN.** Тот же WarmPaintPrefix/ExactInputReceipt и lease собственного reader, что в Материалах. Mixed ACK-head/pending-tail, полностью подтверждённая 2–9 серия при own parked readback: exact prepared image, родной checkpoint, все receipts/tokens, следующий native price получает один ticket и дельту. 0 дополнительных SQL, чужая epoch/подмена receipt/snapshot не отменяют reader. WPF totals 94→136 и 318→360, success/reject/unknown/own Undo.

<a id="s01-accept-a1096"></a>

- [ ] **№A1096 ReadSummaryPlanBasis: linked identity+graph одним batch (№17.2) - CODE READY, live two-client acceptance NOT RUN.** Для холодного физического этапа/ДС Сводной 2→1 SQL roundtrips, Все 18 полей старого identity (включая 3 отдельных реквизита родителя/основания) и целый native graph прежние; epoch отсекается до graph и при decode. При captured graph только отдельная linked identity (1→1) и тот же graph; write/Undo/CAS/journal отдельно.


<a id="s01-accept-a1098"></a>

- [ ] **№A1098 КП Ctrl+D: полная обычная + полная формульная семья (№15) - CODE READY, live two-client acceptance NOT RUN.** Прежний NeedsNativeFamilyProof и exact plain stamp A1094 для Ctrl+V переиспользуются в live Ctrl+D с native before/after доноров и последнего якоря. Ordinary+formula (root/component), несмежные/разные sections, one typed receipt and own Undo/Redo; raw/partial/foreign reject. SQL/DML/cache/receipt unchanged.

<a id="s01-accept-a1099"></a>

- [ ] **№A1099 BUG 8622: точная диагностика target до допуска записи - CODE READY, live two-client acceptance NOT RUN.** При исключении именно folder Read(locked:false) до формы и _emptyKpPending, на exact owner/route/cursor/epoch ошибка может прочитать metadata status существующим schema/index probe. После await тот же owner обязателен. Только безопасные server/database name и Ready / missing reviewed seek / unknown, не connection string. На успехе или post-admission/unknown COMMIT никаких новых запросов/retries/DDL. Existing DEMO schema still pending user target.

Windows-проверка общего пакета A1095–A1099 на изолированной копии main `278ccc4b8352b3d295795b6be134c64c76e6b90d`: Release 0 ошибок/486 предупреждений (20.37 с), адресные xUnit 118/118 PASS (244 ms). WPF materials PASS (15 сценариев including resumed/mixed), KS PASS (2500 строк). Первичный Summary тест ошибочно после serverConflict (правильно отозванный AcceptedCellTab) сбрасывал flag и ожидал возрождения прежней вкладки. Исправлен только тест: отдельный conflict fixture с проверкой физического отзыва/сохранности reader+квитанций и отказа после сброса flag; позитивные fresh fixtures сохраняют exact owner. App.Checks incremental 0 ошибок/16 предупреждений (1.65 с); Summary 15/15 PASS, включая полный ACK 2/2 и 9/9, mixed 1/2 и 2/9, unknown/reject/own Undo; conflict no new SQL/lease resurrection. WPF в итоге 3/3, без повторного полного прогона и изменений production. +141/−43 source lines без тестов/docs; git diff --check PASS. Рабочая БД/версия/релиз не затронуты.


<a id="s01-accept-a1101"></a>

- [ ] **№A1101 Справочник: неиспользуемый catalog entry из того же native basis (№10) - CODE READY, live two-client acceptance NOT RUN.** CatalogOwnedHistoryAsync при exact same cursor/nonce и полной rename native membership Uses==0 подтверждает ID/name/unit и обе цены 0. Не нужен повторный точечный ReadCatalogPage (1 SQL→0). При цене/used rows/другом checkpoint/missing proof/picker прежний путь; ReadPriceHistory, permissions и terminal guards отдельные.



Windows-проверка общего пакета A1100–A1103 на изолированной копии main `50e19e8643af3a399aed63fcf3562c637303b603`: Release 0 ошибок/486 предупреждений (20.46 с); xUnit 78/78 PASS (238 ms, 0 skipped); WPF 3/3 без БД: `--ks-opening-grid-check` (2601 canonical rows/viewport+4/selection/cursor/cancel), `--scoped-enter-check ks` (2500, held SQL/readback и чужой postimage), `--estimate-frame-reopen-check` (clip/group/labels, не полная cold КП WPF-приёмка). Cold KP счётчик 2503→3 проверен профильным xUnit. +121/−51 source lines без тестов/docs; git diff --check PASS.

№17.1 отдельно повторно подтверждён blocker: Materials raw area_manual/terms отсутствуют, early callback до act_links/tags, sparse ACK теряет exact evidence неизменной B; ни одна денежная политика не изменена. №11 mixed Итоги→КП отсутствует общий image и receipt window: article-only ProvesCellWrites не допускает Position и наоборот, отдельный readback не заменяет common proof. №15 temporary color sort не превращён в запись без explicit native permutation+postjournal dependencies/own inverse. Рабочая БД/версия/релиз не затронуты.

<a id="s01-accept-a1104"></a>

- [ ] **№A1104 Тёплые Итоги из готового accepted header КП (№11/16) - CODE READY, live two-client acceptance NOT RUN.** Own admitted PNR/transport/%-SMR в КП→точно опубликованные OwnedTotals.Original/Data того же owner/cursor: common FromArticles header и 7 существующих rows, сохраняются закупочные суммы/NoCost. При полном preimage не нужен Summary snapshot/полная O(N) проекция; другой ID/version/native FLOAT/locked/ошибка — прежний fallback. Не открывает mixed article+position writer/readback.

<a id="s01-accept-a1105"></a>

- [ ] **№A1105 Повторный импорт с сохранением ручного обоснования (№03/R45) - CODE READY, live two-client acceptance NOT RUN.** Изолированная existing imported ordinary row с непустым manually changed `positions.basis`; исходная колонка Excel точно совпадает с canonical `extra_json.basis` + source name/ordinal/imported qty. AttestKeptRows сохраняет прочие физические проверки; existing row не записывается, append/Undo только new IDs, preview объясняет сохранение. Families/empty/unknown/other Extra/price/qty change закрыты; SQL +0.



Windows-проверка общего пакета A1104–A1107 на изолированной копии main `ce43773129868db1328843d2a628dc444ff9b37c`: Release 0 ошибок/486 предупреждений (19.93 с), адресные xUnit 62/62 PASS (175 ms, 0 skipped); WPF 4/4: Totals Enter (ПНР 13, тёплый итог 127 до SQL), prewarm Summary 2601→20 / selection+rollback & Materials 10/324 +5, KS Enter 2500/KS opening 2601+4/selection/cancel. +204/−78 source lines без тестов/docs; git diff --check PASS. Без БД в этих проверках. Mixed writer/readback Итоги→КП не открыт; 17.1 late getters не являются активным денежным путём, не добавляли SQL-поля без полного end-to-end. Версия/релиз не затронуты.

<a id="s01-accept-a1108"></a>

- [ ] **№A1108 Точная цена редактора и native no-op во всех трёх представлениях (№17.1 partial) - CODE READY, live two-client acceptance NOT RUN.** При exact confirmed ordinary sale cell/owner/epoch обе cost-вкладки используют общий SqlScopedNumericCell.InputText + SamePlainLiteral, как КП. При SQL 2.67500049 F2 открывает exact значение; неизменённый Enter 0 записей, явное 2.675 отправляет exact before/desired FLOAT и проверяемый собственный inverse. Дополнительного SQL/новых прав нет, display price/row amount/contract rounding не изменены; чужой cursor fallback. Сквозная native row amount policy ещё не активирована.


<a id="s01-accept-a1110"></a>

- [ ] **№A1110 Обычный drag внутри раздела: план и fingerprint вне UI (№13/15) - CODE READY, live two-client acceptance NOT RUN.** Same snapshot, display pure placement + native order intent строятся одним worker, source tree passes 4→3/provisional preview 2→1; дублирующий MatchesDisplayedTree на тех же (ID,parent) устранён. До FIFO проверяются frozen owner, оба cursor, selection/layout/reselect; fresh SQL membership/CAS/terminal/receipt/Undo сохранены. No changed order semantics; exact refusal.


Windows-проверка общего пакета A1108–A1111 на изолированной копии main `018bdc1e655deee4586cc330050fc4de09de03fc`: Release 0 ошибок/486 предупреждений (20.01 s); xUnit 52/54 PASS (209 ms, 0 skipped); два source assertions `EstimateDocumentActionsSourceTests.ScopedContractDiscountUsesOneOwnedSnapshotFifoAndReadback` (:350) и `.DocumentActionsDoNotDuplicateRefreshOrContractCardTools` (:204) проверяют unchanged base файлы MainWindow.xaml.cs/EstimateView.xaml.cs, новый diff test в другом методе. WPF 3/3 без БД: MaterialsGrid и SummaryGrid exact native price, unchanged Enter, retired owner, deliberate precision change and own inverse; прежние FIFO и KS 2500 PASS. Нет отдельного существующего KP drag WPF switch; 2500-row drag proof проверен адресным xUnit, не выдаём за live WPF move acceptance. +139/−30 source lines без тестов/docs; git diff --check PASS. Рабочая БД/версия/релиз не затронуты. Сквозная смена row amounts 17.1 ещё требует общего raw frame до first displayReady и same proof A/B через ACK/Undo.



<a id="s01-accept-a1114"></a>

- [ ] **№A1114 Межсекционный перенос: один native план для команды и display (№15/11) - CODE READY, live two-client acceptance NOT RUN.** Bounded native original строит PlacePositions один раз вместо пробного graph + writer + display (3→1); общая projection проверяет exact membership/ownership и показывает то же placement до SQL. Frozen owner/cursors/selection reset + fresh CAS/receipt/Undo сохранены (2→1 selection check). Тест 2500 строк: прежний и новый fingerprint/порядок/child-parent, отказ missing native member/unknown receipt. Суммы помечены pending до сверки.

<a id="s01-accept-a1115"></a>

- [ ] **№A1115 КС-2: без повторной отказавшей signature-проверки (№13/14) - CODE READY, live two-client acceptance NOT RUN.** FromProjection с полным legal/native scope вызывается единожды. При SqlWriteDependencyException нет повторного идентичного чтения в том же Snapshot (2→1). Separate CaptureLinkedDeletionEvidence по другим флагам сохранён; нет новых допусков подписи/удаления. Source regression, не live SQL trace.


Windows-проверка общего пакета A1112–A1116 на exact base `5c3af49f16aff5aca949a93ade8906b100922c5b`: Release 20.71 с, 486 предупреждений/0 ошибок; после уточнения устаревших source assertions (captured owner/worker/receipt preserved) и detached search fixture (положительный case mounted, отрицательный late command retained), инкрементальные test-only сборки. Адресные xUnit 115/115 PASS, 321 ms, 0 skipped; WPF 4/4: grid-unification (48/2601, exact selection/rebind и shared clear), KS opening, Materials Enter, KS Enter. Код +141/−66 без тестов/docs, git diff --check PASS. Без БД в этом проходе. Mixed PNR→qty ещё закрыт: OpeningClientInputs не отдаёт ClientBasis, ReadNextCore повторяет WPF window, native B+formula не входит в financial root readback; existing SqlOwnedFinancialCells читает оригиналы отдельно. Нужна единая полная связка, не открыт частичный допуск. №17.1 native row amount всё ещё открыта; рабочая БД, версия и релиз не изменены.

<a id="s01-accept-a1117"></a>

- [ ] **№A1117 Итоги ПНР → КП qty → Итоги: одна смешанная пара (№11/16/17.2–4) - CODE READY, dedicated private SQL/WPF scenario.** Standalone ordinary KP `sum`, explicit round_rows=true, same warm owner/cursor. Two actual independent FIFO inputs: accepted FromArticles PNR postimage + WithRootQuantity existing canonical row projection, display A+B before physical SQL writer, no new queue or document-level lock. First opening canonical contributions collect ClientBasis and common indexed financial amounts (0 extra SQL/duplicate multiplication); terminal exact two receipt window with no foreign/silent/fenced/third operation, fresh own PNR and qty+formula/native rights in same Snapshot, common LiteralDisplayRow.WithTotals. Journal windows 2→1, no second full finance bootstrap; terminal OwnedTotals consumed by reference on return. Own direct PNR inverse after B: exact plain authority is read/reused in the same Snapshot rather than treating extended SMR mode identity as its owner; MatchesIndependentArticle + exact pending operation ID, mode permission unchanged, possible additional distinct owner SELECT only for this inverse, no replay. Other modes, cold/foreign, repeats, new mixed pairs after publication (no advanced opening basis), complex/linked/unknown remain outside proof.

<a id="s01-accept-a1118"></a>

- [ ] **№A1118 КС-2: точный native quantity editor (№17.1 partial/11) - CODE READY, live two-client acceptance NOT RUN.** Ordinary admitted literal uses common SqlScopedNumericCell.DisplayEvidence + SamePlainLiteral, exact row lease, F2 2.67500049, unchanged Enter 0 SQL tickets, intentional 2,675 sends 1 exact before/desired FLOAT. Reciprocal precision and own inverse verified. Exponent expands only if roundtrip native bits match; signed/linked/formulas/price read-only and old rules unchanged. Row amount/contract rounding №17.1 not activated.

Windows-проверка общего пакета A1117–A1118 на exact base `c0f037c06bb3a5bc01ffb1d9c563abb59f6b597f`: первоначальная общая Release 20.93 с (488 предупреждений и одна ошибка nullable только в новом test harness, production compiled). После test-only fixture/source assertions и обнаруженного реальным SQL/WPF ложного конфликта PNR inverse одна корректирующая App+Checks сборка 13.21 с, 138 предупреждений/0 ошибок; Core.Tests incremental 5.45 с, 328/0. Отдельная Pilot.E2E проверочная цель (не входит в slnx) 4.98 с/2 warnings/0 errors. Final xUnit 56/56 (215 ms, 0 skipped); WPF без БД KS, Totals, КП 3/3 (3.768/3.270/2.786 с). Fresh LocalDB `strict-pnr-quantity-v1`, actual WPF+SQL confirm 25.130 с end-to-end: 2500 ordinary rows, 87500→87513→87548 до первого SQL ACK, реальная FIFO A/B, обратная навигация, две точные собственные квитанции, same sparse terminal frame переиспользован, обе кнопки Undo проверены через actual reversed receipt, redo history и четыре durable own journal rows с native restore. Actual conflict/refuse 9.791 с: другой реальный client wins PNR A, независимая B остаётся сохранённой со своей receipt; B own inverse не меняет чужую PNR, peer own inverse возвращает native PNR=0 qty=2. 2/2 private SQL/WPF; это узкое доказательство, не полная двухклиентская приёмка. Первая fresh fixture с неподдерживаемой form отказала до записи (exact guard не ослаблен); предыдущие native-confirmed Undo не повторяли. Код +425/−49 без тестов/docs; git diff --check PASS. Это адресная synthetic SQL/WPF проверка, не общая live speed/2-client acceptance. Версия и релиз не изменены, существующая DEMO не затронута.

<a id="s01-accept-a1119"></a>

- [ ] **№A1119 · №17.3 · повторный показ Итогов для одной принятой пары ПНР→количество · CODE READY 24.12.2026.** База 26a7a4e0d, продолжение №A1117. В EstimateView.AcceptedMoney.ShowAcceptedMoneyAsync при двух завершённых показах одного ввода подготовка Сводной 2→1 по коду. AcceptedMoneyImage.ProjectSummary объединяет скидку, обычный ввод и смешанную пару через Summary, TryUpdateSnapshot для того же источника и резервный PrepareSnapshot. Результат остаётся только в SummaryAmounts текущего AcceptedCellTab. Перед сохранением и показом проверяются Current, TotalsCurrent, OwnsPnrPublication и DocumentTotals. Новый ввод создаёт новый объект. FIFO, TryReadPnrQuantity, транзакции, квитанции и собственная инверсия без изменений.
  Проверено одной сборкой GmcSmeta.slnx Release (0 ошибок, 476 предупреждений). 122/123 xUnit, включая проверку маршрута OwnPnrQuantityWindowTests и числовой паритет SummaryContractPreviewTests. Старый ScopedEstimateTabDraftSourceTests:39 требует пробел в `share: Capture`, в базе EstimateView.CostSummary.Aggregates.cs:389 уже `share:Capture`. Context7 без отдельного индекса .NET 10, дополнительно [Microsoft Task.Run](https://learn.microsoft.com/dotnet/api/system.threading.tasks.task.run?view=net-10.0). На приёмке проверить до ACK повторный возврат КП↔Итоги, новый ввод, смену владельца, конфликт и свою отмену на 2500+ строках. Живые SQL/WPF, два клиента, замер и полный прогон не проводились.

<a id="s01-accept-a1120"></a>

- [ ] **№A1120 · №11 · 24.12.2026 · CODE READY для двух независимых количеств или транспорта → ПНР в одной вкладке.** База 81876b2d7, [исходный отказ №785](S1_ACCEPT_662.md#s01-accept-785). QueueCompanyQuantity резервирует разные позиции до фоновой подготовки, EnqueueScopedBurstInput и CollectScopedCellReceiptsAsync общие для четырёх вкладок. КП сохраняет SqlEstimateIdentityCommand и проверку ReadReceiptValues, Материалы и Сводная — CreateDirectCompanyQuantity и Advance только по своей квитанции, проверку цепочки и конечного графа. Итоги сохраняют SqlTotalsArticleCommand для независимых статей без стадий. При отмене соседнего редактора КП сохраняется актуальная ревизия. SQL и версия приложения без изменений.
  Контроль на разрешённой базе S01 через временный DemoInputProbe, ДЕМО-КП-2, 2500 позиций. После Enter сначала попытка повторно открыть ту же ячейку (отказ во всех четырёх случаях), затем ввод во второй до завершения первой записи. КП, Материалы, Сводная: 113 и 114, 4→5 и 4,25→6. Итоги: транспорт 2500→2501, ПНР пусто→13. Первое открытие второго редактора от возврата Enter с учётом попытки пересечения 40/15/61/32 мс соответственно. Обе записи подтверждены, обе свои отмены в каждом сценарии, исходные значения проверены повторным открытием в четырёх отдельных процессах. В промежуточной сборке после отклонённой сверки КП вернули 5→4 отдельной правкой. Полное подтверждение пары в Материалах/Сводной по-прежнему занимает 4,5/4,3 с в фоне.
  Сборка Release 0 ошибок, 465 предупреждений. 162/165 адресных xUnit, включая новый тест цепочки. На исходниках 81876b2d7 воспроизведены те же три сбоя проверок текста: SqlMaterialsPlannedPurchaseTests:237, CostTabIdentityPreviewSourceTests:80, VisibleTotalsTransportHistoryTests:36. Два клиента, разрыв связи, другие поля, межвкладочный ввод и полный прогон отдельно.

<a id="s01-accept-a1121"></a>

- [ ] **№A1121 · P1 · R41.21/R41.22 · прежний №07 · 24.12.2026 · CODE READY · Ожидает приёмки.**
  Реализация и сверенный main — [eb1050e](https://github.com/xBonkx/CsharpGMC/commit/eb1050e3261a26cbbd0f41304caad095df1d0aa8). [История компании](https://github.com/xBonkx/CsharpGMC/blob/5badfd7698800e3e84d62b94a0dd390656aa4622/docs/S1_HISTORY_40.md#r41-21) · [история формы](https://github.com/xBonkx/CsharpGMC/blob/5badfd7698800e3e84d62b94a0dd390656aa4622/docs/S1_HISTORY_40.md#r41-22).
  По исходникам AgreementCardView передаёт четыре реквизита в SqlAgreementCompanyCommand, свойства приложения и ДС используют SqlContractHeaderCommand. Обе записи сверяют комплект через ReadFamily. Проверены связи карточки и указателя. По поручению владельца сборка, xUnit, SQL и WPF не запускались. Общие проверки [№301, 303, 305–309](S1_CHECKS.md) включают сверку схемы, два клиента, конфликты, очередь, отмену и обрыв связи.
  Проверить выбор подрядчика, подстановку трёх реквизитов и отмену до точного NULL. При этом компания КП, НДС и цены остаются прежними. Изменить форму поочерёдно у приложения и связанного ДС. Убедиться, что другая строка не меняется. Между открытием и сохранением изменить соседнюю форму, состав ДС, справочник либо подписать акт вторым клиентом. Ожидается отказ без частичной записи. Проверить восстановление по квитанции без второго UPDATE.
  Нужны штатные индексы и включённые fixture32_agreement_company и fixture32_contract_header. Обновление существующей БД не запускалось. Сборка, SQL и WPF не проверены.

Предыдущее состояние на момент разработки №07
Довести редактирование юридических реквизитов: организацию и форму связанных документов. Для связанной формы нужна проверка всего комплекта, не только текущего КП. [R41](S1_REMAINING_STEPS_20261214.md#s01-queue-r41) Адрес заказчика одиночного неподписанного MAIN готов лишь при отдельном opt-in fixture32_agreement_customer_address и доказанных индексах; стандартная схема read-only; общая организация и связанные формы остаются. [№873](S1_ACCEPT_662.md#s01-accept-873). Организация подписанта заказчика cust_org готова при двух отдельным образом доказанных optional допусках; подрядчик company_id, связанные формы и штатная схема остаются. [№A1005](S1_ACCEPT_A1000.md#s01-accept-a1005). Должность и ФИО подписанта заказчика используют общий legal signer writer с организацией; исправлен допуск enabled signer-kind в том же SQL shape. Обычная схема, связанная форма и компания остаются. [№A1011](S1_ACCEPT_A1000.md#s01-accept-a1011). Legacy LegalCompany_Changed меняет company и 3 поля подписанта, исходный native NULL нормализуется; linked scope не содержит originals company/form всех участников. Не открывать без exact complete witness+inverse. KS requisites raw signer совпадает с AgreementCard: ordinal dirty/save, не обрезать trailing spaces и не менять соседнее поле [№A1093](S1_COMPLETED.md#s01-accept-a1093).

<a id="s01-accept-a1122"></a>

- [ ] **№A1122 · R27 · №04 · 24.12.2026 · CODE READY · Ожидает приёмки.**
  Материалы → Одинаковые вместе. В обычном незаблокированном КП без фильтров выделить 2+ полные группы без закупок (по 2+ корня, до 32 суммарно), выбрать известного поставщика. Проверить одну запись и общую отмену, сохранность соседних групп, отказ при новом имени, 33 позициях и изменении состава вторым клиентом. Сборка App Release и 5 адресных тестов прошли. Живые SQL/WPF не запускались.

<a id="s01-accept-a1123"></a>

- [ ] **№A1123 · R27 · весь прежний №04 · 24.12.2026 · CODE READY · Ожидает приёмки.**
  Назначение поставщика в Материалах и Сводной. Критерии — группы под фильтром, смешанные группы, наборы свыше 32 позиций, новое имя для нескольких объединённых групп и остальные случаи режима «По поставщику». Для существующей закупки нужна проверка отсутствия связанного этапа или факта в момент записи. Для нового имени проверить создание или повторное использование карточки и сохранение её идентификатора при повторе. [R27](S1_REMAINING_STEPS_20261214.md#s01-queue-r27).
  По решению владельца отмена оставляет карточку поставщика, как для одной строки. Проверить на изолированном стенде обе вкладки, полные группы под фильтром и отказ при неполном составе, «По поставщику», известное и новое имя, смешанный выбор свыше 32, одну отмену/повтор, изменение состава, появление этапа или факта вторым клиентом. Сверить закупки, справочник, журнал и соседние строки.
  Проверенный main ea433aa23fd199dd9907971aaa9d530a25ab0784, реализация 4662961c213b59a3ab2debc433f8773554fb897b, ранее A1122 и №998. [Критерии и общие методы](S1_REMAINING_STEPS_20261214.md#s01-queue-r27). Сборка Release Core, App и App.Checks, 42/42 адресных xUnit и 2/2 проверки проекций без окон. Живые SQL/WPF, два клиента и нагрузка не выполнены, отдельная кампания приёмки на стенде. Полный прогон только при выпуске. Версия v1.35.31, без публикации.

<a id="s01-accept-a1124"></a>

- [ ] **№A1124 · №03 · Повторный импорт и сохранение ручных цен/примечания · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Новый раздел добавляется при однозначном mapping ранее импортированной обычной строки с ReferenceOnlyPriceNoteDifference. Исходная строка не входит в DML/inverse; native provenance, digest, quantity, NULL и источник сохраняются. Проверить собственный Undo/Redo добавленных ID, peer, signed, дубликат и реальную правку qty; mixed qty+append не включён.

<a id="s01-accept-a1125"></a>

- [ ] **№A1125 · №04 · Плановый XLSX существующей закупки без факта · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Одна или несколько ordinary строк с exact procurement ID и SQL cost_price IS NULL; возможна смесь с отсутствующей закупкой. Book owner stamp включает доказанные ID, повторное создание/замена отвергает книгу. Общие parser/PreparedMoneyRows/CreateCellsCore/ReadSummaryPlanClearFacts, собственный Undo; факт 0 не считается NULL. Mixed sale+plan, linked/stage и превышение бюджета остаются.

<a id="s01-accept-a1126"></a>

- [ ] **№A1126 · №08 · История цены неиспользуемой позиции · 24.12.2026 · CODE READY, live acceptance NOT RUN.** В управлении справочником и в picker КП exact same-Snapshot COUNT_BIG(positions)=0 исключает весь запрос истории (1→0 SELECT с четырьмя таблицами), при использованных/изменившихся позициях прежняя точная проверка/история. Не расширяет допуск записи.

<a id="s01-accept-a1127"></a>

- [ ] **№A1127 · №09 · Один FIFO для цены A→B между вкладками · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Материалы/Сводная → тёплый КП, цена клиенту A и независимая literal цена B другой обычной корневой строки до ACK. Existing WarmEstimateSale и ContractCellSaveQueue, native exact qty/price, disjoint scope; свой Undo, unknown COMMIT не повторять. Проверить same-row conflict, formula, чужой scope, поздний ACK/отказ.


<a id="s01-accept-a1129"></a>

- [ ] **№A1129 · №15.1 · Общий exact SQL FLOAT редактор количества · 24.12.2026 · CODE READY, live acceptance NOT RUN.** КП/Материалы/Сводная: 2.67543249 при форматированном 2,675432 или 2,675 открывается в редакторе точным исходным literal через SqlScopedNumericCell.ExactEditorLiteral. Неизменённый Enter не пишет; намеренная правка через CAS/Undo, отказ при отличном native/checkpoint. Row/contract rounding false отдельно.

Общие проверки A1124–A1129: Windows-target Release App.Checks 150 предупреждений / 0 ошибок; Core.Tests 205/205 PASS, 0 пропусков. Windows UI/SQL и двухклиентская приёмка отдельно NOT RUN; рабочая БД, версия и релиз не менялись.

<a id="s01-accept-a1130"></a>

- [ ] **№A1130 · №02 · Перенос закупочной цены без смены поставщика · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Донор без supplier → отдельное обычное КП с известным штатным supplier и exact buy/plan, fact SQL NULL, без движения/связей. Legacy MakePreview не стирает supplier; существующий OwnedCommand и typed native receipt/Undo/Redo. Проверить пустую и заменяемую цену, собственный inverse, смену supplier/metadata/touch/ID. Разный ненулевой supplier и создание procurement остаются.

<a id="s01-accept-a1131"></a>

- [ ] **№A1131 · №03 · Новая обычная позиция в старом разделе при повторном импорте · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Отдельная уникальная ordinary строка в существующем корневом разделе, имеющийся точный catalog key; InsertAdditionsInTransaction/VerifyOrdinaryAdditionsSql + exact pinned section/order/position/audit/output и preserved sibling digest. Typed RootAppendV2 / ProveAppendedRoot удаляет только свой generated root, own Undo/Redo; не распространять на mixed qty+append, nested, новые ключи и другие rows. Проверить peer, подписанный, receipt/unknown и реальный SQL terminal после журнала.

<a id="s01-accept-a1132"></a>

- [ ] **№A1132 · №04 · Очистка плановой цены XLSX · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Blank ранее заполненной плановой цены → native NULL и ноль заданной цены отдельно; допускается один пакет с заполнением других строк, существующий parser/PreparedMoneyRows/receipt/Undo. Фактическая цена включая 0 запрещена, mixed sale+plan/linked/этапы отдельно.

<a id="s01-accept-a1133"></a>

- [ ] **№A1133 · №09/15.3 · ПНР Итогов → клиентская цена КП · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Одно ПНР и независимая literal цена клиенту в тёплом обычном КП, возврат к Итогам до ACK. Existing AcceptedMoneyImage/FIFO, exact two own receipts ProvesPnrRootWrites и общий qty/price sparse readback. Проверить peer, отказ/unknown, собственный Undo, смену вкладки. Живая скорость отдельно.



Общие проверки A1130–A1135: общая Windows-target Release App.Checks 142 предупреждения / 0 ошибок после устранения CS0136 (имя локальной reviewTargets); Core.Tests 223/224 PASS, 0 пропусков. Один прежний source-сбой SpecificationUpdateEntrySourceTests.ScopedExcelHistoryRevalidatesItsExactOwnedStepBeforeFifoAndUsesCanonicalReadback с тем же assertion воспроизведён на src 84d96b0. Живая WPF/SQL, фактическое быстродействие и двухклиентская приёмка отдельно NOT RUN. Рабочая БД, версия и релиз не менялись.

<a id="s01-accept-a1136"></a>

- [ ] **№A1136 · №02 · Перенос цены с заменой целевой формулы числом · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Обычные КП, доказанная локальная arithmetic native formula/value, явное подтверждение замены. Общий SqlFormulaKeyEvidence.Patch и existing OwnedCommand; один receipt цены и logical key, остальные ключи сохраняются. Собственный Undo восстанавливает исходное сырьё при exact postimage, сохраняет независимый чужой ключ; Redo/terminal proof. Проверить stale expression, NULL, signed/linked и dirty procurement.

<a id="s01-accept-a1137"></a>

- [ ] **№A1137 · №03 · Пакет новых корней в существующем разделе · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Несколько уникальных обычных новых корней одного существующего раздела с точными catalog keys; existing RootAppendV2/InsertAdditionsInTransaction, native ordered OUTPUT и set-only digest, одна квитанция и один атомарный typed Undo/Redo без изменения siblings. Проверить SQL native ID/order/receipt/audit и foreign incoming refs. Нет произвольного порога 32.

<a id="s01-accept-a1138"></a>

- [ ] **№A1138 · №04 · Плановый XLSX до 2048 строк · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Существующий MaxRows=2048 вместо несвязанного sparse-note limit 256; existing CreateCellsCore, XML HOLDLOCK procurement range, full after-journal native proof, one bulk DML и Undo/Redo Restore по 500. Sale/transport лимит не меняется. Проверить 2048, последнее changed ID/факт 0/partial receipt; >2048 и mixed остаются.

<a id="s01-accept-a1139"></a>

- [ ] **№A1139 · №05 · Удаление нерасценённой доппозиции с объёмом · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Положительный native qty и exact +0 цена, ordinary оплачиваемая основа или приватный плоский пакет; общий IsPrivateRemovalPrice/PayableIndex/KsFinancialPolicy/DeleteExtraLineCore, итог/материалы неизменны, terminal exact membership/requisites. Старый штатный маршрут не предусматривал Undo; предупреждение «Удаление нельзя отменить» остаётся. Другие связи/распределения/подписи/last sole positive-zero отказ.

<a id="s01-accept-a1140"></a>

- [ ] **№A1140 · №09/15.3 · КП количество → ПНР Итогов · 24.12.2026 · CODE READY, live acceptance NOT RUN.** При точном owner/opening checkpoint ordinary qty accepted image и независимая ПНР в тёплых Итогах до первого ACK, общий FIFO/AcceptedMoneyImage, exact two own receipts in actual order, existing mixed sparse reader. Отказ/unknown, peer, возврат, own Undo; другие статьи/sale→ПНР/longer/cold отдельно.


Общие проверки A1136–A1141: Windows-target Release App.Checks 142 предупреждения / 0 ошибок после устранения CS0136 (nativeKinds); Core.Tests 308/310 PASS, 0 пропусков. Source assertion ExcelImportSqlSafetyTests уточнён по размеру новой root/section-карты, проверяет лимит до GetString и точное число ID; проходит. Два старых source-сбоя SpecificationUpdateEntrySourceTests.ScopedExcelHistoryRevalidatesItsExactOwnedStepBeforeFifoAndUsesCanonicalReadback и VisibleTotalsTransportSubmitTests.VerifiedParentCanPaintTheSameTotalsReadWithoutASecondSqlFetch воспроизведены на src 7457526. Живая WPF/SQL и двухклиентская приёмка отдельно NOT RUN. Рабочая БД, версия и релиз не менялись.

<a id="s01-accept-a1142"></a>

- [ ] **№A1142 · №02 · Перенос native дробной цены как показано в прежнем маршруте · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Например =1/3 raw 0.3333333333333333, preview 0.333333. Штатный MakePreview/Money.FromDouble подтверждает показ; existing OwnedCommand записывает точно reviewed number, raw donor witness остаётся побитным для locked ReadCurrent/receipt/inverse. Проверить другое видимое число, скрытый native 1 ULP, формула и собственный Undo. Supplier creation/change остаётся blocked actual native postimage.

<a id="s01-accept-a1143"></a>

- [ ] **№A1143 · №03 · Новые обычные корни в нескольких старых разделах · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordered ExistingTargets IDs + next native rank, immutable hashed spec, existing packed boundaries, MERGE OUTPUT + audit/receipt, one set-only DELETE/Undo/Redo. Exact existing catalog keys и unchanged siblings. Single-root wire сохраняется; проверить независимые section orders, signed/peer/links/unknown, повторный импорт и actual SQL terminal. New catalog/mixed/nested отдельно.

<a id="s01-accept-a1144"></a>

- [ ] **№A1144 · №05 · Последняя нерасценённая доппозиция с объёмом · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Единственная private строка flat KP/act, сохранённый положительный qty и exact native +0, ручной положительный итог и нулевые материалы, whole native Lines=1, selected ID, exact tag/metadata. RequireExactDeletionQuantity и IsExactZeroMaterialValue, terminal обе сущности отсутствуют, итоги не меняются. Legacy no Undo, подтверждение необратимости; signed/linked/shared/−0/tiny/aggregate mismatch отказ.

<a id="s01-accept-a1145"></a>

- [ ] **№A1145 · №09/15.3 · Цена КП → ПНР Итогов · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact ordinary sale root в тёплом КП → независимая ПНР в Итогах до первого ACK, common WarmTotalsRoot/WithPnr/AcceptedMoneyImage/FIFO, ordered two own receipts and sparse readback. При возврате точный собственный pending section amount (также qty→ПНР), не форматированный текст или Source. Не расширять uncertain/foreign/cold; отдельный Undo.

<a id="s01-accept-a1146"></a>

- [ ] **№A1146 · №13 · Сохранить порядок по показанным цветам раздела · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Отдельная явная команда сохраняет заранее вычисленную перестановку по immutable отображённым цветам ordinary полного flat unsigned раздела; это не автоматическая сортировка будущих цветов коллеги. Existing EstimateViewProjection/EstimateMovePreview/SqlScopedOrderWrite, one receipt, scope proof after journal и own Undo/Redo. Сортировка «По цвету» временная; child/m²/formulas/links/procurement/другой owner отказ.

<a id="s01-accept-a1147"></a>

- [ ] **№A1147 · №15.2 · Полное КП: общие строки таблицы и native identity · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary full same Snapshot all stage_src NULL: EstimateReader добавляет только catalog_item_id к своему positions result, общий SqlEstimateIdentityOriginal.ReadRow mapping переносит exact native NULL/qty/area/formulas/extra/name/unit. Один полный SELECT N строк вместо двух, 2500–10000 rows repeated transport removed. Owner/fixture/epoch/budget exact, linked/sparse/nonordinary fallback. Живой замер отдельно.

Общие проверки A1142–A1147: Windows-target Release App.Checks 150 предупреждений / 0 ошибок; Core.Tests 373/374 PASS, 0 пропусков. Исправлены only test fixture формульного native conversion, нумерация synthetic color section и native ScriptedReader; код совпадает с проверенной сборкой. Один прежний source-сбой SpecificationUpdateEntrySourceTests.ScopedExcelHistoryRevalidatesItsExactOwnedStepBeforeFifoAndUsesCanonicalReadback уже воспроизведён на предыдущем 89488a0 (тот же assertion); файл кода проверки не менялся. Живая WPF/SQL и двухклиентская приёмка отдельно NOT RUN. Рабочая БД, версия и релиз не менялись.

<a id="s01-accept-a1148"></a>

- [ ] **№A1148 · №03 · Новая номенклатура при повторном импорте в существующие разделы · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary roots в нескольких existing sections, новые catalog keys с exact missing-key/gap seek, общий PlanCatalogCreations/CatalogWitness/OUTPUT и VerifyCreatedCatalog после журнала. RootAppendV2 payload, retained audit binds native card IDs/rows; собственный Undo удаляет только generated rows, сохраняет общие catalog cards; Redo проверяет существующие карточки, не повторяет INSERT. Mixed new sections+roots, qty+append и nested/formula отдельно.

<a id="s01-accept-a1149"></a>

- [ ] **№A1149 · №05 · Удаление private доппозиции подраздела · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Один непосредственный подраздел, остаётся хотя бы одна строка, exact whole two-level native tree/owner/order/raw names, private selected membership/links/financial/header/tag/requisites, общий ProjectActSystems/NumberRows; own native terminal receipt. Legacy необратимое удаление с подтверждением, Undo не предусматривался. Shared, signed, allocations, formulas и более глубокие/междочерние/last-child остаются.

<a id="s01-accept-a1150"></a>

- [ ] **№A1150 · №09/15.3 · Транспорт клиенту ↔ цена/количество КП · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Четыре пары обоих направлений обычного sum КП, shared TryFindMixedRootArticle (PNR/TransportAmount), WarmTotalsRoot/ArticlePrefix, один FIFO/AcceptedMoneyImage/ordered pair receipts, shared sparse root/header и own Undo. Проверить late ACK, отказ/unknown, peer, возврат, cold и другие поля.

<a id="s01-accept-a1151"></a>

- [ ] **№A1151 · №10 · Смена вида строки в Сводной КП с организацией · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary KP company, form KP/пустая, independent root без procurement/child/act/stage/movements; existing SqlEstimateIdentityCommand + shared DirectCompanyQuantity proof before/after/own inverse, native exact name/unit/qty/system/owner. View uses PreparedSummaryTextRows, ACK exact same-snapshot graph, fallback point readback. Не расширяет редактирование справочника организаций и сложные owners.

<a id="s01-accept-a1152"></a>

- [ ] **№A1152 · №13 · Сохранение порядка по цветам полных прямых семей · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary flat parent+direct components в одном разделе, no formulas/м²/procurement/fact/linked/movement/nested; existing frozen order by root color moves whole family, child color не отделяет строку. Async read-only selected section proof после menu open, button only exact view/cursor, reuse prepared intent; existing order receipt/after-journal and Undo/Redo. Flat route unchanged. Проверить peers/links/new child и late ACK.


Общие проверки A1148–A1153: Windows-target Release App.Checks 150 предупреждений / 0 ошибок после устранения двух ошибок интеграции C# (header.Field, this.field). Core.Tests 480/482 PASS, 0 пропусков. Source assertions MaterialsSnapshotProjectionSourceTests и CostTabIdentityPreviewSourceTests уточнены с сохранением first-paint/owner/readback fence, проходят. Два старых source-сбоя SpecificationUpdateEntrySourceTests.ScopedExcelHistoryRevalidatesItsExactOwnedStepBeforeFifoAndUsesCanonicalReadback и VisibleTotalsTransportSubmitTests.VerifiedParentCanPaintTheSameTotalsReadWithoutASecondSqlFetch воспроизведены на src ad4a610. Живая WPF/SQL и двухклиентская приёмка отдельно NOT RUN. Рабочая БД, версия и релиз не менялись.

<a id="s01-accept-a1154"></a>

- [ ] **№A1154 · №03 · Смешанный повторный импорт в новые и старые разделы · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary packet новых целых root sections и новых ordinary roots existing sections: one common #excel_rows MERGE/staging, native pinned target order, immutable typed ExcelMixedAppendV2 marker/map with distinct namespaces, combined native digest and audit. Existing/new catalog proof unchanged. Два existing guarded inverse shapes выполняются в одной транзакции с одной receipt/Undo/Redo; не split COMMIT. Verify exact terminal/siblings/peer/signature, new-section families/qty+append remain.

<a id="s01-accept-a1155"></a>

- [ ] **№A1155 · №05 · Одиночная доппозиция среди разных подразделов · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Private manual extra в direct child subtree, несколько direct subdivisions одного или разных корней; допускается одна выбранная строка, если её подраздел сохраняет native extra или ordinary root. Full ordered native tree, отдельный PayablePositionSystems ограничивает positions/peers/links; same financial/header/requisites and terminal. Legacy confirm irreversible, no Undo, пакет не разрешён. Last child и shared/linked/formulas/allocation отдельно.

<a id="s01-accept-a1156"></a>

- [ ] **№A1156 · №09/15.3 · Расход транспорта ↔ цена/количество КП · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary sum KP, transport_cost ↔ qty/price в двух направлениях. Клиентский итог не меняется от расхода; CostTotalsData.WithExpense и общий ExpenseLine/CostArticleProjection дают cost/margin. Existing generic strict ordered mixed receipt/FIFO/native readback and own inverse. Другие расходы/режимы/clear NULL и cold отдельно.

<a id="s01-accept-a1157"></a>

- [ ] **№A1157 · №10 · Переклассификация и точная предварительная сумма · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary Work↔Material при round_rows=true, 5×0.201: Work 1.00, Material 1.01 по текущей предметной политике. SummaryRowSale из FinalizeRow переиспользован в PreparedSummaryTextRows только при смене политики, иначе сохраняется уже вычисленное значение; contract Totals не изменяются. Проверить обе стороны и SQL readback.

<a id="s01-accept-a1158"></a>

- [ ] **№A1158 · №13 · Сохранение порядка по цветам с локальными формулами · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary roots и полные прямые component families с pure local арифметическими формулами: существующий CopyFormulaValuesMatch/NumberText grammar, exact local raw FLOAT binding, child qty/plan only. Frozen order, bounded raw map+native values before/after journal digest, no formula writes, existing order receipt/Undo. Refs, linked, area, procurement, nested denied; peer-safe local edit до tx не перезаписывается.

<a id="s01-accept-a1159"></a>

- [ ] **№A1159 · №15.2 · Полное КП с организацией: общий display/native identity · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Company-backed independent KP exact positive company ID совпадает native SqlSectionIdentity/DocRow same Snapshot owner/object/form/epoch. Existing DisplayRead decoder переиспользует already-read positions+catalog_id; 2 full SELECT→1, 2500–10000 rows repeated transport removed. Locked/linked/partial/stage/owner mismatch fallback. First screen SQL unchanged.

Общие проверки A1154–A1159: Windows-target Release App.Checks 150 предупреждений / 0 ошибок; Core.Tests 424/426 PASS, 0 пропусков. Два старых source-сбоя SpecificationUpdateEntrySourceTests.ScopedExcelHistoryRevalidatesItsExactOwnedStepBeforeFifoAndUsesCanonicalReadback и VisibleTotalsTransportSubmitTests.VerifiedParentCanPaintTheSameTotalsReadWithoutASecondSqlFetch уже подтверждены на предыдущем 080aba2 (те же assertions). Живая WPF/SQL и двухклиентская приёмка отдельно NOT RUN. Рабочая БД, версия и релиз не менялись.


<a id="s01-accept-a1160"></a>

- [ ] **№A1160 · №03 · Смешанное добавление новых разделов с прямыми комплектующими · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Существующий MixedAppendV2, единые stage MERGE, точная карта родителей (включая смещение мимо старых разделов), общий native graph и атомарный own Undo/Redo. В существующих разделах только ordinary roots; новые семьи в существующих разделах, qty+append, nested/formulas отдельно.

<a id="s01-accept-a1161"></a>

- [ ] **№A1161 · №05 · Удаление последней доппозиции подраздела · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Private child-row: ProjectActSections / IncludeSectionAncestors / NumberRows вычисляют точное исчезновение заголовков, native systems остаются. Единственная zero-material строка при неизменном positive manual total, native ordered tree proof; при отказе возврат строк и заголовков, штатное подтверждение необратимости. Mixed root+child, deeper, shared и monetary last отдельно.

<a id="s01-accept-a1162"></a>

- [ ] **№A1162 · №09/15.3 · Все пять расходов ↔ цена/количество КП · 24.12.2026 · CODE READY, live acceptance NOT RUN.** ПНР себест., транспорт, расходные, прочие и непредвиденные: common ExpenseLine, CostTotalsData.WithExpense, same FIFO/native ordered receipts и own inverse. Семь статей × literal qty/sale × два направления; клиентская сумма расходом не меняется. NULL/clear, другие режимы, longer/cold отдельно.

<a id="s01-accept-a1163"></a>

- [ ] **№A1163 · №10 · Сводная: имя и вид корня с прямыми комплектующими · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary company-free KP Form:"", 1–128 native direct children без procurement/act/movements/stage, общий ExcelReplacementFamily digest и incoming-range proof, точный shown checkpoint, прежний SaveCellCore/receipt/Undo; SummaryRowSale сохраняет компонентный закуп при переклассификации. Company/linked/deep/actual procurement отдельно.

<a id="s01-accept-a1164"></a>

- [ ] **№A1164 · №13 · Порядок по цветам КП с организацией · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary positive company ID + independent root/direct family или local arithmetic formulas, existing frozen displayed order, selected-section native proof before enable; shared company field и exclusive section structure, точные before/postjournal и собственный Undo/Redo. Временная сортировка не меняет БД; legal/linked/area/stage/procurement/nested отдельно.


Общие проверки A1160–A1165: Windows-target Release App.Checks 142 предупреждения / 0 ошибок; Core.Tests 498/501 PASS, 0 пропусков. Все три source-сбоя воспроизведены на исходном a96c69c: SpecificationUpdateEntrySourceTests.ScopedExcelHistoryRevalidatesItsExactOwnedStepBeforeFifoAndUsesCanonicalReadback; VisibleTotalsTransportSubmitTests.VerifiedParentCanPaintTheSameTotalsReadWithoutASecondSqlFetch; SqlScopedPurchasePriceTests.MaterialsSaleClearUsesTerminalProofEvenForStandaloneNoOpsAndInverse. После проверки восстановлен точный hash сборки. Live WPF/SQL, двухклиентская приёмка и скорость NOT RUN; рабочая БД не открывалась.


<a id="s01-accept-a1166"></a>

- [ ] **№A1166 · №03 · Новые полные семейства в существующих разделах · 24.12.2026 · CODE READY, live acceptance NOT RUN.** RootAppendV2 сохраняет полный новый root+direct children; общий stage root/child MERGE, exact source ordinals/catalog and native order/receipt. Mixed parent maps rebase both partitions. OwnPositionRemovalSql удаляет сначала свои children, затем проверяет incoming и свои roots; существующий раздел не удаляется. Qty+append и child-only к старому родителю, nested/formulas отдельно.

<a id="s01-accept-a1167"></a>

- [ ] **№A1167 · №05 · Удаление доппозиции среди смешанных корневых разделов и подразделов · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Один выбранный private extra в документе с ordinary root+direct child, общий ValidPayableHierarchy для UI/SQL, точный native order, membership, receipts; штатное подтверждение irreversible, ProjectActSections / ancestor/NumberRows unchanged. Deeper, root-only extras with unrelated child, shared/formula/allocations, last monetary отдельно.

<a id="s01-accept-a1168"></a>

- [ ] **№A1168 · №09/15.3 · Очистка расходов до NULL в общей очереди · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Все пять direct internal expense ↔ qty/sale в обоих направлениях, true SQL NULL ≠ zero, shared SqlTotalsArticlePolicy.Prepare and IsMixedRootPostimage; client amount NULL не допускается, no-op исключён. Прежние FIFO/AcceptedMoneyImage/own ordered receipts/Undo. 3+ mixed commands, cold, режимы СМР отдельно.

<a id="s01-accept-a1169"></a>

- [ ] **№A1169 · №10 · Сводная: смена вида family в КП с организацией · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary positive company KP Form empty/kp, exact native direct child IDs only in independent-company parent-absence, остальные existing company predicates retained; full native family digest + incoming proof, own inverse/ACK. Deep/linked/procurement, standalone Form kp отдельно.

<a id="s01-accept-a1170"></a>

- [ ] **№A1170 · №04 · Транспортные суммы XLSX КП с организацией · 24.12.2026 · CODE READY, live acceptance NOT RUN.** «Загрузить суммы транспорта» в independent company KP: CreateOwnedTransport / CompanyArticle eligibility, exact CompanyId legal owner, одна квитанция и Undo. Blank закуп=SQL NULL, blank клиент=0, note clear вместе с cost, explicit 0 distinct. Сложные формы и company position sale/mixed workbook отдельно.


Общие проверки A1166–A1171: Windows-target Release App.Checks 150 warnings / 0 errors; Core.Tests 637/643 PASS, 0 skipped. Все шесть source-сбоев воспроизведены на прежнем 1848325 (три из A1160–A1165 и ScopedSummaryFeedSourceTests.ExplicitSummaryRecoveryRetainsRevokedDisplayFloorAndRechecksBothObservations, SameSummaryCanRecoverOwnPriceHistoryOnlyAfterItsReadPublishes, SummaryPollingUsesSharedCheckpointAndNeverPublishesAnUnprovedDelta); восстановлен exact hash сборки. Live WPF/SQL, скорость и двухклиентская приёмка NOT RUN; рабочая БД не открывалась.


<a id="s01-accept-a1172"></a>

- [ ] **№A1172 · №03 · Повторный импорт новых комплектующих к существующему родителю · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Один exact matched parent в конце физического раздела, все прежние direct children подтверждены 1:1, новые уникальные unmatched leaves. Legacy PlanAddPosition next=max+1 без сдвига, typed SpecStep ChildParent, общий stage catalog/child MERGE, receipt/audit/ordinal digest. Undo удаляет только свои новые children common OwnChildRemovalSql, родитель/прежние children остаются. Non-tail, zero-child preimage, mixed qty/roots и nested/formulas отдельно.

<a id="s01-accept-a1173"></a>

- [ ] **№A1173 · №05 · Частные доппозиции с непричастным подразделом и глубоким деревом · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact native parent-before-child tree любой подтверждённой глубины; root-only с unrelated child, последний private zero-material при manual total. Общий ValidPayableHierarchy/ProjectActSystems/NumberRows/ancestor projection, удаляются только UI headers и выбранная строка, native systems сохраняются, confirmation irreversible. Cycle/orphan/order/ref/shared/formula/last paid nonzero исключены.

<a id="s01-accept-a1174"></a>

- [ ] **№A1174 · №09/15.3 · Фиксированная СМР ↔ цена/количество КП · 24.12.2026 · CODE READY, live acceptance NOT RUN.** В ordinary sum mode восемь direct articles с общим FIFO; фиксированная СМР ↔ независимые literal qty/sale в обоих направлениях, те же AcceptedMoneyImage/ordered receipts/native financial Snapshot/own inverse. Fixed sum unchanged by root literal, percent/pos/system, longer/cold отдельно.

<a id="s01-accept-a1175"></a>

- [ ] **№A1175 · №10 · Единица измерения корня с комплектующими · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary family root name/kind в standalone Form kp и unit во всех уже доказанных ordinary company/noncompany families. Exact c.company_id IS NULL/positive company, same owner/child digest/range protection, прежний SaveCellCore root unit+catalog_id, receipt/Undo, сохранены деньги и child fields. Deep/linked/procurement отдельно.

<a id="s01-accept-a1176"></a>

- [ ] **№A1176 · №13 · Ctrl+V смешанного пакета обычной строки с формульным семейством · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Обычный material leaf (literal или local formula) + complete direct family local arithmetic. Shared opening stamp count=0 for exact leaf, exact source publication/order/parents, existing FirstFormulaOriginal Verify/FreezeClipboardGraph, one generated receipt/Undo/Redo. Mixed live Ctrl+D, nested/partial/foreign refs/new catalog отдельно.


Общие проверки A1172–A1177: Windows-target Release App.Checks 150 warnings / 0 errors; Core.Tests 846/854 PASS, 0 skipped. Восемь прежних failures воспроизведены повторной сборкой исходного a002cba: шесть из A1166–A1171 и SqlSchema32NoteAdmissionTests.LogicalNumericGroupRequiresExplicitIdentityAndBoundsBeforeSql, FinancialCaptureRejectsOrdinaryTargetsBeforeNetwork. Возвращён точный hash проверенных исходников. Live WPF/SQL, скорость, двухклиентская приёмка NOT RUN; рабочая БД не открывалась.


<a id="s01-accept-a1178"></a>

- [ ] **№A1178 · №03 · Первые комплектующие существующей позиции в конце раздела · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact previously imported standalone parent with native HasChildren=false and empty unfiltered incoming child set, source provenance and rank next=MAX+1; прежний ChildParent stage/receipt/own child-only inverse, no new SQL. Старый root сохраняется; non-tail/mixed/qty+append/nested/formulas отдельно.

<a id="s01-accept-a1179"></a>

- [ ] **№A1179 · №05 · Удаление последней оплаченной private доппозиции с ручным итогом · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Unsigned flat/hierarchy, native positive qty+price и exact positive material sum; whole-act proof after zero materials, unchanged positive manual gross, СМР(sum)/transport/PNR unchanged, штатный KsFinancialPolicy пересчитывает VAT/Ks3Net. Existing receipt/readback/rollback, legacy irreversible confirmation. Tiny rounded-zero native price, signed/shared/linked/formula/allocations отдельно.

<a id="s01-accept-a1180"></a>

- [ ] **№A1180 · №09/15.3 · Процентная СМР: семь независимых статей ↔ qty/price · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary percent-mode KP; exact native percent/mode, canonical Totals.PercentSmr recalculates dependent СМР, seven independent PNR/transport client + five expenses ↔ literal root both directions, common AcceptedMoneyImage/ordered receipts/own inverse. Сам процент не меняется. Pos/systems, changing percent, cold and 3+ separately.

<a id="s01-accept-a1181"></a>

- [ ] **№A1181 · №10 · Редактирование корня с многоуровневыми комплектующими · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary company/noncompany Form empty/kp, name/kind/unit; exact descendants IDs+Parent+System from complete PlanComponents, existing full native ReplacementFamily / ExcelFamilyDigest and incoming absence, same root-only DML/receipt/Undo; component cost preserved. Procurement/act/stage/movements/m2 and bounds remain guarded.

<a id="s01-accept-a1182"></a>

- [ ] **№A1182 · №13 · Ctrl+D смешанного пакета обычной строки с формульным семейством · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Same/different sections, whole ordinary leaf plain/local formula + complete direct local-formula family; identical SourceFamily/ClipboardSource/CopyFrozen graph proof, source rows untouched, one receipt and own Undo. Duplicate HasMaterialFamilyShape removed. Flat formula-only packages, nested and linked separately.

<a id="s01-accept-a1183"></a>

- [ ] **№A1183 · №15.4 · Сверка примечания КП с компанией · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Existing positive company note uses same estimateNoteIds sparse native readback, exact single receipt, owner, own-only journal; prior unchanged financial graph and eligible company quantities retained. 8→2 SELECT in finance subroute (contract/tag), no company quantity reprobe. Full fallback on mismatch. Company cost_note and literal qty/sale separately.

Общие проверки A1178–A1183: Windows-target Release App.Checks 142 warnings / 0 errors; Core.Tests 939/947 PASS, 0 skipped. Восемь прежних failures как в A1172–A1177; дополнительно четыре старых сбоя воспроизведены повторной сборкой fdb63a5 и исправлены в тестах без изменения защит: marker numeric-only branch; три обычных clipboard fixture теперь используют literal rows, explicit rejection неподтверждённых formulas проверяется отдельно. Hash production после тестовых поправок совпадает со сборкой. Live WPF/SQL, скорость, двухклиентская приёмка NOT RUN; рабочая БД не открывалась.


<a id="s01-accept-a1184"></a>

- [ ] **№A1184 · №03 · Новые комплектующие к родителю в середине раздела · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact previously imported parent contiguous native family, legacy PlanAddPosition slot, immutable suffix IDs/native ranks, typed order changes in same receipt. SqlScopedOrderWrite.Apply CAS+audit before insert/reverse after own child deletion, old fields digest except exact accounted shifts. Peer/missing/rank mismatch fail; old tail JSON/receipt unchanged. Mixed child-only + other edits, noncontiguous, actual qty+append, nested/formulas отдельно.

<a id="s01-accept-a1185"></a>

- [ ] **№A1185 · №05 · Удаление частных доппозиций с ценой, округляющейся до нуля · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Native positive qty+price, including last row or one among proved packet/ordinary paid rows; common NativeSum/PrivateRemovalMaterials/ReplaceMaterials; after may equal before or decrease by cent, never increase; last after=0. Native +0 separate, exact bits/receipt/terminal/manual gross unchanged. Shared/formula/alloc/linked/signed/noncanonical separately.

<a id="s01-accept-a1186"></a>

- [ ] **№A1186 · №09/15.3 · СМР по позициям и системам: семь статей ↔ qty/price · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Pos/system modes with same seven independent articles both directions; exact native mode/derived SmrEdit, shared SqlFinancialArticleSnapshot.MatchesRootImage using unrounded ClientBasis.TryAdvance + Totals.WithClientArticles. Pos qty×work_price, systems same system amount. Same ordered two receipts/own inverse, no SQL/parallel formula. Changes to SMR itself, longer/cold/linked separately.

<a id="s01-accept-a1187"></a>

- [ ] **№A1187 · №10 · Редактирование корня с плановой закупкой комплектующих · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Root without procurement, direct/nested children with existing canonical clean plan no invoice/fact/act/stage/movement/issuance. Exact child procurement id projection + shared R38 PlannedPurchaseEligibility + complete native pr.* supplier name/touch digest, common root-only SaveCellCore/receipt/Undo. Child buy_name/price/supplier/timestamp unchanged. Root with procurement, dirty/fact remains.

<a id="s01-accept-a1188"></a>

- [ ] **№A1188 · №13 · Ctrl+V и Ctrl+D пакета отдельных строк с локальными формулами · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Two or more complete ordinary roots (plain/local formula), same/cross document paste and same/cross section live Ctrl+D. Shared FirstFormulaOriginal/OpeningPositions exact count0 and ClipboardFamilyStamp/FreezeClipboardGraph. Existing source pin before/after insert, generated receipt/Undo, exact preview/history; raw unproved formulas rejected. Nested/linked/partial separately.

<a id="s01-accept-a1189"></a>

- [ ] **№A1189 · №15.4 · Количество Материалов/Сводной КП с организацией: повторное использование графа · 24.12.2026 · CODE READY, live acceptance NOT RUN.** One own literal qty via SqlFinancialGraphCommand, raw formula map unchanged, exact displayed preimage graph, native identity and own-only receipt/journal; same single root eligibility range + current terms, existing ExpectedGraph reused and eligible set retained. Finance 9→3 SELECT, full KP display/identity/totals remain; fallback on mismatch, linked/foreign/partial/multi.

Общие проверки A1184–A1189: Windows-target Release App.Checks 150 warnings / 0 errors; Core.Tests 1050/1058 PASS, 0 skipped. Восемь прежних failures как в A1172–A1183. Исправлены два адресных теста (exact digest source contract и synthetic reader GetChars), hash production неизменен после общей сборки. Live WPF/SQL, скорость, двухклиентская приёмка NOT RUN; рабочая БД не открывалась.


<a id="s01-accept-a1190"></a>

- [ ] **№A1190 · №03 · Повторный импорт объёмов и новых обычных позиций одним пакетом · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact imported ordinary qty/provenance + unique new ordinary roots existing root sections, shared ScopedExcelQuantityBatchEvidence CAS/range/catalog/audit and append map, one typed intent/receipt/atomic Undo/Redo, explicit qty/add counts; preserved digest normalizes only exact owned qty/extra_json. Existing budgets and prior standalone routes preserved. New sections/components/child-only, disputed mappings and nested/formulas separately.

<a id="s01-accept-a1191"></a>

- [ ] **№A1191 · №12 · Свойства КС-2: повторная сверка без отдельного SQL · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary unsigned main number/date/period/DS without group transfer. Fresh same Snapshot ReadNative(properties)+ReadEditable(PNR) proves exact owner/epoch/agreement version and no hidden storage; object/agreement scopes and all seven receipt targets through common Fields/ExpectedIdentity. Prior extra owner+act readback 1 command/2 SELECT→0, full mandatory list/sheet/sums/rights stays; fallback on mismatch/linked/adjusted/group. DS own inverse preserved, structural no Undo as before.

<a id="s01-accept-a1192"></a>

- [ ] **№A1192 · №09/15.3 · Редактирование процента СМР КП ↔ цена/количество · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Actual КП footer percent editor (not ruble Totals row), both local orders before ACK, existing warm exact Totals snapshot and all nine native values, one FIFO/two own receipts; AcceptedMoneyImage composes ProjectPercentHeader/Totals.PercentSmr and sparse afterimage, same own Undo. 2500 rows fixture pending true %10→13 and material 87535 gives SMR 11379.55; live not run. 3+/cold/other actual derived editors separately.

<a id="s01-accept-a1193"></a>

- [ ] **№A1193 · №10 · Единица измерения строки с собственной чистой плановой закупкой · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Previously grey Work leaf or root+family unit with canonical root procurement, company/no company both forms. Legacy root unit+catalog only, no buy_unit/extra procurement write. Shared full native q.* supplier/touch digest + exact one root procurement ID, strict other dependencies; own receipt/Undo. Old material leaf eligibility unchanged. Name/kind root with own procurement, dirty/fact separately.

<a id="s01-accept-a1194"></a>

- [ ] **№A1194 · №13 · Переместить подраздел в другую систему через штатное меню · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Existing explicit menu move, chooses target system and exact beginning/after sibling; single child too. Same EstimateDragPlan.PlaceSubsection, owned ApplyScopedOrder/CreateSubsectionMove, legal absence/membership before-after journal, own Undo/Redo. Prior sibling/legacy picker preserved, changed owner/snapshot refused, old totals not published as new. No new writer; deep clipboard still blocked.

<a id="s01-accept-a1195"></a>

- [ ] **№A1195 · №15.4 · Количество Материалов/Сводной КП компании: одна строка вместо полной таблицы · 24.12.2026 · CODE READY, live acceptance NOT RUN.** A1189 own single literal quantity with unchanged raw formula; same ReadSparseSqlAsync/ReadDisplayRow captures one row incl stage_src/catalog native metadata, exact previous order/system/parent/owner/immutable fields and canonical totals. Existing A1189 graph/range/terms proof before sparse publish, preserves other rows and identity/cell state. Full parent display N-row SELECT removed in proven case; fallback all mismatches. Required totals/SQL remain.

Общие проверки A1190–A1195: Windows-target Release App.Checks 150 warnings / 0 errors; Core.Tests 1274/1285 PASS, 0 skipped. Восемь прежних failures как в A1172–A1189; ещё три прежних source-сбоя проверены на 5c9ef3c: EstimateReloadSchedulingSourceTests.Audit2500ReusesStageRowsRestoresEscapeAndPreparesGroupsOffDispatcher, SparseAndNavigationSourceTests.PalettePreparationAndReadbackKeepExactColorAndActiveEditorOwnership, StructuralEstimateWritesInvalidateSparseReadback. Восстановлен точный hash production. Live WPF/SQL, скорость, двухклиентская приёмка NOT RUN; рабочая БД не открывалась.


<a id="s01-accept-a1196"></a>

- [ ] **№A1196 · №03 · Изменения объёмов и новые разделы с комплектующими одним импортом · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact ordinary imported qty+provenance and complete new sections/direct children, mixed fully new families existing sections. Shared SelectNewSections, exact source ordinals, quantity CAS/audit/receipt and staged MERGE/typed parent map, own child-first inverse. Combined packet must succeed atomically; qty-only refused when new additions unresolved, budgets include all actual created rows. Qty+child-only, disputed mapping, mixed child-only/nested/formulas separately.

<a id="s01-accept-a1197"></a>

- [ ] **№A1197 · №12 · КС-2: общий снимок начислений и корректировки · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary unsigned main sum/percent/systems, complete same Snapshot 3 native charges reused in Adjustment.FromProjection (1 redundant header SELECT→0), native protected header/lines retained. After own adjustment percent/manual sum or flag SMR systems and own Undo/Redo, exact current adjustment/owner/receipt plus unchanged protected fields removes 2 extra SELECT. Complex allocations/linked/pos, mismatch use previous SQL.

<a id="s01-accept-a1198"></a>

- [ ] **№A1198 · №09/15.3 · Три смешанные правки до первого подтверждения · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary КП qty/sale → warm Итоги direct article A → distinct article B. Exact ordered three own receipts, shared AcceptedMoneyImage/WithMixedArticles/FromArticles composes both actual intents on one root image, same root + combined two article masks readback, own Undo and refusal recovery. Switch КП↔Итоги retains exact combined frame; no duplicate/silent peer/late rebase. Other order / 2 roots / 4+ / cold separately.

<a id="s01-accept-a1199"></a>

- [ ] **№A1199 · №10 · Смена имени и вида строки с собственной плановой закупкой · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Previously grey Work leaf, root+family, company material leaf actual kind change; existing material same-kind route unchanged. Legacy root name+catalog only, procurement historical buy_name unchanged; shared clean tuple with root-only bound exception, child/R38 name equality unchanged. Full q.* supplier/touch digest, common SummaryRowSale, own receipt/Undo/Redo; dirty/fact/linked separately.

<a id="s01-accept-a1200"></a>

- [ ] **№A1200 · №13 · Копирование подраздела в другое КП того же объекта · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Existing «Копировать систему» for ordinary nonstage same-object, targetParent=null/new standalone root append at end; common CopyGraphInTransaction + correct MappedSections expected parent; full source/target native graph & receipt/Undo. Source unchanged. Other objects/stages and linked KP multi-root envelope №06 remain.

<a id="s01-accept-a1201"></a>

- [ ] **№A1201 · №15.4 · Количество непосредственно в КП компании: точечная сверка · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Actual own typed SqlEstimateIdentityCommand qty+formula_qty, exact generated unchanged catalog artifact and persisted proof, one confirmed company root/own-only journal, unchanged raw formula. Reuse A1195 sparse parent and common graph Project once, current single point eligibility/terms; one row instead of full N-row parent, 9→3 financial SELECT; generated proof and totals retained, fallback all mismatches.

Общие проверки A1196–A1201: Windows-target Release App.Checks 150 warnings / 0 errors; Core.Tests 1367/1379 PASS, 0 skipped. 11 прежних failures как в A1190–A1195, дополнительно KsActReadLifecycleSourceTests.NavigationCancelsOnlyOrdinaryReadsAndResumesRequestedAct воспроизведён на ac312f7. RetainedProcurementRateTests уточнён exact SQL alias (p.name ≠ sp.name), проверка R38 name equality усилена, production hash сохранён. Live WPF/SQL, скорость, двухклиентская приёмка NOT RUN; рабочая БД не открывалась.


<a id="s01-accept-a1202"></a>

- [ ] **№A1202 · №03 · Изменение количества и новые комплектующие к существующему родителю · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact imported ordinary qty+extra_json другой строки + complete direct children to previously imported parent (0/existing children), tail or non-tail exact suffix rank shifts. Shared A1190 quantity CAS/audit, SqlScopedOrderWrite and previous ChildOnly MERGE/map, one receipt; digest normalizes only both exact owned native fields of same row, own inverse restores qty/ranks and deletes only appended children. Qty parent receiving children refused; mixed additions/disputed/nested/formulas separately.

<a id="s01-accept-a1203"></a>

- [ ] **№A1203 · №12 · КС с позиционным СМР: повторное использование native графа · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary unsigned main pos, two fresh PNR/Transport and native PositionalSmr from complete FormulaGraph (not display calculation). Same owner/PNR/absence storage/linked/alloc, common PlainEditableBasis, −1 duplicate header SELECT opening and −2 after own correction/system flag/Undo/Redo. Fallback on mismatch, no new editor admission.

<a id="s01-accept-a1204"></a>

- [ ] **№A1204 · №09/15.3 · Все три порядка серии одной строки КП и двух статей Итогов · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Root→A→B / A→root→B / A→B→root with exact warm owner/visit and distinct fields before ACK. Shared AcceptedMoneyImage/FromArticles/WithClientArticles, one FIFO, native proof rootIndex 0/1/2, OR article masks, 3 separate own receipts/inverses. Next tile consumes existing root+A not replay A. Two roots+article, 4+, cold/linked/stage separately.

<a id="s01-accept-a1205"></a>

- [ ] **№A1205 · №02 · Перенос закупочной цены со сменой поставщика · 24.12.2026 · CODE READY, live acceptance NOT RUN.** One ordinary exact existing clean recipient plan and known reviewed donor supplier, distinct old supplier/NULL, explicit confirmation. Typed Procurement supplier_id + Position price intent, same generated_identity receipt slot, actual SYSDATETIME OUTPUT and shared supplier touch codec bind owner/epoch/operation/native plan. Readback/unknown checks durable actual payload; Undo exact prior request/old price/supplier/native touch, Redo fresh server touch. No legacy global save, no repeat unknown. Existing no-switch batches unchanged. New procurement/multi-target/dirty separate.

<a id="s01-accept-a1206"></a>

- [ ] **№A1206 · №13 · Копирование подраздела в КП другого объекта · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary nonstage explicit other-object reviewed owner pair + second confirmation, subsection becomes standalone root, existing cross-object scoped source/target graph and native #cross_copy_sections postjournal, same copy/receipt/own inverse. Stage/linked/nested complexity separately.

<a id="s01-accept-a1207"></a>

- [ ] **№A1207 · №15.4 · Цена клиенту КП с организацией: точечная сверка · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Actual independent company single literal sale in КП/Материалы/Сводная via existing CreateCellsCore price. Exact own receipt/raw unchanged formula and complete own-only window, single native sparse p.price, current owner/identity/preimage/range/terms, expected graph reused, no N-row display/graph repeat; finance 9→3, canonical totals retained. Purchased/linked/act/peer/formula/inverse/mixed fallback.

Общие проверки A1202–A1207: Windows-target Release App.Checks 142 warnings / 0 errors; Core.Tests 1484/1496 PASS, 0 skipped. Все 12 прежних failures как в A1196–A1201, новых нет. Live WPF/SQL, скорость, двухклиентская приёмка NOT RUN; рабочая БД не открывалась.


<a id="s01-accept-a1208"></a>

- [ ] **№A1208 · №03 · Одновременное добавление комплектующих к родителям разных разделов · 24.12.2026 · CODE READY, live acceptance NOT RUN.** One exact imported parent per different existing root section, 0/existing children, independent non-tail shifts, optionally existing separate qty edits. Shared ReadChildPlans grouped SELECT, PlanChildOrder, typed ChildParents only for multi, prior single wire unchanged; one MERGE, receipt, audit, inverse deletes own children setwise and restores own per-section ranks/qty. Same-section multi-parent and mixed with new roots/sections separately.

<a id="s01-accept-a1209"></a>

- [ ] **№A1209 · №12 · КС по связанному ДС: сверка ПНР без повторного linked graph · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary unsigned linked ДС with persisted KS3 financial keys, native form/gross/alloc ordinary. Same Snapshot ReadEditable.DisplayedOpeningGraph + exact PNR, full own/peer native lines, financial storage fingerprint, parent/Object/Agreement/Act prepared scope. 2 owner/act SELECT + repeat linked graph removed when exact; shared MatchNativeChargeReadback, fallback on drift.

<a id="s01-accept-a1210"></a>

- [ ] **№A1210 · №09/15.3 · Две независимые строки КП и рублёвая статья Итогов до ACK · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Distinct ordinary rows with same literal qty or price, root A→root B→direct article. One FIFO/AcceptedMoneyImage map and WarmTotalsRoot sources, shared ordered receipt proof, native sparse reader both IDs one bounded SELECT and one article mask, common LiteralDisplayRow.WithTotals, 3 own inverses, refusal preserves confirmed roots. Other orders/different fields/4+/linked/cold separately.

<a id="s01-accept-a1211"></a>

- [ ] **№A1211 · №02 · Перенос закупочной цены в строку без закупочной записи · 24.12.2026 · CODE READY, live acceptance NOT RUN.** One ordinary no-company root Form empty/kp, reviewed known donor supplier + nonempty price, exact absence and first-supplier owner guard. Typed Position.material_supplier_creation marker, common MaterialSupplierInsertSql, actual generated ID/touch artifact in one receipt with price, unknown checks journal; Undo restores price/deletes only exact created row, Redo new ID. Supplier preview A1205 also fixed: native RetainedPlan supplier name reuse without SQL. Company/multi/fact/noncanonical separate.

<a id="s01-accept-a1212"></a>

- [ ] **№A1212 · №13 · Копирование подраздела неподписанного этапа в самостоятельную систему КП · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary stage source, ordinary nonstage target same/different object, full source native section+position associations and parent allocations before/after, created target stage links NULL, common CopyGraphInTransaction, receipt and own inverse. No stage-to-stage, signed/remainder/local-stage copy.

<a id="s01-accept-a1213"></a>

- [ ] **№A1213 · №15.4 · Компания: точечное обновление после Undo/Redo количества и цены · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact confirmed pending HistoryOwnerCurrent, actual inverse typed/native afterimage receipt; graph CreateInverse retains sale readback origin, typed KP qty exact active native row == command.before, generated artifact verified with current owner/checkpoint. Same A1195 sparse one row and shared 9→3 finance SELECT, raw SQL NULL restored separately from zero. Formula change/peer/owner/dependency mismatch full fallback.

Общие проверки A1208–A1213: Windows-target Release App.Checks 150 warnings / 0 errors; Core.Tests 1557/1569 PASS, 0 skipped. Все 12 прежних failures как в A1196–A1207, новых нет. Live WPF/SQL, скорость, двухклиентская приёмка NOT RUN; рабочая БД не открывалась.


<a id="s01-accept-a1214"></a>

- [ ] **№A1214 · №03 · Одновременное добавление комплектующих к нескольким родителям одного раздела · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact previously imported parents, zero/existing direct children, contiguous families, worksheet order may differ native. Common PlanChildOrders legacy original slots + one sweep shifts exact native rows once, one CAS per system. Typed ChildAppendSpan section/count/order only in new same-domain shape; former scalar/multi-section JSON unchanged. Keyed stage idx range→physical parent, one MERGE/map/receipt, exact shift witness and own Undo/Redo. Mixed child-only+other additions/disputed/nested/formulas separately.

<a id="s01-accept-a1215"></a>

- [ ] **№A1215 · №12 · КС по связанному ДС: общий native readback всех независимых начислений · 24.12.2026 · CODE READY, live acceptance NOT RUN.** All admitted independent PNR/transport (sum/percent/systems/pos) and SMR (sum/percent/systems); manual split only PNR. Shared MatchLinkedChargeReadback+fresh graph masked all 3 charge amounts, exact owner/receipt; with financial keys −2 SELECT + no full reread, no keys −2 SELECT proven absence. Existing SupportsMode/owner/metadata/linked allocation guards and fallback preserved.

<a id="s01-accept-a1216"></a>

- [ ] **№A1216 · №09/15.3 · Все порядки серии двух строк КП и одной статьи Итогов · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Two distinct ordinary root same literal qty/qty or sale/sale, article→root A→root B and root A→article→root B joined existing rootA→rootB→article. Common warm accepted root/owner/paint, AcceptedMoneyImage/WithRootLiterals map, explicit rootSlots exact 3 ordered receipts and one targeted reader 2 IDs+article mask. Own Undo, refusal preserves preceding roots; mixed different fields/4+/cold/linked/repeated separately.

<a id="s01-accept-a1217"></a>

- [ ] **№A1217 · №02 · Первое назначение поставщика при переносе цены в КП с организацией · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary positive company independent root Form empty/kp, exact native company/negative links guard via DirectCompanyQuantitySql, PlanCreationShape. Before creation absence, after excludes only exact actual ID from protected generated ID/touch artifact. Before Undo same prior artifact, after absence. Existing A1211 insert/delete/receipt/inverse unchanged, plain owner guard unchanged. Multi-target/dirty/fact/stage/other forms separately.

<a id="s01-accept-a1218"></a>

- [ ] **№A1218 · №06 · Архивирование и восстановление КП вместе с прямыми этапами · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Bounded native complete ordinary root KP + 1–32 physical unsigned direct stages, no remainder/legal MAIN/ДС; full membership via existing IX_s1_subject range, exact member headers/keys and shared OwnedStructureGraphSql before/after journal, single multi-target intent/receipt with existing marker writes. UI confirms all stages, guards pending/navigation/cache per ID; return to work whole group via existing lifecycle (legacy no edit Undo), F5 reconcile only. Old historical root restore with active dependencies unchanged; signed/rest/nested/legal/trash/copy group separately.

<a id="s01-accept-a1219"></a>

- [ ] **№A1219 · №15.4 · Два независимых количества КП компании: точечная сверка · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Two distinct company KP own qty via existing SqlEstimateIdentityCommand, same parent identity+raw map; one bounded native SELECT both rows, one identity clone/Graph.Project, one terms check and two exact range/durable catalog receipt proofs, strict ordered own journal/owner. No full N-row display/identity/financial graph repeat; verified receipt IDs reused in publication. Cost-tab pair, >2, mixed/formula/peer fallback.

Общие проверки A1214–A1219: Windows-target Release App.Checks 150 warnings / 0 errors; Core.Tests 1613/1625 PASS, 0 skipped. Все 12 прежних failures как в A1196–A1213, новых нет; устаревший manifest count (76, а не 75 уже на cac25a1) исправлен с независимой проверкой optional archive. Pilot.E2E Release build 1 warning/0 errors (NuGetAudit=false только при restore из-за недоступного локального cache аудита). E2E не запускался. Live WPF/SQL, скорость, двухклиентская приёмка NOT RUN; рабочая БД не открывалась.


<a id="s01-accept-a1220"></a>

- [ ] **№A1220 · №03 · Смешанное добавление комплектующих и новых семей в разных разделах · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Existing exact parent child-only + new ordinary roots/full direct families in separate existing root sections, shared sparse source ordinal span map and grouped rank proof, native OUTPUT actual parent chosen from exact existing span or new root, one stage MERGE, receipt/audit/Undo, child-first inverse. Old parent/manual fields untouched. Same-section mixed, new whole sections, disputed/nested/formulas separately.

<a id="s01-accept-a1221"></a>

- [ ] **№A1221 · №12 · КС: корректировки связанных ДС и ручного распределения · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary linked DS without stored financial keys uses fresh common NativeBasis (pos complete raw graph) −1 opening header SELECT and −2 receipt SELECT after own correction/system flag/Undo/Redo. After native «СМР и транспорт по разделам» (main/linked), fresh Adjustment raw amount/protected header/lines + PNR current owner/ledger/scope/absence keys, exact SectionJson; −2 additional SELECT. Legacy structural no Undo; stored keys/peer/owner mismatch fallback.

<a id="s01-accept-a1222"></a>

- [ ] **№A1222 · №09/15.3 · Количество и цена двух разных строк КП плюс статья Итогов · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Different roots qty/sale (both permutations), one direct article any of three positions before ACK. Shared warm ownership/AcceptedMoneyImage/ordered rootSlots/FIFO/own Undo; one bounded native read with exact per-ID Quantity OR SalePrice mask, no union on both rows. Existing mixed finance/canonical sparse display handles distinct masks. 4+, same root dependent fields, repeated, linked/cold separately.

<a id="s01-accept-a1223"></a>

- [ ] **№A1223 · №02 · Пакетный перенос закупочных цен со сменой поставщиков · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Selected exact clean existing plans, known reviewed distinct source suppliers, previous known/NULL target supplier; one atomic intent/receipt/Undo. Set-based parameterized UPDATE/OUTPUT same single and multi, durable native generated payload exact ordered procurement IDs + actual touch, protected map required for ACK/inverse. GUI confirms number and old/new names. Single create unchanged; bulk/mixed create, supplier-only without price change, dirty/fact separately.

<a id="s01-accept-a1224"></a>

- [ ] **№A1224 · №06 · Архивирование и восстановление КП со штатным Остатком · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Complete bounded ordinary KP stages + one actual physical computed locked rest, exact native automatic lock marker/locked_at/stage_sum NULL, no signed/legal/acts/foreign. Same multi-marker receipt/cache/navigation and existing ReadStageDistributionCore / StageGraphSql / VerifyStageGraph / AppendRestDigestRead before/after journal; rest stays locked. Nested unsupported by legacy graph, signed/legal/trash/copy separately.

<a id="s01-accept-a1225"></a>

- [ ] **№A1225 · №15.4 · Два изменения количества из Материалов/Сводной КП с организацией · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Two distinct existing company root qty commands via QueueCompanyQuantity; first Original.Graph matches retained КП, second matches first ExpectedGraph, final writer graph exact; both native rows/raw/formula/catalog/order and point ranges, one terms and bounded two-row read A1219, exact ordered own journal/receipts. Full N-display/identity/graph sets not repeated; sale/mixed/longer/formula/peer fallback.

Общие проверки A1220–A1225: Windows-target Release App.Checks 134 warnings / 0 errors; Pilot.E2E build 1 warning/0 errors. Core.Tests 1665/1677 PASS, 0 skipped. 12 прежних failures как в A1196–A1219. При первом прогоне обнаружен actual fixed-length touch packing defect multi supplier, исправлен exact per-record seek, добавлена проверка padding; повторный прогон новых tests проходит. Live WPF/SQL, скорость, двухклиентская приёмка NOT RUN; рабочая БД не открывалась.


<a id="s01-accept-a1226"></a>

- [ ] **№A1226 · №03 · Смешанный импорт новых разделов и комплектующих к существующим позициям · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Existing exact parent(s) child-only, complete new root sections with direct families + new roots/families in other existing sections. One shared sparse ordinal map, grouped existing rank proof, native OUTPUT and one receipt. DescribeMixed rebases ext spans only in existing partition, exact prior parent IDs/ranks retained, new sections own whole inverse and existing children/roots own inverse. Same-section child-only+root mixed/disputed/nested/formulas separately.

<a id="s01-accept-a1227"></a>

- [ ] **№A1227 · №11 · Открытие КС: общий native снимок строк · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Same Snapshot ReadNativeDeletionLines digest reused by sign/delete → adjusted/manual/tagged properties → adjustment. PublishedNativeLines exact current owner incl epoch/version/signed/base/group, act/count/gross, no conflicting digest; 3→1 full native line SELECT with lifecycle+properties+adjustment, 2→1 other applicable openings. Protected header/permissions/writer remain, fallback mismatch; stored adjustment proof not presumed.

<a id="s01-accept-a1228"></a>

- [ ] **№A1228 · №09/15.3 · Четыре независимые правки в общей очереди · 24.12.2026 · CODE READY, live acceptance NOT RUN.** One literal root plus three direct articles, or two distinct roots + two direct articles (incl separate qty/sale), block orders roots→articles and articles→roots. Current Warm prefixes, same owner/cursor, disjoint scopes, common FitsMixedRootSeries max4 and AcceptedMoneyImage/WithRootLiterals map, exact ordered receipts, one bounded native row read and OR article masks, own inverses. Alternating orders/5+/same-row/linked/cold separately.

<a id="s01-accept-a1229"></a>

- [ ] **№A1229 · №02 · Пакетное создание закупок и смешанная смена поставщиков · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Multiple absent clean plans with price or mixed existing clean switch+create (company and standalone exact owner guard), one intent/receipt/Undo. Reuse shared MaterialSupplierInsertSql grouped by supplier with OUTPUT actual position/id/touch + set-based update existing; shared exact pairs inverse deletes only generated own rows, protected touch map for all. One shared guard APPLY, no extra per-row roundtrip, UI exact complete packet confirmation. Supplier-only/dirty/fact/stage/other forms separately.

<a id="s01-accept-a1230"></a>

- [ ] **№A1230 · №06 · Пустое ДС в корзину и обратно при других ДС того же MAIN · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Selected one empty DS with other ordinary direct same-card/same-main DS, existing single envelope/receipt/generated ID and actual restore to MAIN. ReadLegalMembers→ReadDsBases retained membership exact indexed base/stage/acts seeks and full identity/order/header digest before/after journal, only removed/generated ID excluded. Retained siblings unchanged, locked/foreign/nested/act/archive mismatches refuse. Multi-root whole MAIN/DS, nonempty/signed/staged siblings/final forget separately.

<a id="s01-accept-a1231"></a>

- [ ] **№A1231 · №15.4 · Количество КП с организацией: штатная серия до 128 независимых строк · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Existing MaxPendingCommands qty FIFO (KP typed identity and cost tabs graph) up to 128 distinct ordinary roots exact owner/raw formulas/ordered receipts. One bounded sparse native SELECT and one map/graph/terms, same DirectCompanyQuantitySql predicate in single batch range SELECT (128→1 point reads at 128), writer locks unchanged; identity generated receipts each retained. Full N-display/identity/8-result graph not repeated. Sale/mixed/formula/linked/repeated fallback.

Общие проверки A1226–A1231: Windows-target Release App.Checks 149 warnings / 0 errors; Pilot.E2E build 1 warning/0 errors. Core.Tests 1741/1754 PASS, 0 skipped; 12 прежних сбоев, один таймаут RepeatedTotalsPnrReadbackTests, повтор отдельно 65/65 PASS. Устаревший отрицательный сценарий смешанного импорта обновлён с сохранением проверок подмены/потери/вложенности. Production hash неизменен после исправления теста. Live WPF/SQL, скорость, двухклиентская приёмка NOT RUN; рабочая БД не открывалась.

<a id="s01-accept-a1232"></a>

- [ ] **№A1232 · №03 · Смешанный импорт внутри одного раздела · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Direct child spans к существующим родителям и ordinary new roots/families в одном разделе. Existing grouped native rank read, tail after old max+число новых детей, parent/ordinal map, one receipt/own Undo; mixed new sections reused. Не открыты qty+same rank domain, disputed mapping, nested/formulas.

<a id="s01-accept-a1233"></a>

- [ ] **№A1233 · №11 · Открытие связанного КС: повторное чтение строк устранено · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Fresh lifecycle PublishedNativeLines передан в ReadEditable/ReadLinkedInitialNativeGraph. Exact owner/epoch/act/count/gross, same Snapshot. Own full act_lines 1→0, peer граф, local headers, financial keys, native count и terminal proof сохранены. При несовпадении полный read.

<a id="s01-accept-a1234"></a>

- [ ] **№A1234 · №09/15.3 · Все порядки четырёх независимых правок · 24.12.2026 · CODE READY, live acceptance NOT RUN.** 1 root+3 distinct direct article или 2 distinct roots+2 direct article, все 10 порядков. Общий ExtendMixedHeaders, rootSlots и native sparse proof, actual warm owner/visit, real edits до ACK, own Undo/refusal. Более 4, повторная/зависимая ячейка, linked/staged/cold остаются.

<a id="s01-accept-a1235"></a>

- [ ] **№A1235 · №02 · Перенос только поставщика без изменения цены · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Одиночное и пакетное назначение чистого плана (существующий или доказанно отсутствующий), включая mixed actual price changes. Native price/formula остаются dependencies; no position UPDATE для supplier-only. Existing reviewed SupplierChange, overwrite toggle, typed marker/OUTPUT/touch/receipt/Undo. Dirty/fact/stage и прочие формы вне scope.

<a id="s01-accept-a1236"></a>

- [ ] **№A1236 · №06 · Пустое ДС при соседних ДС с актами · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Selected empty neutral DS same native VAT, ordinary sum, zero native financial values; retained ordinary same-card DS with local draft/signed KS. Shared membership-only scope and ReadNativeDeletionLines peer header/lines exact before/after, no peer mutation, existing paired envelope/receipt. Locked estimate sibling, MAIN acts, nonneutral, special/linked, multi-root, Forget остаются.

<a id="s01-accept-a1237"></a>

- [ ] **№A1237 · №15.4 · Точечная сверка плановой закупки КП с организацией · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Single literal существующий procurement.id, cost_price SQL NULL, Материалы/Сводная, own Undo/Redo. Shared SqlMaterialMarkupOriginal.ReadCurrent(plan/sale/fact), canonical sparse identity/finance/terms, exact native owner and ACK. No repeated full N-display/identity/8-result graph+membership. Changed fact/formula/peer/linked/stage → full fallback.

Общие проверки A1232–A1237: Windows-target Release App.Checks 149 warnings / 0 errors; Pilot.E2E build 1 warning/0 errors. Core.Tests 1784/1796 PASS, 0 skipped; 12 прежних сбоев из A1196–A1201, новых нет. Live WPF/SQL, скорость, двухклиентская приёмка NOT RUN; рабочая БД не открывалась.

<a id="s01-accept-a1238"></a>

- [ ] **№A1238 · №03 · Сохранение родительского количества при повторном импорте · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact receiving parent native qty retained if workbook matches prior marker or SQL still matches marker; both mismatched/duplicate provenance refused. Preview describes retained parent. Independent real qty edit of another row joins same-rank mixed append/non-tail shifts using typed CAS/rank proof, receipt/Undo. Disputed mappings/complex formulas/other commercial discrepancies remain.

<a id="s01-accept-a1239"></a>

- [ ] **№A1239 · №11 · Первый экран подписанной и связанной КС · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Existing actual ActGrid staged OfferActGridAsync/OpeningGridRows viewport+4, rest background. NativeOwner and Details/List contract/act/signed equality; linked read-only first publish after member/group/report-lines/cursor validation. Preserves filter/sort, saved viewport, identities/generation/attachment/cursor, no edit permission or timers. Live Windows speed separately.

<a id="s01-accept-a1240"></a>

- [ ] **№A1240 · №09 · Длинная серия независимых правок КП и Итогов · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Existing shared ExtendMixedHeaders/FitsMixedRootSeries proof extends to max2 independent literal rows + 8 direct ruble fields (sum 10, percent/pos/systems 9). Same visit exact already-painted immutable prefix, next PreviewLine only; distinct native intents, one bounded root read/header mask/receipt own Undo. >2 independent roots, dependent edits, linked/staged/cold still open.

<a id="s01-accept-a1241"></a>

- [ ] **№A1241 · №01 · Нативные исходные данные свёрнутых групп в долговечной квитанции · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Version2 existing generated_identity actual bound IDs envelope plus exact raw native originals including null/empty/{}/whitespace UTF16, original order/owner/group/source row IDs/hash; intent binds tail SHA, exact journal after/recovery/own expand/redo. 16MiB before DML; no DDL/query or reconstruction of V1. Reopen/foreign needs proven user/session and source-operation locator before enabling.

<a id="s01-accept-a1242"></a>

- [ ] **№A1242 · №08 · Штатное переименование справочника при подтверждённых индексах · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Reuse existing SqlCatalogRenameCommand/CatalogWindow.ScopedRename, exact catalog unique key and two leading native seek indices positions.catalog_item_id/price_history.item_id. Shared installer range DDL, exact verified default runtime kind; incompatible named index not rebuilt. Existing installations explicit backup/idle/epoch admin upgrade --enable-catalog-rename and read-only status. No actual DB/DDL run. Other company/price/merge and live activation separate.


Общие проверки A1238–A1243: Windows-target Release App.Checks 149 warnings / 0 errors; Pilot.E2E build 1 warning/0 errors; RuntimeSetup CLI 3 warnings/0 errors. Core.Tests 1962/1974 PASS, 0 skipped; 12 прежних сбоев, новых нет. Исправлены только тестовые имена переменных и ожидания точного manifest 66 kinds вместо 65 (добавлен отдельный exact catalog case); production hash неизменен после исправлений тестов. Live WPF/SQL, скорость, двухклиентская приёмка, admin CLI/DDL NOT RUN; рабочая БД не открывалась.

<a id="s01-accept-a1244"></a>

- [ ] **№A1244 · №03 · Разрешение спорных совпадений при добавлении позиций · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Existing exact review PlanId/owner + explicit 1:1 candidate IDs permitted with independent new ordinary root in same section, one typed qty+extra_json/native append map, receipt and own Undo/Redo. Unselected old duplicate remains DeletedInSource, no mutation manual values. Unresolved incoming skip without matching target, mapping without qty/manual qty, nested/formulas remain.

<a id="s01-accept-a1245"></a>

- [ ] **№A1245 · №09 · Количество и цена одной строки КП подряд · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary unsigned standalone root qty→sale/sale→qty before ACK, same preview and worker, exact predecessor gate existing ContractCellSaveQueue; distinct keys/formulas, untouched native original of second field. First receipt confirmed before second SQL; refusal/unknown/foreign blocks dependent. Ordered journal/native readback and separate own Undo, late ACK no overwrite. Cross-tab same root and longer dependent series remain.


<a id="s01-accept-a1247"></a>

- [ ] **№A1247 · №06 · Окончательное удаление подтверждённого пустого ДС · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Existing SqlTrashForgetCommand/ForgetCore and shared paired source receipt/native family/lifecycle scopes; exact trash-only terminal receipt, old ID absent, retained MAIN/DS/KS/dependencies unchanged, immutable marker on late reconciliation, including expired exact envelope. Generic legal snapshots refused; no fake Undo. Locked/special/nonneutral/foreign/multi-root remain.

<a id="s01-accept-a1248"></a>

- [ ] **№A1248 · №15.2 · Сводная из тёплого КП с организацией: повторный граф не нужен · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact same completed owner/epoch/version/generation/kinds/nonce and no pending/lost history. Immutable confirmed parent graph reused with new native Summary identity/contract/tag terms one SQL; prior transaction provenance not renewed and EstimateCells=false. Company eligibility/plan proof independent. 8→3 result sets (no repeated wide positions/system/act/object); mismatch/full fallback, no extra roundtrip, display stays before proof. Linked/legal/other warm scenarios remain.

<a id="s01-accept-a1249"></a>

- [ ] **№A1249 · №08 · Контакты организации в штатном справочнике · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Existing CompanyWindow phone/email only, exact native selected company ID, raw untouched digest incl VAT/logo, independent contact CAS, shared company identity plus field scope; preserve other contact peer change, no contract scope/reference writes. Shared old contact binding/audit; narrow UPDATE, journal/terminal native postimage and own inverse, unknown COMMIT reconciliation same request. Standard runtime kind requires exact native shape; existing explicit idle upgrade/status, no actual DDL/DB. Other company legal/financial/signature fields, address/name/logo, add/delete remain read-only.

Общие проверки A1244–A1249: Windows-target Release App.Checks 149 warnings / 0 errors; Pilot.E2E build 1 warning/0 errors; RuntimeSetup CLI 3 warnings/0 errors. Core.Tests 2253/2274 PASS, 0 skipped; 21 прежний сбой (12 ранее подтверждённых и 9 source-check из расширенного фильтра воспроизведены с исходным src/tools 4b85bd5; CompanyWindow старый negative также воспроизвёлся, новый проходит). Три устаревшие source/manifest assertions уточнены без изменения production. Live WPF/SQL, скорость, двухклиентская приёмка, admin CLI/DDL NOT RUN; рабочая БД не открывалась.

<a id="s01-accept-a1250"></a>

- [ ] **№A1250 · №03 · Явно исключить спорную входящую строку Excel · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Existing review dialog offers explicit skip, cancel not skip; require each ambiguous ordinal decision, exact owner/PlanId/candidate IDs. Skip is not SQL ID, no stage/delete/qty/Added, native twins/manual data preserved. Optional ReviewProof in same SpecStep/receipt/Undo, prior wire unchanged. Fuzzy rename/nonexact candidate, mapping-only without qty, nested/formulas remain.

<a id="s01-accept-a1251"></a>

- [ ] **№A1251 · №09 · Продажа в Материалах/Сводной и количество той же строки КП · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Warm ordinary exact native sale→KP qty same position before ACK, frozen raw maps both tabs, same accepted row/section preview and actual owner. Shared WarmEstimateSale/AcceptedMoneyImage/BeginScopedPricePreview, exact ACK gate/own Undo; no changed SQL/physical locks. Refusal/unknown first prohibits dependent SQL. Reverse/other modes/longer series/linked/cold remain.

<a id="s01-accept-a1252"></a>

- [ ] **№A1252 · №11 · Проверка авто-высоты всех основных вкладок · 24.12.2026 · CODE READY, live acceptance NOT RUN.** КП already used NaN→min+trim, now shared RowHeightBound/TryTrimToViewport with source/scroll recheck. Материалы hardcoded27/chrome64 and no trim → actual viewport and shared height bound+trim; fixed-height unchanged. Сводная/КС previous common helper kept; already-prepared Materials/Summary generic OpeningGridRows.Bind adaptive path uses common trim. Итоги only 8–10 rows vertical scroll disabled, no analogous first-viewport gate. Actual visible+4, tail background; owner/version/edit/filter/scroll/identity preserved. P2 BuyGrid full list separate. Live WPF speed not measured.


<a id="s01-accept-a1254"></a>

- [ ] **№A1254 · №06 · Пустое ДС при подписанном соседнем ДС · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Selected empty ordinary unlocked, retained exact direct signed DS same MAIN unlocked. Existing SqlContractLockCommand.Read(includeContent:true) exact native signed content/signature author/date, shared HOLDLOCK+FORCESEEK range, no peer mutation, membership/foreign parent/act guards. Same before/postjournal family receipt for trash/restore/Forget, selected neutral native VAT requirement even when no acts. MAIN signed, special/nonneutral, group copy remain. Legacy CopyContract only copies one document; group copy needs defined semantics.

<a id="s01-accept-a1255"></a>

- [ ] **№A1255 · №08 · Создание организации со штатной формой при проверенной схеме · 24.12.2026 · CODE READY, live acceptance NOT RUN.** CompanyWindow Add uses old full editor incl logo/VAT/signatory and ApplyCompanySave(Id=0) native INSERT/post-audit, one Queue permit and actual generated ID owner/op/epoch receipt terminal select, existing duplicate-name/order count semantics. Standard/admin kind conditional exact IDENTITY/native shape/protected slot and trusted company foreign keys from contracts AND agreements (no dangling doc can attach to generated ID). Missing trusted FK remains concrete blocker; no DDL run and no live admission claimed. Existing legal edit/delete remain separate; old creation did not have Undo, guarded Delete not enabled.

Общие проверки A1250–A1255: Windows-target Release App.Checks 149 warnings / 0 errors; Pilot.E2E build 1 warning/0 errors; RuntimeSetup CLI 3 warnings/0 errors. Core.Tests 2307/2329 PASS, 0 skipped; 21 прежний сбой; один устаревший source-assert нового Add guard исправлен, адресный повтор ScopedCompanyReadSourceTests 2/2 PASS. Production hash неизменен после test-only. Live WPF/SQL, скорость, двухклиентская приёмка, admin CLI/DDL NOT RUN; рабочая БД не открывалась.

<a id="s01-accept-a1256"></a>

- [ ] **№A1256 · №03 · Явное сопоставление без изменения позиции КП · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Reviewed native 1:1 exact candidate ordinary same section/name/unit/provenance, equal or manual/imported qty retained, no write. Map ID/ordinal bound PlanId+ReviewProof, old native qty/price and all manual fields in Original.Digest, exact kept graph/postjournal. Can coexist with independent new ordinary root and actual independent qty; existing one receipt/Undo. Fuzzy/nonexact rename, nested/formulas remain refused.

<a id="s01-accept-a1257"></a>

- [ ] **№A1257 · №09 · Количество КП → продажа той же позиции Сводной · 24.12.2026 · CODE READY, live acceptance NOT RUN.** WarmSummaryQty Amounts.Data/Image exact already previewed qty reused for subsequent sale of same ordinary unsigned root; common keyed (id,field) warm transport, PreparedMoneyRows/PreviewContract. Native independent price original, prior exact ACK gate, full ordered journal/own inverses, refusal/unknown prevents dependent SQL. Materials reverse and other combinations/long series remain.

<a id="s01-accept-a1258"></a>

- [ ] **№A1258 · №11 · Сводная: порционный показ дополнительных группировок и сортировок · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact native unfiltered owner: supplier grouping, same-items merge, name/cost/margin/percent sort, collapsed/cached system modes. Global order/group proof before first emit; native ranges only KP-mode; cached AppendRows preserves row references. Shared measured first frame and background tail, no provisional totals. Search/missing/selected systems/borrowed nonowner remain full.

<a id="s01-accept-a1259"></a>

- [ ] **№A1259 · №08 · Создание организации без trusted FK при точных индексах · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Each contracts/agreements side trusted exact nonreplication FK OR reviewed unfiltered leading BIGINT(company_id) rowlock disk index. Shared idle backup/admin preparation when missing exact index. After actual INSERT before audit and after generated receipt exact incoming ID absence range SELECT ROWLOCK/HOLDLOCK/FORCESEEK; dangling reference rolls back. No global scan/lock, new adapter or document mutation. DB/DDL not run. Delete/other master edits remain.

<a id="s01-accept-a1260"></a>

- [ ] **№A1260 · №15.1 · Точные исходные числа в редакторе КП, Материалов и Сводной · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Company ordinary admitted qty/sale uses existing shared DisplayEvidence/ExactLiteral in all 3. Native qty/price/formula pair bit-exact and native owner/checkpoint/membership/identity, constant lookup. Raw 2.67543249 vs rounded 2.675432, sale 12.345678912 vs 12.345679 display. Untouched Enter no SQL, changed old typed writer/Undo/readback; independent company qty FIFO distinct root remains. No local formula change, false/unknown row vs contract policy separate.

<a id="s01-accept-a1261"></a>

- [ ] **№A1261 · №04 · Импорт розничных цен XLSX для КП с организацией · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Ordinary independent roots with exact native owner/checkpoint, up to 2048 source / 256 changed. Existing sale workbook parser/export/preview/ApplyFinancialCellsCore + financial graph receipt/own Undo; no procurement/acts/child/links/m², written formula key absent, untouched raw formula byte-identical including NULL, NULL vs zero. One frozen workbook-root proof and existing native company root locked batch IN before DML and after journal. Mixed plan+sale, components/fact/formula price/linked/stages remain.

Общие проверки A1256–A1261: Windows-target Release App.Checks 149 warnings / 0 errors; Pilot.E2E build 1 warning/0 errors. Core.Tests 2348/2372 PASS, 0 skipped; 23 прежних сбоя (21 ранее подтверждённых и два EmbeddedCostReadbackProjectionSourceTests воспроизведены с исходным src/tools f3c6607); один несовместимый DataTableReader в новом тесте заменён на существующий native ScriptedReader, повтор SummaryCompanySaleExchangeTests 2/2 PASS. Production hash неизменен после test-only. Live WPF/SQL, скорость, двухклиентская приёмка, admin CLI/DDL NOT RUN; рабочая БД не открывалась.

<a id="s01-accept-a1262"></a>

- [ ] **№A1262 · №11 · Сводная с широким поиском и фильтром отсутствующих цен · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Cold exact native OpeningRows same owner/label snapshot: active text/missing/combined filters, all 3 grouping modes. Full matches/group/order/totals before real measured viewport+4; remaining VM formatting background same row objects; no SQL/time delay, existing unfiltered route unchanged. Selected-system picker, borrowed/non-native snapshot and Materials filters remain.

<a id="s01-accept-a1263"></a>

- [ ] **№A1263 · №03 · Номенклатура без дубля и сохранение ручных полей · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Verified Catalog.Key→ReadMissingKeys→exact CatalogWitness→staged INSERT WHERE NOT EXISTS→native catalog/position ID readback; existing known key no DML. Exact ordinary prior source row equals excel_imported_qty, unique physical source/name/unit/section/number retains manual qty/label/prices/notes while independent new root reuses known catalog. Existing A1256 retained graph/OriginalDigest, one receipt/own Undo; conflicting alias/source change/dependent/formula refused.

<a id="s01-accept-a1264"></a>

- [ ] **№A1264 · №09 · Количество КП → продажа той же позиции Материалов · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact ordinary warm native maps both tabs via shared WarmOpposingSale also Summary. Existing MaterialMoneyBatch.Join literal qty+sale single originating raw row, no sum of rounded deltas; separate visible field slots, one aggregate, retain prepared Material delta.NativeImage. Suffix on new qty, no SQL or repeated projection, exact first ACK gates second native write, ordered journal/own inverses. Opposite fields, third switch/long dependent tail, linked/cold remain.

<a id="s01-accept-a1265"></a>

- [ ] **№A1265 · №08 · Удаление неиспользуемой организации · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Selected exact native full Company master incl legal/VAT/raw logo/both contacts; prior explicit confirmation, no draft/pending, exact cursor. Existing Company queue/SqlCompanyDeleteCommand and old ApplyCompanyDelete OUTPUT one terminal receipt/reconcile, no fake Undo. Both contracts/agreements indexed held-empty ranges mandatory even trusted FK, unknown inbound FK refuses, no document DML/cascade. Existing idle admin proof; actual DB not touched. Other legal master edits remain.

<a id="s01-accept-a1266"></a>

- [ ] **№A1266 · №15.1 · Единое состояние правила round_rows · 24.12.2026 · CODE READY, live acceptance NOT RUN.** TagRules.RoundRowsDecision 4 distinct Enabled/Disabled/Absent/Malformed + old effective bool; KP full/sparse, Summary full/readback, Materials raw graph and Totals use same decision. Sparse/cross-tab warm checks exact provenance and form, fallback on changed rule incl false→absent/malformed; no SQL and no arithmetic flip. Signed/legacy unchanged. Remaining raw false/unknown row and aggregate/preview common money policy.

<a id="s01-accept-a1267"></a>

- [ ] **№A1267 · №04 · Один XLSX для розницы и плановой закупки · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Existing price export/import UI: two sheets (sale + plan) same filtered IDs/stamp and exact ordinary company-free plain-root originals, no procurement row/fact/act/link/child/stage/shipments/movements/m². Both sheets parsed/verified before confirmation, same-row and disjoint literal edits, price formula keys absent, raw JSON preserved. One merged PreparedMoneyRows preview, graph planner and existing two batch DMLs in ONE transaction/journal/receipt, one own Undo/Redo, fresh locked exact selected workbook roots before graph CAS and terminal after journal/inverse; no repeated plan absence query. Normal export fast path unchanged. ≤2048 originals/256 edited fields. Company mixed/linked/stages/existing procurement/facts/requisites remain.

Общие проверки A1262–A1267: Windows-target Release App.Checks 149 warnings / 0 errors; Pilot.E2E build 1 warning/0 errors; RuntimeSetup CLI 3 warnings/0 errors. Core.Tests 2512/2535 PASS, 0 skipped; 23 прежних сбоев (A1256–A1261), новых нет. Исправлено только экранирование строки в новом тесте, production hash сохранён. Live WPF/SQL, скорость, двухклиентская приёмка, admin CLI/DDL NOT RUN; рабочая БД не открывалась.

<a id="s01-accept-a1268"></a>

- [ ] **№A1268 · №11 · Сводная с выбранными системами: порционный первый экран · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Shared PickerSystems exact native membership excludes previous empty WithoutSystem. ReconcilePicker removes stale IDs before Expand (all stale = all systems), same source & canonical formatter, verified prefix native ranges for retail and exact index for other sort/group/search. UI picker and latest options normalize against same source; no second full formatter unless options changed. Owner/lease/editor/row refs preserved. Materials alternate filters/borrowed source remain.

<a id="s01-accept-a1269"></a>

- [ ] **№A1269 · №04 · Смешанная XLSX-книга КП с организацией · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Same mixed sale+plan workbook for exact independent company roots, source from one published native graph/IndependentCompanyQuantities; no separate numeric/plain read or separate company plan admission. Same bounded native company SQL before DML/after journal, exact company owner/all selected root IDs and both native prices, two DML in one graph transaction/receipt/Undo, raw formula map/NULL distinct. Common preview/workbook. Existing procurement/fact/linked/staged/special forms remain.

<a id="s01-accept-a1270"></a>

- [ ] **№A1270 · №03 · Проверка ссылок и сохранённых результатов формул Excel · 24.12.2026 · CODE READY, live acceptance NOT RUN.** XLSX/XLSM physical reader refuses blank/error formula cache and #REF! even with stale numeric result; flag blocks append, qty/review before preflight, comparison read-only. Valid cached result referencing added source row reused in existing atomic package; actual file regression valid D3=D4*2, corrupt ref with cached number and error cache. Legacy parser lastTop.Children/Flatten/direct staged copy cannot represent child-of-child; expressions never persisted; no fake deep nesting, no invented dynamic Excel formula language. Legacy .xls error cache not exposed.

<a id="s01-accept-a1271"></a>

- [ ] **№A1271 · №09 · Количество Материалов/Сводной → цена той же позиции КП · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Generalized WarmEstimateNumber existing sale-only, exact SameWarmRootNumbers and both native originals, retained actual cost qty token/AcceptedMoneyImage and existing bulkMoneyBasis. Same current owner/visit/feed, sale/amount/header immediately without qty recomputation; cost literal qty uses same native terminal journal guarantee, exact predecessor ACK, own inverses/ordered receipt, refusal/unknown blocks dependent. Opposite KP sale→cost qty, third switch and long dependent chain remain.

<a id="s01-accept-a1272"></a>

- [ ] **№A1272 · №08 · Редактирование всех реквизитов неиспользуемой организации · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Existing full editor legal/name/address/INN/VAT/signature/logo only exact native Uses=AgreementUses=0; raw unchanged SQL NULL/empty, FLOAT bits, order int/long/null and logo bytes. Whole native master CAS + exclusive physical Company identity + both indexed held-empty inbound ranges before and after journal. Reuse old ApplyCompanySave/queue/reconcile; contact-only route retains own Undo, old full edit no Undo. New exact optional normal/admin kind, no actual DDL/DB; referenced legal master remains protected.

<a id="s01-accept-a1273"></a>

- [ ] **№A1273 · №15.1 · Единый точный native свидетель количества и цен в общей базе расчёта · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Totals.ClientBasis retains native nullable FLOAT bits of qty/price/work_price, NULL distinct from ±0. Full Totals, Summary opening/readback and KP LiteralDisplayRow feed same witness from existing SQL; no additional query. MatchesChanges rejects unaddressed raw changes even equal six-decimal 2.675 (2.67499951→2.67500049). Typed accepted KP/Materials/Summary mixed aggregate verifies expected→desired native scalar and carries witness. Existing legal/legacy/signed amount policy unchanged; common false/unknown row display and aggregate policy not activated piecemeal.

Общие проверки A1268–A1273: Windows-target Release App.Checks 149 warnings / 0 errors; Pilot.E2E build 1 warning/0 errors; RuntimeSetup CLI 3 warnings/0 errors. Core.Tests 2590/2614 PASS, 0 skipped; 24 прежних сбоя (23 из A1262–A1267, один добавленный ExcelPreviewVisualTests.ExistingUpdateKeepsAllApprovalGuards также воспроизведён на ea89db8). Live WPF/SQL, скорость, двухклиентская приёмка, admin CLI/DDL NOT RUN; рабочая БД не открывалась.

<a id="s01-accept-a1274"></a>

- [ ] **№A1274 · №03 · Сохранённые ошибки формул старых XLS · 24.12.2026 · CODE READY, live acceptance NOT RUN.** ExcelDataReader 3.7.0 public GetCellError on null GetValue detects BIFF cached errors, ordinary blanks unaffected. Shared FormulaCacheIssues marks physical block rows in both .xls/.xlsx without extra scan, refuses typed append/qty/review, preserves valid cached numeric values. Embedded synthetic BIFF8 valid 6.0 and error #REF fixture, no real workbook. Hidden stale numeric cache/uncached blank vs intentional blank not distinguishable by current API; dynamic formulas not imported.

<a id="s01-accept-a1275"></a>

- [ ] **№A1275 · №09 · Цена КП → количество той же строки Сводной · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact ordinary unsigned warm native source, actual price token and untouched qty original, common WarmRootArrival/WarmSummaryRoot/WarmOpposingNumber. Retained canonical Amounts.Data/Image yields immediate row/section/contract both values; existing private FIFO/predecessor exact ACK, native physical formula lock/CAS unchanged, ordered receipts/own inverses, refusal/unknown no dependent SQL. КП sale→Материалы qty, third switch and long dependent chain remain.

<a id="s01-accept-a1276"></a>

- [ ] **№A1276 · №04 · Смешанная XLSX-книга с существующей чистой закупочной записью · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Standalone ordinary exact Summary Snapshot SupplierWitness native procurement ID, NULL fact, supplier_id/source/name, catalog; same graph prices/formulas, mixed stamp binds procurement/supplier. Reused plan-v1 TOP(2) indexed HOLDLOCK/FORCESEEK inside bounded standalone root SELECT (one query per batch), exact all originals before DML/after journal/own Undo; no procurement/supplier mutation. One workbook and preview, one receipt. Company purchased, fact even zero, links/stages/complex formulas/large caps remain.

<a id="s01-accept-a1277"></a>

- [ ] **№A1277 · №11 · Материалы: холодный экран с группировками и фильтрами · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact complete global order for КП sorting, supplier, same, supplier+same; prelinked headers with complete membership/sums, collapsed children no viewport. Flat sorted text/missing cost/missing price/system uses same PositionMatches, visible real prefix before remaining VM. Hierarchical active filter computes full exact VM/index first, prefix before remaining SQL proofs/tail UI. Stale system→all as picker; shared OpeningGridRows, identity/lease/version/owner/editor; no SQL or permission changes. Hierarchical VM prep and live speed remain.

<a id="s01-accept-a1278"></a>

- [ ] **№A1278 · №08 · Слияние двух неиспользуемых записей номенклатуры · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Existing Rename duplicate key prompts on fresh exact destination and explicit confirmation; both full native cards exact, all four reviewed fields, no unknown inbound FK, both positions and price_history empty held parameterized FORCESEEK/HOLDLOCK/ROWLOCK ranges. Reuse shared rename digest/ranges, legacy merge log + DeleteRoot, common one queue/receipt/reconcile, target unchanged source gone, no actual link/history DML, no invented Undo. Existing exact admin range setup optional kind; no DB/DDL run. Merge with links/history remains; old catalog prices derived from linked positions, no independent price editor.

<a id="s01-accept-a1279"></a>

- [ ] **№A1279 · №15.1 · Единая нативная строка для подтверждения смешанной правки · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Verified own qty/sale + direct header FIFO 1–2 ordinary roots: existing strict receipt read adds work_cost/work_sell in formerly NULL slots + cost_note in same budget only mixed mode. Strict SQL already excludes procurement/components/acts/stages; shared same transaction owner/mask/raw qty/price/work witness feeds KP and Summary native mapper→FinalizeRow→TryPatchPlanningRows→ClientBasis/Totals. Eliminates duplicated Summary root/components 2 SELECTs/1 command→0; fallback missing/ineligible, existing receipt/Undo preserved. No arithmetic flip; coherent false/absent row display policy remains.

Общие проверки A1274–A1279: Windows-target Release App.Checks 149 warnings / 0 errors; Pilot.E2E build 1 warning/0 errors; RuntimeSetup CLI 3 warnings/0 errors. Core.Tests адресный фильтр 534/547 PASS, 0 skipped; 13 прежних сбоев (11 ранее подтверждённых и два MaterialsViewMenuSourceTests воспроизведены с исходным src/tools 65b18b0), новых нет. Production hash сохранён. Live WPF/SQL, скорость, двухклиентская приёмка, admin CLI/DDL NOT RUN; рабочая БД не открывалась.

<a id="s01-accept-a1280"></a>

- [ ] **№A1280 · №09 · Цена КП → количество той же строки Материалов · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact ordinary unsigned warm native owner and untouched qty original, common WarmOpposingNumber and native maps, NativeImage retains already accepted sale for suffix worker. MaterialMoneyBatch.Join symmetric qty+sale both directions with exact dependent witness only successor; separate actual price/qty token in WarmRootArrival and one aggregate. First exact ACK gates qty native writer, same scopes and two own receipts/Undo; refusal/unknown no dependent SQL. All simple warm same-root KP/Materials/Summary pair directions implemented; third navigation, repeats/extended dependent series/linked/staged/cold remain.

<a id="s01-accept-a1281"></a>

- [ ] **№A1281 · №04 · Смешанная XLSX-книга КП с организацией и чистой закупочной записью · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Same mixed workbook/Graph/receipt/Undo and existing A1276 typed supplier/fact/cat range. Exact bounded company ordinary owner, both native prices/formula and procurement ID/supplier/NULL fact, existing act/stage/link/m²/issuance/movement guards. One graph scan creates mixed-only originals; separate company sale/plan unchanged. Shared SupportsCompanyGraphRoots handles absent vs purchased exact supplier proof, fresh snapshot validates complete set. One transaction/receipt, raw formula unchanged, no supplier write. Actual fact including 0, linked/stage/special formula/complex families and limits remain.

<a id="s01-accept-a1282"></a>

- [ ] **№A1282 · №11 · Материалы: фильтр групп поставщиков без полной предварительной VM-подготовки · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Cold exact source, old global supplier order/membership/sums MaterialsProjection.SupplierGroups, header only for qualifying native children. Format only visible matches/headers before first viewport+4; nonmatches deferred private slots never reach ItemsSource; same factory fills background. One PositionMatches predicate and shared MissingFlags for row/tiles/raw; preserve Work/components/zero fact, prelinked parents, owner/lease/editor/cursor and binder. Active КП hierarchy/merged same/sup_same still require full index, live speed separately.

<a id="s01-accept-a1283"></a>

- [ ] **№A1283 · №08 · Слияние записей каталога с нативной историей цен, без позиций · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Both physical position ranges empty and native 7-column history bounds/cap ≤256 exact; no unknown inbound FK, history IDs/optional contract IDs/FLOAT bits/nullable purchase/UTF16 date+ticks. Fresh explicit confirmation counts, shared typed queue/old redirect kernel restricted to captured source history IDs, exact affected count/source empty and old log+DeleteRoot. One receipt source deletion and target actual history digest, terminal exact union/unchanged destination, no doc DML/no fake Undo. Actual linked position redirects remain blocked pending document owner/signed/fact/stage/inbound proof.

<a id="s01-accept-a1284"></a>

- [ ] **№A1284 · №13 · Вставка таблицы с новой номенклатурой в пустое КП · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Known catalog picker already connected. External ordinary Ctrl+V accepts missing/new or existing canonical catalog keys; existing first-section ApplyAddCatalogFirstSection and unique gap/CatalogSuffix codec, same typed receipt for section/position/catalog ordinal namespaces and actual ID map. Undo/Redo preserves shared generated cards and exact map, no fresh creation on redo; positive contract ID scope and known-card wire unchanged. Internal/family/formula missing-key cases stay closed.

<a id="s01-accept-a1285"></a>

- [ ] **№A1285 · №15.1 · Общая проверка native суммы для всех четырёх режимов СМР · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Actual authoritative same warm mixed qty/sale+article route no longer skips raw ClientBasis verification in sum/percent. All four SMR modes same exact TryAdvance+TryReprice incl changed fixed SMR/percentage and PNR/transport header. Supplied wrong native owner or one-bit wrong expected FLOAT cannot silently fall back; old no-source sum/percent route unchanged. No SQL, no changed arithmetic/no new UI admissions. Full false/absent row display needs coherent contractual sum semantics and raw preview publication in every consumer; not changed piecemeal.

Общие проверки A1280–A1285: Windows-target Release App.Checks 141 warnings / 0 errors; Pilot.E2E build 1 warning/0 errors; RuntimeSetup CLI 3 warnings/0 errors. Core.Tests адресный фильтр 616/623 PASS, 0 skipped; 7 прежних source checks, новых нет. При общей сборке исправлено только пересечение имени локальной переменной и соответствующие текстовые assertions, semantic guard unchanged. Live WPF/SQL, скорость, двухклиентская приёмка, admin CLI/DDL NOT RUN; рабочая БД не открывалась.

<a id="s01-accept-a1286"></a>

- [ ] **№A1286 · №11 · Материалы: группировка одинаковых с активным фильтром · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Cold same/sup_same exact global prior MaterialsMerge.Groups/MaterialsSupplierGroups. Eligibility ANY native member, group Name equals first member so self name-match equivalent absent other restrictions. Single common MergedHeader/MergedPosition/AddMerged for both modes, collapsed children and nonmatches private slots, real visible matching rows and exact full headers/totals before rest. Owner/lease/editor/cursor and index unchanged. Active КП section/child hierarchy needs full materialization; live speed separately.

<a id="s01-accept-a1287"></a>

- [ ] **№A1287 · №13 · Первая внутренняя формульная вставка с новыми ключами · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Empty КП permits missing keys only exact frozen same-nonce/epoch native four-cell formula leaf or complete same-publication ordered family witness, explicit review lists missing keys and shared cards retained on Undo. Existing A1284 generated section/positions/catalog ordinal envelope and bulk writer, unique key gap/native OUTPUT, child-first own Undo/Redo. No flattened/altered/incomplete/foreign source or unreviewed keys. Known/external routes unchanged; plain-only no retained native witness, nested/unproved families and unsupported dynamic references remain.

<a id="s01-accept-a1288"></a>

- [ ] **№A1288 · №04 · Смешанная XLSX-книга при фактическом закупе · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Old dedicated Excel route plan editable / fact read-only, writes positions.purchase_price; inline m_ucost with fact stays blocked. Ordinary standalone+company exact mixed-only plan behind invoice incl fact 0, shared native range before/after journal/owner and supplier/cat/proc proof, raw FLOAT bits distinguish NULL/zero/neighbor, two prices one graph transaction/receipt/Undo. Explicit H fact read-only, edited fact rejected, existing preview preserves actual UCost/MCost and never paints planned number as fact. Actual fact never DML; linked/staged/families/requisites/caps remain.

<a id="s01-accept-a1289"></a>

- [ ] **№A1289 · №09 · Возврат в КП при двух ещё сохраняемых правках одной строки · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact КП→warm Материалы/Сводная qty↔sale same root (both orders)→КП after canonical local pair image prepared, before SQL ACK. Two actual typed tokens/receipts exact native maps/cursor/row/first local draft only while cost owner current. Shared AcceptedCostVisits display-only lease across observed visits and ExactWarmPaints; no new input rights. Retain first actual own token + borrowed complete pair renders canonical amount, section and header directly; no repeated formula/SQL. Unknown/peer/revocation fallback. Navigation before local image ready, reverse/other destination, dependent repeats/linked/cold remain.

<a id="s01-accept-a1290"></a>

- [ ] **№A1290 · №12 · Сверка ПНР, транспорта и расходов при СМР по позициям/системам · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Single already-admitted direct ruble article in pos/systems uses same exact warm native ClientBasis+verified header receipt as sum/percent; derived SMR unchanged, canonical TryReprice, КП rows retained, removes full parent/Totals fallback using existing one native header SELECT and metadata. Header-only continuation retains verified basis for next single ACK/own Undo/Redo; explicitly no new mixed writer/Opening admission. Nonwarm/multi-article FIFO remains.

<a id="s01-accept-a1291"></a>

- [ ] **№A1291 · №08 · Слияние каталога с одной защищённой обычной позицией · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Source ONE ordinary standalone company-free unsigned root, no formulas/area/extra/stage/children/act/proc/movement/shipment/linked owner; target zero positions/history, source history zero. Fresh authoritative Snapshot explicitly shows actual object+KP IDs/labels, section, native position/name/unit/ID, user Yes/No confirms link-only. Shared OwnedIdentitySql and RequireIndependentExchangeRows standalone native predicate, exact named acts empty range, full native row/price/purchase/order/work fields, owner shared scopes + actual Position identity/membership exclusive and catalog_item_id CAS. Old redirect kernel bounded by actual position ID+source FK, affected count1; source empty then old master delete, exact before/terminal leaf and both catalog cards+history/positions range proof, no position fields changed, no fake Undo. Existing exact admin setup optional kind, no DB/DDL run. Linked/staged/company/multiple positions and mixed histories remain.

Общие проверки A1286–A1291: Windows-target Release App.Checks 149 warnings / 0 errors; Pilot.E2E build 1 warning/0 errors; RuntimeSetup CLI 3 warnings/0 errors. Core.Tests первый адресный прогон 582/594, один source assert сработал на слово ItemsSource в комментарии (не коде); комментарий уточнён, повтор по тем же бинарникам 583/594 PASS, 0 skipped; 11 прежних сбоев, новых нет. Live WPF/SQL, скорость, двухклиентская приёмка, admin CLI/DDL NOT RUN; рабочая БД не открывалась.

<a id="s01-accept-a1292"></a>

- [ ] **№A1292 · №13 · Первая внутренняя вставка обычных строк и семейств без формул · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact native leaf or complete direct family proof retained independently of formula candidates in the source КП; one existing native bitset, no new SQL/query or parallel map. Same publication/nonce/epoch/ordered native family, explicit review of new catalog keys, existing first-section receipt and Undo. Shared ComponentFormulaMap for empty child source comparison, exact terminal bytes unaffected. Nested, unsupported references, foreign or unproved sources remain blocked.

<a id="s01-accept-a1293"></a>

- [ ] **№A1293 · №11 · Материалы: холодный экран при иерархической фильтрации КП · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact native section eligibility requires allowed system and any matching root/direct child; self or child match retains parent including collapsed; child only expanded and own match. Shared SystemMatches/PositionMatches, KpBands, original ordering, header totals and factory. Unmatched private slots deferred, real viewport+4 then background. Borrowed/non-native sources remain; live speed not measured.

<a id="s01-accept-a1294"></a>

- [ ] **№A1294 · №04 · XLSX обмен на 2500 исходных строк · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Existing SqlFeedSnapshot.MaxLargeRows replaces 2048 source-row cap: up to 2500 original rows, >2048 max 256 changed fields, prior full 2048 plan batch retained. Same complete native guard, range/byte/scope budgets, one receipt and Undo; 2501 original or 257 wide edits rejected. No new SQL. >2500 and combined supplier/price composition remain.

<a id="s01-accept-a1295"></a>

- [ ] **№A1295 · №09 · Возврат Материалы → КП → Материалы до ответа SQL · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact warm qty→sale and sale→qty same ordinary root after local combined image prepared; shared AcceptedCostVisits with A1289, actual two FIFO tokens, native owner/checkpoint, existing MaterialAggregate/contract renderer and own Undo. No new SQL or third writer. Summary reverse, third tabs, pre-image-ready switching remain.

<a id="s01-accept-a1296"></a>

- [ ] **№A1296 · №08 · Объединение каталога с двумя независимыми позициями · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Same rename→merge, reviewed exactly 1–2 ordinary independent native leaves of one unsigned standalone КП to empty target, both histories empty. Single owner and independent batch guard, exact ordered IDs CAS using old redirect, one transaction and terminal receipt; both labels/sections shown, all other row values unchanged. No new Undo beyond old behavior. More rows/owners/dependencies remain blocked.

<a id="s01-accept-a1297"></a>

- [ ] **№A1297 · №12 · Повторный ввод ПНР при СМР по позициям и системам · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Two already-admitted same PNR writes (including net restore), exact linked ordered receipt, reject silent/foreign events; shared Reviewed/verified header and TryReprice, unchanged derived SMR; one terminal header read and no full КП/Итоги reload, basis retained for own inverse. Different header fields remain outside admission.

Общие проверки A1292–A1297: Windows-target Release App.Checks 134 warnings / 0 errors; Pilot.E2E build 1 warning / 0 errors. Core.Tests 521/522 адресных проверок, 0 skipped; 1 прежний source assertion SharedSaleReusesTheInFlightCostCalculationAndPublishesOnlyItsCurrentFrame. Первый прогон обнаружил 3 регрессии строгой повторной сверки source map (исправлено), 8 несовпадений Undo из-за мутации тестовой фикстуры (исправлено); повторная общая сборка и проверки прошли без новых сбоев. Live GUI/SQL/админ подготовка NOT RUN.

<a id="s01-accept-a1298"></a>

- [ ] **№A1298 · №01 · Разворот более ранней собственной группы в текущем сеансе · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Latest matching own collapse retained in _scopedUndo can be explicitly expanded even below unrelated history, only exact current image, group/created IDs/edges and immutable V2 payload verified by own operation/session/hash in existing Snapshot. No name scan or new journal; reuse existing RequireStored and typed expansion, new ordinary Undo rather than pop unrelated top. Reject later same-named foreign service section and foreign owner. Top Ctrl+Z/Redo unchanged. Restart, foreign and evicted history lack proven locator/stable user/session.

<a id="s01-accept-a1299"></a>

- [ ] **№A1299 · №08 · Объединение каталога с пакетом до 52 независимых листов КП · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Same A1296 ordered exact native leaf route bounded by existing 998-domain scope (9+19*52=997). One owner, one graph batch, explicit reviewed scrollable existing confirmation lists all actual labels/IDs, one CAS and receipt; 53 refused as whole. Different owners, company, history/links and greater count remain blocked.

<a id="s01-accept-a1300"></a>

- [ ] **№A1300 · №09 · Возврат Сводная → КП → Сводная до ответа SQL · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Both qty→sale and sale→qty exact ordinary root, local combined image prepared. One common CaptureReverseCost/CaptureReverseCostReturn/AcceptedCostVisits now serves Materials and Summary, respective real tokens and prepared projection, same canonical money/aggregate renderer, no SQL or new writer/third admission. Retain original slot/Undo and recover on refusal. Pre-image-ready, other tabs and cold/linked series remain.

<a id="s01-accept-a1301"></a>

- [ ] **№A1301 · №11 · Смена фильтра во время открытия Материалов без потери выделения · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Stop old tail but keep latest exact read-only collection/selection and edit fence even synchronous ItemsSource events. Same immutable complete MaterialsVisibleRows refilter off Dispatcher with latest request and native identity; no repeated formatting/index/SQL. Final surviving row references, selected/current cell and pixel anchor via shared GridViewportOffsets+SummaryViewportAnchor.Offset; removed anchor falls back. Navigation/failure cancels lease. Changed filter awaits completed local index, other windows/borrowed source/live remain.

<a id="s01-accept-a1302"></a>

- [ ] **№A1302 · №12 · Точечная сверка одиночного начисления особой формы КС-2 · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Already admitted single special financial ПНР/transport/SMR MAIN/DS reuses exact complete native graph captured by current ReadEditable. Existing MatchLinkedChargeReadback verifies form tag, owner/quantity graph/agreement aggregate and exact receipt; removes five repeat SQL commands fallback, no write admission change. Same own Undo/Redo, changed/unknown/initial/gross-adjusted/plain special without graph and grouped fallback remain.

<a id="s01-accept-a1303"></a>

- [ ] **№A1303 · №04 · Плановая XLSX-книга одного полного раздела ДС · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Legacy unlocked ordinary DS plan field, physical stage excluded. Exact unnumbered MAIN base, one complete native system, unsigned independent root set, no actual fact/children/stages/acts. Reuse ReadSummaryPlanBasis/SummaryLink + MatchesLinkedSummaryPlanSystem, graph owner/base/whole sheet and procurement IDs native proof, existing independent-root predicate and HOLDLOCK dependency ranges before/after/Undo; only purchase_price, no act/stage DML. Existing plan-v1 parser/preview, own receipt/Undo, explicit DS stamp; no sale/transport/supplier. Other forms and groups remain.

Общие проверки A1298–A1303: Windows-target Release App.Checks 149 warnings / 0 errors; Pilot.E2E build 1 warning / 0 errors. Core.Tests 450/453 адресных проверок, 0 skipped; 3 прежних source assertions (EmbeddedCostReadbackProjectionSourceTests ×2, ScopedEstimateTabDraftSourceTests ×1), новых сбоев нет. Live GUI/SQL/админ подготовка NOT RUN.

<a id="s01-accept-a1304"></a>

- [ ] **№A1304 · №02 · Перенос плановой закупочной цены при введённом факте · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Legacy reviewed positions.purchase_price with same/no donor supplier, existing canonical native procurement fact ≥0 including zero, no supplier change. Shared prior rate transfer graph/receipt/Undo; exact cost_price dependency (NULL/zero/adjacent FLOAT and other native tuple distinct), fact never written, no additional RTT, preserve local formula other keys and procurement supplier/id/name/actor/time. Noncanonical invoice/order, paid/due, linked movements/stages/components and supplier switch remain.

<a id="s01-accept-a1305"></a>

- [ ] **№A1305 · №04 · Плановый XLSX сразу для нескольких полных систем ДС · 24.12.2026 · CODE READY, live acceptance NOT RUN.** A1303 exact one-system guard generalized to shared MatchesLinkedSummaryPlanSystems (old clear wrapper delegates); unique native positions/proc IDs, same unsigned ordinary DS and base, full each system membership and incoming edges in one graph scan, existing range/composition/receipt/Undo, raw formula unchanged. No sale/transport/fact edits, other forms remain.

<a id="s01-accept-a1306"></a>

- [ ] **№A1306 · №09 · Мгновенный обратный переход до готовности локального расчёта · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Materials/Summary→KP second qty/sale→same cost before local combined worker completes, both orders. Shared accepted typed second token/money lease armed after accepted.PricePreview, first honest frame while local worker prepares canonical pair, publish latest exact owner/generation/visit/receipt without waiting SQL. Refusal/unknown/stale suppress projection and dependent next write; no third writer. Forward KP→cost→KP before worker and other series remain.


<a id="s01-accept-a1308"></a>

- [ ] **№A1308 · №08 · Объединение каталога с позициями двух разных КП · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Existing exact ordinary standalone unsigned leaf merge now ≤51 total in two individually proved owner scopes (one owner ≤52). One shared ReadOwnedIdentity and indexed act absence over exact IDs, per-owner existing independent graph batch; native IDs ordered CAS and one receipt, explicit grouped review. No other row changes; third owner/company/signed/history remain. Used legal company fields blocked: live KP/KS prints read current master fields, not independent historical snapshots.

<a id="s01-accept-a1309"></a>

- [ ] **№A1309 · №12 · Сверка одиночного начисления особой формы без финансовых ключей · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Current ReadEditable proves actual native storage key absence, not unreviewed false; same MatchLinkedChargeReadback+native tag/owner/quantity graph/receipt/inverse. Removes one duplicate command with owner+act SELECTs, storage appeared/changed/unreviewed falls back. No writer change. Initial/adjusted/grouped remain. №15.1.5.1 not changed: CPython per-row 2.67 vs unrounded contract aggregate 2.68 must not be conflated, all pending/aggregate/Undo parity not yet proved.

Общие проверки A1304–A1309: Windows-target Release App.Checks 149 warnings / 0 errors; Pilot.E2E build 1 warning / 0 errors. Core.Tests 537/538 адресных проверок, 0 skipped; 1 прежний source assertion SharedSaleReusesTheInFlightCostCalculationAndPublishesOnlyItsCurrentFrame. Первый прогон 531/538: 5 прежних source checks подтверждены на базовых исходниках и исправлены адресно по фактическим общим guards, 1 текущий assertion anchor обновлён под shared helper; повторный прогон без новых сбоев. Live GUI/SQL/админ подготовка NOT RUN.

<a id="s01-accept-a1310"></a>

- [ ] **№A1310 · №05 · Удаление приватной доппозиции при независимых формулах других строк · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Unsigned KS-2 exact positive manual total, selected private extra formula-free; paid, exact zero price or saved zero qty under existing native full financial/line proof. Surviving independent valid local arithmetic matches native qty via shared ActQuantityInput; no rewriting formulas. Existing irreversible user-confirmed DeleteExtraLineCore and terminal exact line/financial/VAT/KS3 proof; @/stale/invalid formulas, shared/peer/procurement/allocated/signed and changed hierarchy remain blocked.

<a id="s01-accept-a1311"></a>

- [ ] **№A1311 · №04 · Плановая XLSX-цена ДС при наличии фактического закупа · 24.12.2026 · CODE READY, live acceptance NOT RUN.** A1305 complete ordinary DS systems no acts/stages: plan behind actual fact incl 0 via shared A1288 native supplier/fact stamp, unchanged actual/fact/supplier/proc IDs/catalog, same root range/graph before/after journal/own inverse. Workbook fact readonly, preview keeps actual invoice, field-only DML and one receipt/Undo. Numbered MAIN, signed/acts/family/formula/other fields remain.

<a id="s01-accept-a1312"></a>

- [ ] **№A1312 · №09 · Мгновенный прямой возврат в КП до готовности локального расчёта · 24.12.2026 · CODE READY, live acceptance NOT RUN.** KP→Materials/Summary qty↔sale same root→KP immediately before local cost worker ready, both orders. Shared ArmAcceptedPairReturn/AcceptedCostVisits only after actual accepted native pair tokens, retain first honest frame then exact combined image before SQL ACK via same carried proof; strict write gates, no third writer. Refusal/unknown prevents dependent second SQL/Undo. Other destinations/long/cold/linked remain.


<a id="s01-accept-a1314"></a>

- [ ] **№A1314 · №15 · Сверка серии количества КП с организацией без повторных owner/row SELECT · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Existing admitted 1–128 independent own literal company qty incl single Undo/Redo uses exact sparse native map + AfterOwnCompanyQuantities once. ReadEstimateCellIdentity distinct admission checked once for whole series, individual persisted generated artifact and exact native row/formula/catalog/receipt proof retained, normal writer guards unchanged. Receipt-review subroute 3N→N+1 commands (128:384→129, 255 fewer); no new SQL/write admission. Mixed company sale/qty FIFO remains blocked.

<a id="s01-accept-a1315"></a>

- [ ] **№A1315 · №06 · Окончательное удаление пустого обычного этапа из корзины · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Existing explicit Forget confirmation and ForgetCore DML delete only Trash record. Requires exact prior S-01 stage-delete immutable receipt + audit old ID/trash ID/native title/object/user marker, UTF8 receipt digest and UTF16 current native payload, notification epoch and exact row/physical absence/externals. Shared live group scopes, StageRestore protected native parent/other unsigned stages, postjournal recheck. Legacy/unproved, nonempty/signed/foreign/company/legal and multi-root remain closed; no Undo or unknown replay.

Общие проверки A1310–A1315: Windows-target Release App.Checks 145 warnings / 0 errors; Pilot.E2E build 1 warning / 0 errors. Core.Tests 697/700 адресных проверок, 0 skipped; 3 прежних source assertions (2 KsExtraAsyncAndStagePermissionSourceTests воспроизведены на базовом коде, 1 SharedSaleReusesTheInFlightCostCalculationAndPublishesOnlyItsCurrentFrame), новых нет. Live GUI/SQL/админ подготовка NOT RUN.

<a id="s01-accept-a1316"></a>

- [ ] **№A1316 · №05 · Удаление приватной доппозиции с собственной независимой формулой · 24.12.2026 · CODE READY, live acceptance NOT RUN.** A1310 full positive manual payable proof now also allows selected private extra exact stored independent arithmetic matching qty (paid, +0 price or +0 qty). Same parser, old irreversible native delete and user warning/whole line financial terminal proof; no formula DML/Undo change, exact display/current SQL formula. Every @ link anywhere, stale/invalid formula and shared/peer/proc/alloc/signed remain refused.

<a id="s01-accept-a1317"></a>

- [ ] **№A1317 · №04 · Плановая XLSX-книга номерного приложения · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Shared OnlyLegalPlanWorkbookOwner handles exact numbered MAIN Number/Annex+Agreement row version, SummaryLink no base, complete native system set/ordinary roots and NULL fact with native no incoming child DS/stage/acts/links/signed. Existing ReadSummaryPlanBasis + one graph/receipt/own inverse, raw formula unchanged and exact owner stamp, no additional SQL/sale/transport/fact admission. Numbered MAIN actual fact and unnumbered MAIN remain.

<a id="s01-accept-a1318"></a>

- [ ] **№A1318 · №11 · Поиск КП во время холодного показа таблицы · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Actual TextChanged during mounted read-only prefix stops obsolete tail (including synchronous ItemsSource events), preserves exact source/current/selection until same native request/owner/cursor full projection; latest raw match off UI via existing EstimateSearchIndex/GridSearchRequestSlot and common final folds/GridViewportOffsets anchor. A→B→clear and foreign cursor/owner checked; no new query/timer/writer. Before mounted source previous full path, final VM fold remains UI; live separate.

<a id="s01-accept-a1319"></a>

- [ ] **№A1319 · №15 · Пакетная сверка 128 квитанций количества КП с организацией · 24.12.2026 · CODE READY, live acceptance NOT RUN.** A1314 one owner and per-operation payload read becomes one bounded ordered batch up to 128; shared existing VerifyRootTextBatch SQL/decoder ReadSingleRowProofBatch/DecodeSingleRowProofBatch. Exact version/outcome native session/hash, ordinal bounds/order, duplicate/missing, verified native byte length and per-command DecodeProof/nonce/epoch/ID/receipt bytes; all company payloads required or fallback, text route partial verified set/incoming links unchanged. Receipt-review subroute 129→2 SQL commands (prior 384), native rows/terms/owner/writer unchanged.

<a id="s01-accept-a1320"></a>

- [ ] **№A1320 · №09 · КП → Материалы → Сводная с двумя принятыми правками одной строки · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact warm prepared and unchanged Summary aggregate/amount/native originals, vacant supplier, owner/cursor/floor/filter/rows and no edit/draft/busy, both qty/sale orders before or after combined local worker. Shared AcceptedCostVisits/KeepAcceptedMoney/ProjectSummary and already computed canonical contract image; no new query or third writer. Stale checkpoint retires lease, restoring cursor cannot revive preview. Reverse via Summary and cold/linked remain.

<a id="s01-accept-a1321"></a>

- [ ] **№A1321 · №06 · Окончательное удаление этапа с нулевыми независимыми позициями · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Same prior durable deletion receipt and exact native frozen stage payload, flat independent ordinary roots qty=0/NULL; no source/parent/formula/manual-area, section/header zero, finite rates, old ID and incoming system/position/stage/act/proc/shipment/movement/m2 exact proof with shared SystemDependencyProbes and reviewed native indexes. Existing explicit irreversible confirmation and ForgetCore delete only trash, current parent/group and external absence proof retained. Nonzero/nested/legal/company/linked/legacy remain.

Общие проверки A1316–A1321: Windows-target Release App.Checks 145 warnings / 0 errors; Pilot.E2E build 1 warning / 0 errors. Core.Tests 779/782 адресных проверок, 0 skipped; 3 прежних source assertions (2 KsExtraAsyncAndStagePermissionSourceTests, 1 SharedSaleReusesTheInFlightCostCalculationAndPublishesOnlyItsCurrentFrame), новых нет. Live GUI/SQL/админ подготовка NOT RUN.

<a id="s01-accept-a1322"></a>

- [ ] **№A1322 · №04 · Плановая XLSX-цена номерного приложения при факте · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Reuse same legal workbook fact capture+owner-specific stamp, existing independent-root native supplier/catalog and exact actual fact bits (incl zero), before/after journal/own inverse. DS unchanged, legal main marker distinct, read-only fact column; plan-only DML/one receipt/Undo. No extra SQL. Unnumbered MAIN, signed/acts/families/formulas/sale/transport and supplier mutation remain.

<a id="s01-accept-a1323"></a>

- [ ] **№A1323 · №09 · КП → Сводная → Материалы с двумя принятыми правками одной строки · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Both same-root qty/sale orders before or after combined local worker, exact warm prepared Materials aggregate/amount/native originals, no busy/draft/edit, unchanged row owner/cursor/floor/filter. Shared CaptureWarmThird/AcceptedCostVisits and canonical MaterialAggregate/contract image (other third route A1320); no new SQL/third writer. Wrong checkpoint retires lease, no resurrection. Reverse cost→KP→other cost and cold/linked remain.


<a id="s01-accept-a1325"></a>

- [ ] **№A1325 · №06 · Окончательное удаление последнего обычного ненулевого этапа · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact literal flat independent positive native qty, no stage_src/formulas/area/children; finite rates and zero stage/system charges. Durable original 3-target stage-delete receipt has before membership hash([oldId]), after hash([]), no parent money targets; current group/Money/parts empty. Thus original ordinary deletion preserved parent native amounts, no historical reconstruction. Same removed native IDs/probes and ForgetCore; only Trash DML, current exact parent pre/post. Nonzero sibling/rest/recomputed/opaque or signed remain refused.

<a id="s01-accept-a1326"></a>

- [ ] **№A1326 · №15 · Тёплый номерной MAIN → Сводная без повторного финансового графа · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Existing common UnchangedSummarySource proof for exact numbered legal MAIN no acts/stages, same owner/epoch/complete cursor/kinds/nonce and immutable graph. Fresh SummaryPlanIdentity+link+LiteralTerms in same Snapshot one batch, plan-only role EstimateCells/SummaryLink, generic financial remains null; no transaction re-certification or new rights. After passive display 2→1 SQL commands, full identity+7 graph sets→identity+2 terms sets. Cold/changed/signed/stage/DS/linked remain fallback.

<a id="s01-accept-a1327"></a>

- [ ] **№A1327 · №13 · Перестановка позиций Материалов внутри физического этапа · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Existing MaterialsSectionOrder.Plan→SqlPositionOrderOriginal→SqlScopedOrderWrite for 1+ flat rows within same section, exact visible membership/order. Native stage_src all distinct positive or all NULL independent, no hidden/child/area/foreign, target/manual fixed sum/local acts excluded by same-owner native article source. Existing terminal dispatch + AppendAllocationsRead pre/post journal within same SQL reads, exact stage/source qty/allocation qty/parent/out flags invariant, existing scoped receipt/Undo, no extra RTT or peer-stage lock. Mixed/nonflat/cross-system/cross-stage remain closed.

Общие проверки A1322–A1327: Windows-target Release App.Checks 145 warnings / 0 errors; Pilot.E2E build 1 warning / 0 errors. Core.Tests 586/594 адресных проверок, 0 skipped; 8 прежних source assertions (MaterialsViewMenu ×2, ScopedSummaryFeed ×3, EmbeddedCostReadbackProjection ×2, ScopedEstimateTabDraft ×1), новых нет. Live GUI/SQL/админ подготовка NOT RUN.

<a id="s01-accept-a1328"></a>

- [ ] **№A1328 · №13 · Перестановка смешанных строк физического этапа · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Native stage_src NULL independent rows plus exact distinct positive linked IDs in one flat section, reuse A1327 MaterialsOrder/SqlScopedOrderWrite and own inverse/Redo. NULL not allocation under existing SqlServerStages.Undo; exact NULL/ID receipt dependencies and shared selected-stage AppendAllocationsRead pre/journal/terminal digest guard qty/source/parent. Reject duplicate/zero/negative source, hidden/incomplete/foreign/outside and native drift. No SQL or writer change; direct families and cross-section/stage remain.

<a id="s01-accept-a1329"></a>

- [ ] **№A1329 · №04 · Плановая XLSX-книга ненумерованного основного договора · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact ordinary complete systems under unnumbered legal MAIN, incl actual invoice zero/nonzero; same legal source, fact stamp and native atomic plan receipt/Undo. Old single-system clear gate stays numbered/DS, no broader mutation. Exact native MAIN annex string empty vs numbered vs null-for-DS and shared batched root range binary UTF16 equality+DATALENGTH. No incoming DS/stage/acts/area; supplier/fact unchanged, no extra SQL. Other linked documents/acts/families/formula/price remain.

<a id="s01-accept-a1330"></a>

- [ ] **№A1330 · №09 · Материалы → КП → Сводная и Сводная → КП → Материалы · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Both reverse warm cost origins before/after combined local worker, exact same ordinary root qty↔sale, actual accepted source slot/native aggregate witness and shared CaptureWarmThird/AcceptedCostVisits; owner/cursor/floor/filter and no editor, canonical combined image, wrong checkpoint retires lease. No extra SQL or third writer. Cold/group/components/Totals third and additional dependent input remain.

<a id="s01-accept-a1331"></a>

- [ ] **№A1331 · №08 · Объединение каталога с позициями нескольких КП без искусственного предела владельцев · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Same exact ordinary unsigned standalone KP native owner batch, remove 2-owner cap; early raw owner/object count and canonical scope budget ≤998 (4 catalog +19/leaf +3/KP +2/object). Up to 45 one-leaf KP same object, 41 distinct objects, 52 same owner; mixed actual budget, not KP size cap. Shared old grouped review, per owner graph and one indexed acts range, ordered CAS/one receipt/terminal; no history/company/legal/signed. Beyond budget and other shapes remain.

<a id="s01-accept-a1332"></a>

- [ ] **№A1332 · №15 · Тёплый обычный ДС → Сводная без повторного полного графа · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Shared UnchangedSummarySource+DecodeUnchangedLegalSummaryPlan for exact DS unnumbered MAIN base, no-act/no-stage/no other graph. Fresh generic IdentitySql + SummaryPlanIdentityAtEpoch + LiteralTerms same Snapshot, exact both identities/base/parent/annex, same owner/nonce/current complete cursor. Generic existing role after native predicate and distinct plan-only role over same graph; no new admission/provenance. 2→1 SQL commands, 9→4 resultsets, no duplicate wide graph. Changed/numbered base/stages/acts fallback.


Общие проверки A1328–A1333: Windows-target Release App.Checks 145 warnings / 0 errors; Pilot.E2E build 1 warning / 0 errors. Core.Tests 444/450 адресных проверок, 0 skipped; 6 прежних source assertions (ScopedSummaryFeed ×3, EmbeddedCostReadbackProjection ×2, ScopedEstimateTabDraft ×1), новых нет. Live GUI/SQL/админ подготовка NOT RUN.

<a id="s01-accept-a1334"></a>

- [ ] **№A1334 · №15 · Тёплый ненумерованный MAIN → Сводная по общему legal-pair снимку · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Same exact shared SupportsWarmLegalPair/MatchesLegalPair/TryCaptureUnchangedLegalSummary as DS, no acts/stage/other owners, same immutable source. Fresh generic owner plus separate plan owner/link/terms in one command, MAIN BaseAnnex SQL NULL (DS empty). Both existing roles retained, unnumbered workbook plan yes, numbered-only clear false, generic no plan. 2→1 calls, 9→4 resultsets, no duplicate wide graph, fallback on changed proof.

<a id="s01-accept-a1335"></a>

- [ ] **№A1335 · №04 · Замена точной локальной формулы плановой цены через Excel · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Same old numeric/blank update removes only target formula; exact native local arithmetic cache and all formula keys via existing CopyFormulaValuesMatch. Shared PrepareScopedPurchasePrice keeps raw map if target key untouched, otherwise removes only target key, preserves unrelated logical formulas, exact original bytes in own inverse. Capture native graph digest/target token and same field-only batch/one receipt; warning confirmed. Unknown/stale/referenced formula refused. No extra SQL.

<a id="s01-accept-a1336"></a>

- [ ] **№A1336 · №06 · Окончательное удаление пустого этапа с организацией из корзины · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Exact original stage deletion receipt, native full snapshot/digest, positive company matches current native parent object/company and no agreement, existing RequireNoExternalDependencies holds exact company row before and after journal plus shared Company Identity scope and stage/trash fences. Only Trash DML, no live document mutation. Nonempty company/linked/legal/signed remain, group restore needs multi-root typed mapping/receipt.


<a id="s01-accept-a1338"></a>

- [ ] **№A1338 · №09 · Третья независимая продажная цена после qty↔sale в тёплой cost-вкладке · 24.12.2026 · CODE READY, live acceptance NOT RUN.** KP qty→same-root sale or KP sale→same-root qty in warm Materials/Summary, then one independent ordinary other-root sale before ACK. Shared WarmOtherRootSale/ExactOpposingPrefix/ExactIndependentSaleTail and existing FIFO native scopes/receipts, actual ordered sparse mixed receipt includes distinct tail, cumulative canonical worker; no new queue or calc. First unknown/second refused prevents third SQL, foreign cursor/same root not admitted, own inverse. Reverse KP destination, third qty/repeated field/longer series remain.

<a id="s01-accept-a1339"></a>

- [ ] **№A1339 · №13 · Перестановка раскрытых полных семейств Материалов физического этапа · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Complete visible native KpBands root/child IDs, expanded direct family source/parent, no hidden/area/proc/fact and exact section. Shared KP EstimateDragPlan.PlacePositions moves selected full root families (possibly noncontiguous and mixed) as blocks; existing preview renumbers only roots. Same SqlPositionOrderOriginal/SqlScopedOrderWrite receipt/Undo, exact relative child rank/native source parent and own procurement absence proof, shared A1327 allocation digest pre/post. Collapsed/hidden/nested/cross-section/stage/manual/signed remain.

Общие проверки A1334–A1339: Windows-target Release App.Checks 145 warnings / 0 errors; Pilot.E2E build 1 warning / 0 errors. Core.Tests 658/663 адресных проверок, 0 skipped; 5 прежних source assertions (ScopedSummaryFeed ×3, SqlScopedPurchasePrice ×1, ScopedEstimateTabDraft ×1), новых нет. Live GUI/SQL/админ подготовка NOT RUN.

<a id="s01-accept-a1340"></a>

- [ ] **№A1340 · №05 · Защита общих позиций при нарушенной вложенности · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Complete 05.6: one shared native ordered hierarchy evidence in all S-01 extra delete paths including selected/zero/formula-dependent/whole-act, and old generic private delete/clone inverse. Positive unique nodes, parent-before-child/native order, NULL/0, exact system and owner, valid multiple roots; retained native child order and hidden nested/stage/act refs rejected, before/postjournal digest invariant. Reuses existing protected SQL batch and payable tree; no new roundtrip or legacy writer. Existing peer/signed/procurement/foreign/quantity retention unchanged.

<a id="s01-accept-a1341"></a>

- [ ] **№A1341 · №10 · Независимые изменения имён и единиц при собственной сверке · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Complete 10.4 for admitted ordinary text actions: exact pure-text prefix/same adapter original/nonce/owner/session and distinct native roots, common IdentityBurstReady + existing InputReadback lease/FIFO for КП/Материалы/Сводная. Same-row/native drift/foreign/inverse refuse, own Undo preserves peer other fields. Shared actual SQL membership fence retained: changing name/unit affects displayed group sets, no bypass. Complex group/linked/signed/reference and cross-tab warm extra input remain separate 10.6/10.7/09.7.4. Live two-client acceptance separate.


<a id="s01-accept-a1343"></a>

- [ ] **№A1343 · №11 · Сохранение активного редактора и ограничение только незагруженных команд · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Complete 11.4.3: shared OpeningGridRows exact read-only incomplete source only. KP sparse replace/remove verifies source/generation/editor before each delta, interrupted attempt does not fall back to destructive full rebind. Summary always exact source/realized editor/row transaction guards per structural mutation/selection/presentation, defer latest via existing Flush; Materials unconditional structural editor fence and recheck after chevron notification. Existing Totals scoped poll/edit fence and OneTime editors; KS CurrentGrid+ActSearchBlocked and dependent unpublished act commands. Navigation/search/zoom that do not need full data remain available. No additional SQL.

<a id="s01-accept-a1344"></a>

- [ ] **№A1344 · №15 · Свежие плановые данные при изменении состава или версии · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Complete 15.2.4.2: same tx/epoch reuse also requires exact current displayed candidate count/order/ID/native procurement identity/no-fact; retained and fresh operands bind exact root/plan/system/contract/epoch/object/name/unit and native fact, no same-price replacement shortcut. Mismatch → full current read; mismatch again prevents editable publication. Unknown procurement identity only fresh path. Existing exact current cursor/reference/kinds for warm graph, poll reload after checkpoint changes and Materials same-Snapshot batch/membership confirmed. Full native guard remains, no duplicate mechanism.

<a id="s01-accept-a1345"></a>

- [ ] **№A1345 · №15 · Полная сверка при несовпадении версии или финансовых правил · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Complete 15.4.5.2: full Estimate carries exact selected tag row/raw JSON, missing/NULL/duplicate distinguish, native VAT/discount. Canonical totals existing SELECT decoded terms callback, exact native header/rule gate for sparse/markup including owner/epoch/receipt/kinds, VAT bit/VatTop/mode/SMR%/fixed/discount/Pnr/transport; shared graph reuse gate remains even after full display fallback. Optional dependency/format/overflow/invalid-data proof refusal falls back to full native financial read, cancellation propagates. No extra SQL on authorized fast path; valid explicitly proved mixed article changes preserved.

Общие проверки A1340–A1345: Windows-target Release App.Checks 145 warnings / 0 errors; Pilot.E2E build 1 warning / 0 errors. Core.Tests 942/954 адресных проверок, 0 skipped; 12 прежних source assertions (8 ранее известны, 4 воспроизведены на базовом source). Первичная ошибка offline synthetic schema fixtures (discount column) и новый stale source assertion исправлены; повторный прогон без новых сбоев. Live GUI/SQL/админ подготовка NOT RUN.

<a id="s01-accept-a1346"></a>

- [ ] **№A1346 · №16 · Убрана плашка «Итоги не подтверждены» · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Complete 16.1. Removed XAML badge/empty space and notice-only dispatcher callback/state from EstimateTotalsPanel and EstimateView.CostTotals. TotalsSnapshotReady/grid.Tag edit protection, actual fault status and incomplete binding mask unchanged; no misleading confirmed values or new admission.

<a id="s01-accept-a1347"></a>

- [ ] **№A1347 · №16 · Незавершённый ввод отменяется при переключении вкладки · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Complete 16.2. Shared GridEditInteraction.TryCancelTabEditor cancels exact unsent active Cell and only its binding, idle row completion without cell commit, rechecks actual grid/source/item/editor before/after reentrant handlers. KP resets only exact LostFocus text/area, no clearing accepted slots or arbitrary reload. Shared preview mouse/focus/direct Checked for flat and contract tabs including physical ActGrid, header/charge unsubmitted reset preserves accepted native afterimage. Existing pending/unknown barriers retained when linked KS editor would be destroyed. Already accepted background receipt/FIFO/Undo unchanged.

<a id="s01-accept-a1348"></a>

- [ ] **№A1348 · №16 · Стабильная локальная сортировка КП и договоров по релевантности · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Complete 16.3. Actual bug PublishScopedObjectRows RemoveAll+Add sent opened object to end; replace in same slot. Same-mode refresh retains order/selection/expansion, local per-DB hash/mode within-year score after confirmed meaningful visit (≥45 sec +1, ≥5min +3, promote ≥2, cap16, half each14d). Apply only natural mode re-entry/reopen, stable ties/new SQL order, no immediate jump or SQL order write, Archive/DS/stage hierarchy unchanged. Existing settings store atomic close save.


<a id="s01-accept-a1350"></a>

- [ ] **№A1350 · №16 · Точечная публикация ввода КП и диагностика задержки · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Partial 16.4. Ordinary native KP after worker no longer repeats enumeration of 10–25k mounted canonical/UI rows/positions; reuse current section map/verified native sort-key ordinals, exact old fallback for group/draft/deferred/foreign. Source audit ordinary S-01 direct handlers on each main grid do not await SQL or have 500/650ms timer. Opt-in existing GMC_SMETA_STARTUP_TRACE_DIR records enter/next_input/editor_ready, cell commit and KP preview publish durations; no payload/default log or new event. Windows external timings and other actual bottlenecks remain, trace itself perturbs.

<a id="s01-accept-a1351"></a>

- [ ] **№A1351 · №05 · Проверка всех ссылок перед удалением нулевой позиции КС · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Complete 05.5 safety. Existing own/peer/signed/FK/procurement/owner/exact qty/native tree protection plus one bounded set-based incoming foreign/unrelated act formula candidate result in shared protected deletion batch before confirmation/DML and postjournal. Reuse ActQuantityFormulas.NormalizeStored exact ID token (prefix, leading zero, Unicode spaces, malformed), carry disappearing IDs through selected/formula/whole-act and generic inverse readback; reject unresolved references before deletion. No extra RTT / global lock or per-row SQL. Linked formula functionality remains 05.3/4, no unsupported delete enabled.


Общие проверки A1346–A1352: Windows-target Release App.Checks 147 warnings / 0 errors; Pilot.E2E build 1 warning / 0 errors. Core.Tests 616/628 адресных проверок, 0 skipped; 12 прежних source assertions (EstimateMutationGateCompletion ×6, KS extra ×2, Destructive ×2, VisibleTotalsTransport ×1, ScopedEstimateTabDraft ×1); новый устаревший settings source assertion обновлён; повторный прогон без новых сбоев. Интеграция disjoint Cells trace/cancel и missing System.Data.Common using. Live GUI/SQL/админ подготовка NOT RUN.

<a id="s01-accept-a1353"></a>

- [ ] **№A1353 · №14 · Договорная сумма после зависимой правки Материалов · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Complete 14.3.1 admitted ordinary root scope; same PreviewContractInputs/EstimateEditPreview and canonical ClientBasis, source exact system/qty/price/rule/owner. Both qty→sale and sale→qty, own inverse and cross-tab common AcceptedMoneyImage, 4 SMR modes, VAT/rounding/discount and full canonical Totals parity. Group/components/stage cases remain separate 14.4/5/7/8.

<a id="s01-accept-a1354"></a>

- [ ] **№A1354 · №14 · Договорная сумма после зависимой правки Сводной · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Complete 14.3.2 admitted ordinary root scope; common PreviewContractInputs previously did not validate literal touched Summary rows; now SelectSummaryPreviewRows checks unique exact ID/system/qty/price and existing formula/graph gates. Equal aggregate alone insufficient. Same canonical arithmetic/own inverse and cross-tab tests as A1353; group/stage cases separate.


<a id="s01-accept-a1356"></a>

- [ ] **№A1356 · №10 · Раздельная защита закупки и комплектующих при смене вида строки Сводной · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Complete 10.3 ordinary admitted matrix: separate exact native procurement/component expectations and owner for company and standalone no-child/no-proc and family/retained canonical purchase incl actual fact zero. Same before/after/own inverse native receipt, q.* supplier/buy_name/touch/raw fact and child digest preserved, same SummaryRowSale/actual UCost; no purchase DML or old text fallback reclassification. Dirty/invoice/order/issued/movement/act/stage/legal/area/opaque remain 10.7 and other explicit protections.

<a id="s01-accept-a1357"></a>

- [ ] **№A1357 · №13 · Внешние ссылки перед удалением физических строк КП · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Complete 13.7.1 safety for all admitted structural physical position/section delete and own inverse: root/clipboard/first section, copy section/KP, specification append, position→section, expand area. Shared one exact native batch check before DML and after receipt reuses incoming @ formula reader and m2_sys parser, including foreign/orphan owner, actual deleted ID set not retained existing sections. Existing FK/owner/signed/native shape checks unchanged, no UI scan or per-row SQL. Unadmitted deletion functionality 13.7.2/stage lifecycle 06 remains.

<a id="s01-accept-a1358"></a>

- [ ] **№A1358 · №11 · Сохранение выделения и фокуса при добавлении порции в основных таблицах · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Complete 11.4.1 current five actual staged main grid routes. KP sparse/structural refresh resolves selected unique identity in existing selection pass; Materials exact same-index refs and rebuilt rows/loans use common keyed state, Summary and Totals same shared, KS real prefix input wins over stale cache. Temporary actual mount callback, ambiguous keys reject, exact source/current cell/template guard. No new editor lock/SQL. Future auxiliary window integration remains 11.3.3, P2 separate.

<a id="s01-accept-a1359"></a>

- [ ] **№A1359 · №11 · Сохранение прокрутки при догрузке основных таблиц · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Complete 11.4.2 current five main grid staged routes. Shared GridViewportOffsets keyed pixel anchor for Summary/Materials/Totals loan/shape, KP existing unique identity pass (no second search), KS actual input on new prefix retains precedence. Warm append exact source, duplicate keys fail, deferred scroll guard exact source/template/current cell, no stale overwrite or fabricated row. Future auxiliary windows remain 11.3.3, live WPF separate.

<a id="s01-accept-a1360"></a>

- [ ] **№A1360 · №09 · Возврат КП ↔ Материалы с независимыми принятыми правками · 24.12.2026 · CODE READY, live acceptance NOT RUN.** Partial 09.7.1. Common AcceptedCostVisits retains KP qty→Materials independent sales B…K and reverse Material sale→KP qty/price another root, exact native fields/token/receipt/owner and canonical row/section/header before/after worker; repeated return reuses Material aggregate and exact old-visit settlement only same native snapshot/token. Single sale/plan display loan after revisits no new admission. Remaining actually admitted Materials purchase_price A→KP independent price/work_price B needs reverse combined owner and exact plan token witness; not claimed full.

Общие проверки A1353–A1360: Windows-target Release App.Checks 147 warnings / 0 errors; Pilot.E2E build 1 warning / 0 errors. Core.Tests 864/873 адресных проверок, 0 skipped; 9 прежних source assertions (4 известны, 5 воспроизведены на базовом source). Первичная проверка выявила 3 устаревшие source assertions изменённых общих путей, они обновлены без production changes; повторный прогон без новых сбоев. Live GUI/SQL/админ подготовка NOT RUN.

Интеграция с независимым main 0b5a0c7: сохранены live-отчёт/diagnostic harness, производственные исходники и Core.Tests в точности совпадают с проверенным пакетом. Повторный Release App.Checks после объединения: 147 warnings / 0 errors. Диагностический Windows SQL прогон проведён отдельно другим исполнителем; результаты [S1_INPUT_BURST.md](S1_INPUT_BURST.md), не приёмка данного пакета.

<a id="s01-accept-a1361"></a>

- [ ] **№A1361 · №01.1 · Эталон адресной закупочной цены в связанном КП · 24.12.2026 · CODE DONE, live SQL PASS (technical), GUI acceptance pending.** На реальном КП с организацией, 5 этапами, 2698 позициями проверены два корня (без/с компонентом, с зависимой строкой этапа). Старый graph: 79255 native cells / 104795 domain scopes. Literal purchase меняет только одну native `purchase_price`, квитанция включает точный raw `formulas` witness. После старого и нового writer полный native graph равен ожидаемому, own inverse полностью восстанавливает. Сценарий воспроизводится `--runtime-linked-purchase-effect-check` на disposable copy. Никакой связи с рабочей БД.

<a id="s01-accept-a1362"></a>

- [ ] **№A1362 · №01.2 · Адресный typed financial writer внутренней закупочной цены · 24.12.2026 · CODE DONE (core), live SQL PASS (technical), UI not activated.** Exact same Snapshot root/native owner/header, local CAS including original formula map, `SqlWriteScopePlan` and existing `SqlFinancialGraphCommand` prepare/DML/journal/restore; explicit local scope 39 вместо 104795 (protocol/operation prefix separately). Unlocked company KP, ordinary root, exact absence of procurement/act/shipment/movement; stage copies and components unaffected by this literal purchase. Scope read seeks, scoped owner header, two SQL sessions A/B from same snapshot both confirmed (0.77s), stale overlap definitively rejected, foreign Undo refused, own Undo preserves peer, both restored. Initial page-lock deadlock eliminated without removing protected owner/state/identity/signature/receipt checks. Existing other financial commands unchanged. Core real tests 246/247, one unchanged baseline source assertion (`SummaryIndentForARegularSystemPositionDoesNotBlockIdentityInput`, expected `if(row.HasKids) return null;` absent on baseline); App.Checks build 0 errors. Next 01.3 connects same writer to shared FIFO/UI, 01.4 readback, later live all-fields and two-client UI acceptance.

<a id="s01-accept-a1363"></a>

- [ ] **№A1363 · №01.3 · Связанный КП: независимая literal закупочная цена и своя активная сверка · 24.12.2026 · CODE DONE (узкий маршрут), real WPF/SQL PASS по корректности, общий speed gate NOT PASSED.** Общий `CompanyRowAvailable/QueueCompanyRow/ScopedCellBurst/ContractCellSaveQueue`, exact same owner/nonce/cursor native purchase proof. Реальные 30 корней 30/30 (включая clear SQL NULL); actual positive ACK и read-only lease первой записи, same row blocked, независимый следующий editor consumed only own lease, все квитанции и SQL confirmed. Штатные Undo/Redo восстановили прежнюю закупочную цену/NULL, остальные 29 intact. 7 уже видимых next editor max 35,5 мс, scroll max 111,2 мс, Enter max 36 мс. Release build 0 errors, 18/18 targeted. Не означает все поля, cross-tab, peer refusal, конечную скорость.

<a id="s01-accept-a1364"></a>

- [ ] **№A1364 · №01.4 · Связанный КП: собственная серия обычных закупочных цен, точечная forward readback · 24.12.2026 · CODE DONE (узкий маршрут), real WPF/SQL PASS по корректности.** Same guarded own-only FIFO journal window, one native batch for actually affected roots, exact owner/terms/negative links, immutable ProjectCell overlay, only target purchase changed. Fallback canonical full read on any incomplete/foreign/mismatch; no replay. Trace `estimate_scoped_addressed_purchase_sparse`, 30/30 native verified. Settle 885–1416 мс вместо 4,18 с. Exact Undo/Redo correct via full fallback; sparse inverse and cost tabs remain open. Live overall speed acceptance pending.


<a id="s01-accept-a1365"></a>

- [ ] **№A1365 · №01.4 · Адресная сверка собственного Undo/Redo literal закупочной цены в связанном КП · 24.12.2026 · CODE DONE (узкий exact own-history), real WPF/SQL PASS.** Тот же native reader/immutable ProjectCell на текущем displayed basis, exact own inverse receipt и guarded one-operation feed, actual root proof same native, no historical rebase/peer overwrite; both Undo and Redo trace marker. Реальное clear/Undo/Redo, 30/30 exact; other 29 intact. 31/31 targeted combined. Mixed/foreign stale/receipt mismatch fallback. Остальные вкладки/price/qty и overall speed отдельно.


<a id="s01-accept-a1366"></a>

- [ ] **№A1366 · №01.4 · Материалы/Сводная: адресная сверка своей серии обычных закупочных цен · 24.12.2026 · CODE DONE (узкий same active cost tab), real WPF/SQL PASS.** Shared parent exact owned FIFO, same checkpoint, reuse native graph/projection and current roles/grid references, fallback for ambiguous/foreign/view change. 30/30 each actual WPF/native/receipt, both publication markers, settle ~1.0/1.1s vs 6.5/5.5s, visible next max 41.1/41.9ms. Area Summary purchase-only proof tested two actual roots with children, old/new full native graph/inverse exact, 39 vs 104795 scopes, independent 2 SQL sessions PASS, same/foreign Undo refused. Other cost fields, held readback in cost views, overall speed and acceptance separate.

<a id="s01-accept-a1367"></a>

- [ ] **№A1367 · №01.4–01.5 · Связанный КП: смешанные literal закупочные цены и примечания, один FIFO/точечная сверка · 24.12.2026 · CODE DONE (узкий 30 disjoint native roots), real WPF/SQL PASS.** 15 notes +15 purchase, both directions, same-root denied during actual own read lease, next independent opens. Complete exactFifo journal once over all writes (no subset publication); native purchase batch and existing note batch in same Snapshot, common document overlay, each exact receipt. 30/30 SQL, immediate note/price, mixed sparse marker, settle 1321ms vs 3728; visible next max 30.7ms. Full fallback any mismatch. Mixed Undo/Redo, other fields and scroll speed not claimed.


<a id="s01-accept-a1368"></a>

- [ ] **№A1368 · №01.5 · Сводная: немедленные групповые закупочные суммы и плитки · 24.12.2026 · CODE DONE (узкий qualified unfiltered KP), live WPF/SQL PASS.** Existing common exact decimal aggregate/row formula, immediate touched group, total and six tiles before native preparation, provisional draft rekey real operation with exact witness, no repeated aggregate worker. Actual 30/30 group/total/tiles and retained draft proofs, 30 trace markers, all native+journal exact. Unproven uniform/missing flags retain existing worker. Visible next max 44.9ms, full scroll/speed acceptance pending.

<a id="s01-accept-a1369"></a>

- [ ] **№A1369 · №01.5 · Связанный КП fixed stage: независимые literal цены клиента в едином FIFO · 24.12.2026 · CODE DONE (узкий admission + immediate root amount + exact full terminal), real WPF/SQL functional PASS.** Precomputed native eligible roots at same displayed checkpoint, 3/3 real first-attempt independent inputs while previous preparation/write pending. Same common reservation/FIFO sequential full graph prepare from positive own receipt, no weakened ownership or signed-stage gates. Each root price/amount immediate; complete Stage/graph terminal, exact receipts and own history, full native Same in actual snapshot. Background 22.8s full graph still slow; derived totals waiting, scroll max135ms, Enter max61.6. NOT finished speed optimization or all fields; targeted linked scope, canonical immediate derived totals, real Undo/peer/unknown and cross-tab remain.


<a id="s01-accept-a1370"></a>

- [ ] **№A1370 · №01.3 · Материалы/Сводная: независимая закупочная ячейка при своей активной native сверке · 24.12.2026 · CODE DONE (узкий same active cost tab), actual WPF/SQL PASS.** Same shared own InputReadback lease with real mounted exact candidate, same row denied with lease intact, next distinct consumes only unpublished own read, A+B immediately correct, 2/2 SQL+journal each tab, new checkpoint, shared sparse publication. Visible next 9.1/21.0ms; Enter max38.4/20.5, settle931/840ms. Others/foreign/signed/mixed remain guarded.

<a id="s01-accept-a1371"></a>

- [ ] **№A1371 · №01.3 · Материалы/Сводная: отмена нового черновика после прерывания собственной сверки · 24.12.2026 · CODE DONE (узкий), actual WPF/SQL PASS.** Old confirmed A retained; actual B opens same owned lease then CancelEdit(Cell/Row), no B reservation or journal, exactly 1/1 actual operation each tab, B unchanged native/display, mandatory A-read settles and checkpoint advances. No new queue; rejected/unknown protection retained.


<a id="s01-accept-a1372"></a>

- [ ] **№A1372 · №01.5 · Связанный КП: независимые наименование/единица с собственным catalog-aware Undo/Redo · 24.12.2026 · CODE DONE (узкий pure distinct native root FIFO), real WPF/SQL functional PASS.** Existing identity writer, exclusive membership and catalog guards retained, exact mounted root/owner/nonce scope, only pure text commands on different physical roots. Actual 15+15 30/30, own lease and same-root refusal, exact native catalog/journal/history/display, actual own Undo+Redo preserves other 29. Strict terminal history proof based on current native identity and actual generated catalog artifact incl inverse, no old MoneyFromStages blanket. Full readback retained, final speed budget not passed (p95 49.1 max52.1, Enter max62.6); no cross-field/catalog rebase or other tabs claimed.

<a id="s01-accept-a1373"></a>

- [ ] **A1373 — №01.3/01.5 — КП: серия клиентских цен обычных независимых корней с существующей закупкой и NULL-фактом — 24.12.2026 — CODE DONE (узкий функциональный сценарий), реальный WPF+SQL.** КП20066: 30/30 actual routed click/TextComposition/Enter, distinct physical roots, all exact shared FinancialRootSeries/CompanyRows/Preparation/ContractCellSaveQueue, immediate row price/amount, 30/30 actual native/ACK/journal, same authoritative sparse terminal. No per-tab writer. Реальная скорость отдельно: 20/30 strict budget, response p95 49.0 ms, next p95 69.1 ms, settle 8361.7 ms. Не считать общий latency PASS; оставшиеся UI pauses, canonical header/totals and mixed qty/sale/purchase remain №01.7.

<a id="s01-accept-a1374"></a>

- [ ] **A1374 — №01.3/01.5 — Материалы: серия закупочных цен корней с существующей закупкой и NULL-фактом — 24.12.2026 — CODE DONE (узкий функциональный сценарий), реальный WPF+SQL.** КП20066: 30/30 first-attempt editor/commit/canonical row price, cost, margin, exact same FinancialRoots basis + FIFO, 30/30 native/ACK/journal, retained existing procurement/supplier/fact and unrelated formulas. Parent sparse exact terminal, 1926.0 ms settle. 29/30 strict speed budget, response p95 37.2 ms, next p95 49.2 ms; cost-tab own sparse publication marker not observed (fall back remains). General latency and all other fields open.

<a id="s01-accept-a1375"></a>

- [ ] **A1375 — №01.6 — собственные Undo/Redo после точной серии клиентских/закупочных цен с существующей закупкой — 24.12.2026 — CODE DONE (свой последовательный inverse), actual WPF/SQL PASS.** On KP20066 two actual full 30-entry series; own last Undo then Redo for each grid, exact native before/after, other 29 root values unchanged in each, exact full authoritative history trace four times. No unknown replay, 80 actual SQL transactions begin/commit, no rollback and no XE loss. Disjoint peer/overlap/unknown must still pass separate two-client acceptance; no general safety claim beyond this proof.
<a id="s01-accept-a1376"></a>

- [ ] **A1376 — №01.3/01.5 — КП: смешанные quantity/sale/purchase на разных обычных retained-procurement NULL-fact корнях — 24.12.2026 — CODE DONE (узкий функциональный сценарий).** Реальный КП20066: 10+10+10, 30/30 editor_ready, commit, immediate canonical row amount, same common FinancialRootSeries/FIFO, exact native and persisted receipts, exact qty-key removal with unrelated raw formula map retained. Same row/text/formula creation/linked shapes remain outside. Strict ≤50 ms FAIL (16/30, next p95 63.4ms, response 50.0ms). Speed remains separate.

<a id="s01-accept-a1377"></a>

- [ ] **A1377 — №01.3/01.5 — Материалы: та же смешанная серия на независимых retained-procurement корнях — 24.12.2026 — CODE DONE (узкий).** КП20066 30/30 same captured canonical basis, immediate row money and quantity, exact FIFO ACK/SQL and raw formula witness, existing procurement/NULL fact untouched. Parent exact sparse; mixed cost-tab independent readback remains conservative full fallback. Strict speed 28/30, next p95 57.1ms, settle 1649.8ms.

<a id="s01-accept-a1378"></a>

- [ ] **A1378 — №01.3/01.5 — Сводная КП ordinary/unfiltered: same common quantity/sale/purchase retained procurement — 24.12.2026 — CODE DONE (узкий, real WPF/SQL).** 30/30 first-attempt, exact canonical row sums/margin, exact receipts, 30/30 native, same shared queue (no dedicated Summary writer). Strict speed 25/30, next p95 58.5ms, settle1582.2ms. Group/filtered/other sort/fact/signed/linked/same root remain separately guarded.

<a id="s01-accept-a1379"></a>

- [ ] **A1379 — №01.6 — свой Undo/Redo после смешанной серии трёх числовых полей во всех трёх вкладках — 24.12.2026 — CODE DONE (own sequential history).** 6/6 real history actions, last exact native value/raw map, other 29 unchanged each tab, full exact native history markers; 119 Begin/Commit, 0 rollback, 0 XE loss. Two-client overlap/unknown not claimed.

<a id="s01-accept-a1380"></a>

- [ ] **A1380 — №01.1/01.2 — общая проверка владельца: эквивалентные indexed absence probes — 24.12.2026 — CODE DONE (SQL shape).** On #20066 four actual same parameterized query A/B 72,639→10,190 logical reads (−86%), 115–149→32–49ms. Full Snapshot 53 documents six policies same old/new result 0 mismatch; 12/12 SQL negative/positive link/sign/act checks. Actual focused writer 61 owner RPC 10,204–10,791 reads (avg 10,222; avg36ms), old trace ~73k; native guards, journal and scopes unchanged. No claim independent UI acceptance.

<a id="s01-accept-a1381"></a>

- [ ] **A1381 — №01.4 — КП: канонический incremental distinct literal sale projection without full repeated fold — 24.12.2026 — CODE DONE (узкий exact projection).** One frozen canonical basis, 30 sparse price publish spans, changed root/section/parent and same Totals finalizer; eight round_rows×СМР combinations differential equal old full, unchanged rows retained; fallback for mixed/linked/invalid. Actual 30/30 row+receipt, response p95 40.2ms, settle3.732s vs prior8.362s (combined SQL+projection improvements), next p95 74.5ms (strict still FAIL), no overall latency PASS.

<a id="s01-accept-a1382"></a>

- [ ] **A1382 — №01.4 — Материалы: принять точное собственное purchase-only подтверждение из общей parent sparse read — 24.12.2026 — CODE DONE (same typed retained procurement).** 30/30 exact actual cost/journal, owner capture and prepared exact and materials_scoped_financial_plan_sparse markers all observed, no second full tab load needed for this proof; settle1.405s. Mixed qty/sale fallback open; strict speed 26/30, next p95 51.1ms.

<a id="s01-accept-a1383"></a>

- [ ] **A1383 — №01.3/навигация — смена документа при чистой первой загрузке с уже показанными строками — 24.12.2026 — CODE DONE (real WPF tree selection + SQL).** First KP39 early_rows=32, hold first after SQL but before authoritative publish. Before fix second native selection timed out from redundant OpenScopedEstimate idle guard; reuse exact CanLeaveScopedEstimate for passive opening only, cached/unsaved/unknown protections unchanged. After fix KP20066 selected, own header and totals published before releasing first, late KP39 read rejected. Held-test destination 1635ms not speed result; active write navigation still guarded.
<a id="s01-accept-a1384"></a>

- [ ] **A1384 — №01.1/01.2 — убрана эскалация адресной проверки до всей таблицы positions — 24.12.2026 — CODE DONE (SQL guard/range proof).** Реальная копия КП20066: 1954→27 logical reads, старый positions OBJECT X, новый OBJECT IX + один native PK KEY U, RangeS-S на ix_positions_parent_id и ix_positions_stage_src, отдельные contract stage/base ranges. Session A удерживает row56948, B independent row56949 проходит за 106ms; same row timeout 3098ms при 3s LOCK_TIMEOUT, обе сессии завершены без DML. Existing children 11789/11790, stage-linked 4485/4487 и contracts13/20/24 запрещены обеими формами, независимые allowed. Полная двухклиентская запись/Undo остаётся в 01.6.

<a id="s01-accept-a1385"></a>

- [ ] **A1385 — №01.1/01.2 — один exact native root proof batch — 24.12.2026 — CODE DONE (SQL transport).** Тот же owner→range guard→typed operand, pre/post 3 RPC→1, 6/6 real roots и отказ до следующего resultset для неверного owner/position/procurement, XML point operand 22→19 reads. При captured qty CAS включён также для sale/purchase, сохраняется точный raw formula map, supplier/fact, журнал; не добавлена вторая очередь.

<a id="s01-accept-a1386"></a>

- [ ] **A1386 — №01.3/01.5 — КП: последовательный ввод количества, цены и закупочной цены одной строки — 24.12.2026 — CODE DONE (узкий WPF/SQL).** Два прогона 10 distinct roots × 3 fields =60/60 первый ввод после предыдущего Enter, immutable per-root Reservation.Previous→positive ACK в прежнем CompanyRows/Preparation/ContractCellSaveQueue; canonical line sum немедленно, точный SQL native/receipt/journal/raw map. Strict latency без trace 23/30, next p95 63,3ms, с trace18/30 69,8ms; KPI пока не принят. Повтор того же поля в Core тесте, не в этом WPF.

<a id="s01-accept-a1387"></a>

- [ ] **A1387 — №01.3/01.4/01.5 — Материалы: та же последовательность и точечная mixed сверка — 24.12.2026 — CODE DONE (узкий WPF/SQL).** 60/60 across two runs, canonical combined qty/sale/plan and immediate row money, shared FIFO, own exact receipt/raw map, parent+materials_scoped_financial_root_mixed_sparse. С trace 27/30 ≤50ms, next p95 53,4ms, settle815,6ms; без trace30/30 next43,2ms, settle844ms. Existing invoice/supplier proof retained. Same-field repeat/filtered/group/cross-tab остаются.

<a id="s01-accept-a1388"></a>

- [ ] **A1388 — №01.3/01.5 — Сводная ordinary unfiltered: та же последовательность qty/sale/purchase — 24.12.2026 — CODE DONE (узкий WPF/SQL).** 60/60 in two runs, exact common reservation/receipt/journal and immediate cumulative row amounts/margin; оба 30/30 ≤50ms, next p95 37,5ms с trace и 42,3ms без trace. Parent sparse exact, cost child prepared_refused → safe full fallback; settle1052,1/1158,8ms. Не утверждаем готовность child sparse/grouped/cross-tab/repeat.

<a id="s01-accept-a1389"></a>

- [ ] **A1389 — №01.6 — отдельные квитанции и собственная отмена последовательности одной строки — 24.12.2026 — CODE DONE (узкий own history).** Два прогона × три вкладки × Undo/Redo =12/12, последнее поле из actual receipt.Before/After, остальные 29 правок и raw map exact. Каждая из 180 квитанций persisted exact, ordered typed FollowsConfirmedPrefix. 119/120 Begin=Commit, 0 rollback, 0 XE loss. Full peer refusal/unknown and foreign history остаются открыты.

<a id="s01-accept-a1390"></a>

- [ ] **A1390 — №01.3/01.5 — КП: повтор одного числового поля A→B→A — 24.12.2026 — CODE DONE (узкий сценарий).** 30/30 реальных WPF вводов 10 roots×3 (qty/sale/plan), exact predecessor per-root token, actual receipt.Before/After, final native/raw map, immediate canonical line amount и own Undo/Redo 2/2. Strict no-trace 27/30, next p95 50,7ms, visible response excluding cold first p95 42,4ms, settle3215,8ms. Первый editor и scroll/все другие поля ещё открыты.

<a id="s01-accept-a1391"></a>

- [ ] **A1391 — №01.3/01.5 — Материалы: повтор одного числового поля A→B→A — 24.12.2026 — CODE DONE (узкий сценарий).** 30/30 real WPF, старые квитанции не стирают latest token, exact native/receipt/journal и canonical cumulative row money, 2/2 own Undo/Redo. No trace 30/30 strict, next p95 47,1ms, settle804,7ms. Changed raw formula maps preserve terminal fallback; grouped/cross-tab not claimed.

<a id="s01-accept-a1392"></a>

- [ ] **A1392 — №01.3/01.5 — Сводная ordinary: повтор одного числового поля A→B→A — 24.12.2026 — CODE DONE (узкий сценарий).** 30/30 WPF, exact ordered shared queue and separate receipt per operation, canonical amounts/margin immediate, 2/2 own Undo/Redo. No trace strict29/30, next p95 48,2ms, settle728,2ms. Other modes/fields and total strict budget remain.

<a id="s01-accept-a1393"></a>

- [ ] **A1393 — №01.4 — КП: единая точечная qty/sale проекция включая повторный root — 24.12.2026 — CODE DONE (узкий сценарий).** 8 differential round_rows×СМР combinations and exact native token rejection; real qty→sale→purchase 30/30, 20 production root_sale_sparse_publish, 0 legacy full preview. Same canonical Contribution/Finish, only affected root/section/parent and header; purchase does not recalculate header. Trace settle3439→2792ms, next69,8→62,3ms, strict21/30, no overall speed claim.

<a id="s01-accept-a1394"></a>

- [ ] **A1394 — №01.4 — Сводная: exact mixed root child publication без второго полного чтения — 24.12.2026 — CODE DONE (узкий сценарий).** Real same-root mixed 30/30, native owner/cursor/Graph and exact ordinary NumberedPlan private menu role rebound. Markers summary_financial_root_numbered_plan_role_exact, financial_root_cost_prepared_exact, summary_scoped_financial_root_mixed_sparse. Parent/child canonical sums, invoice/supplier guards, own history exact. Trace settle1052,1→703,8ms; strict28/30 under trace. Linked/legal/ambiguous roles fall back.

<a id="s01-accept-a1395"></a>

- [ ] **A1395 — №01.3 — пассивный переход КП→прогретые Материалы/Сводная во время своего writer — 24.12.2026 — CODE DONE (узкий сценарий).** Real KP20066 two warm destination selections 13,0/4,1ms, original accepted FIFO remains, opaque hit-test cover and disabled target panel, no stale rows below cover; target editor does not receive input. Authoritative target publication native price and canonical money exact, 2/2 own receipt/journal + 4/4 Undo/Redo, exit0. Direct routed gate probe not possible because target cell not rendered; UI cover proof only. New independent edit before prior writer/readback remains prohibited until joint image proof.

<a id="s01-accept-a1396"></a>

- [ ] **A1396 — №01.1/01.2 — убран повторный поиск stage owner из общей identity проверки — 24.12.2026 — CODE DONE (узкий сценарий).** Actual owner packet 10190→4598 reads (−55%), 32–38→27–37ms measured; same unique PK LEFT JOIN exact NULL-safe, no schema/hints or guard weakening. Six real roots complete three resultsets equal; 53 documents×6 policies and 17 positive/negative SQL cases equal, DMV old/new lock inventory exactly equal. A U row56948/B independent56949 76ms, same row protected (3076ms timeout), rollback no DML.

<a id="s01-accept-a1397"></a>

- [ ] **A1397 — №01.1/01.2 — runtime admission: точное сокращение чтений guard/registry — 24.12.2026 — CODE DONE (узкий сценарий).** Same SERIALIZABLE predicate: 2020→1284 logical reads event guard; original total/inserts+non-null distinct extrema exact, 13,122 derived event cases 0 mismatch. Registry 38 flags + count one aggregate 188→110 reads, 236 derived missing/alias/disabled/wrong/extra/duplicate cases 0 mismatch (112 accepted/124 rejected equal). No cross-write caching, schema, security or Tx change. Actual WPF writer still verified registry, receipts and authorizations.

<a id="s01-accept-a1398"></a>

- [ ] **A1398 — №01.1/01.2/01.4 — связанный КП13: доказан narrow zero-copy sale factory — 24.12.2026 — CODE DONE (узкий сценарий).** Actual graph 79255 Cells, physical roots6361/6378 fixed/locked-only; full vs narrow expected graph+complete receipt exact and native postimage/inverse equal. Logical scope104795→104 both; prepare459,9→2,4ms /178,9→6,2ms; full forward6877,9→472,3 /5316,8→126,9ms; full undo5606,8→151,8 /5377→161ms. Legacy blank raw map normalized exact {} and restored; typed formula-key differential separate, no claim real formula key. Existing narrow factory dormant in linked UI until next integration.

<a id="s01-accept-a1399"></a>

- [ ] **A1399 — №01.6 — связанный narrow sale: две реальные независимые writer sessions и собственная отмена — 24.12.2026 — CODE DONE (узкий сценарий).** Actual two native sessions same linked KP13, disjoint roots scope104/104, 193,1/144,2ms total193,2ms, combined full canonical graph exact. Stale overlap and foreign Undo denied, unknown ACK recovered by existing durable operation fingerprint without replay, independent peer preserved, missing operation fenced. This is native factory proof, not full linked WPF or all-field two-client acceptance.

<a id="s01-accept-a1400"></a>

- [ ] **A1400 — №01.3/01.4 — КП price → Материалы purchase на иной строке в той же FIFO — 25.12.2026 — CODE DONE (узкий сценарий).** Actual KP20066 source57957 and distinct57973, real routed edits while separate read-only Serializable U/HOLDLOCK prevented source commit. Exact warm same owner/cursor and joint canonical image, selection13,4ms/activation142,8ms, both values/groups+tiles exact against full canonical oracle before release, both native/receipt/journal and own Undo/Redo exact. Markers cross_financial_materials_source_exact and _joint_exact. One source+one target only; >50ms activation remains, other fields/cold target/refusal fence separate.

<a id="s01-accept-a1401"></a>

- [ ] **A1401 — №01.3/01.4 — КП price → прогретая Сводная purchase на иной строке — 25.12.2026 — CODE DONE (узкий сценарий).** Same real held source57957 and distinct57973 group10 native nonmissing plan. Selection3,2ms activation90,1ms; canonical source and target row, group/total+6 tiles exact before SQL release and authoritative after, separate exact own ACK/journal/Undo/Redo. Cross joint ready and cross_financial_summary_source_exact/_joint_exact. One bounded proof, no claim of general cross-tab immediate budget.

<a id="s01-accept-a1402"></a>

- [ ] **A1402 — №01.2/01.3/01.4/01.5 — связанное КП13: доказанная fixed-only продажа работает через реальный редактор — 25.12.2026 — CODE DONE (узкий сценарий).** Actual four roots6361,6378,6394,6410, real routed click/typing/Enter, actual Scope104 each (old full104795), 4/4 distinct native receipts and exact line amount, one existing linked FIFO, 4 sparse canonical parent header+affected sections before SQL/next Input (3/4 immediately after Enter). 4/4 native full graph and published exact, parent linked sparse marker, settle1155,1ms. All candidates needed scroll; p95 next203,5ms, max Enter40,1ms, overall speed not accepted. Rest/price formula/other roles unsupported, no broad MoneyFromStages relaxation.

<a id="s01-accept-a1403"></a>

- [ ] **A1403 — №01.4/01.6 — связанная fixed-only продажа: адресная собственная история — 25.12.2026 — CODE DONE (узкий сценарий).** Actual linked series four exact writes; real last own Undo/Redo 2/2, complete native graph oracle and other three preserved, history sparse/exact markers for both, raw formula map identity verified. Scope/terms/receipt exact and full fallback when evidence incomplete. Not entire linked/foreign/grouped history.

<a id="s01-accept-a1404"></a>

- [ ] **A1404 — №01.6 — обычная финансовая серия: две реальные writer sessions, потерянный ACK и средний конфликт — 25.12.2026 — CODE DONE (узкий сценарий).** Actual KP20066 roots56948/56949, positive confirmed B while A observed native blocked, scope48/48 A647,4/B150ms. Own repeated qty/sale/purchase, stale overlap, foreign Undo, lost ACK recovered durable receipt without replay, independent peer preserved. Mixed actual journal refused own-only sparse publication; full graph preserves both terminal receipts. Middle peer quantity conflict rejected, later reservation and stale own Undo denied, missing exact intent fenced. Runtime exit0. Other modes/fields and active cross rejection remain separate.

<a id="s01-accept-a1405"></a>

- [ ] **A1405 — №01.7 — устранён повторный запрос фокуса уже сфокусированного штатного редактора — 25.12.2026 — CODE DONE (узкий сценарий).** Existing exact editor identity and reentrant guards preserved; opt-in in-memory first-input phases, no normal timer/file IO/allocation, grid-edit-entry-check exit0 real routed direct entry/cancel/adjacent/repeated/refusal. No-trace actual repeated series 90/90 and 6/6 own history; initial KP first symbol34,4→23,5ms in comparable two runs, next p95 50,7→48,6, KP28/30 strict (cold Enter50,5,next102,8), Mat30/30 next45,6, Summary29/30 next48,0. Not a claim of overall ≤50ms max; native first Enter/scroll remain.

<a id="s01-accept-a1406"></a>

- [ ] **A1406 — №01.3/01.4 — единый первый parent projection и Materials sparse source — 25.12.2026 — CODE DONE (узкий сценарий).** Actual KP20066 source57957→different Materials57973 under actual held source native SQL. One immutable shared parent task per burst, reused warm proof, exact sparse source group and joint money/tiles before SQL, native receipts/journal and own history exact. Selection22.7ms activation161.4ms; not ≤50ms. Summary equivalent source fallback is not accepted as sparse.

<a id="s01-accept-a1407"></a>

- [ ] **A1407 — №01.3/01.4/01.5 — точная совместная сверка 2 независимых root edits и terminal child reuse — 25.12.2026 — CODE DONE (узкий сценарий).** Actual same KP20066 held source and separate target on Materials and Summary, 2/2 exact joint visible pre-SQL groups/tiles, separate 4 receipts/journals and 4/4 actual own Undo/Redo. Captured cost identity/quantity exact, parent and child sparse mixed native publication, terminal result reused once each; no subsequent forced target reload. 28 Begin,26 Commit,2 explicit diagnostic hold Rollback, 0 XE loss. Summary source still safe full fallback; activation budgets not accepted, incomplete/foreign/stale fallback retained.

<a id="s01-accept-a1408"></a>

- [ ] **A1408 — №01.7 — адресная диагностика реального холодного Enter и linked scroll — 25.12.2026 — CODE DONE (диагностика, не скоростная приёмка).** Real native routed event phases and buffered application nested Begin/Commit timings, no file IO or clocks in ordinary disabled observer, separate ScrollIntoView/Layout/lookup and live indexed canonical header oracle. KP13 fixed-only 4/4 exact native receipt scope104 and full canonical section/header before SQL/next input, final same ItemsSource replaced 4 section rows, fresh references exact; own Undo/Redo 2/2. 14 Begin=Commit, 0 XE loss. Scroll call54.7–76.6ms, extra UpdateLayout0, actual next p95 210.2ms; cold first submit32.39ms isolated in first run, subsequent 0.25–1.71ms. Strict budget FAIL, no claim of general immediate response.

<a id="s01-accept-a1409"></a>

- [ ] **A1409 — №01.3/01.4 — historical КП24, обычная независимая клиентская цена — 25.12.2026 — CODE DONE (узкий сценарий).** Actual real WPF 11410 (zero price/retained NULL fact procurement) and 11411 (nonzero/without procurement), first editor accepted, independent exact native receipts including raw formula unchanged, complete parent graph and historical DOP1 unchanged, 4 own Undo/Redo operations restored baseline. Separate optional basis is not general financial/structural capability; one literal price at a time, fast series remains open.

<a id="s01-accept-a1410"></a>

- [ ] **A1410 — №01.2/01.6 — native historical КП price two-client independence — 25.12.2026 — CODE DONE (узкий сценарий).** Original simultaneous A/B hit 1205 S-on-peer PK after X, A rejected/no receipt, B confirmed 1350→1353.5. Existing exact leading-range metadata and seek helpers reused; same complete ownership predicates before+after, positive links via native stage_src/act target indexes; selected root and native absence guards address only exact keys. New fresh baseline/new GUIDs independent native 11410/11411 PASS, stale same-root rejected, foreign/unknown inverse denied, lost ACK recovered durable receipt without replay, own inverse preserves peer, complete parent/DOP baseline restored. 39 Begin/38 Commit/1 Rollback, 0 XE loss. No previous intent repeated; signed/linked/other roles unchanged.

<a id="s01-accept-a1411"></a>

- [ ] **A1411 — №01.3/01.4 — Материалы literal qty → identity другого корня — 25.12.2026 — CODE DONE (узкий сценарий).** Actual KP30072 distinct roots71124→71125, control71126, owned confirmed unpublished read, first physical editor opens and accepts text in same FIFO, canonical money before/after, exact native/other row and two separate receipts, own Undo/Redo2/2. 18 Begin/17 Commit/1 diagnostic Rollback, 0 XE loss. Same physical row qty→name/unit not accepted by this proof.

<a id="s01-accept-a1412"></a>

- [ ] **A1412 — №01.3/01.4 — Сводная same-row work_cost → work_sell over own confirmed read — 25.12.2026 — CODE DONE (узкий сценарий).** Actual KP30072 row71126, actual routed first input, second editor9.6ms, Enter19.1ms while held native SQL, same FIFO and own exact readback, canonical row/group/total/six tiles exact before release (render1.9ms), two native journal receipts, own Undo/Redo2/2. Same-key, vacant supplier, epoch, stale owner and uncertain states retained guarded.

<a id="s01-accept-a1413"></a>

- [ ] **A1413 — №01.3/01.4 — Сводная same-row work_sell → sales price over own confirmed read — 25.12.2026 — CODE DONE (узкий сценарий).** Actual KP30072 row71127, real second editor7.9ms Enter19.6ms, separate held SQL, full canonical row/group/total/six tiles before release (24.1ms), two own journal receipts, own Undo/Redo2/2. Both Summary runs 27 Begin/23 Commit/4 diagnostic Rollback, zero XE. Both new real routed isolated fixture cases PASS; old unrelated preview fixture later failed. Reverse/supplier/other graph cases remain guarded.

<a id="s01-accept-a1414"></a>

- [ ] **A1414 — №01.3/01.6 — rejected invalid price and explicit sidebar navigation — 25.12.2026 — CODE DONE (узкий сценарий).** Actual Replay KP30073 row71179: WPF invalid text, definite rejection one own recovery entry, authoritative raw/display/native price and money restored by real next Input boundary (no timer, correct native precision and exact rejected dirty bit only; unrelated preview untouched). Clicking destination24 opens existing recovery dialog; actual Defer preserves exact entry and owner; explicit Discard plus styled Yes confirmation opens exact target, previous price retained, clipboard untouched. New visible sidebar refusal text, no automatic discard/replay or broad CanTransfer relaxation; unknown/other blockers remain. Runtime exit0,3 Begin=Commit,0 XE loss. Existing user can use Copy and Close deliberately; automated test never alters user's clipboard.


<a id="s01-accept-a1415"></a>

- [ ] **A1415 — №01.3/01.4 — historical КП: независимая серия обычных клиентских цен — 25.12.2026 — CODE READY (узкий сценарий).** Existing LinkedLiteralPriceSeries, ContractCellSaveQueue and canonical root preview; distinct native roots reserve before previous ACK, FIFO SQL waits on own exact confirmed receipt, same native historical link/version/ranges and exact terminal parent graph + individual row proofs. No writer change, no global lock. Test HistoricalSeriesRequiresTwoDistinctRootsConfirmedChainAndExactParentAndChildProof covers distinct roots, confirmed chain, exact terminal/peer, refusal. App.Checks compiled; addressed Core tests passed (87/90, 3 baseline source failures). Live held native writer check GMC_INPUT_HISTORICAL_KP_SALE=1 + GMC_INPUT_HISTORICAL_SALE_BURST=1 on authorized isolated copy not run. Existing full historical readback cannot yet be superseded, other shapes and speed/own Undo runtime remain separate.

<a id="s01-accept-a1416"></a>

- [ ] **A1416 — №01.3/01.4 — Материалы: qty → name/unit той же обычной строки — 25.12.2026 — CODE READY (узкий сценарий).** Reuses confirmed literal quantity/readback lease, existing identity writer and receipt/Undo; accepts single matching text field only after exact quantity ACK and before publication, verifies both persisted receipts, exact quantity and catalog assignment. MixedCostQuantityTextTests covers same-row name/unit, rejects unknown ACK, wrong terminal qty/formula/catalog. App.Checks compiled, Core passed for this test. GMC_INPUT_MATERIAL_QTY_TEXT=1 + GMC_INPUT_MATERIAL_QTY_TEXT_SAME_ROW=1 live test not run; other mixed orders, same-row before ACK and full latency remain open. No change to signed/peer/native transaction guards.


<a id="s01-accept-a1417"></a>

- [ ] **A1417 — №01.4 — historical КП: адресная собственная сверка цены, в том числе Undo/Redo — 25.12.2026 — CODE READY (узкий сценарий).** Existing ReadOwnAddressedLinkedPriceSeries and common sparse projection now accept historical private DOP proof under exact complete own FIFO journal; one bounded touched-root native read with unchanged leading ranges, DOP+agreement version, owner, LiteralTermsCurrent. Preserve untouched native rows, canonical line/section/contract totals and authoritative totals query; no repeated full historical graph Capture on exact path. Private proof never grants general estimate identity. Prior full fallback for stale/peer/missing feed/terms and history. App.Checks Release 0 errors; addressed Core 87/90 (3 previous source assertions). SQL/WPF on isolated copy not run.

<a id="s01-accept-a1418"></a>

- [ ] **A1418 — №01.3 — root-only sale series, independent input during own confirmed readback — 25.12.2026 — CODE READY (узкий сценарий).** Reuses InputReadback/CancelAsync gated by real own receipts, exact current owner/cursor/series, retained visit and distinct physical root; next prepared command proves exact predecessor confirmation. Only own read canceled, saved entries and separate Undo intact. Generic stage-effect linked not admitted. Core verifies exact chain, peer/stale DOP/untouched graph refusal; App.Checks contains actual held reader scenario GMC_INPUT_HISTORICAL_SALE_READBACK=1, not executed on Windows/SQL; strict timing and remaining fields unresolved.


<a id="s01-accept-a1419"></a>

- [ ] **A1419 — №01.3/01.5 — ordinary shared numeric↔identity editor sequence — 25.12.2026 — CODE READY (узкий набор).** One shared native helper covers literal qty/client price/direct purchase/work_price as eligible on each standalone KP/Materials/Summary tab, followed after own confirmed ACK by name/unit (distinct or same native row); reverse confirmed text→number distinct physical row only. Same-row forward proves exact terminal quantity/price, unchanged formula map, text receipt and actual catalog assignment; Summary combines same-kind identity with existing canonical numeric draft. Native writer, locks, receipts, publication/Undo reused. Core six cases for all fields/directions and negatives; App.Checks compiled; 92/95 Core (three previous source assertions). WPF harness GMC_INPUT_MIXED_IDENTITY_MATRIX=Estimate|Materials|Summary, GMC_INPUT_MIXED_NUMBER=qty|price|purchase_price, GMC_INPUT_MIXED_TEXT=name|unit, GMC_INPUT_MIXED_SAME_ROW=1 (forward), GMC_INPUT_MIXED_REVERSE=1 (distinct) not executed on isolated copy. Same-row reverse with generated catalog rebase, changed formulas and complex/linked/other modes not admitted here; whole 01.5 open.


<a id="s01-accept-a1420"></a>

- [ ] **A1420 — №01.3/01.5 — ordinary same-row reverse and KPI formula creation — 25.12.2026 — CODE READY (узкий набор).** Name/unit ACK → literal number on the same standalone root (КП/Материалы/Сводная), exact generated catalog before/after, cloned only native name/unit/catalog, same owner/field/number and original writer guards, no reclassification/area change. New prepared CAS must match rebased original. Terminal Snapshot proves both receipts, entire native row and exact catalog. Existing canonical Summary mixed row reused. Ordinary KP same-row reverse creating supported formula reuses owned formula journal proof and exact raw formula map; cost-tab same-row changed formulas still use normal freshly published route until detached owner proven. Core rebase/stale original/terminal catalog and formula regression variants passed; App.Checks build 0 errors; 92/95 Core (three previous source assertions). Existing isolated physical WPF mixed harness extended for reverse same-row; not run; speed and complex/linked/other modes remain open.


<a id="s01-accept-a1421"></a>

- [ ] **A1421 — №01.3/01.5 — ordinary same-row text→changed formula on Materials/Summary — 25.12.2026 — CODE READY (узкий набор).** Exact committed text receipt/catalog and native raw formula map; shared PreviewContractInputs checks old cost/estimate row and rebased proof-only detached text owner, reuses protected formula writer and current canonical totals. Supports qty/client-price/direct plan formula create/change/remove within original admitted routes; exact remaining raw keys, separate receipts and Undo. Plan/margin projection preserved, no new SQL writer. Core mixed cases incl stale owner/map/writer negatives and existing price/component projection checks; App.Checks build 0 errors; 119/122 Core (three previous source assertions). WPF harness GMC_INPUT_MIXED_FORMULA=1 + GMC_INPUT_MIXED_REVERSE=1 + GMC_INPUT_MIXED_SAME_ROW=1, mode/field, native formula/Undo/Redo assertions; not run on isolated Windows/SQL copy. Forward changed formula→text, note and complex modes remain open.


<a id="s01-accept-a1422"></a>

- [ ] **A1422 — №01.3/01.5 — ordinary same-row changed formula→name/unit — 25.12.2026 — CODE READY (узкий набор).** Exact committed protected formula receipt advances only the affected logical raw-map key and quantity when needed. Detached text original retains same catalog/native owner, other fields and old SQL CAS/identity guards; reject unrebased text and stale map/catalog; terminal proves both receipts and exact complete native row. Shared existing factory/FIFO/preview in KP, Materials and Summary. Core six cases expanded for token replace/remove/equal scalar expression, both text fields, missing ACK/stale artifacts and inverse. App.Checks 0 errors; Core 119/122 (three previous source assertions). Existing isolated physical WPF harness forward formula scenario not run. Distinct formula-first rows, note overlap and protected/complex modes unchanged; whole 01.5 still open.


<a id="s01-accept-a1423"></a>

- [ ] **A1423 — №01.3/01.5 — ordinary note↔number and identity — 25.12.2026 — CODE READY (узкий набор).** Shared native note handoff: КП owner-aware note and Materials cost_note, existing writer/FIFO. Note/number scopes stay independent; name/unit transitions use exact own generated catalog receipt, rebased native identity and terminal earlier-note proof from same Snapshot. Same or distinct ordinary physical root, separate receipts and Undo. Summary has no editable note field, no invented command. OrdinaryMixedNoteTests four cases, existing regression and compile; App.Checks 0 errors; 123/126 Core (three previous source assertions). WPF harness with GMC_INPUT_MIXED_TEXT=note or cost_note not run; arbitrary longer chain/complex protected modes open.

<a id="s01-accept-a1424"></a>

- [ ] **A1424 — №01.3/01.5 — protected formula ACK and independent subsequent root — 25.12.2026 — CODE READY (узкий набор).** Common CanContinueInputReadback previously required literal DirectInput; exact protected own formula ACK now qualifies via original native key, receipt and independent scope. Formula-first distinct number/text existing FIFO and exact native proof; same-row previously proved route retained. App.Checks compiled; addressed Core 123/126 (three previous source assertions); live formula matrix distinct root not run. Strict latency and remaining complex mode/long chain acceptance open.


<a id="s01-accept-a1425"></a>

- [ ] **A1425 — №01.3/01.5 — ordinary independent heterogeneous multi-row series before first ACK — 25.12.2026 — CODE READY (узкий набор).** One immutable shared IndependentRootInput proof on the existing FIFO: actual native prepared command, same original/source/session/epoch, distinct physical roots, only existing serialized contract membership collision; all other scope conflicts refused. Pending/confirmed mixed prefix can admit new ordinary root before ACK while ordered SQL waits. Common canonical cost preview uses exact numeric subset alongside identity/note and confirmed head, no second calculator. IndependentMixedRootSeriesTests reserves seven typed commands under held OrderedWriteGate and tests confirmed/rejected/unconfirmed; on failure downstream attempts remain zero, unknown not replayed; duplicate root, foreign session/epoch and nonmembership conflict rejected. App.Checks 0 errors; 127/130 Core (3 previous source assertions). WPF harness GMC_INPUT_MIXED_INDEPENDENT_SERIES=Estimate|Materials|Summary (5/6 actual physical editors while first lock held) compiled but not run. Same-row 3+ dependency chain and complex/protected modes, timing/two-client live not accepted.


<a id="s01-accept-a1426"></a>

- [ ] **A1426 — №01.3/01.4/01.5 — company КП distinct financial root + note series — 25.12.2026 — CODE READY (узкий набор).** Existing captured FinancialRootSeries and CompanyRows/Preparation/FIFO; note↔qty/price/purchase only distinct roots and exact owner-aware actual typed note scope/catalog. Numeric chain skips only positively confirmed note with zero graph effect. Common sparse readback proves complete ordered mixed feed, same-Snapshot typed note plus raw numeric terminal; existing no-money or batched native projection, full authoritative fallback for peer with exact touched proof. Own receipts/Undo separate; no same-row/cross-tab relaxation. SqlFinancialRootSeriesTests four cases include note before/after numeric chain and raw qty map, order/peer note/catalog refusal, note-only+inverse, held queue reject/unknown tail stops. App.Checks 0 errors; 140/143 Core (three previous source assertions). WPF GMC_INPUT_FINANCIAL_ROOT_NOTE=1 (KP20066, reverse flag) not run on isolated Windows/SQL. Remaining name/unit, cost_note, linked/historical shapes, unprepared numeric→extra note and mixed cross-tab, live speed.


<a id="s01-accept-a1427"></a>

- [ ] **A1427 — №01.3/01.4/01.5 — company Materials cost_note + distinct numeric roots — CODE READY (узкий набор).** Exact independent unsigned KP company-root scalar native admission, NULL-fact procurement, owned note scope and exact singleton typed cost_note receipt in ordered feed. Existing queue/financial reservations, numeric chain, canonical sparse parent/Materials note and totals, own Undo; reject stale/unknown, unchanged legal guards. WPF live isolated not run. Remaining company name/unit, linked/cross-tab and unprepared reservation scopes.

<a id="s01-accept-a1428"></a>

- [ ] **A1428 — №02.6 — проверка принадлежности перед разворотом чужой группы — CODE READY.** Exact V2 source-operation locator, native SQL SID and session/current group proof, recheck before DML, different SID/shared login across restart or missing proof refused; unchanged own historical inverse, new explicit expand does not import former Undo. 02.4/05 continue, old V1/no locator and changed IDs remain guarded. Live SQL/Windows not run.

<a id="s01-accept-a1429"></a>

- [ ] **A1429 — №06.3/06.4 — private manual positive act deletion and allocated charges — CODE READY (узкий набор).** Private unsigned MAIN, sum-SMR/zero discount, exact selected/remaining @-graph and explicit/automatic allocation by section including remainder, compare editor/print to kopeck; reject discrepancies and incoming references, preserve no unsupported inverse. Other modes/discounts/linked acts remain open. Live SQL not run.


<a id="s01-accept-a1431"></a>

- [ ] **A1431 — №12.6.2 — filter/sort with changing cold portions — CODE READY.** Materials changing group/sort during active filter cancels obsolete worker; exact full snapshot, one latest projection, old collection read-only until owner/editor/visit proof, shared keyed selection/scroll restore. Summary active filter/sort and narrow/zero output use the same staged binder. Ordinary warm save remains its separate path. Live timing not run.

<a id="s01-accept-a1432"></a>

- [ ] **A1432 — №12.6.3 — borrowed/non-native source — CODE READY.** Existing authorized exact Summary snapshot/index/labels and owner/cursor checks can feed common first viewport even with no native contiguous range; do not broaden SQL authorization or use stale borrow. Remaining Totals opening separate 12.3.2. Live WPF not run.

<a id="s01-accept-a1433"></a>

- [ ] **A1433 — №14.4.1 — first section insertion with local arithmetic formulas — CODE READY.** Existing first-section typed root/child receipt and inverse; named work preview uses native reader financial statistics, all local arithmetic keys (qty, sale, purchase, work price and direct child keys), admission remains exact. 63 combinations existing/new catalog proof, own Undo/Redo and refusal checks. Deep nested or dynamic cross-position IDs require 14.4.2. Live SQL not run.

Общая проверка A1427–A1433: App.Checks Release (cross-target) 0 ошибок; Core.Tests 688/697, 9 старых исходных проверок воспроизведены на прежнем main. Живой WPF/SQL и двухклиентская приёмка отдельно.


<a id="s01-accept-a1434"></a>

- [ ] **A1434 — №01.3/01.5 — company independent numeric reservation before note preparation — CODE READY (узкий набор).** Same captured financial numeric scope and typed note planned scope, exact actual prepared equality and no conflict, distinct roots. Existing FIFO executes only after predecessor ACK; reject/unknown blocks tail. No same-row/cross-tab expansion. Actual held WPF check compiled, not run.

<a id="s01-accept-a1435"></a>

- [ ] **A1435 — №07.2 — archive/restore nested-group and signed-document restrictions — CODE READY.** Exact complete displayed active-stage family and native headers/links, nested/signed/illegal/duplicate-stage guard before DML and after journal; historical archive restore changes only root marker with active child markers retained, exact native graph reused. Multi-root trash remains 07.4.


<a id="s01-accept-a1437"></a>

- [ ] **A1437 — №13.6.1 — changed KS-2 formulas addressed readback — CODE READY.** One exact native formula/qty/rates proof within full bounded graph, ordinary and physical extra writers plus surviving dependent line and own inverse, use existing loaded owner/line/aggregate, covered fields removed from repeat SQL; physical removal and unknown/other act/financial data still use authoritative fallback. 13.6.2/3 separate.

<a id="s01-accept-a1438"></a>

- [ ] **A1438 — №14.6.1 — dependencies before group replacement — CODE READY.** Existing Resize typed writer, exact original tree/descendants, group/section/native procurement ledger, centralized semantic deletion edge and schema guard including @ID, peer parent postimage; no unproved removed FK.

<a id="s01-accept-a1439"></a>

- [ ] **A1439 — №14.6.2 — restore prior group on undoing replacement — CODE READY.** Existing typed native inverse retains old IDs, exact rows/ledger/order and validates live linked catalog/supplier/header plus incoming formula references for missing/restored IDs. Repeat shared before/after edge proof for own Undo/Redo; actual removed IDs only at terminal read. Live SQL separate.

<a id="s01-accept-a1440"></a>

- [ ] **A1440 — №16.1.6.1/4 — signed historical settings guards — CODE READY (узкий набор).** Active shared VAT/form header and tag rule writes verify signed/unknown act of exact affected owner under existing held ranges before DML and provisional receipt; no duplicate conflicting rule normalization. Existing DiscountPolicy/VAT oracle tests preserved. 16.1.6.1/3/4 remain open: new unified native row policy not activated, no signed end-to-end old-sum equality proof.

Общая проверка A1434–A1440: App.Checks Release (cross-target) 0 ошибок; Core.Tests 316/319, 3 старых исходных проверки воспроизведены на прежнем main. Живой WPF/SQL отдельно.


<a id="s01-accept-a1441"></a>

- [ ] **A1441 — №01.3/01.5 — company distinct root name/unit ↔ numeric — CODE READY (узкий набор).** Existing typed identity and FinancialRootSeries common FIFO for KP/Materials/Summary, exact original scope, same-kind/area, distinct roots, only serialized contract membership exception. Exact persisted catalog and incoming links via VerifyRootTextBatch, current native operand/raw map/plan/fact and full terminal graph + own label overlay. Full readback, not sparse; remaining same-row, note+identity, cross-tab/linked, actual Windows timing.


<a id="s01-accept-a1443"></a>

- [ ] **A1443 — №12.3.1 — first viewport remaining KP/Materials modes — CODE READY.** Common exact native initial display for KP child/rest/archive, legacy after revision fence, current initial query/ordinal prefix and shared formatter/search cache, actual viewport resize. Materials fallback prewarm/current filter before first publish; exact owner/cursor/editor fences unchanged, later stage allocation remains its separate verified read. Live WPF speed separately.

<a id="s01-accept-a1444"></a>

- [ ] **A1444 — №13.6.2 — initial, adjusted and grouped special act charge readback — CODE READY.** Existing special editable proof/native graph or exact five-key absence, initial/opening/negative/positive adjustment, group/parent identity, same actual masked keys and receipt. Direct group snapshot readback witness does not create write admission. Incompatible historical digest or missing evidence uses existing authoritative full fallback; no DML or Undo changes. 13.6.3 separate.

<a id="s01-accept-a1445"></a>

- [ ] **A1445 — №14.7.2 — ordinary section/subsection deletion with complete child-link proof — CODE READY.** Existing explicit irreversible DeletePositionsDialog legacy semantics; S-01 typed native receipt, same native closure deletion kernel/ReadResize, exact owner/tree/ledger, shared schema/semantic external @ID/m2 edges before DML and after receipt. Own freshly copied group history Undo/Redo retained; incompatible protected or malformed/foreign/linked scopes rejected. Live SQL isolated separately.


Общая проверка A1441–A1446: App.Checks Release (cross-target) 0 ошибок; Core.Tests 433/438, 5 старых исходных проверок воспроизведены на прежнем main. Живой WPF/SQL отдельно.

<a id="s01-accept-a1447"></a>

- [ ] **A1447 — №01.3/01.5 company same-root label ↔ amount pair after own ACK — CODE READY (узкий набор).** KP/Materials/Summary ordinary root exactly two own confirmed operations (name/unit and qty/price/purchase). Reuse sealed FinancialRootSeries reservation, typed identity writer, original native catalog, raw map, actual procurement/peer scopes and full terminal graph plus receipt. No new queue; third edit/dependent linked and note+label not admitted. Physical harness added; Windows/SQL timing separately.

<a id="s01-accept-a1448"></a>

- [ ] **A1448 — №03.6 — reviewed transfer into absent/retained purchase plan — CODE READY.** Exclude unsettled donor in picker and final admission; existing typed snapshot checks raw native quantity, purchase price/formula and missing-plan membership. Atomic price+target formula and explicit own receipt/Undo preserve unrelated peer qty/formula. 03.7 unchanged.

<a id="s01-accept-a1449"></a>

- [ ] **A1449 — №12.7.1/12.7.2 — reuse opening financial sums — CODE READY.** Common native root contribution computed once for KP, preserving row-vs-contract rounding, accumulation order, children and OutOfKp. Materials retains exact grouped cache across view changes and fills only missing section sums; Summary reuses exact same-checkpoint ordered native Totals snapshot. Existing owner/cursor/writer guards remain. Live WPF speed separately.

<a id="s01-accept-a1450"></a>

- [ ] **A1450 — №13.6.3 — linked signature/reopen, properties, deletion metadata — CODE READY (узкий набор).** Exact current native legal snapshot and immutable signed peers/KS-3 ledger, linked legal properties and grouped removal metadata with fresh authority. Existing physical absence, marker and journal proof retained. Remaining linked special correction needs prior peer financial evidence; no fresh legal authority requires old full read.

<a id="s01-accept-a1451"></a>

- [ ] **A1451 — №14.5.1 — partial direct-family clipboard — CODE READY.** Explicit selected children with native parent, full direct family, fixed IDs/values and epoch; preserve old standalone-row semantics, zero client/SMR sale, local supported qty/purchase formulas and plan. Existing typed family batch, first section and own Undo/Redo; nested/external references separately rejected.

<a id="s01-accept-a1452"></a>

- [ ] **A1452 — №16.4.5.1 — reuse ordinary markup basis — CODE READY.** Existing prior graph reused on unchanged history prep or complete own-only ACK journal with matching owner/terms/kind; fresh membership, native price/plan/qty/formula operands, peer/fact checks retained. No full graph repeat in proved case; linked, stage/act, changed/unknown receipt or membership keep full fallback. No new writer admission.

Общая проверка A1447–A1452: App.Checks Release (cross-target) 0 ошибок; Core.Tests 740/749, все 9 исходных сбоев воспроизведены на прежнем main (один дополнительный обновлённый source-assert там тоже старый). Живой WPF/SQL отдельно.

<a id="s01-accept-a1453"></a>

- [ ] **A1453 — №01.3/10.3.2 — company note ↔ label after own ACK — CODE READY (узкий набор).** Common two-slot FIFO, exact same ordinary root note/cost_note and name/unit after first own receipt in KP/Materials, distinct independent note+identity+numeric inputs. Typed full native graph, exact persisted catalog/quantity/raw map, retained procurement/fact, own receipt/Undo. Repeated/dependent/linked/cross-tab remains; live Windows separately.

<a id="s01-accept-a1454"></a>

- [ ] **A1454 — №02.4 — renew exact V2 owner locator after Redo — CODE READY (узкий набор).** Existing durable V2 original bytes/fingerprint, actual new generated IDs, initial/full/partial Redo; still collapsed sibling marker updates atomically with unchanged business rows. Personal Windows principal exact SID binds original; shared SQL login only original live session. V1/no locator and no distinct principal remain open 02.4/5.


<a id="s01-accept-a1456"></a>

- [ ] **A1456 — №13.6.3 — linked act corrections exact terminal financial peer witness — CODE READY.** Retain existing before/after transactional peer proof only after journal/header/line/financial verification. Native current charge graph carries same owner/tag-only digest without new query; exact local adjustment and peer keys incl zero-key absence and own inverse. Admitted percent/manual/section/checkbox corrections. If current graph/retained prior proof is absent, use previous full read. Signed/linked/deletion guards unchanged.

<a id="s01-accept-a1457"></a>

- [ ] **A1457 — №14.9.1 — multiple linked stage roots copied to ordinary KP — CODE READY.** Exact read-only captured source stage/full owner/cursor, native position and section source links, complete selected direct families, raw values/maps and actual IDs. Old standalone columns and stage_src NULL at destination, existing typed batch first/existing section, one own receipt/Undo/Redo; source links unchanged, 14.9.2 separate.


<a id="s01-accept-a1459"></a>

- [ ] **A1459 — №07.4 — single linked-stage restore receipt — CODE READY (узкий набор).** Existing RestoreCore captures actual new root/object/audit PK into protected receipt; terminal and late native owner, stage/trash absence, audit bytes and remapped rows checked without text marker search. Multi-root deleted group envelope remains missing. No synthetic Undo.

<a id="s01-accept-a1460"></a>

- [ ] **A1460 — №10.3.2 — longer warm cross-tab opposing pair and distinct roots — CODE READY (узкий набор).** KP→Materials/Summary opposing pair plus independent qty/price tails on untouched roots, both orderings. Shared exact domain-scope checks against all earlier commands, native operands, own quantity paint and receipt window, prior reverse pair preserved. Same-root repeated fields, borrowed reverse KP editor and longer dependent inputs remain. Physical WPF check added, not run.

Общая проверка A1453–A1460: App.Checks Release (cross-target) 0 ошибок; Core.Tests 715/719, 4 исходных проверки воспроизведены на прежнем main. Две изменившиеся проверки обновлены к фактическому защищённому маршруту и прошли. Живой WPF/SQL отдельно.

<a id="s01-accept-a1461"></a>

- [ ] **A1461 — №13.7.3 — expired feed history recovery — CODE READY.** Use same-snapshot minimum-valid metadata and oldest authoritative parent/cost floor; when parent expires, clear old Undo, fence stale parent and request existing authoritative reload without invalidating active drafts/own receipts. Complete fresh native witnesses can be captured without reusing stale graph. No extra normal SQL; unknown generation remains fenced. 13.7.1/2 separately.

<a id="s01-accept-a1462"></a>

- [ ] **A1462 — №15.4.1/2/3 — partial ordinary visible group money — CODE READY.** Shared canonical full authoritative Estimate/Totals and AcceptedMoneyImage, exact actual position slot/section identity and group membership incl hidden sibling/component. 16 cases for four SMR modes, independent row-rounding and VAT top/included, discount and native terminal basis. Substitute/missing/duplicate source refuses. Linked/area/stage separately.

<a id="s01-accept-a1463"></a>

- [ ] **A1463 — №12.3.3 — remaining actual KS/report/history first viewport — CODE READY.** Exact same native/fenced legacy owner and rows; active search/OnlyAct/OnlyRest/sort precomputed in detached canonical projection, actual anchor and current selection/scroll restored; shared measured staged binder for both report grids and filtered History. Never substitute placeholder. Verify deep remembered scroll and equal-key sorting in real WPF separately.

<a id="s01-accept-a1464"></a>

- [ ] **A1464 — №12.7.3 — reuse read-only KS financial model — CODE READY.** Local exact same transaction/snapshot prepared native ActInfo and complete legal scope; selected financial read batch once, missing annexes once, complete scope reusable for membership (not converse). Frozen canonical KS-3 groups and same report net/VAT/gross; reuse existing financial arithmetic, historical values and signed rules. No global or write cache.

<a id="s01-accept-a1465"></a>

- [ ] **A1465 — №14.8.2 — move entire selected volume between stages — CODE READY.** Existing ID-backed stage chooser and atomic typed shared allocation writer; same full physical source IDs, both native stage/section owners, source zero and exact target addition, other allocations unchanged. Existing semantic external edges before/after actual removal, money/rest and own inverse/receipt. Protected/fixed/noncanonical or unsupported formula cases refuse. No physical reparenting.


<a id="s01-accept-a1467"></a>

- [ ] **A1467 — №12 parent — unified cascade of first actual viewport — CODE READY, live acceptance pending.** All enumerated 12 substeps transferred: КП/Материалы [A1443](#s01-accept-a1443), Итоги [A1436](#s01-accept-a1436), Сводная [A1431–A1432](#s01-accept-a1431), all-contract KS actual tree [A1455](#s01-accept-a1455), remaining KS editor/report/history [A1463](#s01-accept-a1463), repeat financial prep [A1449](#s01-accept-a1449) and [A1464](#s01-accept-a1464). Shared real viewport + small reserve and same collection/background tail; exact owner/checkpoint, cancel obsolete portions, no premature command admission. Original full criteria and earlier proof references in pre-close [S1_START](https://github.com/xBonkx/CsharpGMC/blob/adb588cb41d84474ff74f5a912f684fb69fa08cf/docs/S1_START.md). Actual speed, WPF deep scroll, filter/equal-sort rows, and retained input on 2500+/10000 positions remain live acceptance (№785); not a release claim.

Общая проверка A1461–A1467: App.Checks Release (cross-target) финальная сборка 0 ошибок; Core.Tests 538/547, все 9 исходных сбоев воспроизведены на прежнем main (точное совпадение имён). Fixed sum reclassification at zero now keeps canonical fixed SMR without extra rounding; all new partial-group and stage-transfer tests pass. Живой WPF/SQL отдельно.

<a id="s01-accept-a1468"></a>

- [ ] **A1468 — №13.7.1/2 — ordinary peer/failure/unknown exact recovery — CODE READY (узкий набор).** KP/Materials/Summary/Totals preserve exact bound unsent draft in shared recovery ledger before CancelEdit, leave successful active editor alone. Unknown ACK immediately revokes optimistic totals/tiles before journal lookup, reconcile-only no replay, exact owner/session/cursor and authoritative reread before positive history. Complex group/KS immediate forecast withdrawal and retired owner draft not globally proved.

<a id="s01-accept-a1469"></a>

- [ ] **A1469 — №15.7.2 — exact parent sum after direct component input — CODE READY.** Same shared ordinary full family witness in Materials preview and AcceptedMoneyImage.Summary, exact parent and sibling order/identity/name/unit/qty/price/plan/fact/procurement/rounding; common canonical FinalizeRow before/after. Unchanged contract parent price/qty, true component subtotal and закуп amount, 16 financial combinations. Unsupported deeper and area families separate.

<a id="s01-accept-a1470"></a>

- [ ] **A1470 — №10.5.1/2 and 10.5.3 (partial) — shared accepted works/system/fact — CODE READY.** Existing common accepted work and affected system projection verified across four SMR modes, retail works separate from contractual SMR. Exact admitted actual native procurement fact image for ordinary root/component, NULL/0/clear and ordered component accumulator, warm plain Summary/Totals and Materials; no plan proxy. Cold/filtered/linked/mixed discount+fact remains 10.5.3.

<a id="s01-accept-a1471"></a>

- [ ] **A1471 — №06.3/4 — private extra deletion manual/allocated charges — CODE READY (узкий набор).** Existing exact private physical removal, no invented inverse; all four SMR modes, saved discount, distributions with/without manual total and linked legal draft owner/peer/aggregate lock. Native pos work proof zero for physically removed extra, exact all surviving section totals, signed history/native raw opening/deduction digest guarded. Shared/retained/procurement-dependent targets with external @ proof still missing combined financial postimage.

<a id="s01-accept-a1472"></a>

- [ ] **A1472 — №14.9.2 — source links and own inverse verified — CODE READY.** Existing linked clipboard value-copy to ordinary first/existing section, exact immutable source stage/full/root/child witnesses and generated target receipt; own Undo/Redo preserves source and uses fresh generated IDs. Native stage allocation inverse restores source/section/parent and unrelated allocation untouched; foreign/unknown refused. Tests only, no production change. Unsupported linked-target copy separately not admitted as legacy.

<a id="s01-accept-a1473"></a>

- [ ] **A1473 — №09.6 — history-only catalog merge 257–2048 — CODE READY (узкий набор).** Existing native exact history ledger shared bound 2048, same locks, digest receipt, physical redirect IDs and 2050 SQL parameters max, 256 position cap unchanged; >2048 and mixed/linked/stage/company cases remain. No new writer.

Общая проверка A1468–A1473: App.Checks Release (cross-target) 0 ошибок; Core.Tests 522/531, все 9 исходных сбоев воспроизведены на прежнем main (точное совпадение имён). All new checks pass; native owned sparse proof and plain full fallback separately verified. Живой WPF/SQL отдельно.

<a id="s01-accept-a1474"></a>

- [ ] **A1474 — №10.7.2 — ordinary Summary↔Totals confirming return — CODE READY (узкий набор).** Existing AcceptedCostVisits exact source/frame/owner/cursor/receipt, reuse computed aggregate when source hidden and current visit returns; failed hidden source withdraws exact old Summary baseline and Totals pending scalar token. Company FinancialRoot Summary pinned (Totals excluded); complex group/linked no cross-tab native witness remain. WPF cases added, not run.

<a id="s01-accept-a1475"></a>

- [ ] **A1475 — №15.8.2 — native canonical signed parent guard during allocation — CODE READY (узкий набор).** Existing canonical parent before/after journal/late native receipt, exact signed peer contribution and all material percent tags under existing scopes; reject stale parent and changed untouched part even equal aggregate. No extra unsigned read or DML. Legitimate changing contribution needs protected atomic parent sync; stage full VAT/discount display remains 15.8.1.

<a id="s01-accept-a1476"></a>

- [ ] **A1476 — №10.6.1/2 partial, 10.6.3 complete — accepted cross-tab preview and authoritative handoff — CODE READY.** Same exact owner/writer/checkpoint and native graph, four SMR modes and warm/cold Totals; actual fact cold Summary/Totals. Shared display loan only reprojects filters/group/sort when source unchanged, never replays SQL; late authoritative SetDocument retires loan, new exact cursor and semantic viewport. Linked/stage/KS, already in-flight prewarm, warm changing cohort and mixed discount/fact/inverse still 10.6.1/2.

<a id="s01-accept-a1477"></a>

- [ ] **A1477 — №13.7.1/2 and 10.7.3 KS recovery — CODE READY (узкий набор).** Exact displayed editor owner for stale quantity/charge draft, unknown speculative quantity/sections/financial forecast revoked before journal await; positive prefix plus stopped tail still requires full current read; own history only confirmed, no replay. Embedded hidden readback harness covers departure/return; actual workspace radio/detached linked mode and complex estimate group remain separate.

<a id="s01-accept-a1478"></a>

- [ ] **A1478 — №14.8.1 — collapsed direct stage group order — CODE READY (узкий набор).** Exact full native root/child bands and current folded visible subsequence, same stage section, existing typed order/receipt/Undo and stage allocation digest. Hidden children retained; full view/ownership proof before admission. Cross-section would violate native stage source system, deeper model unsupported.

<a id="s01-accept-a1479"></a>

- [ ] **A1479 — №04.5.2 — reviewed direct native family preserve during spec import — CODE READY (узкий набор).** Existing explicit candidate parent review confirms all physical source→native child IDs; complete exact direct family membership, source label/unit and physical parent/section, no ambiguous inference. Existing kept-row native attestation in one append+other ordinary qty receipt/Undo, raw values/manual fields/provenance unchanged; independent new root required, no quantity-only bypass. Disputed child-specific rename/duplicates/linked/procurement/formula family remain.

Общая проверка A1474–A1479: App.Checks Release (cross-target) финальная сборка 0 ошибок; Core.Tests 492/498, все 6 исходных сбоев воспроизведены на прежнем main (точное совпадение имён). Две source-проверки обновлены к фактическому защищённому маршруту и прошли. Живой WPF/SQL отдельно.




<a id="s01-accept-a1483"></a>

- [ ] **A1483 — №10.7.3 — real embedded KS↔KP workspace radio return during readback — CODE READY.** Actual SetContractWorkspace/BindOwnedKs2 launch no longer refuses same active owner required read when compatible parent floor advances; mandatory read consumes latest exact floor, stale result discarded, no rebind/intent replay. Existing actual detached linked display is read-only, defensive unexpected active write still pinned. WPF radio/held reply test added, live separately.

<a id="s01-accept-a1484"></a>

- [ ] **A1484 — №14.4.2 — exact selected section/subsection clipboard source — CODE READY (узкий набор).** Existing EstimateClipboardProjection.Build supplies emitted physical source IDs from exact native selected header and complete root/direct family; no duplicate expansion, hidden children and mixed selected component proven, first section typed review/receipt/Undo reused. Old `[n]` resolved before save; persisted unsupported external @/[n] and deeper native families remain. 07.6 atomic linked group copy requires explicit whole map; no fake sequential copy.

<a id="s01-accept-a1485"></a>

- [ ] **A1485 — №16.4.3.1 — remove duplicate first native KP read — CODE READY.** Exact same connection/transaction read-only Snapshot generated-slot probe reused by insertion section capture; empty exact native zero root/section original retained rather than second identical batch. Nonempty one SELECT less, empty five SELECTs/one command less with prior identity probe (four if absent); independent owner, financial/header/range and write/terminal guards unchanged. No global cache; live latency separate.

Общая проверка A1480–A1485: App.Checks Release (cross-target) финальная сборка 0 ошибок; Core.Tests 519/528, все 9 исходных сбоев воспроизведены на прежнем main (точное совпадение имён). All new cases pass. Живой WPF/SQL отдельно.



<a id="s01-accept-a1488"></a>

- [ ] **A1488 — №13.7.1/2 and 16.3.3.2 — current admitted complex group failure recovery — CODE READY.** Exact captured group/member/owner/editor before CancelEdit, shared raw recovery ledger for KP/Materials/Summary; rejected/unknown forecast row/tile/group/native pending display withdrawn before journal/drain, existing exact own prior state and reconcile-only no replay. Standalone group without scalar burst covered. Ordinary and KS prior [A1468](#s01-accept-a1468), [A1477](#s01-accept-a1477); live WPF/SQL separately.

<a id="s01-accept-a1489"></a>

- [ ] **A1489 — №06.3/4 — retained/shared/protected native extra financial deletion — CODE READY (узкий набор).** Existing full legal financial/peer proof and bounded XML target membership, exact global inbound @ absence, retained protected native rows/own aggregate and own line removal; current ActSheet retained row readback, section shares and peer/signed history unchanged. Explicit menu/clear requires proof rather than generic fallback. Stale zero-input @cascade changing survivors and allocations still not proved.

<a id="s01-accept-a1490"></a>

- [ ] **A1490 — №07.5 — exact populated ordinary company stage trash forget — CODE READY (узкий набор).** Existing immutable prior deletion receipt/envelope, actual company/parent and complete section/subsection/direct family, exact retired PK/semantic m²/@ID edges before/after journal; existing last-stage/nonzero and protected/legal guards retained, no live DML/new Undo. 07.4 absent atomic group envelope; remaining protected/multi-root/legacy snapshots not admitted.

<a id="s01-accept-a1491"></a>

- [ ] **A1491 — №16.4.4.1 — addressed standalone system-SMR KP readback — CODE READY (узкий набор).** Exact own literal qty/price/known note receipt, native leaf postimage, same complete terms and entire unchanged native systems set including raw SMR bits, owner/name/stage_src. Full graph seven result sets → narrower three (plus identity unchanged), canonical totals/fallback retained. Direct system transfer and company/linked graphs remain. 08.2/3 compatible durable GUID rollout/draft history indexes and own inverse not available; no unsafe activation.

Общая проверка A1486–A1491: App.Checks Release (cross-target) финальная сборка 0 ошибок; Core.Tests 902/910, все 8 исходных сбоев воспроизведены на прежнем main (точное совпадение имён). Исправлена реальная потеря native witness: общий CostRowPreview не удерживает прежний raw при равном нормализованном значении pending-проекции; все новые проверки прошли. Живой WPF/SQL отдельно.

<a id="s01-accept-a1492"></a>

- [ ] **A1492 — №10.7.2 — exact company warm Summary↔Totals confirming return — CODE READY (узкий набор).** Canonical prepared company qty/price/purchase FIFO frame with exact owner/raw same HeaderBasis and actual accepted amounts, separate read-only display lease uses existing visits/PaintAcceptedWarmTotals and does not permit new input. Company direct PNR/transport reverse exact warm Summary; original writer/collector owner and receipt remain. Cold/unprepared/linked/complex group remain.

<a id="s01-accept-a1493"></a>

- [ ] **A1493 — №16.1.6.1/2/3/4 — existing historical money checks — CODE READY.** Tests only: exact native signed line/act fields unchanged through admitted direct sale/work and own inverse, signed header/VAT/form/tag guards unchanged. Fixed golden actual Totals SQL batch/reprice 4 SMR × true/false/absent × top/included VAT; exact KS rows_exact/discount/manual stored cents, locked complex m²/component/formula/excluded/nested/correction and existing linked-stage fixed peer policy. No arithmetic change, no global native row policy activation; 16.1.3.x/5.1 separate. Live signed SQL acceptance remains.

<a id="s01-accept-a1494"></a>

- [ ] **A1494 — №16.3.2 and 16.3.3.1 partial — admitted group work/SMR display — CODE READY.** One shared exact native rate frame for prepared and standalone KP viewport expanded/recycled real group members; Summary merged/system retail groups paint only at actual admission, existing markup/ordinary scalar preserved. Exact standalone canonical AcceptedMoneyImage footer, no guessed linked totals; nonordinary/other standalone dependent sums still 16.3.3.1, broader version handoff 16.3.4.

<a id="s01-accept-a1495"></a>

- [ ] **A1495 — №06.3/4 and parent №06 — financial zero-input extra formula cascade — CODE READY.** Actual shared complete quantity graph and same native legal financial policy, exact stable protected section order and full old/post surviving quantities/rates/SMR/materials; print/editor distribution agrees, legal Aggregate and peer/signed before/post journal. No narrow financial zero fallback, no structural ID Undo; full-rest retains existing reviewed separate operation. Earlier private extra [A1471](#s01-accept-a1471), shared/retained [A1489](#s01-accept-a1489), signed/physical exact proof and complete old criteria in [pre-close S1_START](https://github.com/xBonkx/CsharpGMC/blob/85cb7373b012ef32238cad07bd8e5bda2ca96413/docs/S1_START.md). №06 all enumerated supported code checks now in acceptance; native SQL/WPF and financial acceptance pending, not a release claim. Unsupported/foreign new IDs and external references remain fail-closed, not a deletion permission.

<a id="s01-accept-a1496"></a>

- [ ] **A1496 — №11.5 — mixed Summary procurement creation preserves actual fact — CODE READY (узкий набор).** Exact existing native procurement IDs and nullable FLOAT fact incl zero in same Snapshot and native before/after journal, shared scope/untouched fields, supplier-only DML creates only absent rows and own receipt/inverse. Existing independent first→first pending route remains; arbitrary pending edit waits exact fresh publication, no stale replay/duplicate.

<a id="s01-accept-a1497"></a>

- [ ] **A1497 — №16.4.4.2 — singleton linked exact note addressed readback — CODE READY (узкий набор).** Reuse existing mixed addressed purchase+note native root/absence, complete linked terms and same exact own forward/Undo/Redo journal, no acts/unlocked same legal owner. Project own note without financial change, skip full seven-result graph/all-root scan and separate duplicate decoder. Other changed linked stage/act/copy graphs remain.

Общая проверка A1492–A1497: App.Checks Release (cross-target) финальная сборка 0 ошибок; Core.Tests 756/763, все 7 исходных сбоев воспроизведены на прежнем main (точное совпадение имён). Историческая isolated fixture использует точный discount_percent и все фиксированные golden checks прошли; нулевой cascade и все новые проверки прошли. Живой WPF/SQL отдельно.


<a id="s01-accept-a1499"></a>

- [ ] **A1499 — №15.6 — first plan with incomplete surrounding snapshot — CODE READY.** Existing addressed purchase route, exact native pair/whole-family proof and authoritative fallback when witness missing. Equal record but changed native witness now replaces old mounted source. Actual standalone first receipt then complete freshly read family and child; exact NULL/0, actual invoice and supplier, independent own Undo. Mixed early input before proof remains №15.5.

<a id="s01-accept-a1500"></a>

- [ ] **A1500 — №16.3.4 — read-only tab handoff exact version — CODE READY.** Freeze admission session, enabled kinds, complete checkpoint including journal/version/retention. New visit checks actual version even for cached cold source; same-visit filter/sort may reuse checked data. Existing authoritative SetDocument retires invalid/wrong-owner loans and reads actual cursor. No relabelling or new write admission; other group sums separately.

<a id="s01-accept-a1501"></a>

- [ ] **A1501 — №05.5 — workbook transport for legal/stage forms — CODE READY (узкий набор).** Existing legal native peer/header/line/storage witness, whole group digest, shared typed group and direct transport writer, one receipt/inverse, postjournal native article/note and signed-peer protection. MAIN/ДС with KS/special forms and parent/stage group. Draft legal sale repricing, staged sale and components remain.

<a id="s01-accept-a1502"></a>

- [ ] **A1502 — №11.6 — ordinary standalone complete Summary group name/unit — CODE READY (узкий набор).** Exact Summary MaterialsMerge key and frozen native physical IDs/catalog/formulas; reuse typed group write with before/after membership, owner/cursor, exact receipt and own inverse, immediate preview and common recovery. Filtered/supplier/linked/company/fact/component-bearing/reclassification remain.


Общая проверка A1498–A1503: App.Checks Release (cross-target) финальная сборка 0 ошибок; Core.Tests 749/752, все 3 исходных source failures воспроизведены на прежнем main (точное совпадение имён). Исправлены две новые тестовые фикстуры без изменения production: настоящая группа одинаковых name/unit и запрет искусственного transport receipt без terminal snapshot. Все новые проверки прошли. Живая WPF/SQL отдельно. Номера карточек отражают прежнюю очередь перед уплотнением 25.12 15:38.

<a id="s01-accept-a1504"></a>

- [ ] **A1504 — №09.7.1 — exact plan token across warm KP↔Materials — CODE READY (узкий набор).** Existing forward purchase→KP price/work exact current cost and borrowed plan token, raw expected native plan with same floor; actual plan scalar retained once second admitted. Reverse KP price→different ordinary no-proc/no-fact plan uses existing WarmInputPrefix/actual distinct native commands + exact plan slot; shared aggregate suffix plan leaves KP header unchanged. Four held WPF code paths not run live. Reverse work/SMR→plan and forward combined Materials return remain.

<a id="s01-accept-a1505"></a>

- [ ] **A1505 — №14.4.3.2 — mixed company KP batch native readback — CODE READY (узкий набор).** Existing exact per-root native/receipt checks for all ordered qty/price/plan/note preserved, then one shared RequireCurrentFinancialRootRanges with exact keys and procurement NULL fact/absence/area/child/stage/act/movement; N→1 SQL range commands (128→1). Full graph fallback and peer publications retained, unrelated roots excluded. Other linked/legal/supplier/fact/group/structural packages remain.

<a id="s01-accept-a1506"></a>

- [ ] **A1506 — №10.7 — native selection and linked family guards — CODE READY.** Exact disjoint position-only markup selection; legitimate supplier header+leaf union unchanged. Capture complete immutable write selector (labels/type/fact/components/supplier role, own IDs/order) for editor and worker; reuse strict native leaf probe before and after journal and own inverse. Existing linked act/stage/known m² and malformed/foreign/group procurement guards tested across supported commands; unsupported identity variants belong to 10.6, actual Windows/native SQL separately.

<a id="s01-accept-a1507"></a>

- [ ] **A1507 — №11.5.2 — exact parent header native retention — CODE READY (узкий набор).** Single/repeated own FIFO header across all four SMR modes, exact native company/ordinary owner, complete old no-other-contract/act identity and graph. Common Advance/Project + LiteralTermsCurrent; omit full native position identity recapture and full graph query, bounded header/tag and exact systems where applicable. Linked/stage/KS, other mixed or foreign windows remain full authoritative path.

<a id="s01-accept-a1508"></a>

- [ ] **A1508 — №13.8.1/2 — direct stage canonical totals terminal proof — CODE READY (узкий набор).** One existing two-owner Totals batch before and after within actual direct stage money/SMR/transport write; canonical stage/parent complete totals, exact native VAT/discount/tag, common WithClientArticles and SmrForMode, own inverse restores actual prior pos-mode SMR. No extra normal editor reads or historical rule changes. Nonfixed linked price graph and signed allocation changing parent contribution remain separate.

<a id="s01-accept-a1509"></a>

- [ ] **A1509 — №14.2.3.1 — native complete warm Summary reuse — CODE READY.** Legal MAIN/ДС incl numbered and act, parent KP and stage, complex ordinary native complete provenance sealed only on canonical reader, exact owner/checkpoint/admission/roles and fresh nonposition member/terms for linked/KS (systems/acts/inbound lines/objects/tags), reuse wide immutable positions. General+plan 2→1 calls, linked/KS 9→8 sets and eliminates wide 10k×14 native position remapping; ordinary 9→4, numbered plan-only 9→7. Projected/incomplete/expired/mismatched sources retain authoritative fallback, no write admission. Native live linked and KS checks separate.

Общая проверка A1504–A1509: App.Checks Release (cross-target) финальная сборка 0 ошибок; Core.Tests 788/795, все 7 исходных source failures воспроизведены на прежнем main (имена совпали; ParentReadbackRequiresExactProcurementWitnessInTheSameSnapshot: прежняя следующая проверка также отсутствует в baseline). Обновлена одна устаревшая строковая проверка с сохранением прежнего native guard и добавлением exact plan proof. Все новые проверки прошли. Живой WPF/SQL отдельно.

<a id="s01-accept-a1510"></a>

- [ ] **A1510 — №08.6 — catalog native history up to 10000 rows — CODE READY (узкий набор).** Existing exact source/target native history digests/physical IDs and all unchanged contract/FLOAT/raw dates/ticks; shared RedirectCatalogHistory chunks source IDs up to 2048 (max 2050 parameters, 10000→2048×4+1808) in one existing transaction/receipt, each exact affected count and final source absence, no intermediate commit. Target-only rows not rewritten. Existing 256 position and fill-work limits unchanged; no invented inverse. Mixed/linked/stage/company and larger remain.

<a id="s01-accept-a1511"></a>

- [ ] **A1511 — №04.5.2 — reviewed non-equivalent/duplicate direct child family — CODE READY (узкий набор).** Existing parent candidate, complete count/unit/owner/provenance and native eligible children, explicit per-child 1:1 ordinal→ID selection with no default. Fresh offer binds exact chosen physical child and preserves existing name, qty, manual price/notes/provenance. Reuse typed kept-row append and ordinary quantity combined receipt/inverse, no new DML. Linked/procurement/formula/m²/deeper/unequal counts/duplicate source parents remain.

<a id="s01-accept-a1512"></a>

- [ ] **A1512 — №09.5.3 — accepted fact in filtered/sorted Summary — CODE READY (узкий набор).** Existing ordinary native fact writer, exact same completed owner/checkpoint/admission and source family/order/raw fact/supplier; use existing TryShowSummaryMoneyShape and viewport/selection restoration rather than painting obsolete row order. NULL vs zero and missing-price membership. Dynamic filter change cancels captured shape; mixed discount+fact and unadmitted legal/linked writer remain.

<a id="s01-accept-a1513"></a>

- [ ] **A1513 — №13.7.1 — Materials native direct m² area family — CODE READY.** Exact same completed KP identity/owner/checkpoint and complete native family/siblings/area operands; existing typed area quantity + parent + formula atomic receipt/own inverse. Canonical EstimateDeletePreview totals and existing MaterialMoneyBatch/aggregate/paint both rows, no new queue. Direct ordinary unsigned only, pending cross-tab authoritative refresh outside this step. Sixteen SMR/VAT/row-rule checks and native drift/sibling/signed/inverse.

<a id="s01-accept-a1514"></a>

- [ ] **A1514 — №09.7.1 — exact plan + positional SMR warm pair — CODE READY (candidate).** Same existing Plan/Work typed commands and exact KP raw native work CAS/real token, Materials source retains qty/price/plan and uses no fictitious work cell. Forward mixed return and reverse positional work→distinct plan via existing accepted-frame publication; WPF held checks compile, runtime separate. General linked/company/complex pending pairs not admitted.

<a id="s01-accept-a1515"></a>

- [ ] **A1515 — №05.5 — linked/legal sale workbook — CODE READY (узкий набор).** Actual menu and exact native literal root owner/system/name/unit, component parent with unchanged children, typed parent propagation/independent stage roots, actual one CreateCellsCore/full graph/receipt/inverse. Native reviewed legal peer/act-line/header/storage witness masks only graph-owned unsigned prices and stage amounts; shared canonical KS allocation/financial policy exact rank/owner and signed history. No new DML. Unreviewed historical/stage-owned drafts, inherited copies/non-KP copied roots and standalone company component packages remain.

Общая проверка A1510–A1515: App.Checks Release (cross-target) финальная сборка 0 ошибок; Core.Tests 686/689, все 3 исходных source failures воспроизведены на прежнем main (имена и причины совпали). Все новые проверки прошли. После восстановления облака код базы не менялся, рабочая БД не открывалась. Живой WPF/SQL отдельно. A1514 не закрывает весь 09.7.1 до доказательства actual held pair; A1515 дополнительно требует raw NativeDecimal СМР/transport для распределённых актов из того же native witness.

<a id="s01-accept-a1516"></a>

- [ ] **A1516 — КС: сводная по выполнению, денежный остаток и нижние итоги (пожелание владельца 25.12 16:10) — CODE READY.** Existing loaded p.Price as «Цена за ед., ₽» and existing raw LeftSum as «Σ Остаток, ₽», numeric sorting and same LeftSum profile ID; old progress profile order inserts Price only if absent. Existing theme/local KsFooterTile-derived cards and shared panel; selection amount from raw LeftSum of unique actual current physical positions, signed/zero and no section duplicates, reset on hide/filter/rebind. No SQL or amount rule changes. Live WPF separately.

<a id="s01-accept-a1517"></a>

- [ ] **A1517 — КС: отдельный фильтр «Остатки вне акта» (пожелание владельца 25.12 16:15) — CODE READY.** New positive RestRaw>1e-6 AND !InAct only, existing «Остатки» and «В акте» unchanged, «Все» clears all retaining search. Existing common BuildActRowFilter, exact ActFilterState across opening/prefix/viewport/queue/readback; partial marked/corrected positions hidden, ancestor sections only. Preserve pending editor/native receipt and neighboring selection. No SQL or financial changes. Live WPF separately.


<a id="s01-accept-a1519"></a>

- [ ] **A1519 — Summary opening regression + native capture — CODE READY.** Actual owner-scoped opening call with three enabled kinds passed direct ClientCapture and was unconditionally rejected. Use same OpeningClientInputs native row capture and finish exactly once, metadata or direct (both refused); preserve native work/price/qty, same canonical header, missing-term full fallback, no extra position scan. All 4 SMR modes and both capture callers. Other 11.3.3/4 exact cost scalar/supplier/component maps remain.

Общая проверка A1516–A1519: App.Checks Release (cross-target) финальная сборка 0 ошибок; Core.Tests 129/130, один исходный toolbar source test с exact same failure воспроизведён на прежнем main. Все новые проверки прошли. Новые пользовательские КС-сценарии WPF не запускались живьём; рабочая БД не открывалась.


<a id="s01-accept-a1521"></a>

- [ ] **A1521 — №14.4.4.1 — standalone systems-mode direct SMR/transfer exact readback — CODE READY (узкий набор).** Existing exact typed structural receipt + complete own-only event window retains previous native graph after full current system terms and canonical SMR equality check, 7→3 graph sets, direct/in-mode own inverse; full KP identity/document read remains. Company/linked/legal/other-mode inverse and uncertain/foreign event full fallback.

<a id="s01-accept-a1522"></a>

- [ ] **A1522 — Новая КС-2: общий стиль диалога (пожелание владельца 25.12 16:27) — CODE READY.** Existing DynamicFormLayout/common button styling; contract + muted hint, act date and period, centered compact form with default Enter/cancel Esc and proper initial focus. Shared named UiDateField extracted unchanged from existing ShipmentDateField (explicit opt-in both consumers; no implicit global theme), native calendar/date tracking and validation/create logic unchanged. Live WPF separately.


<a id="s01-accept-a1524"></a>

- [ ] **A1524 — №14.4.4.2 — exact single linked native root sale readback — CODE READY (узкий набор).** Existing full graph writer/one own ACK and inverse, ordinary non-company linked root with actual stage own copy/money/unsigned act updates; same WarmLinkedTermsSql/decoder for exact contracts/systems/acts/lines/tags and bounded changed native position packet, retains expected untouched rows, no full position result. No extra write admission, full fallback for company/legal/partial/foreign/silent/multiroot; quantity/other shapes remain.

<a id="s01-accept-a1525"></a>

- [ ] **A1525 — КС: «Одинаковые вместе», раскрываемые группы (пожелание владельца 25.12 16:24) — CODE READY.** Same canonical physical rows, shared CostViewGroups.InFirstSeenOrder + MaterialsMerge.IdentityKey(native name/unit), after existing search/physical eligibility; ordinary duplicates across systems, extras/singletons separate. Native WPF view grouping, read-only virtualized group disclosure, raw aggregate qty/left/actual line amount; no invented unit price, no synthetic writer or redistribution. Actual expanded rows only selection/keyboard/export/batch, viewport/owner fences retained. Header aggregates actual native/legacy projected and confirmed raw source; transient scoped editor text is not parsed as confirmed, live accepted pending aggregate still subject to separate proof. Live WPF separately.

Общая проверка A1520–A1525: App.Checks Release (cross-target) финальная сборка 0 ошибок; Core.Tests 324/326, оба прежних source failures воспроизведены на прежнем main (exact same test names). Исправлено имя новой локальной переменной и строковая проверка exact system fallback chain. Все новые проверки прошли. Три пользовательских изменения КС на живом WPF ещё не проверены. Рабочая БД не открывалась.

<a id="s01-accept-a1526"></a>

- [ ] **A1526 — №06.4 — exact native single-stage late restore receipt — CODE READY (узкий набор).** Existing original nullable company included in native fingerprint and late target parent/child proof; same-other-company drift refused. Native active parent full ordinary KP shape, archive/migration guard as creation; same exact root/audit PK receipt, no new SQL calls/DML. Multi-root independently deleted snapshots lack original group cohort envelope; no guessed grouping.

<a id="s01-accept-a1527"></a>

- [ ] **A1527 — №14.4.4.1 — direct company system native amount readback — CODE READY (узкий набор).** Existing structural receipt and same fresh native owner/system/act/group/source and exact entry bits; reuse complete own event window and existing system/tag/header terms + canonical Totals and exact refreshed independent company quantity set. Direct own inverse, no extra writer/capability. Aggregate company/linked/legal/peer/uncertain fallback. 13.8.2 signed allocation has no parent target/receipt or own inverse, preserve existing guard.

<a id="s01-accept-a1528"></a>

- [ ] **A1528 — №08.6 — native mixed leaf + history catalog merge — CODE READY (узкий набор).** Existing single leaf command/receipt for 1–52 ordinary independent source leaves within actual 998 budget, empty target position range, combined native history 1–10000. Both actual capabilities in same Snapshot preview and HOLDLOCK admitted tx, exact full native old/post positions and history, bounded redirect source chunks, one provisional receipt, source absent and full target proof. Old history-free/history-only unchanged, no invented inverse/new schema. Used target, linked/stage/company and larger remain.


<a id="s01-accept-a1530"></a>

- [ ] **A1530 — №09.6.2 — КС group accepted pending own quantity/amount — CODE READY (узкий набор).** Real prepared native ordinary command and exact receipt rate (including preserved historical price), actual native mounted row/owner, same pending-cell token, no formatted draft parsing. Existing LineAmount and group dictionary, collapsed actual members included only accepted commands, immediate own preview and direct ACK retained until authoritative readback; refusal/unknown withdraw, stale token cannot clear successor. No extra SQL/queue; generated/unsupported rows remain. Held native WPF separately.

<a id="s01-accept-a1531"></a>

- [ ] **A1531 — №06.3 — reversible ordinary empty ДС with protected retained MAIN — CODE READY (узкий набор).** Existing paired empty ДС trash/restore native retained MAIN exact signed estimate author/date/content or unlocked local signed/draft acts; numbered/unnumbered native read-only owner, native VAT and zero selected DS contribution, retained nonzero sums and exact act headers/lines/KS3 storage unchanged pre/post journal. No new legal archive marker. Existing Create/Excel and irreversible Forget keep old strict guards. Special/non-sum, selected nonneutral, signed retained ДС in numbered MAIN and legal multi-root envelope remain.

Общая проверка A1526–A1531: App.Checks Release (cross-target) финальная сборка 0 ошибок; Core.Tests 372/373, единственный исходный source failure воспроизведён на прежнем main (точное имя/проверка). Обновлена строковая проверка exact structural receipt output (дополнительный native system terminal). Все новые проверки прошли. Живой WPF/SQL отдельно, working DB untouched.

<a id="s01-accept-a1532"></a>

- [ ] **A1532 — №09.7.2 — company Totals → cold Summary native header loan — CODE READY (узкий набор).** Exact currently published native own direct PNR/transport batch incl header-only ACK without Opening, exact owner/checkpoint/kinds/real mounted accepted receipt command fields; reuse same complete retained HeaderBasis.Amounts via AcceptedMoneyImage.ProjectSummary, no second SQL or writer, same direct return. Complex/linked/cold reverse company root and unprepared source remain.

<a id="s01-accept-a1533"></a>

- [ ] **A1533 — №08.6 — native catalog merge to used ordinary target — CODE READY (узкий набор).** Existing single typed leaf command/receipt for ≥1 source and ≥1 retained target ordinary independently reviewed leaves, total ≤52 under actual union owner scope 998, combined history 0–10000. Shared exact indexed before/after union native positions/history sorted by physical IDs; one proof per owner, only source catalog links move, retained target native links shared expectation not DML. Existing irreversible semantics unchanged. Source unused→used target, larger, linked/stage/company/acts remain. №07.2 old durable GUID gate remains blocked pending actual compatible retained reader rollout, no new protocol.



<a id="s01-accept-a1536"></a>

- [ ] **A1536 — №04.5.2 — reviewed repeated parent labels and exact native extra child preservation — CODE READY (узкий набор).** Existing explicit nested one-to-one family offer for repeated/renamed source parents, fresh actual physical parent/child ordinal→ID map; release only unresolved family rows from occupancy, reject unreviewed duplicate append. Exact source<native subset maps explicit chosen children, unmatched complete native eligible extras retained read-only and entire graph terminal/own inverse. No new SQL/DML; disputed source>native newly added children/linked/formula/m²/deeper still not guessed.

<a id="s01-accept-a1537"></a>

- [ ] **A1537 — №06.3 — reversible rich retained legal peer proof — CODE READY (узкий набор).** Existing shared read-only retained legal identity/content across numbered MAIN/signed DS, rich retained reviewed special form or non-sum terms (all four supported modes), raw VAT/local act headers/lines/KS3 storage + canonical ActInfo/Totals.ReadSelected confirms selected zero and exact retained per-doc sums. No new arithmetic, selected strict neutral and irreversible Forget unchanged; mixed VAT, selected nonneutral, foreign/unreviewed and multi-root envelope remain.

Общая проверка A1532–A1537: App.Checks Release (cross-target) финальная сборка 0 ошибок; Core.Tests 435/442, все семь исходных source failures воспроизведены на прежнем main (exact names). Исправлено экранирование строки новой source-проверки; production не менялся. Все новые проверки прошли. Живой WPF/SQL отдельно, working DB untouched.

<a id="s01-accept-a1538"></a>

- [ ] **A1538 — №04.5.2 — reviewed surplus direct children to an existing native parent — CODE READY (узкий набор).** Explicit nested offer maps every actual existing child once, each surplus is distinct new-child choice, exact fresh ordinal→ID map; unchanged parent/child manual raw fields, existing ChildAppendTarget/span/shift writer and same full-family terminal/own inverse in one receipt. No new SQL path; no inferred linked/procurement/formula/m²/deeper child. Legacy ordinary explicit mapping remains admitted (regression checks).

<a id="s01-accept-a1539"></a>

- [ ] **A1539 — №08.6 — unused source card to used target — CODE READY (узкий набор).** Actual native source empty indexed position range, exact 1–52 retained ordinary leaves in combined budget, 0–10k history. Shared native preview dispatches empty pair to existing unused adapter and nonempty union to existing leaf adapter. One receipt, zero position DML/event for empty source; exact history and unchanged target witness. Larger/linked/stage/company/acts remain.

<a id="s01-accept-a1540"></a>

- [ ] **A1540 — №09.7.2 — reverse cold company Summary→Totals — CODE READY (узкий набор).** Actual same-checkpoint Summary ClientBasis and native article original/rules, canonical ProjectTotals and exact financial-root operands, no simulated OwnedTotals or SQL; common existing cold Totals binder with owner/visit cancellation, exact raw/rounding/VAT checks and unchanged writer queue. Four SMR modes and contradictory rules/nonce/owner/raw refused. Complex/linked/stage/unprepared source remains.

<a id="s01-accept-a1541"></a>

- [ ] **A1541 — №06.3 — reversible ordinary nonneutral empty DS — CODE READY (узкий набор).** Exact selected ordinary sum/blank form client-charge/discount from existing envelope and Totals.CalculateOne, actual Totals.ReadSelected normalized identities, unchanged rich retained legal peers and complete native family receipt/restore. Whole group has no acts/signatures/KS3/opening/deductions/reserve; mixed VAT, selected special/non-sum, signed or historical and multi-root remain. Irreversible Forget unchanged.

<a id="s01-accept-a1542"></a>

- [ ] **A1542 — №14.1.3.1 — native KP quantity and price transport — CODE READY (узкий набор).** Actual full/sparse physical pair retained for components/work/outside without ordinary sale admission; verified own purchase/note readback rebinds unchanged native operands (reject even same decimal display but different raw native), exact native reservation chain shared between incremental and fallback projection. Canonical existing typed receipt and own inverse preserved. Ordinary direct/group text-only pending token handoff still remains; active cent arithmetic and display policy remain under separate 14.1.5.1; no change to signed eligibility.

Общая проверка A1538–A1542: финальная App.Checks Release (cross-target) 0 ошибок; Core.Tests 414/419, пять точных прежних source failures воспроизведены на прежнем main (имена совпали). Устранена обнаруженная регрессия обычного XLSX mapping и обновлена адресная source-проверка общего cold binder; все новые runtime проверки прошли. Working DB untouched, WPF/SQL отдельно. №13.5.1/2 остаются с конкретными блокерами существующего FIFO, без обхода исходных/native guards.

<a id="s01-accept-a1543"></a>

- [ ] **A1543 — №14.1.3.1 — prepared native ordinary KP input/group token — CODE READY (узкий набор).** Actual admitted typed scalar/group carries native before/desired formula/number to existing preview and FIFO, exact known native mismatch suppresses forecast, ordinary unrelated paths retain old preview. No new writer or row-rounding policy. Full fallback follows raw same-row chain and retains existing independent plain paths. Financial graph group PreparedRates and active cents remain.

<a id="s01-accept-a1544"></a>

- [ ] **A1544 — №05.5 — direct company component + independent leaf sale workbook — CODE READY (узкий набор).** Native all selected roots and complete exact direct child families with shared bounded owner absence query, existing unlinked family digest and protected receipt/inverse. One linked price typed writer for both, no child DML. Inherited copies, unreviewed stage/legal/dependent scopes remain.


<a id="s01-accept-a1546"></a>

- [ ] **A1546 — №14.4.4.1 — independent company aggregate system transfer and reverse modes — CODE READY (узкий набор).** Existing native terminal structural receipt and complete source digest/system values, actual independent company quantity guard retained. Undo to sum/percent/pos verifies native roots/qty/price/work NULL bits from same reader and exact owner/form/rule/rounding, uses canonical ClientBasis; no extra SQL or new arithmetic. Complex linked/legal base and act scope still full fallback.

Общая проверка A1543–A1546: финальная App.Checks Release (cross-target) 0 ошибок; Core.Tests 408/421, все 13 прежних source failures воспроизведены по точным именам на прежнем main (новые runtime тесты прошли). Working DB untouched, WPF/SQL отдельно. По решению владельца новые функции вынесены в [S1_FUTURE_FEATURES](S1_FUTURE_FEATURES.md), это изменение объёма, а не Code Done новых задач. 60→57: шесть доказанно новых остатков вынесены, три старых сценария обнаружены/сохранены. 14 родительских.

<a id="s01-accept-a1547"></a>

- [ ] **A1547 — №06.6 — regular unsigned stage to standalone KP — CODE READY (узкий набор).** Existing native copy only to new independent unlocked target; source header, physical rows, active parent and complete allocation cohort native proof before/after journal, existing exact generated IDs receipt and own target inverse. Shared stage allocation read binds @stage=ContractId, @full=StageOf. Old ordinary/rest unchanged. Fixed signed-stage read-only source remains, no source modification.

<a id="s01-accept-a1548"></a>

- [ ] **A1548 — №12.6.4 — independent legal/special root replacement — CODE READY (узкий набор).** Existing same-count and resize writer for unlocked MAIN/ДС/special KP exact shown complete owner/terms/financial graph and unchanged native legal peer storage. Selected forest, semantic links, catalog IDs, native receipt and own inverse preserved. No general creation admission. Remaining old independent selected forest in documents with other acts/stages and same-count own unsigned act price propagation.

<a id="s01-accept-a1549"></a>

- [ ] **A1549 — №12.7.3 — independent legal/special permanent section deletion — CODE READY (узкий набор).** Dedicated actual published delete basis and operation-specific native identity, existing explicit irreversible confirmation and native tree/semantic closure/one receipt; exact remaining tree, retired IDs and foreign/signed guards. Creation unrelated unchanged. Old parent with independent dependent DS/stages needs full retained native peer proof.

<a id="s01-accept-a1550"></a>

- [ ] **A1550 — №14.1.3.1 — native prepared financial graph group display — CODE READY (узкий набор).** Same admitted typed write/queue, exact selected native scalar/formula map and physical owner before/desired; display-only selected logical witnesses retain actual graph effects, dependent money fallback. Work native bits preserved in exact own readback; actual accepted direct repaint from native desired. Identity qty route still raw text preview; no row rounding policy change.

<a id="s01-accept-a1551"></a>

- [ ] **A1551 — №11.3.3/4 — ordinary acknowledged work scalar/group Summary — CODE READY (узкий набор).** Actual same-checkpoint own receipt and native original number map from existing supplier/ordinary proof, selected native root read A1545 and common immutable group projection/publication. Unchanged supplier/plan/eligibility; exact WorkSell transfer source refreshed via existing reader when necessary. No extra full Summary; actual supplier/fact/create/delete still authoritative fallback until map proof.

Общая проверка A1547–A1551: App.Checks Release (cross-target) 0 ошибок; Core.Tests 493/501, все 8 прежних source failures воспроизведены на прежнем main (точные имена совпали). Все новые runtime tests прошли. Working DB untouched; WPF/SQL отдельно. 13.8.2 не передавался: неподтверждённое прогнозирование parent/rest не принято, защита сохранена. 57/14, целых подпунктов не закрыто.

<a id="s01-accept-a1552"></a>

- [ ] **A1552 — №06.6 — fixed/signed regular stage as read-only source → new unsigned standalone KP — CODE READY (весь прежний штатный сценарий).** Existing copy target writer/physical ID map and own target inverse; source-only native stage/parent exact fixed sum, lock/acts/lines/group allocation and physical bytes before/after sole copy journal. Reuse shared native act and structural owner projections, no mutation admission/source DML or recalculation of signed documents. Unknown/foreign/orphan entry refused. Previously supported unsigned A1547 plus actual old fixed/locked source read-only branch complete; whole linked group copy remains new F03, live WPF/SQL separately.

<a id="s01-accept-a1553"></a>

- [ ] **A1553 — №14.1.3.1 — native KP quantity/price/work input transport — CODE READY (весь критерий переноса данных).** Actual identity quantity exclusive/company and retained component numeric direct after Materials use same prepared native selected scalar/map and admitted callback, exact native source, owner/physical order/receipt, own inverse. Component only quantity label not dependent monetary forecast, own rejected/unknown typed text restored to authoritative value without replacing successor. Together with A1542/A1543/A1550 full/sparse/confirmation and actual ordinary/financial/linked/group typed paths. Source-free new drafts are not SQL originals. Active cent policy 14.1.5.1 separate, no eligibility or rounding changed.

<a id="s01-accept-a1554"></a>

- [ ] **A1554 — №12.6.4 — retained dependent owner replacement and own unsigned draft prices — CODE READY (узкий набор).** Existing same-count/resize exact selected forest in dependent legal owner, complete retained peer native graph and actual receipt-proven IDs; own unsigned draft sale propagation via canonical graph/markup/payable projection and exact act changes in same receipt/inverse, existing SyncActWork canonical recalculation. Incoming stage selected, foreign/selected resize act, unproved old noncanonical draft corrections stay protected.

<a id="s01-accept-a1555"></a>

- [ ] **A1555 — №12.7.3 — parent with direct mapped DS/regular physical stages, independent section deletion — CODE READY (узкий набор).** Existing operation-only native tree reader carries bounded direct peers; exact shown root graph expected only removes doomed IDs and rejects incoming position/system/act refs, retained native signed/unsigned peer header/act/line/tag/storage proof, same irreversible confirmation/typed receipt and postjournal terminal. Ordinary previously admitted unchanged. Computed rest/unmapped/no-company/nested/unknown peer scope still protected.


<a id="s01-accept-a1557"></a>

- [ ] **A1557 — №11.5.2 — linked parent ordinary root quantity retention — CODE READY (узкий набор).** Existing full linked root qty/own inverse and exact journal, only physical root qty/formula terminal and native terms, no repeated full graph read; four SMR modes and signed peers unchanged. Stage allocation/KS/mixed untouched fallback.

Общая проверка A1552–A1557: финальная App.Checks Release (cross-target) 0 ошибок; Core.Tests 543/557, все 14 прежних source failures воспроизведены на прежнем main (точные имена совпали). Исправлены обнаруженные сборочные/строковые проверки, все новые runtime tests прошли. Целиком 06.6 / 14.1.3.1 переданы в приёмку; 57→55 открытых подпунктов, 14 родительских. Живая WPF/SQL отдельно, working DB untouched.

<a id="s01-accept-a1558"></a>

- [ ] **A1558 — №08.2 — штатные обычные company/catalog admin editing and merge — CODE READY (весь старый критерий, audit).** Current SqlWriteProtocolAdmission.RuntimeInstallKinds + exact manifest bindings, SqlRuntimeInstaller/SqlRuntimeObjectCreateUpgrade prepare actual ranges/schema, conditionally admit each enabled kind with explicit backup/idle/approved deployment/epoch; runtime-setup exposes --enable and metadata-only --status. MainWindow.Navigation → CatalogOwnedHistoryAsync/ForSelection → typed rename, unused/history/leaf merge preview/receipt; ReadOwnedCompaniesAsync/PublishOwnedCompanies → typed contact/create/unused delete/metadata. Existing evidence A1242/A1249/A1255/A1259/A1265/A1272/A1533/A1539. No new code/rescan required. Old derived independent price editor never existed (F05), 08.4/08.6 separate. Audit spotted old standalone catalog delete (legacy DeleteAsync→DeleteCatalogItem, not admitted via owned history bar; merge requires genuine target); preserved as 08.7 rather than falsely treating merge as delete. No live admin install or SQL run; acceptance separately.



<a id="s01-accept-a1561"></a>

- [ ] **A1561 — №10.6 — Complete ordinary filtered/sorted group text — CODE READY.** Узкий набор: exact native full membership and filter generation, shared group name/unit typed receipt/Undo, retired editor recovery. No partial membership or unsafe reclassification.

<a id="s01-accept-a1562"></a>

- [ ] **A1562 — №09.5.3 — Mixed fixed discount and accepted first fact display — CODE READY.** Узкий набор: two distinct ordinary roots, shared native fact and sale mapper, separate FIFO receipts and exact owner, KP-mode Summary/Materials and warm/cold Totals. Previously selected same/sup warm Summary remains.

<a id="s01-accept-a1563"></a>

- [ ] **A1563 — №10.5 — Pending Materials literal edit then first known supplier — CODE READY.** Узкий набор: separate ordinary roots, exact frozen native absence/directory/session, existing queue, generated ID receipt and own inverse, rejection/unknown recovery without replay. Other pending Summary/group cases remain.

Общая проверка A1558–A1563: App.Checks Release cross-target 0 ошибок; Core.Tests 511/519 (8 source failures reproduced against base source, exact names match). Все новые runtime tests пройдены. 08.2 audit, 14.1.3.2/3 целиком; отдельный старый 08.7 обнаружен и сохранён. 55→53 открытых подпункта, 14 основных. Рабочая БД не тронута, живая WPF/SQL отдельно.

<a id="s01-accept-a1564"></a>

- [ ] **A1564 — №08.7 — Standalone catalog card delete — CODE READY.** Весь defined old reviewed criterion: separate typed catalog delete, unused/history and exact bounded ordinary reviewed linked leaves, preserve prices and physical positions; removes exact history IDs, shared native scope/audit/receipt and terminal validation, common queue/reconciliation, explicit irreversible confirmation. Runtime manifest/installation optional adapter integrated. Protected company/legal/stage/signed/complex and unproved linkage remain guarded, not merge.

<a id="s01-accept-a1565"></a>

- [ ] **A1565 — №09.5.3 — Accepted fact and discount in grouped Summary — CODE READY.** Весь existing admitted ordinary display criterion: reuse CaptureAcceptedFactSummary with exact native owner/options across kp/same/sup and warm/cold totals; grouped stable projection, shared case across fact-only and mixed fixed sum, no SQL or changed financial arithmetic. Unsupported linked/act writes still protected.

<a id="s01-accept-a1566"></a>

- [ ] **A1566 — №06.5 — Exact nonzero retired stage Forget with retained siblings — CODE READY.** Узкий набор: exact immutable original deletion receipt and before/after membership digests, complete unchanged ordinary sibling native group/parts and parent bounds; only trash entry removed, common irreversible confirmation and terminal guard.


<a id="s01-accept-a1568"></a>

- [ ] **A1568 — №11.3.1/2 — Materials existing supplier/fact addressed ACK — CODE READY.** Узкий набор: existing exact native receipt tuples, same own-only journal/terms and complete role/row map, stable existing fact/supplier for standalone/component/group; no new SQL command. Root first/clear/optional budget transition, supplier regroup/creation remain.

Общая проверка A1564–A1568: App.Checks Release cross-target и RuntimeSetup Release 0 ошибок; Core.Tests 448/459 (11 прежних source failures воспроизведены на прежнем main, exact names match). Все новые runtime tests пройдены. 08.7/09.5.3 целиком переданы; 53→51 открытых подпункта, 14 родителей. Рабочая БД не тронута, живая WPF/SQL отдельно.

<a id="s01-accept-a1569"></a>

- [ ] **A1569 — №07.2/3 — Letter native owner ranges preparation — CODE READY.** Узкий набор: exact native GUID and BIGINT identity PK, trusted single-column FK and 3 leading owner ranges through common explicit runtime installation/backup/epoch prep and metadata status; no GUID writer admission or old-reader fence change.

<a id="s01-accept-a1570"></a>

- [ ] **A1570 — №12.6.4 — Safe legacy replacement retained incoming stages and own act SMR — CODE READY.** Весь remaining safe old criterion: same-count purchase-only selected incoming ordinary stage source retains exact native stage rows and membership; own unsigned plain position SMR recalculated through existing ProjectMarkupActs/CalculateActWork, exact Act.smr_amount and price in same receipt and own inverse, signed peer preserved. Old incoming resize already blocked, unsupported linked sale/qty/name/unit did not sync; unsafe allocated or signed/foreign bypass remains prohibited.

<a id="s01-accept-a1571"></a>

- [ ] **A1571 — №09.7.2 — Standalone Summary logical group to Totals — CODE READY.** Узкий набор: actual admitted complete ordinary logical group, same one existing preview worker and immutable native warm/cold Totals binder, read-only return and exact hidden rollback before reconciliation. Complex graph/unprepared source remains.

<a id="s01-accept-a1572"></a>

- [ ] **A1572 — №10.6 — Complete ordinary complex group editor — CODE READY.** Узкий набор: exact full same-mode ordinary group with fact (even zero), supplier/plan, direct complete component families and ordinary company, existing typed identity, native owner and receipt/Undo. Linked/act/m²/unproved remain.

<a id="s01-accept-a1573"></a>

- [ ] **A1573 — №13.4.4/5/6 — Shared nonfixed linked-stage owner money and current parent preview — CODE READY.** Узкий набор: one two-result scoped native sidecar with exact order/VAT/discount/tag, canonical Totals per unsigned no-act parent/stage, actual current-parent КП/Materials/Summary preview. Separate mounted stage owners, durable handoff/readback and protected cases remain.

<a id="s01-accept-a1574"></a>

- [ ] **A1574 — №14.1.5.1 — Diagnostic early ordinary native sale evidence — CODE READY.** Узкий подготовительный набор: one packed header proof in each current reader only existing explicit diagnostic case ordinary_sale_opening; shares exact raw qty/price and rule, preserves canonical contract and signed policy. No ordinary-mode query overhead or active cents change, pending/ACK/Undo and actual three-tab publication remain.

Общая проверка A1569–A1574: App.Checks Release cross-target и RuntimeSetup Release 0 ошибок; Core.Tests 667/676 (9 прежних source failures воспроизведены на прежнем main, exact names match). Все новые runtime tests пройдены. Целиком 12.6.4 (supported safe old route); 51→50 открытых подпунктов, 14 родителей. Живая WPF/SQL отдельно, working DB untouched.

<a id="s01-accept-a1575"></a>

- [ ] **A1575 — №03.7 — Summary existing procurement supplier with invoice fact — CODE READY (узкий набор).** Узкий набор: exact ordinary singleton/explicit/full identical group known/clear/by-name with existing native fact, preserve native invoice/order/paid/due, 12 untouched raw fields, same ID and exact own Undo. Movement/linked/legal/Materials group remain.

<a id="s01-accept-a1576"></a>

- [ ] **A1576 — №11.3.1/2 — Materials addressed procurement presence and fact transitions — CODE READY (узкий набор).** Узкий набор: root NULL/0/nonzero, longer supplier and generated first/multi native clean ordinary procurement INSERT/own DELETE; exact same role/number/palette rebuild from existing native role selection only when necessary. Special supplier regroup, generated existing-only reassignment, mixed/linked/company/burst still full fallback.


<a id="s01-accept-a1578"></a>

- [ ] **A1578 — №14.4.4.1 — Linked ordinary aggregate system SMR readback — CODE READY (узкий набор).** Узкий набор: source-bound exact original linked parent graph references, same aggregate preservation scan adds actual missing native names/units/work/purchase/order; shared ClientStageMoney and WarmLinkedTerms, own inverse four modes. Direct/child/legal/acts distinct proof remains.

<a id="s01-accept-a1579"></a>

- [ ] **A1579 — №14.4.4.2 — Ordinary linked financial changed-position readback — CODE READY (узкий набор).** Узкий набор: full actual typed scalar price/work/purchase incl bounded groups and company current parent, prior noncompany qty; WarmLinkedTerms batch addresses only changed physical IDs, fresh companion role proofs. Legal/workbook/material-markup/structure remain.


Общая проверка A1575–A1580: App.Checks Release cross-target 0 ошибок; Core.Tests 669/683 (14 прежних source failures воспроизведены на прежнем main, exact names match). Все новые runtime tests пройдены. 50→50 открытых подпунктов, 14 родителей; целые критерии пока не завершены. Живая WPF/SQL отдельно, working DB untouched.


<a id="s01-accept-a1582"></a>

- [ ] **A1582 — №08.6 — Company ordinary catalog leaf merge — CODE READY (узкий набор).** Узкий набор: existing typed leaf/history merge for ordinary company-owned standalone root, exact owner dependencies and native postimage, same 1–52/998 actual scope and history 0–10k. Larger or protected linked remains.

<a id="s01-accept-a1583"></a>

- [ ] **A1583 — №09.7.4 — Warm independent KP and Materials notes — CODE READY (узкий набор).** Узкий набор: two distinct root note/cost_note on exact warm native pages and same owner/checkpoint, shared visit lease/FIFO, independent receipts and own Undo, failure/unknown blocks subsequent command. Cold, identity/numbers and already-started read remain.

<a id="s01-accept-a1584"></a>

- [ ] **A1584 — №10.5 — Pending ordinary Summary first supplier selection — CODE READY (узкий набор).** Узкий набор: actual literal qty/price pending→independent vacant root known/free-name or explicit all-vacant selection, same dialog/native absence/creation receipt and ordered FIFO. No new writer. Other mixed/folded/Materials and publication changes remain.

<a id="s01-accept-a1585"></a>

- [ ] **A1585 — №12.7.3 — Section deletion with retained no-company legacy DS and neutral Rest — CODE READY (узкий набор).** Узкий набор: exact retained mapped no-company/direct historical unmapped DS native identity and content, unsigned calculated rest only when selected physical forest cannot affect quantity/SMR allocation, exact owner/peer/semantic refs and original irreversible receipt. DS own stages still needs nested proof; no signed/foreign bypass.

<a id="s01-accept-a1586"></a>

- [ ] **A1586 — №14.4.3.2 — Mixed generated supplier receipt selected financial readback — CODE READY (узкий набор).** Узкий набор: actual mixed known/by-name supplier existing+generated, exact same protected receipt/reference, standalone no-company/no-acts/links, ≤64 changed native positions using existing LinkedTerminalCurrent; no stale role carried and no extra SQL. Wider mixed legal/structure/financial remain.

Общая проверка A1581–A1586: App.Checks Release cross-target 0 ошибок; Core.Tests 533/538 (5 прежних source failures воспроизведены на прежнем main, exact names match). Все новые runtime tests пройдены. 50→50 открытых подпунктов, 14 родителей; целые критерии пока не завершены. Живая WPF/SQL отдельно, working DB untouched.

<a id="s01-accept-a1587"></a>

- [ ] **A1587 — №01.3 — Shared source-bound warm cross-note numeric FIFO — CODE READY (узкий набор).** Узкий набор: preserves actual source-native tokens across warm ordinary KP/Materials/Summary; independent note→literal qty/client price or origin KP→cost tab plan, exact shared FIFO/receipt and money tail. KP purchase target not admitted by existing literal writer; cold/reverse/group/timing still open.

<a id="s01-accept-a1588"></a>

- [ ] **A1588 — №07.2 — Durable GUID identity/reader generation fence — CODE READY (весь критерий).** Весь criterion for explicit pristine future installation: generation 2 named trusted runtime CHECK, exact immutable launch binding and current strict manifest/epoch, startup/reconnect/receipt/journal/feed exact generation. Old v1 and fixture readers reject GUID window; no actual typed writer admission, no automatic v1→2 retrofit, clean installer/live acceptance separate. 07.3–6 remain.

<a id="s01-accept-a1589"></a>

- [ ] **A1589 — №12.7.3 — Complete safe legacy section removal with nested retained DS stages — CODE READY (весь критерий).** Весь remaining safe old criterion: exact direct and nested retained stage owner/content, native stage/system/position source maps and local act references, lifecycle scopes and exact before/after signature; independent chosen section only. Actual affected links/signed/foreign/overbudget or allocation-changing Rest remain intentionally guarded, original irreversible confirmation and receipt. Parent №12 closed by code and transferred to acceptance.

<a id="s01-accept-a1590"></a>

- [ ] **A1590 — №10.6 — Complete ordinary group with own unsigned draft act name/unit — CODE READY (узкий набор).** Узкий набор: exact native retained selected draft act lines and owner/signature, same native held incoming range guard, typed identity receipt + own inverse/redo, no change to act finance. Linked/stage/m² and signed/foreign/unproved remain.

<a id="s01-accept-a1591"></a>

- [ ] **A1591 — №former 13.4.4/5/6 → 12.4.4/5/6 — Actual nonfixed parent and stage-local money preview — CODE READY (узкий набор).** Узкий набор: fix actual nonfixed admission based on existing exact native model, not fixed MoneyFromStages; shared parent and ordinary mounted stage local model, exact fresh own ACK sidecar. Actual parent→stage separately mounted owner handoff remains.

<a id="s01-accept-a1592"></a>

- [ ] **A1592 — №former 14.1.5.1 → 13.1.5.1 — Experimental exact native first-frame row labels — CODE READY (узкий набор).** Подготовительный узкий набор: shared actual raw NativeSaleCents display in first-frame KP/Materials/Summary only existing explicit diagnostic case, canonical row/contract totals unchanged and zero ordinary query overhead. Pending/ACK/Undo, normal default authority remain.

Общая проверка A1587–A1592: App.Checks Release cross-target и RuntimeSetup Release 0 ошибок; Core.Tests 685/694 (9 прежних source failures воспроизведены на прежнем main, exact names match). Все новые runtime tests пройдены. 07.2 и остаток 12.7.3 целиком переданы; 50→48 открытых подпунктов, 14→13 основных, прежние №13→12, №14→13. Живая WPF/SQL отдельно, working DB untouched.

<a id="s01-accept-a1593"></a>

- [ ] **A1593 — №01.3 — Warm native numeric→note across tabs.** Узкий набор: exact distinct ordinary roots on warm KP/Materials/Summary; actual first numeric origin retained and note has separate FIFO/receipt; independent note withdrawn if skipped after failure. Cold, longer, linked and live timing remain.

<a id="s01-accept-a1594"></a>

- [ ] **A1594 — №10.6 — Complete physical stage and source group identity.** Узкий набор: same-kind complete group, exact physical stage/source native pairs and held incoming/outgoing ranges, no stage DML, own inverse. m² derived and protected/dirty/foreign remain.

<a id="s01-accept-a1595"></a>

- [ ] **A1595 — №12.4.4–6 — Shared stage/client money source handoff.** CODE DONE для трёх оставшихся подпунктов: existing common linked native owner calculation accepts current completed parent source into own fresh stage native graph with exact raw subset/order/terms/cursor; same model powers stage cards and avoids repeated stage Totals.ReadSelected. Inexact, fixed/protected and stale use authoritative fallback; live WPF/SQL separately.

<a id="s01-accept-a1596"></a>

- [ ] **A1596 — №07.3/4 — Existing bound letter draft + append-only own history.** Узкий набор: explicit fresh gen2 registered typed draft, eligible existing ordinary draft body/header editor uses common queue, exact native pre/post journal+history ID, append-only own Undo/Redo, unknown reconcile-only. Existing shared DML, no legacy Save; new draft, date/number, file/send, foreign rich body and full history remaining.

Общая проверка A1593–A1596: App.Checks cross-target и RuntimeSetup Release 0 ошибок; Core.Tests 521/537 (16 прежних source failures воспроизведены на прежнем main, exact names match). 48→45 подпунктов, 13 основных; 12.4.4–6 целиком. Живая WPF/SQL отдельно, working DB untouched.

<a id="s01-accept-a1597"></a>

- [ ] **A1597 - 01.3/01.6/01.7 - Company numeric FIFO including exact absent procurement (narrow live verified, timing not done).** Owner physical diagnostic on 6cf4f48 PID32488, 119 routed next_input/32 editor_ready (not unique physical key count), first attempt to ready median 346.166/max 640.917 ms, admitted event to ready max 22.768 ms, legacy company sparse 11 and 10 full reads; common FinancialRootSeries originally required positive procurement ID. Same exact native FIFO now supports witnessed absence/NULL fact or existing exact NULL fact; common scoped range/membership, no fictional ID, preserve native receipts and own inverse. Test copy restored from owner's backup with exact 17-column lossless storage normalization (6268 native values/defaults verified), official installer verified 40 tables/72711 rows before commit. Doc37 616 roots absent, actual routed click commits 4/4, 3/3 independent next editors while first SQL held, native journal/Undo/Redo true, zero XE events dropped; p95/max 64.1 ms, strict budget FAIL, no Enter events. Two real SQL clients independent B commits while A blocked; 43/43 scopes, 447.6/93.2 ms SQL (not UI); stale overlap, own inverse, foreign Undo, unknown ACK recovered without replay, independent peer preserved. Company peer first procurement create not admitted; no claimed proof. Full five-tab/30-input clean and hardware acceptance, old single ACK retaining untouched fast series, complex roots/linked/fact remain.






Проверки A1597-A1602: combined App.Checks/Core.Tests/RuntimeSetup Release 0 errors / 522 warnings; addressed Core 229/240, all 11 exact old source assertions independently reproduced against 6cf4f48, new runtime-unit tests passed. WPF grid-entry and scoped letter editor 2/2. Doc37 live click functional PASS (strict timing FAIL); two-client absent PASS; no release/version. 45→45 open steps / 13 parents. Actual old object restore (06.4) lacks durable complete old→new map + verified acts; 06.5 protected Forget lacks group receipt; 04.5.2 qty-only reviewed family preimage missing; 08.6 budget 52→53 leaves 997→1016, no safe larger scope; 10.6 composite supplier/linked/draft membership proof missing; 12.8.2 parent allocation writer does not receipt parent SMR/transport. No unsafe partial activation. Working DB untouched.

<a id="s01-accept-a1603"></a>

- [ ] **A1603 - 01.3/01.5/01.6/01.7 - Preserve shared root FIFO after legacy ACK and capture Summary quantity in same packet.** Exact old single company scalar successful own-only FIFO page and source/terminal native graph references rebind retained unchanged root operands, dropping only touched unproved root; no new query, full graph compare or calculation. Actual live previous Summary absent qty mode blocked before editor (raw p.qty missing in same first resultset despite includeQuantity); now requested native qty in the existing packet, same extra_json ordinal, exact typed SQL NULL vs uncaptured witness, no extra query. New unit legacy retention/inverse and raw qty packet proof. Corrected real isolated doc37 click Summary 4/4 native, 3/3 next editors pre-ACK held writer, exact own Undo/Redo, max61.9 ms, 0 XE loss; earlier corrected package Estimate/Materials already 4/4/3 held-click each, max76.2/79.1, exact UndoRedo. Clean routed doc38 90/90 numeric all three, exact reserved money and receipts, same one FIFO each, 30/30 editor_ready/verified; response p95 47.4/42.0/48.9; next p95 61.0/63.0/62.9 and max83.5/64.8/63.6; Enter max47.7/33.4/28.9, strict max50 FAIL. Zero XE loss. Separate cb33a18 doc20066 retained procurement two-client PASS 48/48 scopes, stale/foreign inverse and unknown ACK reconcile, doc38 absent click also prior PASS functional. No actual natural legacy scalar prefix isolated fixture identified (XAML old route not artificially forced); actual physical clean repeat, complex linked/other fields, strict p95/max and five tabs remain.

<a id="s01-accept-a1604"></a>

- [ ] **A1604 - 01.7 - Common opt-in cold numeric submit phase evidence.** Buffered existing observer only, no clock/allocation/I/O if absent. Observe native editor, raw reservation projection, queue creation, pending preview, accepted money, preparation post and burst start. Previous clean diagnostic doc38 on cb33a18: cold Enter48.3 ms (submit24.8), hot submit median0.17; dispatcher unclassified wall p95 31.7 ms with similar native CPU cycles on some fast and slow turns, no assumption all delay is production work. Native Enter can scroll/layout even if target was initially visible. No artificial warmup or scheduling delay. Actual owner physical baseline is distinct.

<a id="s01-accept-a1605"></a>

- [ ] **A1605 - 12.8.1 - Complete nonfixed stage scalar/group shared canonical money display - CODE DONE, live acceptance separately.** Old remaining active cross-tab VAT/discount native linked scalar graph route now uses same exact current `PreviewLinkedClientMoney` as group and Materials/Summary; only `displayAccepted` with native change/current mounted owner paints shared provisional canonical footer, restore on rejection/uncertainty while source still current; same exact confirmed stage/parent money frame/readback and own receipt. A1508 native attached articles terminal exact, A1595 completed actual handoff/cards, A1600 exact native frame reuse; no repeated query or separate algorithm. Fixed/signed/unsupported owner retains existing authoritative fallback; 12.8.2 allocation parent synchronization still open. Domain and source tests pass; live stage parity separately.

<a id="s01-accept-a1606"></a>

- [ ] **A1606 - 07.4 - Native date, manual number, auto allocator and bound company picker.** Existing shared allocator under sorted native year range locks, binary exact persisted computed columns and unique filtered index, exact proposed native receipt with transaction revalidation, own Undo/Redo restores exact number, no reallocation/stale/unknown replay. Same snapshot company reader/old ordering and field copy, no linking. Exact predicate on isolated actual schema returns 1 (no actual letter rows); guarded WPF native manual/date/format check passes. Actual SQL numbering and reopen saved rich body safe decoder remain; 07.3 new/unbound draft, 07.5 files, 07.6 sending separate. No fake whole closure.


<a id="s01-accept-a1608"></a>

- [ ] **A1608 - 04.5.2 - Explicit complete reviewed direct family plus independent qty-only.** No append or family writes. Same comparison Snapshot binds exact retained native family/member/section proof and indexed protected ranges, shared AttestKeptRows/native SHA digest in intent; before/after DML/journal and late readback/inverse require exact family. Peer drift rejected, own Undo only changes own unrelated quantity. Deep/subset/linked/protected/append and different family semantics remain; live SQL separately.


Проверки A1603-A1609: combined App.Checks/Core.Tests/RuntimeSetup Release 0 errors / 522 warnings (initial and corrective after live-discovered Summary missing qty). Core 569/578, all 9 exact old source assertions present against cb33a18, all new runtime-unit tests passed; WPF --grid-edit-entry-check, --letter-draft-editor-check, --summary-price-exchange-check 3/3. Actual isolated clean doc38 90/90 all three, max/p95 next remain >50, 0 XE loss; no version/release. 45→44 / 13 parents. Working DB untouched.

<a id="s01-accept-a1610"></a>

- [ ] **A1610 - 01.3/01.5/01.7 - Eliminate redundant reservation graph projection.** AddressedFinancialRoot shares exact native scalar/map operand helper for before-ACK reservations and actual graph advance. Temporary ProjectedGraph materialization per issued reservation 1→0; exact typed NULL/uncaptured distinction, expected scalar/raw formula, immutable issued seal/predecessor, actual confirmed graph native before/after, full prepared writer and receipt/inverse checks retained. No SQL change, no ms claim attributable solely to this removal. Actual routed same-root absent doc38 90/90 qty/sale/plan, one FIFO per tab, 6/6 own Undo/Redo exact including unchanged other 29, zero XE loss. Enter max44.9/35.2/17.0, next p95 61.2/49.8/52.2 and max94.1/59.3/63.8, strict max50 FAIL. No false acceptance.

<a id="s01-accept-a1611"></a>

- [ ] **A1611 - 01.3/01.6/09.7.4 - Real held cross-tab absent forward bench.** doc37 exact same native current parent and warm cost source, actual source price A while row held and plan B in Materials before ACK; same FIFO 2/2, exact own native/receipt/group/tile and both Undo/Redo, no procurement generated, zero XE loss; switch→editor 223.5ms strict FAIL. Summary A before ACK exact and target active; B editor refusal means one known confirmed receipt only, not a pass. Exact actual `CaptureCrossSummaryHeader` refuses group >256 (doc37 system616 roots, doc38 system280); existing safe full fallback paints A but B cannot use bounded witness. Next shared `SummaryKpGroupProjection`/removable accumulator must retain exact price-frequency/missing/flag counts with owner, membership and native deltas so warm B group amount and uniformity before ACK need no whole-group UI scan; don't drop cap. Cost-origin reverse cannot use KP-only lease; exact persistent source visit and one shared parent projection plan pending. Test flags include source price/qty and target Materials/Summary; no fake activation.

<a id="s01-accept-a1612"></a>

- [ ] **A1612 - 01.7 - Large linked scroll diagnosis and optional cache A/B harness.** Verified 49e749c native linked KP13 (2698 positions, row_weight2855) 4/4 addressed price, own receipt/native/header and Undo/Redo exact; separate native scroll phases: ScrollIntoView call45.25–62.30ms, explicit UpdateLayout 0ms, locate 0–1.30ms, app handlers ≤0.10ms, recycled containers 11–18, two layout notifications. Scroll-target next p95/max138ms, Enter max43.7; not initially visible. No production config/timing change. Optional `GMC_LINKED_PRICE_CACHE_TEST=1` reuses existing cache option 1 page vs 4 items, measures prefetch separately, preserves anchor/owner/selection. Controlled A/B acceptance not yet run. No arbitrary delay or duplicate viewport pass.

<a id="s01-accept-a1613"></a>

- [ ] **A1613 - 07.4 - Complete eligible bound editor safe native route - CODE DONE, live SQL acceptance separately.** Existing ordinary body/header with preserved nonedited raw values plus date/number/auto and company picker (A1596/A1599/A1606); safely reopen editor's serialized rich body via exact namespace and typed allowlisted WPF primitives/blocks/inlines, bounded XML, no unrestricted loader, URI/object/resource/binding/DTD. Native no-op keeps exact immutable original body, admitted formatting-only save and inverse retain exact JSON, malformed/unknown unsafe remains read-only. Actual WPF own serialization→reopen, formatting-only second own receipt/inverse and rejection of dangerous markup passed. Existing 07.3/5/6 new/unbound draft/history, attachments, sending separate.


<a id="s01-accept-a1615"></a>

- [ ] **A1615 - 11.3.3/11.3.4 - Actual Materials invoice fact write to warm Summary ACK.** Existing native Material field receipt, same forwarded accepted Summary display, exact bounded row fact/current supplier source/ID and owner/current checkpoint, shared delta/aggregate and own inverse; retained fact presence reuses roles, NULL↔fact uses shared creation role rebuild. Existing Summary editor does not own fact mutation; not enabled. Cold/complex component/linked/mixed cases remain.

Проверки A1610-A1615: combined Release 0 errors after test-only variable collision correction (350 warnings incremental, initial 524). Addressed Core 312/323; 11 old source assertions previously reproduced exact baseline, all new runtime-unit tests passed. WPF grid/letter/summary 3/3. Actual same-root numeric 90/90 and 6/6 history; strict timing FAIL. Actual cross Materials 2/2, Summary B refused as above (one A confirmed, no unknown replay). 44→43 / 13 parents. Working DB untouched; no version/release.

<a id="s01-accept-a1616"></a>

- [ ] **A1616 - 01.3/01.6/09.7.4/11.3.4 - Shared warm Summary exact group delta (ordinary company no procurement).** Exact source group member arrays, published amounts/checkpoint and membership bound to current projection options; same common accumulator during existing traversal, removable price frequencies (NULL distinct from zero), missing/flag counters, money sums; B updates only its native suffix after A and publishes both headers/tiles with independent same-owner membership. No repeated successful full group fold; unproved scopes retain 256 cap/fallback. Actual initial incorrect trimmed-baseline identity rejected B before BEGIN; fixed exact published owner, no bound increase. Restored copy docs37/38 (616/280 roots): real price/qty A -> normal Summary B before held SQL ACK, 2/2 own receipts, one FIFO, exact group/tiles/native and both Undo/Redo, no procurement generated, next159.0/148.7ms strict50 FAIL. No reverse activation.

<a id="s01-accept-a1617"></a>

- [ ] **A1617 - 01.3/11.3.1/11.3.2 - Shared Materials incremental exact aggregate suffix.** Existing canonical MaterialsProjection.PreviewRows used with exact projected data and group counts from A; B uses its distinct native row/system only and retains unaffected existing headers. Repeat A/full aggregate removed, no new SQL and no writer gate change. 2501 positions local WPF exact same/different system and stale witness refusal. Actual doc38 qty -> Materials before ACK 2/2 receipts, own Undo/Redo, group/tiles exact, next208.1ms strict FAIL.

<a id="s01-accept-a1618"></a>

- [ ] **A1618 - 07.3 - Existing eligible bound draft History button.** Reuse bound safe letter editor for read-only native history. Current exact retained metadata list and latest payload require zero SQL; older item one exact history PK + current root in one snapshot (2 resultsets), same safe decoder/current owner, exact GUID/rev/digest/time, stale choice cancels. Unknown remains reconcile-only. Add new GUID draft/create/own initial inverse/tombstone still blocked, so 07.3 stays open.


<a id="s01-accept-a1620"></a>

- [ ] **A1620 - 01.6/09.7.4 - Reverse cost-origin proof diagnostic only.** Native unit exact cost-origin versus parent graph two reservations, independent raw/source identity, own FIFO/inverse, stale/foreign/reordered/unknown refusals. Actual Materials A held, warm KP switch refused (one exact known committed A, exact own inverse restored A/B and unchanged procurement), B unmutated; feature_pass=false, no guard relaxation. Keep actual reverse open. Linked viewport cache A/B test no stable gain: 1 page next169 vs 4 items161.2, both functional4/4; prior default Item1 138-149, production unchanged.

<a id="s01-accept-a1621"></a>

- [ ] **A1621 - 09.7.1/01.7 - Real ordinary pos-mode warm purchase/work pair attempt.** Separate seeded disposable doc30072, first Materials purchase 3->7, editor33.2ms Enter108.4ms, held native A, KP switch19.7ms, warm KP PreviewPurchaseText missing before ACK; B never triggered. After release exactly one known A receipt via existing logical-key writer formula_purchase_price NULL unchanged, native other six operands unchanged, no replay. Next diagnose ShareCostPriceWithEstimate exact pending-token/source owner; reverse not tested, whole 09.7.1 open.

Combined Release 0 errors/524 warnings; corrected exact-owner build 0 errors/511 warnings. Core 360/371 (all 11 exact baseline source assertions verified at 73baeb2); WPF addressed 4/4 (letter, grid, Summary exchange, Materials suffix). Broad UiResponse old unknown-COMMIT assertion initially failed, corrected exact retained raw token test; broad suite not claimed passing. Production +597/-127, tests +903/-44; 43->43 open / 13 parents, no whole transfer. Actual isolated SQL functional forward 3/3 (2 receipts + 4 own history each), strict50 not met; reverse refusal and pos pair not feature passes. No working DB/version/release.

<a id="s01-accept-a1622"></a>

- [ ] **A1622 - 01.7 - Common native typed editor focus without redundant dispatcher retry.** One exact per-grid/row/column/editor owned gesture defers existing guarded Loaded callback only during native BeginEdit. Successful focused first-character insertion suppresses it; lost/disabled/different/failed editor retains safe original fallback, non-typing/double-click unchanged. Actual doc37 native same flags/30 each Estimate, Materials, Summary: 90/90 actual native typed edit/receipt/money/one FIFO, queued90->0, deferred/suppressed90, no lost first key. Response p95 52.2/42.9/40.4; next p95 65.1/50.3/59.2 max114.6/65.4/67.7; Enter max53.4/33.6/28.7 ms, strict50 FAIL. No SQL change, zero XE loss. WPF delayed exact fallback test passed.


<a id="s01-accept-a1624"></a>

- [ ] **A1624 - 07.5 - Existing bound GUID attachment metadata buttons.** Rename/Include/Up/Down use current bound draft receipt, immutable GUID/letter parent, raw title, included and adjacent exact position changes; one addressed UPDATE1 or atomic CASE UPDATE2 rows, not delete/reinsert. Padded untouched title no operation. Shared native root/history/own inverse, unknown refuses new file intent; no archive/file IO; Add/Open still hidden. Synthetic exact new separate GUID runtime V2 fixture (three metadata rows and root/history); actual native reader/card/executor/journal/ReadConfirmed changed each of rename/toggle/down/up then own Undo/Redo/restore: 16/16 exact operations, original raw and metadata restored, history17. Offline WPF buttons/proposal/no-op pass; live modal/button acceptance separate. No whole 07.5 transfer.

<a id="s01-accept-a1625"></a>

- [ ] **A1625 - 04.5.2 - Reviewed explicit child subset with independent quantity only.** Retains true workbook-mapped source ordinals and separately exact omitted native child ID/witness (no fake Excel ordinal), complete parent/system/child raw native digest before/after DML and own inverse/late readback. Parent 2 direct children, one explicitly reviewed match, omitted native manual/formula/note unchanged; only independent leaf qty changes. Reject peer raw/formula/provenance/membership changes or unproved child; existing two family reads include omitted child, no additional SQL. Linked/procurement/deeper remain.


<a id="s01-accept-a1627"></a>

- [ ] **A1627 - 13.4.4.2/09.7.1/01.6 - Leaf stage exact ACK and real warm pos pair diagnostic.** Valid ordinary nonfixed leaf inherited stage, existing exact full writer+own journal allows current terminal same complete terms and one selected native position instead of all positions; independent fresh sidecar/rights/terms, exact inverse retained, 18 addressed unit scenarios. Actual stage40/parent13 both disposable copies rejected before edit: five orphan stage_src (17338/17339/17430/17461/17470) reference absent source positions; no other valid candidate, no guard repair/DML, clean fixture next. Actual new pos pair seed verified A visible Materials, same KP/material native quantity/sale/plan/current owner/floor, warm share refused `UnsignedMaterialOwner`: ordinary logical-key purchase_price intentionally permits signed standalone plan and lacks locked=false; existing real component-only firstPlanOrigin protects intent before admission. Exact own A receipt/inverse restored; B unmutated; feature_pass=false. Next exact unsigned warm ordinary origin candidate must reuse ProtectMaterialPlanOrigin before fingerprint, never weaken share guard or change signed standalone.

Combined Release initial test syntax failed (one cascading error); corrected 0 errors/355 warnings; test-only seed correction 0 errors/17 warnings. Core 380/391 (same 11 exact old baseline source failures); WPF addressed4/4. Actual 90/90 routed input and 90->0 redundant callbacks, strict50 remains FAIL; new actual held Summary 2/2 exact receipts/history, 185.8ms; GUID native16/16, stage native owner rejected before edit, pos diagnostic exact known A+inverse. Zero XE loss on WPF/SQL runs. Production +669/-132, tests +1119/-15; 43->43 open / 13 parents, no whole transfer. No working DB/version/release.

<a id="s01-accept-a1628"></a>

- [ ] **A1628 - 01.7 - True enabled-edge cross-tab diagnostic, no readiness polling.** Actual same warm owner and held native source A, panel cover removed, exactly one enabled edge, one posted Input B after exact owner checks; keep original selection request to focused first-symbol-ready budget. Summary doc37 616 roots: actual cover90.86ms, source preparation seen72.28, ready->Input33.53 (Render19.32), next150.5, first symbol18.64; Materials doc38 280 roots cover111.00, source prep96.21, ready->Input68.06 (Render30.28), next213.8, first symbol25.00. Both 2/2 own receipts, one FIFO, preACK exact row/group/tile and own Undo/Redo, no procurement; no scroll distance, strict50 FAIL, zero XE loss. Clean post5 doc37 no native diagnostics 90/90, next p95 53.5/51.7/53.7 max79.2/53.5/64.3, Enter max55.1/32.3/24.4. Do not equate render/scheduler observation with SQL or claim speed pass.

<a id="s01-accept-a1629"></a>

- [ ] **A1629 - 09.7.1/01.3/01.6 - Ordinary warm plan A preadmission reuses existing unsigned intent.** Actual unsigned exact current mounted KP/Materials root, native plan/qty/sale/owner/checkpoint, no children/fact/links, earlier raw matcher shared overload and existing ProtectMaterialPlanOrigin->WithUnsignedComponentPlan before fingerprint. Standalone signed/cold remains old writer; no share guard weakening. Fresh PosPairC real held Materials plan A->KP work B, both warm views exact before ACK, 8 exact own forward/Undo/Redo/restored receipts. Reverse work A accepted and Materials switch3.5ms, B first key refused: noncompany form empty no tag yields RoundRows=false, `AcceptedMoney.RootSources` requires true even independent work/plan, prefix not installed; also async prefix waits worker. Reverse own known receipt changes only work_price71124 2->4, formula NULL, B untouched; no replay. Next exact work/plan admission proof preserving canonical rounding, no global cap/guard change. Whole09.7.1 open.

<a id="s01-accept-a1630"></a>

- [ ] **A1630 - 07.5 - Existing metadata buttons - actual routed WPF acceptance.** Exact isolated GUID V2 letter previously revision/history17 restored, now real Rename modal, Include, Down/Up, every own Undo/Redo/restore; 16/16 exact GUID/history/native journal receipts, one/two addressed native file rows, history33, original raw and file IDs restored. Padded unchanged rename and close zero write. No file path IO, physical OS clicks not claimed. Existing metadata button scenario verified, Add/Open protected separately: same pinned archive root/held handle with actual hash, historical byte retention and durable publication/unknown ledger/typed absence/inverse needed before enabling. Whole07.5 stays open.

<a id="s01-accept-a1631"></a>

- [ ] **A1631 - 04.5.2 - Explicit reviewed parent with zero Excel components and independent qty only.** Actual existing mapping dialog requires explicit matched parent choice and confirms 0 Excel/N existing native children retained; only already exact imported ordinary root with native child count, no auto unmatched/rename/duplicate/append. One real source parent ordinal, all omitted native children exact protected via same complete p.*/s.* digest and own native receipt/Undo, peer drift/refusal. No additional SQL or synthetic source ordinals. Unit/source test scenario exact, linked/protected/deeper still open.


<a id="s01-accept-a1633"></a>

- [ ] **A1633 - 13.4.4.2 - Existing valid direct leaf stage exact retained graph - live acceptance.** Old stage40 five orphan refs remains refused/untouched. New isolated stage fixture via actual typed StageCreation and 2-root StageAllocation, generated own receipt, allocation own inverse/redo verified; no direct DML/fake IDs. Two prior synthetic copies had diagnostic-only test oracle refusal (explicit validated schema32, then ASCII vs actual U+2014 zero price), confirmed writes known, no replay. Last independent exact LeafStageC stage40075 source16483/16484, actual WPF two serial held SQL price0->1.25, pending row/footer exact before ACK, 2 forward +4 own Undo/Redo/restore, 6/6 exact actual native journal and `estimate_scoped_full_linked_leaf_stage_graph_retained` markers. Full parent/source/native stage baseline restored; optimized terminal nonposition terms + selected row, existing rights/link/signature/act guard intact. No cross-FIFO claim, larger linked/stage/KS shapes remain. No whole13.4.4.2 transfer.

Combined Release first missing namespace then corrected 0 errors/163 warnings, final test-only oracle builds 0 errors/17 warnings. Core437/447: 8 exact prior baseline source failures plus 2 additional old source assertions in expanded filter independently verified at 5d0da7c; 3 strengthened prior tests now pass. WPF addressed4/4; live actual GUID metadata16/16, warm ordinary forward8/8 (reverse B refused, known A), leaf stage6/6 and exact allocation inverse, cross enabled-edge both functional2/2, strict50 FAIL. Zero lost XE in all five final WPF/SQL runs. Production +131/-28, tests +1060/-67; 43->43 open /13, no whole transfer. No working DB/version/release.


<a id="s01-accept-a1635"></a>

- [ ] **A1635 - 01.3/01.6/01.7 - Ordinary Summary SMR work_cost/work_sell live burst.** WorkSummaryC fresh isolated SQL, 7 distinct rows in one FIFO while first SQL held. Immediate raw row amounts, exact group/total/all six tiles before ACK, combined render8.7ms; next max7.7ms, first Enter123.1ms, hot7-13.4ms; strict50 FAIL first Enter. Actual exact 28 own forward/Undo/Redo/restoration receipts, all47 rows restored. Earlier oracle default missing unit was U+2014, not blank; known commits only, no unknown replay. Company/no procurement 616 roots still separate heavy route; next P0 common FinancialRootSeries typed one-cell work input with same shared delta, separate transfer/link/signature/receipt protections.

<a id="s01-accept-a1637"></a>

- [ ] **A1637 - Combined verification.** Build0 errors/532 warnings; final test-only correction 0 errors/355 warnings. Core375/389, 14 exact old baseline source assertions; WPF addressed5/5 (letter editor, shared grid, Summary exchange, Materials suffix, raw native). Broad Materials scoped Enter old note tab-switch failure independently reproduced in detached c642 baseline; not claimed passing. Prod +783/-175, tests +1350/-21, no whole parent transfer, 43 open/13. No production data, version or release.

<a id="s01-accept-a1641"></a>

- [ ] **A1641 - 01.3/01.7 - Shared indexed amount frame and selected planning ACK.** Exact same-opening-snapshot row index retains DTOs and authoritative amount fold; no second amount fold. Common group/missing/total delta advances only changed native rows, separate work-only parent keeps exact document/identity/client sums without extra sparse client row SQL, one selected Summary packet and separate work_sell transfer SHA once per series; ordinary plural receipt readback same mapper, other guards/fallback unchanged. Actual A1638/A1639 functional and warm50 PASS. Trace selected terminal activation/SQL counts separately (clean normal run without trace); cold first Enter >50 and further linked/supplier/other modes remain. No whole transfer. 07.5 Open protected archive read-only path diagnosed but not activated, no partial code.

<a id="s01-accept-a1642"></a>

- [ ] **A1642 - Combined verification.** First build one exact scoped-cell identity epoch accessor error; corrected shared Release 0 errors/171 warnings; final test-only source fixture correction 0 errors/355 warnings. Core269/287 (18 exact old base source assertions, including 4 FinancialRootFifoAdmissionTests verified at 1c3cd6510; one stale cross assertion strengthened to require real note-only/full receipt continuation). WPF4/4, actual both30/30 and native two-client PASS, zero lost XE in both WPF/SQL runs. Prod +572/-168, tests +535/-51, 43 open/13. No work DB/version/release.


<a id="s01-accept-a1646"></a>

- [ ] **A1646 - 09.7.1 - Reverse warm pos work A -> Materials plan B remains blocked.** Fresh isolated PosPairD actual forward8/8 exact before ACK with own history/restore; reverse A work Enter14.3ms and switch3.7ms, first B declined before opening editor. Exact trace A Enter 13:50:19.304, B key 19.337, no canonical preview publication or new prefix marker between. Existing CellMoneyPreview asynchronous canonical image and WarmInputPrefix.InitialImage dependency precedes native sibling admission. Known journal9 all confirmed, A71124 work_price4 after baseline2, B plan3 unchanged; no unknown replay. Experimental reverse production +87/-2 and temporary D flag removed before commit (not activated). Next narrow separate native input admission vs existing canonical worker image, no old fake image/sync full computation or broad rounding gate. 09.7.1 remains open.

<a id="s01-accept-a1647"></a>

- [ ] **A1647 - Combined verification.** Initial combined Release0 errors/538 warnings; one stale detached group callback source assertion strengthened (all owner/ref/cache guards retained). Final combined after unaccepted reverse removal0 errors/524 warnings. Core369/387, same 18 exact old source failures; WPF5/5 (letter draft/attachment seam, shared grid, Summary exchange, Materials suffix, native raw). True cold both30/120, company traced30/120 and absent tagged3/3 actual passed, second independent reverse experiment refused as recorded, five runs zero XE loss. Production+391/-81 tests+277/-29; open43->42/13, 13.1.5.1 transferred. No working DB/version/release.


<a id="s01-accept-a1652"></a>

- [ ] **A1652 - 07.5/07.6 - Existing protected GUID Open real read-only and History-only capability.** Fresh exact gen2 synthetic owner/doc4 rev1, valid actual native card and selected A verified same exact path+SHA held readonly and re-read card/native binding up to existing shell (no external viewer launched). Actual stale-owner routed click refused, changed digest actual exact styled warning, missing C disabled, redirected root refused, all exact native history/files unchanged and zero journal. Prior test harness expected native MessageBox, stopped only exact isolated test process; verified unchanged DB, corrected test to owned styled dialog only and reran read-only (no write/replay). Writer-kind-disabled exact authenticated unsigned bound draft History-only capability uses existing native card/read version, does not expose DraftBasis/writer, all writes hidden/disabled and exact native witness/offline WPF proof; no actual installed adapter toggle or live disabled-writer claim. Add/other history/rights remain, no whole transfer.

<a id="s01-accept-a1653"></a>

- [ ] **A1653 - Combined verification.** Shared initial Release0 errors/538 warnings; corrected combined0 errors/524 warnings. Core546/565 (19 exact old baseline: 14 prior plus 5 old expanded source assertions independently verified at 66f42f47e; four earlier FIFO old source failures strengthened and pass). WPF6/6 including actual differential60, letter native offline, Summary exchange, Materials suffix/native raw, grid. Actual protected GUID read-only live pass, actual history120, F both16 exact, E refusal known only, zero lost XE in history/E/F. Production+482/-76 tests+598/-37, open42->41/13. No work DB/version/release.


<a id="s01-accept-a1658"></a>

- [ ] **A1658 - 09.7.4 - Identity unit A -> Materials qty B still blocked.** Fresh PosPairG actual unit A71128 accepted Enter78.2ms, switch18.9ms, first visible mirror not proved before ACK, B never attempted. Exact native journal1 positive known A unit компл/catalog65281, B71130 qty2/unitшт/catalog45179 unchanged. No mirror marker and no precise guard proof; conditional money invalidation is not deterministic. Unaccepted experimental identity hunks and G harness removed, previous A1648 and stage prewarm caller preserved. No replay. Next exact read-only phase/owner/mirror diagnosis and fresh fixture only.

<a id="s01-accept-a1659"></a>

- [ ] **A1659 - Combined verification.** Initial one missing namespace corrected, shared Release0 errors/173 warnings; final after removing unaccepted identity and test caption correction0 errors/171 warnings. Core609/617 (8 exact old baseline, 11 previous stale source tests strengthened and passed). WPF6/6. Actual prewarm/ordinary-history/letter20 receipts passed; G refusal known, zero XE in H/F/G. Production+347/-41 tests+809/-55, 41 open/13 (no whole parent transfer; exact narrow acceptance). No working DB/version/release.

<a id="s01-accept-a1663"></a>

- [ ] **A1663 - Remaining focused boundaries.** Company and ordinary pair actual immediate and native receipts passed; strict50 clean-cold not claimed. Pending large exact native prewarm adopted (no blocked UI/no duplicate SQL); first screen phase timing under diagnostics still separate. New letter creation, mixed file/number/date/body history and attachment creation/sending need actual complete typed receipt/inverse proof; no partial commands enabled. Other linked/staged/KS and peer/unknown branches retain existing full authoritative fallback.

<a id="s01-accept-a1664"></a>

- [ ] **A1664 - Combined verification.** Shared initial Release0 errors/538 warnings; final test-only stale mode visibility assertion strengthened (assignment before exact visibility mapping), shared build0 errors/355 warnings. Addressed Core626/626, WPF6/6. All eight earlier exact baseline source assertions and one newly included old prewarm literal strengthened without skipping actual invariants. Live company pair24, ordinary pair24, pending large prewarm and exact compact GUID history16 passed. Three WPF/SQL traces zero XE loss. Production+258/-127 tests+425/-93, 41 open/13 (no whole parent transfer, narrow acceptance done). No working DB/version/release.

<a id="s01-accept-a1668"></a>

- [ ] **A1668 - Identity cross-tab blocker and own undo diagnostic.** I selected A unit change confirmed one exact receipt, B never written; test tried own inverse on Materials and protected identity owner refused, no replay. Fresh J actual A accepted/navigable under held writer, all source/identity/floor references current; CanProject false, offer/image/lease absent, mirror false, B first key refused. Return actual original Estimate then exact own inverse native restore, journal2, B unchanged, feature_pass=False; no production guard changes. Keep cross-tab scenario open.

<a id="s01-accept-a1669"></a>

- [ ] **A1669 - New KP actual route boundary.** Exact isolated KpEmptyCreate has installed ready folder index, enabled typed kind, unchanged three members. Actual primary button -> owned SectionPickerDialog -> exact parent selected -> warning finish current edit and reconciliation before creation. Exact native journal0/new KP0/audit0 both runs; no form or DML. Current guard CanLeaveScopedEstimate becomes false, passive hidden prewarm is candidate not measured cause. Next exact state trace and retire only owned hidden read if proven; no permission weakening. Rollback-only LocalDB missing FORCESEEK index8622 then scoped repair passed; actual DEMO not identified/modified.

<a id="s01-accept-a1670"></a>

- [ ] **A1670 - Combined verification.** Shared initial Release0 errors/538 warnings; final Release0 errors/369 warnings. Core709/711, 0 skipped incl rollback-only LocalDB index repair. Two existing EmptyKpTrashAcceptance MoveRefusesUnseenOrUnreviewedNativeCascadeInBothProofs(false,true) fail in base32bc: 826fc49cd removed complete metadata predicate; deliberately preserved tests pending common optional trash-specific visibility proof. Registration exact MAX alias and Materials line-ending stale source tests strengthened, pass. WPF6/6. Actual work, letter and J diagnostic complete, New KP refused before native writes. Prod+102/-1 tests+715/-18, 41 open/13 parent queue unchanged. No version/release/work DB.

<a id="s01-accept-a1672"></a>

- [ ] **A1672 - Measured remaining native SQL bottleneck.** Compile-only captured query, exact DB/GUID and representative same local parameters, no actual query or DDL in plan comparison: estimate cost16.1577 repeated clustered child scan alias ch ~23479 rows/read ×153.898 rewinds. Split exact NOT EXISTS(parent_id=p.id OR stage_src=p.id) into two separate negatives, existing ix_positions_parent_id and ix_positions_stage_src seeks each estimated 1 row; estimate cost1.93785; split contracts stage/base too1.9373 using existing IX_s1_subject_stage/base. No schema/index change. Next shared exact eligibility predicate and actual raw comparison/large opening, keep separate protected guards. Estimated plan is not measured latency.

<a id="s01-accept-a1676"></a>

- [ ] **A1676 - Combined verification and rejected experiments.** Actual WorkSummarySlot 30 preACK inputs 120 native receipts/restored, insertion reuse91, area-slot0 because fixture32_area_by_system optional adapter missing. No duplicate probe in active runtime; experiment removed. Actual K exact native A and own original KP Undo restored, B never written; offer/mirror/first key false, journal2, production and variant removed; possible pre-binding gate not live-proven. Final shared Release0 errors354 warnings after test-only raw quoted formula expectation fix, addressed Core748/748 (0 skip), WPF6/6. Native metadata rollback and index8622 LocalDB pass. Prod+294/-80 tests+449/-4; 41 open/13 parent queue unchanged. No version/release/work DB.

<a id="s01-accept-a1682"></a>

- [ ] **A1682 - Rejected identity bridge and cold optional third-tab blocker.** Actual L fixed prebinding phase accepted immutable native pair (`warm_identity_unit_arm_prebind` and `arm_native_pair`), no lease/mirror/B editor. A exact native and own original KP Undo restored, journal2, B never written, no replay. Source common ArmCrossTabNotes unconditionally reads SummaryGrid.ItemsSource before optional third-tab eligibility; actual L never opened lazy Summary (no estimate_lazy_summary marker), generic catch can swallow null dereference. Later exception not directly logged; fix/test independent existing note route next, not another speculative identity activation. Experimental three files removed exactly.

<a id="s01-accept-a1683"></a>

- [ ] **A1683 - Combined verification.** Initial shared Release0/539, after L experiment removed0/170, final test-only build0/354. Addressed Core857/857 0 skipped incl real rollback-only LocalDB folder/index and exact hidden FK visibility; two synthetic private constructor calls now explicit null Snapshot proof after added optional parameter, 50 test reflection assertion failures resolved, no weakened test. WPF6/6 after final production. Actual P0 raw/WPF, company creation, deferred search, SMR owner pass, Excel preview3 pure pass. Prod+156/-37 tests+354/-40, 41 open/13 parent queue unchanged. No version/release/work DB.

<a id="s01-accept-a1684"></a>

- [ ] **A1684 - Actual clean large ordinary KP input under held native writer.** Exact fresh isolated 2547-root ordinary KP, actual routed WPF direct selection/typing+Enter (not OS physical input), app diagnostic trace off. 30 distinct literal qty/price all accepted before first SQL ACK, exact native typed same FIFO, row displayed amount immediate30, group total immediate0/before next29, final group/header preACK true, local money final after timed series22ms. 30 confirmed actual native receipts, all30 own Undo and exact original native restore, journal60. First Enter78.6ms/max78.6/p95 27.7, next max132.6/p95 57.7 (28 visible, one scroll), strict≤50 false; test exits1 for strict budget, not native failure. No SQL wait for independent next input. Next repeated full accepted fold and all19 groups/header publish; use existing exact incremental RootSaleProjection with actual typed PreparedNumber, not reparsed input, one background frozen same-owner base, separate guards retained.

<a id="s01-accept-a1689"></a>

- [ ] **A1689 - Unsupported ORDINARY same-target repeat remains explicit.** Two pure existing queue tests: held first work_cost/work_sell native NULL→27, independent distinct root accepted, repeated exact own positive A 27→31 via existing estimate-number successor refused before dispatch, no replay/unsent Undo. Original own inverse still exact. Separate shape does not authorize unsafe same-target predecessor; no production change.

<a id="s01-accept-a1690"></a>

- [ ] **A1690 - Combined verification.** Initial common Release four test-local shadowing errors, corrected shared Release0 errors/16 warnings, final test-only diagnostic rebuild0 errors/16 warnings. Addressed Core938/938 incl legacy rollback-only index and metadata proofs 0 skipped, WPF6/6. Actual large30 strict latency not met but exact held/native restore; actual both large tabs, cold Summary note pair, letter mixed manual histories pass. Prod+88/-35 tests+922/-16, 41 open/13 parent queue unchanged. No version/release/work DB.

<a id="s01-accept-a1694"></a>

- [ ] **A1694 - Reverse cold Summary note-to-KP native proof, pending Materials return.** Fresh N actual existing Materials cost_note A held→KP B independent qty: offer/switch/next editor/pair held true, cold Summary remains unmounted, KP sums exact preACK. Materials return conjunction false (individual row/tiles/hint not separately logged). Both exact native receipts and own inverse fully restore journal4, no unknown/replay. Existing own nonfinancial note token retained Count1 blocks existing warm Materials branch Count0/numeric reverse/discount alternatives; exact note token must remain and only exact distinct B canonical image authorized, no general count bypass. Contract hint additionally source-proven absent in existing branch; measure independent components next. Test-only reverse mode, no production activation.

<a id="s01-accept-a1697"></a>

- [ ] **A1697 - Combined verification.** Shared Release0 errors539 warnings, Core971/971 zero skip incl rollback-only SQL tests, WPF6/6. Actual large immediate sums and native restore, large Summary, sum mode, Body and Excel UI passes; reverse Materials visual mismatch open. User strict50 not met. Prod+179/-37 tests+602/-69, 41 open/13 parent queue unchanged. No version/release/work DB.

<a id="s01-accept-a1699"></a>

- [ ] **A1699 - Concrete next ordinary WPF phase evidence.** Buffered actual first Enter85.57ms, app cell commit69.29, submit64.98; nested formula3.34/admission0.60, queue reserve2.96, accepted capture4.48, sparse append3.37, section paint2.28, final header labels0.36, footer0.56, row overlay0.99ms on first. Residual submit work unclassified; do not infer CPU/JIT cause without additional exact stages. Preserve current exact formatter and owner proof; diagnostic instrumentation does not change order/priority. Strict physical user timing separate.

<a id="s01-accept-a1702"></a>

- [ ] **A1702 - Actual large Summary buffered diagnostic.** Fresh 2547-root ordinary source, 30 independent work rates accepted before ACK exact row/group/six tiles,120 native receipts/own restore. Enter p95/max38.3/101.1ms, warm p95/max34.4/38.3, next p95/max38.6/106.5, buffered diagnostic not clean. First Enter101.1 includes app CellEditEnding82.39ms; warm app p95 2.78/max6.70. Largest next row71138 nonrealized after 2500-row section jump: ScrollIntoView99.51ms of106.5, not SQL or proven aggregation. Next p95 target71152 scroll33.08ms. No production virtualization change or artificial warm, no causal claim about duplicate aggregate labels.

<a id="s01-accept-a1704"></a>

- [ ] **A1704 - Combined checks and deferred actual Excel Apply.** Fresh isolated PosPairExcel official installed, exact synthetic one root71136 source_row3/provenance qty1 etc pre-runtime seeded only, no other native changes, journal0; actual existing qty-only Apply and own inverse planned next, no claim of actual UI write in this pass. Shared final test-only build Release0 errors16 warnings after corrected pure test initializer and diagnostic Prepare buffer (first held read rollback/journal0, exact retry safe). Core976/976 0 skipped, WPF6/6 plus pure formatter24 frames. Live diagnostic/clean ordinary, reverse cold pair, percent, large Summary, three-step letter all as above. Prod+139/-55 tests+337/-85, 41 open/13 parent queue unchanged. No version/release/work DB.

<a id="s01-accept-a1710"></a>

- [ ] **A1710 - 04.5.2 actual Excel Apply blocked; combined checks.** Exact isolated PosPairExcel baseline pre-runtime synthetic source row3/root71136 qty1; actual menu entry test timed out stage0 before file selection, no proven Compare or Apply. Post read exact GUID journal0 qty1 source_row3. No DML, no replay, no production change; picker harness saved outside staged sources and removed from final commit. Next actual owned chooser recognition or existing dialog file seam + fresh exact test, not a bypass of protected writer. Combined Release0 errors/540 warnings, final incremental0/16, Core977/977 and WPF6/6 plus pure final labels24. Prod+271/-52 tests+805/-131. 41 open steps/13 parents unchanged; narrow scenarios above Code Done/verified; no version, release or working DB.

<a id="s01-accept-a1723"></a>

- [ ] **A1723 - 04.5.2 mixed qty+append actual Compare safe refusal.** Actual owned file picker selected exact synthetic mixed workbook; existing SelectNewSections(includeQuantity:true) -> ScopedExcelQuantityBatchEvidence -> SqlExcelAppendCommand.SpecificationPreview atomic qty/append route refuses before DML because SqlKpCopyUndoSql.IsSystemSchemaEligible / SchemaSql(systemOnly:true) complete source/own inverse proof fails. Exact installed schema read-only: 11 tables outside KnownTables gmc_letter_files/history/releases/sending/letters and gmc_metal_lots/materials/movements/opening/register/register_history; additionally no exact leading bigint seek index for systems.parent_id and systems.stage_sys_src. No unknown incoming FK or enabled security policies in exact fixture, selected system42952 native parent/stage_sys_src NULL. Exact post GUID journal0, qty1/root71136 source_row3. No loose allowlist/DDL or legacy fallback, no production change, prior quantity-only proven test retained in main; full mixed WIP privately saved. Next exact schema dependency/role review and official installer preflight indexes, not remove tables or drop guards.

<a id="s01-accept-a1729"></a>

- [ ] **A1729 - 04.5.2 exact mixed Excel Apply still safely blocked.** Independent exact auxiliary system-only metadata review/proof (all11 true full-contract false and actual column/type/FK/check/unknown table/RLS/hidden grant-deny/computed mutation refusal, rollback verified exact empty DB) plus verified index installer allowed actual mixed standard menu/file/Compare whole row3 existing qty+row4 append using catalog1 and real default-No confirmation approved in new MixedB. Post handoff Apply did not produce durable receipt; exact journal0 qty1/source_row3 after timeout and test close prompt unsaved/unconfirmed input; only exact synthetic PID stopped. No replay. Exact metadata proof/test and mixed harness WIP privately saved; removed metadata eligibility activation from final main so nonworking mixed command stays guarded, index installer independently shipped. Next fresh exact fixture instrument actual common SubmitScopedEstimateAsync/readback/owner recovery and known failure text/receipt, reapply exact system-only proof only when complete native operation works, no legacy fallback/guard weakening.

<a id="s01-accept-a1730"></a>

- [ ] **A1730 - 06.5 actual initial stage delete, Forget UI not yet accepted.** Exact isolated synthetic family parent40075, removed40076, retained40077. Real existing typed StageDelete Capture/Create/ExecutePrepared native API (test setup not routed UI) applied operation ef166013-b4b1-48cd-ad1c-9cf6d0110365 session9bc2063f-b48d-45df-aa44-a9f5de3f0553 receipt_version1 trash54, retained_exact true. Second lease same process static launch guard refused; separate exact known receipt continuation process verified durable original native source and membership witness, no replay, then actual shell modal watchdog before any verified Forget. Exact post native journal1, parent/keep remain, removed absent, trash54 present. No second DML or irreversible action. Test WIP retained privately and removed from staged files; next actual shell menu/load/candidate/prompt diagnostics and exact known source continuation only, no source deletion replay.

<a id="s01-accept-a1736"></a>

- [ ] **A1736 - 04.5.2 exact mixed Excel native collation rejection.** Actual new exact MixedC/D/E installed after validated auxiliary proof+index, actual menu/file/whole packet rows3 qty native71136 and 4 append existing catalog1/default-No actual approval, actual common writer pending1 then known server conflict/recovery field excel_spec_section with no durable own receipt, exact native baseline and journal0 all. No unknown replay. Persistent database-GUID/DB-ID filtered XE only MixedE actual SQL error468 severity16: Cyrillic_General_CI_AS versus Latin1_General_100_BIN2 equality. Exact SQL VerifyNewOrdinaryRoots EXISTS #excel_new n JOIN dbo.positions p name=n.name unit=n.unit, staging InsertAdditionStagingSql key/name/unit inherit tempdb; DB default and native positions.name/unit/num/basis/extra_json/catalog_items.key/name/unit all Latin1_General_100_BIN2 while tempdb Cyrillic_General_CI_AS. Next native-semantic explicit staging COLLATE DATABASE_DEFAULT (check all corresponding staging comparisons and exact metadata), no DB collation change/forced case-insensitive/legacy fallback. Exact validated system-only auxiliary gate and mixed harness WIP privately saved; revert activation in main until full actual native receipt/Undo/Redo/restore passes.

<a id="s01-accept-a1737"></a>

- [ ] **A1737 - 06.5 actual Forget cancel/accept, native SQL refuses.** Known exact synthetic source original StageDelete ef166013-b4b1-48cd-ad1c-9cf6d0110365 applied and trash54 retained, no initial deletion repeat. Actual new continuation exact durable membership preflight, actual shell menu TrashWindow owner exact loaded grid40 complete cursor, selected exact id54 parent40075 rows1 enabled. Actual exact owned themed full warning text and No default; actual No cancel no change, actual Yes accept closes proper modal, shell pending then settled SQL Server refused operation. No Forget receipt, exact post native journal1, trash54 remains; no unknown retry. Test harness exact prompt and diagnostics saved privately. Next exact persistent database-filtered error_reported for one new known definite rejected target attempt or fresh fixture, never replay initial receipt or unknown COMMIT. No production writer expansion.

<a id="s01-accept-a1743"></a>

- [ ] **A1743 - 06.5 exact Forget SQL8622 prerequisites.** Actual previous typed StageDelete retained exact journal1/trash54; accepted owned Yes produced known error8622. Protected ShapeSql(forWrite:true,present:false) requires four missing leading contract_id seek ranges: smr_costs, attachments, spec_revisions, price_history. Four independent read-only NOT EXISTS HOLDLOCK,FORCESEEK individually reproduce 8622, no DML or weakening. Next shared installer guarantee + explicit old pinned idle backup/fingerprint repair, fresh exact Forget proof. No source deletion replay or UI DDL.

<a id="s01-accept-a1744"></a>

- [ ] **A1744 - 11.5.2 percent header pending passive Summary before ACK.** Actual isolated UI profile fixes hidden footer test oracle. Real percent A Enter31.48 then tab0.26, 3004.91 no pending HeaderPreview/accepted scope (accepted0), footer and passive Summary not exact before ACK. Later exact A/B after ACK and two own inverses succeeded; four applied same-session receipts, all native restored incl percent7.5/work_sell312312/work_cost321/qty8.6/stored SMR138.2. Specific EnqueuePercentHeader readiness predicate not logged; diagnose existing Header.cs enqueue vs scoped article fallback and exact passive header preview first. Effective RoundRows=false independently excludes current MixedFooterRead true/complete Totals gate; no mixed relaxation. Test WIP saved privately, not staged.

<a id="s01-accept-a1749"></a>

- [ ] **A1749 - 01.6 company same-target definite stale refusal and peer restore read barrier.** Actual two WPF company same raw work_cost15866 original NULL A→7 and B stale→8, both local preACK. First fresh fixture B confirmed no native overwrite but exact conflict receipt oracle too strict; A only applied journal1 remains7, no replay. Corrected fresh B actual definite Rejected/SqlWriteDependencyException/null Conflict/no SQL error/unknown false and exact actual native expected NULL/desired8, journal B absent, A sole winner7, no fake three-way receipt. B real authoritative7 restored, exact ledger text/APIs and actual Later, foreign Undo disabled; A same-session actual own inverse7→NULL confirmed journal2, all control fields restored. B did not display peer inverse before timeout; source exact CanPollScopedSummary unconditionally uses CanTransferDocument (excludes HasCellRecovery), existing settled ordinary KP postponed-ledger read-only exception not used. Next common exact read-only poll eligibility bound to presented ledger and active editor/modal/owner guards, no navigation/write/unknown/history relaxation. WIP test only kept privately. A ready36.7/Enter66.4, B35.8/65.4.

<a id="s01-accept-a1765"></a>

- [ ] **A1765 - 01.3/01.7 actual large linked held admission diagnosis.** Opt-in diagnostic flag GMC_INPUT_LINKED_HELD_INPUT_ONLY, not a user UI command/default test. Fresh actual company linked doc13 row weight2855/5962 native positions, candidate A4718/system604 active mutable copy16880 stage40 (series false), B6919/system737 copy17469 series false, C6361/system699 fixed-only series true. A actual first key33.4 located54.2 visible false Enter24.6 immediate row, actual enter→queue390.7ms while preparing true and then pending1. Independently selected copied B/C while A held actual key2.4/2.9 but editor false, A_enter_to_key441.5/505.5 (includes queue observation, native scroll locate48.2/61.1). Tab requested1.2ms not visible. Before ACK row yes, group/footer false; A only accepted1, actual terminal published, own inverse exactly2 native journal/full graph restore. Diagnostic_ok=true feature_pass=false exit1 intentional strict feature barrier, no simulated writes/replay. Existing copied root full-single graph path not independent series; control ready but global current preparation blocks. Next precise common addressed copied-root admission, exact scope/receipt/aggregate preserving linked copy/parent guards; no blanket grant or artificial wait.

<a id="s01-accept-a1767"></a>

## A1767 · R38 · №03 и 03.7 · CODE READY — ожидает приёмки

- [ ] **№03.** Подключить смену поставщика, создание закупки, формулу и закупочную цену с проверкой результата записи и собственной отменой. [R38](S1_REMAINING_STEPS_20261214.md#s01-queue-r38)
- [ ] 03.7 Обработать смену поставщика и нестандартные закупки с фактом, счётом или движениями без потери связанных данных.

Реализация [d0753de00](https://github.com/xBonkx/CsharpGMC/commit/d0753de00cbf653ae87188487ec26c987ae8cd04) на main 9a9348bdc. Предыдущие проверки [03.6](#s01-accept-a1448) и [03.7](#s01-accept-a1575).

- В «Скопировать расценки» прежний ApplyTransferWithReceipt сопоставлен с PreparePurchaseRates и ApplyAndRecord. Для существующей закупки предварительный просмотр, транзакция, контроль после журнала и повторное чтение сверяют исходный факт, реквизиты, движения и выдачи. Назначение поставщика использует ту же квитанцию и обратную операцию. Создание новой закупки по-прежнему требует отсутствия движений и выдач.
- В Материалах прежняя пакетная смена поставщика использует AssignOwnedMaterialSupplier, ReassignByName и AssignSummaryMixed. Проверить выбор из справочника, новое имя, очистку, группу с NULL и нулём, исходный ID и факт, договор и ДС, КП с организацией, связанные этапы и отказ при чужой связи. Проверить неизменность цены по счёту, документов, движений, формул и посторонних полей. Изменение цены по счёту не получает дополнительных разрешений.
- Release приложения собран, 0 ошибок. Профильные тесты 111/111. В расширенной выборке 494/504, на базе 486/496. Совпадают все десять падений. Восемь вариантов T-SQL разобраны ScriptDom без исполнения.
- [Приёмка 301–305](S1_CHECKS.md) требует отдельной изолированной базы. Проверить WPF и SQL на 2500+ позициях, два клиента, конфликт после предпросмотра, неизвестный результат записи, повторное открытие, свою отмену и повтор, запрет чужой отмены. Выполнить фактическую проверку сохранности истории после SQL-триггеров. Полный прогон и выпуск не выполнялись.

<a id="s01-accept-a1768"></a>

## A1768 · R36 · прежний №02, 02.1 · CODE DONE — приёмка отдельно

- [ ] Разворот старых и чужих групп м²: после перезапуска и в другом сеансе восстановить исходные строки, порядок и буквальный extra_json из подтверждённого V2-снимка; удалить только точный созданный свёрткой служебный раздел. Одноимённый существующий или чужой раздел, изменённый документ, неподтверждённый снимок — отказ без записи с причинами. Чужой Ctrl+Z недоступен.
- Переиспользованы `ScopedArea` / `ResolveCommittedArea` / `ReadReopenedSource`, текущий owner/cursor и собственная квитанция. Адресные `ScopedNewWholeAreaSectionTests`, `ScopedAreaWpfRoutingTests` — PASS в общей Windows сборке. Живая двухклиентская проверка на изолированной БД с перезапуском и физическим ID — отдельно; [R36](S1_REMAINING_STEPS_20261214.md#s01-queue-r36).

<a id="s01-accept-a1769"></a>

## A1769 · R45 · прежний №03, 03.1–03.2 · CODE DONE — приёмка отдельно

- [ ] Повторный импорт спецификации с новой номенклатурой, разделами и комплектующими, явным сопоставлением, ручным вводом, формулами, связями закупок/этапов/групп м². Старые или пустые результаты XLS и формулы с ошибкой/циклом проверять; корректный XLS/XLSX сохраняет штатный маршрут, XLSX допускает ручную проверку. Отказ любой части не должен оставить частичный quantity-only импорт. Сохранить исходные ручные цены, примечания, поставщиков и своё Undo.
- Переиспользованы `SqlServerExcelExistingUpdate` / `SqlEstimateIdentityCommand`, текущие native guards и scoped journal; проверки `ScopedExcelReplaceTests`, `SqlExcelNewSectionTests`, `SpecificationUpdateEntrySourceTests`, `ExcelLargeImportTerminalSourceTests` — PASS. Реальный XLSX 238 строк/39 систем, WPF preview, предупреждения расчёта/кэша, default No, подтверждение и отмена — PASS (`--excel-schedule-parity-check`). Два клиента и полный импорт на большой изолированной БД — отдельно; [R45](S1_REMAINING_STEPS_20261214.md#s01-queue-r45).

<a id="s01-accept-a1770"></a>

## A1770 · R27 · прежний №04, 04.1–04.2 · CODE DONE — приёмка отдельно

- [ ] Расчётная Сводная с обратной загрузкой Excel: смешанные реквизиты/номенклатура, количество, цены, СМР, поставщики и транспорт в одном подтверждённом действии. Разрешённые независимые строки обычного КП, КП с организацией, MAIN/ДС, поддержанные связные цены и план, родительские доли транспорта до первого утверждённого этапа. Уже существующая плановая закупка сохраняет физический ID, нативные 12 полей и точный touch; несколько строк с одним новым поставщиком используют один справочник и отдельные закупки. В явных числовых полях использовать сохранённый корректный числовой результат формулы Excel, не вычислять её в момент записи.
- Один прежний `SqlWriteExecutor` / общий scoped checkpoint и все нативные preimages до DML; переиспользованы identity/catalog replacement, supplier create/reassign/clear, финансовый граф, native transport `ProjectParentShare` и адресные writer scopes. Точная generated-envelope квитанция из журнала, типизированное восстановление неизвестного COMMIT без повтора DML; own Undo/Redo. SQL owner rowversion использует общую каноническую 8-byte→16-hex проекцию, без ослабления guard. Защищённые покупки, факты, счета, выдача, подписанные акты, непроверенные исходящие связи/унаследованная копия и конфликтующие сроки/владельцы сохраняют штатные блокировки. Комбинации, ранее не разрешённые для физического выбранного этапа (распределённая группа), не разблокируются; самостоятельный защищённый транспорт этапа остаётся штатным.
- Реальные изолированные SQL: обычная многочастная книга, same-root first/retained supplier в том числе clear, два корня/один поставщик/одна квитанция, late failure rollback, native typed recovery, stale peer и own Undo/Redo — все 17 сценариев PASS (baseline-15bbd5adfd9c). Прямой MAIN и компания: по 3 native PASS (baseline-6f9348e02fb4 и baseline-ea4a8f227a8b), сохранены защищённый внешний MAIN и акт. Связанные MAIN/ДС/этапы, компоненты, подписанные/черновые акты, пропорции и защита проверены `SummaryLinkedMixedPriceExchangeTests`, `SummaryLegalTransportWorkbookLinkTests`, `SummaryAgreementRowVersionTests`. WPF Excel/суммы/preview — PASS. Широкая живая приёмка на большом КП и двумя клиентами отдельно; [R27](S1_REMAINING_STEPS_20261214.md#s01-queue-r27).
<a id="s01-accept-a1771"></a>

## A1771 · R41/R42 · прежний №05, 05.1–05.3 · CODE DONE — приёмка отдельно

- [ ] Связанные КП/парные ДС/особые приложения: архивирование и восстановление внутри объекта с законными родительскими связями, подписями, КС-3 и сохранностью чужих/подписанных данных. Подтверждённые группы этапов из корзины восстанавливаются с точным отображением старых/новых ID и Rest; окончательное удаление старых обычных снимков и непрерывной цепочки независимо удалённых этапов не меняет живые данные. Защищённые, неподтверждённые, разорванные или чужие цепочки — отказ без записи.
- Переиспользованы `SqlKpArchiveCommand` / `SqlObjectArchiveCommand`, `SqlServerTrashRestore` / `InsertRemappedSnapshot`, `SqlStageRestoreCommand` / `SqlTrashForgetCommand`: общие native receipts, родительские scopes, исходные immutable delete journal/audit и точная проверка отсутствия старых ID, один атомарный переход без повторного COMMIT. Изолированные SQL PASS: signed main/act/attachment/KS3/парные ДС и соседняя папка (baseline-43966566b721); историческая связь КП, отказ устаревшего родителя, архив/restore всей группы, locked remainder и rollback (baseline-5ae0fc6139f0); два порядка group restore, signed ledger refusal, второй INSERT rollback, batch Forget/непрерывная цепочка с gap/stale refusal и rollback второго DELETE (baseline-07fc6a7af66f). Отдельно живая приёмка в интерфейсе двумя клиентами; [R41](S1_REMAINING_STEPS_20261214.md#s01-queue-r41), [R42](S1_REMAINING_STEPS_20261214.md#s01-queue-r42).

<a id="s01-accept-a1772"></a>

## A1772 · прежний №05, 05.1–05.3 · Договорные суммы · CODE DONE

- [ ] Неполная группа Материалов/Сводной: количество→цена и цена→количество от подтверждённого полного договора, включая невидимые строки; этап, поздний checkpoint и подписанные части. Сохранить скидки, СМР, НДС, Undo и отсутствие чужой отмены. Готовый `PreviewMaterialsContract`/`PreviewContract`, `SqlLinkedFinancialGraph.ClientMoney` и нативный `StageSystemMoneyPolicy` переиспользованы без новой логики. `PartialGroupContractMoneyTests`,`LinkedStageClientMoneyTests` 23/23, расширенная общая выборка PASS; WPF публикация суммы и отказ старого владельца PASS. Живая двухклиентская проверка обоих порядков, позднего ответа и подписанного этапа отдельно.


<a id="s01-accept-a1774"></a>

## A1774 · прежний 06.1 · round_rows · CODE DONE

- [ ] Общая `Totals.PositionContribution`/ClientBasis не смешивает предметные правила актов и КП. Шесть состояний false/absence/NULL/malformed/wrong type/duplicate × четыре режима СМР; цена→количество→обратные шаги дают точные итог и неизменённого соседа; неизвестное raw правило не присваивает доказательство explicit:false и сохраняет historic Effective. `MixedRowRoundingEvidencePreservesContractAndInverse` и related tests PASS. Живой SQL Undo/переход трёх представлений отдельно.

<a id="s01-accept-a1775"></a>

## A1775 · прежний 06.4.2 · системный КП · CODE DONE

- [ ] Независимый собственный root в КП организации с СМР `systems` после цены/количества/обычного примечания не требует повторного полного финансового графа, когда `LiteralSystemTermsCurrent` в том же Snapshot доказывает состав и фактические суммы систем. Собственная FIFO и sparse decoder остаются прежними. Один пакет условий и один root (0 при отказе); точное изменение соседнего поля даже на 1 ULP вызывает fallback; собственный inverse. `SqlFinancialRootSeriesTests.SystemSmrRootReadsOneTermsPacketAndOnlyItsOwnRoot` и родственные тесты PASS. Связанные закупки, структурные операции и полный денежный агрегат отдельно; живой WPF/SQL отдельно.






<a id="s01-accept-a1781"></a>

## A1781 · 02.5 · Сводная ↔ Итоги · CODE DONE

- [ ] Возврат в исходную и соседнюю вкладку во время подтверждения правки Сводной/Итогов в обоих направлениях: exact owner и принятая видимая сумма, обязательная сверка при своей квитанции, доверенное состояние при отказе/unknown; не передавать reader lease чужой вкладке и не повторять DML. `SetPendingFigures`/`SetPendingDisplay` меняют прежний token точно, WPF уведомляет только фактически изменённые показатели. Шесть реальных WPF held-writer сценариев success/reject/unknown в обоих направлениях PASS; лишних уведомлений 0, точные суммы/receipt/history. `--summary-totals-return-check`. Живой SQL и темп отдельно.

<a id="s01-accept-a1782"></a>

## A1782 · 04.5 · Несколько статей СМР и холодный снимок · CODE DONE

- [ ] После последовательности независимых статей в четырёх режимах СМР без заранее готового RetainedHeader используют прежний единый terminal header и собственные ordered receipts; при отсутствии достаточной ClientBasis — штатная полная сверка. Новый cold `SqlFinancialArticleSnapshot.FromOpening` не повторяет N lookup достаточно доказанного точного набора immutable roots: `MatchesDisplayed` проверяет count/ID/native operands, независимо retained View требует своё соответствие. `CompanyTotalsClientReadbackTests.RepeatedAndMixedDirectArticlesUseOneTerminalHeaderAndOrderedReceipts` (7 операций и Undo), новый `ColdArticleOpeningProvesFreshRootSetAndNativeOperandsTogether` в 4 режимах включая duplicate/missing/foreign/raw drift PASS. Native SQL/WPF на большой БД отдельно.



<a id="s01-accept-a1785"></a>

## A1785 · 05.1 · Пары СМР поставщиков в Сводной · CODE READY

- [ ] После подтверждённого NULL↔факт или появления/удаления закупки вне неизменной supplier work cohort переиспользовать прежний `CanRetainSummarySupplierWorkPairs` только при полных совпадающих ordered IDs/fact suffix/native work_cost/work_sell/witness refs/owner и отсутствии пересечения с новой plain map. Повторный `ReadSummarySupplierWorkOpening→ReadCore` 1→0 SELECT; иначе прежний SQL. `ConfirmedSummaryRetainedFactTests`/`CostSummaryCommandScopeSourceTests` PASS. Native live measurement и иные повторные чтения 05.1 отдельно.

<a id="s01-accept-a1786"></a>

## A1786 · 04.2 · Групповая сверка Материалов · CODE READY

- [ ] Два roots при смене поставщика: существующий ById после подтверждённого состава и exact receipt переиспользован для rebind native ordinary-sale facts; повторного обхода старых 2501 позиций нет (0 посещений дополнительно вместо 2501); карты неизменных фактов/наценок без копии. Проверки before/after membership, stale native peer procurement ID, own receipt и построение публикации сохранены. `MaterialSupplierTransitionAddressedAckTests` и остальные профильные проверки PASS. SQL и broader group/реальная приёмка отдельно.





<a id="s01-accept-a1792"></a>

## A1792 — 05.1 — отсутствие связей в полном native снимке — CODE READY

- [ ] При полном авторитетном native snapshot с отрицательным `HasLinkedWarmTerms` прежние два обхода graph.Cells заменены адресной native проверкой архива. Повторно используются доказательство декодера и точные owner/checkpoint; для projected/linked/shared-read/ручного снимка полностью сохранён прежний обход и отдельные native роли/terms/procurement. Адресные unit-теории PASS; положительный provider-тест на закреплённой тестовой WorkCompanyPeer SKIP: база отсутствует, TLS проверен. Не считать живой SQL-проверкой; закреплённый сценарий остаётся в приёмке, общий 05.1 открыт.






<a id="s01-accept-a1800"></a>

## A1800 — 04.1 — существующий поставщик одиночного независимого company корня — CODE READY

- [ ] Защищённые `AssignOwnedMaterialSupplier`, `ReadOwnedMaterialReceiptValues`, `ConfirmProcurementReadback` и прежний `RequireIndependentCompanyRow(...,retainedRootPlan:точный ID)` в том же Snapshot. Один существующий адресный SELECT вместо полной загрузки Материалов, отказ при изменении роли/owner/факте/выдаче/движении/связях. `CompanyMaterialsSupplierAckTests` PASS; native SQL этой ветви отдельно.

<a id="s01-accept-a1801"></a>

## A1801 — 04.3 — одна work_cost/work_sell без закупки и потомков — CODE READY

- [ ] Тот же selected root mapper, canonical postimage и own receipt/Undo. Два SQL result sets→1 в том же round trip, точный NOT EXISTS любой физической дочерней строки в Snapshot, native qty/price/procurement/другие поля сохраняются. `SingleSummaryWorkLeafAckTests` и `OrdinarySummaryWorkFifoDeltaTests` PASS, trace `summary_single_work_leaf_readback`; native live отдельно.



<a id="s01-accept-a1804"></a>

## A1804 — 05.2 / 05.2.1 — перенос СМР systems→systems вне обычной очереди — CODE READY

- [ ] Полная карта всех native систем, включая неизменённые суммы; общий AcceptedMoneyImage/существующий typed writer. Реальная кнопка и подтверждение, held FIFO, 70 нетронутых + 12 цели, Summary→Итоги→КП→Summary, восстановление при отказе. Изолированный `--summary-system-transfer-held-check` PASS; прежний `--summary-price-exchange-check` PASS. Нет квадратичной перепроверки заметок. Остальные режимы, linked/signed/company неполная карта остаются fallback; отдельная native SQL fixture не запускалась.



<a id="s01-accept-a1808"></a>

## A1808 — 05.1 / 02.3 — native identity из того же открытия родительского КП — CODE READY

- [ ] При полном несourced parent с фиксированным этапом и exact native SQL owner/conn/tx/cursor/metadata/секции/полная позиционная карта порядок+ID и значения читаются прежним DisplayRead: повторный SELECT TOP native identity позиций 1→0. Shared MatchesDisplayOwner для sparse/historical не расширен; любое несовпадение/locked/stage/rest/неполные → прежний fallback. Адресные SqlEstimateIdentityTests PASS; marker estimate_fixed_parent_identity_shared. Не объявлять снижение 24.07s до реального замера.


<a id="s01-accept-a1810"></a>

## A1810 - 01.5 - Один физический связанный qty с точной атрибуцией - CODE READY

- [ ] Новый явный opt-in режим запускает ровно один свежий физический ввод на закреплённой изолированной тестовой БД, сверяет точный owner, deployment/epoch, root/copy и исходные значения, фиксирует checkpoint перед жестом, связывает prepare/dispatch/worker/receipt/readback. Старые неизвестные намерения 4485/4486 не повторяются; попытка с прежним ID отказана до соединения. Реальный свежий жест и причина прежнего timeout ещё не доказаны.

<a id="s01-accept-a1811"></a>

## A1811 - 05.3 / 01.2 - Обычный корень без area parent - CODE READY

- [ ] SaveCellCore использует parent_id уже удерживаемой точной строки на scoped root qty/name/unit; гарантированно пустой дополнительный SELECT RefreshAreaParent исключён, дочерний и legacy маршруты сохранены. Адресные тесты SqlRestStageSinglePrice / AreaComponentOwner PASS; native SQL сравнение отдельно.

<a id="s01-accept-a1812"></a>

## A1812 - 05.1 / 02.3 - Отрицательное native company evidence - CODE READY

- [ ] На том же Snapshot owner/cursor компания исключает ordinary plain-root review (его существующий SQL требует company_id IS NULL). До 11 пустых root-review чанков для 2698 кандидатов заменяются отрицательным witness без выдачи новых прав; note/color/basis/cost/area и PrepareReviewTargets сохранены. CompanyPlainRootNegative и остальные адресные проверки PASS. Живой повторный замер после изменения отдельно.




<a id="s01-accept-a1816"></a>

## A1816 · 03.1 · Общий предварительный кадр смешанной закупки — CODE READY (узкий набор)

- [ ] Existing `AssignSummaryMixed` + `SelectSummaryPreviewRows` / `DeferredSummaryText`: known exact supplier, все selected existing procurement ID + отсутствующие строки, исходный native fact NULL/0/точное FLOAT и owner/каталог проверены, новое procurement ID не выдумывается; суммы/количество/цены остаются прежними. Несовпадающий снимок или неизвестное каноническое имя не создаёт кадр. SQL writer/receipt/Undo unchanged.
- [ ] 03.2: opt-in real WPF/SQL `GMC_INPUT_SUMMARY_GROUP_SAVE=1` in existing runtime-input runner (explicit disposable GUID/deployment/epoch), complete ordinary mixed group fixture required; real name edit, generated catalog receipt, native readback, own Undo and competing peer raw-draft/receipt test. Скомпилирован, не выполнен на Windows/SQL. 03.1 active grouped editor handoff и 03.2 actual positive/peer native run остаются открыты — не ослаблять проверку.
- App.Checks cross-target Release 0 ошибок; Core.Tests 214/216 (2 прежних assertions на неизменённом `SqlPlainPositionRead.SummaryRootProofSql`, ожидают объединённое OR-условие); новые synthetic mixed cases 2/2. Рабочая БД не открывалась.


<a id="s01-accept-a1817"></a>

## A1817 — 04.2 — Сверка групп существующих прямых поставщиков — CODE READY (узкий набор)

- [ ] До 2500 точных company root/procurement пар, пакеты ≤128 в одном Snapshot с единым projection budget. Дубли, пропуски, чужой владелец, дети и посторонние правки не публикуются. Штатный MaterialSupplierTransition и квитанция сохранены; live группа и конкуренция отдельно.


<a id="s01-accept-a1819"></a>

## A1819 — 05.3.1 — Адресный выбор из готового снимка КП — CODE READY (узкий набор)

- [ ] Смешанные число + название/единица и число + примечание извлекают operands по ID собственных квитанций, без трёх повторных обходов всего словаря. Проверки owner, состав, количество, native values и missing ID сохранены; исходное чтение и SQL-подтверждение диапазонов остаются.

<a id="s01-accept-a1820"></a>

## A1820 — Дополнительно — Экспорт КП — CODE READY

- [ ] В штатном S‑01 экспорт Excel/PDF получает точную шапку последним result set уже существующего EstimateReader batch, одно SQL-обращение меньше. Legacy вариант, финансовые расчёты, договор/подписи, курсор и post-render freshness guard неизменны. Проверить выходной файл и повторную сверку в native Windows.

<a id="s01-accept-a1821"></a>

## A1821 — 02.5 — Следующий ввод примечания КП и переключение вкладок — CODE READY (узкий набор)

- [ ] Cross-tab note проверяет фактический объект по порядковому индексу с прежним fallback при нестандартном порядке; общий сброс активного редактора переиспользует mounted WPF-контейнер и проверяет его после callback, не трогает отправленный FIFO. Физические переходы и независимый ввод на двух клиентах отдельно.

- Release product cross-target build: 0 ошибок; тесты не запускались по поручению владельца.


<a id="s01-accept-a1822"></a>

## A1822 — 02.4/01.1 — Сводная: ввод СМР — CODE READY (узкий набор)

- [ ] Enter/обычная СМР и точная розница используют существующий индекс того же снимка, монтирование строки — точный слот с прежним fallback, групповой допуск — точный порядок ID без повторной сортировки/склейки. FIFO, SQL, конфликт/Undo и signed guard сохранены. Windows на изолированной копии: обе колонки СМР внизу 2500+ строк, отдельно Enter→ячейка/сумма, следующий редактор p95≤50 мс, шапка системы и ACK; переключение вкладки до ACK.



<a id="s01-accept-a1824"></a>

## A1824 — 05.3.2 — Связанный фиксированный КП: пакет окончательной сверки цены — CODE READY (узкий набор)

- [ ] ConfirmFixedSeries объединяет два ExecuteReader на том же conn/tx в один SQL-пакет, отдельный ReadEstimateCellIdentity, обе owner-проверки, stage/tag/входящие строки/дети, условия no procurement/act/shipment/movement, exact receipt и fallback сохранены. SELECT и число строк не меняются. Проверить фиксированные/закрытые копии, серия цены, Ctrl+Z/Y, конкурентная смена состава/цены и число round trips. Долевой расчёт и реальная закупка отдельно.


<a id="s01-accept-a1825"></a>

## A1825 — 04.6 — Родительский порядок из той же транзакции — CODE READY (узкий набор)

- [ ] Полный EstimateReader.ReadSqlDocumentAsync с native orders для того же tx/owner/object/company предоставляет точные физические root coordinates. LinkedStageClientMoney не читает их второй раз; дети, VAT/скидки, all-owner ID set/receipt и fallback сохранены. Sparse/неподтверждённый состав использует прежний reader. Проверить четыре режимa СМР, повторные правки и Undo/итоги.

<a id="s01-accept-a1826"></a>

## A1826 — 05.1 — Поставщики: общий манифест и допуск — CODE READY (узкий набор)

- [ ] Смешанная/групповая команда Сводной и постраничный выбор поставщика проверяют manifest + обязательный adapter в существующем CaptureSchema32ReadCursor одним SELECT вместо двух. Отбор строк/факта/справочника и полнота курсора неизменны. Проверить число SQL, смену поколения/отключённый адаптер (отказ). Остальные чтения графа отдельно.


<a id="s01-accept-a1827"></a>

## A1827 — 02.5 — Независимый cost_note после unit — CODE READY (узкий набор)

- [ ] КП unit строки A → Материалы cost_note другой строки B до SQL-ACK. Общий UnitMaterialTarget для редактора/отправки требует штатный note и собственный native original, разные корни, тот же документ/снимок, зеркальную единицу и независимость фактических областей. Отказ/unknown/Undo сохранены. Windows: два ввода, смена вкладки до ACK, peer/own Undo.

<a id="s01-accept-a1828"></a>

## A1828 — 02.3 — Первый кадр Материалов после расширения окна — CODE READY (узкий набор)

- [ ] Если viewport увеличился после prewarm, уже готовый валидный префикс привязывается без await полной проекции (полная готова — прежний fast path), остальное прежней порционной публикацией. Повторный измерительный обход не нужен при неизменном viewport. Live/source/filter/document/editor guard и rollback прежние. Проверить холодное открытие, resize между prewarm и кликом, точность состава и первого экрана.


<a id="s01-accept-a1829"></a>

## A1829 — 02.4 — Групповая СМР и наценка Сводной — CODE READY (узкий набор)

- [ ] Существующий worker подготовки один раз вычисляет точные group changes, зависимые суммы и процент наценки; UI после фактического принятия FIFO показывает готовый результат до SQL, без первого синхронного сложения/повторной проверки полного набора полей. Смешанные ставки оставляют процент пустым, фильтр пропусков и unverifiable member set fail closed, прежний editor owner, receipt/rollback/unknown guard. Windows: grouped SMR cost/sale, скидка, сортировка/фильтр, следующий редактор и ACK отдельно.

<a id="s01-accept-a1830"></a>

## A1830 — 06.2 — Сохранение режима объекта при восстановлении из корзины — CODE READY (часть)

- [ ] Новый dump отличает отсутствие ключа, SQL NULL, пустую и точную строку gmc_empty_object_mode; restore на generated ID только при свободном новом ключе и точной сверке после квитанции/ревизии, при unknown COMMIT — проверка итогового нового ключа без replay. Старые payload без поля остаются без домысла. На изолированной БД проверить пустую КП/Договоры, папку с КП, коллизию нового ID, legacy snapshot и peer. Forward scoped folder-delete всё ещё отсутствует, кнопка не включена. Строгий режим сейчас отвергает INSERT dbo.meta VALUES как unbounded-meta-access независимо от конкретного non-rev ключа; аналогичная форма уже была в mode/archive. Нативная приёмка требует точного допуска безопасной фиксированной формы, без ослабления общего strict guard; при отказе транзакция не должна фиксироваться.


<a id="s01-accept-a1831"></a>

## A1831 — 04.5 — Две ставки СМР одной строки Сводной — CODE READY (узкий набор)

- [ ] Обычный КП без организации, work_cost/work_sell одной физической позиции в обоих порядках: оба native receipts раздельно, терминальный граф через общий exact ProjectCells/IsExactCellChanges, single-work-leaf SQL возвращает один result set вместо двух. Отсутствие закупки/детей, округление, transfer и own Undo сохранены; live серия/отмена отдельно.

<a id="s01-accept-a1832"></a>

## A1832 — 02.2 — Повторная статья в очереди Итогов — CODE READY (узкий набор)

- [ ] Обычный КП без организации, открытые Итоги: ПНР → транспорт → ПНР до ACK, последний точный FIFO кадр с native Expected повторного ввода, только последняя статья пересчитывается общим алгоритмом. НДС/итог/маржа, отдельный mixed-KP root overlay, отзыв точного прогноза при отказе/unknown; допуски/SQL/Undo прежние. Проверить также изменение соседней статьи и возврат UI к достоверному значению.


<a id="s01-accept-a1833"></a>

## A1833 — 04.1 — Адресный факт Материалов — CODE READY (узкий набор)

- [ ] Обычная строка без детей с существующей закупкой: native FactCost декодируется как факт, Supplier-флаг только для Supplier. Opening и direct до/после используют единую маску факта (подпись, company/legal, ребёнок, движение/акт, owner); CAS, receipt, Undo и fallback прежние, дополнительного SQL нет. Native проверка сохранения/отмены и запрещённых форм отдельно.

<a id="s01-accept-a1834"></a>

## A1834 — 02.3/04.6 — Холодный leaf этап: native terms — CODE READY (узкий набор)

- [ ] Обычный неподписанный этап без тёплого родителя: тот же живой Snapshot полного EstimateReader и canonical leaf graph, exact owner/stage_of/полный набор физических ID: НДС, скидка и p.[order] из готового чтения, 1→0 sidecar SQL. Тёплый родитель первый, sparse/projected receipt/другой владелец, signed/rest остаются прежними. Windows: холодный leaf с VAT/скидкой/null-order в четырёх режимах, копейки и marker estimate_scoped_leaf_stage_native_terms_reused; иной tx/состав → fallback.


<a id="s01-accept-a1835"></a>

## A1835 — 05.2.1 — «Суммой»→«По системам» перед ACK — CODE READY (узкий набор)

- [ ] Обычный КП и полный exact transfer по всем native ID систем, source/nonce/session/epoch проверены, фиксированная сумма сверена с native header. Сводная/тёплые Итоги показывают только подготовленные значения после FIFO до SQL; refusal возвращает те же прежние значения, неполная карта не заимствует preview. Fixed-редактор не получает новый original; receipt/Undo/SQL прежние. Windows: исходные 100, разделы 30+12 → 42 до ACK, отказ→100; исключённая система не публикуется.

<a id="s01-accept-a1836"></a>

## A1836 — 04.1 — Один native postimage факта и поставщика — CODE READY (узкий набор)

- [ ] Для одиночного обычного корня existing procurement один SELECT post-COMMIT читает FactCost и Supplier/source/name вместе; exact receipt своего поля и соседний native original обязательны, NULL/0 и разные supplier ID при одинаковом имени различимы. Расхождение → полная сверка без повтора DML; свой Undo тот же inverse/receipt/reader. После plan ACK ConfirmSaleReadback пока не удерживает NativeCostValues, план→факт/поставщик может уйти в полное чтение. Native live серия и проверка peer/Undo отдельно.


<a id="s01-accept-a1837"></a>

## A1837 — 04.1 — Точное продолжение Материалов после плановой цены — CODE READY (узкий набор)

- [ ] Обычная одиночная физическая строка existing procurement: после plan-ACK сохраняются прежние native Fact/Supplier, Plan обновляется из exact terminal receipt, сверенной с графом. Проверки old bits, qty/price, native owner/row/procurement, NULL vs 0 и unknown supplier остаются. Следующий fact/supplier и собственный Undo; при несовпадении полный защищённый readback, без replay. Windows/SQL Pilot и наличие реального сокращения полного чтения проверить отдельно.


<a id="s01-accept-a1838"></a>

## A1838 — 04.3 — Сверка СМР Сводной с существующей закупкой — CODE READY (узкий набор)

- [ ] Подтверждённый work-ACK/собственная отмена для точных ordinary existing procurement leaves: общий FinancialPositionsSelectSql/MapSummaryPosition сохраняет exact qty/price/work/fact, supplier и NULL; все positive procurement ID, no children проверяются в том же Snapshot. Один result set вместо двух, появление ребёнка/смена ID или duplicated row → отказ от точечного readback, mixed/absent procurement не расширены. Живая SQL/Windows приёмка отдельно.


<a id="s01-accept-a1839"></a>

## A1839 — 06.3 — Del/ПКМ одной независимой позиции — CODE READY (узкий набор)

- [ ] Обычный КП без stage/legal/base и подписи; точный выбранный физический root без детей и входящих связей, максимум одна собственная native закупка, без движений/выдачи/актов. Общий checked cascade и native Resize под scoped receipt; ID удалённой позиции закреплён в payload live/absent + digest, не generated substitute. Собственные Undo/Redo восстанавливают исходный ID, все native nullable данные, закупку и порядок; изменение соседнего порядка/ссылок отклоняется. Проверить strict guard, terminal receipt/readback, unknown COMMIT без replay, два клиента и отказ, UI Del/ПКМ/Undo/Redo на изолированной копии. Пакеты и связанные группы не включены.

<a id="s01-accept-a1840"></a>

## A1840 — 02.4 — Групповая СМР Сводной: один обход проекции — CODE READY (узкий набор)

- [ ] После принятия группового ввода RefreshSummaryMoneyDrafts получает затронутые подписи уже из BuildSummaryProjection; второй полный обход отформатированных позиций удалён. Проверить системы/поставщика/объединённые и свёрнутые группы, ИТОГО, фильтр, активный редактор и rollback; визуальные сроки отдельно.


<a id="s01-accept-a1841"></a>

## A1841 — 02.3/04.6 — Первое открытие Материалов без повторного ordinary-sale header — CODE READY (узкий набор)

- [ ] Обычный КП и точный полный native граф того же owner/nonce, retained checkpoint, epoch и adapter set: pos/percent/systems используют существующий CanOmitOrdinarySaleOpening как Сводная/Итоги, один packed SELECT/result set отсутствует, общий сетевой пакет остаётся. sum, linked/stage/other owner, forced refresh/diagnostic/supplier retry сохраняют прежний запрос. Живой marker materials_ordinary_sale_opening_known_non_sum_skipped, сверка суммы и открытия на Windows/SQL отдельно.

<a id="s01-accept-a1842"></a>

## A1842 — 06.3 — Пакет независимых корней одного раздела — CODE READY (узкий набор)

- [ ] Несмежные физические root одного ordinary section/owner, без детей, m², входящих ссылок, актов/этапов/движений; максимум одна native закупка на root. Exact вектор ID/порядок, preimage, общая транзакция/receipt и own Undo/Redo; восстанавливаются прежние ID/закупка/nullable значения/order. Native proc trigger допускается лишь при exact GuardDdl и manifest, чужой trigger/FK/занятый PK блокируют. Смена выделения до admission отменяет команду. Проверить strict SQL guard, несмежный пакет, чужое изменение порядка и неизвестный COMMIT; межраздельное и связанное не включены.


<a id="s01-accept-a1843"></a>

## A1843 — 06.3 — Удаление независимых корней нескольких разделов — CODE READY (узкий набор)

- [ ] Выделенные independent native roots одного ordinary КП из разных разделов, один confirm/FIFO/transaction и точный historical ID→section в receipt, общий порядок/guard/own Undo/Redo. Не выбранные разделы не перенумеровываются, отказ при изменении выбранной структуры/связи/receipt или stale selection. Windows/изолированный SQL: разные разделы, несмежные строки, собственная отмена/повтор, конкурентная правка. m²/семейства/связанные сценарии не включены.


<a id="s01-accept-a1844"></a>

## A1844 — 02.5 — Смена существующего поставщика Сводная→Материалы — CODE READY (узкий набор)

- [ ] Одиночный A→B существующей закупки обычного КП, inline и меню Сводной без фильтра, тёплые Материалы того же owner/checkpoint. Exact native witness plus accepted FIFO completion; один display-only PreviewRows источник и индекс для нового supplier/name, поиска, групп/видимых сумм, фильтра/раскрытия/возврата. Native writer originals неизменны, borrowed rows read-only до completion, lease отзывается при отказе/unknown/завершении, обычный readback не обходится. Холодная вкладка, первый/массовый supplier и следующий ввод пока не расширены. Проверить Windows/SQL с отложенным ACK, искать A/B, свернуть/развернуть, сменить вкладку, возврат, отказ/unknown, собственную отмену и чужую правку.


<a id="s01-accept-a1845"></a>

## A1845 — 06.3 — Удаление ordinary root с прямыми комплектующими — CODE READY (узкий набор)

- [ ] Один/несколько выбранных ordinary roots, включая разные разделы, плюс точный полный состав прямых children. Диалог считает дополнительно удаляемые строки без дубля. Native preimage каждой физической позиции, parent_id, work/sale/fact/plan, порядок, закупка, отсутствие входящих связей; общий cascade children first, одна квитанция всей family и собственные Undo/Redo. Выбранный ребёнок без корня не расширяется до чужого родителя; глубокая вложенность, m², linked/acts/движения/ведомости вне маршрута. Live: проверить один и несколько root, несмежный пакет, раздельный выбор ребёнка, собственную отмену/чужую правку и unknown COMMIT.

<a id="s01-accept-a1846"></a>

## A1846 — 05.3.1 — Точечный перенос native root map после ACK — CODE READY (узкий набор)

- [ ] Точная mixed qty→note→price и собственная отмена work: FinancialRootSeries.AdvanceOwn больше не делает ToDictionary и два ToFrozenDictionary всего набора; k точечных обновлений неизменяемой карты, note без изменённого native operand сохраняет карту. Новый checked operand при равном значении, reservationSeal/chain и authoritative guards прежние. CPU/выделения проверить на 2500/10000 строках; SQL и полный fallback не менялись.


<a id="s01-accept-a1847"></a>

## A1847 — 02.5 — Пакетное назначение/снятие существующего поставщика — CODE READY (узкий набор)

- [ ] Сводная ordinary KP → уже открытые Материалы → возврат: несколько existing procurement, в том числе native NULL→B и A→NULL. Exact ID/native fact/supplier/source каждого в обеих исходных публикациях, captured real FIFO completion; тот же PreparedSummarySupplierRows и один общий display projection/index/search/groups. Borrowed rows read-only до completion; rollback/unknown/readback прежние. Первый INSERT/новый справочник, холодная вкладка и независимый следующий ввод не разрешены. SQL/Windows замер отдельно; Contract.Membership conflict для next input требует отдельного доказательства.


<a id="s01-accept-a1848"></a>

## A1848 — 06.2 — Строгий допуск штатных маркеров без meta.rev — CODE READY (узкий набор)

- [ ] Folder mode native NULL/пустая строка и архив КП yyyy-MM-dd проходят один typed InsertMarker из положительного long; strict guard знает только locally-created SqlCommand, exact connection/tx, полный INSERT + неизменный SqlDmlCount @@ROWCOUNT suffix, ровно два input nvarchar с точным размером/именем/значениями. Registration scoped by finally; непроверенный текст/ключ/rev запрещён. Архивный exact marker OUTER APPLY сохраняет absence vs physical NULL и lock режима. На изолированном SQL проверить permissive только известные три маршрута, strict отказ rev/произвольным SQL и rollback, archive/restore. Папка→корзина всё ещё требует своего writer.


<a id="s01-accept-a1849"></a>

## A1849 — 06.3 — Удаление отдельных прямых комплектующих — CODE READY (узкий набор)

- [ ] Ordinary standalone family, выбран только прямой child/несколько детей. Native union forest включает retained root/siblings в witness, но физический cascade/journal/receipt сохраняет исключительно выбранные ID. Exact retained full native values, parent/section, procurement/catalog/supplier, before/after common financial terms; compaction отдельно. Own Undo восстанавливает только удалённые ID с proved live root через opt-in RestoreOrder, terminal digest; Redo тот же CAS. Запрет неполного графа, m², формульной/глубокой/linked family, stage/KS/movements. Windows/SQL: отдельный ребёнок, чужая правка retained root/sibling, refusal/unknown, собственная отмена/видимые суммы.

<a id="s01-accept-a1850"></a>

## A1850 — 03.1/03.2 — Mixed supplier и активный редактор Сводной — CODE READY (узкий набор)

- [ ] Одна выбранная ordinary mixed group с фактом/отсутствующей закупкой и открытым name/unit: до supplier modal raw и выделение parked без commit; штатный supplier writer получает свой Undo. После confirmed own receipt, exact native before/after, ordered physical IDs и публикации редактор той же группы открывается без отправки. Следующий Enter через штатный writer со своим Undo. При несовпадении/peer/unknown raw один раз в recovery, без replay. В редком raw-sale случае полный ReadScopedSummarySnapshot той же транзакции только при verified mixed receipt; не оптимизация SQL. Проверить controlled Windows/SQL и остальные pending FIFO варианты отдельно.

<a id="s01-accept-a1851"></a>

## A1851 — 04.2 — Адресная перерисовка групп Материалов после смены поставщика — CODE READY (узкий набор)

- [ ] Existing ordinary supplier transition, режимы sup/sup_same, exact published before/after membership и native IDs/immutable row instance/order. Переиспользуются неизменённые ветви; затронутые old/new groups, totals/index/filter/disclosure — по общему MaterialsProjection. Active editor/rollbacks/own Undo и SQL guards прежние; mismatch вызывает полный штатный пересчёт. Живая приёмка, fact/company/linked/legal отдельно.


<a id="s01-accept-a1852"></a>

## A1852 — Действия КП из Сводной/другой вкладки — CODE READY (живая проверка отдельно)

- [ ] Владелец 26.12: на Сводной серые штатные команды «Цены работ из справочника», Excel append, четыре варианта свёртки м² и разворот. Один общий предкомандный навигационный маршрут: открывает Смету того же КП, затем повторяет exact owner/document/cursor/редактор/готовность и вызывает тот же штатный writer. Нет записи из фоновой вкладки/снятия signed/peer/receipt guard. Copy КП независим от вкладки, требует поддерживаемого документа, отсутствия pending и installed fixture32_kp_copy + generated IDs. Пустая корзина — 0 позиций и разделов, no links, обе lifecycle команды и receipt; заведомо непустой КП не делает лишний probe. Excel fixture32_excel_append, work fixture32_position_numeric, м² fixture32_area_by_system + exact group/generated proof; неподходящие сценарии остаются серыми. На Windows проверить каждый из девяти пунктов со Сметы и Сводной, actual installed adapters/ошибки, смену owner во время перехода и отсутствие ложной активной кнопки.

<a id="s01-accept-a1853"></a>

## A1853 — 02.5 — Независимая пометка после supplier ACK — CODE READY (узкий набор)

- [ ] Одиночный existing supplier A→B из Сводной, тёплые Материалы в режиме/сортировке КП. Пометка другой физической native строки видна до ACK первой команды; своя запись/receipt/Undo и exact old SQL NULL/raw. FIFO ждёт подтверждённый own direct ACK predecessor перед SQL, не ждёт в UI, Contract.Membership lock не ослабляется. При отказе/unknown сохранить raw один раз без replay; другие borrowed cells/group rows остаются read-only. Проверить UI следующего ввода и 2 клиента, остальные поля/режимы отдельно.

<a id="s01-accept-a1854"></a>

## A1854 — 04.4/05.1 — Точечные supplier группы Сводной — CODE READY (узкий набор)

- [ ] Ordinary existing supplier change в режиме «по поставщикам»: заново old/new branch, fact — его branch, остальные detached templates после сверки ordered native row identity/sort/labels. Общий CostViewGroups.BySupplier, неизменные суммы/разворачивание selection и active editor, no SQL/Undo changes, ≤10000 без raw labels, иначе штатная полная проекция. Живой замер и peer/rollback отдельно.

<a id="s01-accept-a1855"></a>

## A1855 — 06.2 — Полный native proof пустой папки — CODE READY (часть)

- [ ] Existing prepare→оба подтверждения→KeepObject несёт точный full empty header/mode/composition digest; смена отменяет перенос. S‑01 standalone object restore после terminal/F5 сверяет все native header поля кроме generated ID, exact mode и отсутствие docs/agreements/access/issue/metal. Новый forward object→trash kind/admission/UI не подключён, не считать папку CODE DONE. Live на изолированной копии отдельно.

<a id="s01-accept-a1856"></a>

## A1856 — 06.3 — Обычная комплектующая с ручной площадью — CODE READY (узкий набор)

- [ ] Ordinary direct child при manual area на себе/root/sibling: exact native nullable FLOAT, retained witness, физические IDs, order/parent и procurement preserved, own Undo/Redo. Реальная свёртка м² и формульный граф не затронуты; глубокие деревья старый Del явно отклонял. Windows/изолированный SQL отдельно.



<a id="s01-accept-a1858"></a>

## A1858 — 05.3.2 — Проверка состава связанного графа без двух полных обходов — CODE READY (узкий набор)

- [ ] MatchesSeriesTerms для подтверждённого native/checked-shape снимка сравнивает точную кардинальность и каждый прочитанный ID договора/тега через обязательный ключ: 2 полных обхода graph.Cells → 0. Для недоказанной формы прежний SetEquals. SQL, отдельные owner guards, receipt и Undo сохранены; live linked price/purchase/own inverse отдельно.


<a id="s01-accept-a1859"></a>

## A1859 — 06.3 — Удаление отдельной комплектующей с локальными арифметическими формулами — CODE READY (узкий набор)

- [ ] Ordinary direct child: точная карта local arithmetic (без ссылок) и её native FLOAT-результат у выбранной строки, родителя и соседей через существующий ColorFormulaNative.IsLocal. Свёртки, внешние @ID, связанные документы, устаревшие operands не допущены. Штатный Resize/каскад/receipt и собственные Undo/Redo сохранены. Живая проверка SQL/Windows отдельно.

<a id="s01-accept-a1860"></a>

## A1860 — 02.5 — Независимая единица после смены поставщика — CODE READY (узкий набор)

- [ ] Existing ordinary A→B в Сводной → тёплые Материалы (КП/порядок КП, без фильтров), «Ед.» другой физической строки без закупки/компонентов/площади. Общий FIFO, exact Name/Unit/Catalog, штатный identity writer, preview, точный собственный predecessor ACK и terminal proof/Undo. Exclusive membership сериализуется без ослабления SQL-замков. Отказ/unknown сохраняет raw без replay. Имя/количество, более длинные серии и связанные остаются; live Windows/SQL отдельно.


<a id="s01-accept-a1861"></a>

## A1861 — 06.2 — Полный снимок при подтверждении удаления папки — CODE READY (preflight)

- [ ] Existing prepare→double confirm→KeepObject сверяет digest полного уже проверенного trash payload и для непустой папки, не только ID документов. Изменение строки/реквизитов отменяет операцию; список ID повторно не читается. Полный native header пустой папки и прежние связанные/подписанные guards сохранены. Typed forward Object→Trash всё ещё отсутствует; восстановление архивных markers дочерних КП на новые ID не доказано. Новых запретов/обхода не введено.


<a id="s01-accept-a1862"></a>

## A1862 — CTX-041.01/CTX-038 — Клавиатурный адрес и иконка снятия позиций — CODE READY (узкий набор)

- [ ] Фокус кнопки разворота раздела в КП не подменяет адрес строки при Shift+F10/Menu/F2/структурных сочетаниях; общий IsInteractiveCellPart применяется при вводе/двойном клике и адресации меню. Обычная ячейка/строка сохраняет прежний маршрут. Обе команды снятия выделенного из акта используют тот же красный X через ContextMenuIcons.Set, disabled остаётся серым. Проверить Windows.

<a id="s01-accept-a1863"></a>

## A1863 — PERF-068 — Подтверждение создания раздела без повторной передачи полного дерева — CODE READY (часть)

- [ ] Из того же read Snapshot переиспользовано точное дерево dbo.systems; повторная выборка передаёт один новый ID вместо N+1 строк, входящие связи/владелец/журнал/реквизиты/ordered native fields проверяются как раньше. При отсутствии доказанного снимка прежний полный запрос; writer/receipt/Undo не менялись. Зависимые вставки, полный отклик и live отдельно.


<a id="s01-accept-a1864"></a>

## A1864 — 02.4 — СМР Сводной: прямые слоты вместо повторного поиска строк — CODE READY (узкий набор)

- [ ] Обычная неизменившаяся Сводная, фиксированные ставки СМР. SummaryFillTiles с 17 проверками owner для одной затронутой системы: 34 Items.IndexOf→0, точная проверка ссылок в известных слотах; при переносе строки прежний поиск. Формулы, суммы, SQL, receipt и rollback сохранены. Физический Enter/следующий редактор и p95 не измерялись.

<a id="s01-accept-a1865"></a>

## A1865 — 04.1 — Existing supplier NULL→ID без повторного чтения справочника — CODE READY (узкий набор)

- [ ] Обычная строка с существующей закупкой, post-COMMIT direct fact+supplier decoder возвращает обе роли и тот же единственный выбор supplier ID/name, ordinal и epoch. В таком случае 2→1 SQL-команда в этом участке; A→B/очистка/нет peer или другой guard сохраняют прежнюю сверку. Company fact исключён текущей eligibility; native qty/price, receipt/Undo и signed guards сохранены.


<a id="s01-accept-a1866"></a>

## A1866 — 02.2 — Итоги: сохранять нетронутые статьи в последовательном preview — CODE READY (узкий набор)

- [ ] Ordinary FIFO «Прочие расход → ПНР расход → ПНР клиенту» до ACK: на третьем вводе строятся 2 затронутые статьи вместо всех 7; итоги/НДС/маржа пересчитываются общим механизмом. Точный набор/порядок ключей, guard перед публикацией, отказ/unknown и FIFO/SQL/Undo прежние. Для mixed root полный пересчёт. Живая скорость отдельно.

<a id="s01-accept-a1867"></a>

## A1867 — 02.3 — Открытие Материалов родителя с этапами — CODE READY (узкий набор)

- [ ] Общий native graph доказывает прямой этап: при отсутствии фиксированного stage_sum reader идёт сразу в групповые статьи, 2→1 SELECT. Если тот же Snapshot подтверждает NULL company, ненужная company-only палитра не читается. При 512 кандидатах две операции вместе 5→1, не общее число SQL. Неизвестный владелец сохраняет прежний fallback, viewport и штатные цвета прежние. Live отдельно.

<a id="s01-accept-a1868"></a>

## A1868 — 06.3 — Del комплектующей при сохранённом отдельном движении в семье — CODE READY (узкий набор)

- [ ] У остающейся обычной строки родителя/соседа самостоятельное движение без shipment_id разрешено только как точный неизменяемый retained native ledger digest. Cascade/own inverse его не потребляют. Движения удаляемой позиции, выдача, свёртка, внешние ссылки и актовые ограничения прежние. Live SQL отдельно.

<a id="s01-accept-a1869"></a>

## A1869 — КС-2: эквивалентный поиск без повторной группировки — CODE READY (живая проверка отдельно)

- [ ] «клапан 700» → « 700 КЛАПАН » после завершённого поиска: общий GridSearchQuery.EquivalentQueries, MatchHierarchy/план групп/сброс представления 1→0 каждый; отличающиеся условия/переключатели прежним путём. Pending поиск не отменяется. Поиск Ctrl+P по договорам в старом режиме переиспользует общий ReadOne, SQL/таймаут/порядок прежние.


<a id="s01-accept-a1870"></a>

## A1870 — 02.5 — Уточнение написания имени до ACK поставщика — CODE READY (узкий набор)

- [ ] Existing ordinary A→B → тёплые Материалы, регистр/пробелы имени другого отдельного корня: тот же normalized catalog key, exact native ID, тип/площадь/цены/qty и выборка прежние. В общем unique-key reader под прежним lock проверяет exact required catalog ID, не создаёт/переназначает при расхождении, условие в fingerprint. Штатный identity writer, FIFO, собственный ACK/Undo и recovery. Иное имя/тип/площадь/группа/длинная серия и live отдельно.

<a id="s01-accept-a1871"></a>

## A1871 — 02.4/05.2 — Наценка СМР: общий снимок выбранных строк и индекс — CODE READY (узкий набор)

- [ ] Подготовка меню/проверка owner наценки: 2 обхода выбранных строк → 1, сохраняются точные ссылки и физические ID. PreparedMoneyRows для тёплой нефильтрованной Сводной КП переиспользует индекс того же snapshot: 1 ключ вместо перебора до N для одиночной строки. Иные формы прежним путём; расчёт, SQL/Undo и rollback не изменены. Скорость не измерялась.

<a id="s01-accept-a1872"></a>

## A1872 — 04.6 — Own ACK этапа без повторного sidecar — CODE READY (узкий набор)

- [ ] Price/work_price одного унаследованного корня обычного незакреплённого этапа. Реальный LinkedTerminalCurrent в том же Snapshot доказывает полный scope без projected native seal; полный EstimateReader уже прочитал VAT/discount и native порядок. Второй ReadSidecar 1 SQL batch (2 result sets)→0. Exact graph/tx/own receipt, проверки составов/FromNative, signed/company/Undo; если доказательства нет — прежнее чтение. Live отдельно.

<a id="s01-accept-a1873"></a>

## A1873 — CTX-044.01 — Контекстное меню без повторного поиска выделенной строки — CODE READY (узкий набор)

- [ ] Общий SelectCellRow на уже выделенной ячейке Сводной/КС/Закупок: ПКМ 3→1 явных Items.IndexOf, Shift+F10 5→1; Материалы 3→2/5→2 при pre-captured column. Точная принадлежность, текущие ссылки, reselect после событий и проверка команды при клике сохранены. Windows отдельно.

<a id="s01-accept-a1874"></a>

## A1874 — 06.2 — Адресная выдача native-only архивных зависимостей — CODE READY (часть)

- [ ] Общий TrashExternalDependencies для одного объекта: пять таблиц с единственной нативной ссылкой object_id, доказанный BIGINT → 0/1 выходная строка вместо передачи всех. При ином типе, нескольких объектах или JSON прежний decoder и HOLDLOCK, без утверждений о плане/lock count. Отложенные модули не менялись. Typed Object→Trash не готов: письма/история/часть ПТО содержат owner внутри JSON без адресного индекса или общего протокола защиты появления связи; нужны доказуемая защита от phantom reference и отдельная native receipt, а не повторные preflight улучшения.


<a id="s01-accept-a1875"></a>

## A1875 — BUG-F62 — Прямой процент СМР и повторное открытие — CODE READY (живая приёмка отдельно)

- [ ] Прямой процент Сводной проходит общий RunScopedPalettePreparationAsync с pending/close/cache guard на время подготовки до FIFO; отказ записывает raw recovery и сохраняет охрану. SummaryMoneyForDisplay получает тот же prepared intent, что запись. Существующие S‑01 owner/receipt/own Undo и запрет replay unknown прежние. Проверить 35,5% при закупе 100→135,50, зависимые суммы, выход/повторный вход до/после ACK, конфликт/невалидный ввод, Undo и отсутствие повторной записи. Windows/изолированный SQL отдельно.

<a id="s01-accept-a1876"></a>

## A1876 — PERF-014 — Без искусственной секунды при обязательной сверке — CODE READY (узкий набор)

- [ ] При возврате/открытии кэшированного документа SQL вернул «без изменений», но локальный контекст уже не допускает старые строки: вместо безусловного Defer на 1 с общий scheduler.Start ставит фоновую полную сверку без cache reuse. Защитные ожидания при реальном blocker/unknown commit прежние. Старые 650 мс отсутствуют. Реальную скорость не измеряли.


<a id="s01-accept-a1877"></a>

## A1877 — Общий профиль ручной ширины и этапы КП — CODE READY (живая проверка отдельно)

- [ ] Материалы/Итоги/КС: фактическая граница гриппера (включая предыдущую видимую слева) фиксирует выбранную ширину тем же ApplySavedWidth, что при открытии; соседние flexible колонки не закрепляются. Регрессия Сводной 27.12: вместо полного manual frame постоянно работает общий viewport-fit, сохраняется только выбранный размер как предпочтение и последний изменённый столбец имеет приоритет; данные/минимумы важнее предпочтений. Читаемые числа (видимые строки + итог) при компактном шрифте 12 DIP, ширина учитывает появление вертикальной полосы. Сценарий 1920: изменить имя и число, изменить окно/видимость, повторно открыть, сбросить; горизонтальная прокрутка только если физически не помещаются даже читаемые минимумы. КП с этапами: ручные widths по stable ID переживают перестроение/переименование/добавление, удалённые ID очищаются, сброс и выход прежние. Проверить окно, число/имя, hide/show, повторное открытие и reset. Windows отдельно.


<a id="s01-accept-a1878"></a>

## A1878 — CTX-041.02 — Все девять реальных сочетаний — CODE READY (целый C-пункт)

- [ ] F2/F4/Del и Ctrl+C/V/D/M/K/Ctrl+Shift+V идут в существующие обработчики, а не только InputGestureText. F4 общий KeyboardCell (не stale CurrentCell при фокусе в шапке), Ctrl+M общий MoveSection_Click со своей точной legacy preview queue, scoped transfer guard прежний. Del/ПКМ единые CanRemoveScopedPosition и RemoveScopedPositionAsync, ограничения writer не сняты. Живая клавиатура CTX-041.04 отдельно.

<a id="s01-accept-a1879"></a>

## A1879 — CTX-009.04 — Опасные групповые подтверждения — CODE READY (целый C-пункт)

- [ ] Production inventory 499 App files; 93 YesNo/YesNoCancel/OKCancel (90 No, 2 Cancel, 1 benign open-folder), 4 ConfirmDelete, static IsDefault и 11 прямых Key.Enter/Return. КС-3 renumber, копия системы S‑01, 5 supplier и 2 delivery deadline bulk paths используют общий явный выбор, не default Enter из поля. Одиночный обычный ввод неизменён. Проверить Cancel/Esc, DatePicker popup, Enter из поля и с явно выбранной кнопки на Windows.

<a id="s01-accept-a1880"></a>

## A1880 — CTX-020.01 — Разблокировка привязана к показанной команде — CODE READY (часть)

- [ ] После закрытия меню повторно проверяется точный документ/snapshot/revision/connection/nonce/cursor/visit. Старый «Снять» не превращается в «Заблокировать». Existing SQL locked=false, locked_by='', locked_at=NULL и changelog с exact terminal receipt, отказ/unknown без replay. Del отдельно A1881. Регрессия/живая приёмка отдельно, полный исторический пункт не объявлен DONE.

<a id="s01-accept-a1881"></a>

## A1881 — PERF-060.01 / 06.3 — Оптимистичный Del обычного КП — CODE READY (узкий набор)

- [ ] Exact physical vector prepared typed command (ordinary roots/прямые дети, одиночный/группа) используется для общего EstimateDeletePreview. До диалога подготовка фоном; после согласия, на admission, скрываются ровно эти ID, общие суммы при точной ordinary basis, иначе показ последнего подтверждённого/ожидания. При отказе/unknown снять собственный preview с точным owner/visit, не перехватывать более новый выбор; readback/own receipt и Undo прежние. Смена владельца/Cancel не меняет снимок. Связанные/м²/act и отдельное удаление раздела не расширены. Live отдельно.


<a id="s01-accept-a1882"></a>

## A1882 — PERF-061.01 — Следующий Insert у другой строки того же раздела — CODE READY (узкий набор)

- [ ] Insert на A→выбор сохранённой независимой B или заголовка того же раздела→Insert до ACK: общий BlankBurst, provisional row сразу в однозначный native slot (RootBeforeOrder) либо конец. Сложные interleaved families не расширены. Строгий predecessor receipt и полная сверка состава, own Undo/recovery; не перехватывать фокус первоначального anchor. Живая скорость отдельно.

<a id="s01-accept-a1883"></a>

## A1883 — PERF-065.01 — Общая проекция объёмов этапов — CODE READY (узкий набор)

- [ ] Обычная строка неподписанного этапа: форматируются изменённый этап и остаток вместо N+1, при отсутствии актуального кадра прежний путь. При загрузке/сверке общие metrics + card allocation amounts проходят R×S один раз вместо двух с тем же decimal порядком и Full-KP unit prices. FIFO/owner/source allocation/receipt/Undo прежние. Зависимый ввод/связанные и live отдельно.

<a id="s01-accept-a1884"></a>

## A1884 — GRID-28 — Быстрое выделение и сохранение 33+ при точечной сверке — CODE READY (узкий набор)

- [ ] Повторный Ctrl/Shift-click не начинает редактирование; блокируется только BeginEditCommand, native selection/обычный double click сохранены. FullRow КП, ≤32 same-ID same-slot Replace: при точных references остаются нетронутые выбранные экземпляры, восстанавливаются только заменённые и CurrentCell. Полный rebind/другие структуры прежним путём. Live Windows отдельно.

<a id="s01-accept-a1885"></a>

## A1885 — CTX-045.01 — Материалы: наценка, корректное поле коэффициента — CODE READY (узкий набор)

- [ ] Общий MaterialsMarkupDialog (S‑01/старый маршрут): factor 0,01 соответствует −99%, как эталон, допустим; ошибочный или пустой процент/коэффициент не оставляет прежнее значение для применения к группе. Повторный валидный ввод, defaults 1,44/44%, Cancel и owner guards прежние. Windows отдельно.

<a id="s01-accept-a1886"></a>

## A1886 — 04.1 — Материалы: первое групповое назначение через заголовок — CODE READY (узкий набор)

- [ ] Обычный неподписанный КП без организации/этапов, режим «Как в КП», выделены 2+ явно выбранных независимых корня без закупки и декоративный заголовок системы. ПКМ «Назначить поставщика (N)…», точный состав, тот же typed batch create, одна квитанция, собственный Undo; заголовок не расширяет выбор на скрытые/невыбранные позиции. Полный raw WPF selection и owner/cursor остаются modal fence. Прежняя очистка, компоненты, company/existing не расширены. Реальное WPF меню/SQL на кандидате: 2 позиции, остальные 45 неизменны, Undo вернул точное отсутствие, journal 41→43. Финальный допуск дополнительно сужен до ordinary first; повторный native прогон финального main отдельно.

<a id="s01-accept-a1887"></a>

## A1887 — 02.3 — КС-2: одна подпись секции для всех строк — CODE READY

- [ ] Первый кадр и полный хвост используют одно форматирование имени секции СМР/транспорт и суффикс tooltip на снимок, а не заново для каждой строки. 2600 строк: 5202→2 форматирования сумм заголовка; тот же текст, сумма, владелец, курсор, отмена. --ks-opening-grid-check PASS: 2600 точных подсказок, linked footer 4 режима, 2601 canonical rows; live native SQL opening отдельно.

<a id="s01-accept-a1888"></a>

## A1888 — 05.3.2 — Связанный фиксированный КП: один root SELECT при сверке серии — CODE READY

- [ ] ConfirmFixedSeries читает выбранные root ID и price/qty/extra_json в общем guarded SELECT/том же Snapshot: 2→1 SELECT, 6→5 result sets, один ExecuteReader. Точное совпадение ID, native FLOAT/NULL, формы/области, bounded JSON, independent child/copy/header/tag guards и полный fallback прежние. SqlFixedSaleRootReadbackTests (18 cases) и смежные addressed tests PASS. Live provider и зависимые rest copies отдельно.

<a id="s01-accept-a1889"></a>

## A1889 — 05.2.1 — Итоги: повторно не форматировать подтверждённый префикс статей — CODE READY

- [ ] ПНР→транспорт→Прочие до ACK: прежний FIFO и canonical prefix, одна новая статья вместо 1+2+3 форматирований, subtotal/VAT/grand точны. Только принадлежащие этому кадру overlays очищаются при отказе/unknown; неподтверждённый префикс и mixed root — полный прежний путь. GMC_TOTALS_ARTICLE_PREFIX_CHECK=1 --scoped-enter-check totals: confirm/reject/unknown 3/3 PASS, controlled writer, live SQL отдельно.

<a id="s01-accept-a1890"></a>

## A1890 — 01.3 — Независимые заметки: адресные проверки входящих связей — CODE READY (узкий набор)

- [ ] Использовать seeks по parent_id/stage_src с любыми эквивалентными ведущими индексами, прежние exact guards/receipt/Undo. Без обоих или одного подходящего индекса plan 8622 отказывает до DML с понятным сообщением, без записи/квитанции/повтора; это не подтверждение сохранения в no-index схеме. Fresh LocalDB --sql-concurrency-schema32-note-writer с GMC_S01_SCHEMA32_NOTE_NO_EDGE_INDEXES=1: обе независимые очереди, 3 варианта отсутствия индекса (6 отказов), эквивалентные составные индексы, peer commits before first unlock, 2 own Undo, 3/3 named PASS. Решение для сохранения на допустимой старой схеме без индекса отдельно.

<a id="s01-accept-a1891"></a>

## A1891 — 06.2 — Корзина: подтверждение всей записи Store и общий снимок заголовка — CODE READY (часть)

- [ ] KeepObject берёт имя из точно проверенного native dump, SELECT name 1→0. Общий Store подтверждает один ID и все 7 полей после INSERT в том же SQL-пакете, включая бинарный текст/точный native timestamp. Real LocalDB trigger: неизменённая запись подтверждена, подмена каждого поля отдельно отклонена (8/8), savepoint rollback; интегрированный stage-trash Pilot 11/11 named PASS (5 сценариев продублированы runner). Typed Object→Trash и JSON range/owner/receipt остаются закрыты, меню не включено.

<a id="s01-accept-a1892"></a>

- [ ] **A1892 Materials company supplier batch - CODE READY.** Known directory supplier; 2+ exact standalone unsigned roots, first assignment through decorative heading, existing reassignment directly without heading. Actual strict WPF + fresh indexed schema32 LocalDB PASS twice: first 2 selected / 1 untouched, journal 3->5; existing 2 selected, journal 5->7; exact native own Undo, no strict SQL guard block. Rebased final run instance GmcSqlConcur_36aff8b6. Existing across heading, new directory name, mixed/component/linked and large selection remain separate; full-server/two-client acceptance not run.

<a id="s01-accept-a1893"></a>

- [ ] **A1893 Required generated-ID receipt - CODE READY.** Reuse SqlWriteGeneratedIds required-slot reader with one static guarded SELECT, exact operation/session/hash/version/outcome/size. No dynamic SQL or guard bypass. A1892 actual strict route PASS; optional/mixed endpoints separate.

<a id="s01-accept-a1894"></a>

- [ ] **A1894 KS act opening - CODE READY.** Owned act member visits 9637->5000 for 2500 rows; controlled WPF exact instance, stale/duplicate/cancellation and 2600-row labels/linked footer/prefix PASS. Native opening latency separate.

<a id="s01-accept-a1895"></a>

- [ ] **A1895 Totals mixed queue - CODE READY.** Exact intact/displaced/unproved 3/3 controlled WPF, retained slots 6/6 vs 0/6, canonical rollback; two-step article formatting 14->8. SQL/two-client and physical timing separate.

<a id="s01-accept-a1896"></a>

- [ ] **A1896 Named ordinary KP direct child Del - CODE READY.** Exact local arithmetic/manual area and native terms, existing Resize/receipt/own inverse. Three planner tests PASS. Actual native schema32 LocalDB GmcSqlConcur_61fcc41b and separate final opt-in GmcSqlConcur_a9f543b0: s1_named_kp_direct_child_native_del_own_undo_exact_receipts PASS; exact formulas/area/JSON, all retained peers, own receipts and inverse, foreign Undo refused. Physical WPF gesture/two-client separate.

<a id="s01-accept-a1897"></a>

- [ ] **A1897 Материалы: переназначить поставщика выделенным строкам через декоративную шапку - CODE READY.** Обычный КП и КП компании, без группировки, ровно два физических корня, третий не меняется. Не расширять заголовок, проверять exact native originals и исходный raw selection после диалога. Новый strict WPF + SQL LocalDB GmcSqlConcur_52bf5d14 и финальный GmcSqlConcur_82bd895a: company 9→11, ordinary 11→13, собственный Save/Undo и неизменный peer PASS; header-only не предлагает назначение. Первое назначение компании 5→7 и прямое переназначение 7→9 также PASS. Mixed/component/linked/new-name и более крупные выборки отдельно.

<a id="s01-accept-a1898"></a>

- [ ] **A1898 КС-2: первое открытие при сохранённой сортировке и фильтре - CODE READY.** Общий BuildActRowFilter сразу сохраняет exact candidate references и canonical ordinals; не обходит весь список снова при сортировке. Controlled WPF 2601 строка: Name 14989→10090, Qty 14751→10405, Price 14932→10090 canonical visits. Exact page, anchor, cancellation, native WPF collection; SQL/физическое время отдельно.

<a id="s01-accept-a1899"></a>

- [ ] **A1899 Итоги: повторная проверка нативной статьи в одном Enter - CODE READY.** Переиспользован один exact native opening article proof по owner/cursor/visit/data, при смене публикации прежний canonical fallback. 3→1 check; confirm/reject/unknown и displaced witness controlled WPF 3/3 PASS. Отдельные pending/root proofs, FIFO/receipt/Undo сохранены.

<a id="s01-accept-a1900"></a>

- [ ] **A1900 Linked КП, независимые name/unit до ACK - controlled WPF PASS.** Тест только существующего no-copy A1809 общего FIFO: 2 независимых Enter до первой квитанции, 2 exact typed receipts/2 own inverses; rejected/unknown хвост не отправлен, ввод сохранён, конфликт/подпись отказаны. SQL delegate controlled, не реальный SQL; wider linked/copy/group shape и физическая скорость отдельно.

<a id="s01-accept-a1901"></a>

- [ ] **A1901 Материалы: первое назначение нового поставщика в КП компании - CODE READY.** Два и более независимых корня, ungrouped, exact owner/lock/absence, существующий CreateBatchByName + protected directory resolution + static generated receipt. Unknown supplier ID допускается только forward before creation; terminal/Undo/Redo точный ID/name. Fresh strict WPF+SQL GmcSqlConcur_ba4e5fdb PASS: две generated procurements, собственные Save/Undo/Redo журнал 5→8, supplier ID3 retained, старые generated IDs retired, untouched peer. Финальный rebased GmcSqlConcur_bef74ff0 6→9 PASS. Предыдущий stalled harness read: confirmed save only, no replay. Mixed company, linked/component и физическое время отдельно.

<a id="s01-accept-a1902"></a>

- [ ] **A1902 Материалы: ordinary mixed selection через декоративную шапку - CODE READY.** Existing + absent физические строки, exact markup/catalog and full raw selection; existing CaptureMixedMaterialsSupplier→AssignSummaryMixed atomic command, company mixed запрещён. Actual strict WPF+SQL GmcSqlConcur_cd002c9e PASS, journal 6→8: existing native fields/source retained except supplier, generated procurement ID398 removed by own Undo, peer unchanged. Старые четыре сценария 8→16 также PASS. Финальный rebased GmcSqlConcur_bef74ff0 9→11 PASS, generated ID402 retired. Large/linked/components отдельно.

<a id="s01-accept-a1903"></a>

- [ ] **A1903 Большая Сводная: не терять уже доказанные supplier absence - CODE READY.** Bounded 2500 exact per-ID witnesses сохраняются при overflow без повышения cap; полный scan roots/systems/components продолжается, late hidden/unpriced/out_of_kp child удаляет parent witness. Omitted key never means absence. Core 2508 raw rows: 2500 retained then two exclusions→2498, 3 child cases, exact covered group allowed, beyond-cap refused. Arbitrary selected group over cap must get addressed native same-checkpoint evidence; live separate.

<a id="s01-accept-a1904"></a>

- [ ] **A1904 Материалы: переиспользовать точные строки из accepted money projection - CODE READY.** Common CostRowPreview.MapSelected returns before/actual refs after equality/native check. Direct image avoids two additional N scans (10000 rows 20000→0 extra visits), keeps untouched native refs; facts/prefix/complex fallback retained. 5 Core cases forward/inverse, equal-display differing native bits, duplicate/refusal/no-op PASS. Actual SQL ACK and physical speed separate.

<a id="s01-accept-a1905"></a>

- [ ] **A1905 Материалы: назначение поставщика нескольким независимым комплектующим - CODE READY.** 2–32 explicitly selected existing direct components of ordinary unsigned standalone KP, known directory supplier only; same Snapshot bounded exact per-ID read proof and shared typed supplier/source CAS, exact parent/owner/range/retained fields, terminal/own inverse. Live strict WPF+SQL GmcSqlConcur_9dc67417 PASS: two different parents, two retained procurement IDs, untouched peer, own Save/Undo journal 5→7. Heading/root/absent/group/linked negative not admitted; legacy clear/single unchanged. New name, absent/mixed/company/large/outside-captured IDs separately.

<a id="s01-accept-a1906"></a>

- [ ] **A1906 Сводная: две независимые фильтрованные группы СМР до ACK - CODE READY, native WPF+SQL PASS.** Fresh strict v3 GmcSqlConcur_ffca5516, 2500 rows, exact full selector 3/4 A & 2/4 B, 2500 supplier witnesses, two physical distinct systems. Observer verified direct LCK_M_U on current own work_sell UPDATE (holder53/writer57) at 548ms. Enter A46.32/B33.38ms; both reserve/prepare/accept while A held, exact visible leaves/heading/footer/all six sums before ACK, journal0. After unlock two exact native own saves and two own inverse receipts, mounted/native graph restored, old display retired. Other filters/modes, full two-client, 2501+ addressed witnesses, p95/physical burst separately. Observed provider group membership SELECT RESOURCE_SEMAPHORE 11936 KB during readback; latency remains a separate optimization.

<a id="s01-accept-a1907"></a>

- [ ] **A1907 Итоги → Сводная: один индексированный нативный opening snapshot - CODE READY.** Reuse existing CostSummaryAmounts.TryPrepareIndexedSnapshot with exact same immutable source/checkpoint: 10000 rows 2 indexed copies→1, 1 financial fold, same native row refs and canonical parity. Core exact true/false, changed owner/DB/cursor/version/epoch/history/kinds/lock/cancel refusal PASS; incomplete proof stays canonical fallback. Actual provider memory/SQL counts separate.

<a id="s01-accept-a1909"></a>

- [ ] **A1909 Сводная: узкий native full-system membership вместо общего scan - CODE READY.** Exact owned System only: TOP min(100001, full count+1) (4→5 cap), native full membership incl hidden, epoch/system/owner, UTF16 4096 guard + no supplier JOIN/large name/key payload; old selectors/guards fallback unchanged. Core 21 new cases + retained proofs PASS; fresh strict WPF+SQL GmcSqlConcur_6b52130e 2500 rows, A68.82/B4.93ms, direct LCK_M_U, both admitted and exact leaf/heading/footer/6 tiles preACK, 2 saves +2 own inverse/full native and mounted graph PASS. Exact cached plan stats not captured; grant reduction and broad p95 ≤50ms not proven.

<a id="s01-accept-a1910"></a>

- [ ] **A1910 Итоговая скидка: exact ordinary standalone Сводная - CODE READY.** Warm unfiltered same owner/checkpoint, shared SqlContractDiscountCommand.ProjectStandaloneDiscount and existing discount FIFO/own Undo/Redo; exact payable/discount tooltip only, gross/cost/rows untouched. Controlled WPF held confirm/reject/unknown/zero/displaced all PASS and Core rounding; native 2500+/linked/two-client separate.

<a id="s01-accept-a1911"></a>

- [ ] **A1911 Транспорт: обычные Материалы, шесть видимых сумм до ACK - CODE READY.** Existing typed transport article writer and ScopedMoneyImage/MaterialsProjection/MaterialsFillTiles, no new queue or mutable snapshot. Exact native witness retains rows/systems; controlled WPF confirms six labels, reject/unknown/stale owner rollback, no SQL replay. Real SQL/linked/stage/parent and two clients separately.

<a id="s01-accept-a1912"></a>

- [ ] **A1912 Реквизиты КП: title/tooltip до ACK - CODE READY.** Existing phase label overlay and scoped contract header FIFO, same owner only; new title does not mutate authoritative document/tree/navigation; retain draft on refusal, clear on unknown, checked confirmation. Controlled WPF PASS held/prepare/reject/unknown/confirmed/signed/linked refusal. Real SQL 2500+ and two clients separately.
<a id="s01-accept-a1913"></a>

- [ ] **A1913 КП: узкий native read финансовой основы малого singleton - CODE READY.** Exact measured offsets 15336–15864 in EstimateCellSnapshotBasisSql → canonical positions. Same Snapshot @owners exactly @id, bounded TOP65 narrow bigint IDs; ≤64 exact all native fields ordered PK read, >=65/multiple owners old canonical result sets. Core boundary 0/3/64/65 native FLOAT/name/unit/parent/NULL/act PASS. Real fresh strict 3/2500 fixture GmcSqlConcur_3c8458f8, both same checkpoint/journal 0→0. Small first413.7ms/ready772.3ms, 0 grants/419 polls/0 errors (not proof; cache not_found). Large first23778.1ms/ready27754.6ms, 18 samples/6 poll errors; separate exact `estimate.positions` wide SELECT, requested/granted 41760KB, required1536, compiled ideal114256, elapsed22464ms MEMORY_ALLOCATION_EXT, blocker0, query hash 0xB924D71F2E0C16AA, offsets8756–9524, 5015×16352B, Sort+Hash+two scans; actual compiled @id true. Large initial read next, grant-reduction comparison on small not proven. Eighth repeat: doc5 has 2 exact graph owners/6 positions, bounded singleton not selected; 113 RESOURCE_SEMAPHORE samples, 45096KB, native28481ms, so small optimization not yet generalized. Large fallback full financial cached grant58200KB/used760, lastRows2500; [A1919](S1_COMPLETED.md#s01-accept-a1919) accepted initial position-sort split only. Next target bounded/exact multi-owner and wide full financial graph + another TOP2501 query, not remove guards. Ninth corrected actual multiowner and canonical SMR roots reads accepted as [A1925](S1_COMPLETED.md#s01-accept-a1925)/[A1926](S1_COMPLETED.md#s01-accept-a1926); large full ready3.485s. Remaining CPU query hash0xD2C5446C5927F84B offsets86–4972, 2407 chars, 535738 reads/2532ms, not attributed yet.

<a id="s01-accept-a1914"></a>

- [ ] **A1914 Linked fixed-only sale: reuse exact immutable stage/copy membership - CODE READY.** SqlFinancialGraphCommand.AddressedLinkedSale Advance/Rebase/postimage/inverse preserve one structural witness, exact price/qty/raw operands and native owner/range/receipt/foreign stale guards separately. 3 stages/64 copies, 338 repeated dictionary assignments→0 per transition; no SQL count claim. Core class and exact postimage/own Undo/refusal PASS; actual provider linked SQL separate.

<a id="s01-accept-a1915"></a>

- [ ] **A1915 SAFE обычный КП: режим СМР суммой↔по позициям, own Undo/Redo - CODE READY.** Exact same native amounts, shared footer renderer and existing typed SqlSmrModeCommand, no provisional authoritative snapshot. Prior comparison against receipt.Before and idle guard after own reservation prevented valid Undo; now exact receipt.After/native mode/owner and common two-phase history guard. Mounted real WPF ComboBox controlled FIFO confirm/reject/unknown/displaced and own Undo/Redo PASS. Actual native 2500+/two clients, changing money/systems/linked separately.

<a id="s01-accept-a1916"></a>

- [ ] **A1916 Excel: показ выбранных диапазонов и статуса штатной замены - CODE READY.** Common EstimateOperationStatus and existing PrepareExcelReplacementAsync/PrepareResizeAsync → SubmitScopedEstimateAsync, no fake progress or new writer. Controlled actual WPF 2501 rows, same/grow/shrink, disjoint ranges, held prepare/admission/confirmed/refused/unknown/displaced; unchanged row/selection before SQL. Native replace/Undo/two clients separate.

<a id="s01-accept-a1917"></a>

- [ ] **A1917 Подписание/снятие блокировки: достоверный ход штатной операции - CODE READY.** Existing CaptureReviewedAsync→confirm→SqlContractLockCommand→Submit FIFO, common compact owner-stamped UI notice; no urgent change to rights or native doc prior to server. Controlled mounted WPF capture/confirmation/admission/reconciliation/refusal/unknown/cancel/displacement PASS, no early unlock. Actual server concurrency separately.

<a id="s01-accept-a1918"></a>

- [ ] **A1918 Del: несколько явно выбранных комплектующих одного родителя в named ordinary КП - CODE READY.** Existing common native family planner/Resize/vector generated IDs/receipt/own inverse, root survives; exact formula/manual area and native retained witness, no cross-parent, foreign, signed/company/linked expansion. Core four focused cases PASS. Actual fresh indexed schema32 GmcSqlConcur_1defe4c0, exact named native Del two noncontiguous children/own Undo, full retained root/sibling/peer, two durable receipts, foreign inverse refused PASS; no replay. Earlier runner refused explicit admin setup before connection; fresh instance only. Physical Del/ПКМ/two clients and linked/collapsed m² separate.


<a id="s01-accept-a1921"></a>

- [ ] **A1921 Итоги: использовать исходные суммы опубликованного кадра при отказе - CODE READY.** Existing common Totals direct projection + exact owner/visit/options publication; seven-article rollback source 1 additional fold→0 during each Enter, stale fallback only if rollback needed. Mounted controlled WPF reserve→consumables confirm/reject/unknown/own inverse, exact 0 scans/displaced source1; cold 2601 rows all four СМР modes equal result0 extra article passes, changed tile2. Actual SQL/two clients separate.

<a id="s01-accept-a1922"></a>

- [ ] **A1922 Материалы: Excel заявки сохранён отдельно от номера в SQL - CODE READY.** Existing scoped supplier request publication, own-mark command/queue/receipt/reconciliation and shared owner-stamped visible notice. Physical XLSX + mounted controlled WPF actual file, staged/refused, file-only, unchanged, pending, reconciled, rejected/unknown, owner displacement/tab return PASS. Unknown not success, no replay. Real native mark from two clients separate; не расширяет P2.

<a id="s01-accept-a1923"></a>

- [ ] **A1923 Del: две отдельные семьи комплектующих named ordinary КП - CODE READY.** Same section two explicit direct children under distinct surviving roots, common native Resize/vector receipt/own inverse and full retained parent/sibling/peer proof; third root, cross-section, root selections and protected/linked/company refused. Core focused PASS. Actual fresh indexed schema32 GmcSqlConcur_7d610c25 named native Del/own Undo exact receipts PASS, formula/manual area/retained graph and foreign inverse. Physical WPF/two clients/cross-section/linked remain.
<a id="s01-accept-a1927"></a>

- [ ] **A1927 Сводная: mixed draft overlay использует общий точный финансовый индекс - CODE READY.** Same owner/visit/checkpoint immutable native seed reused in mixed overlay/delta, accepted prefix priority and raw source proof unchanged; exact price/qty, same rounding. Mounted controlled WPF rows2500 and10000 candidates2500/10000→2, delta_slots2, amount parity/addressed readback/stale refusal true, source/fallback safe. Actual mixed SQL/two clients separate.

<a id="s01-accept-a1928"></a>

- [ ] **A1928 Del: два явных компонента двух корней в двух самостоятельных разделах - CODE READY.** Named ordinary unsigned owner, exact displayed section order+independent retained families, existing SqlSectionOrderOriginal/Resize/receipt/own inverse; no nested/third/ambiguous section, all original native fields retained or restored. Core scoped PASS, fresh indexed schema32 GmcSqlConcur_f5ec849d real `s1_named_kp_two_sections_native_del_own_undo_exact_receipts` PASS. Physical WPF selection and linked/company/other scope separate.
<a id="s01-accept-a1930"></a>

- [ ] **A1930 КП: exact native opening projection, set-based owner/root proof - CODE READY.** Exact measured D2C5446C5927F84B (2407 chars, offsets86–4972) = SqlPlainPositionRead.EstimateOpeningProjectionSql. Owner once + same Snapshot bounded native root set TOP sentinel, global parent/stage edges exact distinct blocked IDs; other per-root guards and overflow fallback unchanged. Pretest actual 2500×25 parity old587666 reads/5283ms CPU→1517/100ms. Fresh actual GmcSqlConcur_c3dd2e3c large first757.6/ready1273.6ms, final parity 62500 native ordered cells, old586246 reads/4714ms→794/102ms. All 167668 cells of four differential modes small/large exact, journal/CT0→0; one sample per case, no poll errors. Remaining risk opening.keyed cached wide grant86416KB used3592 despite no memory wait sampled; small linked owner exact zero eligible, new10266 reads/28ms vs old507/8ms. A1940 absent owner accepted (103 reads vs prior10266 and old507), same empty shape. Fresh final GmcSqlConcur_a9a06536 large old586246 reads/4804ms→796/107ms, exact167668 native cells all four modes. Split eligible keys before wide query experiment was RED: 130168KB grant (used1864), 26204 total reads, reverted before push. Final original keyed86416KB/used3592 (same as tenth). Next materialize exact owner/tag data once and remove wide sort only if real native shape/grant proof passes. CPU and empty optimization proved, overall memory/linked latency open. 12th prebuild candidate that carried sy.name through guarded INSERT timed out SQL -2, RESOURCE_SEMAPHORE >92s, request28680KB/grantNULL, exact route opening.eligible.keys hash0x921538D400FE100F offsets12536–13774. Reverted before build/push; next only numeric key guard then separate bounded display metadata join, parity and actual memory proof required.

<a id="s01-accept-a1931"></a>

- [ ] **A1931 Linked quantity UI: одно полное literal proof вместо трёх - CODE READY.** Same checked raw FLOAT/quantity/formula JSON patch across existing UI preflight/reservation/preview; writer independent proof, same owner/row, reentrant WPF guard after callbacks, terminal/readback/Undo unchanged. Core one-bit/foreign row and controlled WPF held/reject/unknown PASS. Actual mixed A1920 two roots/own history PASS; first copied Enter85.68ms/first key61.89, plain23.39ms/next22.14, projection48.05ms after last Enter (prior178.51 in failed fixture). No claim cold/global≤50ms. Fresh actual mixed GmcSqlConcur_61a448b5: cold click20.90/routed first key65.56 (native BeginEdit40.16, insert14.75), Enter109.80/native61.42/queue40.40ms; warm first key19.60/Enter24.67. Exact 2 forward/4 own Undo/2 own Redo, journal8, no replay, complete graph restored. Nested phases, not additive. Cold UI and queue startup remain.

<a id="s01-accept-a1932"></a>

- [ ] **A1932 Материалы без группировки: reuse exact total delta - CODE READY.** Flat non-KP sort, exact current publication, local input and return from other tab use existing TryApplyExactTotalDelta, no duplicate mechanism; stale/partial/precision mismatch old fallback. Mounted controlled WPF 2500/10000 roots, presentation_rows2500/10000→0, 2 native delta rows + hidden component, exact totals true, stale/partial refused and precision fallback PASS; actual SQL/two-client separately.

<a id="s01-accept-a1933"></a>

- [ ] **A1933 Del named ordinary KP: одиночный независимый корень с exact сохранённым соседом - CODE READY.** Existing common Resize/owner/receipt/native full retained peer and own inverse, only exactly one other independent root same section; no last, children/incoming/company/linked/signed/ambiguous. Fresh actual indexed SQL GmcSqlConcur_39485fda PASS `s1_named_kp_standalone_root_native_del_own_undo_foreign_peer_refused`: stale order refused journal0, restore exact native/ID/order, foreign peer note prevents later Redo with no lost data/extra receipt. Physical WPF/two-client and other forms separately.


<a id="s01-accept-a1938"></a>

- [ ] **A1938 Ordinary КП 2500 real 30 mixed input — latency RED.** Fresh indexed GmcSqlConcur_72085c05 exact 30/30 UI, 30 durable receipts, own Undo30 restored 31×9 native/control cells, journal60; correctness accepted A1941. Enter p95/max96.09/225.98, next p95/max223.90/240.21ms, after-return p95/max20.16/205.90ms. Cold row1 qty96.1, row2 price226, row3 name next240.2, row21 dispatcher queue200.6ms despite scroll0. Fresh traced GmcSqlConcur_974c629a again 30/30 native, 30 own Undo J60; Enter p95/max36.04/86.10 and next44.38/99.08, after return15.41/22.95ms. Cold row1 UI CPU78.12, CellEnding75.50ms: commit71.04, submit67.17, numeric prep22.25, intent10.43, preview17.57, accepted capture12.10, retain6.60; nested timings, not sums. Row21 queue3.81 this run, previous spike not reproduced. Next isolate pure ordinary command + exact FIFO kickoff; no replay. Previous pre-DML fixture missing indexes refused with CT/journal4; fixed fixture only, product guard unchanged.

<a id="s01-accept-a1939"></a>

- [ ] **A1939 Addressed purchase ACK — CODE READY.** Same Snapshot stricter RenameOrderIdentity witness reused instead of separate EstimateCellIdentitySql; 2→1 by code, purchase and independent notes / own inverse; eligibility, unknown COMMIT, legal and own history unchanged. Core strict implication/single read checked. Fresh protected LINKED_ADDRESSED_PURCHASE mixed GmcSqlConcur_a31ba071 mounted manifest doc1 (fixed8/rest9); verifier refused before any edit, post-read CT0/journal0. Static trace proves correct linked route; owned process intentionally clears GMC_SMETA_STARTUP_TRACE_DIR after StartupTrace captures it, verifier incorrectly reads env afterwards. Fix test capture before startup and explicitly check document/epoch; history not run with same initial blocker. Runtime purchase/note + own Undo/query count open.

<a id="s01-accept-a1945"></a>

- [ ] **A1945 Cold direct fixed КП stage Materials — RED footer.** Fresh GmcSqlConcur_be4dd54a actual Estimate complete638.4/2196.2ms, Materials first559.4ms viewport18+4, early edit refused, footer_pending=True, full source2502, additions2480 max64, native/cursor/current true, no UI error, post-read CT0/journal0. Footer assertion refused; fixture Cov0, product штатный U+2014 for unavailable price, test expected ASCII hyphen. Next exact per-tile oracle diagnostics and fresh run, keep monetary/owner protection.


<a id="s01-accept-a1946"></a>

- [ ] **A1946 · 27.12, пять пользовательских регрессий — CODE READY (адресные сценарии; Windows/SQL отдельно).** Сводная: КП qty→Summary price той же ordinary позиции использует exact opposing-field FIFO и реальную own receipt, включая ACK во время набора; raw FLOAT совместного preview учитывает обе команды (qty 3, price 12 → 36), не только вторую. КП: открытие name/unit после собственного qty ACK больше не отменяет уже начатый SELECT; старый snapshot не публикуется поверх нового редактора/принятой операции, обязательная сверка обеих записей сохраняется. Материалы: ordinary «по КП» qty/price-серия не требует фиктивного текстового ввода для предварительного договорного итога, после ACK он остаётся до native readback, failure/unknown сбрасывают. Этап подготовки КП: общий selector и header writer работают из четырёх вкладок с точным panel/visit/owner guard. Закуп СМР: ранний preview использует тот же ValidatePlanningInput, что writer (не неподдерживаемый ValidateCellInput); одиночная ставка/суммы используют существующий preACK calculator, группа показывает ставку до фоновой подготовки, зависимые суммы — после точной проверки состава до ACK, не угадываются; общий exact CurrentPosition fast path устраняет повторные IndexOf активной строки. Проверить реальные Enter/следующий редактор/видимые суммы, смену вкладки до/после ACK, Escape, отказ/unknown, собственный Undo на ordinary/company и group в изолированном Windows/SQL. Не считать p95/≤50 мс доказанными сборкой. A1945 fixed stage footer oracle отдельно.


<a id="s01-accept-a1947"></a>

- [ ] **A1947 · 27.12 · Групповой ввод цен — частичный CODE READY, проверка WPF/SQL отдельно.** КП: общий terminal journal допускает уже классифицированные групповые формулы цены/закупа/работ; режим СМР «по позициям» требуется только для work_price. Материалы и Сводная: старый UI/selector лимит 32 для обычных числовых групп заменён штатным MaxOwnedPositions (до 10001, бюджеты транспорта и точных оригиналов сохранены); заметки/цвет/счета не расширены. Сводная «Одинаковые вместе»: bounded work_cost/work_sell для ordinary roots с разными поставщиками и доказанно отсутствующими закупками использует общий SqlCostGroupOriginal, SqlPurchasePriceKeyCommand, exact full membership/selected subset, native procurement evidence, one journal/Undo. Изменённый поставщик, добавленная закупка, факт, состав → отказ. Существующий bounded захват исходников (256) дополняется целыми same-key группами; не новый глобальный лимит. Изолированная проверка Core 9/9 (группа с двумя поставщиками и пустой закупкой, скрытый участник, пять отказов, одна команда, 33 Материалы, SQL eligibility), App Release 0 ошибок/166 warnings. Рабочая БД/ПК, старые тесты не тронуты. ОСТАЁТСЯ: все цены для групп с procurement в Материалах/Сводной, документы с организацией/связями, группы вне bounded native opening, повторный независимый групповой ввод до ACK и переключение вкладок, фактическое SQL/Undo и мгновенный показ на 2500+. КС/Итоги не должны получать запись цен, если это нарушает смысл распределения/подписи; проверить применимые штатные групповые команды отдельно. Не считать общий групповой ввод закрытым.


<a id="s01-accept-a1948"></a>

- [ ] **A1948 · 27.12 · Независимый групповой СМР (обычный KP), CODE READY, живой SQL/WPF отдельно.** По запросу владельца снята лишняя связь work_cost/work_sell с закупкой материала: p.work_* независимы от procurement.cost_price/поставщика. «Как в КП»/«Одинаковые вместе» используют прежний plain typed scope/selector без закупочных доказательств, live pre/post проверяют price/root/owner/links/own receipt; удалён добавленный в A1947 специальный same-procurement fingerprint. «По поставщикам» продолжает проверять full membership, exact supplier ID в каждой закупке и supplier identity, но не fact/source, включая факт=0. Все применимые числовые группы используют общий диапазон MaxOwnedPositions при подтверждённых исходниках. Общий work-only native reader заполняет только отсутствующие пары в том же Snapshot; old packed ordinary route остаётся. ACK использует exact native writer proof, не требует price/purchase_price родителя при закупке; после supplier/fact mutation сохраняет точные неизменившиеся пары. Изолированная проверка Core 10/10: supplier change в same допустим; факт/source не изменяет fingerprint supplier group; смена supplier membership/состав → отказ; signed/linked shape guards сохранены. App Release 0 ошибок/166 warnings; старые тесты/PC/рабочая БД не тронуты. ОСТАЁТСЯ: групповой ввод для компании/linked без полного graph-lock, все абсолютные retail/plan группы с procurement (retail не зависит от supplier/fact; plan защищать только от факта не-NULL, включая 0), независимые групповые серии до ACK и live 2500+. Не обещать живую скорость.

**Адресный аудит избыточных зависимостей (Astra, 3015fbc, read-only):**
- 01.3 — `SqlFinancialGraphCommand.CreateSummaryMarkup` сравнивает весь graph до/после; work markup нужен selected work_cost/work_sell, smr_mode и задействованные акты/этапы.
- 01.3 — `SqlNoteWriteBatchAdapter` и `SqlPlainPositionRead.SameIdentity`: прямая заметка по physical ID зависит от name/unit/catalog; разграничить group selector vs прямой текст, сохранить owner/родителя/права подписи/expected note.
- 02.1 — `EstimateView.Materials.MaterialsBurstScalarReady`: наличие SqlMaterialSupplierCreateCommand в FIFO блокирует независимую розничную цену другой позиции; проверять пересечение собственно targets/dependencies.
- 05.1 — `EstimateView.Materials.ScopedMaterialsSelection`: массовый supplier select делает K Items.Contains по N видимых строк; переиспользовать существующий visibleRows HashSet без SQL/смены состава.


<a id="s01-accept-a1949"></a>

- [ ] **A1949 · 27.12 · Первые четыре зависимости из аудита, targeted CODE READY; App Release 0 ошибок/166 warnings.** (1) Materials: одна дополнительная independent literal price/plan B после exact known first supplier A в существующей серии с C, 3 разных native IDs/scopes, разрешение на Enter, own receipts/generation, rollback, полный pending footer. Standalone first supplier из idle, группы/linked и N дальнейших восстанавливать общей admission — не закрыто. (2) Сводная: ordinary markup physical/Same/System/массовый exact selection использует один SqlPurchasePriceKeyCommand.CreateOwnedLogicalMarkup, native work_cost expectation и work_sell desired, точный групповой/terminal/no-op/own inverse. Company/link/act graph fallback пока остаётся; ускорение живого ввода отдельно. (3) direct ordinary physical cost_note может пережить чужой name/unit/catalog, проверяет свой note CAS, system/owner/parent/form/epoch, own receipt/Undo; group/linked/component labels не сняты. (4) массовый supplier select использует общий HashSet видимых строк вместо K×N Items.Contains, SQL не меняется. Дополнительно independent work ACK fallback при исчезновении legacy plain proof. Изолированная проверка Core 22/22 (10 independent work + 7 note/Undo/terminal + 5 markup/readback/no-op). Старые тесты, PC, рабочая БД не тронуты.

**Повторный аудит 69c1f63 (5 новых, source-only, живое время не измерялось):**
- P0 КП↔Материалы↔Сводная: `CrossNotesJoined` перекрывает третий независимый ввод; `CrossNoteSeries` строго pair. Обобщить существующую очередь/IndependentRootInput, retain native owner per accepted op, disjoint actual domains, ordered exact own receipts; no new pair hacks.
- P0 вход/выход КС: `HasPendingTabWrite` использует `HasScopedCloseBarrier` и `HasDetachedActTabWrite` даже для независимой записи; разделить закрытие владельца vs видимую вкладку. Отложено относительно трех основных вкладок.
- P0 КС: `HasStoredFormula` переводит даже несвязанную строку в полный graph, >96 Contract/State,Structure,Membership exclusive; использовать обратные native formula dependencies, preserve actual references, signatures/remaining volumes. Отложено.
- P1 `SqlProcurementFieldCommand` supplier reassignment Contract/Membership exclusive блокирует любую независимую цену/qty коллеги; shared supplier-membership domain у всех selectors/writers, не удалять lock лишь с одной стороны. Для общего №01 приоритет перед КС.
- P1 `SqlActPropertiesCommand` редактирование ds_no/ds_date/ds_extra без structural changes всё равно блокирует Agreement/Membership+Aggregate и все Contract/State; narrow properties-only proof и native суммы, не смешивать остальные режимы. Отложено.

**План P0 №01 (Astra 69c1f63):** существующая `IndependentRootInput.Prefix.Append` уже поддерживает до 128 независимых native roots по actual DomainScope. 1. В `ScopedCellInput` retain immutable origin RootInput и owner/cursor в момент Accepted.Add, один Prefix для burst; не собирать старые receipts из новой вкладки. 2. `CrossNotesJoined`/`CrossNoteSeries` pair-only заменить общим допуском на текущем destination native proof через существующую очередь; первый полный slice — ordinary qty/price/plan/note и ≥3, затем N distinct roots в трех вкладках. 3. Тот же proof расширить на Summary work_cost/work_sell (native work scalars, no formulas, PreparedMoneyRows), company через existing FinancialRootSeries, actual group all member IDs и supplier membership. Formulas/links только при доказанных зависимостях. 4. `AcceptedMoneyImage` общий pending projection из ordered accepted intents; terminal exact own receipt каждого, сверка touched IDs/owner/cursor, безопасный full fallback, no replay unknown. 30 последовательных разнотипных Enter через три вкладки, задержанный первый ACK и два клиента, 2500+ roots, 0 ложных блокировок. Сортированная Смета — отдельный реальный воспроизводимый сценарий внутри этого общего допуска.


<a id="s01-accept-a1950"></a>

- [ ] **A1950 · 27.12 16:55 · Живой дефект company grouping + быстрые представления, targeted CODE READY; App Release 0 ошибок/166 warnings.** DEMO-КП-2 с ООО «ДЕМО Подрядчик», 2500 позиций: Summary «Одинаковые вместе», work_cost пусто/нет ввода; причина native read `c.company_id IS NULL`, не supplier/fact. Существующий SqlPurchasePriceKeyCommand принимает work_cost/work_sell/markup через точный typed NumericOwner (фактическая организация/owner, SQL root/links/act/history/signature guards, общий group selector, actual journal/own inverse); reuse existing FinancialRootSeries work operands из того же Snapshot, missing pairs owner-aware read, no full graph lock. Компания не отдельный медленный режим; `NumericOwner` не пропускает неподтверждённые material fields/linked/signed cases. Смета: physical-root fast projection теперь settled kp/list/search/filters/sort including ByColor, strict linked/warm old guards оставлены; изменение display order не изменяет row ID/SortKey. Материалы: exact grouped/flat publication reused for КП→Материалы work/plan/price/reverse warm, без лишней сортировки. Общий immutable AcceptedRootProof привязан к document/source, не текущей вкладке; terminal actual own receipt prefix FIFO. Для company КП price/qty A→тёплые Материалы B,C,D distinct physical qty/price/plan используется existing FinancialRootSeries N и accumulated exact aggregate/parent before ACK, scope conflicts reject. Summary cross-frame N и same-group repeated input before ACK пока не закрыты; остальные компании material retail/plan и связанные shapes — общий owner-aware proof далее, не false success. Core изолировано 32/32 (22 повторных + 10 company owner/typed group/markup/Undo/terminal protected states); actual DEMO/WPF/SQL отдельно. Старые тесты, PC, рабочая БД не тронуты. Оперативная очередь 01.4.01–13, первые 10 — только быстрый ввод трёх вкладок; КС после них.


<a id="s01-accept-a1951"></a>

- [ ] **A1951 · 27.12 · №01.4.01/02/05/07/08, targeted CODE READY, живая приёмка отдельно.** Сводная: абсолютные розничная и плановая закупочная цены в точных Same/System группах, включая company, используют общий typed SqlPurchasePriceKeyCommand; retail не зависит от поставщика/факта, plan защищён от native non-NULL fact (включая 0), проверяются реальный owner, состав, protected/linked, receipt и own Undo. Локальный preview до async prepare. N непересекающихся групп WorkCost/WorkSell до предыдущего ACK через существующую очередь, включая company и сортировку, с фиксированным порядком до ACK; общая граница MaxOwnedPositions вместо искусственного 256. КП→тёплая Сводная: N независимых qty/price/plan и доказанные work rates company, общий CrossFinancialProjectionPrefix с Материалами, точный owner и accepted receipts. Открыты N material-price групп, пересекающиеся независимые поля одной позиции, переход назад/на третью вкладку при pending и supplier lock; полная сверка там, где sparse proof пока недостаточен. Изолированные Core checks 39/39, App Release 0 ошибок/166 warnings; PC, рабочая БД и старые тесты не тронуты. Реальные 2500+, скорость и два клиента не приняты. Очередь 10+3 сохраняется, КС после первых десяти.


<a id="s01-accept-a1952"></a>

- [ ] **A1952 · 27.12 · №01.4.02/04/05/07/08, targeted CODE READY, живая приёмка отдельно.** Обобщена прежняя SummaryGroupWorkQueue: N непересекающихся Same/System групп m_uprice,m_ucost,w_ucost,w_usell, ordinary/company exact owner, full hidden membership, formula/value receipts, own Undo; retail без NoProcurement, plan guard только fact, exact fresh parent map или существующий typed native readback, group-only keys не становятся КП originals. Preview ставки сразу, суммы/формулы общим калькулятором, order frozen до ACK; mixed group terminal full authority. Для принятого КП→cost N prefix writer ownership sealed от активной вкладки: возврат/третья warm вкладка не отменяет принятые B/C/D, неподготовленный экран пока закрыт существующим cover до достоверной сверки. Одиночная ordinary окраска physical A→qty/price B использует existing FIFO, exact unsigned color receipt после журнала, own Undo; company путь окраски всё ещё separate palette (NoteOwner / EstimateScalarOnly), не переносить через NULL owner. Наценка СМР поставщика готовится фоном общей командой из ячейки/ПКМ, entered % preview сразу, но следующий standalone input пока ждёт свой ticket. 44/44 изолированных Core checks; App Release: 0 ошибок/149 warnings. Старые тесты, PC, рабочая БД не тронуты. Открыты №01.4.01–10: actual company color→B, exact full prefix на third/return + новый ввод, пересечение независимых fields, supplier grouping/physical multi-clear (не расширять без exact selector), сортировка Материалов в pending не должна синхронно строить весь view. Supplier SQL lock: unpartitioned Contract/Membership exclusive у supplier writer; old v2 readers используют shared, не знают новый partition; сохранить до совместимого native range proof или согласованной миграции. Приёмка: supplier A/price B двух клиентов не ждут; Same/System membership не зависит от supplier, retail независима, plan защищён от fact; Supplier/SupplierSame изменение membership внутри/из группы обязано конфликтовать. КС 01.4.11–13 после основных.


<a id="s01-accept-a1953"></a>

- [ ] **A1953 · 27.12 · №01.4.04/05/06, targeted CODE READY, живая приёмка отдельно.** Actual unsigned company physical A-цвет→distinct B qty/price uses expanded NoteOwner + existing FinancialRootSeries exact typed singleton color receipt, no NULL owner, full terminal native read (colour absent from sparse image), own Undo. Same/System group: independent work_cost/work_sell + one absolute material field share exact same cohort (full selector evidence, physical IDs, independent domain scopes, ordered receipt per (id,field)); joint preview and dependent money common calculator; two material fields share native formulas map, same-field repetition remains true previous-input dependency. First warm КП→Материалы/Сводная A/B/C→КП return reuses full immutable accepted parent witness, borrowed physical row previews and existing section/footer sums, D/E distinct allowed same FIFO; no confusion of internal СМР with contractual work_price. Control review found source owner could reject D after A→warm cost→КП without B/C; corrected sealed ReturnedWriterParent boundary with full actual prefix proof. On refuse or unknown retire borrowed previews and authoritative read; no retry unknown COMMIT. Third/repeat tab move without exact parent, уход из company color+numeric pending (PassiveFinancialWriterCurrent excludes HasFinancialRootNotes; нужен exact color-aware passive owner), grouped/linked palette, multi-group Materials/supplier pending, supplier lock v2 remain guarded. Core 54/54 isolated checks; App Release: 0 ошибок/149 warnings (после контрольной правки). No old tests, PC or working DB touched. Live 2500+, colour/sort/group and 2 clients pending; КС only after first 10 criteria.

<a id="s01-accept-a1954"></a>

- [ ] **A1954 · 27.12 · №01.4.03–10, targeted code, живая приёмка отдельно.** Stable physical Summary (name/document order, search/system without missing-price) uses exact prepared full-data AmountSnapshot index and existing FinancialRoot FIFO; filtered group amounts not used as contract totals. Materials exact Same independent disjoint groups (ordinary/company actual NumericOwner, no fact, native procurement, components or conflicting formulas) share CostGroupLane, native group writer, ordered positive receipts and complete ReadSummaryGroupReceipts (full parent verification, no Summary UI lease for Materials). Control caught missing Materials receipt proof; reused native strict proof, no relaxed verification or lost own Undo. Contiguous ordinary Materials literal qty repeat chains projected value to real predecessor ACK + native CAS, retains all actual receipts, existing money renderer folded head→tail and exact no-op original totals; control corrected ACK footer proof. Deferred sorting remembers latest choice during typed pending and applies only after exact authoritative same-owner read, existing detached worker; does not yet sort pending rows instantly. Physical actual company color-only / color+distinct qty/price permits tab switch without cancelling accepted source FIFO; cover stays read-only until exact parent terminal, no unsupported target numeric/color claim. Existing recovery/unknown COMMIT and linked/signed protections intact. Independent Core harness 10/10 (same exact repeat, third repeat, reject stale/nonadjacent/wrong ID/system/session/fixture/epoch/field); no SQL. App Release Windows-target cross build 0 errors, 155 warnings after controls. Old tests, PC and working DB untouched. Remaining live Windows 2500+/2-client latency, pending sort, third/return with mixed prefix, cover next input, broader field/group/supplier and KS after primary.

<a id="s01-accept-a1955"></a>

- [ ] **A1955 · 27.12 · №01.4.02/06/08/10, live regression fix candidate, acceptance open.** Owner screenshots DEMO-КП-2, company ООО ДЕМО Подрядчик, 2500, Same grouping: several past SМР sell and purchase edits remain raw TextBox + blue IsEditing border after next row reached, permanently uneditable. Source path: duplicate CellEditEnding after admitted editor context retired, native idle row/readback watchdog only closes failed burst, old prior editing containers invisible to CurrentCell-only check. Shared GridEditInteraction tracks actual mounted editor generation; exact accepted current editor can complete native WPF without second enqueue, accepted noncurrent OneWay/OneTime orphan retired only after native idle; unknown/new/unsubmitted editor never auto-confirmed. Summary remembers exact originating editor and raw, marks reservation before notification or status, retains previous unsubmitted draft in recovery with original IDs, no new editor released by old event. Successful cost readback uses exact owner/session/actual terminal receipt and accepted-editor proof. Full group membership/operands validated once on existing worker; UI checks same immutable prepared command and existing ordered receipts. Same group money publication uses exact mounted edited slots + footer if every worker label has a matching exact row, otherwise old fallback. Control narrowed tracker to scoped typed Summary (supplier and other tabs not opted into unfinished lifecycle), and resolves only exact saved-to-recovery raw without pretending SQL confirmed. No new SQL/protocol, no DB, no repo test reads or run. 8/8 source guards checked (not native WPF execution). App Release Windows-target cross build 0 errors, 155 warnings after controls. Confirm 30 consecutive edits on 2500, work buy and sell, current/old rows, persistent editor closed, formatted value and dependent sums, native own Undo, two clients, latency p95 <=50ms before ACK; live not run here.

<a id="s01-accept-a1956"></a>

- [ ] **A1956 · 27.12 · №01.4.02/05/06/08/10, live unsent grouped input + bounded safe retry.** Owner after A1955 confirms better but one raw purchase SМР 123 permanently stuck, previous amount retained 26199, old rate 213 x qty123. Source: new group editor opens during previous GroupLane.Running; prior terminal ACK sets Running=false, readback waits existing TextBox, commit admission requires Running, no progress. Shared CostGroupLaneAvailable/CompleteIdleCostGroupLane admits next exact disjoint group only if complete actual own ordered receipts and same published owner/session/native scope, no active reload/unresolved/failure/pending. Existing StartCellBurst retains prior Accepted/Next/terminal receipts. Valid literal refused at exact idle terminal can retain original IDs/raw in recovery and resolve that editor; never replay against newer original. Shared EditorOrigins and accepted native handoff in Summary/Materials; exact Materials group reservation callback before preview; direct ordinary/company physical qty/price КП stamps only actual append/reservation, same exact editor generation and raw, recovery exact session/nonce/connection/contract. Accepted noncurrent explicit TwoWay native number (KP) may retire only after idle, no LostFocus text. No expanded field/group/linked authorization. User reports ordinary fields working well; avoid regressions. Safe retry: one additional _execute under same original FIFO reservation/opId/CAS only coherent Rejected SqlException 1205 after executor proof (locked prior absence, rollback confirmed, no COMMIT), whitelisted ordinary numeric, independent group numeric, exact notes and addressed company types; not Unconfirmed/timeout/conflict/fence/structural. No delay in normal path, policy observes one final result. 15/15 isolated fake _execute harness from actual dispatch source: normal only once, verified 1205 max twice, unknown/timeout/conflict/invalid/fence/non-SQL1205/structural/wide graph once; same ref/gate/Observe once. No repository old tests/PC or DB. App Release Windows-target cross build 0 errors, 174 warnings; 6/6 source guards checked. Live repeat fast buy/sell on 2500 same grouping, including ACK during active new editor, test two clients/own Undo; no release.

<a id="s01-accept-a1957"></a>

- [ ] **A1957 · 27.12 · №01.4.02/03/06/08/10, targeted group control and CPU.** Source-proven nonempty search→another nonempty search while exact Same/System group rate editor open: grouped rate did not freeze filter epoch, deferred projection and CellEditEnding could wait each other. Capture actual group selector version; existing exact old raw recovery only, no SQL replay. Shared cost group prepares conflict scope check on existing Task.Run after earlier prepares, freeze immutable actual accepted prefix; recheck same refs/count/order and full membership before publishing prepared result / domain reservation. Same native conflicts, no weakened owner, receipt, signature or Undo. Exact indexed completion matches reservation/receipt without redundant full reservation search. Exact group monetary drafts rely on existing native group prefix and avoid redundant generic PendingRootMoneySeries; other routes unchanged. No old repo tests/PC/DB. App Release Windows-target cross build 0 errors, 174 warnings; 5/5 static guards checked. Live 2500+ repeated work buy/sell and search change, two client acceptance open.

<a id="s01-accept-a1958"></a>

- [ ] **A1958 · 27.12 · №01.4.07/11/12/13, targeted KS and live materials supplier.** User confirms no SМР hangs in observed live test 18:37, ordinary good; requested KS then TODO. KS: exact accepted plain physical estimate note FIFO → existing covered KS/return without pin, native act binder only after authoritative parent completed, no old-floor write/export; concurrent KS write and numeric/linked nav still separate. Common native editor handoff direct quantity in Acts RegisterActCell, shared exact EditorOrigins generation, duplicate WPF finish no second enqueue, stale old draft recovery only exact origin, not new editor, no extra/overrun/linked formula fallback. Ordinary unsigned main act unrelated formula path: native selected own formula empty, global NULL guard, same-act bounded reverse candidate query/parser from extra deletion under existing shared graph fence, before/after DML/journal and inverse, exact nondependency; actual reverse/positional/special/linked keeps full graph. Ordinary DS ds_no/ds_extra-only exact unchanged date/period/link, own Act.State and Field plus shared agreement fences, byte CAS narrow update via common ApplyDraftFields, no cascade FK, supported protocol guard; own native amount/lines/header/storage absence pre/post. Special/adjusted/group/initial/order/opening/deduction/date unchanged broad route. Materials screenshot 18:38–41, actual company 2500, view Как в КП: upper existing assigned 123 selection menu has assign/clear/color, lower blanks lack assign/color. Color selection crossing decorative header no longer silently expands whole system; exact explicit rows and raw scope fence. First supplier company singleton via existing typed NativeSql + receipt/Undo, multiple exact vacant physical roots allowed in all presentation modes; old mixed company (existing procurement NULL supplier + absent) and full merged company group unsupported by existing adapter; not solved by enabling menu. Preserve actual fact/catalog/owner/physical guards, no false claim of live fix. No old tests/PC/DB, no release. App Release Windows-target cross build 0 errors, 174 warnings; source control reviewed. Live KS and supplier variants acceptance open.

<a id="s01-accept-a1959"></a>

- [ ] **A1959 · 27.12 · №01.4.07 and 05.1, targeted company supplier + proven duplicate reads.** Actual ordinary company mixed supplier selection in Materials Как в КП: explicit independent physical roots with existing procurement (including NULL supplier) and absent procurement now use existing atomic AssignSummaryMixed. Same native positive company/contract/object/epoch/form/lock/selected IDs, exact captured catalog including native SQL NULL from existing resultset (no markup dependency), existing supplier/fact/source/invoice/plan/name/unit witnesses. UPDATE suppliers only, INSERT missing only, actual directory ID/known or exact forward new-name, final known terminal generated IDs, one receipt/own Undo/Redo (only untouched own created). Existing full authoritative company readback fallback, no false partial sparse. Actual merged/supplier-dependent group cases remain. Three specific unification audit reads: after same-Snapshot actual native owner choose company work reader OR existing ordinary NULL reader; no guaranteed empty NULL-company SELECT for actual company 2500 roots (max chunks 20→10, 256 batch), supplier special groups unchanged. First Summary→Totals exact positive company no native linked/acts/other, same owner/terms/canonical native snapshot, use existing packed opening metadata query, ReadTotalsMetadata 1→0 when unchanged, CompleteOwnedTotals writer independent. Completed clean Materials prewarm exact company same native owner and completed cursor/terms, return whole original packet once, preserve palette/guards, else existing read. No new SQL or changed financial arithmetic. Source control checked mixed supplier receipt/Undo, no proven P0. No old tests/PC/DB. App Release Windows-target cross build 0 errors, 174 warnings; source control reviewed. Live selection from 18:38, company, colored/sorted physical and group forms separately; SQL query counts measured live separately.

<a id="s01-accept-a1960"></a>

- [ ] **A1960 · 27.12 · №01.4.07 / 04.1.1 / CTX-044.** Actual company Materials Same selected complete group(s), all vacant or mixed existing/absent procurement, reuse existing CreateBatch / AssignSummaryMixed and SqlCostGroupOriginal.FromOwnedMaterialSupplierGroups exact normalized keys/full hidden physical members captured, native ownership/catalog/facts, membership checked before/after DML and receipt; same undo/redo. Explicit literal+group or supplier-dependent group population transition remains constrained; no changes to working kp direct route. Context menu opening: Materials reuse exact selected Rows for IDs/color/markup/readiness instead of several traversals, lazily create top bySystem lookup only on actual header, retain fresh supplier/palette/column/click native guards. Summary reuse markup ready; KP large selection membership check existing MissingReferences instead of repeated linear search. Actual WPF 2500+ p50/p95 not measured. MASTER_TODO explicit N/A BAR-05/06/15 moved to existing MASTER_DONE, verbatim statuses/links; all combined rows unchanged, no new DONE. Combined 420 = 417 applicable + 3 N/A, 307 DONE, 110 open (71 Code Ready + 39 other); not S-01 count. No old tests/PC/DB. App Release Windows-target cross build 0 errors, 174 warnings; source control reviewed. Live supplier same/physical/colored/sorted/search and actual context menu separately.

<a id="s01-accept-a1962"></a>

- [ ] **A1962 · 27.12 · №01.4.07 / CTX-020.01 / DEMO-05.01.** Live screenshot 19:13 of Materials Как в КП company 2500 System П1 rows around 10–20: two «Монтаж вентиляционной системы» and two blank names, no header inside range. Work name classifier made entire supplier selection not admitted; owner explicitly selected assignment to montage too, said name must not affect supplier. Exact supplier-only projection: existing native Work procurement via Supplier-only mask, absent Work through existing capture, ordinary/company physical IDs and native owner, complete Same group proof, same CreateBatch/AssignSummaryMixed/reassign, exact receipt/Undo/Redo. No new invoice/markup/price authority, no change to Work classification, qty, work/client/plan/fact arithmetic; native supplier_id mutation or virgin procurement INSERT default fact NULL, guard actual old supplier/owner, protected linked/stages/area/component remain. Color Work on company physical roots through existing ReadSchema32EstimateColors/CreateEstimateColor, exact native owner and color, ordinary material-only fallback if optional expanded projection unavailable. Existing CTX-020.01 unlock: async stale review now reports not sent on same visible owner; no SQL/peer poll changes. DEMO-05.01 seven active Excel/PDF/attachment dialogs use existing isolated folder policy right before ShowDialog, office no-op; deferred modules untouched. No old tests/PC/DB. App Release Windows-target cross build 0 errors, 174 warnings; source control reviewed. Live exact rectangle and color grouped/sorted separately.

<a id="s01-accept-a1963"></a>

- [ ] **A1963 · 27.12 · №01.4.08 / 02.2 / 02.5 / штатные команды.** Live: в Итогах остаётся старый синий редактор «Расходные материалы» при переходе к другой статье; под деревом навигации появляется штатная надпись ожидания. Reuse shared `EditorOrigins<T>`, exact accepted handoff (reservation before local publish), typed contract `SqlTotalsArticleCommand` confirmed-idle watchdog and exact raw recovery when old editor retires; actual ordinary company single-expense route included, no wider FIFO authority or replay. MainWindow common refusal: no ordinary pending banner, trace actual gate; genuine unsubmitted Enter/Esc and recovery stay. Do not auto-navigate after owner/cursor advances; still require settled native owner. Verify several consecutive article edits, row/tab/document navigation, exact SQL confirmation and absence of stale editor/banner, actual refusal/unknown separately. Summary first opening: the same complete native `PreparedSummaryProjection.Result.AmountSnapshot` supplies tiles before native edit witnesses/tail, same owner/options/checkpoint, rollback held display on cancellation; no extra SQL or new arithmetic. КП multi-select: browse catalogue read-only; single-anchor insertion remains separate; add system/subsection/copy system only when all selected rows belong to one physical system via existing selection/receipt. Indent needs one row and native same-parent writer. Actions: specification comparison switches to estimate tab and rechecks, system SMR transfer readiness refreshes after actual readback finally. Remaining true blockers: linked/signed/complex graph, multi-anchor mutation and other unimplemented writers unchanged. Product +392/−128; `git diff --check` passes, App Release 0 errors/174 warnings. No existing tests read/run/changed; no live Windows/SQL acceptance; working DB/release/version untouched. S-01 still 6 parent tasks, 28 numbered leaves and 13 operational criteria; no whole closed step claimed.

<a id="s01-accept-a1964"></a>

- [ ] **A1964 · 27.12 · №01.5 · Сводная КП с организацией, Enter после названия и единицы — CODE READY, приёмка открыта.** На изолированной копии КП27 до правки числовая проверка отклоняла оба текстовых редактора. После 7 квитанций первая строка 11836 продолжала редактироваться, сверка не стартовала за 60 с. Теперь только числовые поля проверяют предыдущее расчётное значение. Для текста сохраняются проверки исходной строки, владельца и общей очереди. Сборка App.Checks Release без ошибок. Фоновый WPF, --runtime-input-burst-check с GMC_INPUT_SUMMARY_IDENTITY_ONLY=1, без трассировки: имя → единица → количество → закупка → цена на разных строках, SQL 5/5, сверка 3,66 с. Лимит 50 мс превышен (Enter 67,1 мс, следующий редактор 76,4 мс). Исходная серия 3×30 без таймаута: Смета 25, Материалы 8, Сводная 16 вводов, SQL 25/8/14 подтверждены, две наценки не проверены. Оба прогона RED по совокупным критериям. Остались отказы ввода, открытие 16,46 с и Материалы 12,86 с. Физический ввод, два клиента, XE, Undo и выпуск не проверялись.

<a id="s01-accept-a1965"></a>

- [ ] **A1965 · 27.12 · Excel КП, расценки, открытие остатка; live отдельно.** Screenshot positions 81–85: ordinary/client/internal and positional XLSX name rows previously calculated by length/50 or /70 with artificial 94.5/75 pt max; one existing KS `DescriptionRowHeight` after final font/style and actual column width, minima 19/23/24, Excel max 409.5. Identical restored patch hash e6486b3; prior 18 actual ClosedXML cells/roundtrip PASS, short multiline 19→37.75pt, long FKS 47.25→88pt; physical Excel separately. QA copied database КП13: registry lacks `fixture32_kp_rate_transfer`, toolbar active but click no-op, Actions disabled. Both now share existing admission and command requery, disabled tooltip explains missing adapter; no new SQL/authority. Optional runtime extension not installed by standard registry, no safe existing enable CLI; own receipt inverse exists but missing history whitelist and pending recovery needs review, therefore no promotion until exact Undo/Redo, isolated conflict/unknown tests and approved native installation; variant/area/empty trash are separate optional capabilities, Summary SMR transfer is standard. QA КП27 (2323 positions) opening 16.46s/Materials 12.86s after A1964; КП13 (2698) 2.25s on installed older version, no same-SHA comparison yet. Actual StageRest initial Snapshot only skips two guaranteed-empty `stage_rest=0` capability probes; no pending/readback/Undo/display or ordinary change; trace `estimate_open_native_rest_financial_probes_skipped`. Need actual StageRest/StageOf/MoneyFromStages, `estimate_sql_batch`, `estimate_worker_dto_projection`, `estimate_open_native_after_dto`, `...financial_graph`, `...historical_basis`, `estimate_opening_native_read_complete`, `estimate_initial_viewport_first_render` same SHA; name alone not proof. Independent Codex 055323c owns Materials/Summary input, its red overall acceptance remains. Product +93/−15; App Release 0 errors/174 warnings; `git diff --check` clean. No DB, PC, existing test edits/runs, version or release. Six S‑01 parent, 28 numbered leaves and 13 operational criteria remain; no whole closure claimed.

<a id="s01-accept-a1966"></a>

- [ ] **A1966 · 27.12 · Перенос расценок: own history и явно адресованная подготовка Pilot.** Existing `SqlServerRateTransfer.OwnedCommand.CreateInverse` previously unreachable because history whitelist cleared stacks. Shared conditional inverse proof after each confirmed forward/Undo/Redo; exact native target contract witness, session/epoch/owner/current cursor and own top step checked; existing target readback includes supplier-touch receipt slot even after journal-only confirmation. Missing-receipt optional admission fence uses existing helper, no unknown replay. Explicit `--enable-rate-transfer <approved target json> <deployment> <epoch>` in existing RuntimeSetup: exact local `GmcSmetaPilot_*`, non-Cutover, Windows admin/TLS/DB GUID; verified backup, idle/exclusive protocol lock, exact existing manifest, full purchase range superset + exact generated identity slot, one missing adapter row only, verify manifest before commit, no DDL/repair/implicit enabled row/auto-start. Uncertain commit prints inspection guidance; default RuntimeInstallKinds unchanged. Metadata ready is not runtime startup or operation acceptance. Verify actual type work/sale/purchase including retained fact/supplier switch, confirmed exact SQL, own Undo/Redo, second client conflict and unknown journal-only; only then consider standard install promotion. QA manual creation paths audited without edit: «Новое КП» → object picker if no active object → «Добавить документ» → «Создать»; «Новый договор» creates object card, legal agreement separately; automation expected a different window, actual failure not proven. Product/admin +55/−16, `git diff --check` passes, App Release 0 errors/174 warnings; RuntimeSetup Release 0 errors/1 warning. No existing tests/DB/PC, release or version changed; no new whole closure. Pass4: actual WPF price-only preview при полном отсутствии procurement PASS, confirmation oracle U+002D вместо U+2014, J0/без изменений; новая попытка только на fresh fixture.

<a id="s01-accept-a1967"></a>

- [ ] **A1967 · 27.12 · м², пустые КП/ДС, optional activation.** Reopened durable area expansion previously guaranteed self-refusal: common FIFO increments pendingWrites before admission callback still checked `ScopedEstimateReady`. Keep idle pre/post confirmation, split one reusable exact current reopened owner predicate for post-own-reservation; same publication, selected summary, own/peer/partial sibling proof, protected journal and Undo. Explicit Pilot admin `--enable-area-by-system` reuses exact generated slot + native reference/index/FK proof, verified backup/epoch/GUID/idle/exclusive lock and unknown inspection. Whole creation separately remains checked by existing `SupportsWholeCreation`; no unnecessary block of by-system mode; default registry unchanged. Both empty KP/DS menu routes use same exact Capture before enabling and one-shot reviewed native command on click, selection/page/server/connection/cursor/parent checks; no duplicate weak probe + capture, existing write/payload/receipt/restore unchanged. Nonempty/system/linked/signed/stage/rest stays excluded. Empty-KP admin activation remains open pending exact mixed native leading seek proof including `meta.key` (existing bigint-only range helper insufficient), generated slot and admitted inverse. Copy KP variant audit: prior typed forward + exact generated map exists but no explicit opt-in route; full-tree own inverse proof required, not promote default automatically. Product/admin +72/−49; `git diff --check` passes, App Release 0 errors/174 warnings; RuntimeSetup Release 0 errors/1 warning. No existing tests/DB/PC, version or release. Actual isolated acceptance remains separate; no whole S-01 closure.

<a id="s01-accept-a1968"></a>

- [ ] **A1968 · 27.12 · Пустая корзина и собственная отмена копии КП.** Explicit existing local Pilot upgrade `--enable-empty-kp-trash` requires exact already enabled typed restore, protected generated receipt slot, existing SafeIncomingSchemaPredicate and native leading-key proof (only 9 RelatedKeys incl four lifecycle, unique contract/object BIGINT IDs, unique native meta.key NVARCHAR >=128 bytes). Shared typed range proof extracted from rate writer; original and new rate SQL byte-identical (1398 bytes, SHA256 cb9eefc17dd276dcc539c0dc9c6aed2436e99ba600265eed1522d1a988d307cc; purchase variant unchanged). No DDL/repair/default registry; verified backup/GUID/epoch/idle/exclusive and unknown inspect. Actual empty/signed/linked/stage guards still native. Copy Undo: full schema always rejected required GUID letter tables although system-only accepted exact reviewed hashes; now permit only same five exact native shapes (no PTO/unknown extra tables), full metadata visibility and native owner/range/FK proof. Exact existing TrashDependencyScope.MatchesPayload checks all current/history letter rows before removing own mapped graph and after journal, stable native PK ordered READCOMMITTEDLOCK only under exclusive target Contract.Identity; known typed Draft has shared same immutable owner since 6cf4f48a, legacy writes fenced and admin exclusive protocol, no range-wide locks until commit. Malformed/duplicate/invalid/target reference refuses atomically, no external archive mutation. Existing trash callers retain same HOLDLOCK behavior; other deletion modes unchanged. Actual copy forward optional admission still separate. Product/admin +164/−56, `git diff --check` passes, App Release 0 errors/174 warnings; RuntimeSetup Release 0 errors/1 warning. No existing tests/DB/PC, no version/release. Isolated live proof of copy, letter dependency, exact own Undo and empty trash restoration remains; no whole S-01 closure.

<a id="s01-accept-a1969"></a>

- [ ] **A1969 · 27.12 · Вариант КП: explicit Pilot opt-in, все четыре optional activation paths prepared.** `--enable-kp-copy <approved target json> <deployment> <epoch>` uses existing local admin backup, exact GUID/epoch/manifest/idle/exclusive protocol barrier and existing generated receipt slot; one missing adapter row only, no DDL/repair/default registry. Shared typed leading-range probe covers only 12 actual forward physical keys (contracts.id/object_id/base_contract_id/stage_of; objects.id; companies.id; systems.id/contract_id; positions.id/system_id; agreement_migration_links.document_id; meta.key native text). Reuse full existing own-Undo schema eligibility as separate admin output `UndoSchemaVerifiedBeforeCommit` (forward metadata can be admitted if destructive schema cannot be proven; existing UI shows no Undo explicitly and actual inverse rechecks native receipt map/digest/dependencies). Unknown COMMIT prints backup and inspect; no blind retry; metadata not startup/actual transfer. All four prior optional operations now have explicit Pilot path: rate, area, empty standalone KP trash and copy. On approved isolated copy only: fresh app+setup SHA, inspect exact target, status, run only actual reviewed opt-in commands, explicit missing-index refusal (existing reviewed range preparation separately), verify current installed runtime startup, real positive+negative operations and own Undo/restore with SQL receipts and two clients; no default/office enable or release until live proof. Product/admin +62/−4, `git diff --check` and 4/4 source checks of CLI parse/dispatch/output wiring pass; App Release 0 errors/174 warnings; RuntimeSetup Release 0 errors/1 warning. No existing tests/DB/PC, version or release. No whole S-01 closure; user Codex independently investigates input and timing.

<a id="s01-accept-a1972"></a>
- [ ] **A1972 · 06.1 · Корзина.** Старый sys, одна семья на систему: forensic 1424/1424 native полей, J2. Pass4 e97faacde: свежие WPF/SQL sys_rect и две sys-группы в одном разделе PASS exit0, по J2, 48/53 позиций, 1/6 групп, 20 разделов, точный remap m2_sys, обе последовательности partial rank. Осталось all_rect.

<a id="s01-accept-a1976"></a>
- [ ] **A1976 · P2/R46.02 · Excel закупок.** Заполнить пустые статус заявки/заказа/оплаты и номер счёта в одной операции; обе величины в подтверждении, existing paired writer/receipt/Undo, ручные и складские поля защищены. Core и controlled WPF PASS; живой native Save/Undo/Redo на fresh fixture отдельно. Pass4: проверка остановилась до окна на NULL пустого JSON, J0, реквизиты целы; свежий стенд и test-only оракул в следующем проходе.
<a id="s01-accept-a1977"></a>
- [ ] **A1977 · P2/R34 · Ведомость.** Удаление подтверждённого черновика сверяет exact состав/qty/note/owner до и в DELETE OUTPUT, неизвестную запись не повторяет; известный отказ снимает ожидание. Core PASS; native WPF/SQL с конкурирующим изменением и отказом отдельно. Pass4: native stale DELETE OUTPUT rejection J0 и все строки сохранены; положительный WPF до подтверждения RED (test-only детектор ожидал Win32 вместо StyledMessageBox), новой записи нет.

Общая сборка 2c1f738dd: 0 ошибок/614 предупреждений; 559 PASS, 2 исходных FAIL (оба текстовых asserts воспроизведены на прежнем main; исходники relevant unchanged), 0 SKIP; прежние 6 FAIL устранены, controlled WPF закупок PASS.

<a id="s01-accept-a1980"></a>
- [ ] **A1980 · R49 · Приказы.** «Сформировать» реагирует на выбор шаблонов; повторный выпуск использует текущего сотрудника/реквизиты через существующий writer. Native последовательная регистрация 28 проверок PASS; controlled actual WPF Toggle/Make/выбор сотрудника и Word PASS. Интегрированная WPF+Word+SQL приёмка отдельно.
<a id="s01-accept-a1981"></a>
- [ ] **A1981 · P2.6 · Убрать из ведомости.** Обычный непроведённый черновик до 256 строк, выбор 1–64; один typed receipt, exact native survivors/absence, no movement, existing confirmation/readback. Явный локальный opt-in --enable-shipment-draft-remove, штатная default установка неизменна. Core PASS; fresh isolated SQL/WPF с включением адаптера отдельно. AddRows/склад/количество/фиксация остаются отключены. Pass4: stale refusal J0, all native unchanged; live positive RED до подтверждения (test-only детектор ожидал Win32 вместо StyledMessageBox), новый отдельный стенд нужен.

<a id="s01-accept-a1982"></a>
- [ ] **A1982 — R43.02 — Сотрудники.** Штатные кнопка и ПКМ «Не работает/Снова работает», прежний typed active writer/очередь/receipt/own Undo; отдельный Person exact identity. Opt-in `--enable-person-active` на свежем тестовом стенде READY/J0. Core PASS; actual Save/Undo/Redo после общей сборки runner; default без включения.

<a id="s01-accept-a1983"></a>
- [ ] **A1983 — R45.03/04 — Повторная спецификация.** Точная исходная строка с неизменными локальными формулами сохраняется при добавлении новых строк; независимые изменения количества идут тем же атомарным пакетом. Existing exact digest/receipt/Undo, zero new SELECT; stale/external/formula drift отказ. Core PASS; живой Excel отдельно.

<a id="s01-accept-a1984"></a>
- [ ] **A1984 — S2-03/05.1 — Итоги.** При отказе retired company summary header повторно используем уже точный direct native original в том же Snapshot только по совпадающему owner/kind/form/company/epoch, исключая один повторный SQL-read. Независимые legal/display guards сохраняются. Core PASS; native differential и скорость отдельно.
