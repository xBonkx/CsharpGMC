# Приёмка SPACE-18 — локальные переопределения стилей

Дата: 10.12.2026. База: `main`, `fe7acffc`. Среда: Windows 10, 96 DPI, WPF Release.
Рабочая БД и SQL Server не открывались; все проверки выполняются на скомпилированных
ресурсах и панелях без SQL.

## Что проверялось

Исходный критерий SPACE-18: найти локальные `Setter`/атрибуты, которые перекрывают
`App.xaml`, и оставить только документированные отличия по Python. Локальный стиль
модуля должен быть самостоятельной семантической ролью, а не тенью общего стиля.

### 1. Инвентарь локальных стилей

- Общие ключи: **86** из `App.xaml` + `Theme/*.xaml` (включая `LayoutMetrics`,
  `TypographyMetrics` и другие объединённые словари).
- Модульные ключи: **132** в **18** XAML-файлах. Крупнейшие наборы:
  `EstimateViewResources` 31, `EstimateSummaryPanel` 17, `DirectorView` 15,
  `ShipmentsPane` 12, `ProcurementPane` 11, `MainWindow` 9.
- Пересечение модульных ключей с общими: **0**.
- Мёртвых модульных стилей (определён, но нигде не использован): **0**.
- `BasedOn`-ссылки на отсутствующие стили: **0**.

### 2. Исходные регрессии

`tests/GmcSmeta.Core.Tests/DesignClosureSourceTests.cs`:

- `ModuleStyleKeysDoNotShadowSharedStyles` — пересечение ключей модулей и
  `App.xaml` + `Theme/*.xaml` пусто.
- Новый `ModuleStylesAreReferencedAndBasedOnResolves` — каждый модульный стиль
  используется в XAML или коде, а каждый `BasedOn` указывает на существующий
  keyed-стиль. Проверка прошла: 11/11 `DesignClosureSourceTests`.

### 3. Runtime на скомпилированных контролах

Новый режим `--style-override-check` (`tests/GmcSmeta.App.Checks/StyleOverrideChecks.cs`)
создаёт реальные контролы без показа окна и без SQL:

| Контрол | Локальных стилей | Общих стилей reference-equal | Тень App.xaml |
|---|---:|---:|---:|
| `ProcurementPane` | 11 | 7 | 0 |
| `ShipmentsPane` | 10 | 7 | 0 |
| `DeletePositionsDialog` | 2 | 7 | 0 |
| `ArchiveYearDialog` | 1 | 7 | 0 |

Итого: **24** локальных стиля разрешаются из ресурсов своего контрола, **28**
проверок общих ключей (`PythonIconSearch`, `Segment`, `PythonToolbarButton`,
`UiMutedTextBrush`, `GridSelectionBrush`, `UiPageHeading`, `UiCaptionSize`)
возвращают тот же экземпляр, что и `Application.Current`, ни один модульный ключ
не подменяет общий стиль. Режим включён в `--offline-check`.

### 4. Визуальные доказательства

`--visual-audit <dir>` прошёл на реальном словаре ресурсов и записал PNG:
`outputs/space18/icons-raster-96/120/144dpi.png`, `glyphs-raster-96/120/144dpi.png`,
`totals-1366x768.png`, `totals-1920x1080.png`, `totals-2560x1440.png`.
Это подтверждает, что общие стили и формы рисуются из тех же ресурсов; физическая
съёмка кадров на мониторе не выполнялась.

## Фактические проверки

- `dotnet build tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release` — 0 ошибок.
- `dotnet test ... --filter "FullyQualifiedName~DesignClosureSourceTests|FullyQualifiedName~SharedSpacingOwnershipTests"` — 23/23 PASS.
- `--style-override-check` — PASS (exit 0), TSV `outputs/space18/space18-style-overrides.tsv`.
- `--visual-audit <dir>` — PASS (exit 0).
- `--offline-check` — PASS (exit 0).

## Остаток

- Физическая проверка форм на кадрах при Windows 125%/150% DPI и парная
  Python-съёмка недоступны в этой среде; вместо них — исходный аудит, runtime
  reference-equal и PNG 96/120/144.
- Полный xUnit/WPF-прогон отложен до отдельно разрешённого релиза.
