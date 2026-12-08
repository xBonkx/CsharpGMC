# Приёмка FONT-13 (вертикальное выравнивание текста и иконки) и SPACE-02 (раздельные семантические метрики) — 08.12.2026

Основание: `docs/UI_VISUAL_TODO_20261124.md`, разделы «Типографика — FONT» (FONT-13) и «Отступы — SPACE» (SPACE-02).
Ветка `main`, база `5bc780f8`. Бизнес-логика, SQL, финансовые расчёты и релизная версия не менялись.

## FONT-13 — критерий

> Сверить baseline TextBlock/ContentPresenter и иконки в тулбаре, chip, дереве, меню; не сдвигать текст отрицательным Margin.

### Что проверено

Во всех поверхностях «иконка + подпись» иконка и подпись имеют один вертикальный центр, а текст нигде не сдвигается отрицательным `Margin`/`Padding`.

Измерения выполняются на живом WPF-дереве (`--visual-audit`) на **скомпилированных шаблонах темы**, а не на копии разметки:

| Поверхность | Шаблон | Высота строки | Смещение центра иконки/подписи |
|---|---|---|---|
| Кнопка панели инструментов | `IconLabelPlus` + `PythonToolbarButton` | 32 DIP | 0.00 DIP |
| Узел дерева «год» | `YearNavigationTemplate` (MainWindow) | 30 DIP | 0.00 DIP |
| Узел дерева «раздел» | `ObjectNavigationTemplate` (MainWindow) | 30 DIP | 0.00 DIP |
| Пункт меню (иконка + заголовок + жест) | шаблон `MenuItem` из `MenuStyles.xaml` | `MinHeight` 32 DIP | 0.00 DIP |
| Chip шапки (КП/организация/замок/сверка) | метрики `LayoutHeaderChipPadding`/`LayoutHeaderChipMinHeight` + `UiCaptionSize` | `MinHeight` 20 DIP | 0.00 DIP |

Дополнительно проверено, что в этих поддеревьях нет отрицательных `Margin` и `Padding` ни у одного элемента.

Фикстуры специально имеют фиксированную высоту строки (32/30/20 DIP), чтобы потеря центрирования давала реальное смещение, а не округление: контрольная мутация (`VerticalAlignment="Bottom"` у подписи года) даёт **7.02 DIP** и `--visual-audit` завершается с ошибкой, после отката — 0.00 DIP и exit 0.

### Source-guards (`TextAndIconBaselineSourceTests`)

- все `IconLabel*` шаблоны `ToolbarIcons.xaml` (≥ 30): ровно один `Viewbox` и один `TextBlock`, оба `VerticalAlignment="Center"`, отрицательных отступов нет;
- `YearNavigationTemplate` и `ObjectNavigationTemplate`: иконка и подпись центрированы;
- шаблон `MenuItem`: `CheckGlyph`, `IconHost`, `HeaderHost`, `ShortcutText`, `ArrowGlyph` — все `VerticalAlignment="Center"`;
- все chip-рамки `EstimateView.xaml` (`Padding` = `LayoutHeaderChipPadding`): рамка, все `TextBlock` и `Viewbox` центрированы, отрицательных отступов нет.

## SPACE-02 — критерий

> Разделить PagePadding, EmbeddedContentPadding, DialogPadding, CardPadding, ToolbarGap, CellPadding и другие семантические метрики; одинаковые числа не всегда одна роль.

### Что проверено

`Theme/LayoutMetrics.xaml` содержит отдельные ресурсы для каждой поверхности, и каждый потребляется только своей поверхностью:

| Роль | Значение | Потребители |
|---|---|---|
| `LayoutPageMargin` | `24,18,24,14` | страницы `MainWindow.xaml` (`ObjectPage`), `AgreementCardView.xaml`, `DirectorView.xaml` |
| `LayoutEmbeddedPageMargin` | `24,6,24,14` | встроенные страницы `EstimateView.xaml`, `ContractActsWorkspace.xaml`, `EstimateTotalsPanel.xaml` |
| `LayoutDialogMargin` | `22,18,22,16` | окна `KsRequisitesWindow`, `HistoryWindow`, `OrdersWindow`, `RateTransferDialog`, `ReplaceDialog`, `StagesDialog`, `StageMoneyDialog`, `TrashWindow` |
| `LayoutFormDialogMargin` | `22,18,22,18` | формы `ContractDialog`, `ObjectDialog`, `ArchiveYearDialog`, `ConfirmDeleteDialog` |
| `LayoutCardPadding` | `18,14,18,14` | карточки `MainWindow.xaml` |
| `LayoutToolbarPadding` | `10,4,10,4` | стиль `PythonToolbarButton` (`ActionStyles.xaml`) |
| `LayoutCellPadding` | `4,3,4,3` | ячейка таблицы (`GridAndTabStyles.xaml`) |
| `LayoutFormFieldMargin` / `LayoutFormScrollInset` | `0,0,0,9` / `12` | поля форм (`ContractDialog`, `ObjectDialog`, `KsRequisitesWindow`) |

Проверено, что роли не являются алиасами (страница ≠ встроенная страница ≠ диалог ≠ форма ≠ карточка ≠ тулбар ≠ ячейка) и что ни одно `Window` не использует страничную, ячейковую или тулбарную роль вместо собственной диалоговой метрики.

## Выполненные проверки

| Проверка | Результат |
|---|---|
| `dotnet build GmcSmeta.slnx --nologo -v q` | 0 ошибок |
| `dotnet test` (фильтр `TextAndIconBaseline \| SharedLayoutMetrics \| SharedSpacingOwnership \| SharedTypographyMetrics`) | 56/56 PASS |
| `--visual-audit` | exit 0; `FONT-13 baselines: … 0.00 DIP …` |
| Контрольная мутация центрирования | ожидаемое падение (7.02 DIP, exit 1), изменения откатаны |

## Ограничения

- Парная пиксельная съёмка Qt-окна и физические 125/150 % DPI не выполнялись: масштаб дисплея не менялся, инструменты браузера не снимают нативные окна. Все измерения — на реальных ресурсах WPF при DPI 96.
- Chip измерен на метриках темы и разметке `EstimateView.xaml` (сам `EstimateView` требует SQL-соединения); факт центрирования разметки закреплён source-guard-ом.
- Полный прогон всего набора тестов не запускался (по AGENTS.md — только при отдельно разрешённом релизе).
