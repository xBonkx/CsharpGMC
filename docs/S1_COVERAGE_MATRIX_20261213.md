# S-1 — матрица охвата .03: первая конечная привязка реестра


15.12.2026 — R50.05/R49.01: завершена статическая инвентаризация импортов и служебных входов (23 группы сценариев), уточнены legacy/owned границы и оставшиеся владельцы. R49/R50 открыты; без сборки/SQL/WPF/внешнего перескана. Остаток: 51 R-ID до завершения реализации и аудита, 67 всего, 299 микро-ID, 20 проходов аудита. [Матрица](S1_IMPORT_SERVICE_COVERAGE_20261215.md).
13.12.2026 · S-1.01/.03 · PARTIAL. Текущая snapshot на `7d247826` + contract projection patch/rules; первоначальная ревизия GLM была на `40faeea6`. [План](SQL_CONCURRENCY_TODO_20261213.md), [инвентарь](SQL_CONCURRENCY_INVENTORY_20261213.md), [реестр](SQL_CONCURRENCY_CANDIDATES_20261213.csv), [назначения](S1_COVERAGE_20261213.csv). Изменены только утилита анализа и документация: продуктовый writer, схема, данные и релиз не трогались.

15.12.2026 — R50.03: инвентарь штатных закупок/выдачи завершён по исходникам: обе формы, XAML/ПКМ/F4, 5 owned adapter types, 8 shipment mutations + IssueViaListBatch, cross-owners Материалов/Сводной. 106/106 сверок точных символов и 71 сохранённое назначение .27/.28. R50 целиком открыт; сканер не перезапускался, внешние/runtime входы R50.06/.07 и недостающие записи R33/R34 остаются. [Матрица](S1_PROCUREMENT_STRUCTURE_COVERAGE_20261213.md#r5003--актуальный-инвентарь-штатных-входов-закупок-и-выдачи-15122026).

## R50.05 — штатные импорты и служебные записи (15.12.2026)

Source review на базе [d9083c1d](https://github.com/xBonkx/CsharpGMC/commit/d9083c1da835aa77cabd0de3ff08deb0744e631e). Здесь инвентаризируется **существующая** функциональность обеих веток, не разрешается её включение в production. В отличие от синтаксического реестра, таблица включает конечные вызовы из WPF, в том числе через программные меню, UI-обёртки и адаптеры без прямого SQL. R50.06 (полный транзитивный граф, CLI/прямые внешние входы), R50.07 (полнота и исключения), R51 (точные контракты), R74 (runtime) остаются отдельно.

### Импорт и массовый ввод

| Штатная точка входа | Legacy SQL / чтение | Owned schema32 и остаток |
|---|---|---|
| Главное окно: `ImportExcelFromObject_Click`, меню объекта/папки и `ContractDialog.ImportExcelRequested` | `MainWindow.ImportExcelForObjectAsync → SqlServerExcelImport.Import → ApplyInTransaction → SqlServerExcelPositionBatch`; новый объект/документ, legal selections, разделы, позиции, комплектующие, журнал; guard SqlWritesEnabled, meta.rev | Создание нового договора/КП из Excel пока legacy, R44.02/.05. |
| Открытый КП: меню добавления строк, `EstimateView.ImportFile_Click` (программное меню в xaml.cs и DocumentActions) | структурный файл `ImportStructuredExcelFile → SqlServerExcelAppend.Append`, прочий допустимый табличный ввод `InsertCopiedRows` | `CanStartScopedExcelAppend → SqlExcelAppendCommand.CreateOwnedSchema32 → SubmitScopedEstimateAsync`; только структурный append независимого черновика и точный displayed original; прочие структуры/формы R44.03/.05. |
| КП: `SpecificationUpdate_Click` из меню документа и контекстного меню | `ExcelExistingUpdatePreviewWindow → RunEstimateMutationAsync → SqlServerExcelExistingUpdate.Apply`; `UndoQuantities` остаётся отдельным legacy Core-входом | Scoped запись/Undo этого импорта не подключены, R45. `SpecHistory_Click → ReadOwnedHistoryAsync` только читает историю. |
| Старый отдельный `MainWindow.UpdateExistingEstimateFromExcelAsync` и `SqlServerSpecUpdate.Apply` | Сохранившиеся методы, не подтверждены как штатные UI-вызовы: поиск первого символа показал только определение, текущий импорт главного окна непосредственно вызывает новый-document writer, история спецификаций использует read APIs | Не удалять по одному поиску, не считать новым штатным входом; прямой/внешний вызов и полнота R50.06. |
| Ctrl+V из буфера, `PasteRowsAsync → PasteNumbers/PasteExcelAsync/InsertCopiedRows`; Ctrl+Shift+V `ReplaceRowsAsync` | `SaveNumericPasteAtomic/PastePositions/InsertCopiedRows/ReplaceRows`; общие structural helpers и локальное восстановление | Числовой столбец `PrepareScopedNumeric → SubmitScopedCellAsync`, только допущенные поля; копирование/вставка новых строк и replace не переключены, R22/R36–R38. |
| Массовая группа КП и добавление из каталога | `QueueGroupSave → SaveGroup`; `AddFromCatalog_Click → InsertCopiedRows` | Группы/структура проверяются по R22/R36–R38; не путать с узкой групповой записью Материалов. |
| Сводная, встроенная и отдельная: `SummaryExcelMenu_Click/SummaryRoundTripMenu_Click` | `SummaryRoundTripUi → SqlServerSummaryExcel.Apply`, shared local Undo record; export — чтение | Встроенная scoped ветка явно не выполняет legacy round-trip; импорт отдельной формы зависит от `!_readOnly`, текущего снимка, writable target и undo. Полный scoped round-trip не подключён, R46.03/R27/R57/R63. |
| Закупки, оба host: `ProcurementImportSheet_Click` через программный импортный обработчик | `PreviewSheet → ApplySheet` | `PreviewOwnedSheetAsync → PrepareOwnedSheetInvoicesAsync → SubmitScopedBuyPrepared`, только существующие допустимые пустые номера счетов, точный план, общие scopes; полный состав полей/атомарная ёмкость R46.02/.04. См. R50.03. |
| Справочник людей и машин: `PeopleView.Import_Click` | `MutateAsync → SqlServerPeopleAccess.Import/Bulk`; оба host, object access и retained global directory | Legacy only; R43.02/R46.03/R63.06. |

### Служебные операции, файлы и метаданные

| Штатная точка входа | Legacy SQL / переход | Owned / остаток |
|---|---|---|
| Вложения: обычные и подписанные файлы, изменение роли/главного PDF, удаление | `AttachmentWindow → SqlServerAttachments.Register/SetSigned/Delete`, общие ApplyRegistration/ApplyRole/ApplyDelete | `SqlAttachmentRegisterCommand.CreateOwnedSchema32`, `SqlAttachmentMetadataCommand.CreateRole/CreateDelete` → существующий FIFO, reconcile и readback; R47 реализован по исходникам, стенд отдельно. OpenSigned/просмотр — чтение, не регистрация. |
| Подписанный PDF соглашения | `AgreementCardView.Legal → SqlServerAgreementFiles.AddSignedPdf` | `PublishOwnedSchema32 → SqlAgreementPdfRegisterCommand → SubmitPdfAsync`; exact owner/history, recovery. R47/R41, не приравнивать публикацию файла к ACK. |
| Корзина, дерево и карточка | `TrashWindow.RestoreAsync/ForgetAsync → SqlServerTrash.Restore/Forget` | `MainWindow.Trash → SqlStandaloneTrashRestoreCommand/SqlStageRestoreCommand/SqlTrashForgetCommand`; R48 реализован по исходникам. Бизнес-удаление/архив — отдельные R40–R42/R51. |
| Письма (общий архив, объект и договор) | `MainWindow.Letters_Click/ObjectLetters_Click/OpenContractDocuments → LettersWindow`: New/Copy/AttachExisting → SqlServerLetters.Save/Create; редактор Save, AddFile, Rename/Toggle/Move, Build/Release, MarkSent → SqlServerLetters.SaveCore/MarkSent; `EnsureSchema` при открытии; `LettersArchive.RestoreBackup → SqlServerLettersBackup.Restore` | Legacy записи/restore/installer защищены действующим admission; scoped writer писем не подключён, R49.03/.04/R62–63. Backup/Capture/Preview/History — чтение SQL и файловый результат, не бизнес-запись; Build публикует выпуск и регистрирует его. |
| Люди/машины, допуск и приказы | `OpenPeopleWorkspace/ObjectAccess_Click/ObjectOrders_Click/OpenObjectTool` и документные контексты; `PeopleView → SavePerson/SaveCar/SetActiveBatch/DeleteOrDeactivateBatch/Reorder/Import`; `Export_Click → RegisterExport(list)`, `OrdersWindow.Make_Click → OrderIssueService.Issue → RegisterExport(order)/WasRegistered` | Legacy only, R43.02/R46.03/R49.03/.04; retained PeopleView проверяет admission при выборе вкладки. Не считать регистрацию выдачи файла просто экспортом. |
| Метаданные навигации: пустая папка, архив КП | `MainWindow.MoveEmptyFolder → SqlServerWorkspace.SetEmptyObjectMode`; `ToggleKpArchive → SetKpArchived`; отдельные ключи dbo.meta, не только общий rev | Legacy metadata routes R49.02/R41/R63, без снятия существующих проверок. |
| Справочники организаций/тегов, каталог и цены | `WorkspaceReferenceWindows.SaveCompany/DeleteCompany/SaveTag/DeleteTag` через SqlServerWorkspaceReferenceWrites; номенклатура/перенос расценок — семейство .33 | `SqlTagUpdateCommand.Create/CreateNew/CreateDelete` есть в owned форме; другие справочники и зависимости R43/R50.04. Не дублировать их реализацию в .35. |
| История, .gmcs ссылки и локальные настройки | `HistoryWindow → SqlServerHistory.ReadSnapshot/ReadOwnedSchema32OnWorker`; `MainWindow.DocumentLinks.SaveDocumentLink → File.WriteAllText` | Чтение/локальные файлы, не самостоятельные SQL writers. Вложение/подписание/регистрация — отдельные операции выше. |
| ПТО, паспорта, металл/склад и их импорты | `WorkspaceModules.PtoAvailable/PassportsAvailable/MetalAvailable` все false; gates в MainWindow | X-DEFERRED; не включать и не считать действующими импортами. Прямые Core-входы/доказательство полноты отдельно R50.06/.07. |

Сверено 44 строки assignment .34 (23 W / 2 WR / 19 U) и 54 строки .35 (17 W / 7 WR / 30 U) **прежнего** реестра 842 кандидатов; дополнительно cross .28/.29/.33/.36, письма и PeopleAccess не потеряны. Новые `SqlExcelAppendCommand` (десять точных owners), `SqlAttachmentMetadataCommand` и `SqlAgreementPdfRegisterCommand` (по два owners) добавлены в существующий генератор правил, без wildcard исключения. `RequireIndependent` использует ExecuteNonQuery с IF EXISTS/THROW, синтаксически W, но по исходнику это guard; `WriteMarker` — реальная запись change_log, Apply передаёт DML в общий Core. U не доказывает read-only, неизвестный новый owner должен остановить генерацию. Не подделывать свежий CSV: новый полный Roslyn scan/JSON недоступен без SDK.

Проверки: вручную сверены 32 App-файла, 14 Core-файлов, дополнительно 12 XAML/route файлов; 215 совпавших точных текстовых признаков из 218 первичных проверок. Три отрицательных результата разобраны: старый private hook не вызывается из нового импорта; два импортных действия подключены программно (`EstimateView.xaml.cs`, `EstimateView.DocumentActions.cs`, `ProcurementPane.xaml.cs`), а не прямыми XAML handler. Это source audit, не runtime. [Правила](https://github.com/xBonkx/CsharpGMC/commit/ccce0fd5bff3519f247c726b2e83f52a1db3a194), [регрессия](https://github.com/xBonkx/CsharpGMC/commit/dffb6a50cfabb9104e83167f4818d5e1020f3e48). Адресный Python unittest выполнен на извлечённом точном коде функций и трёх новых правилах: PASS (14 назначений + 3 неизвестных owners, старый отчёт сохранён). Полный генератор и Roslyn не запускались. Context7 /microsoftdocs/sql-docs: OUTPUT INTO отражает after statement, до AFTER triggers; не считать картой фактически подтверждённых после триггера данных и ACK. Версия 2016 не индексирована, использованы актуальные docs. R50.05 — source inventory выполнен; R49.01 использует эту же таблицу служебных записей, остаётся зависимым от полноты R50.06/.07. R50/R49 целиком открыты. Сборка, SQL/WPF, рабочая БД, версия и релиз не затронуты.

## R50.07 — точные исключения ложных SQL-кандидатов (15.12.2026, PARTIAL)

В прежнем `build_coverage.py` весь `UpdateRestartCoordinator.cs` назначался X-FALSEPOSITIVE, поэтому новый обнаруженный SQL-writer в этом файле мог автоматически получить исключение. Теперь только `UpdateRestartCoordinator/Tick(object? sender,EventArgs e)` и `EstimateView/RestoreRejectedBulkInsert()` допускаются по точной сигнатуре и единственному уже разобранному evidence `SqlWriteLiteralCandidate:DML` с native scanner table token `close` / `rollback` соответственно. Сдвиг строки допустим; другой owner, table token, дополнительное или изменённое evidence отклоняются до открытия выходного CSV, старый отчёт сохраняется. Сверены исходные trace-сообщения и обе точные строки зарегистрированного реестра (842 кандидата). Прямой вызов `Close()` по-прежнему требует проверки транзитивного графа; X-FALSEPOSITIVE не доказывает runtime read-only. Отключённые ПТО/паспорта/металл не включались: отдельно проверены `WorkspaceModules`, `MainWindow.Pto.cs`, `MainWindow.Passports.cs`, `MainWindow.Metal.cs`, карточки и меню; внешние Core/CLI входы остаются R50.06/.07.

[Изменение генератора](https://github.com/xBonkx/CsharpGMC/commit/d086680ca70c5c7f41dcdc6eb449de8a9c19bcd4), [регрессия](https://github.com/xBonkx/CsharpGMC/commit/81fb4a054c53ff282e90fa5f272b62209987669b). Адресная Python unittest на извлечённом точном коде функции/генератора и двух применимых правилах: PASS (1 тест, 9 сценариев — две исходные сигнатуры, для каждой дополнительный ExecuteNonQuery, новая таблица и изменённая сигнатура, плюс новый метод в updater-файле). Полный репозиторный генератор, Roslyn и живой SQL/WPF не запускались: нет локального checkout/SDK. Context7 не требовался: изменение внутренних правил Python и сверка исходников, без нового внешнего API. R50.07 остаётся открытым до полноты инвентаря. Схема, рабочая БД, writers продукта, версия и релиз не менялись.

## Обновление R50 / S‑1.01, 15.12.2026, 03:30

Два запуска по этому исходному дереву: 875 C#‑файлов, 842 кандидата в 215 файлах, 26 сценариев,
те же 2 диагностические метки. JSON и CSV совпали: 302 W / 50 WR / 490 U, без неназначенных.
Создание передаётся существующему DML `SqlServerDatabase.ApplyAddPosition`, удаление собственного
корня отмечено как W, чтения точного исходного снимка и маркеров остаются U, не read-only.
Сканер 29/29, генератор 14/14, включая отказ нового неизвестного метода в тех же файлах.
Runtime, внешние клиенты и фактический SQL отдельно.

## Обновление R50 / S‑1.01, 15.12.2026, 02:30

Два запуска по этому исходному дереву: 872 C#‑файла, 837 кандидатов в 213 файлах, 26 сценариев,
те же 2 диагностические метки. JSON и CSV совпали: 300 W / 50 WR / 487 U, без неназначенных.
Точные правила охватывают пять владельцев создания договора: локальная SQL-запись маркера W,
а вызов общего `SqlServerAgreements.Save` из отдельного типа остаётся U, не read-only.
Сканер 29/29, генератор 13/13, включая отказ нового неизвестного метода в тех же файлах.
Runtime, внешние клиенты и фактический SQL не проверялись.

## Обновление R50 / S‑1.01, 15.12.2026

Два запуска по одному дереву дали одинаковые JSON и CSV: 868 C#‑файлов, 829 кандидатов в 210 файлах,
26 сценариев и прежние 2 диагностические метки. Привязка: 299 W / 49 WR / 481 U, без неназначенных
владельцев. Сканер 29/29, генератор 12/12. Шесть дополнительных владельцев относительно первого
среза ниже включают новый writer карточки, его SQL и локальные чтения native исходников. Это статический
учёт; непрямые U и внешние клиенты не считаются доказанно read-only, SQL не выполнялся.

## Обновление R50 / S‑1.01, 14.12.2026

На исходниках `5e35558a` штатный Roslyn-сканер дважды детерминированно проверил 861 C#‑файл:
823 SQL-кандидата в 209 файлах и 26 сценариев. Совпали JSON и CSV; 29/29 проверок сканера и
12/12 тестов генератора прошли. Первая привязка отказалась обработать 38 нераспределённых
владельцев. Для них добавлены точные правила по файлу и имени метода; повторная привязка покрывает
все 823 строки: W=297, WR=49, U=477. **U не означает «только чтение».** В частности, маршруты
`Apply` актов/вложений могут передавать DML другому классу; классификация владельца не меняет допуск.

- Отключённые в штатном UI ПТО, паспорта, металл/склад оставлены в X-DEFERRED; условно
  действующие письма, допуски и приказы не исключены. Проверены реальные menu/retained точки
  входа, а не только названия.
- Два диагностических `#if DEBUG` относятся только к меткам сборки: `StartupTrace.cs`
  (build-debug/build-release) и `RemoteSqlBench/Program.cs` (BuildConfiguration). Они не
  скрывают запись. Другие disabled-ветки не игнорируются автоматически.
- C#‑владельцы и правила: [кандидаты](SQL_CONCURRENCY_CANDIDATES_20261213.csv),
  [привязка](S1_COVERAGE_20261213.csv). Старый разбор ниже сохранён как историческое сравнение.

### Внешние сценарии, найденные сканером

| Класс | Пути и граница |
|---|---|
| Справка, не штатный вход | `schema_reference.sql`: SQL-образец, штатный запуск не найден. |
| X-SCHEMA, меняют схему или тестовые данные при явном запуске | `migrate_discount_v29.sql`, `migrate_ks_discount_v31.sql`, `migrate_ks_sections_v30.sql`, `proposals/agreements/expand_v32.sql` и `rollback_empty_v32.sql` в `tools/sql-migrations/`. Предложения не включены в обычный запуск. |
| X-TOOL, реальные внешние записи только для изолированных QA-фикстур | `tools/f61-lab/Run-AllBackground.ps1`, `tools/local-qa/Invoke-F61Timing.ps1`, `tools/local-qa/Invoke-ReleaseAcceptance.ps1`. Не считать только чтением и не запускать без допуска. |
| X-TOOL, выгрузка и чтение guarded demo/QA | `tools/local-qa/Invoke-LocalAcceptance.ps1`, `paired_qt_reference.py`, `python_baseline.py`. |
| X-TOOL, статические/эталонные скрипты, не штатные SQL-writers | `metarev_inventory.py`; в `tools/local-qa/`: `estimate_footer_reference.py`, `estimate_toolbar_reference.py`, `menu_inventory.py`, `navigation_glyph_reference.py`, `navigation_surface_reference.py`, `python_baseline_guard.py`, `test_legacy_storage_inventory.py`, `test_menu_inventory.py`, `test_python_baseline.py`, `test_python_baseline_guard.py`, `write_retention_matrix.py`; в `tools/sql-concurrency/`: `build_coverage.py`, `test_build_coverage.py`. |

Это полный список обнаруженных скриптов, а не доказательство отсутствия внешних клиентов или
косвенных запусков. SQL, QA-сценарии, Windows и рабочая БД не запускались. R50 остаётся PARTIAL:
нужна проверка неразрешённых цепочек и фактической доступности оставшихся входов; R74 — отдельно.

## Исторический срез: что было сделано 13.12.2026

- Реестр .01 перегенерирован штатной утилитой на текущем дереве: 810 C#-файлов src/tools, **704 владельца SQL-признаков в 180 файлах** (на `c887641e` было 751 / 661 / 156: первый новый проход707: добавилось65, исчезло19; после общего DML helper —706). Self-test утилиты 19/19; два прохода на одном дереве совпали. Диагностика прежняя — два неактивных `#if`-участка без SQL.
- Script-кандидатов стало 12 вместо 10: добавились `build_coverage.py` и его `test_build_coverage.py` (служебные названия API). Оба не выполняют SQL; прежние десять сохранены.
- Новый генератор `tools/sql-concurrency/build_coverage.py` назначает каждому владельцу реестра ровно одно назначение по явной таблице правил «файл / метод → семейство → владелец». Результат — [S1_COVERAGE_20261213.csv](S1_COVERAGE_20261213.csv), 704 строки, **неприписанных 0**.
- Генератор отказывается работать (exit 1, файл не создаётся), если у владельца нет правила, есть дубли либо компактный реестр (включая evidence) не совпадает с `inventory.json`; без аргументов — exit 2. 12/12 адресных unittest PASS: точные evidence kinds, transitive wrappers, generic sink exclusions, family overrides, deferred exclusion и отказ без перезаписи отчёта. CLI без аргументов проверен отдельно (exit 2).

Вид строки: **W** — в самом владельце есть SQL записи (ExecuteNonQuery, bulk copy, литерал DML/DDL); **WR** — своего SQL записи нет, но по имени вызывается W/WR-владелец того же файла или типа; **U** — запись не разрешена синтаксическим анализом; это не доказательство чтения. Включает чтения, guards, previews и неразрешённые вызовы writers других типов. Имена `Execute`, `Add`, `Register` не используются как sinks: первые два встречаются у коллекций и параметров, `Register` — у `SqlReadCancellation`.

## Итог по назначениям

| Назначение | W | WR | U | Файлов |
|---|---:|---:|---:|---:|
| .23 Ячейки сметы/КП | 9 | 0 | 13 | 14 |
| .24 Материалы | 3 | 0 | 2 | 4 |
| .25 Сводная | 4 | 0 | 9 | 6 |
| .26 Итоги | 15 | 1 | 13 | 9 |
| .27 Закупки: прямые правки | 5 | 0 | 14 | 10 |
| .28 Закупки: групповые процессы | 21 | 0 | 22 | 7 |
| .29 Структура позиций (включая 3 CLI Bench) | 19 | 4 | 12 | 10 |
| .30 Разделы и системы | 10 | 0 | 5 | 5 |
| .31 Этапы | 23 | 5 | 28 | 10 |
| .32 КС-2/КС-3 | 29 | 1 | 40 | 24 |
| .33 Карточки и справочники | 49 | 3 | 84 | 25 |
| .34 Импорт и массовое обновление | 23 | 2 | 19 | 12 |
| .35 Вложения и технические writers | 17 | 1 | 20 | 8 |
| .36 Undo/Redo | 9 | 0 | 9 | 7 |
| .19 Чтения (общие помощники) | 0 | 0 | 12 | 6 |
| .21 Отдельный legacy-клиент (CLI live-проверки) | 0 | 0 | 8 | 1 |
| X-DEFERRED отключённые модули | 26 | 2 | 38 | 9 |
| X-TOOL инструменты | 9 | 3 | 23 | 11 |
| X-SCHEMA миграции | 5 | 0 | 11 | 6 |
| X-MECHANISM общий механизм протокола | 9 | 0 | 13 | 8 |
| X-FALSEPOSITIVE | 2 | 0 | 0 | 2 |
| **Всего** | **287** | **22** | **395** | 180 |

Пути записи продуктовых семейств (W+WR): 253, из них больше всего у карточек (53), актов (29), этапов (28), импорта (25) и структуры (22). Неразрешённые строки продуктовых семейств: 310 (среди них есть чтения и cross-type wrappers). Колонка `Cross` привязывает каждый путь записи к scoped readback (.19) и полноте Undo (.36), а также к смежной подзадаче: `.34` у импортов, `.29` у вставки/вставки из буфера, `.21` у CLI, `.22` у runtime-DDL.

## Обоснованные исключения

- **X-DEFERRED (66).** ПТО, паспорта, металл и склад отключены решением владельца от 01.12 ([DEFERRED_PTO_METAL](DEFERRED_PTO_METAL_20261201.md)). Точки входа инвентаризованы, не включаются и не развиваются; будущий допуск потребует нового протокола. Внутри есть runtime-DDL `EnsureSchema` (металл, ПТО, паспорта).
- **X-TOOL (35).** `tools/**` без миграций: RemoteSqlBench, f61-lab, KsPilotChecks, launcher, OfficeSqlCheck — диагностические и тестовые harness, не продуктовые клиенты; исключение из продуктовых операций не является разрешением на запуск: endpoint/lifecycle каждого инструмента нужно проверять отдельно (.21/.22).
- **X-SCHEMA (16).** `tools/sql-migrations/**` — технические миграции и репетиции схемы. Это не операции пользовательского сохранения; владелец — .22 (план схемы и отката) и .21, автоматический запуск запрещён.
- **X-MECHANISM (22).** Общий механизм scoped-протокола: `SqlWriteExecutor`, `SqlWritePreparation`, `SqlWriteProtocolAdmission`, `SqlWriteProtocolSchema`, `SqlWriteReceiptStore`, `SqlWriteScopeLocks`, `SqlWriteNotificationFeed`, `SqlDmlCount`. Не пользовательская операция; владельцы — .07–.22.
- **X-FALSEPOSITIVE (2).** `UpdateRestartCoordinator.Tick` и `EstimateView.BulkInsertPreview.RestoreRejectedBulkInsert`: слова Update, rollback и Close взяты из текстов трассировки. SQL в этих методах нет (проверено по исходнику; в файле координатора нет SQL-классов).
- **.21 (8).** `GmcSmeta.Cli/SqlLive` — отдельный legacy-клиент, его live-проверки вызывают Core writers. Допуск или отказ при переключении — .21. `Bench` того же CLI пишет positions/systems сам и отнесён к .29 с перекрёстной связью .21.

## Семейство ячеек (.23) — первая полная строка матрицы

Все 9 путей с write evidence и 13 неразрешённых строк семейства перечислены. Точки входа найдены поиском вызовов в `src` на `40faeea6`.

| Путь записи | Вход | Scoped-протокол | Проверки |
|---|---|---|---|
| `SaveCell`/`SaveCellCore`, поле note | WPF `EstimateView.QueueSave.cs`; CLI `Bench` | Кандидат `position_note` (одна строка и группа до 32), смешанная группа; в WPF не включён | SqlNoteAdapterChecks, SqlNoteBatchChecks, SqlNoteHistoryChecks, SqlMixedCellChecks, SqlWriteBurstChecks |
| `SaveCell`/`SaveCellCore`, поля purchase_price, qty, price, work_price | тот же вход | Кандидаты numeric: raw-map для purchase_price и логический ключ для четырёх формульных полей. Узкий охват: без parent/children, связанных этапов, актов, закупок и выдач; производные эффекты не реализованы | SqlPurchasePriceChecks, SqlPurchasePriceKeyChecks, SqlPositionNumericChecks |
| `SaveCell`, поля name/unit | тот же вход | Нет кандидата: меняется identity, пишется `catalog_items`, пересчитывается area parent | legacy |
| `SaveSpecialCell` + `RefreshAreaParent`, поля area_manual/basis | `SaveCell` делегирует; `RefreshAreaParent` также из `SqlServerNumericPaste` | Нет кандидата: area parent меняет `qty` сводных строк | legacy |
| `SetPriceLike` | WPF `EstimateView.Cells.cs` | Нет кандидата | legacy |
| `ClearFormula` | `SqlServerEditorOps` (price, work_price) | Нет кандидата | legacy |
| `SetWorkPrice` | **вызовов из продукта нет**, используется только `tests/GmcSmeta.Pilot.E2E/PilotBatchWriteEvidence.cs` | Нет кандидата | только test harness |

Межсемейная зависимость, найденная при сверке: `SyncActWork` (пересчёт `act_lines`/`acts` после цены работы) — не локальный помощник ячеек. У него 13 вызовов из 9 файлов: акты, каталог, сводная, групповые правки, числовая и обычная вставка. По домену записываемых данных он отнесён к .32 с перекрёстной связью .23. Так же широко используется `RefreshLinkedPrices` (6 файлов; этапы, .31). Оба требуют отдельного разбора в .02, пока запись ячейки нельзя считать независимой от актов и этапов.

Undo и readback по состоянию в [профильном TODO](SQL_CONCURRENCY_TODO_20261213.md): обратные команды по собственной квитанции есть для note, purchase_price и логических ключей (.16); ограниченные originals для note и шести numeric полей читаются в position bootstrap (.19). Для name/unit, area и `SetPriceLike` scoped-кандидата нет. Перечисленные компоненты SQL-проверок входят в ProtocolProbe. Проверен сохранённый отчёт GLM: 190/190 PASS, база `66db4259` + patch `40faeea6`; fixture retained/stopped. Повторно SQL в этом этапе не запускался. Unit-наборы Core.Tests в этом шаге не запускались.

Подтверждение границы внедрения: `ContractCellSaveQueue.EnqueueScoped` не вызывается нигде в `src`; единственный экземпляр очереди создаётся в `App/EstimateView.xaml.cs` в legacy-режиме. Рабочие WPF writers на scoped-протокол не переключены.

## Как воспроизвести

Из корня checkout:

```powershell
dotnet run --project tools/sql-concurrency/SqlWriteInventory -- --self-test
dotnet run --no-build --project tools/sql-concurrency/SqlWriteInventory -- . artifacts/sql-concurrency/inventory.json
Copy-Item artifacts/sql-concurrency/inventory.csv docs/SQL_CONCURRENCY_CANDIDATES_20261213.csv
python -m unittest discover -s tools/sql-concurrency -p test_build_coverage.py
python tools/sql-concurrency/build_coverage.py artifacts/sql-concurrency/inventory.json docs/SQL_CONCURRENCY_CANDIDATES_20261213.csv docs/S1_COVERAGE_20261213.csv
```

## Границы доказательства и остаток

- Правила назначают владельца по файлу и имени метода; семейство выбрано по домену записываемых данных, а не транзитивным разбором зависимостей — это остаток .02.
- **U — не доказательство «только чтение» для всей цепочки.** Вызовы writers другого типа не разрешаются (например, `MainWindow.ExcelImport.cs::ImportExcelForObjectAsync` → `SqlServerExcelImport.Import` остаётся U), перегрузки не различаются. Такие строки помечены U своего семейства и входят в остаток .01 «связать wrappers с sinks».
- Строки «вход / протокол / Undo / readback / проверки» разобраны для .23 и [закупок/структуры .27–.30](S1_PROCUREMENT_STRUCTURE_COVERAGE_20261213.md). Остальные9 семейств и транзитивный field-level разбор открыты.
- Внешние runtime-клиенты не открывались; отсутствие внешних writers не заявляется.
- SQL, WPF, измерения и полный прогон в этом шаге не выполнялись.

Следующая конечная часть: карточки/справочники .33, затем технические lifecycle .35; закупки/структура вынесены в отдельную полную таблицу входов.

## Проверка незавершённого этапа GLM

`40faeea6` найден на origin/main; исходный SQL-отчёт и retained/stopped flags проверены. Матрица и генератор оставались незакоммиченными в другом worktree. Они скопированы без изменения оригиналов, реестр воспроизведён заново. Исправлены устаревшие числа после переноса SyncActWork к актам, недоказанная метка read-only заменена U; сравнение реестра проверяет все поля/evidence, generic sinks исключены на каждом шаге транзитивного анализа. Product source не менялся. .03 начата PARTIAL, целиком S-1 не завершён.

Shared position copy snapshot704: [реализация/проверки](S1_SHARED_POSITION_COPY_20261213.md). Относительно706 исчезли дублирующие loaders/copiers, добавлен общий helper. Именованные family entry tables остаются в профильной карте; source inventory не является доказательством scope completeness.


14.12.2026 — delta mapping in generator (full inventory not regenerated): SqlPositionOrderCommand.cs and SqlScopedOrderWrite.cs → .29/.30; SqlSectionOrderCommand.cs → .30/.29; SqlActChargeCommand.cs → .32/.26. These are narrow owned-fixture candidates, not ordinary writer coverage. Historic generated counts above and CSV remain a historical snapshot. [Evidence](S1_SCHEMA32_REVIEW_20261214.md).
