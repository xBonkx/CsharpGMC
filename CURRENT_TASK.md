02.12.2026 — BUG-F59 CODE READY / UI_HINTS_REMOVED: исправлен путь сортировки сводной (одноразовая замена проекции с восстановлением выделения/прокрутки; защита при активном edit/write), сброс сортировки DataGrid отложен за пределы Sorting event. Удалены все три обучающие HintBar-плашки и пункт повторного показа. Source regressions добавлены, но build/xUnit/App.Checks/WPF не запускались; no DONE/release. SQL/БД/схема/версия не менялись. [Отчёт](docs/BUG_F59_SUMMARY_SORT_20261202.md).

02.12.2026 — v1.28.0 опубликован локальной сборкой: https://github.com/xBonkx/CsharpGMC/releases/tag/v1.28.0. Код/тег 63e19065, финальный Release build 0 ошибок, 4208/4208 xUnit PASS, полный WPF PASS; SQL/WPF 4/4 на 2501 позиции, отказ/восстановление/Undo/Redo/гонка кэша PASS. Исправлены массовый поставщик и общий справочник, отмена 14 путей записи материалов, наценка/клавиатура, фоновая очередь сводной без Reset/скачка, повторное открытие при вложенной загрузке и 5-минутный пропуск проверки GitHub. Четыре вложения; отдельная установка нового выпуска не выполнялась. Рабочая БД/схема не менялись. [Отчёт](docs/INTERACTION_UNDO_SUMMARY_20261202.md).

02.12.2026 — AUTOUPDATE-LEAN-01 / MATERIAL-INPUT-01 DONE: неизменившийся лаунчер больше не скачивается повторно (метка исходников/SDK, legacy fallback); 4 вложения вместо 7; закупочная/клиентская цена в материалах вводятся одним щелчком. Финальный Release build 0 ошибок, 4201/4201 xUnit, упаковка 19/19 в PS7 и PS5, полный WPF PASS. v1.27.0 собрана локально без Actions и опубликована: https://github.com/xBonkx/CsharpGMC/releases/tag/v1.27.0. Код/тег ba3a58de83929c518d31f146b71195ab44480f92; GitHub SHA-256 всех 4 файлов совпали с локальными. Отдельная установка не выполнялась; рабочая БД/схема не менялись. [Отчёт](docs/AUTOUPDATE_LEAN_20261202.md).

02.12.2026 — SUPPLIER-UX-01 DONE: поставщик в копировании расценок и атомарном Undo, ввод одним щелчком, автодополнение с Enter в материалах/сводной/закупках. Полный релизный xUnit 4188/4188, Release build 0 ошибок, полный offline WPF PASS, синтетический SQL 4/4 на 2501 позиции. v1.26.0 собрана локально без Actions и опубликована: https://github.com/xBonkx/CsharpGMC/releases/tag/v1.26.0. Код/тег: 0a0dd77dd1522fc1dd4ba551bab243dabc423f3a; отдельная установка не выполнялась. При подготовке устранены старые source-несогласованности окна удаления и подключены два неизменных отступа к теме. Рабочая БД/схема не менялись. [Подробности](docs/SUPPLIER_UX_20261202.md).

02.12.2026 — GRAND-KS-01: этап 0 аудита финансовых данных завершён. Начат этап 1: добавлен read-only XML reader и синтетические unit tests (не build-verified). Подтверждены 24/24 коммерческие строки; 22 нормативных текущих ставок из одного XML восстановить без доп. источника нельзя. Для финансовой интеграции нужен подробный Excel-экспорт ЛСР из ГРАНД. См. docs/GRAND_KS_FINANCIAL_AUDIT_20261202.md.

02.12.2026 — GRAND-KS-01 P1 / PLANNED: добавлено отдельное ТЗ по совместимости ГРАНД-Сметы только для КС-2/КС-3. Повторно проверены реальные XML/XLSX/XLS: 16 глав/127 позиций (56/71); КС-2 46/46 exact mapping B→XML Number, 4 фактических изменения количества; КС-3 содержит 7 формул с доступными результатами; КС-2/КС-3 итоги 3 997 179,83 руб. Добавлены 5 C, 1 T, 1 A пакетов. Сверка очереди выявила 174 прежние строки вместо указанной ранее 175; счётчики приведены к фактическому составу. Только документация; код/SQL/БД/версия/build/release не менялись. [ТЗ](docs/GRAND_KS_IMPORT_TODO_20261202.md).

02.12.2026 — NAV-16 / CTX-009: точечное центрирование глифов бейджа через DrawGeometry; единый стиль окон удаления, безопасная отмена по умолчанию, конкретные причины блокировки. Для отдельного открытого КП допускается явно подтверждённая потеря только закупочных строк, себестоимости СМР, редакций спецификации и ссылок истории цен; копия сметы в корзине, снимок подтверждения SHA256 повторно проверяется внутри транзакции. Акты, движения, выдачи, внешние зависимости и иные guards не обходятся. Статические source guards обновлены; Windows/SQL Pilot/build/xUnit не запускались, статусы и счётчики не повышены. Рабочая БД, версия и релиз без изменений.

02.12.2026 — NAV-16: центрирование цифр этапов по видимому контуру; CODE READY, Windows/DPI-приёмка открыта, счётчики без изменений. [Подробности](docs/UI_VISUAL_TODO_20261124.md).

01.12.2026 — QA-01–05 → DONE: приняты пять инструментов дизайн-аудита; добавлен пропущенный TextAlignment в XAML-инвентарь. 6/6 приёмочных сценариев, два self-test, 7948 записей/0 XML-ошибок, 4180 xUnit, полный offline WPF PASS, Release 0 ошибок/316 предупреждений. Дизайн 5/253 DONE, общий список 68/417 DONE, остаётся 349. C# v1.22.0 сохранена; релиз/установка не выполнялись, рабочие БД не открывались/не копировались. [Отчёт](docs/DESIGN_SCANNER_QA_20261201.md).

01.12.2026 — STAGE-UNDO-01 DONE: снят безусловный запрет Undo/Redo открытого этапа, добавлены проверка контекста полного КП/других этапов и атомарная сверка остатка. SQL/WPF 4/4 (включая 2501 строку), обычная смета BUG-F33 4/4, 4180 xUnit, полный offline WPF PASS; Release 0 ошибок/316 предупреждений. v1.22.0, не опубликовано/не установлено, рабочие БД не открывались. [Отчёт и отдельное наблюдение по qty](docs/STAGE_UNDO_FIX_20261201.md). Исторические 354 открытых ID не меняются.

01.12.2026 — BUG-F33 → DONE: заполнение цен СМР принято на синтетическом SQL и в штатном WPF-редакторе: пустые цены/повтор, связанные КС, Undo/Redo, подпись/архив/устаревшая ревизия, поздний откат и отказ на границе COMMIT. SQL/WPF 4/4 PASS, 4180 xUnit PASS, Release 0 ошибок, полный offline WPF PASS фоново. Прикладной код и v1.22.0 сохранены; без релиза/установки. [Отчёт](docs/ACCEPTANCE_BUGF33_20261201.md).

01.12.2026 — По прямому решению владельца отключены в исходниках АОСР/ПТО с его сертификатами/реестрами, паспорта, склад и учёт/реестр металла. Скрыты команды и заблокирован запуск независимо от старого режима; данные/реализации сохранены. Семь родительских ID, пять окон и два пакета перенесены из активного TODO в отложенную область, без новых DONE; начатая приёмка F38/F40 прекращена. Release 0 ошибок, 4180 xUnit и полный offline WPF PASS. v1.22.0, не опубликовано/не установлено. [Отчёт](docs/MODULES_DISABLED_20261201.md), [архив области](docs/DEFERRED_PTO_METAL_20261201.md).

01.12.2026 — BUG-F32 → DONE: выгрузка склада принята на одноразовой локальной SQL-базе: 1508/1510 движений, все семь листов, два клиента между страницами и после формирования XLSX, файловый отказ без потери прежнего файла. Release 0 ошибок, 4180 xUnit PASS, полный offline WPF PASS фоново. Прикладной код и v1.22.0 сохранены, без релиза/установки. [Отчёт](docs/ACCEPTANCE_BUGF32_20261201.md).

01.12.2026 — RATE-CRASH-01 DONE: локальный WER подтвердил StackOverflowException v1.22.0; выбор источника больше не перестраивает собственный список, исправлен обратный фильтр объектов. Release 0 ошибок/316 предупреждений; загруженный WPF-диалог (100 выборов) и полный offline WPF PASS на отдельном рабочем столе без SQL/переключения окон. xUnit: 4178 PASS, 2 прежних FAIL проверок заголовка на текущем main. v1.22.0 сохранена, не опубликовано/не установлено. [Отчёт](docs/RATE_TRANSFER_CRASH_20261201.md).

01.12.2026 — PERF-065.01 PARTIAL r1: фоновая очередь объёмов InlineStages, локальные значения/остаток/перебор, формулы, предварительная стоимость по ценам КП, один gate/цепочка ревизий, recovery и обязательная сверка распределения. 34 статические проверки пройдены; xUnit/source/Pilot-сценарии добавлены, сборка/WPF/Pilot не запускались. [Остаток](docs/PERFORMANCE_TODO_20261124.md#perf-065): точные полные суммы этапов, массовые/смешанные операции и живая приёмка. SQL writer/схема/версия/релиз/БД не менялись.

01.12.2026 — PERF-061.01 PARTIAL r4 / PERF-064.01 PARTIAL r5: зависимое удаление новых строк после подтверждения через Del/ПКМ, мгновенное скрытие, точное сопоставление ID после gate/receipt, readback/rollback, пересчёт денег без скрытых черновиков. 29 статических проверок пройдены; App.Checks/xUnit/source guard дополнены, сборка/WPF/Pilot не запускались. [Остаток](docs/PERFORMANCE_TODO_20261124.md#perf-064): зависимое перемещение, смешанное выделение, повторные структурные команды и приёмка. SQL writer/схема/версия/релиз/БД не менялись.

01.12.2026 — PERF-061.01 PARTIAL r3 / PERF-062.01 PARTIAL r5 / PERF-064.01 PARTIAL r4: единый фоновой денежный прогноз для старых и новых строк, локальные ID до readback, один generation fence, суммы материалов/СМР/разделов/документа до SQL, точечные обновления и безопасный fallback/rollback. 33 статические проверки прошли; xUnit/App.Checks дополнены, сборка/WPF/Pilot не запускались. [Остаток](docs/PERFORMANCE_TODO_20261124.md#perf-064). SQL writer/схема/версия/релиз/БД не менялись.

01.12.2026 — PERF-064.01 PARTIAL r3 / PERF-061.01 PARTIAL r2: точные SQL OUTPUT IDs для всех пяти пакетных маршрутов, editable draft FIFO после receipt, общий recovery с явными локальными/реальными ID, устранён сброс ревизии при редактировании черновика, первичный выбор при readback. Добавлены App.Checks/xUnit/source/Pilot-сценарии; сборка/WPF/Pilot не запускались. [Остаток](docs/PERFORMANCE_TODO_20261124.md#perf-064). Схема/версия/релиз/БД не менялись.

01.12.2026 — PERF-062.01 PARTIAL r4: фоновый предварительный пересчёт секций и итогов после серии ячеечных правок, общий финансовый калькулятор, generation fence, точность материалов, индикация сверки при неоднозначных правках/отказах. Дополнены 8 параметризованных сценариев и App.Checks; сборка/WPF/Pilot не запускались. [Остаток](docs/PERFORMANCE_TODO_20261124.md#perf-062). Версия/релиз/БД не менялись.

01.12.2026 — PERF-062.01 PARTIAL r3: session-only журнал точных отказанных/неотправленных/неопределённых правок ячеек и групп, копируемый отчёт после readback/attach/ПКМ, защита кэша и закрытия, групповая запись try/finally; нет автоповтора. 27 статических проверок, четыре xUnit случая и source guard; сборка/WPF/Pilot не запускались. [Остаток](docs/PERFORMANCE_TODO_20261124.md#perf-062). Версия/релиз/БД не менялись.

01.12.2026 — PERF-064.01/PERF-062.01 PARTIAL r2: предварительный пакет из пяти источников до gate/Undo, точный замороженный target/revision guard; мгновенная сумма СМР строки на QtyText/WorkText без потери точности неизменённых полей. 25 статических проверок, source guard и App.Checks дополнены; сборка/WPF/Pilot не запускались. [Остаток](docs/PERFORMANCE_TODO_20261124.md#perf-064). Версия/релиз/БД не менялись.

01.12.2026 — PERF-063.01 PARTIAL r11: новые допустимые переносы во время финальной сверки, отмена старого readback, публикация только при одной owned reservation и пустой FIFO, один gate/Undo baseline. 25 статических проверок, семь xUnit случаев и source guard добавлены; сборка/WPF/Pilot не запускались. [Остаток](docs/PERFORMANCE_TODO_20261124.md#perf-063). Версия/релиз/БД не менялись.

01.12.2026 — PERF-063.01 PARTIAL r10: последовательные переносы через ПКМ/Ctrl+M, ограниченное меню перемещений, lease конкретного preview до закрытия меню/диалога, повторные проверки перед SQL. 22 статические проверки, один source-guard сценарий добавлен; сборка/WPF/Pilot не запускались. [Остаток](docs/PERFORMANCE_TODO_20261124.md#perf-063). Версия/релиз/БД не менялись.

01.12.2026 — PERF-063.01 PARTIAL r9: последовательный межсистемный drag и переподчинение подсистем, накопительный pending-money, снимки раскрытия ветвей и rollback к подтверждённой части. 22 статические проверки, три xUnit случая добавлены; сборка/WPF/Pilot не запускались. [Остаток](docs/PERFORMANCE_TODO_20261124.md#perf-063). Версия/релиз/БД не менялись.

01.12.2026 — PERF-063.01 PARTIAL r8: последовательный drag в прежней группе, общий FIFO, закрепление preview до завершения/отмены жеста, точные ID/якоря, индексный DragOver. 21 статическая проверка плюс индексный путь; два xUnit сценария добавлены; сборка/WPF/Pilot не запускались. [Остаток](docs/PERFORMANCE_TODO_20261124.md#perf-063). Версия/релиз/БД не менялись.

01.12.2026 — PERF-063.01 PARTIAL r7: расширены последовательные стрелки на комплектующие и системы/подсистемы; общий типизированный план по текущей проекции, FIFO/revision chain, проверка до dequeue, переиспользование текущего индекса. 21 статическая проверка, три xUnit сценария добавлены; сборка/WPF/Pilot не запускались. [Остаток](docs/PERFORMANCE_TODO_20261124.md#perf-063). Версия/релиз/БД не менялись.

01.12.2026 — PERF-063.01 PARTIAL r6: запрос дальнего переноса раздела реализован через ПКМ с выбором начала/конца/соседа и переходом к разделу; добавлены ограниченные последовательные стрелки для обычных позиций внутри системы, до 32 ожидающих шагов FIFO, revision chain, rollback к последнему подтверждённому порядку, без повторного COMMIT. 20 статических проверок, три xUnit сценария добавлены; сборка/WPF/Pilot не запускались. [Остаток](docs/PERFORMANCE_TODO_20261124.md#perf-063). Версия/релиз/БД не менялись.

01.12.2026 — PERF-063.01 PARTIAL r5: мгновенная перестановка одиночной комплектующей внутри родителя через стрелки/Alt, исходный ID, общий RunMovePreviewAsync и прежний MovePosition SQL; drag корня не менялся. 16 статических проверок, пять xUnit сценариев добавлены; сборка/WPF/Pilot не запускались. [Остаток](docs/PERFORMANCE_TODO_20261124.md#perf-063). Версия/релиз/БД не менялись.

01.12.2026 — PERF-063.01 PARTIAL r4: мгновенное предварительное перемещение систем целиком и подсистем через стрелки/drag, общий RunMovePreviewAsync для всех переносов; pending деньги при смене родителя, откат/readback. 14 статических проверок, шесть сценариев xUnit добавлены; сборка/WPF/Pilot не запускались. [Остаток](docs/PERFORMANCE_TODO_20261124.md#perf-063). Версия/релиз/БД не менялись.

01.12.2026 — PERF-063.01 PARTIAL r3: мгновенный предварительный перенос позиций/блока между системами и подсистемами через Drag/ПКМ до gate/Undo/SQL; сохранены ID/иерархия/формулы, суммы ожидают сверки, раскрытие назначения и откат при отказе. 14 статических проверок, C# тесты добавлены, сборка/WPF/Pilot не запускались. [Остаток](docs/PERFORMANCE_TODO_20261124.md#perf-063). Версия/релиз/БД не менялись.

01.12.2026 — PERF-062.01 PARTIAL: первая причина остановки очереди хранится до readback, неотправленные правки не считаются неизвестным COMMIT, ошибка подготовки gate отличена от SQL, полный readback при сбое. 8 статических проверок, тесты добавлены, сборка/WPF/Pilot не запускались. PERF-063: повторное требование владельца о мгновенном перемещении до SQL/Undo зафиксировано в существующих TODO; код перемещения в этом проходе не менялся. [Подробности](docs/PERFORMANCE_TODO_20261124.md#perf-062). Версия/релиз/БД не менялись.

01.12.2026 — PERF-064.01 PARTIAL: предварительное отображение массовой вставки из пяти маршрутов после write gate/Undo baseline до SQL, временные ID и иерархия, один Reset, итоги ожидают сверки, отказ/unknown COMMIT защищены. Исправлено ожидание gate вне try/finally. Добавлены App.Checks; только статическая сверка, сборка/WPF/Pilot не запускались. [Подробности](docs/PERFORMANCE_TODO_20261124.md#perf-064). Версия/релиз/БД не менялись.

01.12.2026 — PERF-061.01 PARTIAL: исправлена последовательная вставка Insert/Shift+Insert по собственной виртуальной строке с временным ID; проверяется точная ссылка на живой черновик, не допускаются чужие/погашенные цели. При остановке последующих вставок сохраняется первая причина ошибки, без повторного SQL. Добавлены source guards и App.Checks; только статическая сверка, .NET/WPF/Pilot не запускались. [Подробности](docs/PERFORMANCE_TODO_20261124.md#perf-061). Версия/релиз/БД не менялись.

30.11.2026 — PERF-039 → DONE: оставшийся WPF-сценарий поиска/очистки возвращает исходные раскрытия года/объектов, находит lazy-документ, выдерживает замену запроса/нет совпадений/повторный цикл. Прикладной код не менялся. Release App.Checks 0 ошибок, полный offline WPF PASS, 4118 xUnit PASS. v1.21.0 сохранена, без релиза/установки. [Отчёт](docs/ACCEPTANCE_PERF039_20261130.md).

30.11.2026 — BUG-F47 → DONE: освобождение SQL-соединения принято для Open/OpenAsync, повторных отказов входа и схемы с последующим восстановлением; пул теста 1 не исчерпывается, guards сохранены. Прикладной код не менялся. Release 0 ошибок/305 предупреждений, 4118 xUnit PASS, SQL 4/4 PASS. v1.21.0 сохранена, без релиза/установки. [Отчёт](docs/ACCEPTANCE_BUGF47_20261130.md).

30.11.2026 — BUG-F36 → DONE: реальный SQL подтвердил проверку имени/единицы, границу 32/33 символа, no-op, обычное переименование и слияние с сохранением истории цен. Прикладной код не менялся; добавлен приёмочный сценарий. Release Pilot.E2E 0 ошибок, полный xUnit 4116 PASS, SQL 4/4 PASS. v1.21.0 сохранена, релиз/установка не выполнялись. [Отчёт](docs/ACCEPTANCE_BUGF36_20261130.md).

30.11.2026 — BUG-F34 и BUG-F35 → DONE: SQL подтвердил перенос СМР с округлением по системе как в Python, сохранность систем без цен, пакет 501 строка, откат последнего чанка, NULL/0, no-op, Undo/Redo и ограничения подписи/архива. Прикладной код не менялся, добавлены приёмочные сценарии. Release 0 ошибок/305 предупреждений, 4116 xUnit PASS, SQL 5/5 PASS. v1.21.0 сохранена; релиз/установка не выполнялись. [Отчёт](docs/ACCEPTANCE_BUGF34_F35_20261130.md).

30.11.2026 — Небольшой блок TODO: BUG-F27 и BUG-F28 → DONE. Связи ДС/подписанные КС и архив/этапы приняты на одноразовой SQL-базе; исправлены два пропущенных @id в архивных UPDATE. Release 0 ошибок, 4116 xUnit PASS, offline WPF PASS, SQL 5/5 PASS. v1.21.0 сохранена, релиз/установка не выполнялись. [Отчёт](docs/ACCEPTANCE_BUGF27_F28_20261130.md).

30.11.2026 — По запросу владельца закреплён новый порядок TODO: обычно 2–3 связанные задачи за проход до фактического DONE вместо прежних квот 5/20–30. Изменена только документация/инструкции; статусы задач не повышались, код/версия не менялись, сборка и релиз не выполнялись.

30.11.2026 — КС независимо от подписи сметы: серые команды исправлены, создание с периодом до записи, оформление, удалены ручное обновление и плашка прогресса. Release 0 ошибок, 4116 PASS, offline WPF PASS, отдельный синтетический SQL 4/4 PASS. v1.20.0, не опубликовано/не установлено. [Отчёт](docs/KS_UI_LOCK_FIX_20261130.md).

30.11.2026 — KS-UX-02/07 PARTIAL: удалён дублирующий переключатель «Компактно», «Итоги» управляет нижней панелью и краткой строкой сумм; шапка и подсказки независимы. [Профильный TODO](docs/KS_WORKSPACE_UX_TODO_20261130.md). Сборка/WPF не выполнены.

30.11.2026 — AGR-07.03 PARTIAL: Р4, восстановлены две технические строки подписантов ООО «ФОРМА» по образцу владельца. [Отчёт](docs/KS_EXCEL_FORM_PARITY_20261130.md); Golden не запускался, БД без изменений.

30.11.2026 — Р4: исключён вывод ДС в КС-2/КС-3; [отчёт](docs/KS_EXCEL_FORM_PARITY_20261130.md). ОКУД/ОКПО — [отдельный TODO](docs/KS_WORKSPACE_UX_TODO_20261130.md), без изменения схемы/БД. Golden не запускался.

30.11.2026 — KS-V2-03/04/09 PARTIAL: [UX проход 5](docs/KS_WORKSPACE_UX_TODO_20261130.md), пакетный перенос и подробности итогов, меню. Windows build/xUnit/WPF/Pilot не запускались, БД и релиз не изменены.

30.11.2026 — KS-V2-04/09 PARTIAL: [UX проход 4](docs/KS_WORKSPACE_UX_TODO_20261130.md), унификация КС-3/сводной, настройки и экспорт. Windows build/xUnit/WPF/Pilot не запускались, БД и релиз не изменены.

30.11.2026 — KS-V2-04/09 PARTIAL: [UX проход 3](docs/KS_WORKSPACE_UX_TODO_20261130.md), ширина, общий перенос, формат количества, Enter по отображаемому порядку. Windows build/xUnit/WPF/Pilot не запускались, БД и релиз не изменены.

30.11.2026 — KS-V2-03/04/06/09 PARTIAL: [UX проход 2](docs/KS_WORKSPACE_UX_TODO_20261130.md), дерево и итоги, Ctrl/Shift и единый прежний маршрут объединения; Windows build/xUnit/WPF/Pilot не запускались, БД и релиз не изменены.

30.11.2026 — KS-V2-09/04 PARTIAL: начат [UX TODO КС](docs/KS_WORKSPACE_UX_TODO_20261130.md); убрана шапка сметы в КС, нейтральный стиль итогов КС-2. Windows build/xUnit/WPF/Pilot не запускались, БД и релиз не изменены.

30.11.2026 — KS-V2-10: исправлена регрессия открытия КС v1.17.0 (NonBlankToolTip перенесён в общие ресурсы); 4101 тест PASS, Release 0 ошибок, offline WPF и отдельная карточка КС-3 PASS. Рабочая БД не открывалась. Версия сохранена, релиз/установка не выполнялись; общий статус PARTIAL. [Доказательство](docs/KS_WORKSPACE_V2_TODO.md).

- 30.11.2026 — AGR-07.03: оформление КС-2 по скриншоту: центрирование A/B/E/F, пустой A28, количества без точки и потери точности; Golden добавлены, не запущены. [Подробности]( docs/KS_EXCEL_FORM_PARITY_20261130.md ).

- 30.11.2026 — удалён встроенный раздел помощи (кнопка, меню, F1, окно, темы); сборка не выполнена.

- 30.11.2026 — KS-V2-09: скрыта дублирующая шапка документа только на вкладке КС и строка номера договора над деревом; сборка не выполнена.

- 30.11.2026 — KS-V2-09: разделены группы панели навигации, действий с актом и таблицей; адаптивная раскладка; сборка не выполнена.

- 30.11.2026 — KS-V2-09: убраны поиск и фильтр статусов дерева, текстовые статусы; сохранены цвет и ограничения правки. Сборка не выполнена.

- 30.11.2026 — KS-V2-09: «Компактно» скрывает плитки КС-2 и сохраняет ручную настройку итогов; сборка не выполнена.

- 30.11.2026 — KS-V2-09: удалена лишняя кнопка «О формах», предупреждение в подсказке экспорта; статическая правка, сборка не выполнена.

- 30.11.2026 — KS-V2-09 PARTIAL: ограничение ширины дерева по viewport, сохранение предпочтения, компактный раздел вне сметы; сборка/WPF/DPI не выполнены. [Профильный TODO](docs/KS_WORKSPACE_V2_TODO.md).

- 30.11.2026 — KS-V2-09 PARTIAL: уменьшены исходные ширины КС-2/КС-3/сводной, компактные шапки и узкое дерево, полные подсказки; WPF/DPI/сборка не выполнены. [Профильный TODO](docs/KS_WORKSPACE_V2_TODO.md).

- 30.11.2026 — KS-V2-06/10 PARTIAL: snapshot меню настроек для всех способов открытия, проверка scope и поколения ПКМ, отключение операций без выделения; сборка/WPF/Pilot не выполнены. [Профильный TODO](docs/KS_WORKSPACE_V2_TODO.md).

- 30.11.2026 — KS-V2-05/10 PARTIAL: навигация к точному результату merge/reassign/initial/dissolve после обязательной сверки; скрытый селектор не заполняется; старые окна сохранены до полного поиска ссылок. Build/WPF/Pilot не выполнены. [Профильный TODO](docs/KS_WORKSPACE_V2_TODO.md).

- 30.11.2026 — KS-V2-08/09 PARTIAL: сохранение force refresh, раскрытие дерева без лишнего чтения, guard фильтров viewport, общие кисти сеток и непустые tooltip, compact сохраняет навигацию; сборка/WPF/Pilot не выполнены. [Профильный TODO](docs/KS_WORKSPACE_V2_TODO.md).

- 30.11.2026 — KS-V2-08 PARTIAL: повторное использование контекста источника, проверка ревизии дерева без пересоздания VM, viewport КС-2; source guards добавлены, сборка/WPF/Pilot/замеры не выполнены. [Профильный TODO](docs/KS_WORKSPACE_V2_TODO.md).

- 30.11.2026 — KS-V2-07 PARTIAL: устранён пропуск выбора профиля при повторном использовании столбцов; source guard уточнён. [Профильный TODO](docs/KS_WORKSPACE_V2_TODO.md).

- 30.11.2026 — KS-V2-07 PARTIAL: компактный профиль сводной, подробный «По актам», адаптивные плитки, сворачиваемая вне сметы, подпись источника и сброс старых сумм; сборка, WPF/Pilot/Golden не выполнены. [Профильный TODO](docs/KS_WORKSPACE_V2_TODO.md).

- 30.11.2026 — KS-V2-06 PARTIAL: ПКМ КС-2, точный load/ревизия и прежние Props/Delete/Reassign, общая панель создания/настроек; сборка, WPF и Pilot не выполнены. [Профильный TODO](docs/KS_WORKSPACE_V2_TODO.md).

- 30.11.2026 — KS-V2-05 PARTIAL: пакетный перенос из одной КС-3 в существующую КС-3 через прежний Reassign, подтверждение и проверка снимка/отметок; смешанные источники не поддержаны, build/WPF/Pilot не выполнены. [Профильный TODO](docs/KS_WORKSPACE_V2_TODO.md).

- 30.11.2026 — KS-V2-05/06 PARTIAL: компактная карточка КС-3, раскрываемая история, экспорт с точным выбором ВОР, общий builder состава, открытие КС-2 по ID; source guards добавлены, build/WPF/Pilot/Golden не выполнены. [Профильный TODO](docs/KS_WORKSPACE_V2_TODO.md).

- 30.11.2026 — KS-V2-04 PARTIAL: меню закрытия объёмов/экспорта/редких действий, компактная шапка и итоги; существующие handlers и popup guards сохранены, source guards адаптированы; сборка, WPF и Pilot не выполнены. [Профильный TODO](docs/KS_WORKSPACE_V2_TODO.md).

- 30.11.2026 — KS-V2-03 PARTIAL: выбор приложения/ДС из состава договора перед созданием КС-2, единственный существующий SQL Create, проверка scope/revision и точный readback, обновление дерева после него. Source guards добавлены/адаптированы; сборка, WPF, SQL Pilot не выполнены. [Профильный TODO](docs/KS_WORKSPACE_V2_TODO.md).

- 30.11.2026 — KS-V2-02/03 PARTIAL: общий переключатель дерева и восстановление выбранной сохранённой КС-3 только после свежего scoped read; cancel прежнего отчёта/экспорта, без повторного экспорта. Source guards адаптированы, build/WPF/Pilot не выполнены. [Профильный TODO](docs/KS_WORKSPACE_V2_TODO.md).

- 30.11.2026 — KS-V2-03/04 PARTIAL: GridSplitter и локальная ширина дерева, единое меню КС-2; исходные обработчики сохранены, source guards добавлены/адаптированы. Main сверён с b6f2b7f8; сборка, xUnit, WPF и Pilot не выполнены. [Профильный TODO](docs/KS_WORKSPACE_V2_TODO.md).

- 30.11.2026 — По отдельному разрешению заполнены рабочие реквизиты ЗБ2 / legal 9 / object 15; 4/4 связанных документа читают новые значения, финансовый SHA-256 и остальные карточки неизменны. ОКПО не внесены: нет полей модели. Код/схема/v1.16.0 без изменений, без релиза. [Отчёт](docs/ZB2_REQUISITES_20261130.md).

- 30.11.2026 — AGR-07.03: исправлен показанный владельцем конфликт имён Excel, удалены локализованные псевдонимы print area/titles. 5 профильных PASS, 8/8 XLSX открылись с DisplayAlerts=true, копирование листов PASS. Версия 1.15.0, релиз владельца. [Отчёт](docs/KS_ZB2_EXPORT_20261130.md).

- 30.11.2026 — Excel КС: восстановлена прежняя обычная форма; Р4 сохраняет отдельный тег/шаблон, исправлены шапка, подписанты, печать и распределение печатных подытогов. Реквизиты рабочей карточки Р4 обновлены по отдельному разрешению; финансовый снимок неизменен. 4076 Core PASS, 38 KS Golden PASS / 1 SKIP, три проверки реквизитов PASS. Последний полный COM-прогон Р4 не завершён; по просьбе владельца без дальнейшего расширения проверок. Версия 1.14.0, без релиза/установки. [Подробности](docs/KS_EXCEL_FORM_PARITY_20261130.md).

- 30.11.2026 — по указанию владельца отменён многоагентный процесс: не более одного агента одновременно, без бронирования, распределения и отдельных коммитов занятости. TODO, критерии, статусы и технические очереди программы сохранены. [Действующий регламент](AGENTS.md). Старые записи о бронировании ниже — только история.

- 30.11.2026 — AGR-07.03 PARTIAL r2: постоянная явная КС-3, запись состава по legal ID в meta, readback/разъединение, экспорт и lifecycle guards; добавлен AgreementAcceptance fixture и xUnit, не запущены. [Подробности](docs/AGREEMENT_ANNEX_TODO_20261127.md#agr-0703-selected-ks3-20261130). Бронь снята, БД не тронута.

- 30.11.2026 — AGR-07.03 / WIN-09: исправлены пустые всплывающие подсказки КС-2 (null вместо пустого текста, формулы/предупреждения сохранены), тесты добавлены, не запущены. Бронь снята, остальной P0 без изменений.

- 30.11.2026 — AGR-07.03 PARTIAL / WIN-09: 8c322f6/a2ca00b — встроенный компактный обзор, мультивыбор и предварительная общая КС-3, экспорт черновика без SQL записи. 11 статических проверок, тесты добавлены, не запущены. Постоянная группа и междокументная навигация остаются P0; [подробности](docs/AGREEMENT_ANNEX_TODO_20261127.md#agr-0703-selected-ks3-20261130). Бронь снята.

- 30.11.2026 — PERF-063.01 PARTIAL, r2: 2048e5f/7d261a0/2e643ad — оптимистичный перенос внутри системы, preview до SQL/Undo baseline, выбор до 10000 ID, rollback и обязательная сверка. 13 статических проверок, C#/WPF fixtures добавлены, не запущены; [остаток](docs/PERFORMANCE_TODO_20261124.md#perf-063). Бронь снята.

- 30.11.2026 — PERF-063.01 PARTIAL, r1: 335a0f0 — пакетные Alt+↑/↓, ПКМ и drag в исходном порядке, нормализация корней, существующая SQL-транзакция, восстановление выбора. Шесть xUnit сценариев добавлены, не запущены; [остаток](docs/PERFORMANCE_TODO_20261124.md#perf-063). Бронь снята; PERF-060 остаётся PARTIAL.

- 30.11.2026 — PERF-060.01 PARTIAL, r4: 08cde09 — крупные удаления, rollback, readback и группировки сохраняют ItemsSource с одним Reset; точечные delta для небольших операций. 10 статических проверок, расширен App.Checks fixture, не запущен; [остаток](docs/PERFORMANCE_TODO_20261124.md#perf-060). Бронь снята, PERF-063.01 включает запрос пакетного переноса, не реализован.

- 30.11.2026 — по запросу владельца расширен PERF-063.01: пакетный перенос всех выделенных позиций при движении опорной строки; единый блок в исходном порядке, комплектующие, атомарность, выбор/viewport. [Критерии](docs/PERFORMANCE_TODO_20261124.md#perf-063). Нового дублирующего ID нет, реализация остаётся UNVERIFIED.

- 30.11.2026 — PERF-060.01 PARTIAL, r3: 213f4b5/e1361de — очередь последовательных оптимистичных удалений, один writer gate, chain подтверждённых revision, rollback неотправленных операций и сверка неизвестного исхода. 13 статических проверок, C# тесты добавлены, не запущены; [остаток](docs/PERFORMANCE_TODO_20261124.md#perf-060). Бронь снята, PERF-061…064 не взяты.

- 30.11.2026 — PERF-060.01 PARTIAL, r2: f964a42/00fd46e — мгновенное скрытие позиций этапов/inline stages, зависимые суммы явно ожидают сверки, выбор соседа, Undo fence и exact-ID readback при неизвестном COMMIT. 9 статических guard-проверок, C#/WPF проверки дополнены, не запущены; [остаток](docs/PERFORMANCE_TODO_20261124.md#perf-060). Бронь снята, PERF-061…064 не взяты.

- 30.11.2026 — PERF-060.01 PARTIAL: первый проход мгновенного удаления обычных позиций, 36315f0 + 0bfb64e; display-only расчёт/скрытие, отрицательный receipt восстанавливает, неизвестный COMMIT только readback, SQL транзакция сохранена. [Реализация и остаток](docs/PERFORMANCE_TODO_20261124.md#perf-060). Этапы/неполные снимки fallback, WPF/.NET/Pilot не запускались. Бронь снята, следующие PERF-061…064 остаются в очереди.

- 30.11.2026 — по прямому указанию владельца (все агенты неактивны) сняты все 7 броней: EXECUTION CTX-008.01 → UNVERIFIED, CTX-022.01 и CTX-020.01 → PARTIAL; ACCEPTANCE CTX-002/010/024 → CODE READY, CTX-020 → PARTIAL. Обе очереди свободны от броней; PERF-060 → UNVERIFIED, доступен для новой брони и реализации после сверки остатка CTX-020.01. Код/БД не менялись, проверки не запускались.

- 30.11.2026 — по запросу владельца зарегистрированы PERF-060…064: оптимистичное удаление P0 и четыре последующих операции P1. [Критерии](docs/PERFORMANCE_TODO_20261124.md#оптимистичные-операции-в-таблицах--запрос-владельца-30112026). PERF-060 BLOCKED до снятия действующей брони CTX-020.01; код не менялся, SQL/сборка не запускались. Остальные UNVERIFIED, сначала сверить уже имеющийся код.

- 29.11.2026 — CTX-020.01 silent-write: КОРЕНЬ НАЙДЕН И ИСПРАВЛЕН, приёмка r3 В РАБОТЕ (zcode-acc-ctx-r3-20261129, бронь 5462ae8e/6d4097be активна): [отчёт §r3](docs/ACCEPTANCE_CTX_20261129.md) — unlock падал на `contracts.locked_by` NOT NULL (SetContractLocked писал NULL → SqlException → тихий откат записи; доказано E2E-кейсом persist-unlock 47/48→фикс); delete — confirm кастомный DeletePositionsDialog (HwndWrapper, не #32770), харнесс r2 его не завершал; беззвучные guard'ы → SetStatus/MessageBox (Header.cs, Sections.cs), 2 source-теста, Core.Tests 4041/4041. Остаток (следующий проход): живой unlock/delete по UIA-паттернам (SelectionItemPattern открывает редактор КП-2 мгновенно), восстановление demo (locked=False, cnt=100), two-client, «Очистить», снятие брони.

- 29.11.2026 — Приёмка CTX-001…035 дополнена живым интерактивом (второй проход, zcode-acc-ctx-20261129, указание владельца): [отчёт](docs/ACCEPTANCE_CTX_20261129.md) — UIA-проходки на собственном инстансе 90c915c4 (v1.12.0, demo-режим): живые дампы меню дерева/документа/строк/закупок/«Действия»/«Ещё» с паритетом пунктов Python 4879a30, 6/8 KP-экспортов созданы файлами (деньги Транспорт 2500 и СМР 15000 совпали с SQL), F2/Shift+F10, окно «Список на допуск», режим этапов, форма движения выдачи; базис на свежем main 947f0d45 — 4039/4039. Дефектов не найдено; 29 ID остаются CODE READY (при неполной приёмке без дефекта — по правилу очереди), честный остаток до DONE: матрицы состояний (архив/подписано/акты — нет в демо), SQL-сценарии команд меню, двухклиентский stale-guard меню, DPI-кадры, полный Python-паритет денег экспорта. Бронь снята.

- 29.11.2026 — Приёмка семейства контекстных меню CTX-001…035 (29 ID, zcode-acc-ctx-20261129): [отчёт](docs/ACCEPTANCE_CTX_20261129.md) — код всех 29 ID сверён с исходными критериями (hit-test ContextMenuTarget, guards, паритет пунктов с Python 4879a30), 123 профильных контракт-теста исполнены, базис 4039/4039, App.Checks demo exit 0 (2504 строки WPF 1366/1920), E2E 48/48, Golden 36/36. Дефектов не найдено — все 29 остаются CODE READY; остаток — физический интерактив (ПКМ/клавиатура/DPI, two-client) и 8 KP-экспортов CTX-007. Бронь снята.

- 29.11.2026 — Приёмка BUG-F29…F58 завершена (zcode-cee2): [отчёт](docs/ACCEPTANCE_BUGF29_F58_20261129.md) — 10 DONE (F29, F30, F46, F51, F52, F53, F55, F56, F57, F58), F37–F45 возвращены CODE READY: не хватает живой инъекции потери ack COMMIT, шва в прод-коде нет (решение за владельцем). Живые прогоны: SQL-фаза App.Checks на демо-базе (F52/F53/F58 PASS), цикл ведомостей 30/30 на одноразовой копии Agreement (Fix/Unfix/ledger/чужая/стейл/повреждения + fence экспорта), Pilot E2E 48/48 (включая director-parity), Excel/golden F55–F57 (36/36, Excel COM, 20 страниц PDF), живой двойной перезапуск F46. Попутно устранена регрессия навигации против эталона python (d9809870), офлайн-стенд App.Checks и E2E починены (973e6651). Базис 4039/4039 Release. Бронь снята.
- 29.11.2026 — BASELINE-01 DONE (zcode-cee2): [зелёный полный базис xUnit](docs/BASELINE_PASS_20261129.md) — 4014→4038/4038 Release; 22 контракта — maintenance после интеграций колонок/гридов, 2 реальных дефекта починены: BUG-F56 fitToPage в ВОР-шаблоне (97e2ff7e, golden 36/36) и пропуск 8.3-алиасов в demo-гварде путей (.NET 10 GetFullPath разворачивает короткие имена до канонической проверки). Бронь снята; приёмка BUG-F29…F58 продолжается.

- 29.11.2026 — ARCH-SIZE-01.02 CODE READY (аналитика): [полный логический C# аудит](docs/ARCH_SIZE_LOGICAL_AUDIT_20261129.md); 1127/1127 pinned blobs, 69 типов/37 multi-file, 164 кандидата методов, top-30 сверены. Не новая реализация; родитель .01 остаётся PARTIAL, build/SQL не запускались. Бронь снята.

- 29.11.2026 — ARCH-SIZE-03.04 / ARCH-SIZE-03 CODE READY: [EstimateView resource dictionary](docs/ARCHITECTURE_SIZE_TODO_20261126.md#estimate-resource-dictionary-0142); 35 resources moved verbatim, 998→654 lines, 2 regressions authored not run; parent acceptance pending. Бронь снята.

- 29.11.2026 — CTX-008.02 CODE READY: [estimate/material/stage mutation completion](docs/SUMMARY_COMMAND_GUARDS_20261129.md#ctx-00802-estimate-mutation-completion-0140); shared dispatch and SQL transaction guards, exact IDs/revision; tests authored not run; Windows/Pilot acceptance open. Бронь снята.

- 29.11.2026 — ARCH-SIZE-06.01 CODE READY: [thematic application resource dictionaries](docs/ARCHITECTURE_SIZE_TODO_20261126.md#app-resource-dictionaries-0147); App.xaml 1773→13, 8 словарей, 406 unique keys; 20 source readers updated, 2 tests authored not run; .02 WPF acceptance pending. Бронь снята.

- 29.11.2026 — PERF-053.04 PARTIAL: [write report integrity](docs/PERFORMANCE_TODO_20261124.md#perf-05304-write-report-integrity-0152); 4/4 isolated helper tests PASS, adapter integration test authored not run. Бронь снята.

- 29.11.2026 — DEMO-06.03 PARTIAL: [generic reader fixture migration](docs/DEMO_MODE_TODO_20261128.md#demo-0603-generic-reader-0141); exact SQL Pilot reader test registered, not run; remaining historical fixture replacements open. Бронь снята.

- 29.11.2026 — CTX-047.01 CODE READY (inventory): [pinned C# UI inventory](docs/CTX_04701_CSHARP_INVENTORY_20261129.md); 332 scanned, 2530 lexical candidates, 841 explicit exclusions; 1173 paths accounted. Бронь снята.

- 29.11.2026 — DEMO-05.01 PARTIAL: [protected original application-data export roots](docs/DEMO_MODE_TODO_20261128.md#demo-0501-protected-export-roots-0150); explicit external creation in working/other demo profiles refused, 3 regression methods authored not run. Бронь снята.

- 29.11.2026 — CTX-009.04 PARTIAL: [workshop batch confirmation](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00904-workshop-confirm-0150); explicit non-default submission, source regression authored not run; workspace transfer still reserved. Бронь снята.

- 29.11.2026 — PERF-053.04 PARTIAL: [endpoint managed group attribution](docs/PERF_05304_HEAP_ATTRIBUTION_20261129.md); optional ClrMD snapshot authored, not run; 4/4 exact-blob Python validator tests PASS. Бронь снята.

- 29.11.2026 — CTX-037.02 CODE READY: [remaining dynamic menu icons](docs/CTX_03702_OTHER_MENU_ICONS_20261129.md); all 312 pinned App source files, exact Python glyph sources, 50/50 static checks and 43 source cases authored (not run). Five visual assignments corrected, no handlers changed. Parent CTX-037 CODE READY; Windows paired acceptance open. Reservation released.

- 29.11.2026 — DEMO-02.01 PARTIAL: [native C# auxiliary and paired trash fixtures](docs/DEMO_MODE_TODO_20261128.md#demo-0201-aux-fixtures-0137); 4/4 offline tests PASS, Python archive provider/file fixtures pending. Бронь снята.

- 29.11.2026 — CTX-009.01 CODE READY: [exact deletion preview](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00901-delete-preview-0138), PR #72 merged; exact validated counts/IDs, safe existing policy retained; tests authored not run. Бронь снята.

- 29.11.2026 — PERF-053.04 PARTIAL: [2500-row atomic paste evidence](docs/PERF_05304_ATOMIC_PASTE_20261129.md); PR #71 merged d0ffa7b; 30+warmup producer, independent readback, compatible adapter and two regressions authored not run. Бронь снята.

- 29.11.2026 — CTX-008.05 CODE READY: [auxiliary command inventory and exact catalog/PTO/letter guards](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00805-auxiliary-final-0130); four regression methods authored, not run. Бронь снята.

- 29.11.2026 — AGR-03.01 CODE READY: [explicit legal navigation identity](docs/AGREEMENT_ANNEX_TODO_20261127.md#agr-0301-explicit-navigation-0135); five tests authored not run; object totals and MainWindow mutation routes unchanged. Бронь снята.

- 29.11.2026 — CTX-046.02 CODE READY: [modal keyboard inventory and completion](docs/CONTEXT_MENU_TODO_20261124.md#ctx-04602-modal-keyboard-complete-20261129); 20 forms, 309/309 source blobs, 28/28 static checks; 22 xUnit cases authored not run. CTX-009.04 transfer separate, Windows acceptance pending. Бронь снята.

- 29.11.2026 — PERF-044.02 CODE READY: [layout/binding hot paths](docs/PERFORMANCE_TODO_20261124.md#perf-04402-layout-binding-0133); reusable header geometry input and hidden totals layout guard, source/WPF regressions authored not run. Бронь снята.

- 29.11.2026 — PERF-042.01 CODE READY: [full DataGrid inventory](docs/PERF_04201_GRID_INVENTORY_20261129.md), Director flags, 46 XAML/260 C# reviewed; two source tests authored not run. Бронь снята.

- 29.11.2026 — PERF-050.01 PARTIAL: exact linked legal-card projection (4→2 commands), 14 files reviewed, four xUnit methods authored not run; transfer preview duplicate guard remains in reserved workspace scope. [Evidence](docs/PERFORMANCE_TODO_20261124.md#perf-05001-legal-read-0132). Бронь снята.

- 29.11.2026 — PERF-050.02 CODE READY: [44-file SQL read inventory](docs/PERFORMANCE_TODO_20261124.md#perf-05002-stage-read-inventory-0113b); unused CreateStage scalar removed; MaterialsOf 2→1 SQL command, same projections/transaction. Two source regressions authored, not run; actual PERF-050.06 acceptance pending. Бронь снята.

- 29.11.2026 — CTX-044.01 PARTIAL: [clipboard metadata-only menu](docs/CONTEXT_MENU_TODO_20261124.md#ctx-04401-clipboard-metadata-20261129); clipboard payload delayed until click, exact text reused; cold column-profile route reserved elsewhere; tests authored not run. Бронь снята.

- 29.11.2026 — DEMO-06.01 CODE READY: [historical storage inventory](docs/DEMO_0601_LEGACY_INVENTORY_20261129.md); PR #68 merged 3d7cad7; 9 stale reference test calls fixed; inventory tool 3/3 PASS, 2 xUnit cases authored not run. Бронь снята.

- 29.11.2026 — PERF-050.03 CODE READY: [read projection inventory and print batching](docs/PERFORMANCE_TODO_20261124.md#perf-05003-reads-0126); PR #67 merged, 20 files reviewed, print data commands 3→1, tests authored not run. Бронь снята.

- 29.11.2026 — ARCH-SIZE-07.03 CODE READY: [workspace reference/search boundaries](docs/ARCHITECTURE_SIZE_TODO_20261126.md#workspace-reference-policy-0128); four xUnit methods authored (seven cases), one stale caption assertion corrected; not run; reserved workspace mutations untouched. Бронь снята.

- 29.11.2026 — PERF-044.01 CODE READY: [frozen cell palette and header shaping cache](docs/PERFORMANCE_TODO_20261124.md#perf-04401-rendering-completion-0124); source and WPF checks authored, not run. Бронь снята.

- 29.11.2026 — PERF-053.04 PARTIAL: [whole-report evidence validation](docs/PERFORMANCE_TODO_20261124.md#perf-05304-whole-report-validation-1129); sibling/missing groups and strict row/clock scope checked, two new offline tests authored (not run); remaining producer and retained-byte attribution open. Бронь снята.

- 29.11.2026 — CTX-037.01 CODE READY: [primary menu icon parity](docs/CTX_03701_PRIMARY_MENU_ICONS_20261129.md), PR #64 merged `08139d20`; 11/11 static assertions passed, six source tests authored not run. Windows visual acceptance pending. Бронь снята.

- 29.11.2026 — AGR-07.01 CODE READY: exact financial snapshot origin and independent same-number legal IDs / signed stage-rest regression; three xUnit methods + owned Pilot case authored, not run. [Evidence](docs/AGREEMENT_ANNEX_TODO_20261127.md#agr-0701-financial-origin-0120). Бронь снята.

- 29.11.2026 — CTX-027.02 CODE READY: PR52 integrated, editable workbook menu/preview/apply and transaction Undo pair, both summary hosts. [Evidence](docs/SUMMARY_COMMAND_GUARDS_20261129.md#editable-workbook-complete-20261129). Tests authored, not run; бронь снята.

- 29.11.2026 — PERF-050.05 CODE READY: [auxiliary inventory and PR53 integration](docs/PERFORMANCE_TODO_20261124.md#perf-05005-final-0119); 24 auxiliary files classified, two regressions authored earlier, not run. Бронь снята.

- 29.11.2026 — PERF-053.04 PARTIAL: [PR57 exact source integration](docs/PERFORMANCE_TODO_20261124.md#perf-05304-raw-retention-integration-0122), previous 6/6 helper tests; full adapter/live and remaining retention scope open. Бронь снята.

- 29.11.2026 — AGR-08.04 CODE READY: [legal export identity](docs/AGREEMENT_ANNEX_TODO_20261127.md#agr-0804-legal-print-0120); KP Excel/PDF legal requisites and title unified, four tests authored not run; legacy/saved files unchanged. Бронь снята.

- 29.11.2026 — CTX-009.03 CODE READY: [возвраты, корзина, архивные зависимости](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00903-completion-0116); тесты добавлены, не запускались. Бронь снята.

- 29.11.2026 — PERF-042.02 CODE READY: grouped and dynamic host checks, specification preview/history explicit recycling, compiled WPF and source cases authored (not run). [Evidence](docs/PERFORMANCE_TODO_20261124.md#perf-04202-grouped-dynamic-0117). Бронь снята.

- 29.11.2026 — CTX-047.02 CODE READY (inventory): [full pinned Python inventory](docs/CTX_04702_PYTHON_INVENTORY_20261129.md), code/evidence `2ea46ffc`; 163/163 files, 1,415 classified lexical candidates. Command-level semantic mapping and runtime acceptance pending; parent remains PARTIAL. Бронь снята.

- 29.11.2026 — ARCH-SIZE-07.01 CODE READY: [stage allocation command policy](docs/ARCHITECTURE_SIZE_TODO_20261126.md#stage-command-policy-0115); all eight partial responsibilities classified; five xUnit methods authored, not run; SQL/guard anchors preserved. Бронь снята.

- 29.11.2026 — AGR-08.02 CODE READY: letters/order/PTO legal snapshot IDs, PTO transactional source revision, technical access/passport scope retained; six xUnit methods and SQL fixture authored, not run. [Evidence](docs/AGREEMENT_ANNEX_TODO_20261127.md#agr-0802-auxiliary-snapshots-20261129). Бронь снята.

- 29.11.2026 — CTX-027.01 CODE READY: [summary command parity](docs/SUMMARY_COMMAND_GUARDS_20261129.md#summary-command-parity-20261129); optional supplier column and active-tab write guard, 7 new offline cases authored (not run). Бронь снята.

- 29.11.2026 — CTX-041.02 PARTIAL: [editing shortcut focus and menu scope](docs/CONTEXT_MENU_TODO_20261124.md#ctx-04102-edit-keys-0111); one source case authored, not run; global F2 interception remains. Бронь снята.

- 29.11.2026 — AGR-07.02 CODE READY: document/object scope and priced extra corrections; independent Pilot legal/financial case and source tests authored (not run). [Evidence](docs/AGREEMENT_ANNEX_TODO_20261127.md#agr-0702-document-scope-0110). Бронь снята.

- 29.11.2026 — CTX-009.04 PARTIAL: [confirmation inventory and specification preview](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00904-confirmation-inventory-0113); 42 indexed files reviewed, one preview corrected, one source test authored (not run). Бронь снята.

- 29.11.2026 — ARCH-SIZE-07.02 CODE READY: [independent command policy](docs/ARCHITECTURE_SIZE_TODO_20261126.md#acts-command-policy-0111); all nine partial responsibilities classified; five xUnit methods authored, not run; SQL/guard anchors preserved. Бронь снята.

- 29.11.2026 — DEMO-06.02 CODE READY: SQL-only runtime boundary, PR #59 merged 4a43392f; three regression methods authored, not run. [Evidence](docs/DEMO_0602_RUNTIME_SQL_ONLY_20261129.md). Бронь снята.

- 29.11.2026 — CTX-014.02 CODE READY: [main popup and exact Python icon comparison](docs/CONTEXT_MENU_TODO_20261124.md#ctx-01402--main-popup-and-python-icon-parity-20261129), 16 paired commands / 11 resources, three unpaired icons removed, 3 source tests authored (not run). Parent CTX-014 CODE READY, Windows/Pilot acceptance open. Бронь снята.

- 29.11.2026 — DEMO-08.01 CODE READY: [финальная проверка кандидата и обязательный smoke](docs/DEMO_MODE_TODO_20261128.md#demo-08-code-ready-0106); тесты добавлены, не запускались; DEMO-08.02 остаётся приёмкой. Бронь снята.

- 29.11.2026 — CTX-041.03 CODE READY: [structural keyboard scope](docs/CONTEXT_MENU_TODO_20261124.md#ctx-04103-structural-keyboard-20261129), exact scope guard for all insertion/indent chords; 4 source tests authored, not run; WPF/SQL acceptance pending. Бронь снята.

- 29.11.2026 — CTX-041.01 PARTIAL: [focused row/cell guard](docs/CONTEXT_MENU_TODO_20261124.md#ctx-041-focus-anchor-0104); shared target hardened, WPF/source fixture authored, not run; tree route reserved by workspace agent. Бронь снята.

- 29.11.2026 — CTX-008.04 CODE READY: final target audit, 24 routes; queued details/actual filtered row/fixed-edit generation guards, 4 source cases authored and 2 assertions reconciled (not run). [Evidence](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00804-final-target-0100). Бронь снята.

- 29.11.2026 — AGR-03.02 CODE READY: [annex title and DS base caption](docs/AGREEMENT_ANNEX_TODO_20261127.md#agr-0302-annex-title-20261129), [PR #58](https://github.com/xBonkx/CsharpGMC/pull/58), code `3624410c`. Five test cases authored, not run; AGR-03 parent remains PARTIAL.

- 29.11.2026 — OFFICE-UPDATE-01.01 CODE READY: [route and restart target guards](docs/SQL_MIGRATION_RELEASE_TODO.md#office-update-route-20261129); 8 regression cases authored, not run; .02 acceptance open. Бронь снята.

- 29.11.2026 — PERF-053.03 PARTIAL: distinct Python Qt startup producer, exact navigation identities and scenario fencing; 8/8 offline controller tests PASS, worker not run. [Evidence](docs/PERF_05303_PYTHON_BASELINE_20261129.md#qt-workspace-startup-20261129). Бронь снята.

- 29.11.2026 — PERF-044.01/.02 PARTIAL: [общий измеритель ширины и кэш полей таблиц](docs/PERFORMANCE_TODO_20261124.md#perf-044-shared-measure-0054); тесты добавлены, не запускались. Бронь снята. PR #54 merged.

- 29.11.2026 — DEMO-06.01–03 PARTIAL: [test-only historical provider](docs/DEMO_MODE_TODO_20261128.md#demo-06-provider-boundary-20261129); runtime Core direct SQLite reference removed and historical CRUD moved into tests; full scan/build pending. Бронь снята.

- 29.11.2026 — CTX-008.03 CODE READY: PR #49 source/test integration, 15 ordinary KS routes; 17 source cases authored earlier, not run. [Evidence](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00803-route-inventory-0048). Бронь снята.

- 29.11.2026 — CTX-008.05 PARTIAL: [catalog mutation scope](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00805-catalog-mutation-scope-20261129), PR47 source integrated; 6 cases not run. Бронь снята.

- 29.11.2026 — CTX-008.04 PARTIAL: [permission cache reconciliation](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00804-permission-cache-0050); PR #43 code + 3 source cases reconciled, tests not run. Бронь снята.

- 29.11.2026 — DEMO-06.01–03 PARTIAL: [legacy CRUD boundary](docs/DEMO_MODE_TODO_20261128.md#demo-06-legacy-crud-boundary-20261129); four internal legacy components, shared domain types separated, two regression tests added (not run). Бронь снята.

- 29.11.2026 — PERF-053.03 PARTIAL: [Qt cold/warm document-open producer](docs/PERF_05303_PYTHON_BASELINE_20261129.md#qt-document-campaign-20261129); 5/5 controller tests PASS (mock subprocess, no live Qt/SQL). Бронь снята. PR #45 merged.

- 29.11.2026 — PERF-050.05 PARTIAL: [auxiliary query scope](docs/PERFORMANCE_TODO_20261124.md#perf-05005-auxiliary-query-scope-0047); 3 modules reviewed, narrowed price-like candidate SQL; one source test authored, not run. Бронь снята.

- 29.11.2026 — PERF-044.01/.02 / CTX-022.01 PARTIAL: [единственный активный обработчик ширины столбцов](docs/PERFORMANCE_TODO_20261124.md#perf-044-fit-owner-0046); 3 source cases authored, not run. Бронь снята.

- 29.11.2026 — CTX-009.04 PARTIAL: [bulk markup keyboard guard](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00904-bulk-markup-keyboard-20261129); 2 routes corrected, 2 source cases added, not run; reservation released.

- 29.11.2026 — CTX-046.02 PARTIAL: [metal form focus fallback](docs/CONTEXT_MENU_TODO_20261124.md#ctx-04602-metal-form-focus), 3 shared form routes, 2 source cases authored (not run). Бронь снята.

- 29.11.2026 — CTX-027.02 PARTIAL: SQL read fence and typed preview, 8 test scenarios authored (not run). [Evidence](docs/SUMMARY_COMMAND_GUARDS_20261129.md#editable-workbook-preview-20261129). Бронь снята.

- 29.11.2026 — DEMO-06.01–03 PARTIAL: [legacy act reader isolation](docs/DEMO_MODE_TODO_20261128.md#demo-06-act-reader-isolation-20261129); old act reader test-only, unused provider imports removed; build not run. Бронь снята.

- 29.11.2026 — CTX-022.01 PARTIAL: [retained column flags and stale menu](docs/CONTEXT_MENU_TODO_20261124.md#ctx-022-retained-0043); 3 WPF assertions added, not run. Бронь снята.

- 29.11.2026 — CTX-046.02 PARTIAL: five import/certificate dialog scenarios integrated, 5 source regression cases added (not run). [Evidence](docs/CONTEXT_MENU_TODO_20261124.md). Бронь снята.

- 29.11.2026 — CTX-008.03 PARTIAL: revision-fenced KS document access, frozen create/header/batch targets; five source cases authored (not run). [Evidence](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00803-ks-access-0037). Бронь снята.

- 29.11.2026 — DEMO-08.01 / OFFICE-UPDATE-01.01 PARTIAL: [метаданные пакета и указатели восстановления](docs/DEMO_MODE_TODO_20261128.md#launcher-metadata-0039); 5 тестовых случаев добавлены, не запускались. Бронь снята.

- 29.11.2026 — DEMO-06.01–03 PARTIAL: [legacy catalog/DDL isolation](docs/DEMO_MODE_TODO_20261128.md#demo-06-catalog-ddl-isolation-20261129); historical read and DDL moved to test-only files, retained old tests; build not run. Бронь снята.

- 29.11.2026 — PERF-053.02 CODE READY: PR #39 merged; scoped WPF startup/document open timing, CPU/memory and SQL command attempts, cold/warm campaign; [report](docs/PERF_05302_WPF_DOCUMENT_20261129.md). Бронь снята, сборка/Windows/SQL и mock-тесты не запускались.

- 29.11.2026 — PERF-053.03 PARTIAL: [проверка эталона и запрет побочных SQL-операций](docs/PERF_05303_PYTHON_BASELINE_20261129.md#reference-preflight-20261129); 5/5 автономных тестов PASS, SQL/GUI не запускались. Бронь снята.

- 29.11.2026 — CTX-027.02 PARTIAL: независимый XLSX exporter, exact baseline totals, self-read и round-trip fixture (не запускался). [Evidence](docs/SUMMARY_COMMAND_GUARDS_20261129.md#editable-workbook-export-20261129). Бронь снята.

- 29.11.2026 — DEMO-06.01–03 PARTIAL: [legacy schema helper isolation](docs/DEMO_MODE_TODO_20261128.md#demo-06-schema-helper-isolation-20261129); three classes moved to test-only sources, resource assembly retained; build not run. Бронь снята.

- 29.11.2026 — CTX-041.01 PARTIAL: [WPF keyboard target fixture](docs/CONTEXT_MENU_TODO_20261124.md#ctx-041-target-fixture-0034); защита от фокуса вложенной таблицы, два режима выделения; fixture не запускался. Бронь снята.

- 29.11.2026 — CTX-008.03 PARTIAL: exact contract ID reaches five KS UI writes; contract discount integrity fence; 12 source cases authored (not run). [Evidence](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00803-exact-target-0032). Бронь снята.

- 29.11.2026 — CTX-046.02 PARTIAL: all five prepared dynamic dialog scenarios integrated, including markup rebased on current supplier changes; 5 source regression cases added (not run). [Evidence](docs/CONTEXT_MENU_TODO_20261124.md). Бронь снята.

- 29.11.2026 — DEMO-06.01–03 PARTIAL: [PR35 source integrated](docs/DEMO_MODE_TODO_20261128.md#demo-06-file-opener-isolation-20261129); runtime file openers/lock moved into tests; build not run. Бронь снята.

- 29.11.2026 — CTX-027.02 PARTIAL: независимый v1 XLSX parser, типизированные изменения, проверки ID/формул/сумм; тесты добавлены, не запускались. [Evidence](docs/SUMMARY_COMMAND_GUARDS_20261129.md#editable-workbook-parser-20261129). Бронь снята.

- 29.11.2026 — CTX-041.01/.02/.03 PARTIAL: [актуальная ячейка и цель клавиатурных команд](docs/CONTEXT_MENU_TODO_20261124.md#ctx-041-anchor-0030); 2 source-теста добавлены, 1 assertion актуализирован; не запускались. Бронь снята.

- 29.11.2026 — PERF-056.01 CODE READY: PR #34 merged, controlled A/B late SQL snapshots released after C, guarded Pilot-only test seam; [report](docs/PERF_05601_DELAYED_WPF_20261129.md). Бронь снята, сборка/Windows/SQL не запускались.

- 29.11.2026 — PERF-053.03 PARTIAL: [замеры памяти процесса Python](docs/PERF_05303_PYTHON_BASELINE_20261129.md#process-memory-20261129); 3 offline-теста добавлены, не запускались. Бронь снята.

- 29.11.2026 — CTX-008.03 PARTIAL: seven extra mutation routes guarded, seven source cases authored (not run). [Evidence](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00803-extra-mutation-1029). Бронь снята.

- 29.11.2026 — PERF-053.04 PARTIAL: integrated PR #27 source payload, preserved catalog parity registration, previous 8/8 offline results on unchanged adapter/test blobs; not rerun, SQL/WPF not executed. [Evidence](docs/PERFORMANCE_TODO_20261124.md#perf-05304-batch-integrated-20261129). Бронь снята.

- 29.11.2026 — DEMO-08.01 / OFFICE-UPDATE-01.01 PARTIAL: [проверка обоих указателей и резервной сборки](docs/DEMO_MODE_TODO_20261128.md#launcher-pointer-preflight-20261129); 3 тестовых случая добавлены, не запускались. Бронь снята.

- 29.11.2026 — ARCH-SIZE-07.02 / CTX-008.03 PARTIAL: KS progress/extras projection from PR #29; five mutation routes fail closed on invalid existing lines. Ten cases authored, not run. [Evidence](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00803-act-line-integrity-1024). Бронь снята.

- 29.11.2026 — CTX-008.02 / CTX-027.01 PARTIAL: поставщик во встроенной сводной через ПКМ, точный выбор/ревизия/подтверждение, 7 тестовых случаев (не запускались). [Evidence](docs/SUMMARY_COMMAND_GUARDS_20261129.md#embedded-supplier-20261129). Бронь снята.

- 29.11.2026 — DEMO-06.01–03 PARTIAL: [SQL catalog fixture](docs/DEMO_MODE_TODO_20261128.md#demo-06-sql-catalog-fixture-20261129); test authored and registered, not run, old coverage retained. Бронь снята.

- 29.11.2026 — DEMO-06.01–03 PARTIAL: [pinned candidate inventory](docs/DEMO_MODE_TODO_20261128.md#demo-06-pinned-candidate-inventory-20261129); synthetic Git checks passed; no actual dependency deletion, .NET or SQL run. Бронь снята.

- 29.11.2026 — CTX-008.02 / CTX-027.01 PARTIAL: supplier scope and standalone edit guards, offline tests authored (not run). [Evidence](docs/SUMMARY_COMMAND_GUARDS_20261129.md#supplier-scope-20261129). Бронь снята.

- 29.11.2026 — DEMO-08.01 / OFFICE-UPDATE-01.01 PARTIAL: [защита указателей и отката](docs/DEMO_MODE_TODO_20261128.md#launcher-pointer-safety-20261129); тесты добавлены, не запускались. Бронь снята.

- 29.11.2026 — PERF-056.01 PARTIAL: PR #24 merged, controlled offline GitHub and delayed reload gate tests; 13 cases authored, not run. [Evidence](docs/PERF_05601_OFFLINE_HTTP_20261129.md). Бронь снята.

- 29.11.2026 — CTX-041.01/.02/.03 PARTIAL: [F4 и защита активного редактора](docs/CONTEXT_MENU_TODO_20261124.md#ctx-041-f4-editor-20261129); 2 source-теста добавлены, не запускались. Бронь снята.

- 29.11.2026 — CTX-009.03 PARTIAL: проверка принадлежности родительских связей и ID, 8 новых тестовых случаев (не запускались). [Evidence](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00903-snapshot-ownership-20261129). Бронь снята.

- 29.11.2026 — ARCH-SIZE-07.01 / PERF-050.02 PARTIAL: единое чтение ID/количества этапа, отказ при дубле; 4 теста добавлены (не запускались). [Evidence](docs/ARCHITECTURE_SIZE_TODO_20261126.md#stage-row-lookup-20261129). Бронь снята.

- 29.11.2026 — CTX-009.03 PARTIAL: защита снимка корзины от потери данных и неявного округления, 10 новых тестовых случаев (не запускались). [Evidence](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00903-snapshot-payload-20261129). Бронь снята.

- 29.11.2026 — ARCH-SIZE-07.01 / PERF-050.02 PARTIAL: независимый расчёт распределения этапов, одинаковый отказ при дубле исходной позиции, 4 теста добавлены (не запускались). [Evidence](docs/ARCHITECTURE_SIZE_TODO_20261126.md#stage-distribution-projection-20261129). Бронь снята.

- 29.11.2026 — PERF-050.03 PARTIAL: PR #23 merged, KS movement projection plus read-only independent Pilot parity test; [report](docs/PERF_05003_KS_MOVEMENT_20261129.md). Бронь снята, сборка/SQL не запускались.

- 29.11.2026 — CTX-009.03 PARTIAL: восстановление без потери ссылок, 6 новых тестовых случаев (не запускались). [Evidence](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00903-restore-fk-20261129). Бронь снята.

- 29.11.2026 — PERF-053.04 PARTIAL: new offline adapter converts write, readback and retention evidence; 6/6 Python tests PASS, actual SQL/WPF not run; [evidence](docs/PERFORMANCE_TODO_20261124.md#perf-05304-write-retention-matrix-20261129). Бронь снята.

- 29.11.2026 — CTX-008.05 PARTIAL: [PR #20, auxiliary receipts and restore guards](docs/CTX_008_05_AUXILIARY_RECEIPTS_20261129.md), merged 057cc7e; source/SQL checks authored, not run; UI/role/backup inventory open. Shared queues reconciled after merge due to concurrent edits. Бронь снята.

- 29.11.2026 — CTX-022.01 PARTIAL: интегрирован патч сохранения ID динамических столбцов, WPF regression added (not run). [Evidence](docs/CONTEXT_MENU_TODO_20261124.md#ctx-022-dynamic-identity-20261129). Бронь снята.

- 29.11.2026 — PERF-053.03 PARTIAL: PR #19 merged, exact hardened source/test blob hashes verified in main; [report](docs/PERF_05303_PYTHON_BASELINE_20261129.md). Бронь снята, GUI/parity pending.

- 29.11.2026 — PERF-053.02 PARTIAL: интеграция PR #13, startup checkpoints and offline matrix adapter; 4 offline tests added, not run. [Evidence](docs/PERF_05302_WPF_STARTUP_20261129.md). Бронь снята.

29.11.2026 — DEMO-08.01 / OFFICE-UPDATE-01.01 PARTIAL: source and tests from PR #11 reconciled against fresh main; seal before smoke and recheck after, seed redirect/executable checks, office profile and working-directory guard. 12 authored cases not run; original v1.11.0 smoke and real Windows restart/SQL pending. No DB or release change. [Evidence](docs/DEMO_MODE_TODO_20261128.md#launcher-seal-20261129).

29.11.2026 ChatGPT/main — SPACE-19 CODE READY (+1), 219 equal-value spacing substitutions in 39 C# files, 61 additional Thickness roles, exact diff and key checks passed statically. Design 249/253 CODE READY, 2 PARTIAL, 2 BLOCKED. Current .NET/xUnit/GUI/DPI not run; computed geometry, print, DB, SQL, finance unchanged. [Report](docs/DESIGN_PASS_20261129_DYNAMIC_SPACING_CLOSURE.md).

- 29.11.2026 — CTX-009.03 PARTIAL: защита снимков корзины от неоднозначных имён полей и некорректного флага остатка; 11 offline test cases added, not run. [Evidence](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00903-snapshot-20261129). Бронь снята.

- 29.11.2026 — PERF-053.04/056.01 PARTIAL: raw 30+warmup SaveCell with independent readback/journal verification, WPF rapid A/B/C exact identity + revision, 3 source tests added (not run); [evidence](docs/PERFORMANCE_TODO_20261124.md#perf-05304-05601-write-retention-20261129). Бронь снята.

29.11.2026 ChatGPT/main — SPACE-15 and SPACE-18 CODE READY (+2); SPACE-19 partial: 88 equal-value spacing replacements across 8 C# files, shared layout metrics. Actual-monitor window policy in 29 XAML windows, shared dynamic chrome and bounded People/SystemCopy forms, main maximize untouched. Source and WPF regressions authored; current build/tests/DPI not executed. Design 248/253 CODE READY, 3 PARTIAL, 2 BLOCKED. No SQL, DB, finances, schema or release changes. [Report](docs/DESIGN_PASS_20261129_MONITOR_SPACING.md).

- 29.11.2026 — PERF-044.01/.02 PARTIAL: integrated prepared column fit patch; 2 source tests added, not run. [Evidence](docs/PERFORMANCE_TODO_20261124.md#perf-044-column-fit-20261129). Бронь снята.

- 29.11.2026 — PERF-050.02 PARTIAL: batch materials and stage link reads; identical five SELECTs verified, 10 static checks, 2 tests added (not run). [Evidence](docs/PERFORMANCE_TODO_20261124.md). Бронь снята.

# Текущая работа GMC-Смета — 28.11.2026

- 29.11.2026 — CTX-008.04 PARTIAL: PR37 integrated; 15 procurement and 9 shipment mutation call sites enumerated; quantity editor retains original row/shipment/revision; procurement details respect read-only state. Two source tests authored, not run. [Evidence](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00804-route-inventory-20261129). Бронь снята.

- 29.11.2026 — CTX-008.04 PARTIAL: PR30 source/test integrated; procurement inline editor retains exact row/column and original revision/generation; deferred commit guarded; automatic stage uses original snapshot. Three source cases authored, not run. [Evidence](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00804-inline-edit-scope-20261129). Бронь снята.

- 29.11.2026 — CTX-008.04 PARTIAL: shipment read snapshot carries write availability (active object, approved pilot, READ_WRITE); write controls and command fence honor it, read/export remains available. Four source test cases added, not run. [Evidence](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00804-shipment-write-access-20261129). Бронь снята.

- 29.11.2026 — CTX-008.04 PARTIAL: PR26 SQL source/test integrated; duplicate procurement targets/storage refused; reuse of fixed shipment validates complete ledger; direct-to-site insert supplies required fields. Four tests authored, not run. [Evidence](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00804-procurement-write-integrity-20261129). Бронь снята.

- 29.11.2026 — CTX-046.02 PARTIAL: six more dialogs hardened; 7 source regression cases added (not run). [Evidence](docs/CONTEXT_MENU_TODO_20261124.md). Бронь снята.

- 29.11.2026 — CTX-008.04 PARTIAL: integrated PR22 source/test; five additional SQL shipment mutations check expected object in Serializable transaction, six WPF call sites supply it. 13 source cases not run. [Evidence](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00804-shipment-object-scope-20261129). Бронь снята.

- 29.11.2026 — CTX-046.02 PARTIAL: five stage/transfer dialogs hardened; failed system-money grid commit guarded; 6 source cases added (not run). [Evidence](docs/CONTEXT_MENU_TODO_20261124.md). Бронь снята.

- 29.11.2026 — CTX-008.04 PARTIAL: shipment success waits for published full readback, hidden tab cannot initiate/confirm write; supplier request status updates constrained to original eligible IDs. 4 source tests added, not run. [Evidence](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00804-shipment-readback-20261129). Бронь снята.

- 29.11.2026 — CTX-046.02 PARTIAL: integrated eight KS/metal dialogs; 6 source test cases added (not run). [Evidence](docs/CONTEXT_MENU_TODO_20261124.md). Бронь снята.

- 29.11.2026 — CTX-008.04 PARTIAL: five structural procurement writes require published SQL readback before success (create/edit/delete extra, DS, Excel import); 6 source cases authored, not run. [Evidence](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00804-structural-readback-20261129). Бронь снята.

- 29.11.2026 — CTX-046.02 PARTIAL: integrated four procurement dialogs requiring explicit confirmation; initial focus and tab order corrected; 5 source test cases added (not run). [Evidence](docs/CONTEXT_MENU_TODO_20261124.md). Бронь снята.

- 29.11.2026 — PERF-053.04/056.01 PARTIAL: validated raw monotonic evidence and opt-in cancellation recovery diagnostic; 12 xUnit cases added, not run; [evidence](docs/PERFORMANCE_TODO_20261124.md#perf-05304-05601-cancellation-evidence-20261129). Бронь снята.

- 29.11.2026 — CTX-008.03 PARTIAL: archive/rest guards in KS writers, exact overrun confirmation, expected contract for formula/properties. 8 source cases added, not run. [Evidence](docs/CONTEXT_MENU_TODO_20261124.md). Бронь снята.

- 29.11.2026 — PERF-050.01 PARTIAL: integrated prepared legal-card schema/company duplicate-read patch; 12 prior static checks, 2 source tests (not run). [Evidence](docs/PERFORMANCE_TODO_20261124.md). Бронь снята.

- 29.11.2026 — PERF-047.02 CODE READY: завершены picker/manager, организации/теги, допуски; сохранённый логотип worker preview, немедленный сброс устаревшей страницы. [Evidence](docs/PERFORMANCE_TODO_20261124.md#perf-04702-final-20261129). PERF-047 CODE READY, приёмка .08 остаётся. Тесты не запускались, бронь снята.

- 29.11.2026 — CTX-008.04/CTX-009.03 PARTIAL: подтверждение возврата, scope/date и запрет неизвестного движения; обязательная публикация readback после COMMIT. 3 source tests added, not run. [Evidence](docs/CONTEXT_MENU_TODO_20261124.md). Бронь снята.

- 29.11.2026 — PERF-056.01 PARTIAL: registered read-only SQL timeout and private loopback pre-login stall/reset probes, fresh revision readback; one source test added, not run. [Evidence](docs/PERFORMANCE_TODO_20261124.md#perf-05601-faults-20261129). Бронь снята; WPF/offline coverage remains.

- 29.11.2026 — PERF-047.02 PARTIAL: история цен по ревизии страницы, отмена обычного чтения организаций/тегов, защищённый readback; source tests updated, not run. [Evidence](docs/PERFORMANCE_TODO_20261124.md). Бронь снята.

- 29.11.2026 — CTX-009.02 CODE READY: подтверждение удаления вне сметы, повторная сверка выбранных строк и договора, SQL guard архив/остаток, предупреждение этапов; 3 source tests added, not run. [Evidence](docs/CONTEXT_MENU_TODO_20261124.md). Бронь снята.

- 29.11.2026 — PERF-050.01 PARTIAL: combine totals metadata/stage check and reuse act tag rules; 12 static checks, 3 xUnit tests added (not run). [Evidence](docs/PERFORMANCE_TODO_20261124.md). Бронь снята.

- 29.11.2026 — CTX-009.03 PARTIAL: восстановление вложенных строк по графу родителей, отказ при цикле, точные decimal без double, корректное описание хранения. 8 test cases added, not run; [Evidence](docs/CONTEXT_MENU_TODO_20261124.md). Бронь снята.

- 29.11.2026 — PERF-053.01 CODE READY: raw monotonic SQL timings, explicit direct timeout and connection timeout metadata; six test cases added, not run. [Evidence](docs/PERFORMANCE_TODO_20261124.md#perf-05301-monotonic-20261129). Parent PARTIAL, reservation released.

- 29.11.2026 — PERF-047.07 CODE READY: перенесён подготовленный патч, отменяемые поиск/этапы/Excel preview, ручное сопоставление и отчёт на worker. [Evidence](docs/PERFORMANCE_TODO_20261124.md). Тесты не запускались, бронь снята.
- 29.11.2026 — PERF-047.04 CODE READY: atomic VOR workbook/rows/history, transactional KS revision fence, cancellable preview; 3 policy tests added, not run. [Evidence](docs/PERFORMANCE_TODO_20261124.md#perf-pto-atomic-20261129). Reservation released.

- 29.11.2026 — ARCH-SIZE-01.01/.02 PARTIAL: pinned tree, 1042 candidates, 30 files counted, family map. Full clone unavailable; [evidence](docs/ARCH_SIZE_PINNED_SAMPLE_20261129.md). Бронь снята.

- 29.11.2026 — DEMO-01.01 CODE READY / DEMO-05.01 PARTIAL: изоляция до WPF/trace, отказ прямого тестового EXE без аргументов, безопасные пути настроек. 3 test methods added, not run; [Evidence](docs/DEMO_MODE_TODO_20261128.md). Бронь снята.

- 29.11.2026 — DEMO-02.01 PARTIAL: generator preflight + metal and catalog price fixture, 2 tests added (not run), Python main a76b032a. [Evidence](docs/DEMO_MODE_TODO_20261128.md). Бронь снята.

- 29.11.2026 — PERF-047.02 PARTIAL: единый согласованный снимок допуска, отказ без ревизии, ограниченные повторы; source/unit tests added, not run. [Evidence](docs/PERFORMANCE_TODO_20261124.md). Бронь снята.

- 29.11.2026 — CTX-046.02 PARTIAL: integrated saved archive year, estimate discount, transport and signed PDF keyboard patch; 4 source tests added (not run). [Evidence](docs/CONTEXT_MENU_TODO_20261124.md). Бронь снята.

- 29.11.2026 — PERF-044.02 PARTIAL: integrated prepared summary header geometry and width invalidation patch; 12 prior static checks, 3 source test cases (not run). [Evidence](docs/PERFORMANCE_TODO_20261124.md). Бронь снята.

- 29.11.2026 — PERF-047.02 PARTIAL: поиск людей и авто без повторной склейки строк, точный ID истории после экспорта, отказ без ревизии; source tests added, not run. [Evidence](docs/PERFORMANCE_TODO_20261124.md). Бронь снята.

- 29.11.2026 — PERF-047.04 PARTIAL: certificate cancellation/write-refresh fence, exact history clicks, same private XLSX preview/archive; existing two-step VOR save remains. [Evidence](docs/PERFORMANCE_TODO_20261124.md#perf-pto-finish-20261129). Tests not run, reservation released.

- 29.11.2026 — DEMO-08.01 / OFFICE-UPDATE-01.01 PARTIAL: проверка каталогов и полного seal тестового пакета, ярлык после успешного redirect; 2 regression cases added + 1 extended, not run. [Evidence](docs/DEMO_MODE_TODO_20261128.md). 0 CODE READY/DONE; бронь снята.

- 29.11.2026 — PERF-050.04 CODE READY: каталог — сначала страница, затем цены/использования; совместимые API организаций/тегов проверяют ревизию, обоснован отказ от общего кэша. 3 test cases added, not run; [Evidence](docs/PERFORMANCE_TODO_20261124.md). Бронь снята.

- 29.11.2026 — CTX-044.01 PARTIAL: убрано чтение JSON режима ПТО при открытии меню документа, проверка при выполнении сохранена. Один source test добавлен, не запускался. [Доказательства](docs/CONTEXT_MENU_TODO_20261124.md). Бронь снята.

- 29.11.2026 — PERF-047.02 PARTIAL: пакетная публикация страницы справочника и импорт логотипа в фоне; source tests added, not run. [Evidence](docs/PERFORMANCE_TODO_20261124.md). Бронь снята.

- 29.11.2026 — CTX-046.02 PARTIAL: safe keyboard routes in Prompt/Help/SectionPicker, 3 source tests added (not run); remaining inventory and Windows checks open. [Evidence](docs/CONTEXT_MENU_TODO_20261124.md). Бронь снята.

- 29.11.2026 — PERF-044.01 PARTIAL: single allocation for compact name, frozen KS/menu brushes, bounded indent cache; 5000 JS model cases, 9 static checks, 4 xUnit methods not run. [Evidence](docs/PERFORMANCE_TODO_20261124.md). Бронь снята.

- 29.11.2026 — CTX-027.01/.02 PARTIAL: точная область наценки, повторная проверка после диалога, снимок Excel до диалога сохранения; 4 source tests added, not run. [Evidence](docs/CONTEXT_MENU_TODO_20261124.md). 0 CODE READY/DONE; бронь снята.

- 29.11.2026 — CTX-022.02 CODE READY: общая таблица при повторной загрузке применяет актуальный профиль, независимые сбросы сохранены; .01 PARTIAL — исправлен недопустимый ключ agreement.sources. 12 key cases + 1 source test добавлены, не запускались. [Доказательства](docs/CONTEXT_MENU_TODO_20261124.md). Бронь снята.

- 29.11.2026 — PERF-047.04 PARTIAL: cancellation initial passport list/catalogue, exact PDF click, scoped PTO SQL; tests not run, [evidence](docs/PERFORMANCE_TODO_20261124.md#perf-pto-read-20261129), reservation released.

- 29.11.2026 — PERF-047.05 CODE READY: cancellable metal snapshots/register and save-refresh fence; 15 static checks, 2 source tests added (not run). [Evidence](docs/PERFORMANCE_TODO_20261124.md). Бронь снята.

- 29.11.2026 — DEMO-08.01 / OFFICE-UPDATE-01.01 PARTIAL: восстановление тестового указателя, контроль seal и защита пути рабочего лаунчера; 2 regression cases added, not run. [Evidence](docs/DEMO_MODE_TODO_20261128.md). 0 CODE READY/DONE; бронь снята.

- 29.11.2026 — AGR: карта модели AGR-01.01 CODE READY (аналитика), явный выбор при нескольких карточках и запрет неполного/подписанного переноса; 3 PARTIAL, AGR-08.02 UNVERIFIED. [Доказательства](docs/AGREEMENT_ANNEX_TODO_20261127.md#agr-map-transfer-20261129). Windows/SQL не запускались, бронь снята.
- 29.11.2026 — PERF-047.05 PARTIAL: cancellation/fence for warehouse journal, reject empty snapshot revision; 11 static checks, 2 source tests added (not run). [Evidence](docs/PERFORMANCE_TODO_20261124.md). Бронь снята.

- 29.11.2026 — PERF-047.03 CODE READY: приказы — согласованный снимок и файловые операции на worker; письма — отмена SQL connect и точный double-click. [Evidence](docs/PERFORMANCE_TODO_20261124.md). Тесты не запускались, бронь снята.
- 29.11.2026 — приёмка BUG-F29/F30/F51: 3 новых регрессионных сценария, не запускались. BUG-F11/F12 оставлены zcode-sess-bugf125; параллельный агент устранил merge-конфликты, повторно проверены уникальные ID. [Отчёт](docs/ACCEPTANCE_PROCUREMENT_SHIPMENT_20261129.md).

- 29.11.2026 — CTX-009.01/.04 PARTIAL: явное подтверждение удаления, фокус отмены и предупреждение полного выделения; 4 source-test cases добавлены, не запущены. [Evidence](docs/CONTEXT_MENU_TODO_20261124.md). 0 CODE READY/DONE; бронь снята.

- 29.11.2026 — CTX-041.01–03 PARTIAL: integrated prepared keyboard patch; 9 prior static checks, 3 source tests added (not run). [Подробности](docs/CONTEXT_MENU_TODO_20261124.md).

- 29.11.2026 — PERF-042.01/.02 PARTIAL: явные флаги Recycling/content scroll для трёх дополнительных таблиц, 3 source-проверки добавлены, не запускались. Полный инвентарь и Windows-приёмка остаются. [Доказательства](docs/PERFORMANCE_TODO_20261124.md). Бронь снята.

- 29.11.2026 — AGR-07/08: защита от неполной исторической группы КС, изоляция печатных реквизитов и ID в поиске; AGR-08.01 CODE READY, 4 PARTIAL, 0 DONE. [Доказательства](docs/AGREEMENT_ANNEX_TODO_20261127.md#agr-financial-scope-20261129). Windows/SQL не запускались, бронь снята.

- 29.11.2026 — PERF-047.01 CODE READY: история читает заголовок и строки одним соединением с контролем ревизии, старый API сохранён. [Evidence](docs/PERFORMANCE_TODO_20261124.md). Тесты не запускались, бронь снята.
- 29.11.2026 — PERF-047.06 CODE READY: attachment selection cancellation and off-dispatcher comparison publication; .01 PARTIAL (history snapshot SQL fence pending). [Evidence](docs/PERFORMANCE_TODO_20261124.md). Tests not run, reservations released.
- 29.11.2026 — AGR-05.01–03 CODE READY: явная серверная привязка, проверка ДС и пакетный импорт; AGR-06.01 ранее реализован, AGR-07.02 PARTIAL. 3 новых CODE READY, 0 DONE, Windows/SQL не запускались. [Доказательства](docs/AGREEMENT_ANNEX_TODO_20261127.md#agr-server-scope-20261129). Бронь снята.

- 29.11.2026 — CTX-047.01–03/048.03 PARTIAL: file inventory and candidate coverage gate; 9 isolated assertions passed, full scan and mapping pending. Correction: preceding CTX-048.01 test count lacks execution evidence. [Подробности](docs/CONTEXT_MENU_TODO_20261124.md).

- 29.11.2026 — CTX-048.01 CODE READY: усилен валидатор реестра меню, вывод точных исходных ссылок; тесты добавлены, выполнение не подтверждено. CTX-048 остаётся PARTIAL. [Подробности](docs/CONTEXT_MENU_TODO_20261124.md).

**Начать с [рабочей очереди](docs/EXECUTION_TODO_20261128.md) или [приёмки старых CODE READY](docs/ACCEPTANCE_TODO.md), сверить обе очереди, забронировать ID и подтвердить коммит в main.** Не читать весь исторический журнал для выбора задач.

- 29.11.2026 — CTX-034.01 CODE READY: исправлена гонка открытия КП этапа/остатка, проверена точная принадлежность и ревизия до навигации; два source-теста не запускались. CTX-034.02 BLOCKED: удаление computed rest требует согласованного правила, SQL-защита сохранена. [Доказательства](docs/CONTEXT_MENU_TODO_20261124.md); родитель PARTIAL, Pilot остаётся.

- 29.11.2026 — AGR-04/05: изоляция реквизитов и точный readback карточки, явный выбор legal target; 2 дочерних CODE READY, 3 PARTIAL, 0 DONE. [Доказательства](docs/AGREEMENT_ANNEX_TODO_20261127.md#agr-card-scope-20261129). Сборка/SQL не запускались, бронь снята.
- 29.11.2026 — CTX-009.04 PARTIAL: 7 consequential confirmation defaults corrected (Excel/PTO/metal/replace/archive), seven source-test cases added, not run; dynamic inventory and WPF/Pilot pending. [Evidence](docs/CONTEXT_MENU_TODO_20261124.md). Бронь снята, родитель PARTIAL.
- 29.11.2026 — CTX-014.01 CODE READY: эксклюзивная индикация сохранённого масштаба шрифта, привязка команды к собственному подменю, два новых source-теста (не запускались). Родитель PARTIAL; фактическая Windows-приёмка и дизайн остаются. [Подробности](docs/CONTEXT_MENU_TODO_20261124.md).

- 29.11.2026 — приёмка perfacc-A (zcode-sess-perfacc, бронь c8392843): модуль PERFORMANCE, 30 CODE READY родителей (+051/052 расширением) → **19 DONE**, 14 остались CODE READY с уточнённым остатком (живые WPF-сценарии/DPI/launcher); найдены и исправлены 4 дефекта харнессов (SET LANGUAGE us_english для IO/TIME + source-тест, spec_revisions в E2E-фикстуре v28, DispatcherSynchronizationContext для retention-режима, PS 5.1 binder в Invoke-LocalAcceptance). Сборка 0 ошибок, тесты 3110/3110, E2E 40/0/6, RemoteSqlBench 100 прогонов на двух синтетических наборах (300–25000 строк), layout/retention замеры, живой smoke 860/782 мс. Рабочие БД не затронуты. [Отчёт](docs/ACCEPTANCE_PERF_20261129.md), [реестр](docs/CODE_READY_ACCEPTANCE_20261129.md).
- 29.11.2026 — создана отдельная [очередь приёмки](docs/ACCEPTANCE_TODO.md): 380 старых CODE READY, 0 броней; взаимный контроль с EXECUTION_TODO, код/БД/релиз не менялись.
- 29.11.2026 — приёмка BUG-F01..F25 (zcode-sess-bugf125): **25/25 DONE** живыми проверками — build 0 ошибок, xUnit 3160/3162 (2 падения — чужой scope), Pilot E2E 41 PASS/0 FAIL, App.Checks SQL-режим exit 0 на демо-БД read-only; найден и исправлен реальный дефект SetProc (UPDATE при открытом reader, MARS off) + пробелы фикстуры E2E; брони сняты. [Отчёт](docs/ACCEPTANCE_BUGF01_F25_20261129.md).
- 29.11.2026 — приёмка BUG-F52/F53/F58: новая read-only SQL-сверка в App.Checks, 3 CODE READY сохранены, 0 DONE, Windows/SQL не запускались. [Отчёт](docs/ACCEPTANCE_PEOPLE_SQL_20261129.md).
- 29.11.2026 — обнаружен параллельный реестр perfacc-A; 30 броней zcode-sess-perfacc перенесены в ACCEPTANCE_TODO без смены владельца. Старый файл оставлен как [план](docs/CODE_READY_ACCEPTANCE_20261129.md), не источник занятости. Приёмку и статусы MASTER не изменяли; проверить совместимость SQL/GUI/benchmark ресурсов с активными PERF-007/014 A перед запуском.
- 29.11.2026 — приёмка BUG-F55/F56/F57: подготовлено сохранение девяти специальных golden ВОР для Excel и четыре отказных xUnit-сценария (lock/cancel), 3 CODE READY сохранены, 0 DONE, Windows/Excel не запускались. [Отчёт](docs/ACCEPTANCE_VOR_EXPORT_20261129.md).
- 29.11.2026 — приёмка BUG-F37/F39/F41/F43/F44/F45/F46: 6 новых xUnit-сценариев настроек, 6 P0 сверены статически и подготовлены конкретные сценарии отказа COMMIT/файлов; 0 DONE, Windows/SQL не запускались. [Отчёт](docs/ACCEPTANCE_FILE_RECOVERY_20261129.md).
- Основной реестр: [MASTER_TODO](docs/MASTER_TODO.md), на момент реорганизации 380/418 CODE READY, 36 PARTIAL, 2 BLOCKED. Дочерние статусы и занятость — в рабочей очереди; не суммировать.
- Приоритет: [перенос Python](docs/PYTHON_0664_TO_0679_PARITY.md), [SQL/релиз](docs/SQL_MIGRATION_RELEASE_TODO.md), [договоры/приложения](docs/AGREEMENT_ANNEX_TODO_20261127.md). Схема 32 применена по отдельному разрешению; релиз не подтверждён данным проходом.
- Последний функциональный блок BUG-F54: **DONE** (28.11 scalar-проход + повторная приёмка маршрутов, см. ниже), ранее — [коммит 7a222c2](https://github.com/xBonkx/CsharpGMC/commit/7a222c2790d3781abe67a9f361a993b51dd5fc77).
- Последний дизайн: GRID-19/SUM-VIS-01 CODE READY, QA-09/19 BLOCKED на Windows captures, 246/253 CODE READY. [Отчёт](docs/DESIGN_PASS_20261128_WIDTHS_SUMMARY_CLOSURE.md).
- 28–29.11.2026 — дизайн-проход закрытия D-вопросов (zcode-sess-design, бронь d8a63aad): все 9 D-строк очереди закрыты и удалены — GRID-28.01-02 (инвентарь ~70 DataGrid, семантика cell/row + исключения, пакетные команды FullRow сохранены), HOME-03.01 (UiH1Size 24 DIP/700/wrap; tracking −0.3px — документированное ограничение), SPACE-15.01-02 (caps WorkArea 16 окнам, ConfirmDeleteDialog SizeToContent), SPACE-18.01-02 (пересечений с App.xaml нет, 3 мёртвых стиля удалены), SPACE-19.01-02 (LayoutDialogMargin, инвентарь 850 margin + ~200 .cs Thickness read-only). Только XAML (19 файлов, коммит 0174fa25, +22/−186); dotnet build 0 ошибок; xUnit/DPI/кадры не запускались (изменений .cs/БД нет). Родители GRID-28/HOME-03/SPACE-15/18/19 остаются PARTIAL: A-приёмки + код-запросы в DESIGN_NOTES. [Отчёт](docs/DESIGN_PASS_20261129_SEMANTICS_CLOSURE.md).
- 29.11.2026 — дизайн-проход 2 (zcode-sess-design, бронь 508b323c): CTX-036/038/039/040/042/046.01 и AGR-02.01 закрыты **сверкой ранее реализованного** с file:line-доказательствами (MenuPopupChrome/разделители/danger/SidebarMenuHeader/CenterOwner/терминология) — без правок XAML, код не менялся. ARCH-SIZE-03.04/06.01 — BLOCKED для дизайн-линии: source-тесты требуют ресурсы на месте в EstimateView.xaml/App.xaml, сплит возможен только координированно с обновлением тестов (запрос в DESIGN_NOTES). Иконные CTX-037/014 не брались: нет локального Python-эталона (рекомендация: клонировать xBonkx/gmcsmeta). Новых реализаций 0 — недостачу по минимуму-5 указал прямо; дизайн-раздел очереди исчерпан (осталось 7 D: 2 BLOCKED, иконные и реестровые ждут эталон/реестр). [Отчёт](docs/DESIGN_PASS_20261129_CTX_MENUS_DIALOGS.md).
- 28.11.2026 — реорганизация документации и кооперативная бронь задач; код, БД, релиз и статусы задач не изменены. [Правила](AGENTS.md), [карта](docs/README.md).

- 28.11.2026 — DEMO-08.01 PARTIAL: добавлен журнал тестового автообновления и диагностика smoke-кода 1. [Подробности](docs/DEMO_MODE_TODO_20261128.md#demo-08--автообновление-c-test). Исходный отказ v1.11.0 не воспроизведён; сборка, релиз и БД не менялись.

- 28.11.2026 — T-проход (zcode-sess-fd0f): build 0 ошибок, **3059/3059** тестов (было 3022/3057 — отремонтированы 35 source-паттерн регрессий: 33 устаревших теста + 2 дефекта, вкл. Opacity-затемнение в EstimateSummaryPanel.xaml), офлайн App.Checks зелёные после правок харнесса, штатный smoke продакшн-EXE exit 0, валидаторы local-qa 24/24. AGR-11.01 и BUG-F54.06 закрыты и удалены из очереди; CTX-049.01/DEMO-07.01/PERF-053.05 — PARTIAL. [Подробности](docs/T_TEST_PASS_20261128.md).

- 28.11.2026 — scalar-проход (zcode-sess-f54x): **BUG-F54 → DONE**; строки BUG-F54.01–05/07 и CTX-049.01 закрыты и удалены из очереди. Все scalar ExecuteScalar строго (NULL не →0: applock/OUTPUT/COUNT/CASE), reader-инвентарь закрыт по схеме демо-БД, границы Int32 проверяемые (RequireInt32). Build 0 ошибок, **3096/3096** тестов (+37), SQL Pilot живьём: SQL-режим App.Checks exit 0 (2504 строк, фильтр, 1366/1920, smoke OK) + вечером — повторная полная приёмка всех шести маршрутов (справочники/ПТО/паспорта/металл/Excel непустыми данными через штатные API, корзина/undo чтением; каждый с отказ-гвардом, rev демо-БД не изменился). Корень гонки SQL-харнесса — отсутствие DispatcherSynchronizationContext без Application.Run (правка в тестовом харнессе, продакшн не менялся). [Отчёт](docs/BUG_F54_SCALAR_PASS_20261128.md).

- 29.11.2026 — PERF-проход (zcode-sess-perf714): **PERF-007.01–03 и PERF-014.01–03 → CODE READY**. Инвентарь: лишних чтений старта/карточек нет (доказано + независимые DTO-сверки); post-write навигация переведена с синхронного UI-чтения на worker с revision fence; sparse readback после ячеечных правок — whitelist=поля SaveCell, авторитетные итоги, равенство полному reload доказано тестом, 33 структурных маршрута → fallback. Build 0 ошибок, **3109/3109** (+13), App.Checks offline exit 0, SQL-режим exit 0 (2504 строки ×2 DPI, smoke OK), демо-БД только чтение. Попутно исправлена чужая регрессия `0174fa25` (13 удалённых живых стилей EstimateView → XamlParseException открытия сметы + 7 тестов) — коммит 6b58f891. A-приёмки .04 (часть 3) — **PARTIAL с точной недостачей**: live cold/warm старт и фазы (два клиента параллельно exit 0, rev демо неизменен), live sparse/full на изолированной копии демо — 2504 строки sparse 5.4 мс vs full 16.7 мс (p50), равенство итогов на живом SQL Server; недостача прямо: 10/50/200 документов и 10к/25к строк в демо нет (генерация — DEMO-02.01/отдельное разрешение). Родители PERF-007/PERF-014 — PARTIAL. [Отчёт](docs/PERF_007_014_SPARSE_PASS_20261129.md).

- 29.11.2026 — chat-demo-1444: DEMO-05.02 CODE READY, DEMO-08.01 PARTIAL; исправлены seed fallback и проверка metadata до smoke; 9 xUnit случаев добавлены, не запускались. Остальные три брони освобождены без повышения. [Отчёт](docs/DEMO_MODE_TODO_20261128.md).

- 29.11.2026 — chat-demo-next-1449: DEMO-01.01/05.01/08.01 PARTIAL; усилены guard ошибочных параметров, запрет failover, изоляция локального профиля и окружения child. 6 xUnit случаев добавлены, не запускались; новые CODE READY/DONE отсутствуют. [Доказательства](docs/DEMO_MODE_TODO_20261128.md).

- 29.11.2026 — chat-legacy-1455: DEMO-06.01–03 PARTIAL, CLI totals/estimate/check теперь SQL-only, явная тестовая база и revision fence. Legacy fixture/dependency не удалены до полной замены. 3 source-теста добавлены, не запускались. [Доказательства](docs/DEMO_MODE_TODO_20261128.md).

- 29.11.2026 — ARCH-SIZE-05.01 CODE READY, .02 PARTIAL: material financial projection and edit planning extracted, 15 xUnit cases not run. [Evidence](docs/ARCHITECTURE_SIZE_TODO_20261126.md).

- 29.11.2026 — ARCH-SIZE-05.02 CODE READY: bulk/write/readback receipt + modal guards, 22 unrun tests; both materials implementation packages CODE READY. [Evidence](docs/ARCHITECTURE_SIZE_TODO_20261126.md).

- 29.11.2026 — ARCH-SIZE-02.01–03 CODE READY: independent KS close planning and original snapshot/command/export fences, 14 unrun tests. [Evidence](docs/ARCHITECTURE_SIZE_TODO_20261126.md).

- 29.11.2026 — ARCH-SIZE-04.01 CODE READY, .02 PARTIAL: independent routing and stale navigation/cache guards; 21 unrun tests. [Evidence](docs/ARCHITECTURE_SIZE_TODO_20261126.md).

- 29.11.2026 — ARCH-SIZE-04.02 CODE READY: startup ownership and late navigation command fences, 12 unrun tests; both MainWindow implementation packages CODE READY. [Evidence](docs/ARCHITECTURE_SIZE_TODO_20261126.md).

- 29.11.2026 — ARCH-SIZE-03.01–03 PARTIAL: cell commit guard, close and attach policies, 30 unrun tests. [Evidence](docs/ARCHITECTURE_SIZE_TODO_20261126.md).

## История до реорганизации

[Полный CURRENT_TASK до сокращения](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md) — неизменённый снимок со всеми отчётами, результатами и доказательствами. Локально: `git show c00f4c32d3faea3e9db33a31ca07c0207df3a376:CURRENT_TASK.md`. Старые заголовки ниже сохранены для совместимости ссылок. Новые записи — краткий итог со ссылкой на единственный подробный отчёт; не копировать содержимое профильных TODO.

## 27.11.2026 — самостоятельные договоры, схема 32 применена; релиз не опубликован
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L7)

# 27.11.2026 — правила владельца и текущая работа
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L409)

# 27.11.2026 — живая прокрутка, Windows-проверки main и AGR-10
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L421)

# Текущий чекпоинт — 25.11.2026
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L446)

## 27.11.2026 — AGR-04/10: данные договора отдельно от объекта
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L448)

## 27.11.2026 — GRID: общий вход в редактирование таблиц
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L452)

## 27.11.2026 — GRID-27/QA-15: видимость текста редактора
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L456)

## 27.11.2026 — AGR-02: подписи режима КП/договоров
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L460)

## 27.11.2026 — отложенная инициатива, не смена текущего приоритета
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L464)

## 27.11.2026 — AGR: встроенная страница реквизитов договора
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L470)

## 27.11.2026 — AGR: реквизиты импорта, ДС, копии и конвертация
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L474)

## 27.11.2026 — AGR: редактор, импорт и область КС
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L478)

## 27.11.2026 — AGR: аудит связей и смежные экраны
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L482)

## 27.11.2026 — AGR: реквизиты и создание приложений
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L486)

## 27.11.2026 — AGR: левый сайдбар и представление приложений
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L490)

## 27.11.2026 — договор → приложения и ДС (ТЗ владельца)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L494)

## 27.11.2026 — SQL-синтаксис истории допусков и приказов
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L498)

## 27.11.2026 — вкладка справочника людей и автомобилей
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L502)

## 27.11.2026 — редактирование людей и автомобилей в ячейках
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L506)

## 27.11.2026 — SQL BIT и целочисленные флаги
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L510)

## 27.11.2026 — SQL-типизация общих читателей и писем
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L514)

## 27.11.2026 — редактор писем и предпросмотр ВОР
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L518)

## 27.11.2026 — паспорта: запись, пакетные операции и закрытие
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L522)

## 27.11.2026 — ПТО: комплекты, карточки и шаблоны
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L526)

## 27.11.2026 — сотрудники и допуски: запись, импорт и выгрузка
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L530)

## 27.11.2026 — ПТО: редактор АОСР и выпуск документов
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L534)

## 27.11.2026 — ПТО: библиотека сертификатов и архив
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L538)

## 27.11.2026 — Excel-реестр металла: ленивая загрузка и сохранение
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L542)

## 27.11.2026 — склад металла: остатки, журнал и Excel
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L546)

## 27.11.2026 — производительность распределения этапов
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L550)

## 27.11.2026 — фильтр закупок и геометрия выдачи
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L554)

## 27.11.2026 — исправление переноса строк и кнопок группировки/сортировки
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L558)

## 27.11.2026 — загрузка и архив паспортов вентиляции
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L562)

## 27.11.2026 — отзывчивость архива писем
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L566)

## 27.11.2026 — производительность и жизненный цикл предпросмотра Excel
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L570)

## 27.11.2026 — единая безопасная публикация экспортов КС и договора
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L574)

## 27.11.2026 — нумерация ВОР/ДНС и пакетная выгрузка КС
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L578)

## 27.11.2026 — прокрутка основных таблиц и измерение ширин сводной
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L582)

## 27.11.2026 — числовые ячейки, разворачивание групп и фокус сметы
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L586)

## 27.11.2026 — кэш ячеек и столбцов этапов
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L590)

## 27.11.2026 — группировка сметы и фильтр этапов
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L594)

## 27.11.2026 — поиск и точечное обновление выдачи и закупок
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L598)

## 27.11.2026 — индексы материалов и поиск закупок
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L602)

## 27.11.2026 — история спецификаций и живой Excel металла
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L606)

## 27.11.2026 — безопасное сохранение выгрузок
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L610)

## 27.11.2026 — сводная: фильтры, наценка и Excel
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L614)

## 27.11.2026 — нумерация страниц ВОР
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L618)

## 27.11.2026 — контекстные меню и перенос цен
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L622)

## 27.11.2026 — визуальные роли дерева документов
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L626)

## 27.11.2026 — отображение монтажных цен и ПНР
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L630)

## 27.11.2026 — офлайн визуальная диагностика
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L634)

## 27.11.2026 — шрифты, масштаб и инструменты таблиц
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L638)

## 27.11.2026 — вкладка Итоги КП
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L642)

## 27.11.2026 — главная и карточки документов
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L646)

## 27.11.2026 — адаптивная рабочая область
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L650)

## 27.11.2026 — формат количества в Excel ВОР
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L654)

## 27.11.2026 — вкладки вспомогательных модулей и панели
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L658)

## 27.11.2026 — компактные формы и прокрутка диалогов
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L662)

## 27.11.2026 — поля, выпадающие списки и меню
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L666)

## 27.11.2026 — общие таблицы, шапки и бегунки
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L670)

## 27.11.2026 — состояния кнопок, вкладок и выделения
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L674)

## 27.11.2026 — общая типографика рабочих экранов
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L678)

## 27.11.2026 — общие метрики и отступы рабочих страниц
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L682)

## 27.11.2026 — удаление нижней строки состояния (STATUS-01/02)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L686)

## 27.11.2026 — визуальный паритет допусков и диалогов закупок (WIN-17/32)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L690)

## 27.11.2026 — визуальный паритет основных рабочих экранов (WIN-01–05)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L694)

## 27.11.2026 — визуальный паритет этапов и диалогов сметы (WIN-27–31)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L698)

## 27.11.2026 — визуальный паритет КС-2 / КС-3 (WIN-08–12)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L702)

## 27.11.2026 — визуальный паритет предпросмотров Excel (WIN-22/23)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L708)

## 27.11.2026 — визуальный паритет справочников и поиска (WIN-21/33)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L712)

## 27.11.2026 — визуальный паритет склада и учёта металла (WIN-19/20)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L716)

## 27.11.2026 — визуальный паритет ПТО и ВОР (WIN-13/14)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L720)

## 27.11.2026 — визуальный паритет писем, паспортов и приказов (WIN-15/16/18)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L724)

## 27.11.2026 — визуальный паритет журнала и корзины (WIN-24/25)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L728)

## 27.11.2026 — SQL-область и отмена чтения списка ПТО (PERF-047)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L732)

## 27.11.2026 — загрузка и фильтрация ПТО (PERF-047)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L736)

## 27.11.2026 — фоновая выдача приказов (PERF-047)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L740)

## 27.11.2026 — открытие ранее созданных приказов (PERF-047)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L744)

## 27.11.2026 — начальная загрузка приказов (PERF-047)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L748)

## 27.11.2026 — фоновое обновление сотрудников и допусков (PERF-047)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L752)

## 27.11.2026 — отмена SQL-чтения сотрудников и допусков (PERF-047)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L756)

## 27.11.2026 — начальная загрузка сотрудников и допусков (PERF-047)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L760)

## 27.11.2026 — отмена чтения основного справочника (PERF-047)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L764)

## 27.11.2026 — чтение страниц справочника (PERF-047)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L768)

## 27.11.2026 — открытие сетевых вложений (PERF-047)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L772)

## 27.11.2026 — загрузка вложений (PERF-047)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L776)

## 27.11.2026 — оптимизация алгоритма сравнения (PERF-047)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L780)

## 27.11.2026 — фоновая проекция сравнения (PERF-047)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L784)

## 27.11.2026 — фоновое сравнение документов (PERF-047)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L788)

## 27.11.2026 — фоновая загрузка корзины (PERF-047)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L792)

## 27.11.2026 — фоновая загрузка журнала изменений (PERF-047)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L796)

## 27.11.2026 — значок превышения в таблице выдачи (SHIP-VIS-05)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L800)

## 26.11.2026 — палитра подсистем выдачи (SHIP-VIS-05)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L804)

## 26.11.2026 — группы и подсказки таблицы выдачи (SHIP-VIS-05)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L808)

## 26.11.2026 — единое предупреждение о складском остатке (SHIP-VIS-05)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L812)

## 26.11.2026 — оформление экспорта выдачи (SHIP-VIS-02)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L816)

## 26.11.2026 — таблица и итоги выдачи (SHIP-VIS-05)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L820)

## 26.11.2026 — сегменты фильтров выдачи
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L824)

## 26.11.2026 — карточки ведомостей
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L828)

## 26.11.2026 — динамические шаги выдачи
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L832)

## 26.11.2026 — поиск и панель выдачи
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L836)

## 26.11.2026 — цех и выделение в закупках
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L840)

## 26.11.2026 — история движений закупок
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L844)

## 26.11.2026 — статусы и сроки закупок
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L848)

## 26.11.2026 — геометрия таблицы закупок
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L852)

## 26.11.2026 — фильтры закупок
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L856)

## 26.11.2026 — защищённое сохранение процента СМР
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L860)

## 26.11.2026 — отображение сохранённого процента СМР
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L864)

## 26.11.2026 — подсказки СМР и скидка в итогах
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L868)

## 26.11.2026 — типографика денежных полей и НДС
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L872)

## 26.11.2026 — адаптивная раскладка карточек итогов
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L876)

## 26.11.2026 — геометрия строк и палитра сметы
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L880)

## 26.11.2026 — нижняя кнопка и сворачивание итогов
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L884)

## 26.11.2026 — скругление таблицы сметы
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L888)

## 26.11.2026 — ручная ширина столбцов
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L892)

## 26.11.2026 — заливка 30-alpha подсветки ссылок формул КС-2 (main, база 137bc05)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L896)

## 26.11.2026 — приёмка C# на Windows, срез f75d466
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L912)

## 26.11.2026 — CTX-021/CTX-026, переключение переноса названий (ChatGPT / main, PARTIAL)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L926)

## 26.11.2026 — Релиз v1.0.4 (локальная сборка, GitHub Actions минуты исчерпаны)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L932)

## 25.11.2026 — App.Checks: восстановлена сборка, offline-режим и CI-гейт
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L950)

## MIG-REL-01, ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L956)

## MIG-REL-01, DeepSeek/local acceptance — PARTIAL (25.11.2026)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L965)

## MIG-REL-01, ChatGPT / main — PARTIAL (25.11.2026)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L978)

## 25.11.2026 — локальный запуск v0.1.5 на настольной копии
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L981)

## 25.11.2026 — повторная проверка перед рабочим подключением
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L984)

## 25.11.2026 — этапы, два клиента, КС ДНС и карточки, v0.1.5
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L987)

## 25.11.2026 — рабочий запуск C# на DIMA, v0.1.5
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L994)

## 25.11.2026 — сборка v0.1.6 и развёртывание на других ПК, PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1000)

### Результат публикации v0.1.6 — 25.11.2026
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1004)

### 25.11.2026 — TLS и доступ из офисной сети, v1.0.0
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1008)

### Результат выпуска v1.0.0 — 25.11.2026
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1012)

## 25.11.2026 — проверка копеечного паритета Python/C#, исправление после v1.0.0, не опубликовано
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1015)

## 25.11.2026 — номер сборки в заголовке, подготовка v1.0.1
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1023)

### Результат выпуска v1.0.1 — 25.11.2026
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1026)

## 25.11.2026 — SUM-VIS-01, ChatGPT / main — PARTIAL (только аудит)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1030)

## SUM-VIS-01 — блок 1, ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1034)

## SUM-VIS-01 — блок 2, ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1038)

## SUM-VIS-01 — блок 3, ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1042)

## CTX-022 — блок 15, ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1046)

## SUM-VIS-01 — блок 4, ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1050)

## CTX-022 — блок 16, ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1054)

## SUM-VIS-01 — блок 5, ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1058)

## SUM-VIS-01 — блок 6, ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1062)

## SUM-VIS-01 — блок 7а, ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1066)

## SUM-VIS-01 — блок 7б, ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1070)

## SUM-VIS-01 — блок 8, ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1074)

## SUM-VIS-01 — блок 9, ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1078)

## CTX-020 — ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1081)

## CTX-032 — ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1084)

## STATUS-03 — ChatGPT / fix/status-03-estimate-status — CODE READY
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1087)

## HOME-34/35/36 — ChatGPT / fix/director-footer-navigation — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1090)

## HDR-19 — ChatGPT / fix/hdr-19-compact-estimate-header — CODE READY
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1093)

## CTX-032 — экспорт всех актов — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1096)

## Интеграция PR #2–7
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1101)

## CTX-030 — ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1104)

## CTX-029 — ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1107)

## CTX-012 — ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1110)

## CTX-020/029/032 — точное происхождение SVG — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1113)

## CTX-025 — ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1116)

## CTX-026 — ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1119)

## PERF-023 — ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1122)

## PARITY-IMPORT-01 — ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1125)

## PARITY-REVIT-01 — ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1128)

## CTX-018 — ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1131)

## PARITY-KS-FORMULA-01 — ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1134)

## PERF-022 — ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1137)

## PERF-022 — финансовая справка КС-3 — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1140)

## OFFICE-UPDATE-01 — 26.11.2026, Codex / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1143)

## 26.11.2026 — OFFICE-UPDATE-01 / OFFICE-SQL-01, Codex / main
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1147)

## 26.11.2026 — OFFICE-SQL-01, проверка без PowerShell
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1162)

## 26.11.2026 — ревизия порта, блок скидок и экспорта КП/КС
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1170)

## 26.11.2026 — публикация коммитов порта
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1182)

## 26.11.2026 — ревизия порта, блок импорта КП, ДС и Revit
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1186)

## 26.11.2026 — удаление окна профилей SQL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1197)

## 26.11.2026 — формулы объёмов КС-2: приёмка завершена
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1210)

## 26.11.2026 — PARITY-IMPORT-01, приёмка завершена
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1220)

## 26.11.2026 — PARITY-STAGES-01, SQL-приёмка завершена
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1233)

## 26.11.2026 — PERF-040, ChatGPT / main — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1244)

## 26.11.2026 — PERF-040, WPF snapshot index — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1248)

## 26.11.2026 — PERF-040, visible row presentation — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1252)

## 26.11.2026 — PERF-041, indexed document projection — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1256)

## 26.11.2026 — PERF-030, batched procurement snapshot — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1260)

## 26.11.2026 — PERF-032, procurement counters and view planning — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1264)

## 26.11.2026 — PERF-033, incremental procurement viewport — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1268)

## 26.11.2026 — PERF-017, revision-only estimate tab return — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1272)

## 26.11.2026 — PERF-017, revision-only procurement tab return — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1276)

## 26.11.2026 — PERF-017, revision-only shipments tab return — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1280)

## 26.11.2026 — PERF-017, signed act tab return — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1284)

## 26.11.2026 — контроль размера исходников и архитектуры
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1288)

## 26.11.2026 — PERF-021, indexed KS summary projection — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1292)

## 26.11.2026 — PERF-019, KS formula reference indexing — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1296)

## 26.11.2026 — PERF-019, sparse KS formula highlighting — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1300)

## 26.11.2026 — Сводная по ширине viewport (SUM-VIS-01 / C01, C03, C10, B05)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1304)

## 26.11.2026 — PERF-019, KS row change notifications — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1308)

## 26.11.2026 — PERF-026, embedded cost summary filtering — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1312)

## 26.11.2026 — OFFICE-UPDATE-01: автоматический безопасный перезапуск (PARTIAL)
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1316)

## 26.11.2026 — PERF-026, cost summary search index — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1322)

## 26.11.2026 — PERF-026, unchanged summary grid and sparse restore — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1326)

## 26.11.2026 — PERF-025, batched cost-summary SQL read — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1330)

## 26.11.2026 — PERF-025, shared revision-fenced cost data — PARTIAL
[Историческая запись](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md#L1334)



- 29.11.2026 — DEMO-05.01 PARTIAL: profile reparse guards, private TEMP/TMP, settings/PTO/letters; two tests added, not run. [Evidence](docs/DEMO_MODE_TODO_20261128.md). Бронь снята.

- 29.11 — CTX-041.01/.02/.03 PARTIAL: [keyboard target/repeat guard](docs/CONTEXT_MENU_TODO_20261124.md#ctx-041-repeat-20261129); two source tests not run. Бронь снята.


- 29.11.2026 — DEMO-05.01 PARTIAL: passport PDF paths, PTO/letters backup traversal, restore roots and guarded cleanup; two tests added, not run. [Evidence](docs/DEMO_MODE_TODO_20261128.md). Бронь снята.


- 29.11.2026 — DEMO-05.01 PARTIAL: five local preference/log stores, backup/temporary path guards; two tests added, not run. [Evidence](docs/DEMO_MODE_TODO_20261128.md). Бронь снята.


- 29.11.2026 — DEMO-05.01 PARTIAL: six application files; module preferences, order output/templates, layouts and letter conversion; source-route test added, not run. [Evidence](docs/DEMO_MODE_TODO_20261128.md). Бронь снята.


- 29.11.2026 — DEMO-05.01 PARTIAL: export publication, order files/history; 5 tests added, not run. [Evidence](docs/DEMO_MODE_TODO_20261128.md). Бронь снята.


- 29.11.2026 — DEMO-05.01 PARTIAL: direct PTO XLSX, letter PDF, access XLSX and VOR temporary paths; source regression added/updated, not run. [Evidence](docs/DEMO_MODE_TODO_20261128.md). Бронь снята.


- 29.11.2026 — DEMO-05.01 PARTIAL: local per-contract attachments, archive mutation guards; 2 regression tests added, not run. [Evidence](docs/DEMO_MODE_TODO_20261128.md). Бронь снята.


- 29.11.2026 — DEMO-05.01 PARTIAL: central Windows aliases/hardlinks guard, staged export raw path check, regression tests authored, not run. [Evidence](docs/DEMO_MODE_TODO_20261128.md). Бронь снята.


- 29.11.2026 — DEMO-05.01 PARTIAL: canonical component/drive checks, three Windows regression methods added, not run. [Evidence](docs/DEMO_MODE_TODO_20261128.md). Бронь снята.


- 29.11.2026 — DEMO-05.01 PARTIAL: PR #55 merged ca20041, exact four blobs verified in main; 2 authored tests not run. Shared workspace routes and Windows acceptance open.


- 29.11.2026 — PERF-053.03 CODE READY: [Python/C# comparable evidence](docs/PERF_05303_PYTHON_BASELINE_20261129.md#python-cross-client-code-ready-20261129), PR #60 merged fa8444db; 10/10 offline tests PASS, tested hashes match main. Live Qt/WPF/SQL and actual independent parity not run; parent remains PARTIAL. Бронь снимается в рабочей очереди.

- 29.11.2026 — приёмка CTX r2 (zcode-acc-ctx-r2-20261129, base fc6fc8f0): базис 4039/4039 Release, E2E 48/48, Golden 36/36; живой интерактив (lock+confirm→SQL, гварды locked, price-batch→SQL→undo, indent→SQL, Материалы, «Новый акт», «Ещё» КС) — [отчёт §r2](docs/ACCEPTANCE_CTX_20261129.md); найден дефект silent-write (unlock/удаление строки) → CTX-020 PARTIAL + [CTX-020.01](docs/EXECUTION_TODO_20261128.md); 28 ID CODE READY, 0 DONE; demo: КП-2 locked=True и пустая строка id=2822 в КП-1 не восстанавливаются приложением до исправления.
