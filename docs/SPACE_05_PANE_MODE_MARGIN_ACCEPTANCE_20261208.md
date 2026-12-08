# SPACE-05 — DONE, 08.12.2026

Проверено на C# main `1b3d4629` с правками этого блока. Рабочая БД не открывалась, SQL не выполнялся; та же панель меряется офлайн через `Border` (событие `Loaded` не наступает), production-код и версия не менялись.

## Исходный критерий

**SPACE-05:** Различать embedded `UserControl` и standalone `Window`. Procurement/Shipments/Cost используются и встроенно, и в отдельных окнах; host задаёт внешнее оформление по режиму и не удваивает margin при переиспользовании.

## Реализация (уже была в коде)

Одна и та же live-панель (`CostSummaryPane`, `ProcurementPane`, `ShipmentsPane`) берёт внешний отступ из **динамического** ресурса:

| Панель | Ключ | Embedded (LayoutMetrics) |
|---|---|---|
| `CostSummaryPane` | `LayoutCostPaneMargin` | `24,6,24,14` |
| `ProcurementPane` | `LayoutProcurementPaneMargin` | `24,6,24,14` |
| `ShipmentsPane` | `LayoutShipmentsPaneMargin` | `24,6,24,14` |

Standalone-окна переопределяют **тот же ключ** локально на диалоговый отступ:

| Окно | Ключ | Override |
|---|---|---|
| `CostSummaryWindow` | `LayoutCostPaneMargin` | `22,18,22,16` |
| `ProcurementWindow` | `LayoutProcurementPaneMargin` | `22,18,22,16` |
| `ShipmentsWindow` | `LayoutShipmentsPaneMargin` | `22,18,22,16` |

`{DynamicResource}` (а не `StaticResource`) — принципиально: только динамическая ссылка видит `Window.Resources`-override, не ломая embedded-значение. Встроенные хосты `ContractProcurementPanel`/`ContractShipmentsPanel`/`ContractActsPanel` margin не задают.

Acts: `ContractActsWorkspace` применяет `LayoutEmbeddedPageMargin` (`24,6,24,14`) ровно один раз, а корень `ActsEditorView` собственного page-margin не имеет — поэтому повторное использование в `ActsWindow` не удваивает отступ.

## Результат измерений (900×640 DIP)

| Режим | Панель | resolved | root width×height | inset |
|---|---|---|---|---|
| embedded | cost | 24,6,24,14 | 852×620 | ровно 24/6/24/14 |
| standalone | cost | 22,18,22,16 | 856×606 | ровно 22/18/22/16 |
| embedded | procurement | 24,6,24,14 | 852×620 | ровно 24/6/24/14 |
| standalone | procurement | 22,18,22,16 | 856×606 | ровно 22/18/22/16 |
| embedded | shipments | 24,6,24,14 | 852×620 | ровно 24/6/24/14 |
| standalone | shipments | 22,18,22,16 | 856×606 | ровно 22/18/22/16 |

`900 − 24 − 24 = 852`, `640 − 6 − 14 = 620`; `900 − 22 − 22 = 856`, `640 − 18 − 16 = 606` — отступ применён один раз, без удвоения.

## Проверки

| Проверка | Результат |
|---|---|
| Release build `GmcSmeta.App.Checks` | **0 ошибок** |
| `SharedSpacingOwnershipTests` (включая новый `PaneMarginIsDynamicAndHostScopedForEmbeddedAndStandalone`) | **12/12 PASS** |
| `--pane-mode-margin-check outputs/space05` | **PASS** на 900×640 DIP |
| `--offline-check` (весь offline-набор WPF) | **PASS**, новая проверка включена |

Команды:

```powershell
dotnet build tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release

dotnet test tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj -c Release `
  --filter "FullyQualifiedName~SharedSpacingOwnershipTests"

tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe `
  --pane-mode-margin-check outputs/space05

tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe --offline-check
```

## Доказательства

- `outputs/space05/space05-pane-margins.txt` — 6 строк (embedded/standalone × cost/procurement/shipments).

## Что добавлено

- `tests/GmcSmeta.App.Checks/PaneModeMarginChecks.cs` — офлайн-замер скомпилированных панелей и окон без SQL.
- CLI-флаг `--pane-mode-margin-check`, включён в `--offline-check`.
- Source-guard `PaneMarginIsDynamicAndHostScopedForEmbeddedAndStandalone` (динамический ключ панели, override окна на 22,18,22,16, embedded-дефолт 24,6,24,14, Acts без двойного отступа).

## Остаток

- Проверка выполнена на скомпилированных контролах без показа окна и без SQL; физические 125/150 % DPI и парная Python-визуальная приёмка не выполнялись.
- Полный прогон xUnit/WPF отложен до отдельно разрешённого релиза.
