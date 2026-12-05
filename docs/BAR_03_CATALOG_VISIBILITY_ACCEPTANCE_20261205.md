# BAR-03 — видимость «Из справочника»: приёмка 05.12.2026

База C# `4cb59641`, Python `256d7e969825c3f8cb057e28159875033b9baf61`. Правка BAR-03 выполнена поверх этой базы. Приёмка — настоящее окно WPF на одноразовой локальной базе `GmcSmetaPilot_E2E_*` с 2500+ позициями, изолированный рабочий стол, 96 DPI.

## Что показывает Python

| Место | Поведение |
|---|---|
| `kp_editor.py:389` | `t_cat = tool("Из справочника", "book", …)` создаётся всегда. |
| `kp_editor.py:642` | `t_cat` входит в `bar_tools` и виден по умолчанию. |
| `kp_editor.py:745–762` (`_fit_toolbar`) | Кнопки добавления скрываются только при `_lock`: `for t_ in (self.t_pos, self.t_cat): t_.setVisible(False)`. |
| `kp_editor.py:3682–3729` (`_sync_lock`) | `_lock = bool(c.locked) or c.stage_of is not None`; `t_pos`/`t_cat` получают `setEnabled(not self._lock)`. |

Итог: «Из справочника» видна на обычном несблокированном КП и на этапе/остатке не показывается. Отдельной модели прав записи в Python нет.

## Что изменено в C#

- `EstimateVisualPolicy.ShowAddActions(locked, stageView)` — только видимость, как в Python: `!locked && !stageView`.
- `EstimateVisualPolicy.CanUseAddActions(locked, stageView, canEdit)` — доступность команды: видимость и право записи.
- `EstimateView.UpdateAddToolbarVisibility` использует `_doc.IsStage` (этап и остаток, как `stage_of is not None`), а не только `StageRest`, и раздельно задаёт `Visibility` и `IsEnabled`. `AddOptionsButton` и `CatalogAddButton` привязаны в XAML к `AddRowButton.IsEnabled`, поэтому на базе без права записи все три остаются видимыми и становятся недоступными, а не исчезают.
- Обработчики и защита записи не менялись: `AddFromCatalog_Click` по-прежнему проверяет блокировку, конфликт ревизии и `CanAppendImport` → `CommandWriteCurrent` → `CanEditEstimateHeader`.

## Проверки

| Проверка | Результат |
|---|---|
| `EstimateVisualPolicyTests` — видимость по `locked`/`stage` и доступность по праву записи | PASS |
| `EstimateHeaderToolbarParitySourceTests` — исходная связка политики и `CanEditEstimateHeader` | PASS |
| Профильный xUnit-фильтр (2 класса) | 36/36 PASS |
| WPF `EstimateToolbarDesignChecks` на обычном несблокированном документе | «Из справочника» видима и доступна; PASS |
| WPF `EstimateToolbarChecks`: нажатие реальной кнопки «Из справочника» | Диалог каталога открылся, SQL-снимок не изменился; PASS |
| `GMC_PILOT_E2E_CASE=estimate-toolbar` | 4/4 PASS, одноразовая база удалена штатной оснасткой |
| Release build App.Checks | 0 ошибок |

Финальный журнал WPF:

```
PASS estimate toolbar layout and glyphs at 96 DPI.
Toolbar sort scroll: 700 -> 700
PASS Estimate views: sorting, grouping, filters, search, columns, purchase and totals.
Estimate dialog: catalog.
Estimate dialog: properties.
Estimate dialog: Excel and PDF.
PASS Estimate dialogs: actions, add, catalog, stage, properties and two export pickers.
PASS Estimate edits: price, amount, quantity, group edit, quick add with draft name, delete, undo and redo.
```

Честная оговорка: два предварительных запуска были прерваны внешним таймаутом изолированного рабочего стола и временным SQL-таймаутом на чтении снимка; правки продукта между ними не вносились. Финальный прогон на итоговом коде — 4/4 PASS.

## Ограничения

- Живой сценарий проверяет обычный разблокированный документ в разрешённой Pilot-базе. Скрытие на подписанном документе и на этапе/остатке подтверждено политикой и xUnit, но не отдельным WPF-окном.
- Недоступность на базе без права записи подтверждена кодом/XAML-привязкой и юнит-тестами; запуск на производственной базе по правилам не выполнялся.
- Физический масштаб 125% и 150% остаётся открытым в QA-14.
- Полный релизный прогон отложен. Версия и `RELEASE_VERSION` не менялись, рабочая БД не открывалась, релиз не публиковался.

Артефакты: `outputs/bar03-pilot-final/report.md`, `outputs/bar03-pilot-final.log`, `outputs/estimate-toolbar-wpf.log`, `outputs/estimate-toolbar-design`.
