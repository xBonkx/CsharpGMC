# SPACE-22 — DONE, 09.12.2026

Проверено на C# main `8e95bc2` с правками этого блока. Рабочая БД не открывалась, SQL не
выполнялся; версия и релиз не менялись.

## Исходный критерий

**SPACE-22:** Компактный режим на меньшем разрешении. При 1366×768 и DPI 125/150 тулбары
корректно переносятся при реальной нехватке ширины, поля/таблицы прокручиваются, пустые зоны
не растут.

## Что было не закрыто

Основные адаптивные механизмы уже были реализованы: страницы карточек объектов по 60,
сжимаемая ширина карточек, отзывчивые тулбары и боковая панель, ограниченная прокрутка с
закреплёнными действиями в динамических диалогах. Не хватало проверяемого контракта для
поведения итогов объекта на коротком экране: порог 560 DIP и приоритет явного выбора
оператора жили только внутри `MainWindow.ObjectCards.cs` и не были покрыты тестом.

## Изменения

- `src/GmcSmeta.Core/Domain/ObjectCardLayout.cs`
  - добавлен `CompactTotalsHeight = 560`;
  - добавлен чистый `ShowTotals(available, actualHeight, userChoice)`: итоги скрываются на
    коротком экране, но явный выбор оператора (`true`/`false`) сохраняется при любом размере;
  - недоступные итоги не показываются даже при `userChoice = true`.
- `src/GmcSmeta.App/MainWindow.ObjectCards.cs`
  - `UpdateObjectTotalsVisibility` использует общий helper вместо локального условия;
  - `SizeChanged` и кнопка «Скрыть/Показать итоги» продолжают управлять тем же состоянием.
- `tests/GmcSmeta.Core.Tests/ObjectCardLayoutTests.cs`
  - 8 случаев: высота 0/559.9/560/900, явный выбор `true`/`false`, недоступные итоги.
- `tests/GmcSmeta.Core.Tests/ObjectCardTransitionSourceTests.cs`
  - source-guard: страница объекта использует общий helper, обработчик `SizeChanged` и
    переключатель сохраняют явный выбор оператора.

## Что уже работало и перепроверено

- `ObjectCardLayout.Measure`: карточка сжимается ниже предпочтительных 300 DIP, но не выходит
  за видимый viewport; 1–3 колонки по ширине.
- `ObjectCardLayout.PageRange`: ровно 60 карточек на страницу, последняя страница добирает
  остаток, запрошенная страница зажимается в допустимый диапазон.
- `AppendNewContract`: карточка «Новое КП» остаётся последней, порядок документов не меняется.
- Отзывчивый тулбар: при узкой ширине правая группа переносится на вторую строку и
  возвращается на одну строку при восстановлении ширины.
- Оболочка: рабочая область остаётся внутри viewport при 1366×728, 1920×1040 и 2560×1400
  для масштабов 1.0/1.1/1.2; диагностическая строка не занимает высоту.
- Боковая панель: при 1366×768 контент получает освободившиеся 1366 DIP, при 1920×1080 —
  1920 DIP; после возврата ширины восстанавливаются 1061/1615 DIP без наложения.

## Проверки

| Проверка | Результат |
|---|---|
| `dotnet build src/GmcSmeta.App/GmcSmeta.App.csproj -c Release` | **0 ошибок** |
| `dotnet build tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release` | **0 ошибок** |
| `ObjectCardLayoutTests` + `ObjectCardTransitionSourceTests` | **29/29 PASS** |
| `--layout-toggle-check` (Release) | **PASS**, 1366×768 и 1920×1080 |
| `--visual-audit` (Release) | **exit 0**, Windows DPI 96 |
| Артефакты визуального аудита | 66 файлов (синтетические, вне репозитория) |

Команды:

```powershell
dotnet build src/GmcSmeta.App/GmcSmeta.App.csproj -c Release
dotnet build tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release
dotnet test tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj `
  --filter "FullyQualifiedName~ObjectCardLayoutTests|FullyQualifiedName~ObjectCardTransitionSourceTests"
dotnet run --project tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release --no-build -- --layout-toggle-check
dotnet run --project tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release --no-build -- --visual-audit <temp>
```

## Остаток

- Физические 125/150 % Windows DPI, реальный монитор 1366×768 и парная Qt/Python-визуальная
  приёмка не выполнялись: среда даёт только фактический 96 DPI, а матрица аудита —
  масштабирование растра, а не смена системного DPI.
- Полный xUnit/WPF-прогон отложен до отдельно разрешённого релиза.
