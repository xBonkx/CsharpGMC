# Приёмка SHIP-VIS-04/05 — фильтры, таблица и итоги выдачи

Дата: 09.12.2026. Ветка/база: `main`, `5e72e729` + правки этого блока.
Среда: Windows 10, 96 DPI, WPF Release. Рабочая БД и SQL Server не открывались.
Проверка выполнена на скомпилированном `ShipmentsPane` с синтетическими строками,
`_needsReloadAfterAttach=false` и `_snapshotCanWrite=true`; SQL-чтение и запись не
запускаются.

## SHIP-VIS-04 — сегменты фильтров

Новый блок `AuditFilters` в `tests/GmcSmeta.App.Checks/ShipmentDesignChecks.cs`
(режим `--shipment-design-check`, также входит в `--offline-check`):

- подложка `RowFilter` — `MinWidth=330`, колонки `3*:4*:4*` (3:4:4);
- три `RadioButton` с подписями «Все строки», «Можно выдать», «В ведомости»,
  общий стиль `Segment`, подсказки, один логический родитель и без `GroupName`;
  выбор взаимоисключающий;
- без ведомости фильтр выключен; для редактируемой ведомости включается;
- «Можно выдать» оставляет строки в ведомости и доступные со склада с остатком
  (`1,2,5,6` из шести синтетических), «В ведомости» — только строки ведомости
  (`1,5`);
- смена сегмента не очищает поиск и не сбрасывает выбранный договор; поиск,
  договор и сегмент пересекаются, а не заменяют друг друга;
- выданная (`Fixed`) ведомость принудительно показывает «В ведомости», блокирует
  подложку и **не затирает** черновой выбор пользователя; после возврата в
  черновик восстанавливается прежний сегмент и все строки;
- на 2500 строках смена сегмента сохраняет вертикальную прокрутку и выбранную
  ячейку; реализуются только видимые строки (recycling).

## SHIP-VIS-05 — таблица и итоги

Новый блок `AuditTable`/`AuditLargeTable`:

- 8 колонок, все `MinWidth≥48`, «Наименование» — `*` с минимумом 240 DIP,
  строка минимум 27 DIP, без чередования, выделение `Extended`/`Cell`;
- зелёная (`#ECFDF3`) и голубая (`#EEF4FF`) палитра количества, выданное
  количество справа и Bold, `QtyHint` в подсказке;
- предупреждение о превышении склада: `#B45309`, глиф 14 DIP, скрыт при
  редактировании и у строки без превышения;
- «Останется выдать» со значением «всё» приглушено `UiMutedTextBrush`;
- заголовки групп `#F1F4F9` и подсистем `#E8F5FC`;
- редактирование ячейки количества: правый редактор, белый фон, предупреждение
  скрыто; выход из редактирования без записи;
- итоги: `LinesTile` по `ShipmentCardText.PositionCount`, `OverTile` = «1 позиция»,
  `StockWarningText` = «⚠ 1 позиция: выдаём больше, чем есть на складе»,
  `TotalTile` = «выдано 40% · осталось 3 позиции», полный tooltip о 2 из 5;
- выделенная ячейка сохраняет кисть `GridSelectionBrush`.

## Фактические результаты

```
PASS SHIP-VIS-04: 3:4:4 filter segments reuse the shared Segment style without a
GroupName, keep the draft filter while a fixed shipment forces «В ведомости», and
preserve search, document selection, scroll offset and cell selection.
PASS SHIP-VIS-05: shipment table keeps eight aligned columns, 27-DIP font-bound
rows, green/blue quantity palette with #B45309 warning and QtyHint, muted «всё»,
and the position-count totals; 2500-row scroll/selection and 96/120/144 DPI evidence.
```

PNG-доказательства 96/120/144 DPI: `outputs/ship_vis/ship-vis-04-filters*` и
`ship-vis-05-grid*` (6 файлов, все непустые).

## Проверки

- `dotnet build GmcSmeta.slnx -c Release --nologo` — 0 ошибок.
- `--shipment-design-check` — PASS (exit 0), включая 2500 строк и 96/120/144 DPI.
- `--offline-check` — PASS (exit 0).
- Профильные xUnit `FullyQualifiedName~Shipment` — 108/108 PASS.

## Остаток

- Физические Windows 125%/150% DPI и парная Python-съёмка тех же данных
  недоступны в этой среде; вместо них — 96/120/144 DPI render и документированные
  значения.
- Живая запись количества в рабочую БД не выполнялась: открыт только режим
  редактирования с отменой; SQL-путь записи не менялся и покрыт существующими
  source/domain тестами.
- Полный xUnit/WPF-прогон отложен до отдельно разрешённого релиза.
