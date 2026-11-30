# KS-V2-01 — аудит существующих модулей и маршрутов

30.11.2026. Снимок main: [31a378b0](https://github.com/xBonkx/CsharpGMC/tree/31a378b0e4afadcf8eb3871dbd89d62f1cf154ea). Статический аудит выполнен; новая исполняемая baseline-проверка не выполнена. Статус PARTIAL. Код приложения и БД не изменялись.

## 1. Обязательное решение владельца

Переиспользуем существующие модули. Переделываем окна, оболочки, компоновку, навигацию и размещение команд, а не работающую внутреннюю механику. Не делать новый редактор, новый калькулятор, новый экспорт, новый SQL-слой или параллельную модель документов. Сохранять текущие UserControl, диалоги и обработчики; минимальные адаптеры/события нужны только там, где оболочки должны взаимодействовать. Новые доменные функции (например пакетный перенос) не смешивать с миграцией интерфейса; сначала сохранить текущее поведение, отдельно согласовать и проверить расширение. Реестр не нужен.

## 2. Матрица модулей: сохранить / изменить оболочку

| Существующий модуль | Решение |
|---|---|
| EstimateView.xaml.cs:411–487, EnsureContractActsWorkspace | Сохранить lazy host, создание/переиспользование, существующие вкладки. |
| ContractActsWorkspace.xaml(.cs), Export.cs | Сохранить как единственный хост, существующую сводную, фильтрацию и экспорт. Меняется верхняя панель, левый список, координация выбора. |
| ActsEditorView.xaml(.cs), Loading, Adjustments, Export, ExtraMenu, MoreCommands, PreSign, QuantityReferences, Sections | Переиспользовать тот же редактор и обработчики, таблицу, VM, загрузку, записи, формулы, расчёты и диалоги. Убрать только лишние элементы выбора акта и панели; минимальный интерфейс Bind/SelectAct/CreateAct для хоста. |
| AllContractActsWindow.xaml(.cs), Groups, InitialCosts | Уже UserControl. Переиспользовать существующее дерево, ReadOverview, фильтры, группировку, перенос, начальные суммы. Убрать промежуточный экран, дублирующий список и кнопку возврата; разместить дерево постоянно слева. |
| ActsWindow.xaml(.cs) | Тонкая оконная обёртка редактора. После перевода вызывающих мест убрать, не удалять ActsEditorView. |
| KsGroupReportWindow.xaml(.cs) | Уже UserControl; переиспользовать как встроенную карточку, перенести кнопки/плашки без замены SQL print package, рендереров и lifecycle. |
| Ks3ReportWindow.xaml(.cs) | Отдельный финансовый отчёт на Ks3Figures. Не считать эквивалентным печатной группе; сохранить финансовый экспорт/цифры до проверки вызовов и паритета. |
| KsRequisitesWindow, KsActPropertiesDialog, ActDiscountDialog, ActSectionAmountsDialog, диалоги доппозиций/разделов | Сохранить существующие диалоги действий; отдельные окна редакторов/отчётов устранить, диалоги свойств и подтверждения допустимы. |
| SqlServerActs.*, SqlServerKsContractScope, SqlServerKsExplicitGroups, SqlServerKsInitialCosts, SqlServerKsRequisites, SqlServerKsPrintData.* | Не менять ради UI. Сохранить фактическую область legal agreement и сметного документа, проверки Pilot, ревизий, подписанности и транзакций. |
| KsWorkspaceProjection, KsOverviewSearchIndex, KsGroupReport, Ks3InitialCosts, Ks3OpeningBalance, Ks3GrossCalculation, KsExplicitGroups, KsProgressProjection, ActCommandPolicy, ActQuantity*, KsClosePlan, KsBatch* | Переиспользовать доменные функции. Не создавать дубль в ViewModel. |
| KsCustomerForms, KsPdfForms, KsVorForms, KsExcelForms, KsStandardFormLayout, KsR4FormLayout, KsExportRendering, ExportFilePublication | Сохранить генераторы и шаблоны, безопасную публикацию и отмену. Внешний Dneprovsky не подменять типовой формой. |

## 3. Маршруты открытия: было → будет

Пути ниже относительно src/GmcSmeta.App; номера строк по закреплённому снимку.

| Было | Будет |
|---|---|
| EstimateView.xaml.cs:411–487 → EnsureContractActsWorkspace/Bind | Существующий lazy host; вход сразу в дерево всего договора, без промежуточной страницы. |
| MainWindow.xaml.cs:1150 → MainWindow.SqlServer.cs:264–270 OpenActs → new ActsWindow.Show | Открыть существующую вкладку КС нужного договора/приложения, без нового окна; сохранить права доступа. |
| ContractActsWorkspace.xaml.cs:199–229 ActList → EmbeddedEditor.SelectAct/CreateAct | Дерево и общая кнопка создания вызывают тот же редактор; перед созданием выбрать источник. |
| ContractActsWorkspace.xaml.cs:240–277 ContractActs_Click/CloseAllActs | Удалить промежуточный режим после интеграции дерева; не уничтожать его при выборе акта. |
| AllContractActsWindow.xaml.cs:261–302 дерево/таблица, OpenSelected: local event либо ActsWindow.ShowDialog для чужого приложения | Один выбор узла → Bind существующего редактора с фактическим ContractId акта и точным ActId. Не использовать ID приложения, с которого вошли, для записи чужого акта. |
| AllContractActsWindow.xaml.cs:304–325 OpenGroupKs3 → GroupReportHost | Оставить существующий встроенный отчёт; использовать тот же правый хост, дерево остаётся. |
| ActsEditorView.Export.cs:176–203 ExportGroup_Click → OpenGroupReport → новый Window.ShowDialog | Навигация в ту же карточку КС-3; сохранить memberActId/expectedRevision и семантику forceGroup. |
| Ks3ReportWindow.xaml.cs:48–153 → Ks3Figures и CreateWorkbook | Поиск прямых new Ks3ReportWindow среди доступных результатов не обнаружил вызова в приложении; это не доказательство отсутствия всех ссылок. Проверить локальный exact rg/XAML, сохранить отдельный финансовый отчёт или встроить его содержимое при необходимости; не удалять вслепую. |
| ContractActsWorkspace: Requisites_Click, ProgressMode_Checked | Существующие реквизиты/сводная; дерево и выбор не терять. |

Границы: текущий Bind редактора привязан к сметному contractId, а ReadOverview — к юридической области. Хост обязан различать эти идентификаторы. Номер КС не является ID; для записи использовать исходный ActId/ContractId и ревизию.

## 4. Инвентарь команд и размещение

| Существующая команда / точка | Новое место (та же реализация) |
|---|---|
| NewAct_Click → SqlServerActs.Create; DeleteAct_Click → Delete; Props_Click → существующий диалог/SaveDraft | Создать на общей панели; свойства и удаление в ПКМ КС-2; подтверждение удаления. |
| Act_Changed, ActList_SelectionChanged, ActsTree_SelectedItemChanged, ActListGrid_SelectionChanged | Один источник выбора — дерево. Выпадающий список/плоскую таблицу удалить после замены маршрутов. |
| Signed_Changed → ToggleSigned; PreSignCheck_Click → KsPreSignAudit | Панель КС-2 и проверка перед подписанием, прежние предупреждения и права. |
| FillRest_Click, ClearSelected_Click | Панель «Закрыть объёмы» и ПКМ строк — одна команда с текущим выделением. |
| CloseSections_Click, FillIssued_Click, FillAllRest_Click | В меню «Закрыть объёмы»; прежние подтверждения и ограничения. |
| ActGrid_CellEditEnding, SaveQtyAsync, StepRow, QtyEditor_KeyDown | Сохранить без замены: редактор количества, +/- шаг, формулы, ссылки, пересчёт строк. |
| ActGrid_ContextMenuOpening | ПКМ строки: закрыть, убрать, копировать ссылку/формулу, изменить/переместить доппозицию. Сохранить capture ID/выделения/ревизии. |
| AddExtra_Click, EditExtraDialog, AddExtraMoveCommands | Существующие диалоги добавления/редактирования/перемещения; добавление в одно «Ещё», строковые действия в ПКМ. |
| SmrInput_Commit, TrInput_Commit, PnrInput_Commit, SmrBySystem_Changed | Компактные итоги/параметры акта, те же поля и обработчики. Не потерять ПНР. |
| ActDiscount_Click, SectionAmounts_Click | Одно меню дополнительных действий, прежние ActDiscountDialog/ActSectionAmountsDialog и SQL SaveDiscount/SaveSections. |
| OnlyActToggle, OnlyRestToggle, Search_Changed, ClearPositionSearch, TilesToggle, CompactToggle, ListToggle | Фильтры позиций и поиск в редакторе; единое управление шириной/видимостью дерева и компактными итогами. Сохранить допустимую совместную семантику фильтров до проверки, не превращать их в взаимоисключающие без теста. |
| AllContractActsWindow: MergePreview_Click → SqlServerKsExplicitGroups.Save; DissolveGroup_Click → Dissolve | Управление составом выбранной КС-3/выбранными КС-2. Сохранить множественный выбор для объединения, даже после удаления плоской таблицы; стандартное WPF TreeView не даёт его автоматически. |
| Groups.cs: TreeDragStart/Move/Over/Drop, TransferAsync, ReassignAsync → SqlServerKsExplicitGroups.Reassign | Переиспользовать перетаскивание и перенос через диалог выбора цели; не дублировать SQL. Нынешний drag переносит один ID; пакетный перенос — отдельно проверяемое расширение. |
| Groups.cs: TreeContextMenu, EditGroupNumber | Номер/дата в карточке, добавление и исключение, разъединение в ПКМ/панели; убрать вложенные длинные подменю, сохраняя диалоги и проверки. |
| InitialCosts.cs: EditInitialCosts → SqlServerKsInitialCosts.Save | Настройки договора и доступ из ПКМ КС-3, одна команда, явно договорная область. |
| ActsSearch_Changed, ActsStatusFilter_Changed, Refresh_Click | Поиск, фильтры, обновление дерева. |
| Requisites_Click | Настройки договора; тот же KsRequisitesWindow. |
| SummaryRest_Changed, SummaryExport_Click | Сводная по выполнению; те же данные и Excel. |
| ExportAct_Click: ReadForAct → KsCustomerForms/KsPdfForms | Экспорт КС-2 и КС-3 Excel/PDF из редактора. Не менять текущий состав пакета молча. |
| ExportVor_Click: ReadSingle → KsVorForms | Экспорт ВОР текущего акта. |
| ExportAll_Click: ReadAll → KsCustomerForms.CreateAll | Сохранить «Все акты в один Excel» с прежней областью (проверить явно). |
| ExportGroup_Click / OpenGroupKs3; KsGroupReportWindow.Excel_Click/Pdf_Click/Vor_Click | Одна карточка группы; переиспользовать Read/ReadForAct(forceGroup)/ReadSelected и текущий экспорт комплекта/VОР выбранного акта. Не подменять выбранный акт первым незаметно. |
| Ks3ReportWindow.Export_Click | Сохранить отдельный смысл финансового Excel, если маршрут нужен. |

## 5. Lifecycle и безопасность (не ослаблять)

- ActsEditorView.Bind/SelectAct, RunActWriteAsync, CaptureActCommand/RequireCurrentActCommand, Loading.ReloadAsync: проверка точного target, поколений чтения/прикрепления, cancellation, неизменной ревизии, подписанного/заблокированного акта; не переносить состояние старого приложения в новое.
- ContractActsWorkspace использует ActsSnapshot и SelectedActId; общий обзор читает юридический scope через ReadOverview. Не выдавать локальный список актов за договорный.
- При изменении состава ReassignAsync сначала доменная проверка, затем единая транзакция, readback; не повторять автоматически неопределённую запись. Группа с подписанной историей защищена.
- Корректировки начальных сумм — одна запись на legal agreement, не изменение КС-2 или суммы периода; не смешивать импортированный gross opening и net initial.
- ExportFilePublication.Stage и отмена/проверка текущего target до публикации остаются. Закрытие/смена вкладки отменяет чтение/экспорт, но не делает вид, будто завершённая транзакция откатилась.
- Сохранить блокировки Pilot/READ_WRITE и проверку ревизий; никакой работы с production/Cutover. UI не является единственной границей защиты.

## 6. Baseline: регрессионные сценарии и имеющиеся доказательства

Сценарии ниже — обязательная контрольная матрица до/после перестройки, не результаты нового запуска.

| ID | Проверка | Существующий тест/инструмент и инвариант |
|---|---|---|
| B01 | Создание, номер, дата, свойства, удаление, подпись, разблокировка согласно политике | KsActNumberingTests, KsDraftDatesTests, KsPreSignAuditTests, ActCommandPolicyTests, KsMutationRouteInventoryTests; ID и статус неизменны при смене оболочки. |
| B02 | Количество, +/- шаг, формула @ID, закрыть выделенное/разделы/выданное/весь остаток, снять выделенное | ActQuantityFormulaTests, KsBatchQuantitiesTests, KsCloseSectionsSourceTests, KsSelectionQuantityTests; те же значения/остатки и атомарность. |
| B03 | Доппозиции, перемещение и формулы, СМР/ПНР/транспорт, ручные суммы, скидка, НДС, округления | KsExtraOrderingTests, ActExactMutationTargetTests, KsActMoneyGoldenTests, KsFinancialPolicyTests; Golden CheckAdjustments/CheckSectionAmounts/CheckRounding/CheckSystemSmr. |
| B04 | Одиночная, неявная и явная объединённая КС-3, разные приложения/ДС, перенос, дата, разъединение, подписанные группы | KsWorkspaceProjectionTests, KsGroupReportTests, KsSelectedGroupPreviewTests, KsIndependentPoliciesTests; состав и номера КС-2 не меняются кроме запрошенного состава. |
| B05 | Накопление по году/с начала, НДС, начальные gross/net суммы, корректировка первого периода, смена года | Ks3CalculationTests, Ks3FullTotalsTests, Ks3GrossCalculationTests, Ks3OpeningParityTests, Ks3InitialCostsTests; сохранить отличия локального и договорного состава. |
| B06 | Сводная, остатки и Excel | KsProgressProjectionTests, LazyContractActsChecks, ContractActsWorkspace.Export; сверить строки/колонки/суммы при том же scope. |
| B07 | Excel/PDF/ВОР standard/DNS/R4, все акты, реквизиты/подписи, печать, отсутствие конфликта _xlnm имён | GmcSmeta.KsGoldenChecks (CheckDocuments, CheckMultiDs, CheckScopedReports, CheckOpening, CheckVorNumbering, CheckVorPrintFooter, CheckStandardForm, CheckR4Form, CheckDneprovsky); GmcSmeta.Export.Checks/KsRequisitesChecks; внешняя Dneprovsky должна fail closed. |
| B08 | Быстрый переход между актами разных приложений, скрытие/возврат вкладки, отмена чтения и экспорта, конфликт ревизии, ошибка записи | KsActReadLifecycleSourceTests, KsActTransitionSourceTests, KsReadCancellationTests, KsAsyncExportSourceTests, KsReportWindowLifecycleSourceTests, WorkspaceRetentionChecks; не применять устаревшие данные. |
| B09 | Реальный SQL Pilot, повторное открытие, два клиента, сохранение группы/корректировки, подписанные блокировки | GmcSmeta.Pilot.E2E, tools/KsPilotChecks; новый изолированный синтетический договор, read-only проверка адреса/имени БД до записи. |
| B10 | Встроенная навигация, размеры, фильтры, отсутствие дубликатов, ПКМ/клавиатура | KsWindowVisualTests, LazyContractActsChecks, KsRowNotificationChecks, LayoutInteractionChecks, ручная WPF проверка. Source guards, которые закрепляют удаляемые имена XAML, адаптировать к новой оболочке, не удалять проверяемые свойства. |

Документированные прежние прогоны, не новые результаты:
- [KS_EXCEL_FORM_PARITY_20261130.md](KS_EXCEL_FORM_PARITY_20261130.md): Release 0 ошибок/73 предупреждения; Core 4076 PASS; KS Golden 38 PASS/0 FAIL/1 SKIP (внешний Python oracle не задан), три проверки реквизитов; полный COM/визуальный прогон Р4 КС-3 не завершён.
- [KS_ZB2_EXPORT_20261130.md](KS_ZB2_EXPORT_20261130.md): после финальной правки Release и 5 адресных PASS, Excel COM 8/8 книг без диалога. COM PrintArea не даёт надёжной проверки, печать не принята этим тестом. Более ранние полные прогоны на промежуточных изменениях не выдавать за финальные.
- [KS3_TREE_EDIT_20261130.md](KS3_TREE_EDIT_20261130.md), [KS3_INITIAL_COSTS_20261130.md](KS3_INITIAL_COSTS_20261130.md): доменные тесты добавлены, живой WPF drag/drop, SQL Pilot roundtrip и экспорт корректировки не подтверждены этими отчётами.
- [KS_FORMS_GOLDEN_ACCEPTANCE.md](KS_FORMS_GOLDEN_ACCEPTANCE.md): исторический golden ledger. Пути команд в старом тексте с csharp/ больше не соответствуют корню текущего дерева.

### Команды новой baseline (Windows, корень текущего репозитория)

```powershell
dotnet --info
dotnet restore GmcSmeta.slnx
dotnet build GmcSmeta.slnx -c Release --no-restore
dotnet test tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj -c Release
dotnet run --project tests/GmcSmeta.KsGoldenChecks/GmcSmeta.KsGoldenChecks.csproj -c Release
dotnet run --project tests/GmcSmeta.Export.Checks/GmcSmeta.Export.Checks.csproj -c Release
dotnet run --project tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release
```

Сохранить stdout, commit SHA, числа PASS/FAIL/SKIP, синтетические исходные и сформированные файлы (в отдельном тестовом каталоге). Для B09 использовать актуальный регламент SQL Pilot и read-only проверку подключения перед любыми записями. Не запускать тесты с production connection string. При сравнении XLSX проверять значения, формулы, OOXML имена, области печати и реквизиты, а не только байтовый хэш.

## 7. Итог и ограничения

Выполнено: статическая карта основных маршрутов, команд, сохраняемых модулей, границ ответственности и регрессионных сценариев; разобраны свежие отчёты по переносу, начальным суммам и экспортным исправлениям. Дополнительная полная локальная проверка ссылок (включая Ks3ReportWindow) и новый исполняемый baseline остаются открытыми: текущий доступ — GitHub чтение/запись документации, среда Linux без dotnet и Windows/WPF/SQL Pilot. Не выполнены новая сборка, xUnit, Golden, Excel/PDF генерация, UI или SQL. Прежние результаты не присвоены текущему снимку как свежий PASS.

Следующий шаг по указанию владельца: завершить baseline на Windows, затем KS-V2-02 (только оконная оболочка и маршруты; существующие модули неизменны). Не начинать параллельную реализацию остальных этапов.
