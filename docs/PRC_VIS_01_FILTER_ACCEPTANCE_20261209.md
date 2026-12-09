# PRC-VIS-01 — DONE, 09.12.2026

Проверено на C# main `015af547` без изменений production-кода (добавлена только офлайн-проверка и документация). Рабочая БД не открывалась, SQL не выполнялся; версия и релиз не менялись.

## Исходный критерий

**PRC-VIS-01:** Поиск с очисткой и выделение выбранных систем, без зависимости от открытого Popup. Критерий: точный glyph, min150, текст 0/1/2/N, tooltip длинного имени, clear возвращает фокус, сохраняет прочие фильтры; проверить Windows/DPI.

## Сверка с эталоном

Python `proc_view.py:173–187` (`clearButtonEnabled`, ведущая лупа, поставщик min140) и `common.py SystemPicker` (min150, акцент выбранного независимо от Popup, подпись 0/1/2/N, radius8/padding5,10).

| Элемент | Python | C# (измерено) |
|---|---|---|
| Лупа поиска | leading icon 16 DIP, muted | `LayoutSmallSearchIcon` 16×16, `GlyphSearch`, `#94A3B8`, отступ 9 DIP |
| Placeholder | «Найти позицию…» | тот же текст, видим при пустом поле, скрывается при вводе |
| Очистка | встроенная clear-кнопка | `IconOnlyX`, 26×26, `Collapsed` при пустом поле, возвращает фокус в поиск |
| Фильтр систем | `SystemPicker`, min150 | `PythonToolToggle`, `MinWidth=150`, `MaxWidth=220`, точный `GlyphChevronDown` 12 DIP |
| Подпись систем | 0/1/2/N | «Все системы» / имя / «A, B» / «Систем: N» |
| Акцент выбранного | `#E8F0FE`/`#2563EB`/`#1E40AF` Semibold | те же значения через `Tag=filtered`, независимо от `Popup.IsOpen` |
| Длинное имя | ellipsis + tooltip | `CharacterEllipsis`, полный список в tooltip, ширина ≤220 DIP |
| Прочие фильтры | сохраняются | категория «Просрочено», поставщик и системы не меняются при очистке поиска |

## Результат runtime-замера

Скомпилированная `ProcurementPane` с синтетическими строками и тремя системами, без SQL:

| Проверка | Результат |
|---|---|
| Поиск: стиль, tooltip, лупа | `PythonIconSearch`, точный `GlyphSearch` 16×16 `#94A3B8` |
| Пустой поиск | placeholder виден; clear `Collapsed`, ширины не занимает |
| Ввод текста | placeholder скрыт; clear видим 26×26 |
| Нажатие «Очистить» | текст пуст, placeholder вернулся, фокус в поле, clear снова `Collapsed` |
| Системы: 0 | «Все системы», `Tag=null`, подсказка о выборе |
| Системы: 1 | «Система A · #1», tooltip = имя, акцент `#E8F0FE`/`#2563EB`/`#1E40AF` Semibold |
| Системы: 2 | «Система A · #1, Система A · #2» |
| Системы: 3 | «Систем: 3», tooltip со всеми тремя именами |
| Длинное имя | ширина 220 DIP, `CharacterEllipsis`, полный tooltip |
| Сброс систем | «Все системы», `Tag=null`, все `IsSelected=false`, ids пусты |
| Независимость от Popup | подпись/акцент меняются без открытия `Popup` |
| Сохранение фильтров | после очистки поиска остались «Просрочено», выбранный поставщик и система |
| PNG 96/120/144 DPI | строка фильтров с поиском и выбранной системой |

## Проверки

| Проверка | Результат |
|---|---|
| Release build `GmcSmeta.App.Checks` | **0 ошибок** |
| `--procurement-filter-check outputs/prc_vis_01` | **PASS** на 96/120/144 DPI |
| `--offline-check` | **PASS**, новая проверка включена |
| `ProcurementFilterVisualSourceTests` + `ProcurementScopeFilterTests` + `ProcurementViewFilterTests` | **38/38 PASS** |

Команды:

```powershell
dotnet build tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release
dotnet test tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj -c Release --no-build `
  --filter "FullyQualifiedName~ProcurementFilterVisualSourceTests|FullyQualifiedName~ProcurementScopeFilterTests|FullyQualifiedName~ProcurementViewFilterTests"
tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe --procurement-filter-check outputs/prc_vis_01
tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe --offline-check
```

## Доказательства

- `outputs/prc_vis_01/prc-vis-01-filter.png` (+ `-120`, `-144`) — поиск с текстом, очисткой и выбранной системой.
- `tests/GmcSmeta.App.Checks/ProcurementFilterChecks.cs` — новый runtime-замер; включён в `--offline-check`.
- CLI-флаг `--procurement-filter-check`.
- `tests/GmcSmeta.Core.Tests/ProcurementFilterVisualSourceTests.cs` — исходный контракт (без изменений).

## Остаток

- Физический Windows-снимок и same-data Python capture недоступны; проверен offline-рендер 96/120/144 DPI.
- Полный прогон xUnit/WPF отложен до отдельно разрешённого релиза; выполнены целевой xUnit и полный offline WPF.
