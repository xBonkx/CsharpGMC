# FIN-COLUMNS-01 — расчёт материалов и СМР по столбцам

09.12.2026. **PARTIAL**: исходники исправлены, сборка и 112 профильных xUnit PASS; сквозная WPF/Excel-приёмка не завершена. По прямой команде владельца изменения отправлены в main без релиза.

## Причина и изменение

`FinalizeRows` исключал продажу материала у строк, распознанных как работы по названию. `BuildTotals` переносил закуп материала таких строк в СМР. Транспорт попадал в материал Сводной, а ПНР и дополнительные расходы отсутствовали в её общих плитках.

Материал и СМР теперь независимы от названия. Общий `CostSummaryAmounts` разделяет материалы, СМР и прочие статьи; чтение Сводной включает ПНР/расходные/прочие/резерв. Общие плитки используют итог СМР документа, показывают разницу с позициями; фильтр остаётся по позициям. Убрано вычитание «монтажа по названию» при вводе итогового СМР и переклассификация статистики сметы. Сохранены ограничения подписанных/связанных документов.

Обновлены показ и редактирование материал-клиенту, XLSX-формула, импорт старых формул, раскладка дополнительных статей в XLSX. Процент от себестоимости переименован в «Рентаб., %» без изменения формулы. Исправлен ключ транспорта в pending preview (`trans`).

## Фактические проверки

- `dotnet build tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj --no-restore -v quiet`: 0 ошибок; предупреждения есть. Собраны App/Core/Checks.
- 112/112 xUnit: CostSummaryAmounts, SqlServerCostSummaryProjection, CostSummaryPresentation, SummaryCommandPolicy, SummaryRoundTrip, SummaryRoundTripPlan, CostSummaryPreview, EstimateTotalsProjection (точечный фильтр).
- Через новую сборку прочитан открытый тестовый ДЕМО-КП-1 в `GmcSmetaPilot_Test_Agreement_Demo_444755e8af17`. Общие суммы модели Сводной совпали с суммой статей Итогов: себестоимость **27 196 047 187,85**, продажа **21 909 070 070,44**, маржа **−5 286 977 117,41**. Материалы: закуп **27 133 073 188,10**, продажа **16 929 217 891,38**; СМР: закуп **62 972 427,75**, продажа **4 979 849 244,06**. Все строки проверены на `MSell = Round(qty × UPrice, 2)`.
- Первый запуск WPF-проверки дошёл до поиска монтажной строки; прежний `Single` обнаружил несколько одинаковых позиций, заменён на `First`. Повторный запуск не завершился, остановлен. Успех сквозной WPF/Excel-проверки **не заявляется**.
- Проверка добавлена как `GMC_FINANCIAL_COLUMNS_CHECK=1` + `GmcSmeta.App.Checks --demo <тестовая БД>`, использует штатный DEMO guard. Код проверки не содержит записей в БД.

## Остаток до DONE

1. Довести `FinancialColumnsChecks` до завершения и проверить сохранение/повторное открытие editable XLSX, формулы итогов и нулевой diff обратного импорта.
2. Проверить новую сборку визуально, режимы СМР и pending preview после изменения количества/цен (поле DocumentTotals хранит последний подтверждённый итог до полного SQL-readback).
3. Проверить запись итогового СМР, фильтры, дополнительные статьи, комплектующие и вне КП на изолированном тестовом КП.
4. Полный прогон отложен до отдельно разрешённого релиза. Версия и RELEASE_VERSION не повышены; теги/публикация/замена установленной программы не выполнялись.

## 10.12.2026 — SQL regression during release acceptance

v1.35.21 reached the real isolated SQL Pilot. Its older cost-summary fixture still expected material sales to be zero for «Монтаж П1» and old position-based document total. Updated the fixture to preserve material sale 60, positional work sale 30, explicit independent document SMR 40. Assert material/SMR/transport, total cost 175, position sale 365, document sale 375, margin 200, equality to Totals lines, and preserve the original readback/cancellation/revision tests. Production calculation unchanged. Actual result pending v1.35.22; FIN-COLUMNS-01 remains PARTIAL until the remaining acceptance is verified.
