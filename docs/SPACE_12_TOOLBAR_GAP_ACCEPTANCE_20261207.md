# SPACE-12 — DONE, 07.12.2026

Проверено на C# main `2fd8d75c` с правками этого блока. Рабочая БД не открывалась, SQL-запросы не выполнялись; версия `v1.35.1` и `RELEASE_VERSION` не менялись.

## Исходный критерий

**SPACE-12:** не удваивать интервалы соседних кнопок. Для соседней пары действует одно правило gap; горизонтальный и вертикальный интервал wrap-панели не должен складываться из двух сторон.

## Что было в коде до приёмки

- 28.11.2026 в панели «Сводная» у `CostViewMode`/`CostSortMode` убран левый margin: вместо `6,0,6,0` используется `LayoutCostToolbarItemGap` (`0,0,6,4`). Это уже было реализовано, но не проверялось на собранном WPF-дереве.
- Остались две реальные пары с двойным интервалом:
  - кнопки «Добавить затрату» и «Удалить выделенные» в СМР имели `Margin="6,0"` каждая — между ними получалось 12 DIP вместо одного gap;
  - в «Сводной» у `FilterCountText` был правый margin 10, а у кнопки «Excel» — левый 6; между ними получалось 16 DIP.
- У этих же кнопок не было нижнего margin, поэтому при переносе строки соседние ряды могли соприкасаться (0 DIP вместо 4 DIP wrap clearance).

## Что исправлено

- Кнопки затрат СМР: `Margin="{StaticResource LayoutCostToolbarItemGap}"` (`0,0,6,4`), добавлены имена `ExpenseAddButton`/`ExpenseDeleteButton`.
- «Сводная»: `SummaryExcelButton` — `0,0,6,4`; `MarkupButton` — `0,0,0,4`; у фильтров, подписи и `FilterCountText` нижний margin поднят до 4 DIP.
- СМР: у «Очистить розницу», «Экспорт СМР Excel», подписи режима, `SmrModePicker` и «Сменить режим» добавлен нижний margin 4 DIP.
- «Материалы»: у чекбоксов «Без закупа»/«Без цены» и у поискового `Grid` добавлен нижний margin 4 DIP.
- Горизонтальные интервалы остались односторонними: у каждого элемента либо правый, либо левый margin, но не оба.

## Результат измерений собранного `CostSummaryPane`

Офлайн-экземпляр с production-шаблонами, без SQL; ширина 1000 и 640 DIP, высота 760 DIP. Все пары соседних видимых элементов проверены по реальным границам (`RenderSize` + `TransformToAncestor`), перенос строки определяется по layout-slot.

| Вкладка | Ширина | Горизонтальные пары | Wrap |
|---|---|---|---|
| Материалы | 1000 | 6 DIP после кнопок, 7 DIP между чекбоксами; `CostViewMode`/`CostSortMode` — левый margin 0 | 4 DIP |
| Материалы | 640 | те же 6/7 DIP, перенос после «Цвет…» и перед поиском | 4 DIP |
| СМР | 1000 | 6 DIP между основными кнопками, 12 DIP у группы очистки/экспорта, 8 DIP после подписи затрат, 6 DIP между кнопками затрат | 4 DIP |
| СМР | 640 | те же 6/8/12 DIP, переносы после «Очистить закуп», перед `SmrModePicker` и между кнопками затрат | 4 DIP |
| Сводная | 1000 | 4/10/16 DIP между фильтрами, 10 DIP до «Excel», 6 DIP «Excel» → «Наценка на СМР…» | 4 DIP |
| Сводная | 640 | те же 4/10/16/6 DIP, переносы после `FilterNoCost` и после «Excel» | 4 DIP |

- Ни одна пара не имеет одновременно правый и левый margin; измеренный gap совпадает с суммой ровно одного margin.
- Ни одна пара не имеет одновременно нижний и верхний margin; при переносе строки сохраняется не менее 4 DIP.
- У `CostViewMode` и `CostSortMode` левый margin равен 0, интервал перед ними — 6 DIP, а не 12.
- PNG сняты при 96/120/144 DPI рендеринга.

## Проверки

| Проверка | Результат |
|---|---|
| Release build `GmcSmeta.App.Checks` | 0 ошибок |
| `SharedSpacingOwnershipTests` (включая новый `CostToolbarsUseSingleTrailingMargins`) | 9/9 PASS |
| `--toolbar-gap-check outputs/space12` | PASS на 1000 и 640 DIP |
| `--offline-check` (весь offline-набор WPF) | PASS, включая новый `ToolbarGapChecks` |

Команды проверки:

```powershell
dotnet build tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release

dotnet test tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj -c Release `
  --filter "FullyQualifiedName~SharedSpacingOwnershipTests"

tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe `
  --toolbar-gap-check outputs/space12

tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe --offline-check
```

## Доказательства

- `outputs/space12/space12-toolbar-gaps.txt` — все пары, gap и ожидаемый margin.
- `outputs/space12/space12-materials-1000.png` и `-120.png`/`-144.png`.
- `outputs/space12/space12-materials-640.png` и `-120.png`/`-144.png`.
- `outputs/space12/space12-smr-1000.png`, `space12-smr-640.png`.
- `outputs/space12/space12-summary-1000.png`, `space12-totals-1000.png`.

## Остаток

- Проверка выполнена на offline-экземпляре `CostSummaryPane` с production-шаблонами; SQL-данные для геометрии панелей не нужны и не загружались.
- Физические 125 %/150 % Windows DPI и парная Python-визуальная приёмка на этой машине недоступны; в отчёте они не заявлены как выполненные.
- Полный прогон xUnit/WPF не повторялся: по правилу владельца он отложен до отдельно разрешённого релиза.
