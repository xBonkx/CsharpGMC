04.12.2026 — UI-BUTTON-CHROME-01: серая палитра обычных кнопок отменена по уточнению владельца; возвращена тема до 164bb1b3. Печатные изменения КС из того же коммита сохранены. [Подробности](https://github.com/xBonkx/CsharpGMC/blob/3ca8de51692d71f4b5ba06337714d86dfd9226ff/docs/RESTORE_BUTTON_THEME_20261204.md).

# KS-2 / KS-3 / VOR export parity (task 7)

Scope: isolated `feature/ks-export-parity` PR. Read-only SQL Server print snapshots only.
No production database writes, no SQLite target implementation.

## Form matrix

| Form | XLSX source | KS-2 | KS-3 | VOR | PDF |
|---|---|---|---|---|---|
| Standard | Rebuilt from `export_ks.py` rows and formulas | Yes | Yes (grouped) | Python `vor_template.xlsx` | Multi-page standard print layout |
| DNS | Embedded `ks_dns_template.xlsx` | Yes | Yes (grouped) | Embedded `vor_dns_template.xlsx` | Generic standard PDF, not native DNS drawing |
| R4 (object «Р4»/«R4») | Embedded `ks_r4_template.xlsx` | Yes | Yes (grouped) | Embedded `vor_r4_template.xlsx` | Generic standard PDF, not native R4 drawing |
| Dneprovsky | External network workbook (not in repository) | **Blocked** to avoid wrong signed form | **Blocked** | Standard template fallback | **Blocked** |

The original .xlsx resource files are embedded from
`python/sql-server-current/smeta/assets/` into the WPF assembly by
`GmcSmeta.App.csproj`. There is no runtime dependency on the Python executable or
a template network share for the standard/DNS/R4 forms.

## Accounting / presentation rules

- Source-of-truth for net, VAT, gross, materials, SMR, transport and PNR:
  `SqlServerActs.ActInfo` as returned by existing SQL Server financial policy.
  `RowsExact` and `RoundRows` are preserved for appropriate Excel expressions.
- Line totals are actual Excel formulas (`F*G` or `ROUND(F*G,2)`);
  rounding reconciliation is written into subtotal expressions.
- Standard group KS-3 and customer group KS-3 link individual KS-2 result cells.
  Cumulative values are reported from `KsGroupReport` and previous groups.
- Header details from `SqlServerKsRequisites` and contractor snapshots; signature
  slots remain as in each customer template. The native standard form uses live
  signatory position/name details and marks.
- R4 mode uses `smr_mode` to distinguish per-position SMR from lump-sum work.
  Work code is read from `positions.basis` or `extra_json.B`.
- Print areas, landscape fit, cell styles and column widths are maintained
  for each corresponding template (the XLSX itself is the source of styling).

## Tests, samples and safety

Windows workflow: `.github/workflows/ks-export-parity.yml`.
`csharp/tests/GmcSmeta.Export.Checks` uses **synthetic** SQL Server print
snapshots, never opens a database. It checks standard, DNS and R4 with 2
and 80 positions each, multi-act group KS-3 cross-sheet references, financial
totals, XLSX in-memory save/reopen, and PDF output re-open with page count.

The CI run uploads synthetic `ks-export-samples` containing three groups of
KS-2+KS-3 XLSX, VOR XLSX and printable PDF examples. They contain fictitious
test parties, not real contractual data.

Existing WPF CI has its own **passing** SQL Server offline test subset. The
export-specific CI runs all other core tests but excludes one pre-existing
outdated assertion
`GenericReaderAndSqlPilotTests.SqlServerPilot_RejectsUnsupportedFieldsBeforeNetwork`:
it still expects the `basis` field to be unsupported. This assertion is
outside the export task and has not been modified.

## Remaining limitations before calling it visually 100% compatible

1. The Dneprovsky customer workbook exists only at a private external path.
   A verified copy and a real sample act are needed before implementing it.
2. Customer-specific visual parity is not yet confirmed by side-by-side
   print previews. Rich text, signatures, page breaks and special annex
   agreement fields require manual review with authentic customer examples.
3. The generated PDF has a native print layout but is **not** pixel-identical
   to the Python/Qt PDF or the customer's proprietary XLSX form.
4. Mixed different customer forms in one group are intentionally rejected
   pending an explicit business policy about which KS-3 to issue.
5. Exact source system hierarchy (parent/child sections), quantity-only
   changes, extra position numbering, signed adjustments and unusual
   contract rule combinations need comparison against real SQL Pilot acts.
6. Export from actual SQL Server is read-only, but real-world parity on
   `GmcSmetaPilot_*` and Windows print-preview still need human confirmation.

## Manual acceptance on a test SQL Server

1. Point the C# app at a **test database matching `GmcSmetaPilot_*`**.
2. Compare exported standard, DNS and R4 KS-2/KS-3 + VOR with the Python
   app for the same agreement, act number, period, contractor and object.
3. Recheck totals, included/on-top VAT, `rows_exact`, `round_rows`,
   `smr_mode`, materials, PNR, transport, signatures and special annexes.
4. Inspect print previews, page breaks, detailed line positioning and
   typography. Do not sign an unreviewed customer-specific export.
5. Confirm a saved XLSX opens and recalculates correctly in Excel; check
   PDF with a PDF viewer. The export code does not make database writes.

## All acts in one workbook (25.11.2026)

25.11.2026 — CTX-032 / экспорт всех актов, ChatGPT / fix/ks-export-all — PARTIAL. Python aa6b34d ks_view.export_all/export_ks_excel/export_ks_dns/export_r4_excel: обычная форма и ДНС — пары КС-2/КС-3 каждого акта; Р4 — группы номера в пределах выбранного документа, предыдущие группы по юридическому договору. ExportAll_Click отделён от ExportGroup_Click; диалог отменяется до чтения, ревизия проверяется до/после единого чтения ReadAll, строки только актов выбранного документа. Переиспользованы существующие расчёты и шаблоны: CreateAll заполняет один workbook без копирования между книгами, уникальные имена и ссылки для каждого отчёта; Calculate(selectedDocumentOnly) сохраняет предыдущие группы юридического договора, не включает соседние ДС в текущую сумму. Днепровский остаётся заблокирован без шаблона. Добавлены синтетические тесты 2 пар, одинаковых номеров, ссылок, сумм и roundtrip для 3 форм; статическая сверка, build/xUnit/Excel/SQL Pilot не запускались. PR #6 отдельно меняет меню и требует согласования общего TODO/редактора при слиянии; не дублировать счётчик. Рабочая БД не менялась. Приёмка: несколько актов и ДС, Р4 1.1/1.2, особые реквизиты/округления, визуальная проверка, отмена, 500 актов максимум.

Дополнено 25.11.2026: KsGroupReportTests.DocumentExportKeepsOnlyLocalCurrentActsButLegalAgreementHistory — синтетический сценарий текущей группы с соседним ДС, накопительным итогом по предыдущим группам, неизменным общим групповым отчётом и отказом при отсутствии локальных актов. Не запускался.

## Сверка скидок и разбивки — 26.11.2026

База C# 6db4c76. Эталон — локальные исходники Python 0.67.8,
bc2a8358808db90a5893a7cd64038bd68faabd4f. Запущены 12 Python-тестов
из test_contract_discount.py и test_ks_sections.py на временной SQLite.

Восемь сценариев из tools/sql-migrations/verify-python-finance.py
выполнены на этом локальном Python. Сравнение JSON с C# DiscountPolicy и
KsFinancialPolicy дало 48 совпадений до копейки. Сценарии включают подписанную
историю, наследуемую и индивидуальную скидку, нулевую ставку, фиксированный
итог, доплату, ручную разбивку и НДС сверху. Сумма КС-3 в этом сравнении
сопоставлялась с итогом одного акта, а не с накопительным отчётом.

В C# прошли 25 профильных xUnit-тестов и 21 сценарий GmcSmeta.KsGoldenChecks.
Проверены формулы корректировки КС-2, устойчивость фиксированной суммы при
пересчёте и ссылки на итог в КС-3. У разбивки проверены одноимённые разделы,
секция без материалов, исключение чужого договора, остаток и отсутствие
двойного учёта. Отдельный архивный JSON oracle в KsGoldenChecks пропущен,
сравнение с локальным Python выполнено отдельным прогоном. Для BUG-F13 тесты
CalculateSingle подтвердили изоляцию акта и начальный остаток. Приёмка окна
и парных одиночной/групповой выгрузок на SQL Pilot остаётся открытой.

GmcSmeta.ContractExport.Checks подтвердил синтетические КП XLSX/PDF и наборы
на 2500/10000 строк. В обычном и внутреннем XLSX проверены скидка, неизменная
цена и ссылка НДС на оплачиваемый итог. В позиционном XLSX проверены сумма
скидки и итог. В PDF КП независимым чтением текста подтверждены 51,57 до
скидки, строка «Скидка 5%» и 48,99 к оплате. PDF с разбивкой КС открывается.
Внешний вид в Excel/PDF, типографика, приёмка SQL Pilot и два клиента в
этом блоке не проверялись.

## Повтор синтетических проверок — 26.11.2026

C# `f75d466`. `GmcSmeta.KsGoldenChecks`: 21 PASS, 0 FAIL, 1 SKIP
(внешний Python oracle). `GmcSmeta.ContractExport.Checks` завершился с
кодом 0: проверены структура XLSX/PDF, формулы до копейки, выдача и наборы
2500/10000 строк. Извлечение текста PDF и SQL-проверка экспорта пропущены.
Парное сравнение макетов с Python, предпросмотр Excel/печати и SQL v31
остаются открытыми.


## KS-DS-HEADER-01 — необязательные строки ДС

03.12.2026 — KS-DS-HEADER-01 DONE. Пустые строки ДС скрыты, заполненные реквизиты выводятся. [Приёмка](#приёмка-стандартных-печатных-форм-03122026).


## KS-PRINT-REKV-01

03.12.2026 — KS-PRINT-REKV-01 DONE. КС-2 и КС-3 печатают по одной линии подписи на сторону. Приняты предупреждение, переход к точной карточке и повторная подготовка экспорта после сохранения. [Приёмка](#приёмка-реквизитов-и-юрлиц-кс-03122026).


## KS-COMPANY-HEADER-01

03.12.2026 — KS-COMPANY-HEADER-01 DONE. Проверены оба юрлица в Excel и PDF, включая основное соглашение и ДС. В прямой PDF КС-3 добавлена строка подрядчика. [Приёмка](#приёмка-реквизитов-и-юрлиц-кс-03122026).


## Приёмка реквизитов и юрлиц КС 03.12.2026

База `0ebfe301`. На синтетических данных проверены следующие сценарии.

| ID | Результат |
|---|---|
| KS-COMPANY-HEADER-01 | SQL Pilot проверил снимки отдельного акта, всех актов и группы, связь ДС с юридическим договором, оба юрлица и отсутствие выбранной компании. Устаревший текст подрядчика и компания документа не подменяют реквизиты карточки. Подписант договора и суммы сохранены. Golden повторно открыл XLSX стандартной формы, DNS и Р4 для обоих юрлиц. Шесть прямых PDF подтвердили название и адрес выбранного подрядчика во всех шапках КС-2 и КС-3. При приёмке исправлена отсутствующая строка подрядчика в шапке PDF КС-3. |
| KS-PRINT-REKV-01 | Фоновый WPF проверил, что «Отмена» сохраняет прежний PDF, «Выгрузить всё равно» публикует читаемый XLSX через экспорт всех актов, а устаревший контекст блокирует выгрузку. В тесте одиночного и пакетного экспорта целевой путь передан напрямую, без системного диалога сохранения. Штатная команда PDF группы с выбором «Заполнить» открыла нужную карточку из двух и остановила исходную выгрузку до выбора файла. После сохранения карточки свежий снимок группы прошёл проверку без предупреждения. Excel 16.0 открыл и напечатал оба листа. Рендер печати Excel и прямого PDF подтвердил по одной линии на сторону, сохранение ФИО и отсутствие лишней рамки. Необязательные ДС и второй подписант не вызвали предупреждение. |

Windows Release — 0 ошибок, xUnit — 4236/4236, Golden — 47 PASS и один пропуск внешнего Python oracle. Полный фоновый offline WPF — PASS. SQL Pilot — 49 PASS и 6 пропусков общих сценариев, целевой `GMC_PILOT_E2E_CASE=ks-print-requisites` с WPF на отдельном Windows desktop — 5 PASS. Одноразовые базы удалены штатным harness. Релиз не публиковался, рабочая SQL-база не использовалась.

Статусы обеих задач ведутся вне исторической сводки четырёх списков и таблицы дочерних пакетов.


## KS-VAT-BOLD-01

03.12.2026 — KS-VAT-BOLD-01 DONE. Подпись и сумма НДС выделены жирным в КС-2 Excel и PDF. [Приёмка](#приёмка-стандартных-печатных-форм-03122026).


## KS-PRINT-ONCE-01 — шапка только на первой странице (03.12.2026)

03.12.2026 — KS-PRINT-ONCE-01 DONE. Стандартные XLSX убирают повтор заголовка КС-2. Продолжение PDF КС-2 начинается со строк таблицы, продолжение списка актов КС-3 — с первого акта на странице. [Приёмка](#приёмка-стандартных-печатных-форм-03122026).


## KS-DATE-LABEL-01 — дата составления (03.12.2026)

03.12.2026 — KS-DATE-LABEL-01 DONE. Подписи даты составления напечатаны в КС-2 и КС-3. [Приёмка](#приёмка-стандартных-печатных-форм-03122026).


## Приёмка стандартных печатных форм 03.12.2026

Проверена база `bc642111` с исправлением итоговых формул КС-2. Данные синтетические. Windows Release — 0 ошибок, xUnit — 4236/4236. KsGoldenChecks — 47 PASS, 0 FAIL, один пропуск внешнего Python oracle. Проверки Golden используют один цикл сохранения и повторного открытия XLSX. Проверка подписи Р4 берёт исходную надпись из шаблона.

| ID | Проверка |
|---|---|
| KS-DATE-LABEL-01 | Golden проверил F23 в КС-2 и D16/D17 в КС-3 после сохранения. Excel 16.0 открыл файл и напечатал обе подписи, номер и дату документа. |
| KS-VAT-BOLD-01 | Excel подтвердил жирный шрифт подписи и формулы суммы. PDF использует Arial Bold для подписи и значения; на 300 позициях Excel и PDF показали НДС 10 011,33 и общий итог 60 068,00. |
| KS-PRINT-ONCE-01 | Excel 16.0 напечатал акт на 12 страницах с заголовком таблицы только на первой, стандартную КС-3 на одной. PDF КС-2 на 300 позиций сохранил все 300 позиций и заголовок только на первой странице акта; в PDF группы все 36 актов сохранились в списке КС-3 на трёх страницах, заголовок списка напечатан один раз. |
| KS-DS-HEADER-01 | Golden проверил пустые и занятые строки, групповой отчёт, свободный текст ДС, итоги и форму Р4. Печать из Excel подтвердила, что стандартная форма и DNS убирают пустые поля в основном акте, показывают номер и дату в акте ДС и выводят ДС в групповой КС-3. |

Excel отказался открывать акт на 300 позиций: в `SUM` было больше 255 аргументов. Длинные суммы теперь считаются частями в скрытых столбцах вне области печати. Excel открыл и пересчитал файлы на 300 и 2500 позиций без восстановления. Сценарий на 2500 позиций включал 2500 отдельных строк СМР; итоги оборудования, СМР и КС-3 совпали с ожидаемыми.

### KS-PRINT-LONG-TEXT-01

03.12.2026 — DONE. В PDF длинное слово переносится по границам графем с учётом ширины колонки, а высота строки учитывает полный перенос. В стандартном XLSX для длинной позиции используется автоматическая высота строки Excel.

База `f3fde765`. В нативной печати Excel 16.0 на акте из 300 позиций и в прямой выгрузке PDF сохранены все 125 символов тестового слова. На обеих первых страницах текст остался в пределах колонки, высота ячейки вместила три строки слова. Excel пересчитал НДС до 10 011,33. Release build — 0 ошибок, xUnit — 4236/4236, Golden — 47 PASS и один пропуск внешнего Python oracle.

## 04.12.2026 — KS-PROGRESS-NUMBER-FORMAT-01: точки после целых количеств

Статус: DONE в исходниках / не опубликовано, не установлено. По скриншоту владельца исправлен экспорт «КС-2 / КС-3 → Сводная → Экспорт Excel».
Ранее единый формат `#,##0.###` оставлял в Excel десятичный разделитель после целых чисел: `3.`, `0.`, `37.`. Теперь для целых отображаемых количеств применяется `#,##0`: `3`, `0`, `37`. Формат выбирается по прежней точности отображения до трёх знаков, поэтому малое значение, округляемое к нулю, тоже не оставляет точку. Исходное числовое значение ячейки не округляется и не преобразуется в текст. Дробные объёмы (43.804, 38.357, 5.447), пустые столбцы актов и денежные форматы с двумя знаками сохранены.

Затронуты `src/GmcSmeta.App/KsProgressWorkbook.cs` (147→158 строк), `tests/GmcSmeta.App.Checks/SummaryExcelChecks.cs` (108→135 строк), `tests/GmcSmeta.App.Checks/Program.cs` (добавлен фоновый запуск существующей XLSX-проверки `--summary-excel-check`). Правка охватывает количества по смете, по отдельным актам, сдано всего, остаток и выдано. Новые самостоятельные модули/иконки не добавлялись, структура приложения не менялась.

Проверки: Release build проекта GmcSmeta.App.Checks вместе с приложением — PASS, 0 ошибок / 84 предупреждения. Запуск `dotnet tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.dll --summary-excel-check` — PASS: сериализация и повторное чтение XLSX, все пять типов целых количеств, отрицательное целое, дробные количества, отображаемый ноль при сохранённом исходном 0.0001, денежные форматы, суммы, пустые колонки актов и отмена. Также прошли входящие существующие проверки обычной/редактируемой сводной. Рабочая БД и открытый Excel не использовались; окна не переключались. Проверка в самом Excel не выполнялась. Полный xUnit/WPF не запускался: изменение ограничено числовым оформлением XLSX, проверено профильным сценарием с roundtrip.

Версия: `RELEASE_VERSION` сохранена (`v1.34.1` в исходниках; последний опубликованный выпуск v1.34.3). Релиз, тег, установка и изменение уже выгруженной книги не выполнялись. Новая выгрузка с исправлением будет доступна после отдельной команды владельца на выпуск.

## 04.12.2026 — KS-PROGRESS-LAYOUT-01: размеры столбцов накопительной

Статус: DONE в исходниках / не опубликовано, не установлено. По запросу владельца исправлены размеры полей в экспорте «КС-2 / КС-3 → Сводная → Экспорт Excel».

Прежний общий AdjustToContents учитывал длинный заголовок/сводку в A1–A3 и длиннейшее наименование в B: колонка номера могла разрастаться от текста шапки, наименования растягивали таблицу без переноса. При этом числа ниже строки 200 не участвовали в подборе ширины.

Теперь A1–A3 объединены по всей ширине таблицы с переносом, высоты строк 32/20/32 pt. Ширина номера — 8, наименования — 72, единицы — 10 символов Excel. Наименования переносятся по ширине; высота каждой строки рассчитывается по метрикам шрифта и границам слов с запасом, в пределах лимита Excel 409 pt. Шапка таблицы имеет высоту 36 pt для двух строк. Числовые столбцы подбираются по строкам 5–конец (включая итоги и строки после 200), в диапазоне 14–28 символов. Сохранены числовые значения, итоги, форматы целых/дробных/денег, порядок строк и закрепление первых пяти строк и двух столбцов. Рабочая БД и открытый Excel не использовались; окна не переключались.

Файлы: `src/GmcSmeta.App/KsProgressWorkbook.cs` (158→207 строк, +50/−1), `tests/GmcSmeta.App.Checks/SummaryExcelChecks.cs` (135→165 строк, +30/−0). Структура модулей не менялась, новые иконки не добавлялись.

Проверки: Release build GmcSmeta.App.Checks вместе с приложением — 0 ошибок / 75 предупреждений. `--summary-excel-check` — PASS: XLSX сохранён/повторно открыт, проверены ширины, объединения, переносы, шапка, длинное наименование (8 повторов фразы), длинное название отчёта, 220 позиций, большая цена на строке 226, сохранность числа и закреплений. Все существующие проверки этой команды (суммы, дробные/целые количества, пустые колонки актов, отмена, обычная и редактируемая сводная) также PASS. Полный xUnit/WPF и визуальный Excel не запускались: профильная проверка ограниченного изменения оформления выполнена на синтетических данных. Указанный пользователем файл `Downloads/Сводная — Договор № Д23-01-25-ОВ от 23.01.2025 — 2с 2026 (22%).xlsx` отсутствовал на диске при проверке, чужие книги из Downloads не изменялись. Основание исправления — исходники экспортёра и ранее приложенный скриншот.

`RELEASE_VERSION` сохранена (`v1.34.1` в исходниках, последний опубликованный выпуск v1.34.3). Публикация, тег и установка не выполнялись; готовую книгу владельца не меняли. Для появления исправления в установленной программе нужен отдельный выпуск по прямой команде владельца.

## 04.12.2026 — опубликован v1.34.4: оформление накопительной

По отдельной прямой команде владельца опубликован [C# v1.34.4](https://github.com/xBonkx/CsharpGMC/releases/tag/v1.34.4). Исправления KS-PROGRESS-NUMBER-FORMAT-01 и KS-PROGRESS-LAYOUT-01 теперь опубликованы: нет точек после целых количеств, нормальные размеры столбцов, перенос наименований с расчётом высоты, числовые колонки учитывают все позиции/итоги. В выпуск также вошёл уже находившийся в main возврат исходного белого/прозрачного оформления кнопок (42a9043d); отдельные изменения для него в этом блоке не вносились.

Исходники и тег: `905f1f2c387d12510a2101e5fede0e7159cb330a`. Локальная штатная публикация из чистого main, без Actions и без изменения RELEASE_VERSION. Временная папка перед рекурсивным удалением проверялась по абсолютному корню Temp и точному шаблону версии; готовые файлы сохранены в outputs/release-v1.34.4. Релизная сборка — 0 ошибок / 318 предупреждений, 4240/4240 тестов PASS с штатным фильтром пяти legacy-сверок локальной base.db. Профильный XLSX roundtrip ранее PASS, включая 220 синтетических позиций, целые/дробные/отрицательные значения, длинные наименования и большие суммы после строки 200.

Все четыре вложения сначала загружены в черновик, затем выпуск опубликован stable/latest. Независимая проверка API подтвердила 4/4 SHA-256 по GitHub digest, размеры/состояние файлов, версию 1.34.4 и SQL 32 внутри обоих ZIP, latest и точное соответствие тега исходникам. Время публикации: 04.12.2026 10:33:49 (Asia/Vladivostok), GitHub 2026-12-04T00:33:49Z.

| Вложение | Размер, байт | SHA-256 |
|---|---:|---|
| GMC-Smeta-Next-win-x64-fx.zip | 11447723 | `ae05798c8fc1638d7308f67ce22a38ddd38b05a718ba4a4cb7487294e57e3d6e` |
| GMC-Smeta-Next-win-x64.zip | 76536794 | `650eccd8832ed49d11e16e523eb00c2c38ccf1419f1672e358b0046400003991` |
| GmcSmeta.Launcher.exe | 64957686 | `5f1c1c6a38a6831c662948ac5cb5097c0551fdb455c4895e899c56bf787e64ba` |
| SHA256SUMS.txt | 372 | `99924497e1d5e149a3eccc2f8d542cc94a8ea2abfeeae79b6d86e81f26461c74` |

Доказательства: outputs/release-v1.34.4-publish.log, outputs/release-v1.34.4-verified.json, локальные файлы outputs/release-v1.34.4/ в папке worktrees/release-v1.35.0 (имя этой служебной папки не задаёт версию). Рабочая БД/схема и книги пользователя не менялись; установленная программа не перезапускалась, установка обновления не выполнялась. В этом завершающем шаге меняется только документация выпуска: прикладной код, версия в файле RELEASE_VERSION и Python дополнительно не менялись; дополнительная сборка для документации не запускалась.

## Нормальный режим S‑01: что доступно для выгрузки (сверка d41ba43)

| Где нажать | Что подключено |
|---|---|
| Открытый акт → **Экспорт** | КС‑2 и КС‑3 выбранного акта/его группы в XLSX или PDF; ВОР этого акта в XLSX; все акты приложения в одну книгу XLSX. [Обработчики и проверка перед публикацией](../src/GmcSmeta.App/ActsEditorView.Export.cs). |
| Дерево → ПКМ по сохранённой КС‑3 | Комплект группы в XLSX или PDF. Внутри открытой группы доступна ВОР выделенного акта в XLSX. [Команды](../src/GmcSmeta.App/AllContractActsWindow.Groups.cs), [выпуск файла](../src/GmcSmeta.App/KsGroupReportWindow.xaml.cs). |
| КС → Сводная → **Экспорт Excel** | Выгрузка сводной. Перед публикацией проверяются владелец, соответствие исходных данных и книга. [Обработчик](../src/GmcSmeta.App/ContractActsWorkspace.Export.cs). |

**Границы.** Для ДНС и Р4 фирменные бланки есть в XLSX; прямой PDF имеет типовое оформление, это не PDF-копия фирменного бланка. Для комплекта «Днепровский» оригинала в репозитории нет; [Python тоже требует внешний оригинал](https://github.com/xBonkx/gmcsmeta/blob/main/smeta/export_ks_dneprovsky.py). ВОР «Днепровского» — отдельная команда с обычным шаблоном, не комплект КС. Пункт «Заполнить» из предупреждения о незаполненных реквизитах в S‑01 не вызывает старый редактор. Выгрузка ещё не сохранённой произвольной группы из отмеченных актов не включена: есть проекция для предпросмотра, но у сформированного документа нет независимой от имени файла маркировки «Черновик». Эта функция отличается от выгрузки сохранённой группы.

**Что проверено сейчас.** На синтетических снимках производственные генераторы XLSX создали 12 книг: обычная форма / ДНС / Р4 × 2 или 80 строк × комплект КС или ВОР. Все 12 повторно открыты ClosedXML, проверены количество листов, непустое содержимое и наличие областей печати. Это не запуск экрана Windows, не тест SQL, не сравнение подписанных сумм и не живая проверка PDF/Excel.
