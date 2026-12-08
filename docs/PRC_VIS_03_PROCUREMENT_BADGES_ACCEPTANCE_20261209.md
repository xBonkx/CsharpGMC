# PRC-VIS-03 — DONE, 09.12.2026

Проверено на C# main `6203d8b6` без изменений production-кода. Рабочая БД не открывалась, SQL не выполнялся; версия и релиз не менялись.

## Исходный критерий

**PRC-VIS-03:** Плашки статусов и сроков поставки. Критерий: единый источник 13 статусов, 4 срока, radius5/SemiBold/alpha70, корректные подсказки, нет плашки без даты, неизменные редактирование и фильтры; Windows/DPI.

## Сверка с эталоном

Палитра уже зафиксирована в [истории доказательств](UI_VISUAL_TODO_20261124.md): Python `proc_view.py` рисует pill через `GridDelegate` — радиус 5, подпись SemiBold, рамка цветом текста с альфой 70 (`#46`), фон/текст из таблицы статусов. Значения C# берутся из одного источника `ProcurementBadgePalette`, а не из литералов в XAML.

| Элемент | Python | C# (измерено) |
|---|---|---|
| Статусы | 13 | `SqlServerProcurement.StatusTable` = 13 |
| Сроки | 4 (`late`/`soon`/`ok`/`done`) | `ProcurementBadgePalette.Due` = 4 |
| Радиус | 5 px | `CornerRadius=5` |
| Подпись | SemiBold | `FontWeight=SemiBold` |
| Рамка | текст с alpha 70 | `#46`+foreground |
| Нет даты | плашка срока отсутствует | `Visibility=Collapsed`, без резерва места |
| Подсказки | полный статус / срок | `StatusLabel` / `DueTooltip` |

## Результат runtime-замера

Скомпилированная `ProcurementPane` с синтетическими строками, без SQL и без записи в профиль:

| Проверка | Результат |
|---|---|
| 13 статусов | фон, подпись, foreground и border `#46`+foreground совпали у всех |
| 4 срока | `late`, `soon`, `ok`, `done` совпали с палитрой |
| Геометрия плашки | `CornerRadius=5`, `BorderThickness=1`, `MinHeight=18`, высота ≥ 18 DIP |
| Подпись | SemiBold, цвет = foreground палитры, текст = `StatusLabel` / `ExpectedCaption` |
| Подсказки | статус = полная подпись; срок = `DueTooltip` |
| Без даты | плашка срока `Collapsed`, `ActualWidth/Height = 0`, подсказка срока сохранена |
| Высота строки | без даты и с датой одинакова, ≥ 27 DIP |
| Пиксели | угол прозрачен (скругление), край — альфа-70 foreground, внутри фон палитры, подпись отрисована |
| PNG 96/120/144 DPI | плашки `issued` и `late` и общий вид панели |

Правка стадии/даты и фильтры не менялись: исходные `CellEditingTemplate` (ComboBox стадии, TextBox даты) и фильтры закупок подтверждены source-тестами, включая `ProcurementFilterVisualSourceTests`.

## Проверки

| Проверка | Результат |
|---|---|
| Release build решения | **0 ошибок** |
| `ProcurementBadgeContractTests` | **4/4 PASS** |
| `ProcurementBadgeContractTests` + `ProcurementFilterVisualSourceTests` + `ProcurementDisplayTests` + `ProcurementGridVisualSourceTests` | **28/28 PASS** |
| `--procurement-badge-check outputs/prc_vis_03` | **PASS** на 96/120/144 DPI |
| `--offline-check` | **PASS**, новая проверка включена |

Команды:

```powershell
dotnet build GmcSmeta.slnx -c Release
dotnet test tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj -c Release --no-build `
  --filter "FullyQualifiedName~ProcurementBadgeContractTests|FullyQualifiedName~ProcurementFilterVisualSourceTests|FullyQualifiedName~ProcurementDisplayTests|FullyQualifiedName~ProcurementGridVisualSourceTests"
tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe --procurement-badge-check outputs/prc_vis_03
```

## Доказательства

- `outputs/prc_vis_03/prc-vis-03-badges.png` (+ `-120`, `-144`) — панель со всеми статусами и сроками.
- `outputs/prc_vis_03/prc-vis-03-15803D-*.png` — плашка `issued` (13 статусов).
- `outputs/prc_vis_03/prc-vis-03-B91C1C-*.png` — плашка просроченного срока `late`.
- `tests/GmcSmeta.App.Checks/ProcurementBadgeChecks.cs` — новый runtime-замер; включён в `--offline-check`.
- CLI-флаг `--procurement-badge-check`.
- `tests/GmcSmeta.Core.Tests/ProcurementBadgeContractTests.cs` — единый источник палитры, стили, привязки и шаблоны правки.

## Остаток

- Физический Windows-снимок и same-data Python capture недоступны (нет локального эталонного checkout). Offline-рендер выполнен на 96/120/144 DPI, значения сверены с зафиксированным Python-разбором.
- Полный прогон xUnit/WPF отложен до отдельно разрешённого релиза.
- История движений, иконка цеха и footer остаются отдельными задачами.
