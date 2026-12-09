# SUM-VIS-01 A06 — DONE, 09.12.2026

Проверено на C# main `5cfbc65f`. Родительский `SUM-VIS-01` остаётся `CODE READY`: закрыт только пункт A06 (поиск в «Сводной»). Production-код не менялся — реализация уже была в main, добавлена runtime-визуальная приёмка. Рабочая БД и SQL не открывались, версия и релиз не менялись.

## Что проверялось

A06 требовал вернуть в поиск «Сводной» паритет с Python `QLineEdit`: поле 200 px, ведущую лупу, очистку, внутренний inset и подсказку; placeholder исчезает при вводе, clear возвращает все строки; debounce/фокус не ломать.

Скомпилированная `EstimateSummaryPanel` в составе production `EstimateView` (окно 1500×900, без SQL-чтения).

| Элемент | Измерено |
|---|---|
| Поле поиска | контейнер `Grid` 200×34, `TextBox` `MinHeight=34` и высота 34 DIP |
| Стиль | общий `PythonIconSearch` |
| Ведущая лупа | `LayoutSmallSearchIcon` 16×16 DIP, `GlyphSearch`, `#94A3B8`, inset 9 DIP слева, Left/Center, `IsHitTestVisible=False` |
| Внутренний inset текста | `PART_ContentHost` `Margin="30,0,32,0"` (общий шаблон `PythonIconSearch`) |
| Placeholder | «Найти позицию…», `Margin="30,0,32,0"`, muted `UiMutedTextBrush`, `IsHitTestVisible=False`; виден при пустом поле |
| Ввод | placeholder скрывается сразу; поле показывает текст «решетк» в inset-зоне |
| Clear | 26×26, `Padding=0`, `MinWidth/MinHeight=0`, прозрачный, без рамки; `IconOnlyX` 14×14; tooltip «Очистить поиск»; `AutomationProperties.Name="Очистить поиск позиций"` |
| Пустое поле | clear `Collapsed` и не резервирует место |
| Нажатие clear | текст очищен, placeholder вернулся, clear снова скрыт, `SummarySearch.IsKeyboardFocused == true` |
| Прочие фильтры | подпись системного фильтра осталась «Все системы» |
| Tooltip поля | «Только строки с этим в названии (или системе / поставщике) — например «решетк»» |

Проверка фокуса выполнялась после `Window.Show(); Window.Activate(); Flush()` на живом окне: `ClearSummarySearch_Click` очищает поле и вызывает `Focus()`.

## Проверки

| Проверка | Результат |
|---|---|
| Release build `GmcSmeta.App.Checks` | **0 ошибок** |
| `--summary-filter-check outputs/sum_vis_01_a06` | **PASS**, PNG 96/120/144 DPI |
| `--offline-check` | **PASS**, новая проверка включена |
| `CostSummarySearchIndexTests`, `SummaryViewSourceTests`, `IconSearchLayoutSourceTests` | **32/32 PASS** |

Команды:

```powershell
dotnet build tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release
tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe --summary-filter-check outputs/sum_vis_01_a06
tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe --offline-check
```

## Доказательства

- `outputs/sum_vis_01_a06/sum-vis-a06-search-empty.png` (+ `-120`, `-144`) — пустое поле: лупа, placeholder, нет clear.
- `outputs/sum_vis_01_a06/sum-vis-a06-search-typed.png` (+ `-120`, `-144`) — запрос: текст в inset-зоне, X справа.
- `tests/GmcSmeta.App.Checks/SummaryFilterChecks.cs` — новый runtime-замер; включён в `--offline-check`.
- CLI-флаг `--summary-filter-check`.

## Остаток

- Сама фильтрация строк по запросу и debounce 150 мс требуют SQL-данных: покрыты существующими `CostSummarySearchIndexTests` (пустой запрос возвращает все строки) и SQL-проверкой `CostTabToolbarChecks.SearchAndClear`; в этой офлайн-проверке не дублировались.
- Пиксельное сравнение с Python на одинаковых данных и физический снимок hover/фокуса не выполнялись.
- Остальные подпункты `SUM-VIS-01` (A01–A03, A05, A07–A09, B, C, D, E01–E06) не закрывались; родитель остаётся `CODE READY` до парной Windows/Python/SQL-приёмки.
