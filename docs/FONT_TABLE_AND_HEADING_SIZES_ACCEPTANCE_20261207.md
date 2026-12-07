# FONT-03 / FONT-04 — размер текста таблиц и размеры заголовков

Дата: 07.12.2026. База: `main` `58763074`. Windows 10 (10.0.19045), DPI 96, без SQL, без рабочей БД, без изменения версии и релиза.

Эталон: установленная локально сборка «GMC-Smeta Python TEST» (`GMC-Smeta-Demo/builds/20261128-133920-.../Python/dist/GMC-Smeta/GMC-Smeta.exe`). Модули `smeta.ui.theme`, `smeta.ui.kp_editor`, `smeta.ui.object_view` извлечены из PyInstaller `PYZ` и разобраны.

## FONT-03 — размер текста таблиц при равном масштабе

Критерий: при равном table zoom сравнить шрифт обычных и системных строк и ширину чисел; снимок C# 90 % не доказательство дефекта размера.

**Python** (`KpEditor._apply_zoom_style`):

```python
base = QApplication.font().pointSizeF() or 10.0
pt  = base * self.zoom
hpt = base * 0.95 * self.zoom
QTreeView ... { font-size: {pt:.1f}pt; } QHeaderView::section { font-size: {hpt:.1f}pt; }
# + QPushButton { font-size: pt } для PosTree
# комментарий: "Bold / italic rows take their font from the table"
```

**C#**: `EstimateVisualPolicy.TableFont(UiBodySize, UiEstimateHeaderZoomRatio=0.95, zoom)` → `(body × zoom, body × 0.95 × zoom)`, применяется к `EstimateGrid.FontSize` и к стилю заголовка колонок. Формула та же, шаг тот же, второго множителя нет.

**Проверено на реальных ресурсах** в `VisualAuditChecks.RunEqualZoomTableTypographyChecks`:

- тело таблицы = Qt 10 pt = 13.3333 DIP при 100 %;
- при zoom 0.8 / 1.0 / 1.25 / 1.5 / 1.8 тело = `body × zoom` ровно один раз;
- отношение заголовок/тело = 0.95 на каждом шаге;
- системная строка отличается только весом: высота текста при том же размере совпадает с обычной строкой (проверяется измерением `TextBlock` Normal vs SemiBold).

Ограничение: попиксельное сравнение ширины цифр с Qt на одних данных не выполнялось (Qt-окно не открывалось); паритет подтверждён формулой из Python-модуля и измерением в реальном WPF.

## FONT-04 — размер заголовков

Критерий: H1/H2 и заголовок приложения сверить с Python; не использовать произвольный `FontSize=17/19/21` вместо семантического ресурса.

**Python QSS** (`theme.py`): `QLabel#H2 { 12pt/600 }`, `QLabel#AppTitle { 13pt/700 }`. `#H1` используется в `ObjectPage` (заголовок объекта), `DirectorPage`, `EmptyPage` («Выберите объект слева»).

**Исправление 07.12.2026 (проход FONT-05/06).** В этом проходе `#H1` был прочитан по первому вхождению в собранном QSS (16 pt) и `UiH1Size` уменьшили до 21.3333 DIP. Полный разбор `smeta.ui.theme.qss()` (Python TEST-сборка, `PYZ-00.pyz`) показал, что стиль — это `''.join([...])` из последовательных блоков и действует последнее правило: `QLabel#H1 { font-size: 18pt; font-weight: 700; letter-spacing: -0.3px; }`. Исходные 24 DIP были верны; изменение откатано. [Приёмка](FONT_SECONDARY_AND_CARDS_ACCEPTANCE_20261207.md).

**Было / стало в C#**:

| Роль | Python | Было | Стало |
|---|---|---|---|
| `UiH1Size` (страничные и объектные заголовки) | 18 pt = 24 DIP (последнее правило qss()) | 24 DIP | **24 DIP** (изменение на 21.3333 откатано) |
| `UiH2Size` | 12 pt = 16 DIP | 16 DIP | без изменений |
| `UiAppTitleSize` | 13 pt = 17.3333 DIP | 17.3333 DIP | без изменений |
| `UiGrandTotalSize` (денежный итог) | 18 pt = 24 DIP | 24 DIP (`ActsEditorView.TotalValue` брал `UiH1Size`) | 24 DIP через собственный ресурс |

`ActsEditorView.TotalValue` переведён с `UiH1Size` на `UiGrandTotalSize`: визуально те же 24 DIP, но денежный итог больше не привязан к роли заголовка. Все заголовки остались на семантическом ресурсе, числовых `FontSize` нет (guard FONT-12).

**Проверки**

- `dotnet test tests/GmcSmeta.Core.Tests --filter "…SharedTypographyMetricsTests|…EstimateTypographyAndToolsSourceTests|…VisualFontWeightRoleTests|…DirectorAndCard"` — 99/99 PASS после исправления (`QtPointRolesConvertOnce` ожидает H1 = 18 pt).
- `--visual-audit` — exit 0: H1 = 18 pt, H1 > H2, `UiGrandTotalSize` = 18 pt, плюс проверки FONT-03/05/06.
- `--director-home14-check` — `PASS HOME-14 director headers: 10/10 readable at 1615 DIP (1920 shell) and narrow 1013 DIP`; в исправленном состоянии H1 снова 24 DIP, то есть совпадает с той версией, на которой HOME-14 был принят.

**Ограничение**: физические 125/150 % DPI и парные пиксельные снимки Qt/WPF не выполнялись; полный прогон отложен до релиза по указанию владельца.

## Изменённые файлы

- `src/GmcSmeta.App/Theme/BaseControlStyles.xaml` — `UiH1Size` 24 DIP (Qt 18 pt), комментарий с источником.
- `src/GmcSmeta.App/ActsEditorView.xaml` — денежный итог на `UiGrandTotalSize`.
- `src/GmcSmeta.App/Theme/TypographyMetrics.xaml` — комментарий H1 16 pt.
- `tests/GmcSmeta.Core.Tests/SharedTypographyMetricsTests.cs` — ожидание H1 16 pt.
- `tests/GmcSmeta.App.Checks/VisualAuditChecks.cs` — роли заголовков и проверки равного масштаба таблицы.
- `docs/FONT_TABLE_AND_HEADING_SIZES_ACCEPTANCE_20261207.md`, `docs/MASTER_TODO.md`, `docs/UI_VISUAL_TODO_20261124.md`, `docs/EXECUTION_TODO_20261128.md`, `CURRENT_TASK.md`.

## Итог

FONT-03 → DONE, FONT-04 → DONE (размер H1 исправлен 07.12.2026: эффективное правило Python — 18 pt).
