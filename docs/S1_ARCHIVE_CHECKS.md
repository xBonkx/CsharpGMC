# S‑01 · Архив проверок

[Указатель архива](S1_COMPLETED.md) · [Рабочая очередь](S1_START.md)

<a id="s01-check-1612-08-00"></a>
### 16.12, 08:00 — Интеграция проверенного пакета S‑01 и отдельной доработки GRID

Перенесён [кандидат a70bfb25](https://github.com/xBonkx/CsharpGMC/commit/a70bfb25b01a96064e35c0fb3aac5c35eb29121f) поверх продуктовой базы `6f90ed490465b024ea1635823573454bfe9f5275`: сохранены соседние изменения Материалов и КС. R09.05, R16.04, R22.06, R24.01, R25.02, R27.02, R36.06, R44.05 остаются PARTIAL; отдельная Сводная GRID проверяет исходное выделение/прокрутку после синхронного callback. При переносе переименован только конфликтующий local в Pilot; тест post-audit поставщика проверяет именно общий ApplyCore и оба вызова, не invoice-only ветку. Контролируемое удаление supplier proof: 1 ожидаемое падение; на неизменённом продукте 608/608 адресных xUnit, 0 пропусков. App.Checks cross-target Release 100 предупреждений/0 ошибок, Pilot.E2E Release 2 предупреждения/0 ошибок (компиляция, не запуск). Известный отдельный fixture SMR DataTableReader/GetChars не входил в набор и не изменён. Живые SQL/WPF, производительность, cutover, выпуск не выполнялись; переключение не готово.


<a id="s01-check-1612-08-00-issue"></a>
### 16.12, 08:00 — R55.04, терминальная сверка одиночного SetQty

Контролируемый RED 1, исполнитель 241/241, объединённый адресный набор на `7f3d843d` с точным патчем 847/847 xUnit, 0 пропусков. App.Checks cross-target Release 100 предупреждений/0 ошибок; Pilot.E2E Release 2 предупреждения/0 ошибок, только компиляция. SQL plan, реальный rollback, живой SQL/WPF, нагрузка, cutover и выпуск не проверялись. +145/−32 продукт, +95/−0 тесты. `OUTPUT INTO` нужен только для идентичности, а не для факта postimage; [документация SQL Server](https://learn.microsoft.com/en-us/sql/t-sql/queries/output-clause-transact-sql). Не закрывает R55.04 или № 037 целиком.


<a id="s01-check-1612-0830"></a>
### 16.12, 08:30 — материалы этапа, финансовый readback переноса и fixture СМР

На продуктовой базе 7560f219 после трёх адресных доработок: 343/343 xUnit, 0 пропусков. App.Checks cross-target 100 предупреждений / 0 ошибок; Pilot.E2E 2 предупреждения / 0 ошибок (компиляция, не исполнялся). Две ранее воспроизведённые независимые source-проверки EstimateReloadScheduling (устаревшие строки cursor-guard и 150 ms debounce) не включались в этот адресный набор; не отключены и не считаются исправленными. Фактические Windows/SQL, нагрузка, cutover, выпуск не выполнялись; переключение не готово.


<a id="s01-check-1612-0830-materials"></a>
### 16.12, 08:40 — терминальная проверка группы закупочных цен Материалов

На продуктовой базе 7e8fe87b с точным патчем ec534e90: 386/386 адресных xUnit, 0 пропусков. App.Checks cross-target и Pilot.E2E Release скомпилированы; живые SQL/WPF, performance, cutover, выпуск не выполнялись. +51/−13 продукт, +7/−2 тесты. Две независимые ранее воспроизведённые source-проверки EstimateReloadScheduling (cursor-guard и 150ms debounce) не включались в этот адресный набор, не отключены и не считаются исправленными.


<a id="s01-check-1612-0900"></a>
### 16.12, 09:00 — восстановление сборки и проверка этапов после журнала

На продуктовой базе bfb2a06f с точными поправками App ctor и StageTarget: 308/308 адресных xUnit, 0 пропусков. App.Checks cross-target 54 предупреждения / 0 ошибок; Pilot.E2E 2 предупреждения / 0 ошибок, только компиляция. На исходной базе App.Checks падал CS0111: два частичных класса определяли App(). Конструктор запуска с lease теперь цепляется к существующему App() для журнала ошибок; допуск/reconnect не менялись. Две независимые ранее воспроизведённые source-проверки EstimateReloadScheduling (cursor-guard и 150 ms debounce) не включались в этот адресный набор, не отключены и не считаются исправленными. Внешний AgreementCardReadRoundtripSourceTests.ClosedModalCancelsOnlyOrdinaryScopedCardReads из bfb2a06f воспроизвёл прежнее строковое ожидание после callback и не включён в финальный адресный набор; не отключён. Excel SpecificationUpdateEntrySourceTests:199 также остаётся отдельным несинхронизированным source-ожиданием вне набора. Фактические Windows/SQL, нагрузка, cutover, выпуск не выполнялись; переключение не готово.


<a id="s01-check-1612-0913"></a>
### 16.12, 09:13 — два штатных узких маршрута R07.05/R27.03

Точный продуктовый состав f57317d3 с двумя патчами: 481/481 адресных xUnit, 0 пропусков. App.Checks cross-target 93 предупреждений/0 ошибок, Pilot.E2E Release 2 предупреждений/0 ошибок, только компиляция. Независимые прежние строковые source-ожидания EstimateReloadScheduling (два) и ClosedModalCancelsOnlyOrdinaryScopedCardReads не входят в выбранный набор, не отключались и не считаются исправленными. Фактические Windows/SQL, нагрузка, cutover, выпуск не выполнялись; переключение пока невозможно.


<a id="s01-check-1612-0930"></a>
### 16.12, 09:30 — обратимая правка доппозиции и очистка факта по счёту

На продуктовой базе d4b1bd21 с двумя точными патчами: 252/252 адресных xUnit, 0 пропусков. App.Checks cross-target 100 предупреждений/0 ошибок, Pilot.E2E Release 2 предупреждений/0 ошибок, только компиляция. Отдельное старое source-ожидание SqlActAdjustedSignatureAdmissionTests.OtherChargeReadersAndDeletionDoNotGainTheNewCapability (особое удаление R08 на новой базе) воспроизведено и не включено в адресный набор; не отключено и не исправлено этим пакетом. SQL/WPF, нагрузку, cutover, выпуск не запускали. Продукт +45/−14, тесты +83/−0. Ни один полный R-ID не помечен CODE DONE.


<a id="s01-check-1612-0930-clone-system"></a>
### 16.12, 09:40 — копия доппозиции и одиночная сумма СМР

Точный продуктовый состав a6885b0a с двумя патчами: 295/295 адресных xUnit, 0 пропусков. App.Checks cross-target 100 предупреждений/0 ошибок, Pilot.E2E Release 2 предупреждений/0 ошибок, только компиляция. Независимое прежнее строковое source-ожидание OtherChargeReadersAndDeletionDoNotGainTheNewCapability (особое удаление R08 на новой базе) не включено в адресный набор; не отключено и не считается исправленным. Живой SQL/WPF, нагрузка, cutover, выпуск не выполнялись; полный критерий обоих R-ID не заявлен. Отдельный физический этап использует штатный отдельный механизм R17, не переключаем его на legal scalar branch.


<a id="s01-check-1612-0930-act-export"></a>
### 16.12, 09:44 — публикация выгрузок КС после последней проверки

306/306 адресных xUnit, 0 пропусков. App.Checks cross-target 80 предупреждений/0 ошибок, Pilot.E2E Release 2 предупреждений/0 ошибок, только компиляция. Известные несвязанные строковые ожидания по особому удалению R08 и обзору актов не включены, не отключались и не считаются исправленными; остальной R59.06 не CODE READY. Живые SQL/WPF, нагрузку, cutover, выпуск не запускали. Продукт +6/−4, тесты +10/−0.


R27.02 №9, main a0d8ee5a96fadb5641dff3e5b57ff04c44b1f5db. В EstimateView.CostSummary.cs прежний SummaryGrid_CellEditEnding очищает m_ucost/m_uprice пустым вводом, в S-01 SubmitScopedSummarySinglePriceAsync использует PrepareScopedSummaryRateCommand / SqlFinancialGraphCommand и общую очередь SubmitScopedCellAsync с транзакцией, журналом и собственной отменой. В SummaryGrid_ContextMenuOpening доступны очистки СМР, но нет двух команд материала. Подключить к тому же вводу одной позиции КП, сверять выделение до FIFO. Проверить обе цены, отказ для факта закупа, смену выбора и Undo. Context7 /dotnet/wpf MenuItem.cs — доступность пункта не заменяет проверку при клике.
R27.02 №9, 8df8fd0fc — Сводная КП, контекстное меню одной позиции, очистка закупочной цены материала (без факта) и цены клиенту. Release App без ошибок. 150/159 адресных тестов, одинаковые 9 падений проверок исходников на a0d8ee5a9 и после изменения (CostSummaryCommandScopeSourceTests, ScopedSummaryFeedSourceTests, SummaryViewSourceTests). Проверки SummarySystemPriceJournalProofTests прошли. Без живой SQL/WPF-приёмки — проверить пустой ввод и меню на прямой цене и финансовом графе, формулу, факт, смену выбора, конфликт двух клиентов и Undo. Общий статус не изменён.

R27.02 №9, main a2b1ec656. EstimateView.CostSummary.cs SummarySupplierAsync → QueueSummaryCellAsync → SqlServerCostOperations.SetSupplierBatch принимал одну позицию; CaptureScopedSummarySupplierSelection требует минимум две. Для одной подключить меню к существующим CaptureSummaryEdit и EstimateView.CostSummary.Supplier.cs SubmitScopedSummarySupplierAsync. Прежняя проверка закупки/отсутствия, CreateSummary/ReassignSummaryByName/AssignOwnedMaterialSupplier, транзакция SubmitScopedCellAsync, квитанция и Undo без изменений. После диалога, чтения и при допуске проверить также выбор: смена строки не меняет снимок. Context7 /dotnet/wpf Window.ShowDialog — проверять положительный результат. Сверить первое назначение, замену, очистку, конфликт, собственную отмену и пакет.
R27.02 №9, 729fcf431. Поставщик одной позиции Сводной подключён через PromptSummarySupplier и SubmitScopedSummarySupplierAsync. Release App без ошибок, 45/45 адресных тестов ScopedSummarySupplier*, SupplierCommandRechecksScopeAfterModalAndUsesSharedWriteQueue и SummarySystemPriceJournalProofTests. Без живой SQL/WPF-проверки назначения, снятия, конкурентной смены закупки, выбора и собственной отмены. Общий статус не изменён.

