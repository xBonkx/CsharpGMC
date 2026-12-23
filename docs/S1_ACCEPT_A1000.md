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
