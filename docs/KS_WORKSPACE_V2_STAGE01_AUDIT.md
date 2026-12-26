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
| Ks3ReportWindow.xaml.cs:48–153 → Ks3Figures и CreateWorkbook | Точный индексированный поиск имени Ks3ReportWindow по src/GmcSmeta.App дал только два файла определения (.xaml и .xaml.cs). Прямых вызовов не найдено. Перед удалением проверить локальный rg/XAML, динамические ссылки и source guards; сохранить отдельный смысл финансового экспорта, если маршрут нужен. |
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
- [KS3_TREE_EDIT_20261130.md](https://github.com/xBonkx/CsharpGMC/blob/5badfd7698800e3e84d62b94a0dd390656aa4622/docs/KS3_TREE_EDIT_20261130.md), [KS3_INITIAL_COSTS_20261130.md](KS3_INITIAL_COSTS_20261130.md): доменные тесты добавлены, живой WPF drag/drop, SQL Pilot roundtrip и экспорт корректировки не подтверждены этими отчётами.
- [KS_FORMS_GOLDEN_ACCEPTANCE.md](KS_FORMS_GOLDEN_ACCEPTANCE.md): исторический golden ledger. Пути команд в старом тексте с csharp/ больше не соответствуют корню текущего дерева.

### Команды новой baseline (Windows, корень текущего репозитория)

```powershell
dotnet --info
dotnet restore GmcSmeta.slnx
dotnet build GmcSmeta.slnx -c Release --no-restore
dotnet test tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj -c Release
dotnet run --project tests/GmcSmeta.KsGoldenChecks/GmcSmeta.KsGoldenChecks.csproj -c Release
dotnet run --project tests/GmcSmeta.Export.Checks/GmcSmeta.Export.Checks.csproj -c Release
dotnet run --project tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release -- --offline-check
```

Для запуска без SQL использовать именно --offline-check: запуск App.Checks без параметра после offline проверок переходит к SQL. Перед offline прогоном очистить переменные соединений в дочернем процессе, не печатать секреты. Сохранить stdout, commit SHA, числа PASS/FAIL/SKIP, синтетические исходные и сформированные файлы (в отдельном тестовом каталоге). Для B09 использовать актуальный регламент SQL Pilot и read-only проверку подключения перед любыми записями. Не запускать тесты с production connection string. При сравнении XLSX проверять значения, формулы, OOXML имена, области печати и реквизиты, а не только байтовый хэш.

## 7. Итог и ограничения

Выполнено: статическая карта основных маршрутов, команд, сохраняемых модулей, границ ответственности и регрессионных сценариев; разобраны свежие отчёты по переносу, начальным суммам и экспортным исправлениям. Дополнительный точный поиск по индексу GitHub выполнен (см. §8); полная локальная проверка ссылок перед удалением оболочек и новый исполняемый baseline остаются открытыми. Среда Linux без dotnet, Windows/WPF/SQL Pilot; проверено наличие dotnet и локального checkout. Не выполнены новая сборка, xUnit, Golden, Excel/PDF генерация, UI или SQL. Прежние результаты не присвоены текущему снимку как свежий PASS.

Следующий шаг по указанию владельца: завершить baseline на Windows, затем KS-V2-02 (только оконная оболочка и маршруты; существующие модули неизменны). Не начинать параллельную реализацию остальных этапов.


## 8. Продолжение KS-V2-01 — точные ссылки и привязка baseline (30.11.2026)

Снимок перед дополнением: [abf8bd23](https://github.com/xBonkx/CsharpGMC/tree/abf8bd23a09253225242d5a0ed6613d89fd6757e). GitHub tree полный, 330 исходных C#/XAML-файлов приложения. Для каждого имени выполнен точный поиск GitHub Code Search по src/GmcSmeta.App; incomplete_results=false. Результаты:

| Имя | Файлов в индексе | Проверка |
|---|---:|---|
| ActsWindow | 9 | Два файла определения, два реальных конструктора в MainWindow.SqlServer.cs и AllContractActsWindow.xaml.cs; прочие совпадения связаны с AllContractActsWindow/его partial. |
| KsGroupReportWindow | 5 | Два файла определения, ActsEditorView.Export.cs, AllContractActsWindow.xaml.cs и Groups.cs. Оба известных маршрута должны использовать один существующий control. |
| ContractActsWorkspace | 4 | XAML, code-behind, Export.cs, EstimateView.xaml.cs. Существующий lazy host остаётся. |
| Ks3ReportWindow | 2 | Только XAML и code-behind. Кандидат на удаление оболочки, но сначала локальный exact rg и аудит source guards. |

GitHub search — индекс, не локальный компилятор; возможны неиндексируемые/динамические ссылки. При реализации перед удалением проверить весь checkout, включая тесты, XAML и строковые ссылки. Не считать отчётные семантики одинаковыми из-за отсутствия вызова.

### Проверяемая исходная точка

Сравнены SHA всех blob в трёх полных деревьях Git (не только имена или даты файлов):

- [c1ce2727](https://github.com/xBonkx/CsharpGMC/commit/c1ce2727cae848e3633461e5dc78e243674885b2) — коммит с отчётом KS_EXCEL_FORM_PARITY: 4076 Core PASS, 38 Golden PASS/1 SKIP. Между ним и abf8bd23 изменены только четыре файла внутри src/tests/tools: KsR4FormLayout.cs, KsStandardFormLayout.cs, GmcSmeta.KsGoldenChecks/Program.cs и R4FormChecks.cs. Остальные изменения — документация/версия. Это исторический полный прогон, не новый PASS текущего снимка.
- [5dc65ec5](https://github.com/xBonkx/CsharpGMC/commit/5dc65ec5bcc7acbea77d00ef1748e9694bba5c7a) — финальная правка конфликта Excel, отчёт о Release, 5 адресных PASS и COM 8/8. С abf8bd23 **ни одного отличающегося blob в src/, tests/, tools/**; всего восемь иных путей (документация, RELEASE_VERSION). Исходники/тесты совпадают, но результаты остаются документированными прежними проверками; версии, окружение, печать и непройденные тесты не объявлять проверенными.
- Сохранённая исходная точка для будущего сравнения: abf8bd23. Не заменять её новым main после начала UI-рефакторинга. До/после сверять src/GmcSmeta.Core и экспортные модули; любые изменения бизнес-логики требуют отдельного обоснования, а не скрытой правки оболочки.

### Повторяемый сбор baseline без новых модулей

Использовать существующий tools/local-qa/Invoke-LocalAcceptance.ps1: он уже записывает head/status, restore/build/test, offline WPF/export и результаты. Не передавать SQL параметры, PilotE2E или иные SQL-опции при сборе offline baseline. Встроенный recorder не заменяет профильный KS Golden; дополнительно выполнить существующий GmcSmeta.KsGoldenChecks с GMC_KS_GOLDEN_OUTPUT (синтетические XLSX/PDF) и GmcSmeta.Export.Checks с GMC_EXPORT_SAMPLE_DIR (синтетические файлы).

Пример Windows PowerShell, из чистого checkout исходной точки, отдельный дочерний процесс без офисных подключений:

```powershell
$env:GMC_SMETA_SQL_CONNECTION = $null
$env:GMC_CONTRACT_EXPORT_SQL_PILOT = $null
$env:GMC_PILOT_E2E_ADMIN = $null
$env:GMC_PILOT_E2E_EXPECTED_SERVER = $null
$baseline = Join-Path $env:TEMP ('GMC-KS-V2-baseline-' + (Get-Date -Format yyyyMMdd-HHmmss))
New-Item -ItemType Directory -Path $baseline | Out-Null
git rev-parse HEAD | Set-Content (Join-Path $baseline 'commit.txt')
git status --porcelain | Set-Content (Join-Path $baseline 'status.txt')
$env:GMC_KS_GOLDEN_OUTPUT = Join-Path $baseline 'golden'
$env:GMC_EXPORT_SAMPLE_DIR = Join-Path $baseline 'export'
dotnet run --project tests/GmcSmeta.KsGoldenChecks/GmcSmeta.KsGoldenChecks.csproj -c Release 2>&1 | Tee-Object (Join-Path $baseline 'golden.log')
$goldenExit = $LASTEXITCODE
dotnet run --project tests/GmcSmeta.Export.Checks/GmcSmeta.Export.Checks.csproj -c Release 2>&1 | Tee-Object (Join-Path $baseline 'export.log')
$exportExit = $LASTEXITCODE
dotnet run --project tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release -- --offline-check 2>&1 | Tee-Object (Join-Path $baseline 'wpf.log')
$wpfExit = $LASTEXITCODE
"golden=$goldenExit; export=$exportExit; wpf=$wpfExit" | Set-Content (Join-Path $baseline 'exit-codes.txt')
Get-ChildItem -LiteralPath $baseline -File -Recurse | Get-FileHash -Algorithm SHA256 | Export-Csv (Join-Path $baseline 'sha256.csv') -NoTypeInformation
if ($goldenExit -ne 0 -or $exportExit -ne 0 -or $wpfExit -ne 0) { throw 'Baseline failed; inspect logs.' }
```

Команды предназначены для Windows, здесь не исполнялись. Хэши фиксируют исходные артефакты, а не заменяют семантическое сравнение XLSX/PDF. Core/build — отдельные команды выше или существующий recorder. Если GMC_KS_PY_ORACLE не задан, ожидаемый SKIP фиксируется, не считается PASS. SQL/живой WPF и печать требуют отдельных подтверждений. Никаких новых редакторов, калькуляторов или тестовых копий существующих модулей для этой подготовки не создано.

Статус: карта маршрутов завершена на уровне доступного исходного индекса, исходный снимок и исторические доказательства закреплены. Новый baseline с сохранёнными артефактами не получен (нет .NET/Windows), поэтому KS-V2-01 остаётся PARTIAL, не DONE.
