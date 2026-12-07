# FONT-11 — единая политика округления и рендеринга текста (приёмка 07.12.2026)

## Область

`FONT-11` требует согласовать `TextFormattingMode`, `TextRenderingMode`, `UseLayoutRounding` и
`SnapsToDevicePixels` на всех корнях `Window` и `UserControl`, сохранив осознанные исключения
(например, `Ideal`/`Grayscale` во всплывающих подсказках), и не допустить размытия/дробного
смещения сетки при 100/125/150 %.

## Что было не закрыто

Политика `VisualRenderingPolicy` применялась только к `Window`. У шести `UserControl`
(`ActsEditorView`, `ContractActsWorkspace`, `ProcurementPane`, `ShipmentsPane` и др.) не были
заданы `UseLayoutRounding`/`SnapsToDevicePixels`; эти свойства не наследуются от окна, поэтому
встроенные рабочие поверхности оставались вне политики. Это и было остатком `FONT-11`.

## Изменения

- `src/GmcSmeta.App/VisualRenderingPolicy.cs`
  - обработчик `Loaded` зарегистрирован и для `Window`, и для `UserControl`; повторный
    `Install()` не дублирует обработчики;
  - общий `OnRootLoaded` применяет четыре настройки к корню, если значение не задано локально,
    стилем, выражением или анимацией;
  - локальные `False`/`Ideal`/`Grayscale` по-прежнему не перезаписываются; у встроенного
    `UserControl` также сохраняется значение, унаследованное от окна-хозяина (например,
    осознанный `Ideal`/`Grayscale` всплывающей подсказки), — политика заменяет только
    `Default`. У `Window` наследуемые значения могут прийти только из ресурсов приложения,
    поэтому там общие значения разрешены.
- `tests/GmcSmeta.Core.Tests/SharedVisualCatalogCompletionTests.cs`
  - тест политики требует регистрацию обоих типов корней;
  - новый guard `XamlRenderingOverridesUseReviewedValuesOnly` проверяет все 55 XAML:
    `TextFormattingMode` только `Display`/`Ideal`, `TextRenderingMode` только
    `ClearType`/`Grayscale`, `UseLayoutRounding`/`SnapsToDevicePixels` только `True`.
- `tests/GmcSmeta.App.Checks/VisualAuditChecks.cs`
  - offline-проверка применяет политику к `Grid` и `UserControl`;
  - отдельно подтверждает, что явный локальный отказ `False` сохраняется;
  - показывает реальное окно с встроенным `UserControl` и проверяет, что `Loaded`-обработчик
    политики срабатывает на нём, а не только на `Window`.

## Покрытие корней

| Корень | Всего | Получает политику |
|---|---:|---|
| `Window` | 28 | `Loaded`-обработчик + существующие XAML-значения |
| `UserControl` | 11 | новый `Loaded`-обработчик + существующие XAML-значения |
| Итого | 39 | все 39 |

Инвентарь XAML до изменения: 25 корней уже имели все четыре атрибута; остальные получают
значения из политики. Числовых/необоснованных значений `False` в XAML нет.

## Выполненные проверки

| Проверка | Результат |
|---|---|
| `dotnet build src/GmcSmeta.App/GmcSmeta.App.csproj -c Debug` | 0 ошибок |
| `SharedVisualCatalogCompletionTests.WindowsAndUserControlsReceiveRenderingDefaultsWithoutOverridingPopupExceptions` | PASS |
| `SharedVisualCatalogCompletionTests.XamlRenderingOverridesUseReviewedValuesOnly` | PASS |
| `SharedTypographyMetricsTests` | PASS |
| Итого профильных xUnit | 32/32 PASS |
| `dotnet run --project tests/GmcSmeta.App.Checks -- --visual-audit <temp>` | exit 0, Windows DPI 96 |
| Offline WPF: `Grid` + `UserControl` + локальный `False` + `Ideal/Grayscale` | PASS |
| Живой `Loaded` встроенного `UserControl` после `Install()` | PASS |
| Артефакты визуального аудита | 66 файлов (синтетические, вне репозитория) |

Полный xUnit/WPF-прогон по `AGENTS.md` отложен до отдельно разрешённого релиза. Один
посторонний тест `TreeAffordanceHasLargerInputTargetThanGlyph` для `EstimateSummaryPanel.xaml`
падает и на исходном `main`: он ожидает `MinHeight="24"`, а XAML содержит `Height="20"
MinHeight="0"`. К `FONT-11` это отношение не имеет; файл не изменялся.

## Что осталось за пределами среды

- Физические 125 % и 150 % Windows DPI и многомониторная проверка не выполнялись: среда даёт
  только фактический 96 DPI; матрица 120/144/192 в аудите — растровое масштабирование, а не
  смена системного DPI.
- Парная Qt/Python-визуальная приёмка не выполнялась: нет парных снимков на одинаковых данных.
- SQL, рабочая БД, схема, расчёты и `RELEASE_VERSION` не затрагивались; публикация не выполнялась.
