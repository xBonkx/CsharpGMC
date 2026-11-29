# PERF-042.01 — полный инвентарь DataGrid (29.11.2026)

Status: **CODE READY**, source audit only. Parent PERF-042 remains PARTIAL until actual Windows measurements (PERF-042.03).

## Coverage and rules

Pinned scan: `42a2ef45cb9f6f077732e81d725a39fc6193af17`. Recursive Git tree was not truncated. All 46 tracked application XAML and all 260 tracked application C# files were fetched against that SHA; returned blob SHA matched the tree for every file. XAML declarations were enumerated, hosts and style chains inspected; C# creation/factory candidates were scanned and checked against the earlier grouped/dynamic audit in PERF-042.02. This is a lexical source inventory, not proof of realized WPF containers or of arbitrary reflection-generated controls.

- 45 XAML DataGrid declarations in 29 files; 17 files contain no DataGrid declaration.
- 15 direct/target-typed construction sites in 14 C# files; 18 concrete usage sites after expanding the shared factories (PeopleImport NewGrid twice, WorkspaceWindowUi.Table three times).
- GridEditInteraction / GridSortInteraction register class handlers; SummaryHeaderBands declares a DataGrid dependency property: not additional instances.
- DocumentTable sets row and column virtualization, IsVirtualizing, Recycling, pixel scroll, CanContentScroll; MetalWarehouseWindow's local implicit DataGrid style inherits it. Explicit local flags take precedence. For local grids with omitted IsVirtualizing/CanContentScroll, the ordinary WPF DataGrid theme defaults apply; source audit does not claim that a runtime theme/host cannot override these. No blanket layout or style replacement.
- DirectorGrid now explicitly sets IsVirtualizing=True and CanContentScroll=True in addition to its existing row/column flags and Recycling. This integrates the Director-only remainder of the earlier unmerged patch; the spec preview/history portion is already integrated in PERF-042.02. No changes to columns, handlers, money, storage or UI layout.

## Static routes

| XAML | Grid | Bounded host / exception | Policy |
|---|---|---|---|
| ActsEditorView.xaml | ActGrid | 3* row (row 3, star) | local |
| AgreementCardView.xaml | SourceGrid | MaxHeight 240 inside outer scroll | local |
| AllContractActsWindow.xaml | ActListGrid | finite window / final dock fill | local |
| CompareDialog.xaml | CompareGrid | star row 4 | DocumentTable |
| ContractActsWorkspace.xaml | SummaryGrid | star row 0 | local |
| ContractActsWorkspace.xaml | ExtraGrid | Height 90, MaxHeight 240 | local |
| CostSummaryPane.xaml | MaterialsGrid | star row 1 | local |
| CostSummaryPane.xaml | SmrWorkGrid | 3* row 1 | local |
| CostSummaryPane.xaml | SmrExpenseGrid | star row 3 | local |
| CostSummaryPane.xaml | SummaryGrid | star row 1 | local |
| CostSummaryPane.xaml | TotalsGrid | compact Auto row; fixed articles | local / fixed |
| DirectorView.xaml | DirectorGrid | star row 3 inside frames | local; explicit logical scroll added |
| EstimateMaterialsPanel.xaml | MaterialsGrid | star row 2 | local |
| EstimateSummaryPanel.xaml | SummaryGrid | clipped grid, finite star host | local |
| EstimateTotalsPanel.xaml | TotalsGrid | outer scroll + StackPanel; fixed articles | local / fixed exception |
| EstimateView.xaml | EstimateGrid | final DockPanel fill; toolbar scroll is sibling | local |
| HistoryWindow.xaml | HistoryGrid | star row 2 | DocumentTable |
| Ks3ReportWindow.xaml | PreviousGrid | finite row 3 / dock fill | local |
| KsGroupReportWindow.xaml | ActGrid | 2* row / dock fill | local |
| KsGroupReportWindow.xaml | PreviousGrid | 1* row / dock fill | local |
| LetterEditorWindow.xaml | FilesGrid | tab / final dock fill | DocumentTable |
| LettersWindow.xaml | LetterList | finite window Grid | DocumentTable |
| MetalWarehouseWindow.xaml | StockGrid | star row 2 | local style → DocumentTable |
| MetalWarehouseWindow.xaml | PlaceGrid | finite tab | local style → DocumentTable |
| MetalWarehouseWindow.xaml | MaterialObjectsGrid | finite tab | local style → DocumentTable |
| MetalWarehouseWindow.xaml | ObjectsGrid | finite tab | local style → DocumentTable |
| MetalWarehouseWindow.xaml | JournalGrid | final dock fill | local style → DocumentTable |
| MetalWarehouseWindow.xaml | LotsGrid | final dock fill | local style → DocumentTable |
| PassportsWindow.xaml | PassportList | fixed 190 row | DocumentTable |
| PassportsWindow.xaml | EquipmentGrid | tab / final dock fill | DocumentTable |
| PassportsWindow.xaml | PointsGrid | tab / final dock fill | DocumentTable |
| PeopleWindow.xaml | PeopleGrid | 3* row / dock | DocumentTable |
| PeopleWindow.xaml | CarsGrid | 1* row / dock | DocumentTable |
| ProcurementPane.xaml | BuyGrid | star row 2; grouped | local |
| ProcurementPane.xaml | MovementHistoryGrid | Height 155 | local |
| PtoEditorWindow.xaml | WorksGrid | tab / final dock fill | DocumentTable |
| PtoEditorWindow.xaml | FilesGrid | tab / final dock fill | DocumentTable |
| PtoWindow.xaml | Packages | finite grid / fill | DocumentTable |
| RateTransferDialog.xaml | PreviewGrid | star row 3 | DocumentTable |
| ReplaceDialog.xaml | PreviewGrid | star row 3 | DocumentTable |
| ShipmentsPane.xaml | LinesGrid | star row 4; grouped | local |
| StageLinksDialog.xaml | LinksGrid | star row 1 | DocumentTable |
| StageSystemsMoneyDialog.xaml | SystemsGrid | star row 1 | DocumentTable |
| StagesDialog.xaml | StagesGrid | star row 2 | DocumentTable |
| TrashWindow.xaml | TrashGrid | star row 2 | DocumentTable |

**Fixed-size exception:** SqlServerCostTotals constructs exactly seven fixed article lines (mat, smr, pnr, trans, consumables, other, reserve). Estimate totals adds one total plus up to two VAT rows; these are not the estimate positions. The compact totals grids intentionally have internal vertical scroll disabled; EstimateTotalsPanel uses its external scroll host and five fixed columns. No need to introduce nested scroll or virtualize an unbounded list of positions here. If the projection becomes arbitrary-size, re-audit this exception. AgreementCardView is explicitly bounded by MaxHeight even though inside a scrolling card. Grouped procurement/shipment use star hosts, logical scrolling, Recycling, IsVirtualizingWhenGrouping and ItemsPresenter (covered separately by PERF-042.02).

Zero-grid XAML: ActsWindow, App (style declarations only), ArchiveYearDialog, ConfirmDeleteDialog, ContractDialog, CostSummaryWindow, DeletePositionsDialog, KsRequisitesWindow, MainWindow, ObjectDialog, OrdersWindow, ProcurementWindow, ShipmentsWindow, StageMoneyDialog, Theme/LayoutMetrics, Theme/ToolbarIcons, Theme/TypographyMetrics. Window wrappers reuse their pane/control rather than declaring extra grids.

## Dynamic usage

Line numbers refer to the pinned audit SHA, not future source revisions.

| C# creation / consumer | Grid | Host | Policy |
|---|---|---|---|
| ActSectionAmountsDialog.cs:17 | _grid | final dock fill | StyleTable / DocumentTable |
| AttachmentWindow.cs:58 | _grid | final dock fill | StyleTable / DocumentTable |
| CatalogPickerWindow.cs:48 | _items | final dock fill | WorkspaceWindowUi.Table |
| EstimateView.SpecUpdate.cs:232 | grid (preview) | final fill | explicit flags |
| EstimateView.SpecUpdate.cs:356 | table (history) | star row 0 | explicit flags |
| ExcelExistingUpdatePreviewWindow.cs:55 | _grid | final dock fill | StyleTable / DocumentTable |
| ExcelImportPreviewWindow.cs:66 | _table | 3* row 2 | StyleTable / DocumentTable |
| MetalDialogs.cs:283 | grid (opening preview) | final dock fill | StyleTable / DocumentTable |
| MetalRegisterWindow.cs:361 | _table | finite sheet/tab; final dock | DocumentTable |
| PeopleImportPreviewWindow.cs:20,30 | _people | tab child / final dock | NewGrid → StyleTable |
| PeopleImportPreviewWindow.cs:21,30 | _cars | tab child / final dock | NewGrid → StyleTable |
| ProcurementMovementDialog.cs:143 | _grid | star row 2 | ProcurementDialogChrome.Table |
| ProcurementRequestDialog.cs:137 | _grid | star row 3 | ProcurementDialogChrome.Table |
| ProcurementShopOrderPreview.cs:79 | _grid | star row 2 | ProcurementDialogChrome.Table |
| PtoCertificatesWindow.cs:21 | _grid | final dock fill | DocumentTable |
| PtoVorWindow.cs:23 | _preview | final dock fill | DocumentTable |
| WorkspaceQueryWindows.cs:96,288 | _items | 3* row / catalog | WorkspaceWindowUi.Table |
| WorkspaceQueryWindows.cs:96,289 | _history | 2* row / catalog | WorkspaceWindowUi.Table |

Shared factories and grouped/dynamic policy were already addressed in PERF-042.02; no duplicate redesign. GlobalSearch uses a ListBox, outside this DataGrid inventory. All dynamic routes use DocumentTable (including the shared chrome/factories) or the explicit spec preview/history virtualization flags.

## Regression and acceptance

DataGridInventorySourceTests records the XAML identities, effective local/inherited row/column/Recycling source policy, no explicit false content-scroll/virtualization, shared style, Director-specific flags, compact totals exception and the dynamic construction/factory counts. Source tests authored, not executed here. The exact constructor-count guard is intentionally a prompt to audit a new construction site, not a ban on adding grids. Existing grouped/dynamic Windows fixture is retained. Actual container counts, group expand/collapse, scrolling/editing/selection, DPI and 300/2500/10000/25000-row checks remain PERF-042.03. No build, Windows GUI, SQL, database or release operation performed.
