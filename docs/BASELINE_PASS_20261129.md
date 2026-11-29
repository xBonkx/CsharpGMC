# Восстановление зелёного базиса xUnit — 29.11.2026 (BASELINE-01)

Бронь zcode-cee2 / ветка work/accept-code-ready-2911-zcode-cee2. Начальное состояние main `adf27039`: полный `dotnet test GmcSmeta.slnx -c Release` — **4014/4038, 24 упавших**. Итог: **4038/4038** (0 упавших). Раннее в том же проходе починен печатный дефект ВОР (BUG-F56, fitToPage) — [97e2ff7e](https://github.com/xBonkx/CsharpGMC/commit/97e2ff7e).

## Два реальных дефекта кода

1. **BUG-F56 (печать ВОР)**: стандартный шаблон `vor_template.xlsx` нёс пустой `<pageSetUpPr/>`, из-за чего ClosedXML не включал fit-to-page (писатель пишет флаг только при `PageSetupProperties == null`); Excel печатал ВОР без «вписать в ширину» — механизм «Страница 0 / лишний номер». Шаблон пропатчен на `fitToPage="1"`; golden-чекер дополнен проверкой флага и допускает спецификационное умолчание `fitToWidth` (ClosedXML 0.104.2 опускает атрибут при `PagesWide == 1`; ECMA-376 default = 1). Golden: 36/36 PASS, файлы `*_VOR_print_*.xlsx` формируются.
2. **DEMO-пути (8.3-алиасы)**: `Path.GetFullPath` в .NET 10 молча разворачивает короткие имена компонентов, поэтому `RequireUnredirectedProfilePath` не видел 8.3-алиас и пропускал его (тест `ExistingShortAliasIsRejectedWhenVolumeProvidesOne` — «No exception was thrown»). Фикс: raw-кандидат сверяется с результатом `GetFullPath` до нормализации — расхождение = алиас = отказ. Проверено на машине с включённым 8.3 (проба: alias `7BCA1F~1\LONGFO~1`, GetFullPath разворачивает компоненты).

## Maintenance контрактов (переименования/перемещения после интеграций)

- `PtoVisualTests` — в PtoVorWindow добавлены cancellation-токены (`Sheets/Read(...,token)`, guard с `token.IsCancellationRequested`).
- `NameWrapPreferenceSourceTests` — сохранение обёрнуто в `DemoMode.ProfilePath(..., overwrite: true)`.
- `PromptDialogVisualSourceTests` — `IsDefault = allowDefault` (20954bde: у опасных массовых операций кнопка ОК не default).
- `EstimateGridGeometrySourceTests` — clamp уровня одной строкой `Math.Max(0, value is int i ? i : 0)` + шаг 14 DIP в таблице Common и fallback.
- `SystemCopyTransactionSourceTests` — сверка актуальности перенесена в `CanChangeHeader`/`CommandWriteCurrent` (ревизия == `_serverRevision` и `_publishedEstimateRevision`).
- `StagesDialogLifecycleTests` — (а) сверка rev внутри worker-записи (`SqlServerDatabase.Revision(conn) != revision`); (б) сборка формул перенесена в чистую `StageDistributionProjection` (порядок этапов сохраняется: `_formulas = stages.Select(stage => formulas[stage.Id])`).
- `KsReadCancellationTests` — кэш контекста валидируется связкой через `KsReadRevisionPolicy.CanUseCachedContext(common.Revision, connectionString, contractId, before)`.
- `OrdersInitialReadLifecycleTests` — папки приказов через demo-изоляцию (`DemoMode.Active` / `EnsureProfileDirectory`).
- `LegalNavigationIdentityTests` — тест ожидал «сырые» кавычки SQL; фрагмент приведён к экранированной форме `\"order\"` в исходнике.
- `WorkspaceNavigationTests` — выбор юрлица: `requiresLegalSelection` (`legalId is null && cards.Count > 1`) + явная ветка новой карточки в `SelectLegalCard`.
- `DataGridInventorySourceTests`, `ColumnMenuCoverageTests` — новый файл `SummaryRoundTripUi.cs` (выделен при ARCH-SIZE) зарегистрирован в инвентаре; подключён явный маршрут `TableColumnMenu.SetKey(grid, "summary_round_trip")`.
- `DesignClosureSourceTests` — литералы Thickness в `SummaryRoundTripUi.cs` заменены на `LayoutSpacing.Get(...)`: добавлены 4 ключа `LayoutSummaryRoundTrip*` в LayoutMetrics.xaml (значения прежние, визуальных изменений нет), зазор кнопок — существующий `LayoutFormFooterGap`.
- `DocumentFilePermissionSourceTests` — создание папки вложений через `EnsureProfileDirectory(folder)` (demo-изоляция), порядок «проверка архива → создание папки» сохранён.
- `DeferredGridScrollingSourceTests` — стиль DocumentTable после разделения словарей читается через `AppResourceSource.Load` (merged dictionaries), как его видит WPF.
- `SqlScalarIntegerPolicyTests` — `SqlServerShipmentPrintData.cs` больше не содержит `ExecuteScalar`; требование strict-хелпера сделано условным (файл без scalar-чтений соблюдает политику тривиально).
- `SqlServerTrashRestoreTests` — InlineData `90/5` → `90L/5L` (конвертация int→`long?` в теории).
- `EstimateHeaderToolbarParitySourceTests` — проверка файла настроек через `HasSettingsFile()`.

## Проверки

- `dotnet test GmcSmeta.slnx -c Release` — **4038/4038** (полный прогон, локальная машина Windows).
- `dotnet test tests/GmcSmeta.Core.Tests -c Release --filter …` — точечные прогоны каждой партии после правок (PtoVisual/…/ColumnMenuCoverage — 166/166, 80/80 и др.).
- KsGoldenChecks — 36/36 PASS (после фикса F56).
- SQL Pilot/GUI не входили в BASELINE-01; приёмка продолжается отдельными ID (BUG-F29…F58).
