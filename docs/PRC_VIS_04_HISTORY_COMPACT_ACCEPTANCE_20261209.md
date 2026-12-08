# PRC-VIS-04 — DONE, 09.12.2026

Проверено на C# main `2d5f71c9` без изменений production-кода. Рабочая БД не открывалась, SQL не выполнялся; версия и релиз не менялись.

## Исходный критерий

**PRC-VIS-04:** История движений: компактная свёрнутая строка, заголовок/иконки/подписи/placeholder, правое выравнивание количества, сохранение действий и ленивой загрузки; Windows/DPI, раскрытая высота, splitter и сохранение состояния отдельно.

Splitter и сохранение состояния — отдельные критерии и в этой приёмке не заявляются.

## Результат runtime-замера

Скомпилированная `ProcurementPane` с синтетическими строками и историей, без SQL:

| Проверка | Результат |
|---|---|
| Свёрнутое состояние | `IsExpanded=False`, контент `Collapsed` |
| Заголовок | «Движение и замена — выберите позицию», SemiBold, muted, inset 2/4 |
| Компактная строка | высота 22 DIP (18–28), chevron 12×12 |
| Раскрытие | контент видим, панель выше свёрнутой более чем на 150 DIP |
| Сетка истории | `Height=155`, `IsReadOnly=True`, single/full-row, row+column virtualization, recycling |
| Количество | заголовок справа, значение `12,5` по правому краю |
| Действия | кнопки 32×32, GlyphEdit/GlyphTrash, disabled без выбранного движения, защищённый tooltip |
| Подписи | «Поставки и выдачи», «Замена (на что заменили)», «Ответственный», предупреждение о ведомостях |
| Placeholder | «например: ф280 → ф315» виден при пустом поле и скрывается после ввода |
| Ленивая загрузка | раскрытие без выбранной строки не заполняет историю (SQL не открывается) |
| PNG 96/120/144 DPI | свёрнутая и раскрытая панель |

## Проверки

| Проверка | Результат |
|---|---|
| Release build решения | **0 ошибок** |
| `ProcurementHistoryVisualSourceTests` + `ProcurementSupplierVisualSourceTests` + `ProcurementInlineEditScopeSourceTests` + `ProcurementDisplayTests` | **24/24 PASS** |
| `--procurement-history-check outputs/prc_vis_04` | **PASS** на 96/120/144 DPI |
| `--offline-check` | **PASS**, новая проверка включена |

Команды:

```powershell
dotnet build GmcSmeta.slnx -c Release
dotnet test tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj -c Release --no-build `
  --filter "FullyQualifiedName~ProcurementHistoryVisualSourceTests|FullyQualifiedName~ProcurementSupplierVisualSourceTests|FullyQualifiedName~ProcurementInlineEditScopeSourceTests|FullyQualifiedName~ProcurementDisplayTests"
tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe --procurement-history-check outputs/prc_vis_04
```

## Доказательства

- `outputs/prc_vis_04/prc-vis-04-collapsed.png` (+ `-120`, `-144`) — свёрнутая панель.
- `outputs/prc_vis_04/prc-vis-04-expanded.png` (+ `-120`, `-144`) — раскрытая история с заменой.
- `tests/GmcSmeta.App.Checks/ProcurementHistoryCompactChecks.cs` — новый runtime-замер; включён в `--offline-check`.
- CLI-флаг `--procurement-history-check`.
- `tests/GmcSmeta.Core.Tests/ProcurementHistoryVisualSourceTests.cs` — исходный контракт Expander/действий/lazy.

## Остаток

- Splitter и сохранение состояния между запусками — отдельный критерий, не закрыт.
- Физический Windows-снимок и same-data Python capture недоступны; offline-рендер 96/120/144 DPI.
- Полный прогон xUnit/WPF отложен до отдельно разрешённого релиза.
