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
