# FONT-05 / FONT-06 — приёмка второстепенных подписей и денежных значений карточек

Дата: 07.12.2026. База: `dff5b2bf` (main), ветка `main`.

Эталон — фактическая Python TEST-сборка `GMC-Smeta.exe` (PyInstaller, `PYZ-00.pyz` из
`builds\20261128-133920-29386125\Python\work\GMC-Smeta`), модуль `smeta.ui.theme`, функция `qss()`.
Её стиль собирается как `''.join([...])` из последовательных блоков (base → v2 → «v3 look»),
поэтому в Qt действует **последнее** определение каждого селектора. Это важно: `QLabel#H1`
встречается трижды (16 / 17 / 18 pt), и эффективное значение — 18 pt.

## Эффективные правила Python (конец `qss()` и локальные overrides)

| Селектор | Итог в Qt | Где задан |
|---|---|---|
| `QLabel#AppSub` | `muted` `#64748B`, 8.5 pt | base-блок |
| `QLabel#TileLabel` | `muted`, 8.5 pt, 600 | «v3 look» (последнее) |
| `QLabel#Crumb`, `QLabel#Muted` | `muted`, размер не задан → наследует 10 pt body | base-блок |
| `QLabel#Chip` / `ChipGrey` / `Ok` / `Warn` / `Bad` | 8.5 pt (Chip/Warn — 600) | base-блок |
| `QLabel#TileValue` | 15 pt, 700 | «v3 look» (последнее) |
| `QLabel#Big` | 15 pt, 700 | base-блок |
| подпись НДС/скидки в итоговой плитке | 9 pt, `rgba(255,255,255,0.9)` | `kp_editor` inline |
| `QLabel#H1` | **18 pt**, 700, letter-spacing −0.3 px | «v3 look» (последнее) |

## FONT-05 — размер второстепенных подписей

Критерий: caption, muted, breadcrumb, дата, НДС, этап — размер и контраст по эталону; длинные подписи не обрезаются.

| Роль | Python | C# | Результат |
|---|---|---|---|
| Caption / `#TileLabel`, `#AppSub`, `#Chip` | 8.5 pt = 11.3333 DIP, 600 у TileLabel | `UiCaptionSize` 11.3333, `UiCaption`/`PythonTileLabel` SemiBold | совпадает |
| Breadcrumb / `#Crumb`, `#Muted` | 10 pt = 13.3333 DIP | `UiSecondaryText` без `FontSize` (наследует `UiBodySize` 13.3333), `UiMutedTextBrush`; заголовочная строка `SubtitleText` — `UiBodySize` + muted | совпадает (ранее уже было приведено) |
| Дата/источник акта (список КС-2) | `#Muted` 10 pt | было `UiCaptionSize` 8.5 pt | **исправлено** → `UiBodySize` + `UiMutedTextBrush` |
| Чип «этап»/статус | 8.5 pt | `UiCaption` 8.5 pt | совпадает |
| НДС/скидка в итоге | 9 pt = 12 DIP, `rgba(255,255,255,0.9)` | `UiTotalDetailSize` 12, `#E6FFFFFF` | совпадает |
| Длинные подписи | фиксированные QLabel | `TextWrapping="Wrap"` + `LineStackingStrategy="MaxHeight"` + `ToolTip` | не обрезаются (WPF мягче эталона) |

**Контраст.** Основной muted в C# — `#526174` (≈6.3 : 1 на белом), в Qt — `#64748B` (≈4.8 : 1 на белом).
Это осознанное затемнение, зафиксированное при FONT-10: оба значения проходят WCAG AA для обычного
текста, а C# остаётся читаемым на палевых поверхностях диалогов; отключённый текст — `#59697D`.
Размер ролей при этом строго совпадает с эталоном; отклонение по цвету оставлено документально.

## FONT-06 — размер денежных значений карточек

Критерий: `UiValueSize` и вес итоговых чисел на трёх типах карточек, включая accent white; одинаковая иерархия.

| Тип карточки | Qt | C# | Результат |
|---|---|---|---|
| Карточка договора/объекта | `#Big` 15 pt/700 = 20 DIP/700 | `UiValueSize` 20 + Bold (`MainWindow` `ObjectTotalValue`, сумма карточки) | совпадает |
| Плитки сравнения (в т.ч. accent) | `#TileValue` 15 pt/700 | `PythonTileValue` (`UiValueSize` 20, Bold), accent — только `Foreground=White` | совпадает |
| Итоговая плитка сметы | 18 pt/700 = 24 DIP | `PythonTileValue` + `UiGrandTotalSize` 24 (после FONT-04) | совпадает |
| Иерархия | значение карточки 15 pt < итог 18 pt | 20 DIP < 24 DIP | совпадает |

Версия `#TileValue` 13 pt/600 из base-блока перекрыта финальным «v3 look» (15 pt/700), поэтому
`UiValueSize` 20 DIP корректен; уменьшать его не требуется.

## FONT-04 — исправление предыдущей приёмки

В проходе FONT-03/04 `#H1` был прочитан по первому вхождению (16 pt), и `UiH1Size` уменьшили с 24 до
21.3333 DIP. Полный разбор `qss()` показывает, что последнее правило — `QLabel#H1 { font-size: 18pt;
font-weight: 700; letter-spacing: -0.3px; }`, то есть **исходные 24 DIP были верны**, а изменение —
регрессия. `UiH1Size` возвращён к 24 DIP; ожидания в тестах и `--visual-audit` приведены к 18 pt.
Прежний отчёт `FONT_TABLE_AND_HEADING_SIZES_ACCEPTANCE_20261207.md` исправлен.

## Проверки

- `dotnet test tests/GmcSmeta.Core.Tests --filter "…SharedTypography|…DirectorAndCard|…RemainingVisual|…VisualFontWeightRole|…EstimateTypography|…EstimateMoneyCard|…SharedTextRole|…EstimateTotalsVisual"` — **99/99 PASS**.
  Новые: `SecondaryCaptionsAndCardValuesUseTheirQtRoles` (8.5/10/9/15/18 pt, `UiSecondaryText` без локального размера), `ActRowMetaLineUsesBodyMutedInsteadOfCaption`.
- `--visual-audit` — **exit 0**: H1 = 18 pt, подпись НДС 9 pt, `PythonTileLabel` 8.5 pt/600 с переносом,
  muted-текст без локального размера, `PythonTileValue` 15 pt/700, accent white, итог выше значения карточки.
  Строки: `Resolved UI font: Segoe UI`, `Shared typography roles and natural line heights checked (no SQL).`
  (HOME-14 в этом проходе не перезапускался: раскладку главной меняет только возврат H1 к уже принятым 24 DIP, ранее 10/10.)

## Ограничение

Парная пиксельная съёмка Qt/WPF на одних данных и физические 125/150 % DPI недоступны
(инструменты браузера не снимают нативные окна, масштаб дисплея не менялся). Полный прогон — только при разрешённом релизе.

## Изменённые файлы

- `src/GmcSmeta.App/AllContractActsWindow.xaml` — дата/источник акта: `UiBodySize` + `UiMutedTextBrush`.
- `src/GmcSmeta.App/Theme/BaseControlStyles.xaml` — `UiH1Size` 21.3333 → 24 (Qt 18 pt), комментарий обновлён.
- `tests/GmcSmeta.Core.Tests/SharedTypographyMetricsTests.cs` — H1 18 pt, новые проверки FONT-05/06.
- `tests/GmcSmeta.App.Checks/VisualAuditChecks.cs` — H1 18 pt и роли подписей/карточек.
- `docs/FONT_TABLE_AND_HEADING_SIZES_ACCEPTANCE_20261207.md`, `docs/MASTER_TODO.md`, `docs/UI_VISUAL_TODO_20261124.md`, `docs/EXECUTION_TODO_20261128.md`, `CURRENT_TASK.md`.

## Итог

FONT-05 → DONE, FONT-06 → DONE, FONT-04 скорректирован (H1 = 24 DIP).
