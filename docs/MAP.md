19.12.2026 — R08: общий `SqlActChargeOriginal.DocumentOwnerEligibility` допускает штатный заполненный annex_number у MAIN/его базы ДС (nvarchar(200)); тот же predicate используют charge/quantity/signature/properties/lifecycle и legal totals. Scope.AnnexNumber/Dependencies/native proof прежние. Регрессии в KsMutationAccessSourceTests, [доказательство](S1_KS_WORKSPACE_LIFECYCLE_20261217.md#p0-обычное-основное-приложение-с-номером-19122026).

19.12.2026 — `tools/runtime-setup/Update-S01.cmd`, `Update-S01.ps1` — локальная пересборка pinned origin/main без checkout/reset/SQL; `S01UpdatePaths.ps1` — shared verified manifest, atomic current pointer и ограниченная очистка; `Launch-S01Application.ps1` — прежняя реальная Windows identity, runtime config, active-process pin. `Test-S01Update.ps1` — 9 filesystem checks без приложения/БД. [Документ](S1_HOME_RUNTIME_SETUP_20261219.md#ручная-пересборка-из-main-для-того-же-ярлыка).

19.12.2026 — R62: `SqlRuntimeInstallTarget` — exact local endpoint/server/catalog/GUID/admin capability; `SqlRuntimeInstaller` — отдельно разрешённая установка в существующую schema32 БД; `SqlRuntimeSchemaPreparation` — семь конечных проверяемых преобразований storage, без ослабления admission. `tools/runtime-setup/GmcSmeta.RuntimeSetup` — admin inspect/install/status, backup и исходный MigrationFingerprint до COMMIT. [Границы и реальный запуск](S1_HOME_RUNTIME_SETUP_20261219.md).

18.12.2026 — R62: `Db/SqlRuntimeAdmission.cs` — неизменяемый штатный launch/deployment/target/generation и runtime admission; `Db/SqlRuntimeSecurity.cs` — SQL predicate approved SID/effective rights и неисполняемый startup-ом шаблон настройки роли. `SqlWorkspaceStartupAdmission.ReadRetainedLaunchAsync` общий для fixture/runtime; прежние адаптеры и очередь не дублируются. `S01RuntimeAdmissionChecks.cs` в существующем App.Checks — отдельный no-SQL/no-WPF процессный contract; selector в Program одной строкой. [Передача/границы](S1_RUNTIME_STARTUP_20261218.md).

18.12.2026 — R30: `ProcurementPane.SupplierCreation.cs` — только получение введённого имени и общий SubmitScopedBuyPrepared; `SqlMaterialSupplierCreateCommand.Procurement.cs` — второй потребитель существующего protected supplier envelope, использующий прежние SqlProcurementFieldCommand/SqlProcurementFieldSql для закупочного DML/source/inverse, без нового adapter kind/очереди. `SqlPlainPositionRead.ProcurementKpEligibility` и opt-in ReadLegalOwner — согласованный scalar owner, прежние numeric/Materials predicates не расширены. [Критерии и проверки](S1_PROCUREMENT_FIELDS_20261213.md#s01-r30-code-ready-1812).

18.12.2026 — R22: `Db/SqlEstimateIdentityOriginal` — same-Snapshot native исходники; `SqlEstimateIdentityCommand`/`.Sql` — exact name/unit/catalog и area/qty dependencies, generated catalog artifact и собственный inverse через прежний executor. `EstimateView.IdentityCells` — только редактор/асинхронная подготовка и передача в общий FIFO; Cells/Formulas закрепляют original, ScopedDiscount публикует общий readback/history. `SaveSpecialCellCore`/`RequireAreaSummaryMutable` — выделенные прежние бизнес-операции, не второй калькулятор/очередь. [Критерии и проверки R22](S1_FORMULA_KEYS_20261213.md#s01-r22-code-ready-1812).

17.12.2026 — `Db/SqlSystemSmrTransfer.Witness.cs`: result-set source witness и native retained/KS proof существующего SMR writer; не отдельный adapter/FIFO/calculator. `SqlSchema32SmrCoverage.cs` включён в existing GroupArticleCoverage (rollback-only, пока compile-only). [R10/№575](S1_TOTALS_ARTICLES_20261213.md#s01-r10-code-ready-1712).

17.12.2026 — R09: `Db/SqlStageTargetCommand.FinancialArticles.cs` — финансовая legal identity и транзакционный native peer/storage proof; существующие `.ParentArticle`, `SqlTotalsArticleCommand` и `SqlServerStages.Money` сохраняют DML/расчёт. Шапка/Итоги и калькулятор Материалов используют отдельный article capture, lifecycle capture прежний. [Соответствие и приёмка №536](S1_TOTALS_ARTICLES_20261213.md#s01-r09-code-ready-1712).

17.12.2026 — R06: существующие `SqlActChargeCommand`/`SqlActQuantityCommand`/`SqlActAdjustmentCommand` используют общий native financial peer/storage proof и прежние бизнес-DML; `ActsEditorView.ScopedWrites` захватывает special financial capabilities, `SqlActReceiptReadback` сверяет связанную charge publication. Новых модулей/writer/очереди нет. [Соответствие и приёмка №533](S1_KS_SPECIAL_FORM_COVERAGE_20261215.md).

16.12.2026 — `Db/SqlStrictMetaRevGuard.cs`: process-local owned-only диагностический барьер SqlClient до SQL и безопасный JSONL. Включение `StartupEntryPoint`, локальный запуск/CSV/Markdown `tools/sql-concurrency/Start-S01Test.ps1`; существующие writers/очереди не меняются. [Ограничения и проверки](S01_STRICT_META_REV_20261216.md).

15.12.2026 — S-01 R36.01/.02: [SqlRootPositionInsertCommand.Membership.cs](../src/GmcSmeta.Core/Db/SqlRootPositionInsertCommand.Membership.cs) содержит capture/доказательство полного нативного дерева и восстановление order при собственной отмене; существующий SqlRootPositionInsertCommand владеет intent/созданием/журналом, а SqlServerPositions.Insert.cs — общими PlanAddPosition и ApplyAddPosition. Нового writer/очереди нет. UI: EstimateView.ScopedRootInsert.cs, существующие меню/клавиши и общий структурный readback. Подробности и ограничения — в [памятке](DEVELOPMENT_PATTERNS.md).

15.12.2026 — [Памятка повторяемых инженерных решений](DEVELOPMENT_PATTERNS.md): применимость, готовые компоненты, обязательные гарантии, ограничения и статус проверок; читать и пополнять по AGENTS.md. Текущие образцы S-01 не означают завершённую runtime-приёмку.

11.12.2026 — Ф61 PARTIAL: исправлены отказ SERV без VIEW SERVER STATE (только SELECT1 probe, без обхода resource guard), ZIP без Compress-Archive и частично перенесённое исправление. В Z:\GMC-vent\Ф61-проверка-20261211\F61-Check проверены 473 файла, зарегистрированы 6 известных обновлённых хешей, исходный манифест/логи сохранены. Полный тест не запускался; следующий шаг — 1-Check на SERV и ZIP результата. Portable build/7 report/ограниченный SQL guest probe/установка PASS; без выдачи прав, рабочего SQL, релиза; полный комплект отложен. [Отчёт](F61_SERV_FIX_20261211.md).

11.12.2026 — tools/Build-F61Portable.ps1 + tools/f61-portable: self-contained диагностический пакет Ф61, два простых запуска, отчёт задержек отдельно от корректности данных, автоархив; Pilot portable target Windows Desktop, обычный net10.0 сохранён. F61NetworkChecks определяет server-local/client topology и запрещает параллельные диагностические прогоны через session app lock в master; бизнес writers не затронуты. EstimateUiSettings имеет внутренний путь частного тестового профиля, обычный путь не меняется. [Отчёт](F61_PORTABLE_20261211.md).

[Постоянные тесты Ф61](F61_TESTS.md): сохранённые сценарии, команды продолжения и архив исходных результатов.

11.12.2026 — F61NetworkChecks/F61NetworkPriceChecks (Pilot.E2E), F61NetworkClientChecks/F61NetworkSqlTrace (App.Checks), tools/local-qa/Invoke-F61Network.ps1: отдельный ограниченный TCP-стенд на синтетической БД общего SQL, два невидимых WPF-desktop, resource guard/nonce cleanup/provider timings/Dispatcher pulses. Старый LocalDB runner и RemoteSqlBench не ослаблены; release workflow не запускает сеть. SaveSummaryCells для одиночной цены переиспользует внутренний CheckCellBaseline. [Отчёт](BUG_F61_NETWORK_20261211.md).

11.12.2026 — PERF-063 / BUG-F61 PARTIAL: по уточнению владельца перенос начинается только за отдельные шесть точек; обычные ячейки выделяют/редактируют. Ручки видны при наведении/выборе/фокусе, скрытие без сдвига номеров. WPF на частном LocalDB: routed mouse захват без сброса двух выбранных позиций, скрытая/видимая ручка, общий SQL-порядок, Undo/Redo и отзывчивость PASS; Release 0 ошибок. Адресные xUnit: 13 PASS и обновлённая геометрия отдельно 1/1 PASS. Сервер коллег не подключался, v1.35.28 без релиза/установки; полный прогон отложен. [Отчёт](MATERIALS_DRAG_20261211.md).

11.12.2026 — PERF-063 / BUG-F61 PARTIAL: добавлено перетаскивание основных строк Материалов с общим SQL-порядком через существующую фоновую FIFO/CAS/Undo/readback; Смета принимает захват отображаемой ячейки, общий индикатор с подписью и автопрокруткой. Ограничение GmcSmetaPilot_* сохранено. Release-сборки 0 ошибок; 61/61 адресных xUnit; изолированный WPF/2501 строка: верх/низ цели, группировка, независимая запись, отзывчивость при блокировке, SQL-порядок, Undo/Redo, прокрутка PASS; итоговый рендер проверен. Физический жест/DPI/LAN остаются; v1.35.28 не менялась, не опубликовано/не установлено, полный прогон отложен до выпуска. Отчёт: [MATERIALS_DRAG_20261211](MATERIALS_DRAG_20261211.md).

11.12.2026 — BUG-F61 PARTIAL: первый ограниченный замер на частном LocalDB, два синтетических документа по 2501 строке. 40 измеряемых сохранений: независимые документы/строки PASS, настоящий конфликт одной ячейки защищён. Сохранение медиана 59.6–75.1 мс, максимум 145.3 мс; это не замер сети/WPF. БД/экземпляр удалены, рабочий сервер не подключался. Добавлена воспроизводимая оснастка; v1.35.28 без изменения/релиза. Полный прогон отложен до выпуска. Подробности: [BUG_F61_TIMING_20261211](BUG_F61_TIMING_20261211.md).

08.12.2026 — CrashJournal/ErrorJournalReport: локальная безопасная аварийная запись, retention и объединённое чтение с ErrorLog. App.ErrorJournal/ApplicationErrorJournal подключают наблюдателей до XAML; ErrorJournalWindow показывает/копирует отчёт, MainWindow.Navigation больше не открывает старый TEMP-файл. ErrorJournalChecks и CrashJournalTests без SQL; Collect-GmcClientCrash CMD/PS1/README — переносимый сбор Windows/WER на конкретном клиенте. [Описание](ERROR_JOURNAL_AND_CRASH_20261208.md).

08.12.2026 — EstimateView.CostSummary.Markup.cs объединяет модальный и прямой процент; SummaryMarkupInput — общий парсер −100…10000; SummaryMarkupCellChecks / --summary-markup-cell-check — настоящий OneWay-редактор и signed guard без SQL. [BUG-F62](BUG_F62_DIRECT_SUMMARY_MARKUP_20261208.md).

08.12.2026 — CellWriteBaseline / SqlServerDatabase.CellConcurrency: исходные поля и зависимости из revision-fenced чтения, compare-and-set в транзакции SaveCell, продвижение только своего поля. EstimateView.QueueSave хранит receipt revision и передаёт Undo на Dispatcher; загрузчик публикует baseline вместе со сметой. Новые профильные --concurrent-cell-check в Pilot.E2E и App.Checks: nonce-база/два WPF-процесса/вставка, без рабочей БД. [Отчёт](BUG_F61_CONCURRENT_CELLS_20261208.md).
04.12.2026 — DocumentHeaderGlyphChecks.cs / --document-header-glyph-check: исходные вкладки с реальными ресурсами без SQL-owner, выбор через UI Automation, состояния/цвета/gap/шрифт/прокрутка/подсказки; маршрут включает существующую проверку изоляции кешированных вкладок. [приёмка HDR-10/11/12](DOCUMENT_HEADER_GLYPHS_ACCEPTANCE_20261204.md).

04.12.2026 — ToolbarIconChecks.cs / --toolbar-icon-check: настоящие скомпилированные панели без Owner/SQL, изолированные профили, исходные Button отчётов без экспорта и host шапки; 18 конфигураций панелей, 63 PNG и metrics.json. [приёмка ICON-06/08/14](TOOLBAR_ICONS_ACCEPTANCE_20261204.md).

04.12.2026 — NavigationSurfaceChecks.cs / --navigation-surface-check: изолированный SQL-free host с ресурсами настоящего MainWindow, измерения дерева/поиска/шапки и SVG-пары; navigation_surface_reference.py — свежий Qt offscreen-эталон. [приёмка семи NAV](NAV_SURFACE_ACCEPTANCE_20261204.md).

04.12.2026 — SqlServerTrash.KpSourceLinks.cs: единственная политика допустимой legacy-ссылки на КП, типизированный snapshot/capture/validate/detach/restore. DeletePreview использует ту же политику; TrashRestoreSafety проверяет форму kp_source_links. KpDeleteLinkChecks — отдельный --kp-delete-link-check с синтетической SQL-базой; общий PilotRunner не запускается. [BUG-F60](BUG_F60_KP_SOURCE_DELETE_20261204.md).

04.12.2026 — NavigationGlyphChecks + --navigation-glyph-check: профильная приёмка реального sidebar без SQL; navigation_glyph_reference.py получает свежий Qt-эталон из origin/main, сохраняет размеры QToolButton и PNG. [Приёмка NAV-02/03](NAV_02_03_ACCEPTANCE_20261204.md).

04.12.2026 — Build-ReleasePackage.ps1 объединяет автономные приложение и WPF-host с проверкой одинаковых runtime-файлов; bootstrap/Bootstrap.cs (Windows Framework) — маленький внешний вход, запускающий WPF-host из текущего/предыдущего пакета. publish-release.ps1 и csharp-release.yml вызывают общий сборщик. Test-SingleReleasePackage проверяет хеши, извлечение и структуру; Invoke-IsolatedWpf принимает путь EXE для app-local runtime проверки. Фон только GroupButton/SortButton переключён на DocumentEstimateTool. [Приёмка](BUTTONS_SINGLE_RELEASE_20261204.md).

04.12.2026 — KsTreeDragFeedback.cs: полупрозрачная копия заголовка и прокрутка дерева КС; синий маркер остаётся в EstimateInsertionAdorner. AllContractActsWindow.Groups связывает цель с родительской КС-3; локальный AdornerDecorator в XAML. KsTreeDragChecks включён в offline WPF и отдельный --ks-tree-drag-check. [Приёмка](KS_TREE_DRAG_20261204.md).

04.12.2026 — `DocumentTabScopeChecks.cs` извлекает три полосы вкладок из актуального EstimateView.xaml и проверяет две кешированные копии в одном WPF-окне без SQL; включён в полный offline-набор и отдельный `--document-tab-scope-check`. Явные GroupName удалены из трёх полос, группировка ограничена родительской панелью. Из SqlServerExcelImport удалён дополнительный запрос к истории цен. [Приёмка](TAB_SELECTION_IMPORT_PRICES_20261204.md).

04.12.2026 — `SqlServerDatabase.CollapseAreaInTransaction` разделяет исполнение сворачивания между обычной командой и новой загрузкой Excel без промежуточного COMMIT; `AreaCollapsePlan.RemapOriginalLocation` сохраняет обратимость при новых ID корзины. Оснастка: `ExcelScheduleParityChecks`, `ExcelScheduleParityTests`, `PilotExcelScheduleParity`. [Приёмка импорта](EXCEL_IMPORT_PYTHON_PARITY_20261204.md).

02.12.2026 — Новые модули: EstimateView.Materials.Undo (общий writer/снимки), EstimateView.CostSummary.Queue (последовательный фон/прогноз/восстановление), ObservablePresentationRow (уведомления без влияния на равенство), SqlServerCostSummary.Preview (общий finalizer), SqlServerSuppliers (имена справочника). MaterialUndoAcceptanceChecks/PilotMaterialUndoAcceptance — приёмка SQL/WPF/кэша на nonce-базе. [Карта изменений](INTERACTION_UNDO_SUMMARY_20261202.md).

02.12.2026 — `LauncherUpdatePolicy.cs`: политика меток лаунчера/legacy fallback; `Get-LauncherSourceHash.ps1` и `Write-ReleaseChecksums.ps1`: общие вычисление метки и четыре вложения. `Test-LauncherUpdatePackaging.ps1`: изолированная проверка упаковки. GridEditInteraction открывает две цены MaterialsGrid одним щелчком, GridEditingChecks проверяет настоящий шаблон. [AUTOUPDATE-LEAN-01 / MATERIAL-INPUT-01](AUTOUPDATE_LEAN_20261202.md).

02.12.2026 — `src/GmcSmeta.App/SupplierCompletion.cs`: общий редактор автодополнения поставщика в материалах, сводной и закупках. RateTransfer читает/переносит поставщика в общей транзакции цен. Новая оснастка: SupplierRateTransferTests, расширение GridEditingChecks, PilotSupplierTransferAcceptance. [Устройство и проверки SUPPLIER-UX-01](SUPPLIER_UX_20261202.md).

01.12.2026 — `SqlServerUndo.Stages.cs`: контекст зависимостей дочернего этапа в снимке Undo и его проверка без восстановления полного КП/соседних этапов. `SqlServerStages.Undo.cs`: штатные права этапа, проверка распределения и синхронизация остатка внутри транзакции Undo. В `SqlServerUndo.cs` сохранён общий Restore, добавлены две точки этапной проверки. Оснастка: `PilotStageUndoAcceptance.cs` и `StageUndoAcceptanceChecks.cs`. [STAGE-UNDO-01](STAGE_UNDO_FIX_20261201.md).

01.12.2026 — `src/GmcSmeta.App/WorkspaceModules.cs`: единая доступность отложенных АОСР/ПТО, паспортов и металла; MainWindow скрывает команды и проверяет запуск независимо от старых настроек. `tests/GmcSmeta.App.Checks/DeferredWorkspaceModulesChecks.cs`: реальная WPF-проверка без SQL/Show. [Архив области](DEFERRED_PTO_METAL_20261201.md).

01.12.2026: `tests/GmcSmeta.App.Checks/MetalReportAcceptanceChecks.cs` — отдельная синтетическая SQL/Excel-приёмка экспорта склада (`--metal-report-acceptance`), два клиента и защита существующего файла. [Доказательства](ACCEPTANCE_BUGF32_20261201.md).

30.11.2026: `KsCreateActDialog.cs` — дата/период до создания КС; `Domain/KsCreationPeriod.cs` — проверка периода; `SqlServerActs.Create` принимает его в существующий INSERT. [Проверки и права КС](KS_UI_LOCK_FIX_20261130.md).

30.11.2026: `KsStandardFormLayout.cs` + `ks_standard_template.xlsx` — оформление обычного Excel-бланка поверх существующих финансовых формул; `KsR4FormLayout.cs` — сохранение печати/высот отдельной формы `r4`; `KsPrintedRequisites.cs` — шапка, роли и короткие имена подписантов. [Проверки и границы](KS_EXCEL_FORM_PARITY_20261130.md).

# Карта самостоятельных договоров и миграции (27.11.2026)

- `EstimateView.SectionOrder.cs`: команды вверх/вниз для разделов; вычисляет соседа в UI-потоке, вызывает существующие DragSystem/DragSubsection через штатную очередь записи. Не отдельный сервис; небольшой partial существующего редактора.

- `SqlServerAgreements.cs`: юридические реквизиты, проверка, запись и явные связи документов.
- `SqlServerAgreementFiles.cs`: новые неизменяемые подписанные PDF договора, SHA-256; старые вложения отдельно.
- `AgreementCardView.xaml`, `.Legal.cs`: встроенное редактирование, выбор нескольких договоров, сроки, подписи, PDF.
- `ContractDialog.Legal.cs`: выбор юридического договора и собственного номера приложения.
- `SqlServerWorkspace.AgreementCard.cs`: согласованный снимок и единая транзакция сохранения карточки.
- `KsLegalRequisites.cs`, `KsPrintedRequisites.cs`: основной договор и отдельные ДС для печати.
- `SqlServerKsPrintData.cs`: пакет печати с явными юридическими источниками; финансовая группировка прежняя.
- `GmcSmeta.AgreementMigration`: backup/restore, аудит, транзакционная миграция, backfill, контроль неизменности и приёмка.
- `proposals/agreements/*.sql`: согласованный DDL 32 и пустой обратный скрипт; запускаются отдельным мигратором.
- `BackgroundAgreementChecks.cs`, `BackgroundEstimateChecks.cs`: фоновые Windows-проверки без мыши пользователя.

Остальная архитектура описана в существующих профильных документах; это карта нового блока, не полный каталог программы.

08.12.2026 — SummaryReleaseChecks: WPF direct markup→SQL→confirmed systems transfer→visible Totals, вызывается только GMC_F61_RELEASE_SUMMARY=1 на nonce-базе. ConcurrentCellChecks/Program допускают приватный LocalDB; расширенный override ограничен GmcRelease+master. ErrorJournalWindow использует общие LayoutMetrics. [v1.35.2](RELEASE_V1_35_2_20261208.md).


17.12.2026 — S-01 R08/№535: SqlActLifecycleCommand/SqlActSignatureCommand/SqlActPropertiesCommand/SqlKsGroupCommand используют общий native graph в SqlActChargeCommand и потоковое сохранение native text в SqlNativeValueWitness; ReadCancellation сохраняет Default и допускает SequentialAccess. Новый модуль только проверочный: tests/GmcSmeta.Pilot.E2E/SqlSchema32ActLifecycleCoverageChecks.cs, hook существующего Pilot, rollback-only, только компиляция. [Маршруты и проверки](S1_KS_WORKSPACE_LIFECYCLE_20261217.md).
