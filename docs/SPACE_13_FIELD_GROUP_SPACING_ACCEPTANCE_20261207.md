# SPACE-13 — DONE, 07.12.2026

Проверено на C# main `b28b1719` с правками этого блока. Рабочая БД не открывалась, SQL-запросы не выполнялись; версия `v1.35.1` и `RELEASE_VERSION` не менялись.

## Исходный критерий

**SPACE-13:** верх/низ групп полей. Проверить `label → field`, `group → group`, поля форм и кнопки футера; одинаковые группы не должны иметь случайных 3/5/7/9/13 без причины.

## Что было в коде до приёмки

- 28.11.2026 в окне «Реквизиты для КС-2 / КС-3» уже использовались общие метрики `LayoutFormStackedFieldGap` (4/9), `LayoutFormLabelFieldGap` (4), `LayoutFormGroupHeadingGap` (7), `LayoutFormGroupSeparatorGap` (10) и `LayoutFormColumnGap` (8). Это не проверялось на собранном WPF-дереве.
- Остались локальные значения, выбивавшиеся из общего ритма:
  - обе строки подписантов имели `Margin="0,0,0,9"` вместо `LayoutFormFieldMargin`;
  - нижняя подпись формы имела `Margin="0,7,0,0"`, из-за чего последний интервал был 7 DIP вместо общих 9 DIP;
  - футер имел `Margin="0,12,0,0"` вместо `LayoutFormFooterGap` (10 DIP);
  - кнопка «Закрыть» имела `Margin="0,0,9,0"` вместо общего `LayoutDialogActionGap` (8 DIP), то есть на 1 DIP больше остальных пар действий в приложении.

## Что исправлено

- `CustomerSignerRow` и `SecondSignerRow` → `Margin="{StaticResource LayoutFormFieldMargin}"` (0,0,0,9).
- `RequisitesNote` — локальный верхний margin 7 убран; интервал 9 DIP теперь даёт нижний margin предыдущего поля.
- `RequisitesFooter` → `Margin="{StaticResource LayoutFormFooterGap}"` (0,10,0,0).
- `CloseButton` → `Margin="{StaticResource LayoutDialogActionGap}"` (0,0,8,0).
- Добавлены имена `RequisitesBody`, `CustomerSignerRow`, `SecondSignerRow`, `RequisitesNote`, `RequisitesFooter`, `CloseButton` для измерений; обработчики и поведение не менялись.
- Многострочные поля сохранили `MinHeight` (54 DIP) и `MinHeight="{StaticResource LayoutFieldMinHeight}"` (32 DIP); фиксированных `Height` нет.

## Результат измерений собранного окна

Офлайн-экземпляр `KsRequisitesWindow` с production-ресурсами, без SQL; контент измерен при ширине 780 и 650 DIP, высоте 700 DIP. Интервалы считаются по реальным границам (`RenderSize` + `TransformToAncestor`).

| Пара | 780 DIP | 650 DIP | Ожидание |
|---|---|---|---|
| Заголовок группы → подпись | 7 | 7 | `LayoutFormGroupHeadingGap` 7 |
| Подпись → поле | 4 | 4 | `LayoutFormLabelFieldGap` 4 |
| Поле → следующая подпись | 9 | 9 | `LayoutFormStackedFieldGap` 9 |
| Поле → разделитель | 9 | 9 | 9 |
| Разделитель → заголовок | 10 | 10 | `LayoutFormGroupSeparatorGap` 10 |
| Заголовок → строка подписантов | 7 | 7 | 7 |
| Строка подписантов → разделитель | 9 | 9 | `LayoutFormFieldMargin` 9 |
| Колонки подписантов | 8 / 8 | 8 / 8 | `LayoutFormColumnGap` 8 |
| Тело формы → футер | 10 | 10 | `LayoutFormFooterGap` 10 |
| «Закрыть» → «Сохранить реквизиты» | 8 | 8 | `LayoutDialogActionGap` 8 |

- Все группы используют один и тот же вертикальный ритм: 4 / 7 / 9 / 10 DIP; случайных 3/5/13 нет.
- `CustomerFullBox` и `SiteFullBox` — `MinHeight` 54 DIP, остальные поля — 32 DIP; `Height` не задан ни у одного поля.
- PNG сняты при 96/120/144 DPI рендеринга.

## Проверки

| Проверка | Результат |
|---|---|
| Release build `GmcSmeta.slnx` | 0 ошибок |
| `SharedSpacingOwnershipTests` (включая новый `RequisitesFieldGroupsUseSharedVerticalRhythm`) | 10/10 PASS |
| `--ks-requisites-spacing-check outputs/space13` | PASS на 780 и 650 DIP |
| `--offline-check` (весь offline-набор WPF) | PASS, новый `KsRequisitesSpacingChecks` включён |

Команды проверки:

```powershell
dotnet build GmcSmeta.slnx -c Release

dotnet test tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj -c Release `
  --filter "FullyQualifiedName~SharedSpacingOwnershipTests"

tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe `
  --ks-requisites-spacing-check outputs/space13

tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe --offline-check
```

## Доказательства

- `outputs/space13/space13-spacing.txt` — все пары, реальный gap и ожидаемый margin при 780/650 DIP.
- `outputs/space13/space13-requisites-780.png` и `-120.png`/`-144.png`.
- `outputs/space13/space13-requisites-650.png`.

## Остаток

- Проверка выполнена на offline-экземпляре окна с production-ресурсами; SQL-данные для геометрии не нужны и не загружались.
- Физические 125 %/150 % Windows DPI и парная Python-визуальная приёмка на этой машине недоступны; в отчёте они не заявлены как выполненные.
- Полный прогон xUnit/WPF не повторялся: по правилу владельца он отложен до отдельно разрешённого релиза.
