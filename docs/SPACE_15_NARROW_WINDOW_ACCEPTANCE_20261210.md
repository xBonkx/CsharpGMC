# SPACE-15 — DONE, 10.12.2026

Проверено на C# main `7b29a84` с правками этого блока. Рабочая БД не открывалась, SQL не
выполнялся; версия и релиз не менялись.

## Исходный критерий

**SPACE-15:** необоснованные фиксированные `Height`/`Width`/`MinHeight`/`MinWidth`.
Фиксированные размеры сверить с Qt и минимумом текста; при resize не обрезать подписи,
поддерживать корректное растягивание.

Основная реализация была закрыта ранее: инвентарь всех 46 XAML, monitor-aware caps для
29 вспомогательных окон, `WindowWorkArea`/`DynamicFormLayout`, сохраняемые локальные
минимумы и `SizeToContent=Height` у компактных диалогов. Оставался ребёнок **SPACE-15.03**:
фактическая проверка узкого окна и короткой рабочей области.

## Что добавлено

- `tests/GmcSmeta.App.Checks/WindowFitChecks.cs` — новый WPF-стенд `--window-fit-check`.
  Он открывает девять реальных диалогов, ставит каждому его `MinWidth` и проверяет:
  - окно подписано на `WindowWorkArea` и его effective `MaxWidth`/`MaxHeight` не превышают
    фактическую рабочую область;
  - все видимые действия полностью лежат внутри клиентской области (нижняя кнопка не
    уезжает за край и не обрезается по горизонтали);
  - у тела есть `ScrollViewer`, который при искусственном cap рабочей области 512 DIP
    сохраняет непустой viewport (≥ 24 DIP);
  - однострочные подписи не обрезаны: ширина `FormattedText` сравнивается с фактической
    шириной `TextBlock` (без wrap/trimming);
  - общая политика `WindowWorkArea.Cap`: запрошенный размер удерживается, если рабочая
    область больше; урезается до рабочей области, если она меньше; намеренный минимум
    сильнее нереалистично маленькой области.
- Проверка включена в `--offline-check`, поэтому регрессия ловится в обычном офлайн-прогоне.
- `tests/GmcSmeta.Core.Tests/DesignClosureSourceTests.SizeToContentWindowsDoNotKeepAnIgnoredFixedDimension`
  — source-guard: при `SizeToContent=Height` не должно оставаться игнорируемого `Height`,
  при `SizeToContent=Width` — `Width`. Сейчас нарушений нет; guard не даёт вернуть мёртвые
  размеры.

Проверенные диалоги: `MaterialsMarkupDialog`, `CostTransportDialog`, `SectionPickerDialog`,
`EstimateDiscountDialog`, `ActDiscountDialog`, `ConfirmDeleteDialog`, `ArchiveYearDialog`,
`DeletePositionsDialog`, `ContractDialog`. Это представительная выборка code-created и XAML
форм; все 29 вспомогательных XAML-окон остаются под статическим guard
`AuxiliaryXamlWindowsUseNearestMonitorAndShellKeepsNativeMaximize`.

## Результат стенда (Windows DPI 96)

| Диалог | Ширина × высота | Short cap 512 | Действия, низ | Viewport |
|---|---|---|---|---|
| MaterialsMarkupDialog | 340×378 | 378 | 303 | 261 |
| CostTransportDialog | 360×367 | 367 | 296 | 254 |
| SectionPickerDialog | 480×178 | 178 | 103 | 61 |
| EstimateDiscountDialog | 360×472 | 472 | 397 | 355 |
| ActDiscountDialog | 340×401 | 401 | 326 | 284 |
| ConfirmDeleteDialog | 480×375 | 375 | 318 | 251 |
| ArchiveYearDialog | 320×341 | 341 | 266 | 224 |
| DeletePositionsDialog | 548×453 | 453 | 404 | 328 |
| ContractDialog | 540×**512** | 512 | 437 | 343 |

`ContractDialog` — единственный диалог, у которого контент выше короткой области: окно
упирается в cap 512, тело прокручивается, кнопки остаются на экране. Остальные диалоги
естественно короче и не меняются.

## Проверки

| Проверка | Результат |
|---|---|
| `dotnet build src/GmcSmeta.App/GmcSmeta.App.csproj -c Release` | **0 ошибок** |
| `dotnet build tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release` | **0 ошибок** |
| `DesignClosureSourceTests` + `DynamicFormLayoutSourceTests` + `CompactDialogLayoutSourceTests` | **32/32 PASS** |
| `--window-fit-check` | **PASS**, 9 диалогов |
| `--offline-check` (включает `--window-fit-check`) | **PASS**, без SQL |

Команды:

```powershell
dotnet build src/GmcSmeta.App/GmcSmeta.App.csproj -c Release
dotnet build tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release
dotnet test tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj `
  --filter "FullyQualifiedName~DesignClosureSourceTests|FullyQualifiedName~DynamicFormLayoutSourceTests|FullyQualifiedName~CompactDialogLayoutSourceTests"
dotnet run --project tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release --no-build -- --window-fit-check <temp>
dotnet run --project tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release --no-build -- --offline-check
```

## Остаток

- Физические 125/150 % Windows DPI, перенос между мониторами с разным масштабом и реальная
  рабочая область с панелью задач проверяются только на живой Windows-станции; здесь доступен
  фактический 96 DPI. Это тот же отложенный остаток, что у SPACE-16/SPACE-17.
- Полный xUnit/WPF-прогон отложен до отдельно разрешённого релиза.
- Намеренные `MinWidth`/`MinHeight` сохранены: на области меньше минимума окно остаётся
  читаемым, но может требовать перемещения/прокрутки. Политика зафиксирована стендом и
  комментарием в `WindowWorkArea`.
