# SUM-VIS-01 A05 — DONE, 09.12.2026

Проверено на C# main `cdd0f4bf`. Родительский `SUM-VIS-01` остаётся `CODE READY`: закрыт только пункт A05 (split-фильтр «Без цен»). SQL-соединение, рабочая БД и релиз не затрагивались; проверка использует синтетический индекс пропусков и не читает SQL.

## Что было не так

- Меню-стрелка рисовалась глифом 12 DIP вместо 9 DIP из Python `menu-button`.
- Внутренний padding главной зоны был `10,0,3,0` вместо вертикального 5 из Python `5/10/27`.
- У кнопки-стрелки не был явно снят `BorderThickness`, поэтому свойство оставалось унаследованным, хотя шаблон рамку не рисует.

## Изменения production-кода

`src/GmcSmeta.App/EstimateSummaryPanel.xaml`, три атрибута:

```diff
-                              MinHeight="0" Padding="10,0,3,0" BorderThickness="0" Cursor="Hand"
+                              MinHeight="0" Padding="10,5,3,5" BorderThickness="0" Cursor="Hand"
-                <Button x:Name="SummaryMissingArrow" Width="24" MinWidth="24" MinHeight="32" Padding="0"
+                <Button x:Name="SummaryMissingArrow" Width="24" MinWidth="24" MinHeight="32" Padding="0" BorderThickness="0"
-                                        <Viewbox Style="{StaticResource SvgGlyphViewbox}" Width="12" Height="12">
+                                        <Viewbox Style="{StaticResource SvgGlyphViewbox}" Width="9" Height="9">
```

Структура (один контур `CornerRadius=7` + две зоны), обработчики, меню, правила подсчёта и SQL не менялись.

## Runtime-замер (синтетические данные, без SQL)

| Элемент | Измерено |
|---|---|
| Контур | один `Border`, `CornerRadius=7`, `BorderThickness=1`, высота 34 DIP |
| Внутренние зоны | ровно две: `SummaryMissingToggle` + `SummaryMissingArrow`; собственных рамок нет (`Hit` прозрачный, `BorderThickness=0`) |
| Главная зона | padding `10,5,3,5`, `MinHeight=0`, foreground `#99631E`, `Cursor=Hand`, имя «Фильтр позиций без цен», tooltip |
| Меню-зона | ширина/hit target 24 DIP, высота 32 DIP, `BorderThickness=0`, foreground `#99631E`, имя «Выбрать пропуски цен», tooltip |
| Стрелка | `GlyphChevronDown` ровно 9×9 DIP |
| Правый резерв | 3 + 24 = 27 DIP, как Python `padding 5/10/27` |
| Normal | фон `#FFF8EC`, рамка `#EACD9C`, текст `#99631E`; иконка предупреждения `#B5761E` |
| Checked | фон `#E8F0FE`, рамка `#2563EB`, текст обеих зон `#1E40AF` |
| Снятый checked | возврат к `#FFF8EC`/`#EACD9C`/`#99631E` |
| Клавиатура | фокус поочерёдно берут главная зона и стрелка; в шаблонах объявлены hover/pressed/focus/checked/disabled |
| Меню | открывается стрелкой, 4 пункта, все отмечены и `StaysOpenOnClick`; заголовки с синтетическими счётчиками: 1 / 2 / 1 / 1; `IsChecked` тумблера и `_summaryMissingOn` не меняются |
| Пусто | «Без цен: 0», контур остаётся видимым и доступным (как Python) |
| Один вид | только «nocost» даёт «Без закупочных цен: 2» |
| Четыре вида | 4 строки (не 5 флагов) → «Без цен: 4»; правила `CostMissingPriceIndex` не менялись |
| Многозначный счётчик | 1234 → «Без цен: 1234», без обрезки (`TextTrimming=None`), контур расширяется |
| Скрытие | `Collapsed` контура синхронно скрывает обе зоны; `Visible` возвращает обе |

Счётчики подавались через существующий `CostMissingPriceIndex` и `SummaryUpdateMissingCounts` — без изменения логики.

## Проверки

| Проверка | Результат |
|---|---|
| Release build `GmcSmeta.App.Checks` | **0 ошибок** |
| `--summary-missing-check outputs/sum_vis_01_a05` | **PASS**, PNG 96/120/144 DPI |
| `--summary-toolbar-check` (A04, регрессия) | **PASS** |
| `--offline-check` | **PASS**, новая проверка включена |
| `SummaryViewSourceTests`, `CostSummarySearchIndexTests`, `IconSearchLayoutSourceTests` | **32/32 PASS** |

Команды:

```powershell
dotnet build tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release
tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe --summary-missing-check outputs/sum_vis_01_a05
tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe --offline-check
```

## Доказательства

- `outputs/sum_vis_01_a05/sum-vis-a05-missing-idle.png` (+ `-120`, `-144`) — normal-контур без шва.
- `outputs/sum_vis_01_a05/sum-vis-a05-missing-checked.png` (+ `-120`, `-144`) — checked-акцент обеих зон.
- `outputs/sum_vis_01_a05/sum-vis-a05-missing-wide.png` (+ `-120`, `-144`) — «Без цен: 1234» без обрезки.
- `tests/GmcSmeta.App.Checks/SummaryMissingChecks.cs` — новый runtime-замер; включён в `--offline-check`.
- CLI-флаг `--summary-missing-check`.

## Остаток

- Физический снимок hover/pressed и пиксельное сравнение с Python на одинаковых данных не выполнялись; проверены объявленные триггеры и offline-рендер 96/120/144 DPI.
- Реальная фильтрация строк по выбранным видам и клики по пунктам меню на SQL-данных покрыты существующей `CostTabToolbarChecks` (SQL), здесь не дублировались.
- Остальные подпункты `SUM-VIS-01` (A01–A03, A07–A09, B, C, D, E01–E06) не закрывались; родитель остаётся `CODE READY` до парной Windows/Python/SQL-приёмки.
