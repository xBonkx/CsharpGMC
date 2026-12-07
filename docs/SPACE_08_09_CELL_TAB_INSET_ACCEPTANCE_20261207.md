# SPACE-08 / SPACE-09 — cell and tab inset acceptance (07.12.2026)

## Scope

- **SPACE-08** — DataTemplate and table-cell content: cell padding, ElementStyle
  margin, inline TextBlock, editor; width, alignment, trimming and display/edit
  text.
- **SPACE-09** — TabControl/TabItem: shared `PythonTabbedPane` keeps `Padding=0`,
  the body adds no second margin, the TabControl registry uses the shared header,
  and outer gaps stay outside the pane.

Python reference: `kp_editor.py` (`QTableView` item padding and money/note
delegates) and `theme.py` (`QTabWidget` pane, `QTabBar` header geometry).

## Implementation

- `EstimateViewResources.xaml`
  - `EstimateCell` (based on `PythonGridCell`) owns `Padding=4,4`; the cell
    template border uses `Padding="{TemplateBinding Padding}"`, so display and
    edit share one inset.
  - `Money` is `Stretch` + `TextAlignment=Right` with `Margin=0`; `CenterCell`
    is centered; `EstimateTextCell` is stretched with `Margin=0`;
    `EstimateNoteDisplay` adds `TextTrimming=CharacterEllipsis` and the muted
    foreground without adding spacing.
  - `EstimateGridEditor` keeps `Padding=0` / `Margin=0`; money and centered
    editors only change `TextAlignment`, they do not add a second inset.
  - The implicit `DataGridColumnHeader` keeps `Padding=6,8`, `MinHeight=31`
    and inherits `ReportGridHeader`; centred/money headers only change content
    alignment.
- `Theme/GridAndTabStyles.xaml`
  - `PythonTabbedPane`: `Padding=0`, body border `Margin` = shared
    `LayoutAuxTabPaneOverlap` (`0,-1,0,0`), body padding is the template-bound
    zero, and `PART_SelectedContentHost` has no `Margin`.
  - `PythonSecondaryTab`: only `Padding` = `LayoutAuxTabHeaderPadding` (14,7),
    no `Margin`; the underline border uses `Padding="{TemplateBinding Padding}"`.
  - Every `TabControl` in `src/GmcSmeta.App/**/*.xaml` uses the shared style;
    no `TabItem` declares a local `Padding` or `Margin`.

Chosen 14/7 header padding and the one-DIP body overlap are the existing WPF
adaptations already used by the auxiliary editors; they are not claimed as exact
Qt pixel equality.

## Verification performed

1. `dotnet build GmcSmeta.slnx -c Release --nologo` — success, 0 errors.
2. `dotnet test tests\GmcSmeta.Core.Tests\GmcSmeta.Core.Tests.csproj -c Release
   --no-build --filter "FullyQualifiedName~CellAndTabInsetSourceTests"` — 3/3
   pass:
   - `EstimateCellsOwnOneInsetInDisplayAndEdit`
   - `SharedTabPaneOwnsHeaderAndBodyInsets`
   - `EveryTabControlUsesTheSharedPaneWithoutLocalTabInsets`
3. Offline WPF fixture
   `tools\local-qa\Invoke-IsolatedWpf.ps1 -Mode '--cell-and-tab-inset-check'` —
   PASS:
   - Estimate cell: 4/4 display inset, money right/stretch with zero margin,
     content width one 4-DIP inset inside the 180-DIP cell, display and edit
     text identical, editor zero padding/margin, header 6/8 with no second
     presenter inset.
   - Long note: full text retained, `CharacterEllipsis`, muted foreground,
     stays inside its host.
   - Tab pane: `Padding=0`, header 14/7, adjacent headers have a 0-DIP extra gap,
     body border `0,-1,0,0`, body padding 0 and content presenter margin 0.
   - Render evidence produced at 96/120/144 DPI in `outputs/space08_09/`
     (`space08-estimate-cells*.png`, `space09-tab-pane*.png`).
4. `git diff` reviewed for the two new test files and the `Program.cs`
   dispatch; no application source, database, calculation, SQL or release
   changes were needed for this block.

## Remaining limitations

- Physical Windows display at 125%/150% scaling was not re-checked on hardware;
  only 96/120/144 DPI renders were produced. This is recorded as deferred, not
  claimed as passed.
- Paired Python visual comparison is unavailable in this checkout (no local
  Python reference run); the criteria were checked against the documented
  Python values and the WPF adaptation notes above.
- The full xUnit/WPF suite was not run; it remains deferred until an explicitly
  approved release.
- Other open SPACE IDs (02, 03, 04, 05, 15, 17, 18, 22) are untouched by this
  block.

## Result

SPACE-08 and SPACE-09 meet their original criteria on the measured surfaces.
Marked DONE in the tracking documents with this acceptance as evidence.
