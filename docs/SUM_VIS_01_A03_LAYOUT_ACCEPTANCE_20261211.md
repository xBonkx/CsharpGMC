# SUM-VIS-01 A03 — DONE, 11.12.2026

Проверено на C# main `5a8be93e` (rebase на релиз v1.35.30). Закрыт только пункт A03 (раскладка панели). Родительский `SUM-VIS-01` остаётся `CODE READY`: парная Windows/Python/SQL-приёмка E01–E06 и C12 не выполнялась. SQL-соединение, рабочая БД и релиз не затрагивались; проверка использует синтетический `EstimateView` без открытия БД.

## Что было не так

`EstimateSummaryPanel.xaml` собирал шапку в `WrapPanel`: «Сводная стоимость», затем сразу «СМР в смету по системам…» и «Excel». Кнопки стояли слева после заголовка, поэтому правый край Excel не совпадал ни с фильтровым рядом, ни с таблицей. В Python `cost_summary_view.__init__` строка шапки — `title_row = title + addWidget(buttons)`, где `title_row.addWidget(title, 1)` даёт растягиваемый промежуток и прижимает кнопки к правому краю (строки 239–256 эталона).

Фиксированный `Border Width="10"` между группами был убран раньше: панель уже на `SummaryToolbarPanel` с двумя группами, `Gap=6` и правым выравниванием фильтров. Это подтверждено замером, production-код здесь не менялся.

## Изменение production-кода

`src/GmcSmeta.App/EstimateSummaryPanel.xaml`, только контейнер шапки:

```diff
-    <WrapPanel Grid.Row="0" Margin="0,0,0,10" VerticalAlignment="Center">
-        <TextBlock ... Margin="0,0,12,4"/>
+    <Grid Grid.Row="0" Margin="0,0,0,10" VerticalAlignment="Center">
+        <Grid.ColumnDefinitions>
+            <ColumnDefinition Width="*"/>
+            <ColumnDefinition Width="Auto"/>
+        </Grid.ColumnDefinitions>
+        <TextBlock Grid.Column="0" ... Margin="0,0,12,0" TextWrapping="NoWrap" TextTrimming="CharacterEllipsis"/>
+        <StackPanel Grid.Column="1" Orientation="Horizontal" VerticalAlignment="Center">
             <Button ... SummaryTransferSmrButton .../>
             <Button ... SummaryExcelButton .../>
-    </WrapPanel>
+        </StackPanel>
+    </Grid>
```

Колонка `*` забирает свободное место (аналог `addStretch(1)`), колонка `Auto` прижимает «СМР в смету…» и «Excel» к правому краю. Обработчики, стили, размеры 34 DIP, disabled-состояния, порядок кнопок и зазор 6 DIP не менялись. Заголовок при нехватке ширины аккуратно обрезается многоточием и не выталкивает действия.

## Runtime-замер (скомпилированная панель, без SQL)

| Проверка | Измерено |
|---|---|
| Структура панели | `SummaryToolbarPanel`, ровно 2 ребёнка: `SummaryActions` и `SummaryFilters`; у панели и групп нет фиксированного `Width` |
| Общий зазор | `SummaryToolbarLayout.Gap = 6`; фиксированного `Border Width=10` в дереве нет |
| Левая группа | порядок: Группировка → Сортировка → Перенос → «Без цен» → «Как в КП» (`Collapsed` в обычном виде) → «Наценка на все СМР…» |
| Правая группа | «Все системы» 170 DIP, затем поиск 200 DIP; зазор 6, хвостового отступа нет |
| 1500 DIP | одна строка высотой 34 DIP; действия прижаты влево, фильтры — вправо; зазор между группами **397 DIP** = всё свободное место (не фиксированные 10) |
| 1620 DIP (+120) | ширины групп не изменились; зазор стал **517 DIP**, то есть все +120 DIP ушли в промежуток |
| Правый край | Excel, правый край поиска и правый край `SummaryTableFrame` совпадают с правым краем панели (расхождение ≤ 1 DIP) |
| 1100 DIP | правая группа целиком переносится на второй ряд (y = 40), прижата вправо, не обрезана; фильтр 170 и поиск 200 сохраняют ширину |
| Высота переноса | 34 + 6 + 34 = 74 DIP |
| Подписи | ни один видимый `TextBlock` в обеих группах не требует больше ширины, чем получил (проверка собственным `Measure` WPF), обрезки нет |

## Проверки

| Проверка | Результат |
|---|---|
| Release build `GmcSmeta.App.Checks` | **0 ошибок** |
| `--summary-layout-check outputs/sum_vis_01_a03` | **PASS**, PNG 96/120/144 DPI |
| `--summary-toolbar-check` (A04, регрессия) | **PASS** |
| `--summary-filter-check` (A06, регрессия) | **PASS** |
| `--summary-missing-check` (A05, регрессия) | **PASS** |
| `--offline-check` | **PASS**, новая проверка включена |
| `SummaryViewSourceTests`, `CostSummarySearchIndexTests`, `IconSearchLayoutSourceTests`, `SummaryToolbarLayoutTests` | **41/41 PASS** |

Команды:

```powershell
dotnet build tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release
tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe --summary-layout-check outputs/sum_vis_01_a03
tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.exe --offline-check
```

## Доказательства

- `outputs/sum_vis_01_a03/sum-vis-a03-wide.png` (+ `-120`, `-144`) — 1500 DIP: действия слева, фильтры справа, Excel у правого края, растягиваемый промежуток.
- `outputs/sum_vis_01_a03/sum-vis-a03-narrow.png` (+ `-120`, `-144`) — 1100 DIP: правая группа целиком на втором ряду, подписи не обрезаны.
- `tests/GmcSmeta.App.Checks/SummaryLayoutChecks.cs` — новый runtime-замер; включён в `--offline-check`.
- CLI-флаг `--summary-layout-check`.

## Остаток

- Физический hover/pressed, пиксельное сравнение с Python на одинаковых данных и реальные DPI-мониторы не снимались; проверены скомпилированная раскладка и offline-рендер 96/120/144 DPI.
- Порог переноса проверен на реальной ширине групп (1500 — одна строка, 1100 — перенос); A04 отдельно проверяет перенос ниже измеренной ширины групп.
- Остальные подпункты `SUM-VIS-01` (A01–A02, A07–A09, B, C, D, E01–E06) не закрывались; родитель остаётся `CODE READY` до парной Windows/Python/SQL-приёмки.
