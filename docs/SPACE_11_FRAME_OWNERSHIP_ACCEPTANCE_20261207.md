# SPACE-11 — DONE, 07.12.2026

Проверено на C# main `45e06f9c` с правками этого блока. Рабочая БД не открывалась, SQL-запросы не выполнялись; версия `v1.35.1` и `RELEASE_VERSION` не менялись.

## Исходный критерий

**SPACE-11:** карточки, таблицы и формы должны отделять рамку/тень от `Padding`; вложенный `Border` не должен повторять внешний отступ страницы.

## Что было в коде до приёмки

- `FrameOwnershipSourceTests` и `SharedBorderOwnershipSourceTests` уже проверяли XAML: прямых `Border` внутри `Border` нет, а каждый вложенный inset имеет отдельную смысловую роль (единственное исключение — сегмент навигации внутри `Sidebar`).
- Изменения 28.11 убрали пустые прозрачные `Border` вокруг header-чипов и transport/PNR-строк в `EstimateView`; оставалась приёмка на собранном WPF-дереве.

## Результат

В собранном `EstimateView` (production-шаблоны, без SQL-загрузки) на 1615 и 1061 DIP:

- Header-чипы `DocumentKindChip` и `CompanyChip` имеют собственный `Padding=9,2,9,2`, `BorderThickness=0`, внутренний layout-slot начинается ровно с 9/2 DIP; над ними нет ни одного `Border`-предка, способного повторить отступ страницы.
- Карточки итогов `MaterialsCard`, `SmrCard`, `ExpensesCard` имеют `Padding=16,11,16,11`, рамку 1 DIP, собственную тень и layout-slot содержимого 17/12 DIP (`Padding + BorderThickness`).
- Акцентная `TotalCard` имеет тот же `Padding=16,11,16,11`, градиент и тень, `BorderThickness=0`, layout-slot 16/11 DIP.
- Над чипами и карточками нет `Border`-предков с собственным inset.
- Единственный внешний край страницы — `LayoutPageHeaderPadding=24,18,24,0` у header и `LayoutDocumentFooterPadding=24,12,24,14` у footer; содержимое начинается с 24 DIP, второго page-inset нет.
- Прозрачных padding-only рамок, повторяющих внешний inset, не найдено (`emptyFrames` пуст).
- Ширины 1615 и 1061 DIP дают одинаковые метрики; PNG сняты при 96/120/144 DPI рендеринга.

## Проверки

| Проверка | Результат |
|---|---|
| Release build `GmcSmeta.App.Checks` | 0 ошибок |
| `FrameOwnershipSourceTests` + `SharedBorderOwnershipSourceTests` + `EstimateTableFrameSourceTests` | 3/3 PASS |
| `--frame-ownership-check outputs/space11` | PASS на 1615 и 1061 DIP |
| `--offline-check` (весь offline-набор WPF) | PASS, включая новый `FrameOwnershipChecks` |

Команды проверки:

```powershell
dotnet test tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj -c Release `
  --filter "FullyQualifiedName~FrameOwnershipSourceTests|FullyQualifiedName~SharedBorderOwnershipSourceTests|FullyQualifiedName~EstimateTableFrameSourceTests"

tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe `
  --frame-ownership-check outputs/space11

tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe --offline-check
```

## Доказательства

- `outputs/space11/space11-measurements.txt` — метрики 1615 DIP.
- `outputs/space11/space11-measurements-narrow.txt` — метрики 1061 DIP.
- `outputs/space11/space11-frames-1615x1000.png` и `-120.png`/`-144.png`.
- `outputs/space11/space11-frames-narrow-1061x900.png` и `-120.png`/`-144.png`.

## Остаток

- Проверка выполнена на offline-экземпляре `EstimateView` с production-шаблонами; SQL-данные для геометрии рамок не нужны и не загружались.
- Физические 125 %/150 % Windows DPI и парная Python-визуальная приёмка на этой машине недоступны; в отчёте они не заявлены как выполненные.
- Полный прогон xUnit/WPF не повторялся: по правилу владельца он отложен до отдельно разрешённого релиза.
