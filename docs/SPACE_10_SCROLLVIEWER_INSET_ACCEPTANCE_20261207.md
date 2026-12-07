# SPACE-10 — DONE, 07.12.2026

Проверено на C# main `bb459ef1` с правками этого блока. Рабочая БД не открывалась, SQL-запросы не выполнялись; версия `v1.35.1` и `RELEASE_VERSION` не менялись.

## Исходный критерий

**SPACE-10:** ScrollViewer и внутренний контейнер. Проверить фактический `Padding` ScrollViewer и шаблон `ScrollContentPresenter`; внешний и внутренний отступы не должны складываться. В аудите для `KsRequisites` было отмечено подозрение на «внешний 22 + scroll padding 16 + TextBox 10».

## Что было в коде до приёмки

- 28.11.2026 в окне «Реквизиты для КС-2 / КС-3» уже было сделано: `ScrollViewer.Padding="0"`, горизонтальная прокрутка отключена, единственный внутренний отступ принадлежит `RequisitesFields` (`LayoutFormScrollInset` = 12), футер находится вне прокручиваемой области. Это подтверждалось только исходным тестом, но не измерялось на собранном WPF-дереве.
- Отдельной правки в production-коде не потребовалось: проверка показала, что второй inset не добавляется.

## Результат измерений собранного окна

Офлайн-экземпляр `KsRequisitesWindow` с production-ресурсами, без SQL; ширина 780 и 650 DIP, высота 700 DIP. После layout измерены сам ScrollViewer, его `ScrollContentPresenter` и содержимое.

| Элемент | 780 DIP | 650 DIP | Ожидание |
|---|---|---|---|
| `ScrollViewer.Padding` | 0,0,0,0 | 0,0,0,0 | 0 — прокрутка не владеет отступом |
| `ScrollContentPresenter.Margin` | 0,0,0,0 | 0,0,0,0 | 0 — шаблон не добавляет второй inset |
| `RequisitesFields.Margin` | 12,12,12,12 | 12,12,12,12 | `LayoutFormScrollInset` 12 |
| Фактический left/top содержимого | 12 / 12 | 12 / 12 | один inset 12, не 24 |
| Футер внутри ScrollViewer | нет | нет | футер остаётся вне прокрутки |

- `HorizontalScrollBarVisibility=Disabled`, `VerticalScrollBarVisibility=Auto`.
- Внешний отступ окна (`LayoutDialogMargin` 22/18) и внутренний inset 12 — разные уровни; `ScrollContentPresenter` между ними ничего не добавляет.
- PNG сняты при 96/120/144 DPI рендеринга.

## Проверки

| Проверка | Результат |
|---|---|
| Release build `GmcSmeta.slnx` | 0 ошибок |
| `SharedSpacingOwnershipTests` (включая новый `ScrollViewersDoNotAddInnerPadding` и усиленный `RequisitesOwnOneScrollInsetAndSharedFormSpacing`) | 11/11 PASS |
| `--scrollviewer-inset-check outputs/space10` | PASS на 780 и 650 DIP |
| `--offline-check` (весь offline-набор WPF) | PASS, новый `ScrollViewerInsetChecks` включён |

Команды проверки:

```powershell
dotnet build GmcSmeta.slnx -c Release

dotnet test tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj -c Release `
  --filter "FullyQualifiedName~SharedSpacingOwnershipTests"

tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe `
  --scrollviewer-inset-check outputs/space10

tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe --offline-check
```

## Доказательства

- `outputs/space10/space10-scrollviewer.txt` — padding/margin ScrollViewer и presenter, фактический inset содержимого при 780/650 DIP.
- `outputs/space10/space10-requisites-780.png` и `-120.png`/`-144.png`.
- `outputs/space10/space10-requisites-650.png`.

## Остаток

- Проверка выполнена на offline-экземпляре окна с production-ресурсами; SQL-данные для геометрии не нужны и не загружались.
- Физические 125 %/150 % Windows DPI и парная Python-визуальная приёмка на этой машине недоступны; в отчёте они не заявлены как выполненные.
- Полный прогон xUnit/WPF не повторялся: по правилу владельца он отложен до отдельно разрешённого релиза.
