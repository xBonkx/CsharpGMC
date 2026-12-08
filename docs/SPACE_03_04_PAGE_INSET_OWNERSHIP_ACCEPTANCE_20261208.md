# Приёмка SPACE-03 (один владелец внешнего отступа страницы) и SPACE-04 (без дублирования родительского и вложенного отступа) — 08.12.2026

Основание: `docs/UI_VISUAL_TODO_20261124.md`, раздел «Отступы — SPACE».
Ветка `main`, база `3b59c24b`. Бизнес-логика, SQL, финансовые расчёты и версия не менялись.

## Критерии

- **SPACE-03:** для каждой страницы зафиксировать путь host→root; один уровень отвечает за общий край, внутренние padding используются только для смысловых блоков.
- **SPACE-04:** сопоставить `root.setContentsMargins`/`child.setContentsMargins` Python с фактическими XAML-ancestor; не удалять отступы, предусмотренные эталоном.

## Эталон Python (фактические `setContentsMargins`)

Извлечено из установленной Python TEST-сборки (`PYZ-00.pyz`, модули `smeta.ui.*`, аргументы вызовов `setContentsMargins`):

| Модуль Python | Margins | Роль |
|---|---|---|
| `object_view.ObjectPage` (root) | `24,18,24,14` | страница объекта |
| `object_view.ObjectPage` (обзор/сетка/документы) | `0,0,0,0`, `0,0,4,0`, `16,10,16,10` | внутренние блоки, без повтора страницы |
| `director_view.DirectorPage` | `24,18,24,14` | страница «Главная» |
| `kp_editor.KpEditor` (root) | `24,18,24,14` | страница сметы |
| `kp_editor.KpEditor` (секции) | `0,2,0,2`, `0,0,0,0`, `12,6,6,6` | секции без своего page-отступа |
| `cost_view.CostView` | `0,0,0,0` | панель затрат: отступ даёт страница-владелец |
| `cost_totals_view.TotalsView` | `0,0,0,0` | вкладка «Итоги» |
| `cost_summary_view.SummaryView` | `12,8,20,16` | внутренний отступ сводной |
| `contract_acts.ContractActsPage` | `0,0,0,0` | встроенная страница актов |
| `history_dialog.show_history`, `orders_dialog`, `replace_dialog`, `request_dialog`, `spec_dialogs`, `trash_dialog` | `22,18,22,16` | диалоги-списки |
| `dialogs._form`, `attach_dialog`, `proc_dialogs`, `CompaniesDialog` | `22,18,22,18` | формы |
| `people_dialog.PeopleDialog` | `22,16,22,14` | люди |
| `object_view.ContractCard` | `18,14,18,14` | карточка |

## Что проверено в C#

### Владелец внешнего края (SPACE-03)

| Путь host → root | Владелец | Замер |
|---|---|---|
| `MainWindow.PageHost` → `ObjectPage` | `PageHost.Padding = 0`, `LayoutPageMargin` на `ObjectPage` | измерено `24/18/24/14` DIP при 1366×728 — ровно один владелец |
| `PageHost` → `DirectorView` / `AgreementCardView` | `LayoutPageMargin` на корне страницы | значение то же, что у Python `DirectorPage` |
| `EstimateView` (секции header/tabs/toolbar/footer) | `LayoutPageHeaderPadding` / `LayoutDocumentTabsPadding` / `LayoutDocumentToolbarMargin` / `LayoutDocumentFooterPadding` — по `24` по горизонтали на каждой секции | секции — соседи по сетке, отступ не вложен; Python держит те же 24 в root и `0` в секциях, то есть владелец один |
| `ContractCostsPanel`/`ProcurementPanel`/`ShipmentsPanel`/`ActsPanel` → пейн | отступ у самого пейна (`LayoutCostPaneMargin`/`LayoutProcurementPaneMargin`/`LayoutShipmentsPaneMargin`/`LayoutEmbeddedPageMargin`) | хосты без `Margin` и `Padding` |
| `CostSummaryPane.CostTabs` → тела вкладок | `LayoutCostPaneMargin` на корне пейна; тела вкладок — `0` по горизонтали | измерено: хост вкладки стоит ровно 24 DIP от края пейна на всех четырёх вкладках |
| `MaterialsPanel`/`SummaryPanel`/`TotalsScroll` | `LayoutEmbeddedPageMargin` / `LayoutSummaryPageMargin` | у дочерних панелей своего внешнего отступа нет |

### Отсутствие дублирования (SPACE-04)

- Сканер всех XAML: ни один контейнер (`Grid/Border/DockPanel/StackPanel/ScrollViewer/ContentControl/WrapPanel`) с горизонтальным отступом ≥ 20 DIP не вложен в другой такой контейнер — дублирования уровня страницы нет (0 находок).
- Смысловые отступы, которые Python задаёт дочерним элементам (`16,10,16,10` карточек, `12,8,20,16` сводной, `12,6,6,6` строк сметы), не удалены.
- `LayoutSummaryPageMargin` `36,14,44,30` — намеренно составной (страница `24/6/24/14` + сводная `12/8/20/16`), зафиксировано в матрице `docs/WPF_VISUAL_AUDIT.md` и закреплено тестом, чтобы его не «оптимизировали» как дубль.
- Значения диалогов совпадают с эталоном: `LayoutDialogMargin` `22,18,22,16` (history/orders/replace/specs/trash), `LayoutFormDialogMargin` `22,18,22,18` (_form/proc/companies), `PeopleWindow` `22,16,22,14`, `LayoutCardPadding` `18,14,18,14` (ContractCard).

### Source-guards (`PageInsetOwnershipTests`)

1. `PageRoleHasOneOwnerAndNeverNests` — каждая page-роль встречается в файле не более одного раза, page-роль не вкладывается в page-роль, контейнер с горизонтальным отступом ≥ 20 DIP не вкладывается в такой же.
2. `PageAndDialogMarginsMatchThePythonReference` — сверка значений и потребителей с таблицей Python выше; составной отступ сводной зафиксирован вместе с записью в матрице.
3. `EmbeddedPaneHostsLeaveTheInsetToThePane` — хосты встроенных пейнов не добавляют свой отступ.

## Выполненные проверки

| Проверка | Результат |
|---|---|
| `dotnet build GmcSmeta.slnx --nologo -v q` | 0 ошибок |
| `dotnet test` (фильтр `PageInsetOwnership \| SharedSpacingOwnership \| SharedLayoutMetrics \| TextAndIconBaseline`) | 27/27 PASS |
| `--visual-audit` | exit 0: `PageHost padding 0`, `ObjectPage 24/18/24/14`, все 4 вкладки затрат — 24 DIP от края пейна |
| Контрольная мутация (вложенный `LayoutPageMargin` в `DirectorView`) | ожидаемое падение (`applies … 2 times` / `repeats the page inset`), изменения откатаны |

## Ограничения и остаток

- Парная пиксельная съёмка Qt-окна и физические 125/150 % DPI не выполнялись (DPI 96, реальные ресурсы WPF).
- `EstimateView` требует SQL-соединения, поэтому его секции проверены статически (владелец + отсутствие вложенности), а измерение страницы выполнено на `ObjectPage` и на реальном `CostSummaryPane`.
- Замечено, но не менялось (вне SPACE-03/04): `ConfirmDeleteDialog` использует `LayoutFormDialogMargin` `22,18,22,18`, тогда как Python `ConfirmDeleteDialog` задаёт `24,20,24,18` — расхождение 2 DIP по краям; это отдельная задача паритета диалога.
- Полный прогон всего набора тестов не запускался (по AGENTS.md — только при отдельно разрешённом релизе).
