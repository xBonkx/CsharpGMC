# SPACE-17 — DONE, 09.12.2026

Проверено на C# main `5c62522f` с правками этого блока. Рабочая БД не открывалась, SQL не выполнялся; версия и релиз не менялись.

## Исходный критерий

**SPACE-17:** Влияние теней на интервалы. Сравнить визуальные края и фактические границы карточек, `DropShadowEffect` blur/shadow depth; не считать тень отдельным layout margin.

## Что проверено

Каждая тень в приложении классифицирована по владельцу визуального корня:

| Место | Значения | Владелец | Margin |
|---|---|---|---|
| `PythonTile` (Theme/TileAndFilterStyles.xaml:16) | 18 / 2 / 270 / 0.06 / `#0F172A` | карточка страницы | нет, `Padding` = `LayoutTilePadding` 16,11 |
| `DirectorTableFrame` (DirectorView.xaml:70) | 20 / 2 / 270 / 0.047 | табличная карточка | нет, `Padding=0` |
| `ObjectTileShadow` (MainWindow.xaml:232) | 18 / 2 / 270 / 0.063 | плитка объекта | нет |
| `DocumentCardButton` / `CardBorder` (MainWindow.xaml:249) | 20 / 2 / 270 / 0.055 | карточка документа | `0,0,12,12` — сеточный зазор между карточками, не тень |
| `ProcurementPane` popup (ProcurementPane.xaml:221) | 12 / 3 / 270 / 0.18 | popup-оверлей | нет; позицию задаёт `Popup` |
| `MenuPopupChrome` (Theme/MenuStyles.xaml:20) | 18 / 3 / 270 / 0.18 | popup-корень | `10,10,10,14` — место для тени внутри прозрачного popup |
| `ComboBox` dropdown (Theme/BaseControlStyles.xaml:233) | 14 / 2 / 270 / 0.16 | popup-корень | `4,2,4,8` — то же |
| `DeletePositionsDialog` chrome (DeletePositionsDialog.xaml:77) | 24 / 7 / 0.20 | прозрачное окно (`AllowsTransparency`) | `LayoutSectionDialogShadowInset` = 15 |
| Dynamic form chrome (EstimateView.Sections.cs:1224) | 24 / 7 / 0.20 | прозрачное окно | `LayoutSectionDialogShadowInset` = 15 |

Правило интервалов: **карточки и строки не резервируют тень в `Margin`/`Padding`**; край окна или прозрачного popup — единственные корни, где тень может обрезаться, поэтому только там остаётся документированный edge-inset.

Найдено и исправлено одно расхождение: popup выбора системы закупок не задавал `Color`/`Direction`, то есть рисовал тень чёрной и по умолчанию вправо-вниз (315°). Приведён к общему контракту `#0F172A`, `Direction=270`: `src/GmcSmeta.App/ProcurementPane.xaml`.

## Результат runtime-замера

Офлайн на скомпилированном `PythonTile` без SQL:

| Проверка | Результат |
|---|---|
| Ширины трёх плиток в `EqualGapTilePanel` | равны в пределах 0.6 DIP |
| Зазоры между плитками | ровно 10 DIP |
| Слоты/размеры с тенью и без неё | не изменились ни на 0.1 DIP |
| `ActualWidth`/`ActualHeight` после снятия и возврата эффекта | не изменились |
| Белая область карточки на PNG 96/120/144 DPI | совпала с layout-слотом (±3 px) |
| Белая область с тенью и без тени | совпала (±2 px) |
| Тень ниже карточки | пиксели темнее фона только при включённом эффекте |

Итог: визуальный край карточки остаётся на её фактической границе, тень рисуется снаружи и не сдвигает ни карточку, ни соседний зазор.

## Проверки

| Проверка | Результат |
|---|---|
| Release build решения | **0 ошибок** |
| `ShadowLayoutSourceTests` | **3/3 PASS** |
| `DirectorAndCardVisualSourceTests` + `ProcurementFilterVisualSourceTests` | **18/18 PASS** |
| `--shadow-layout-check outputs/space17` | **PASS** на 96/120/144 DPI |

Команды:

```powershell
dotnet build GmcSmeta.slnx -c Release
dotnet test tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj -c Release --no-build `
  --filter "FullyQualifiedName~ShadowLayoutSourceTests"
tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe --shadow-layout-check outputs/space17
```

## Доказательства

- `outputs/space17/space17-equal-gap.png` (+ `-120`, `-144`) — три плитки с равными зазорами.
- `outputs/space17/space17-card-edge.png` (+ `-120`, `-144`) — белая карточка на page-фоне с тенью снаружи.
- `tests/GmcSmeta.Core.Tests/ShadowLayoutSourceTests.cs` — контракт всех девяти теней и запрет тени как `Margin` у карточек.
- `tests/GmcSmeta.App.Checks/ShadowLayoutChecks.cs` — замер слотов, зазоров, фактического размера и пиксельных краёв; включён в `--offline-check`.
- CLI-флаг `--shadow-layout-check`.

## Остаток

- Парная Python-визуальная приёмка теней и физические 125/150 % DPI не выполнялись; значения blur/depth сверены с зафиксированным Qt-контрактом в `DESIGN_NOTES` и source-guard’ом. Offline-рендер выполнен на 96/120/144 DPI.
- Полный прогон xUnit/WPF отложен до отдельно разрешённого релиза.
