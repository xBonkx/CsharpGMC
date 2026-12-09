# Приёмка SHIP-VIS-01/02/03 — выдача

Дата: 09.12.2026. Ветка/база: `main`, `a8fbace1` + коммит этого блока.
Среда: Windows 10, 96 DPI, WPF Release. Рабочая БД и SQL Server не открывались,
рабочая панель не использовалась. Проверка выполнена на скомпилированном
`ShipmentsPane` с синтетическими данными и `_needsReloadAfterAttach=false`,
поэтому SQL-чтение не запускается.

## Что проверялось

Новый `tests/GmcSmeta.App.Checks/ShipmentDesignChecks.cs` (режим
`--shipment-design-check`, также входит в `--offline-check`):

- SHIP-VIS-01 — поиск и панель действий: ширина поля 190 DIP, лупа
  `GlyphSearch` цвет `#94A3B8`, placeholder «Найти…», очистка `IconOnlyX`
  26×26 (скрыта при пустом тексте, появляется при вводе, очищает и возвращает
  фокус), подписи и исходные шаблоны `IconLabelMore/Edit/Check/Upload/X`,
  tooltip stock/rest; узкое окно 900 DIP без обрезки.
- SHIP-VIS-02 — четыре шага: черновик с получателем и двумя строками даёт
  `done/done/now/pending`; текущий шаг `#E8F0FE`/`#1E40AF` Bold, выполненный
  `#15803D` с `✓`, три разделителя 12 DIP; успешный экспорт переводит шаг 3 в
  `done`, а шаг 4 — в `now`; подтверждённая ведомость (`Fixed`) закрывает все
  четыре шага; пустой экран скрывает панель и снимает подсветку экспорта.
- SHIP-VIS-03 — карточки: номер/дата, Bold + Wrap и полный tooltip/accessible
  name, предупреждение `#B45309` для «кому — не указано», исходные плашки
  `#FEF3E2`/`#B45309` SemiBold и `#E7F6EC`/`#15803D` Normal, склонение
  количества (1/2/4/5/11/21/22/25), tooltip получателя, выделение
  `#E8F0FE`/`#2563EB`.

## Фактические результаты

```
PASS SHIP-VIS-01: 190-DIP adaptive icon search (shared 34-DIP style, no local height)
PASS SHIP-VIS-02: four-step bar blue/green/muted, fixed and export transitions
PASS SHIP-VIS-03: card title/tooltip, warning, Ok/Warn pills, declension, selection
```

Измерения: поле поиска — 190 DIP по ширине; высота адаптивная (общий стиль
`PythonIconSearch`, без локального `Height`/`Padding`, в строке тулбара
1366 DIP отрисовалось 38 DIP). Фиксированные 32 DIP были намеренно заменены
адаптивным icon-полем в `ae5e1734`, это закреплено
`ShipmentToolbarVisualSourceTests`; проверено отсутствие локальной высоты и
отсутствие обрезки при 900 DIP. Кнопки очистки/шагов/действий сохранили
исходные глифы и подписи.

PNG-доказательства 96/120/144 DPI записаны в `outputs/ship_vis`
(`ship-vis-01-search*`, `ship-vis-02-export*`, `ship-vis-02-fixed*`,
`ship-vis-03-cards*`, 12 файлов, все непустые).

## Проверки

- `dotnet build GmcSmeta.slnx -c Release --nologo` — 0 ошибок.
- `--shipment-design-check` — PASS (exit 0).
- `--offline-check` — PASS (exit 0).
- Профильные xUnit `FullyQualifiedName~Shipment` — 108/108 PASS.

Сборка `main` после `cffbd9cb` уже исправлена вышестоящими коммитами
(`ReadSpecificationAreaMode`, v1.35.7); отдельных правок Core в этот блок не
входит.

## Остаток

- Физические Windows 125%/150% DPI и парная Python-съёмка тех же данных
  недоступны в этой среде; вместо них — 96/120/144 DPI render и документированные
  значения.
- Живой SQL-readback выбора карточки, фактическое редактирование и прокрутка
  2500+ строк не повторялись: путь readback не менялся и покрыт существующими
  source/domain тестами; рабочая БД не открывалась.
- Полный xUnit/WPF-прогон отложен до отдельно разрешённого релиза.
