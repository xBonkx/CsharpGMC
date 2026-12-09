# SUM-VIS-01 A04 — DONE, 09.12.2026

Проверено на C# main `0a3f910e`. Родительский `SUM-VIS-01` остаётся `CODE READY`: закрыт только пункт A04 (высота/ритм панели инструментов «Сводной»). Рабочая БД и SQL не открывались, версия и релиз не менялись.

## Что было не так

В шапке «Сводной» кнопки «СМР в смету по системам…» и «Excel» имели `MinHeight="30"` при общем `MinHeight=32` у `PythonToolbarButton`, а весь фильтровый ряд был зафиксирован на 34 DIP. Верхние действия рендерились ниже нижних — это и было замечание владельца из A04 («нижние действия выглядят заметно выше верхних»).

## Изменение production-кода

`src/GmcSmeta.App/EstimateSummaryPanel.xaml`, две строки:

```diff
-                    Margin="0,0,6,0" MinHeight="30"
+                    Margin="0,0,6,0" Height="34" MinHeight="0"
-                    Content="Excel" ... IsEnabled="False" MinHeight="30"
+                    Content="Excel" ... IsEnabled="False" Height="34" MinHeight="0"
```

Логика, обработчики, `IsEnabled`-гарды, привязки и разметка не менялись. Это единственная правка production-кода.

## Runtime-замер

Скомпилированная `EstimateSummaryPanel` в составе production `EstimateView` (без SQL), окно 1500×900 и 1100×900, 96/120/144 DPI.

| Элемент | Измерено |
|---|---|
| «СМР в смету…», «Excel» | 34 DIP, `MinHeight=0`, прежние обработчики и disabled-состояние |
| «Группировка», «Сортировка», «Перенос» | 34 DIP |
| «Без цен» (split-контур) | 34 DIP, `CornerRadius=7`, одна рамка 1 DIP |
| Фильтр систем | 34 DIP, ширина 170 DIP |
| Поиск | 34 DIP, контейнер 200 DIP |
| Радиус/паддинг кнопок | `CornerRadius=8`, padding `10,4,10,4` из `LayoutToolbarPadding` |
| Иконки | 18×18 DIP (`SvgGlyphViewbox` / `IconLabel*`) |
| Промежутки | 6 DIP после каждого действия; поиск — последний без trailing-gap |
| Normal | белая заливка, рамка `#E4E8EF` |
| Disabled | фон `#F7F9FC`, рамка `#E4E8EF`, текст `#59697D` |
| Checked «Перенос» | `#E8F0FE` / `#2563EB` / `#1E40AF`, SemiBold |
| Checked «Без цен» | `#E8F0FE` / `#2563EB`; idle `#FFF8EC` / `#EACD9C` |
| Hover / pressed / focus | объявлены общим шаблоном `Button` (`#E8F0FE`/`#BFD3FB`/`#D9E6FD`) и `ButtonKeyboardFocusVisual`; проверено наличие триггеров и focus-стиля |
| 1500 DIP | обе группы в одну строку, правый край фильтров совпадает с краем панели |
| 1100 DIP | правая группа целиком переносится на вторую строку, выровнена по правому краю, фильтр 170 и поиск 200 не обрезаны |

## Проверки

| Проверка | Результат |
|---|---|
| Release build `GmcSmeta.App.Checks` | **0 ошибок** |
| `--summary-toolbar-check outputs/sum_vis_a04` | **PASS**, PNG 96/120/144 DPI |
| `--offline-check` | **PASS**, новая проверка включена |
| `SummaryViewSourceTests`, `IconSearchLayoutSourceTests`, `ToolbarGap*`, `SharedTypographyMetricsTests`, `MoneyFieldAndWeightParityTests` | **64/64 PASS** |

Команды:

```powershell
dotnet build tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release
tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe --summary-toolbar-check outputs/sum_vis_a04
tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe --offline-check
```

## Доказательства

- `outputs/sum_vis_a04/sum-vis-a04-toolbar.png` (+ `-120`, `-144`) — панель 1500 DIP, обе группы в одну строку.
- `outputs/sum_vis_a04/sum-vis-a04-toolbar-narrow.png` (+ `-120`, `-144`) — 1100 DIP, перенос правой группы.
- `tests/GmcSmeta.App.Checks/SummaryToolbarChecks.cs` — новый runtime-замер; включён в `--offline-check`.
- CLI-флаг `--summary-toolbar-check`.

## Остаток

- Физический снимок hover/pressed/focus и парное сравнение с Python на одинаковых данных не выполнялись; проверены offline-рендер 96/120/144 DPI и объявленные состояния общего шаблона.
- Остальные подпункты `SUM-VIS-01` (A01–A03, A05–A09, B, C, D, E01–E06) не закрывались; родитель остаётся `CODE READY` до парной Windows/Python/SQL-приёмки.
