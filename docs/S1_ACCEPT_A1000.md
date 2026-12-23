# S-01 / CODE READY - A1000+

[S1_ACCEPTANCE](S1_ACCEPTANCE.md) | [S1_START](S1_START.md)

<a id="s01-accept-a1000"></a>

- [ ] **№A1000 Настоящий первый экран КП вместо отдельного предпросмотра (№13) - CODE READY, live acceptance NOT RUN.** Cold ordinary standalone КП: проверенные настоящие строки по фактической высоте +4, затем по 64 в том же EstimateGrid/BatchRows через общий BindOpeningRows. Убирается второй DataGrid и клоны колонок, row index переиспользует неизменяемые объекты префикса, владелец/cursor/visit/folds/HistoryLost контролируются. Selection/scroll сохраняются; запись и shortcuts закрыты до штатного подтверждения. Проверка 2601 строк; SQL/WPF тайминг отдельно.

<a id="s01-accept-a1001"></a>

- [ ] **№A1001 Одна native-карта членства корней Материалов (№17.2) - CODE READY, live acceptance NOT RUN.** ReadScopedMaterialsMarkup переиспользует native FullRootMembership и точную проверку отображённых корней; нет второго sort/ToArray. Порядок произвольный, дубликат/лишний/утраченный ID отказывают в наценке, не таблице. 10001 корень — максимум 1256 байт временной stack-разметки; без изменений SQL/epoch/digest/guards.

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

<a id="s01-accept-a1007"></a>

- [ ] **№A1007 Одна полная проекция финансового графа вместо двух (№17.2) - CODE READY, live acceptance NOT RUN.** Четыре действующих фабрики (inline, группы/очистка, price-like, bulk markup) используют Project→PlanMoney→применение подготовленного плана до публикации. В трёх фабриках 2→1 полных проекции даже без этапов; для linked refresh CreateCellsCore 2→1, без refresh было/осталось 1. Те же direct/linked/act, raw NULL/0, systems, fingerprint и receipt-состав; SQL и отдельные VerifyLinkedPriceMoney/signed/foreign/Undo guards сохранены.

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

<a id="s01-accept-a1013"></a>

- [ ] **№A1013 Одна материализация сумм этапов по владельцу и системе (№17.2) - CODE READY, live acceptance NOT RUN.** 10 000 позиций и 32 этапа: распределение position.system_id 330 000→10 000 обращений, отдельный native-СМР проход сохранён. Systems: одни строки суммируются 32→1, через прежний StageSystemMoneyPolicy; ID-order сохранён. SQL, witness/receipt/rules, NULL/negative и раздельные decimal/округления неизменны.

<a id="s01-accept-a1014"></a>

- [ ] **№A1014 Независимый первый факт по счёту после скидки с фиксированной СМР (№11/16) - CODE READY, live acceptance NOT RUN.** Forward fixed-SMR КП → тёплые Материалы → первый положительный Факт по счёту другой неизменённой ordinary корневой позиции с существующей закупкой. Две настоящие FIFO ticket и отдельные собственные Undo. Exact native plan/qty/price+procurement ID/NULL/field, disjoint scopes; старые Prepare/ApplyAndRecord/ReadRequestReceiptValues, MaterialMoneyBatch/ProjectMaterialsAggregate и collector. Общий граф+факт для видимых сумм, оба native readback в одной Snapshot. Отказ/unknown без replay. PLAN не независим (входит в financial_graph), остаётся запрещён.

<a id="s01-accept-a1015"></a>

- [ ] **№A1015 Точечная сверка собственного Undo/Redo клиентских ПНР и транспорта (№14) - CODE READY, live acceptance NOT RUN.** Одна собственная обратная/повторная запись из видимых Итогов ordinary unsigned standalone sum КП использует существующие TryReadOwnArticle→ProjectPublication и PublishScopedTotals без двух полных чтений. Точный history-top, исходные snapshot/native owner/cursor и nonce, собственная прямая квитанция, полный журнал без peer и raw postimage обязательны. Unknown/несовпадение или иной сложный граф — прежний полный путь.

<a id="s01-accept-a1016"></a>

- [ ] **№A1016 Ctrl+V нескольких полных формульных семейств в существующий раздел (№15) - CODE READY, live acceptance NOT RUN.** Несколько complete native families одного Ctrl+C, в том числе из разных исходных разделов; локальные формулы прямых детей. Один существующий batch/receipt/Undo/Redo, per-family actual source IDs+ordinal и generated target indices связаны в intent. При том же документе заново сверяются родственные связи и native значения. Чужой снимок, устаревшие/перекрывающиеся семейства, межстрочные ссылки и перестановка детей отклоняются. Старые формат/route без изменений; multi Ctrl+D остаётся.

<a id="s01-accept-a1017"></a>

- [ ] **№A1017 Недостающие ключи каталога при повторном импорте новых разделов (№03) - CODE READY, live acceptance NOT RUN.** Целые новые разделы, ordinary root и прямые компоненты; отсутствующие ключи, в том числе повтор между семьями. Preview показывает число общих записей и что Undo их оставит. Проверенный уникальный key-gap + точное отсутствие перед записью; старый append actual OUTPUT и VerifyCreatedExcelCatalog после journal, полный native образ catalog IDs привязан к audit/receipt при удалении/повторе и чтении квитанции. Чужой новый ключ/переименование/двусмысленная метка отказывают; без удаления общего каталога или старой истории. Смешанные изменённые старые строки, неоднозначное ручное сопоставление остаются.

Windows Release: первичная общая сборка выявила namespace синтетического теста, исправлено; итоговая сборка 17 предупреждений / 0 ошибок. Адресные xUnit 205/207 PASS, 0 пропусков. Два прежних source-сбоя (ColumnFitLayoutLifecycleSourceTests.HiddenTotalsDoNotPollOnUnrelatedLayoutAndVisibleGuardIsPreserved; ScopedEstimateHistorySourceTests.ToolbarAndShortcutsRequireOwnCurrentEpochAndRespectSignedNumericPolicy) воспроизведены на исходных src 1048a56 тем же бинарником. --summary-opening-stability-check PASS: 3300 строк, 0 tail invalidations, bounded fitting, stable selection без SQL; --tab-column-fit-check PASS (2500 строк/13 visible, scroll/edit/hidden); --materials-prewarm-check PASS. Живую проблему владелец сообщил на открытии; исправление подтверждено синтетикой, пользовательскую сборку не заменяли. Живая двухклиентская SQL/WPF, №785, полный прогон и релиз отдельно.
