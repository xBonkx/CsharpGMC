# PRC-VIS-05 — DONE, 09.12.2026

Проверено на C# main `2d5f71c9` без изменений production-кода. Рабочая БД не открывалась, SQL не выполнялся; версия и релиз не менялись.

## Исходный критерий

**PRC-VIS-05:** Цех, выделение, строка состояния: GlyphSettings14/#A21CAF только для shop, tooltip, цвет и вес счётчика, отсутствие лишнего места при пустом footer. Сохранить редактирование поставщика и readback; Windows/DPI.

## Сверка с эталоном

Python `proc_view.py:705–712`, `_sync_selection`: источник `shop` → glyph settings 14 DIP `#A21CAF` и tooltip «Изготовление в нашем цеху»; активный счётчик `#1E40AF`/SemiBold с подсказкой Ctrl/Shift; пустой footer не занимает места.

| Элемент | Python | C# (измерено) |
|---|---|---|
| Глиф цеха | GlyphSettings 14, #A21CAF, только shop | Viewbox 14×14, stroke `#A21CAF`, buy — `Collapsed` |
| Tooltip | «Изготовление в нашем цеху» | shop: `Цех №1\nИзготовление в нашем цеху`, пустой shop — тот же текст, buy — обычный |
| Счётчик | #1E40AF/SemiBold + Ctrl/Shift | active `#1E40AF`, SemiBold; idle — muted/Normal |
| Footer | нет места при пустом | `Collapsed`, высота 0; заполненный — видимый, wrapped |
| Правка поставщика | через общий save | OneWay-шаблон `Supplier` + существующий `BuyGrid_CellEditEnding` |

## Результат runtime-замера

Скомпилированная `ProcurementPane` с синтетическими строками, без SQL:

| Проверка | Результат |
|---|---|
| Shop-глиф | виден только у `Source=shop`, 14 DIP, `#A21CAF`, исходная геометрия `GlyphSettings`, gap 4 DIP |
| Покупная строка | глиф `Collapsed`, слот не занимает |
| Tooltip | shop с поставщиком и без; buy — только имя поставщика |
| Счётчик (idle) | «Выделите строки →», muted, Normal, без акцента, подсказка Ctrl/Shift |
| Счётчик (1 строка) | «Выделено: 1 →», Tag `selected`, `#1E40AF`, SemiBold |
| Счётчик (2 строки) | «Выделено: 2 →» |
| Заголовок истории | при одной строке «Движение и замена: Покупная позиция» |
| Кнопки действий | disabled без write-snapshot (защита сохранена) |
| Сброс выделения | возврат к muted/Normal |
| Footer | пустой `Collapsed` и нулевая высота; с текстом — `Visible`, wrap, отступ 2 |
| Правка поставщика | runtime-проверка OneWay-привязки `Supplier` |
| PNG 96/120/144 DPI | выделение/иконка цеха и нижняя строка |

## Проверки

| Проверка | Результат |
|---|---|
| Release build решения | **0 ошибок** |
| `ProcurementSupplierVisualSourceTests` + `ProcurementHistoryVisualSourceTests` + `ProcurementInlineEditScopeSourceTests` + `ProcurementDisplayTests` | **24/24 PASS** |
| `--procurement-shop-check outputs/prc_vis_05` | **PASS** на 96/120/144 DPI |
| `--offline-check` | **PASS**, новая проверка включена |

Команды:

```powershell
dotnet build GmcSmeta.slnx -c Release
dotnet test tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj -c Release --no-build `
  --filter "FullyQualifiedName~ProcurementSupplierVisualSourceTests|FullyQualifiedName~ProcurementHistoryVisualSourceTests|FullyQualifiedName~ProcurementInlineEditScopeSourceTests|FullyQualifiedName~ProcurementDisplayTests"
tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe --procurement-shop-check outputs/prc_vis_05
```

## Доказательства

- `outputs/prc_vis_05/prc-vis-05-selection.png` (+ `-120`, `-144`) — выделение, счётчик и иконка цеха.
- `outputs/prc_vis_05/prc-vis-05-footer.png` (+ `-120`, `-144`) — заполненный footer.
- `tests/GmcSmeta.App.Checks/ProcurementShopSelectionChecks.cs` — новый runtime-замер; включён в `--offline-check`.
- CLI-флаг `--procurement-shop-check`.
- `tests/GmcSmeta.Core.Tests/ProcurementSupplierVisualSourceTests.cs` — исходный контракт глифа/счётчика/правки.

## Остаток

- Фактическая запись поставщика (double-click/F2/Enter/Esc и readback в SQL) не выполнялась: нет write-authorized тестовой копии; проверена только сохранённая OneWay-привязка и прежний save path.
- Физический Windows-снимок и same-data Python capture недоступны; offline-рендер 96/120/144 DPI.
- Полный прогон xUnit/WPF отложен до отдельно разрешённого релиза.
