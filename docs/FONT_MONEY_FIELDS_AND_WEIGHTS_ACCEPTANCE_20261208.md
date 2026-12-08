# Приёмка FONT-07 и FONT-08 — денежные поля и веса шрифта

Дата: 08.12.2026. База: `main` `cbc0e094` (после релизов v1.35.2 / v1.35.3 от 08.12.2026).

Эталон — установленная сборка «GMC-Smeta Python TEST»
(`C:/Users/user/AppData/Local/GMC-Smeta-Demo/builds/20261128-133920-29386125/Python/work/GMC-Smeta/PYZ-00.pyz`).
Модули `smeta.ui.*` извлечены из `PYZ-00.pyz` (несжатый marshal-TOC, zlib-модули) и дизассемблированы;
строки QSS взяты из собранного `smeta.ui.theme.qss()`, где действует последнее правило селектора.

## FONT-07 · Размер редактируемых денежных полей

**Эталон.** `KpEditor._money_edit` (`smeta.ui.kp_editor`) создаёт поле так:

```
QLineEdit → setAlignment(RIGHT) → setStyleSheet('font-size: 12pt; font-weight: 600; padding: 2px 6px;')
```

Этот же метод даёт поля `ed_smr` (СМР), `ed_tr` (Транспорт), `ed_pnr` (ПНР) в карточках итогов
сметы. `smeta.ui.ks_view` содержит ту же строку стиля — денежные поля акта КС описаны одним
контрактом: **12 pt (=16 DIP при 96 DPI), вес 600, выравнивание вправо, padding 2 px по вертикали
и 6 px по горизонтали**.

**C#.** `UiMoneyInputSize` = 16 DIP — это 12 pt без повторного ×4/3. Роль `UiMoneyTileEditor`
(`FontSize` = `UiMoneyInputSize`, `FontWeight` = SemiBold, `TextAlignment` = Right,
`VerticalContentAlignment` = Center) используется обоими денежными редакторами:

* `PythonMoneyEdit` (`EstimateViewResources.xaml`) — `SmrEdit`, `TransportEdit`, `PnrEdit`;
* `KsTileInput` (`ActsEditorView.xaml`) — `SmrInput`, `TrInput`, `PnrInput`.

**Исправлено.** Внутренний отступ денежных полей был разным и не совпадал с эталоном:
`PythonMoneyEdit` — `6,1`, `KsTileInput` — `4,2`. Оба приведены к `6,2`, то есть к Qt
`padding: 2px 6px` = 2 DIP по вертикали и 6 DIP по горизонтали; текст в правом выравнивании и
вертикальном центре теперь стоит одинаково в карточках сметы и в плитках КС.

Денежные значения в таблице сметы (`PurchaseColumn`, `WorkColumn`, `Money`) остаются на шрифте
строки и на `EstimateMoneyEditor` — как делегат Python, который рисует суммы шрифтом таблицы;
`12 pt` относится только к полям карточек, отдельным от ячеек.

**Замечание (адаптация, не расхождение карточек).** `StageMoneyDialog` (СМР / транспорт / сумма по
договору этапа) использует ту же роль `UiMoneyInputSize`; в Python `StageMode.stage_money` строит
обычные `QLineEdit` без локального стиля (body 10 pt). Диалог этапов — C#-адаптация без парного
Qt-диалога, поэтому денежная роль сохранена осознанно; расчёты и обработчики не менялись.

## FONT-08 · Normal / Medium / SemiBold / Bold

**Эталонные веса (последнее правило `qss()` + код).**

| Роль | Qt | C# |
|---|---|---|
| `QLabel#H1` | 18 pt / 700 | `UiPageHeading` + `UiH1Size` (24 DIP) Bold |
| `QLabel#H2` | 12 pt / 600 | `UiHeadingText` + `UiH2Size` (16 DIP) SemiBold |
| `QLabel#AppTitle` | 13 pt / 700 | `UiAppTitleSize` Bold |
| `QLabel#SectionTitle` | 8 pt / 700 | `UiSectionSize` (10.667 DIP) + Bold в подписях разделов |
| `QHeaderView::section` | 9 pt / 600 | `UiHeaderSize` (12 DIP) + `ReportGridHeader` SemiBold |
| `QLabel#TileLabel` / `#AppSub` / `#Chip` | 8.5 pt / 600 | `UiCaption`/`PythonTileLabel` SemiBold |
| `QLabel#TileValue` / `#Big` | 15 pt / 700 | `PythonTileValue` / карточки Bold |
| итог ИТОГО с НДС | 18 pt / 700 | `UiGrandTotalSize` 24 DIP + Bold |
| денежное поле | 12 pt / 600 | `UiMoneyTileEditor` SemiBold |
| `QPushButton` (обычная) | без веса → 400 | базовый `Button` без `FontWeight` |
| `QPushButton[primary=true]`, `[tab=true]` | 600 | `PrimaryButton`, `PythonToolbarPrimary`, `ObjectTab` SemiBold |
| `QPushButton[seg=true]` | 400, `:checked` 600 | `Segment` Normal, триггер `IsChecked` SemiBold |
| `QTreeView#Nav::item` | 400; делегат рисует годы/объекты DemiBold | `TreeViewItem` Normal, `NavigationTree` ставит SemiBold годам и объектам |
| строки таблицы | `QFont.setBold(True)` для систем, `QFont.Weight.DemiBold` для групп | `EstimateRow`: Bold для `IsSystem`, SemiBold для `IsGroup` |
| шапки блоков Сводной | `SummaryHeader.paintEvent` → `setBold(True)` | `SummaryHeaderBands` — `FontWeights.Bold` |
| `QLabel#SegName` | 500, `[on="true"]` 700 | отдельного виджета в C# нет; сегменты режимов используют `Segment` (400/600) |

**Исправлений в весах не потребовалось:** все перечисленные роли уже совпадали с эталоном. Добавлены
регрессии, чтобы таблица выше не разошлась с кодом.

## Проверки

* `dotnet test tests/GmcSmeta.Core.Tests --filter "MoneyFieldAndWeight|EstimateMoneyCard|SharedTypography|VisualFontWeight|DirectorAndCard"` — **69/69 PASS**.
* Новый `MoneyFieldAndWeightParityTests`: размер/вес/выравнивание/отступ обоих денежных редакторов,
  таблица весов qss → WPF, веса строк таблицы и навигации, Bold шапок Сводной.
* `dotnet run --project tests/GmcSmeta.App.Checks -- --visual-audit` — **exit 0** на реальных ресурсах
  WPF: денежный редактор 16 DIP/SemiBold/Right/Center и крупнее body, H1 700, H2 600, `Segment` 400 →
  600 при выборе, `Resolved UI font: Segoe UI`.

## Ограничения

* Парная пиксельная съёмка окна Qt и C# не выполнялась; фактические 125/150 % DPI не снимались
  (масштаб дисплея не менялся). Проверено на Windows DPI 96 в реальных WPF-ресурсах и офлайн-фикстурах.
* Отступ `6,2` проверен по исходникам и мере WPF-фикстуры; положение текста в живом окне на
  нестандартном DPI не снималось.
* Рабочая БД, SQL, расчёты, версия и релиз не затрагивались.
