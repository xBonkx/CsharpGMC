# PRC-VIS-02 — DONE, 09.12.2026

Проверено на C# main `eebfc51b` без изменений production-кода. Рабочая БД не открывалась, SQL не выполнялся; версия и релиз не менялись.

## Исходный критерий

**PRC-VIS-02:** Геометрия и палитра таблицы закупок, цвет подраздела, оригинальный warning glyph. Критерий: padding 4,4/6,8, минимум 27 DIP без фиксированной высоты, нет чередования, системные/прочие группы и предупреждения совпадают с эталоном, сохраняются перенос, выделение и виртуализация; Windows/DPI/2500+ строк.

## Сверка с эталоном

Значения взяты из уже зафиксированного разбора Python `aa6b34dcf0314df93086a297f01d549ff58cf705` (`proc_view.py:304–329`, `460–466`, `693–699`; `theme.py`), записанного в [истории доказательств](UI_VISUAL_TODO_20261124.md#L308):

| Элемент | Python | C# (измерено) |
|---|---|---|
| Ячейка | padding 4,4 | `ProcurementCell` = `4,4` |
| Заголовок | 8 px по вертикали, 6 px по горизонтали | `6,8` DIP |
| Минимум строки | нет фиксированной высоты | `MinRowHeight=27`, `RowHeight` — MultiBinding к шрифту и режиму переноса |
| Чередование | нет | `AlternationCount=0` |
| Верхняя группа | `system_row` #F1F4F9 | `#F1F4F9` |
| Подсистема | `subsystem_row` #E8F5FC | `#E8F5FC` |
| Предупреждение | alert 16 DIP, warn #B45309 | `GlyphAlert`, `Viewbox 16`, stroke `#B45309` |
| Перенос | есть | оба режима, строка растёт только при Wrap |

## Результат runtime-замера

Скомпилированная `ProcurementPane` с синтетическими строками, без SQL и без записи в профиль:

| Проверка | Результат |
|---|---|
| Ячейка «Наименование» | `Padding = 4,4,4,4` |
| Заголовок «Наименование» | `Padding = 6,8,6,8` |
| `MinRowHeight` | 27 DIP |
| `RowHeight` | привязан (MultiBinding), не константа; `NaN` при Wrap, 27 при NoWrap |
| Реализованные строки | высота не ниже 27 DIP |
| Чередование | `AlternationCount = 0` |
| Подсистема (ParentSystemId) | фон `#E8F5FC` |
| Верхняя/прочая группа | фон `#F1F4F9` |
| Warning glyph | виден только у проблемной строки, `GlyphAlert` 16 DIP, `#B45309`; у чистой — `Collapsed` |
| Wrap включён (in-memory) | `TextWrapping=Wrap`, `TextTrimming=None`, длинное имя увеличивает высоту строки |
| Wrap выключен (in-memory) | `TextWrapping=NoWrap`, `TextTrimming=CharacterEllipsis`, высота как у обычной строки |
| 60 строк | виртуализация активна, реализовано меньше всех строк |
| Выделение ячейки | сохраняется после прокрутки к последней строке и обратно |
| PNG 96/120/144 DPI | сетка и длинная строка содержат отрисованный контент |

Общая настройка переноса переключалась только в памяти тестового процесса; файл `wrap-names.txt` не изменялся.

## Проверки

| Проверка | Результат |
|---|---|
| Release build решения | **0 ошибок** |
| `ProcurementGridVisualSourceTests` + `ProcurementPreviewLayoutSourceTests` + `ProcurementFilterVisualSourceTests` + `ProcurementDisplayTests` + `ProcurementInlinePreviewTests` + `ProcurementViewFilterTests` + `ProcurementShipmentDesignCompletionTests` | **64/64 PASS** |
| `--procurement-grid-check outputs/prc_vis_02` | **PASS** на 96/120/144 DPI |
| `--offline-check` | **PASS**, новая проверка включена |

Команды:

```powershell
dotnet build GmcSmeta.slnx -c Release
dotnet test tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj -c Release --no-build `
  --filter "FullyQualifiedName~ProcurementGridVisualSourceTests|FullyQualifiedName~ProcurementPreviewLayoutSourceTests|FullyQualifiedName~ProcurementFilterVisualSourceTests|FullyQualifiedName~ProcurementDisplayTests|FullyQualifiedName~ProcurementInlinePreviewTests|FullyQualifiedName~ProcurementViewFilterTests|FullyQualifiedName~ProcurementShipmentDesignCompletionTests"
tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe --procurement-grid-check outputs/prc_vis_02
```

## Доказательства

- `outputs/prc_vis_02/prc-vis-02-grid.png` (+ `-120`, `-144`) — скомпилированная панель с обеими группами и warning glyph.
- `outputs/prc_vis_02/prc-vis-02-long-row.png` (+ `-120`, `-144`) — строка с длинным наименованием.
- `tests/GmcSmeta.App.Checks/ProcurementGridDesignChecks.cs` — новый runtime-замер; включён в `--offline-check`.
- CLI-флаг `--procurement-grid-check`.
- `tests/GmcSmeta.Core.Tests/ProcurementGridVisualSourceTests.cs` — исходный контракт геометрии/виртуализации/групп/предупреждения.

## Остаток

- Физический Windows-снимок и same-data Python capture недоступны (нет локального эталонного checkout). Offline-рендер выполнен на 96/120/144 DPI, значения сверены с зафиксированным Python-разбором выше.
- Полный прогон xUnit/WPF отложен до отдельно разрешённого релиза.
- История движений, иконка цеха, плашки статусов и footer остаются отдельными задачами.
