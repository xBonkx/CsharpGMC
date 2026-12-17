18.12.2026 — S-01, проход 07:21 Astra 6.2 High: проверенные правки штатных путей факта по счёту, копии юридической карточки, предпросмотра Excel, истории писем и снимка закупок. R33.01 остаётся за тем же исполнителем без нового кода; отсутствие связи с ведомостью по журналу не доказать. 296/296 адресных xUnit; App.Checks Release собран без ошибок (только сборка). Продолжаются те же R26.02, R33.01, R42.03, R45.06, R53.04, R60.24. Осталось 36 основных, 147 подзадач и отдельно 154 сценария приёмки. Новых передач нет, Pilot и рабочая БД не запускались. [Ход работы и точные остатки](docs/S1_REMAINING_STEPS_20261214.md).

18.12.2026 — S-01 R25 (№015) CODE READY, ожидает приёмки: закрыт остаток кода R25.20/R25.21. Ввод нового поставщика для существующих независимых обычных строк и одиночной комплектующей доступен в видах КП и «Одинаковые вместе»: существующий `ReassignByName` и новый `ReassignComponentByName` сохраняют точный parent-proof, scope и собственный inverse; подписанные, юридические, этапные, групповые и смешанные маршруты остаются за прежними ограждениями. Первое назначение одного поставщика нескольким явно выбранным независимым корням без закупки доступно в любом виде Материалов; отображаемые группы, комплектующие и смешанные выборки не расширены. Новых SQL/DDL нет. Сборка `GmcSmeta.slnx` PASS (0 ошибок); 88/88 адресных xUnit. Живой SQL/Pilot-стенд не запускался по указанию владельца 07:08; живой WPF, полный suite и приёмка не выполнялись, статус DONE не заявлен.

18.12.2026 — актуальное указание владельца 07:08: отдельный Pilot-стенд больше не разрабатываем и не запускаем. S-01 доводим для штатной программы. Уже существующий специальный тип не считается подтверждением штатного допуска. Не переключаем рабочую БД, не меняем её права или схему и не выпускаем релиз без отдельного поручения. До готовности реальной совместимости, прав и защит соответствующие ID остаются открытыми.

18.12.2026 — S-01, проход 07:08 Astra 6.2 High: проверенные правки действующих маршрутов площади, движений, копирования договора, Excel, писем и сроков закупки. 250/250 адресных xUnit; App.Checks Release собран без ошибок (только сборка). Продолжаются те же R26.02, R33.01, R42.03, R45.06, R53.04, R60.24. Осталось 36 основных, 147 подзадач и отдельно 154 сценария приёмки. Новых передач нет, Pilot и рабочая БД не запускались. [Ход работы и точные остатки](docs/S1_REMAINING_STEPS_20261214.md).

18.12.2026 — S-01, проход 06:56/07:00 Astra 6.2 High: продолжаются те же R26.02, R33.01, R42.03, R45.06, R53.04, R60.24. В main: узкий опциональный маршрут единицы комплектующей, локальный порядок команд объекта и архива, физический обзор копии и матрица конфликтов закупки. Кандидаты по движению и нативному снимку Excel не включены. 304/304 адресных xUnit; два старых сбоя отдельно воспроизведены на неизменённой базе; App.Checks и Pilot Release собраны без ошибок (только сборка). Осталось 36 основных, 147 подзадач и отдельно 154 сценария приёмки. Новых передач нет, живые SQL/WPF не выполнялись. [Точный ход и следующие шаги в S-01 TODO](docs/S1_REMAINING_STEPS_20261214.md).


17.12.2026 — S-01 R25.05 (№015) CODE READY: завершён остаток среза — смешанные выборки с зависимыми/юридическими комплектующими (только очистка, комплектующая вне root transition proof), системные и supplier-заголовки как точный набор корней, явные юридические корни, а также группы сверх бюджета 32 до owned-предела через прежний SupplierTransition и расширенный scope-plan. Новых SQL/DDL нет. Сборка GmcSmeta.slnx PASS; 86/86 адресных xUnit; live SQL 4/4 PASS на отдельной owned LocalDB (включая locked legal mixed clear), экземпляр удалён. Живой WPF не запускался; в 500+ не переносить.

18.12.2026 — S-01, проход 06:42 Astra 6.2 High: продолжаются те же R26.02, R33.01, R42.03, R45.06, R53.04, R60.24. В main: общие ядра штатного копирования и обновления Excel, проверенная подготовка 2500 строк закупок без включения записи, сохранение архива писем при неясном результате COMMIT. Кандидаты по движению и единице комплектующей не включены. 207/207 адресных xUnit; App.Checks и Letters.SqlChecks Release собраны без ошибок (только сборка). Осталось 36 основных, 147 подзадач и отдельно 154 сценария приёмки. Новых передач нет, живые SQL/WPF не выполнялись. [Точный ход и следующие шаги в S-01 TODO](docs/S1_REMAINING_STEPS_20261214.md).



18.12.2026 — S-01: по запросу владельца проверены первые шесть замечаний ночного аудита. Уточнены комментарии о legacy/scoped и причина доказанного SQL-отказа 1205; unknown COMMIT остаётся на сверке, без retry. 63/63 адресных xUnit; статусы и счётчики не повышены, SQL/WPF/полный suite не запускались. [Проверка всех шести и наработки](docs/S1_REMAINING_STEPS_20261214.md#s01-audit-six-1812).

18.12.2026 — S-01, проход 06:30 Astra 6.2 High: те же закреплённые микро-ID R26.02, R33.01, R42.03, R45.06, R53.04 и R60.24 остаются в работе, на другие ID не переключаемся. В main: первое назначение поставщика обычной комплектующей, точный допуск команд корзины и актуализация двух наборов регрессий. Кандидат карты движения R33.01 не включён без потребителя. 122/122 адресных xUnit; App.Checks и Pilot Release собраны без ошибок (только сборка). Остаток: 36 основных, 147 подзадач и отдельно 154 сценария приёмки. Новых передач нет, живые SQL/WPF не выполнялись. [Точный ход и следующие шаги в S-01 TODO](docs/S1_REMAINING_STEPS_20261214.md).

18.12.2026 — S-01, проход 06:17 Astra 6.2 High: шесть проверенных правок. [№651–653](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-651) переданы на приёмку; уточнены [№526/527](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-526). 220/220 адресных xUnit, App.Checks 93 предупреждения/0 ошибок и Pilot 2 предупреждения/0 ошибок (только сборки). Полные родительские блоки не закрыты. Осталось 36 основных задач, 147 подзадач и 154 сценария приёмки. Живые SQL/WPF, публикация релиза и переключение не выполнялись. Ссылки на основные решения: [инженерная памятка](docs/DEVELOPMENT_PATTERNS.md).

18.12.2026 — GRID-UNIFY-01.03/.07 PARTIAL: правый клик не затирает новое выделение при синхронном обновлении таблицы. 63/63 адресных xUnit, 8/8 модели, App.Checks только кросс-сборка. [Детали](docs/GRID_UNIFY_TODO_20261213.md).

18.12.2026 — S-01, проход 06:00 Astra 6.2 High: шесть проверенных правок в main. [№647–650](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-647) переданы на приёмку и уточнён №537. 235/235 адресных xUnit; App.Checks и Pilot скомпилированы, живые SQL/WPF не запускались. Открыты 36 обязательных блоков, 147 подзадач и 151 сценариев приёмки; ни один родительский блок целиком не закрыт. Без релиза, внедрения и рабочей БД.

18.12.2026 — S-01, проход 05:30 Astra 6.2 High: шесть проверенных правок в main. [№644–646](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-644) переданы на приёмку и уточнён №633. 242/242 адресных xUnit; App.Checks и Pilot скомпилированы, живые SQL/WPF не запускались. Два старых сбоя расширенной выборки воспроизведены на исходном коде. Открыты 36 обязательных блоков, 147 подзадач и 147 сценариев приёмки; ни один родительский блок целиком не закрыт. Без релиза, внедрения и рабочей БД.

18.12.2026 — GRID-UNIFY-01.05 PARTIAL: общий таймер поиска сохраняет последнее решение при синхронной смене запроса. 110/110 адресных xUnit, 10/10 модели, App.Checks только кросс-сборка. [Детали](docs/GRID_UNIFY_TODO_20261213.md).

18.12.2026 — S-01, проход 05:00 Astra 6.2 High: пять проверенных правок в main, [№643](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-643) передан на приёмку и уточнены прежние сценарии. R46 «Замена» сохранён отдельной веткой, без включения. Основной пакет: 191/191 адресных xUnit; App.Checks и Pilot скомпилированы без ошибок, живые SQL/WPF не запускались. Открыты 36 обязательных блоков, 147 подзадач и 144 сценариев приёмки; полностью ни один обязательный блок в этом проходе не закрыт. Без релиза, внедрения и рабочей БД.

18.12.2026 — S-01, проход 04:30 Astra 6.2 High: семь проверенных правок от шести исполнителей. [№641–642](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-641) переданы на приёмку, уточнён №578. 249/249 адресных xUnit; App.Checks и Pilot скомпилированы без ошибок, живые Windows/WPF/SQL и фактическую потерю ACK не проверяли. Открыты 36 обязательных блоков, 147 подзадач и 143 сценариев приёмки; полностью ни один обязательный блок в этом проходе не закрыт. Прежние сбои расширенных source-проверок перепроверены на исходном pin, не объявлены исправленными. Без релиза, внедрения и рабочей БД.

18.12.2026 — GRID-UNIFY-01.03/.04 PARTIAL: если проверка владельца перестроила таблицу, старое восстановление не меняет новое выделение. 9/9 сценариев модели и 112/112 адресных xUnit, App.Checks только кросс-сборка. [Детали](docs/GRID_UNIFY_TODO_20261213.md).

18.12.2026 — S-01, проход 04:00 Astra 6.2 High: шесть проверенных правок. [№637–640](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-637) переданы на приёмку; уточнены №515, №617, №626. 234/234 адресных xUnit; App.Checks и Pilot скомпилированы без ошибок, живые SQL/WPF не запускались. Открыты 36 обязательных блоков, 147 подзадач и 141 сценариев приёмки; полностью ни один обязательный блок в этом проходе не закрыт. Прежние сбои расширенных source-проверок перепроверены на исходном pin, не объявлены исправленными. Без релиза, внедрения и рабочей БД.

18.12.2026 — S-01, проход 03:30 Astra 6.2 High: 6 проверенных правок, сценарии [№633–636](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-633) переданы на приёмку и уточнён №537. 252/252 адресных xUnit; App.Checks 94 предупреждений/0 ошибок, Pilot 1/0, только сборка. Открыты 36 обязательных блоков, 147 подзадач и 137 приёмок. Живые SQL/WPF, полный suite, релиз и переключение не запускались. Прежние падения точных исходных ожиданий в EstimateEditorPolicyTests, SqlSchema32NoteAdmissionTests, CostSummaryCommandScopeSourceTests, SqlScopedPurchasePriceTests и ActMenuSourceTests воспроизведены на неизменном pin и исключены адресно, без отключения проверок в проекте.

18.12.2026 — GRID-UNIFY-01.03/.12 PARTIAL: проверка небольшого выделения строк не копирует его в новый массив. В модели 560 000 → 0 байт на 2 500 сверок, 9/9 модели, 59/59 адресных тестов и App.Checks только сборка; без живого WPF. [Детали](docs/GRID_UNIFY_TODO_20261213.md).

18.12.2026 — S-01, проход 03:00 Astra 6.2 High: 6 проверенных правок, сценарии [№628–632](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-628) переданы на приёмку. 201/201 адресных xUnit; App.Checks 94 предупреждений/0 ошибок, Pilot 1/0, только сборка. Открыты 36 обязательных блоков, 147 подзадач и 133 приёмок. Живые SQL/WPF, полный suite, релиз и переключение не запускались. Прежний статический тест NativeFormulaResultSetsUseOnlyTheDefaultBufferedReaderPath воспроизведён на неизменном pin и не входит в итоговую адресную выборку; две ошибки расширенной проверки SqlSchema32NoteAdmission воспроизведены отдельно без изменений.

18.12.2026 — S-01, проход 02:30 Astra 6.2 High: 7 проверенных правок, сценарии [№624–627](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-624) переданы на приёмку. 184/184 адресных xUnit; App.Checks 94 предупреждений/0 ошибок, Pilot 1/0, только сборка. Открыты 36 обязательных блоков, 147 подзадач и 128 приёмок. Живые SQL/WPF, полный suite, релиз и переключение не запускались. Прежняя статическая проверка счётчика SqlPurchasePriceWriteSql.cs и два старых ожидания ScopedMaterialsFeedSourceTests воспроизведены на исходном pin и не входят в итоговую адресную выборку.

18.12.2026 — GRID-UNIFY-01.05 PARTIAL: Ctrl+F не применяет выделение к поиску таблицы, которую сняли или скрыли при фокусировке. 38/38 адресных xUnit, 10/10 модели, App.Checks только сборка, живой WPF не запускался. [Детали](docs/GRID_UNIFY_TODO_20261213.md).

18.12.2026 — S-01, проход 02:00 Astra 6.2 High: 7 проверенных правок, сценарии [№621–623](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-621) переданы на приёмку. 118/118 адресных xUnit; App.Checks 94 предупреждений/0 ошибок, Pilot 1/0, только сборка. Открыты 36 обязательных блоков, 147 подзадач и 124 приёмки. Живые SQL/WPF, полный suite, релиз и переключение не запускались. Два старых статических падения SpecificationUpdateEntrySourceTests воспроизведены на исходном pin и не входят в итоговую адресную выборку.

18.12.2026 — S-01, проход 01:30 Astra 6.2 High: точные сценарии [№617–620](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-617) переданы на приёмку; дополнили №560 и частичный R36.06. 118/118 адресных xUnit; App.Checks 94 предупреждений/0 ошибок, Pilot 1/0, только сборка. Открыты 36 обязательных блоков, 147 подзадач и 121 приёмка. Живые SQL/WPF, полный suite, релиз и переключение не запускались. Три старых падения расширенной проверки допуска независимо воспроизведены на исходном main; они не входили в итоговую адресную выборку.

18.12.2026 — GRID-UNIFY-01.05 PARTIAL: поздняя очистка поиска не меняет скрытое или недоступное поле. 46/46 адресных xUnit и 7/7 модели, App.Checks только сборка, живой WPF не запускался. [Детали](docs/GRID_UNIFY_TODO_20261213.md).

18.12.2026 — S-01, проход 01:00 Astra 6.2 High: точные сценарии [№613–616](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-613) переданы на приёмку; уточнены прежние №554 и №609. 180/180 адресных xUnit; App.Checks 94 предупреждений/0 ошибок, Pilot 1/0, только сборка. Открыты 36 обязательных блоков, 147 подзадач и 117 приёмок. Живые SQL/WPF, полный suite, релиз и переключение не запускались. Из объединённой выборки отдельно исключены четыре устаревшие source-проверки, уже падающие на исходном main. Остальные части R16/R27/R30/R40/R57/R59 открыты.

18.12.2026 — S-01, проход 00:30 Astra 6.2 High: [№609–612](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-609) переданы на приёмку, уточнены прежние №554 и №562. 145/145 адресных xUnit; App.Checks 95 предупреждений/0 ошибок, Pilot 2 предупреждения/0 ошибок, только кросс-сборки. Полные блоки остаются открыты; живой SQL/WPF не запускался.

18.12.2026 — S-01, проход 00:00 Astra 6.2 High: [№604–608](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-604) переданы на приёмку. 128/128 адресных xUnit; App.Checks 95 предупреждений/0 ошибок, Pilot 2 предупреждения/0 ошибок, только кросс-сборки. Полные блоки остаются открыты; живой SQL/WPF не запускался.

17.12.2026 — S-01, проход 23:30 Astra 6.2 High: [№599–603](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-599) переданы на приёмку; прежние №526/527 уточнены без закрытия. 206/206 адресных xUnit; App.Checks 95 предупреждений/0 ошибок, Pilot 2 предупреждения/0 ошибок, только кросс-сборки. Полные блоки остаются открыты; живой SQL/WPF не запускался. Одна прежняя строковая проверка StageCellBurstUsesProjectedPredecessorsAndStopsOnFirstFailure воспроизводится на неизменном c28ffbcb и не входит в итоговый набор.

17.12.2026 — S-01: [приёмка №593–598](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-593); родительские блоки открыты. 201/201 адресных xUnit; App.Checks/Pilot только собраны, живого SQL/WPF нет.

17.12.2026 — S-01: [приёмка №587–592](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-587). Родительские блоки остаются открыты. 79/79 адресных xUnit, App.Checks/Pilot только собраны, живого SQL/WPF нет.

17.12.2026 — S-01: [приёмка №583–586](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-583): назначение нового/выбор существующего поставщика, независимые изменения при экспорте КП, импорт одного юридического приложения Excel. 106/106 адресных xUnit; кросс-сборки без ошибок, живого SQL/WPF нет. Блоки остаются открыты.

17.12.2026 — S-01: волна полных блоков на Astra 6.2 High. распределение этапа, импорт со свёрткой м², выбор в Корзине, карточка соглашения, выбор строк больших закупок. [Отдельная приёмка](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-578), родительские блоки открыты. 169/169 адресных xUnit; App.Checks/Pilot только собраны. Живой SQL/WPF не запускался. №008 не затронут.

17.12.2026 — S-01 №008/R11: **code done / CODE READY**, [приёмка №577](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-577). Весь финансовый критерий: цены/массовые наценки Материалов и СМР/связанные legal-stage-KS эффекты, общий FIFO/journal/terminal proof/собственный Undo. Код [f18a13140](https://github.com/xBonkx/CsharpGMC/commit/f18a131406f14953da9c604c5cc6f809bc1692c8), main сверён поверх `4b554e6a8`. 140/140 адресных xUnit, App.Checks Debug 81w/0e, Pilot Debug 1w/0e; 6/6 адресных SQL на свежей retained LocalDB. Общий S-01 не повышен; полная фактическая приёмка/два WPF/нагрузка/финальный LOB-read и полный suite остаются отдельно. Свой claim снят. [Детали и наработки](docs/S1_PURCHASE_PRICE_20261213.md#s01-r11-code-ready-1712).

17.12.2026 — S-01 R25.05 (№015) PARTIAL: узкий срез смешанной очистки поставщика Материалов — полная корневая группа поставщика + независимая комплектующая в обычном неподписанном режиме sup_same. Комплектующая остаётся вне root transition proof (только явный CAS original), source/affected groups строятся по корням, назначение на смешанную выборку отклоняется; прежние rootTargets/SupplierTransition/FIFO/CAS/receipt/readback/Reverse переиспользованы, новых SQL нет. Сборка PASS, адресные xUnit 84/84, live SQL 4/4 PASS на отдельной owned LocalDB с удалением. Живой WPF не запускался; смешанные зависимые, системные/юридические формы и группы сверх бюджета 32 остаются открытыми. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).


17.12.2026 — S-01 №007/R10: code done / CODE READY, передан на приёмку №575. Прежние percent/system расчёты и SAFE sum/pos, scoped перенос связанных KP/main/dop и физических этапов, до 10 000 систем при прежнем DML chunk 256. Общий FIFO/receipt/readback/own inverse сохранён; native source и сохранность КС/строк/metadata проверяются после журнала, включая no-op. 142/142 адресных xUnit; Release App.Checks 99 предупреждений/0 ошибок, Pilot 1/0 (компиляция). Live SQL/WPF/COMMIT/два клиента/нагрузка не запускались; полный прогон отложен до отдельно разрешённого релиза. v1.35.31, рабочая БД/установка/публикация/переключение без изменений. Код de473da46, 937af946f, 478bbc089; [полнота и остаток](docs/S1_TOTALS_ARTICLES_20261213.md#s01-r10-code-ready-1712). Наработки: docs/DEVELOPMENT_PATTERNS.md.

17.12.2026 — S-01 №020/R31.21: код завершён / CODE READY, передан на приёмку №574. Удаление независимой допзакупки при чужих строках КС в связанном parent/этапе: deletion-only точная пара parent↔прямой физический этап и bounded native proof до/после journal; общий структурный guard не ослаблен. 9/9 профильных xUnit, 101/103 расширенного адресного (2 baseline-сбоя на чистом main), Release Core 0 ошибок; живые SQL/WPF/COMMIT/два клиента/нагрузка не запускались. [Код](https://github.com/xBonkx/CsharpGMC/commit/8250f0eba414f647bddfad5754901beef17ef173), [приёмка](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-574), [наработка](docs/DEVELOPMENT_PATTERNS.md).

17.12.2026 — GRID-UNIFY-01.07/.09: переключатель переноса названий в общем меню группировки применяет настройку только пока прежняя вкладка и её кнопка остаются актуальны. 33/33 адресных xUnit, 7/7 сценариев модели, App.Checks 93 предупреждения/0 ошибок. Живой WPF не запускался. Все 12 пакетов остаются PARTIAL.

17.12.2026 — S-01: [приёмка №569–573](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-569): подписанный PDF, сохранность статей при переносе, наценка от факта счёта, бюджет прямой ПНР и переход к карточке при занятой очереди. 145/145 адресных xUnit; App.Checks 93 предупреждения, 0 ошибок, Pilot 2 предупреждения, 0 ошибок (сборка). Живой SQL/WPF не запускался.

17.12.2026 — S-01: [приёмка №563–568](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-563), соответствия назначения поставщика, точной очистки площади, автофокуса закупок, сохранения площади при переносе, истории цен и read-only схемы. SQL/WPF не запускались.

17.12.2026 — S-01: [приёмка №559–562](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-559), поставщик обычной группы строк, предмет соглашения, отложенное выделение КС и подтверждение снимка в Сводке руководителя. Живой SQL/WPF не запускались.

17.12.2026 — S-01: [приёмка №555–558](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-555), допуск восстановления объекта, фоновый список КС, визит диалога переноса и пакетное меню оплаты. Живой SQL/WPF не запускались.

17.12.2026 — S-01: [приёмка №550–554](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-550), ручной НДС отдельного ДС, подтверждение роли вложения, восстановление чтения журнала и бюджет формульной КС. Живой SQL/WPF не запускались.

17.12.2026 — S-01: [приёмка №546–549](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-546), scoped Корзина, подтверждение перемещения папки, редактирование существующей формулы и смена режима/года при несверенной очереди. Живой SQL/WPF не запускались.

17.12.2026 — S-01: [приёмка №542–545](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-542), обычная компания КП, новая смета из Excel, примечание выданной позиции и фокус после перезагрузки. SQL/WPF не запускались.

17.12.2026 — S-01: пакет каталога, СМР, Excel append и проверки Undo переименования; четыре узких сценария переданы на живую приёмку [№538–541](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-538). Полный S-01 и выпуск остаются открытыми.

17.12.2026 — S-01 R56.23 (прежний №038): код штатной scoped регистрации вложений завершён, [приёмка №537](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-537). Четыре независимых изменения R41.20/R62.04/R25.21/R59.07 остаются PARTIAL; [проверки](docs/S1_REMAINING_STEPS_20261214.md) и [наработки](docs/DEVELOPMENT_PATTERNS.md). №006/R09 передан отдельно исполнителем владельца в №536; его файлы этот пакет не меняет. SQL/WPF, выпуск и переключение не запускались.

17.12.2026 — S-01 №006/R09: код завершён / CODE READY, передан на приёмку №536. Прямые статьи legal/stage и исходного полного документа используют прежние DML/калькуляторы/FIFO/receipt/own inverse; точный native proof после журнала сохраняет связанные КС, строки, metadata и нетронутые расходы/notes. 74/74 адресных xUnit; Release App.Checks 99 предупреждений/0 ошибок, Pilot 1 предупреждение/0 ошибок, только компиляция. SQL/WPF/COMMIT/два клиента/нагрузка не запускались, полный прогон отложен до отдельно разрешённого релиза. v1.35.31, рабочая БД/установка/выпуск/переключение без изменений. Код ff277f17f; [передача](docs/S1_TOTALS_ARTICLES_20261213.md#s01-r09-code-ready-1712). Наработки: docs/DEVELOPMENT_PATTERNS.md.

17.12.2026 — S-01: занятость ведётся координатором в общей очереди, без отдельных коммитов на старт/освобождение; старые чужие брони сохраняются. S-01 R43.20: пачка независимых существующих закупок с общим старым поставщиком, [шаблон](docs/DEVELOPMENT_PATTERNS.md), [проверки и остаток](docs/S1_REMAINING_STEPS_20261214.md). №006 остаётся за исполнителем владельца.

17.12.2026 — S-01: наработки по восстановлению и точной сверке (R40.02/R56.23/R58.06/R59.08) в [DEVELOPMENT_PATTERNS](docs/DEVELOPMENT_PATTERNS.md), подробности в [профильном TODO](docs/S1_REMAINING_STEPS_20261214.md). Все четыре узкие правки PARTIAL; живые SQL/WPF не выполнялись.

17.12.2026 — S-01 №005/R08: код завершён / CODE READY, передан на приёмку №535. Создание, удаление, подпись/reopen, реквизиты/own DS inverse и группы КС используют прежние DML через общий owner/FIFO и полный legal/native proof после журнала. Р4 optional ledger, связанные metadata, legal child-stage и длинные peer notes подключены без новых расчётов. 149/149 адресных xUnit; итоговые Release App.Checks 99 предупреждений/0 ошибок, Pilot 1/0 (компиляция). Живые SQL/WPF/COMMIT/два клиента/нагрузка не запускались; полный комплект отложен до отдельно разрешённого релиза. v1.35.31, рабочая БД/установка/выпуск/переключение без изменений. Claim снят. [Код](https://github.com/xBonkx/CsharpGMC/commit/26cdc84a70abb50effde24f412980ca3df3b745c), [полная передача](docs/S1_KS_WORKSPACE_LIFECYCLE_20261217.md), [приёмка](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-535). Наработки для остальных задач сохранены в docs/DEVELOPMENT_PATTERNS.md; правило их проверки в конце работы добавлено в AGENTS.md по указанию владельца 17.12.2026.

17.12.2026 — S-01 №004/R07: код завершён / CODE READY, передан на приёмку №534. Прежние quantity/formula/исторические ставки, charge и adjustment DML переиспользованы; legal main/dop с дочерним этапом больше не требуют фиктивной extra. Ordinary linked KS-3 metadata используют тот же exact financial graph и post-journal proof, что special формы. 94/94 адресных xUnit PASS; итоговые Release App.Checks 79 предупреждений/0 ошибок, Pilot 1/0. Живые SQL/WPF/COMMIT/два клиента/нагрузка не запускались; полный комплект отложен до отдельно разрешённого релиза. v1.35.31, рабочая БД/установка/публикация/переключение без изменений. Claim снят. [Код](https://github.com/xBonkx/CsharpGMC/commit/464956a4e), [приёмка](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-534).

17.12.2026 — S-01 №003/R06: **код завершён / CODE READY, приёмка №533**. [Код](https://github.com/xBonkx/CsharpGMC/commit/0901a5c37ecb939c49a953873be2697d00401b79), main сверён `6e46b91d7`. Прежние charge/quantity/adjustment DML, FIFO, journal/readback и own inverse переиспользованы; special legal financial metadata поддержаны для прямого СМР/ПНР/транспорта, полного positional/material графа без фиктивной extra, разрешённых корректировок и checkbox. Связанные native peers/storage сверяются после журнала; checkbox DNS/vat_top не открывает скидку; обычные независимые поля не привязаны к чужим суммам. 82/82 адресных xUnit PASS; итоговые Release App.Checks 86w/0e, Pilot 1w/0e; новая rollback-only matrix подготовлена/скомпилирована, не запускалась. SQL/WPF/COMMIT/два клиента/нагрузка не проверены, полный прогон отложен до отдельно разрешённого релиза. Собственный claim снят; v1.35.31, рабочая БД, установка, релиз и переключение без изменений. [Матрица и точная передача](docs/S1_KS_SPECIAL_FORM_COVERAGE_20261215.md), [единственный TODO](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-533).

17.12.2026 — S-01 R25.02 (№ 015) CODE READY → № 576: [c7fc3f5ee](https://github.com/xBonkx/CsharpGMC/commit/c7fc3f5ee8fd5b8275080a5a0e6ea536943d21e9) — очистка поставщика Материалов на genuine linked/derived stage copies (KP и legal), локально для выбранной строки, с точным stage contract/system/source proof и отказом wrong link; прежние FIFO/CAS/receipt/readback/inverse без новых SQL-команд/DDL. Код +83/−18, тесты +253/−0. Сборка `GmcSmeta.slnx` PASS, 39/39 адресных xUnit, 32/32 смежных, live SQL PASS на отдельной owned LocalDB (`s1_schema32_material_supplier_stage_copy_clear_and_invalid_link_refusal` + прежние supplier checks); временная LocalDB удалена. WPF-окно/полный suite/приёмка не выполнялись; R25.05 отдельно открыт; рабочая БД/версия/релиз не менялись.

16.12.2026 — S-01 R25.02 (№ 015) PARTIAL / RELEASED: [17ed0c788](https://github.com/xBonkx/CsharpGMC/commit/17ed0c788) — очистка поставщика Материалов в подписанных/заблокированных КП и юридических main-документах: точный native `locked/locked_by/locked_at` proof в original/projection/absence, назначение на locked отклоняется, очистка и inverse разрешены; locked supplier-keyed группы и смешанная очистка группы с комплектующей используют root targets и прежний CAS/readback; UI для locked разрешает только очистку. Код +361/-65 (10 files). Build PASS (Pilot/Core.Tests/App), 41/41 адресных xUnit, live SQL PASS на отдельной owned LocalDB: absent/no-op, mixed group/component, locked KP/legal roots/components/groups/absent + inverse + отказ назначения. WPF UI в реальном окне не выполнялся. Остаток R25.02: linked/derived stage copies (`p.stage_src`/`c.stage_of`) и сложные supplier-keyed переходы R25.05; guards не ослаблены, R25.02 остаётся открытым. Рабочая БД/версия/релиз без изменений.
17.12.2026 — S-01 №001/R04 → №529 **CODE READY, ожидает приёмки**: адресно сверены существующие ПКМ/zero/formula/mixed/full-rest и обычный whole-act extra cascade; физический stage КП не имеет штатного legacy writable КС и не блокирует R04. Нового кода нет; сборка, тесты, SQL/WPF и приёмка по указанию владельца не выполнялись. R07/R08 и канонические родительские статусы не повышены. [Полная передача и история](docs/S1_REMAINING_STEPS_20261214.md#s01-accept-529).

16.12.2026 — S-01 №001 R04 PARTIAL / RELEASED: [PR #241](https://github.com/xBonkx/CsharpGMC/pull/241) и [PR #242](https://github.com/xBonkx/CsharpGMC/pull/242) в main — grouped KS3 metadata и full-rest обычного legal owner с дочерним этапом через прежний planner/DML/FIFO/CAS/receipt. По 50/50 статических проверок, source/Pilot расширены, SDK/xUnit/live SQL/WPF не выполнены. Остаток: physical stage owner R07/№004 и фактическая приёмка R65–R76. Claim снят, статус R04 не повышен. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — S-01 R49.20 (№034) PARTIAL / RELEASED: [core 33b74ed0](https://github.com/xBonkx/CsharpGMC/commit/33b74ed0e2c971d01ae989cde225d43fe611457a) — прежний restore DML вынесен в caller-owned RestoreCore без изменения legacy/ZIP. 5/5 static, SDK/xUnit/SQL/WPF не выполнены; точный archive owner/manifest/journal/readback/owned UI ещё отсутствуют. Claim снят. [TODO](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — S-01 №001 R04 PARTIAL: [main e51b31d1](https://github.com/xBonkx/CsharpGMC/commit/e51b31d181e2b11d23206b2d2ae078963be32ba5) — удаление целого КС-2 использует прежний каскад с terminal readback после journal; adjusted nonpos full-rest допускает удаление зависимой доппозиции через прежний planner/charge graph. 27/27 статических признаков, 8/8 main blobs; SDK/xUnit/live SQL/WPF не выполнены. Остались full-rest manual total/SmrBySystem, financial metadata/child-stage и сверка реального stage-owner. Claim снят, статус R04 не повышен. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — S-01 R08.20 (№005) PARTIAL: [PR #216 / f932b90e](https://github.com/xBonkx/CsharpGMC/commit/f932b90e70172be50975ca2b7482dc5163a9f5e7) интегрирован по поручению владельца: сохранены чужие изменения, exact creation dispatch подключён до общего fallback, terminal journal/readback. 9/9 статических признаков, сборка/xUnit/live SQL/WPF не выполнялись; R4 ledger/initial costs/stage и приёмка остаются. Claim снят, статус R08 не повышен. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).


16.12.2026 — S-01 R25.02 (№ 015) PARTIAL / RELEASED: [main 40b948e1](https://github.com/xBonkx/CsharpGMC/commit/40b948e1) — штатная очистка поставщика «Материалов» у обычной позиции без строки закупки: точный absent-reader по той же supplier eligibility (LEFT JOIN procurement + pr.id IS NULL), read-only подтверждение отсутствия/неизменного NULL в owned Snapshot до вывода «Поставщик уже отсутствует.» без journal/SQL-записи и истории отмены; при появлении строки/поставщика или конкурентном назначении — SqlWriteDependencyException. Назначение на absent-строку не расширено, сложные группы/подписанные/этапные не тронуты, № 024 R36.01 не затронут. Код +214/-10, тесты +249/-1; build PASS, 40/40 адресных xUnit, Pilot build PASS, live SQL PASS `s1_schema32_material_supplier_absent_clear_noop_and_peer_protection` (отдельная owned LocalDB, meta.rev/журнал/change_log без изменений); WPF UI не выполнялся, R25.02 остаётся открытым по остальным сценариям. Claim снят. [TODO](docs/S1_REMAINING_STEPS_20261214.md).
16.12.2026 — S-01 R03 №000 → №501 **CODE READY / Код завершён, ожидает приёмки**: закрыт ordinary retained positive quantity через существующий bounded protected link capture/SetExtraQuantityCore/FIFO/terminal receipt/own inverse, связанный graph также проверяется после журнала. [bfd10814](https://github.com/xBonkx/CsharpGMC/commit/bfd10814b27cf3a65953fde11d7021455ebb4ec6), [2d05d727](https://github.com/xBonkx/CsharpGMC/commit/2d05d7274b7bfd2bbf69b9cb669d654ee58328b0). 27/27 static, SDK/xUnit/live SQL/WPF не выполнены; шесть закрытых частей сохранены, R04/R05/R06/R07 без повышения. Claim снят, полная приёмка R65–R76 отдельно, рабочая БД/версия/релиз без изменений. [Карточка передачи](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — S-01 R03 №000 PARTIAL: полный child-stage quantity graph различает retained non-stage links с exact ProtectedLinks и настоящие stage_src/unknown; прежние planner/DML/CAS/terminal proof/own inverse сохранены. [f1686373](https://github.com/xBonkx/CsharpGMC/commit/f16863739ae5b192f1693189407bf748e2d74265). 7 статических признаков, existing Pilot расширен, не запускался. Остаток: ordinary independent retained extra narrow SetQuantity → полный graph. Свой claim снят, версия/БД/релиз без изменений. [TODO](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.06 (№ 041) PARTIAL / RELEASED: [main cade95ad](https://github.com/xBonkx/CsharpGMC/commit/cade95ada29d19560f9e2cad691a8ed07c013eb8) — справочник тегов удерживает accepted cursor отдельно от writable basis, проверяет live shell floor до SQL и перед публикацией. SQL/legacy/receipt recovery unchanged. Код +32/-6, tests net +16; 16/16 static, 5/5 main blobs; сборка/xUnit/live SQL/WPF не выполнены. Claim снят. [TODO](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.07/R59.06 (№ 041) PARTIAL / RELEASED: [main 3f1a5151](https://github.com/xBonkx/CsharpGMC/commit/3f1a51515b6e21d4070a4e7d0e04b5c519288d9f) — scoped экспорт КС-2/КС-3/ВОР и группа используют существующий focus-independent guard живого редактора на capture/recheck; legacy/SQL/формат unchanged. Код +1/-1, tests +7/-0; 8/8 static, 2/2 main blobs; сборка/xUnit/live SQL/WPF не выполнены. Claim снят. [TODO](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.06 (№ 041) PARTIAL / RELEASED: [db9d3550](https://github.com/xBonkx/CsharpGMC/commit/db9d35505af4d54b6cc9ea6f757068fe84c7ae81) — повторное обычное чтение списка вложений сохраняет последний принятый cursor после ошибки, использует общий RequireRecoveryBasis и проверяет continuation перед публикацией. Pending readback, SQL, legacy, файловые операции и FIFO сохранены. Код +12/-1, tests +13/-2; 12/12 static, 6/6 unchanged dependencies; сборка/xUnit/live SQL/WPF не выполнены. Общий R59.06 открыт, claim снят. [TODO](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.06 (№ 041) PARTIAL / RELEASED: [83913859](https://github.com/xBonkx/CsharpGMC/commit/83913859a977f56b0d516656a25dbfbd60b4fdf8) — начальное чтение КС-3 из дерева и редактора КС-2 использует актуальный floor владельца и повторно сверяет его перед публикацией. Прежние SQL/формулы/экспорт/legacy неизменны. Код +35/-8, tests +17/-0; 8/8 static, 6/6 unchanged dependencies; сборка/xUnit/live SQL/WPF не выполнены. Общий R59.06 открыт, claim снят. [TODO](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.06 (№ 041) PARTIAL / RELEASED: [main f4163416](https://github.com/xBonkx/CsharpGMC/commit/f41634164acff72ed4d6a78dbc20578c7cf73986) — Ctrl+P повторно сверяет live complete cursor перед принятием выбранного результата; устаревшие hits очищает, повторяет прежний SearchAsync без изменения SQL/legacy/очереди. Код +11/-0, tests +14/-0; 11/11 static, 2/2 main blobs и 3/3 unchanged dependencies; сборка/xUnit/live SQL/WPF не выполнены. Общий R59.06 открыт, claim снят. [TODO](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.06 (№ 041) PARTIAL / RELEASED: [main 6db5cd16](https://github.com/xBonkx/CsharpGMC/commit/6db5cd16d8b6f167dce74f33344fd33111a35a56) — история движений закупок возвращает cursor одного Snapshot, отдельный observed истории проверяется через RequireRecoveryBasis и не продвигает курсоры полного списка закупок. SQL/legacy/поставщики/DML/FIFO/Undo unchanged. Код +19/-7, тесты +10/-3; 10/10 static, 4/4 main blobs. Сборка/xUnit/live SQL/WPF не выполнены, прочие read owners R59.06 открыты, claim снят. [TODO](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.06 (№ 041) PARTIAL / RELEASED: [main 5712eb2b](https://github.com/xBonkx/CsharpGMC/commit/5712eb2b3555fa94377a6757ee906401fd7a63d7) — история изменений спецификации возвращает cursor того же Snapshot, проверяет observed floor до SQL и перед открытием окна. Legacy/import/export/SQL unchanged. Код +16/-6, тесты +11/-4; 9/9 static, 3/3 main blobs. Сборка/xUnit/live SQL/WPF не выполнены, прочие read owners R59.06 открыты, claim снят. [TODO](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.06 (№ 041) PARTIAL / RELEASED: [main df712fc7](https://github.com/xBonkx/CsharpGMC/commit/df712fc7f733d3b82ab58fb7c7dd7772638f9886) — справочник номенклатуры сверяет актуальный shell cursor и собственную историю через общий RequireRecoveryBasis до SQL и перед публикацией страницы/истории. Legacy и SQL unchanged. Код +20/-6, тесты +20/-3; 9/9 static, 3/3 main blobs. Сборка/xUnit/live SQL/WPF не выполнены, прочие read owners R59.06 открыты, claim снят. [TODO](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.06 (№ 041) PARTIAL / RELEASED: [main c4ee5ac8](https://github.com/xBonkx/CsharpGMC/commit/c4ee5ac867a05e557e95d06d5fe8b7f74fd9d01b) — глобальный поиск Ctrl+P получает живой complete shell cursor после gate, до публикации проверяет previous/latest continuation и текущий запрос. Legacy и SQL search unchanged, новых запросов нет. Код +22/-2, тесты +13/-0; 8/8 static, 3/3 main blobs. Сборка/xUnit/live SQL/WPF не выполнены, прочие read owners R59.06 открыты, claim снят. [TODO](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.06 (№ 041) PARTIAL / RELEASED: [main d494b683](https://github.com/xBonkx/CsharpGMC/commit/d494b68389b9d74688d36cec018fb5e3289e1d01) — история цен справочника возвращает actual cursor того же Snapshot, отдельный observed floor не подменяет page cursor, stale request/row/continuation проверяются до публикации. Legacy и SQL projection сохранены, без новых запросов. Код +33/-10, тесты +18/-1; 8/8 static, 3/3 main blobs. SDK/xUnit/live SQL/WPF не выполнены, Context7 quota. Остальные read owners R59.06 открыты, claim снят. [TODO](docs/S1_REMAINING_STEPS_20261214.md).


16.12.2026 — S01-STRICT-ONECLICK: диагностический архив расширен fresh owned LocalDB provisioning + 8 WPF/8 SQL read/2 Core note roundtrip + coverage.csv. CI и local acceptance ожидаются; полный функционал ещё не покрыт. Обычный релиз запрещён этим поручением; RELEASE_VERSION и рабочая БД без изменений. [Документация](docs/S01_STRICT_META_REV_20261216.md).

16.12.2026 — S01-STRICT-ISOLATION: дополнительный guard перед SQL Open/OpenAsync, pin exact owned LocalDB и каталог; отрицательная sync/async проверка на loopback:1 до выдачи артефакта. CI/owned приёмка новой сборки ожидается. [Документация](docs/S01_STRICT_META_REV_20261216.md).

16.12.2026 — S01-STRICT-AUTOCHECK: первая CI-сборка PASS (run 49742467503); в новый тестовый архив добавлены отдельные строгие read-only WPF проверки четырёх вкладок на двух synthetic КП, отчёт auto-tests.csv + существующий meta.rev отчёт, CMD. Новая CI/owned приёмка ожидается, полноценные writers/КС/Undo не покрыты. [Инструкция](docs/S01_STRICT_META_REV_20261216.md).

16.12.2026 — S01-STRICT-CI: отдельный ручной Actions artifact с принудительным compile-time strict режимом, существующим owned launcher и отчётом meta.rev; без релиза, рабочей БД и повышения версии. Код подготовлен; CI/owned приёмка не выполнены. TODO R65 №303, [инструкция](docs/S01_STRICT_META_REV_20261216.md).

16.12.2026 — S01-LAUNCHER-PS51-ENCODING / CLAIM RELEASED: воспроизведены четыре ParserError в powershell.exe 5.1 (CMD), не замеченные прежней PS7-проверкой. Start-S01Test.ps1 теперь UTF8 BOM + явное UTF8 чтение JSON; обе локальные test copies исправлены. Настоящие PS5 parser/Report/startup CheckOnly PASS на обеих. Новый ASCII Test-S01Launcher.ps1 для точного runtime. C#/app binaries/версия не менялись, сборки/полного прогона/релиза нет; полный прогон отложен. docs/S01_STRICT_META_REV_20261216.md.

16.12.2026 — S01-WPF-TABS / CLAIM RELEASED: настоящий WPF-прогон вкладок нашёл пустые первые Итоги; ApplyEstimateMode теперь показывает TotalsPanel до LoadCostTotalsAsync/захвата feed visit, guards/SQL/расчёты неизменны. Red Totals timeout → green 14/14 переключений на двух synthetic КП/2500 строк; PNG Сводной/Итогов просмотрены, новых meta.rev errors нет. App diff +1/−1, 1762 строки без роста; App.Checks Release build 0 ошибок. Новая отдельная тестовая копия s01-tabsfix-20261216 и startup probe PASS. Не полная WPF/writer/DPI приёмка; версия/релиз/рабочая БД без изменений, полный прогон отложен. docs/S01_STRICT_META_REV_20261216.md, docs/evidence/S01_WPF_TABS_20261216.json.

16.12.2026 — S01-STRICT-READ-ERRORS / CLAIM RELEASED: отработан активный отчёт (только пять контрольных событий, пользовательских ошибок нет). Смета/Материалы/Сводная/Итоги на двух synthetic КП/2500 строк: восемь owned SQL differential reads PASS, Blocked=0; Pilot build 0 ошибок. Добавлена адресная read-only оснастка; код приложения/анализатор/версия не менялись. Не WPF и не приёмка всех сценариев; релиза нет, полный прогон отложен. docs/S01_STRICT_META_REV_20261216.md, docs/evidence/S01_STRICT_OWNED_READ_20261216.json.

16.12.2026 — S01 диагностический тестовый пакет / CLAIM RELEASED (codex/s01-test-minimum): строгий opt-in запрет meta.rev до SQL и безопасный JSONL → CSV/Markdown; отдельная retained LocalDB/owned установка, только примечания. Release build, 25/25 адресных unit, live sync/async/batch block + scoped note/readback/restore, headless startup/restart и fail-closed legacy/Cutover PASS. Полные WPF/общий прогон не выполнены, отложены до релиза; версия/релиз/рабочая БД без изменений. Подробности: docs/S01_STRICT_META_REV_20261216.md.

16.12.2026 — S-01 R08 (№ 005) PARTIAL: обновлены проверки повторного чтения КС и открытия выбранного документа, 43/43 адресных xUnit. Код приложения и статус не менялись. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — S-01 R59.07 (№ 041) PARTIAL: обновлена проверка, что устаревшие этапы не публикуются; 98/98 адресных xUnit. Код приложения и статус не менялись. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R46.03 (№ 033) PARTIAL / RELEASED: [PR #239 / 96ceff17](https://github.com/xBonkx/CsharpGMC/pull/239) — прежний импорт людей/автомобилей сохраняет DML, manual fills и bulk transaction; exact physical IDs и native key подтверждаются после Bump перед COMMIT. UI отмечает только эти ID после прежнего readback. 22 статические сверки, 5/5 main blobs; xUnit/SQL/WPF не выполнены, SDK/Context7 недоступны. Scoped writer, полный native receipt/Undo и recovery ещё открыты; 000/041/015 не затронуты, claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — S-01 R46.02 (№ 033) PARTIAL: исправлена проверка порядка квитанции и сверки неизменяемых полей при импорте счёта; 46/46 адресных xUnit. Код импорта и статус не менялись. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R03 (№ 000) PARTIAL / RELEASED: [PR #237 / a4854d34](https://github.com/xBonkx/CsharpGMC/pull/237) — quantity/formula существующей доппозиции при дочернем этапе: полный graph и прежний planner/DML/FIFO/CAS/terminal proof/own inverse; прямой stage_src, structural/full-rest остаются защищены. 12 статических признаков на первом коммите, diff review; source/Pilot regressions подготовлены, SDK/xUnit/live SQL/WPF не выполнены. Остаток — сверка штатной достижимости прямых stage-связей и owner совместно с R07; №000 не 500+. Claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R46.02 (№ 033) PARTIAL / RELEASED: [PR #236 / b17c2c0e](https://github.com/xBonkx/CsharpGMC/pull/236) — существующий полный SQL batch импорта выделен в ApplyReviewedSheetCore с caller-owned tx; DML, порядок, supplier resolve/create, native cost fallback и audit сохранены, meta.rev/COMMIT только в legacy оболочке. 8/8 статических признаков, 2/2 main blobs; SDK/xUnit/live SQL/WPF не выполнены, Context7 quota. Разнотипный scoped writer ещё требует admitted intent, native proof/receipt/own inverse и scope budget; invoice-only route не расширен. №000/041 не изменены, claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.06 (№ 041) PARTIAL / RELEASED: [PR #235 / 35d62f9a](https://github.com/xBonkx/CsharpGMC/pull/235) — Excel сравнения документов: прежний расчёт и renderer, enabled kinds из одного Snapshot с обоими документами, scoped checkpoint после render и exact owner/floor перед publish. 11/11 static, 3/3 main blobs; build/xUnit/live SQL/WPF не выполнены. Exact per-owner proof и остальные read owners остаются. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R46.02 (№ 033) PARTIAL / RELEASED: [PR #234 / 1afe9d7c](https://github.com/xBonkx/CsharpGMC/pull/234) — полный Excel READY с новым счётом и уже совпадающими реквизитами проходит прежний PlanSheet; общий legacy stage/source rule не допускает скрытого изменения статуса/цеха. Native source в том же owned snapshot, DML/FIFO/CAS/receipt/Undo сохранены. 20/20 статических, 4/4 main blobs; SDK/xUnit/live SQL/WPF не выполнены, Context7 quota. Разнотипный DML/создание строк/own inverse, atomic 2500 и прочие импорты остаются. №000/041 не изменены, claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.06 (№ 041) PARTIAL / RELEASED: [PR #233 / a0ff876e](https://github.com/xBonkx/CsharpGMC/pull/233) — Excel Материалов использует прежние строки, фильтр и renderer; exact displayed owner/observation, scoped checkpoint после render и прежний shared saver. 15/15 static, 3/3 main blobs; сборка/xUnit/live SQL/WPF не выполнены, Context7 quota. Остальные read owners и точный per-owner proof открыты. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — GRID-UNIFY-01.05 PARTIAL: обновлена проверка общего интервала поиска для КП/Материалов/Сводной; 10/10 адресных xUnit. Код приложения и статус без изменений. [Доказательства](docs/GRID_UNIFY_TODO_20261213.md).

16.12.2026 — R03 (№ 000) PARTIAL / RELEASED: [PR #232 / 5e91dab7](https://github.com/xBonkx/CsharpGMC/pull/232) — существующий полный граф количества/формул доппозиции при initial net, optional deductions и opening КС-3; переиспользован ReadGroup(allowExtraFinancialMetadata:true) с точным raw 3-key digest, проверка current pre/post-journal без включения collateral в Undo. Обычный успешный header read без дополнительных SQL, прежние DML/FIFO/CAS/receipt/inverse сохранены. 28/28 адресных статических признаков, 4/4 main blobs, 5/5 legacy/common blobs неизменны. SDK/xUnit/live SQL/WPF не выполнены. Остаток — quantity при дочернем этапе; stage/structural/full-rest gates не расширены. Статус и счётчики не изменены. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.07 (№ 041) PARTIAL / RELEASED: [PR #231 / 9b62c031](https://github.com/xBonkx/CsharpGMC/pull/231) — пассивная сверка КС-2 переиспользует общий HasLayoutBlockingEdit до poll, tab return и повторной проверки Current после SQL; explicit commit/readback и SQL/FIFO/Undo неизменны. 9/9 адресных static; сборка/xUnit/live SQL/WPF не выполнены. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md); статус/счётчики не изменены.

16.12.2026 — R46.02 (№ 033) PARTIAL / RELEASED: [PR #230 / 61f10106](https://github.com/xBonkx/CsharpGMC/pull/230) — legacy PlanSheet пропускает строки UNCHANGED с совпадающими прочими реквизитами; scoped invoice import теперь сохраняет это поведение без DML/Undo для них, с прежним full matcher и native proof. 12/12 статических сверок, 3/3 main blobs; SDK/xUnit/live SQL/WPF не выполнены, Context7 quota. Разнотипный DML/создание строк/own inverse, atomic 2500 и прочие импорты остаются. №000/041 не изменены, claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R03 (№ 000) PARTIAL / RELEASED: [PR #229 / 9114a620](https://github.com/xBonkx/CsharpGMC/pull/229) — существующий полный граф количества/формулы доппозиции с ручным итогом, ручной разбивкой и СМР по системам (обычные/особые формы, в том числе gross); точные финансовые настройки/начисления, прежние DML/FIFO/CAS/terminal receipt/Undo сохранены. 24/24 адресных статических признака, 4/4 main blobs, 5/5 legacy/common blobs неизменны. SDK/xUnit/live SQL/WPF не выполнены. Связанные legal financial metadata и quantity при дочернем этапе остаются; R04/full-rest не расширены. Статус и счётчики не изменены. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.06 (№ 041) PARTIAL / RELEASED: [29bd2768](https://github.com/xBonkx/CsharpGMC/commit/29bd2768e18889a755205bb9c7b55fa74521e788) — Excel Сводной использует прежние financial projection/renderer, exact displayed basis/observed/kinds и SQL checkpoint после render; прежний shared saver и owner guard. 29+7 static; сборка/xUnit/live SQL/WPF не выполнены. Иные read owners и точный per-owner proof остаются; статус/счётчики не изменены, №000 не затронут, claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R03 (№ 000) PARTIAL / RELEASED: [PR #228 / 6ba1438a](https://github.com/xBonkx/CsharpGMC/pull/228) — полный существующий граф количества/формулы доппозиции особой формы с ненулевым gross в sum/percent/systems, включая обычный источник связанной формулы; прежние planner/DML/FIFO/CAS/terminal receipt/Undo сохранены. 18 статических признаков, 3/3 main blobs; сборка/xUnit/live SQL/WPF не выполнены. Ручной итог/разбивка, SmrBySystem, stage/legal financial scope остаются; R04/full-rest не расширены. Статус и счётчики не изменены. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R46.02 (№ 033) PARTIAL / RELEASED: [42ef9f29](https://github.com/xBonkx/CsharpGMC/commit/42ef9f2927ff67d1c3065ed10c8942e1ff668609) — legacy UNCHANGED строки в invoice-only scoped импорте остаются без DML/audit/Undo; полный лист проверяется до/после записи, existing writer/FIFO/receipt переиспользованы. 22+14 статических сверок, 7/7 main blobs; сборка/xUnit/live SQL/WPF не выполнены. Разнотипный импорт/создание строк и atomic 2500 остаются. Статус и счётчики не изменены. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.06 (№ 041) PARTIAL / RELEASED: [17ac0fb5](https://github.com/xBonkx/CsharpGMC/commit/17ac0fb539d33bfd20a83a3ad6b7918ac1003003) — Excel сводки руководителя использует прежние финансовые расчёты и published snapshot; SQL checkpoint после render, точный mode/source/day/owner перед публикацией. 25/25 static; сборка/xUnit/live SQL/WPF не выполнены. Сводная и точный per-owner proof остаются; статус/счётчики не изменены, №000 не затронут, claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R46.02 (№ 033) PARTIAL / RELEASED: [db2f3403](https://github.com/xBonkx/CsharpGMC/commit/db2f340304022a6f3610877b879ac4eb70e676cd) — старый PlanSheet подключён к invoice-only scoped импорту с уникальным составным ключом и явными ID; перед записью повторно проверяются полный набор кандидатов и точные resolved IDs. DML/FIFO/Undo неизменны. 20+12 статических сверок, 4/4 main blobs; сборка/xUnit/live SQL/WPF не выполнены. Разнотипный импорт и атомарные 2500 остаются. Статус и счётчики не изменены. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.06 (№ 041) PARTIAL / RELEASED: [b5505b1f](https://github.com/xBonkx/CsharpGMC/commit/b5505b1f3fb92007b24e74e64e19388d319d08a4), [dcf96a8d](https://github.com/xBonkx/CsharpGMC/commit/dcf96a8d9f006c98ae7624764437ca6fcd4a2206) — Excel/PDF выдачи использует прежний print reader, SQL snapshot checkpoint после render и exact owner/visit перед публикацией. 18/18 static; сборка/xUnit/live SQL/WPF не выполнены. Остальные owned reports и точный per-owner proof открыты; статус/счётчики не изменены, №000 не затронут, claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R46.02 (№ 033) PARTIAL / RELEASED: [fbd0decb](https://github.com/xBonkx/CsharpGMC/commit/fbd0decb437bb9c85fc6401f6e30737b60003660) — existing invoice native proof после outer journal, DML/FIFO/Undo и число чтений сохранены; 10/10 static, 4/4 main blobs, сборка/xUnit/SQL/WPF не выполнены, разнотипный импорт и атомарные 2500 остаются. Статус и счётчики не изменены. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.06 (№ 041) PARTIAL / RELEASED: [1588b003](https://github.com/xBonkx/CsharpGMC/commit/1588b00369dc9cf8a37c874f8a17454ea5a8a645) — форматированный КП Excel/PDF и обычная выгрузка сметы Excel проверяют исходный SQL snapshot перед публикацией; прежние расчёты и legacy сохранены. 17/17 static, 5/5 main blobs; сборка/xUnit/live SQL/WPF не выполнены. Остальные owned reports и точный per-owner proof открыты; статус/счётчики не изменены, №000 не затронут, claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.06 (№ 041) PARTIAL / RELEASED: [ca5b27aa](https://github.com/xBonkx/CsharpGMC/commit/ca5b27aaac8dae0904b4e4f68347134b1e792666) — экспорт контроля закупок Excel/PDF и PDF заявки в цех перед публикацией проверяет собственный SQL snapshot через прежний bounded checkpoint; SQL business projection и legacy сохранены. 16/16 static, 4/4 main blobs; сборка/xUnit/live SQL/WPF не выполнены. Остальные owned exports и точный per-owner proof открыты; статус/счётчики не изменены, №000 не затронут, claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R03 (№ 000) PARTIAL / RELEASED: [PR #225 / 9d2f3620](https://github.com/xBonkx/CsharpGMC/pull/225) — edit/move независимой доппозиции при начальных стоимостях, optional deductions Р4 и imported opening КС-3. Прежние DML, CAS/FIFO/terminal receipt/Undo сохранены; 3 raw ключа — collateral текущей транзакции, не операнд Undo. Остальные writers сохраняют прежний допуск. 34/34 static, 6/6 main blobs; сборка/xUnit/live SQL/WPF не выполнены. Остаток: прямые stage_src зависимости; claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.07 (№ 041) PARTIAL / RELEASED: [315df302](https://github.com/xBonkx/CsharpGMC/commit/315df3021a68c81847cf45c021aeeb64a6db5c70) — полный fallback КП защищает живой редактор, отказ публикации не очищает квитанцию и не возобновляет очередь; прежние selection/viewport, SQL/FIFO/Undo сохранены. 12/12 static, 7/7 main blobs; SDK/xUnit/SQL/WPF не выполнены. Остаток — КС и сквозная проверка всех owners; статус и счётчики не изменены, №000 не затронут, claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — S-01 R03 (№ 000) PARTIAL: восстановлена компиляция проекта xUnit (`CS0103` в тесте копии доппозиции), 73/73 адресных теста. Продуктовый код и статус не менялись. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R25.05 (№ 015) PARTIAL / RELEASED: [0a142c2e](https://github.com/xBonkx/CsharpGMC/commit/0a142c2e59eca7bc64bc8b2cd5853709fbfc3e8d) — существующий SupplierTransition подключен к явно выбранному подмножеству независимых корней одной группы поставщика; состав обеих групп проверяется, DML и Undo сохранены. Разные ключи/группы и зависимые маршруты остаются открыты; 20 static, 741 JS model, 3/3 main blobs; SDK/xUnit/SQL/WPF не выполнены. Claim снят, №000 не затронут. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R03 (№ 000) PARTIAL / RELEASED: [aff0cef8](https://github.com/xBonkx/CsharpGMC/commit/aff0cef890e78a42f6078272a84bf9d9a569e0a4) — edit/move независимой доппозиции особой формы с ненулевой корректировкой gross и дочерним stage; разделены прежние opt-in gross/form и requireUnstaged, сохранены exact tag/gross/DS/manual/sections, старые DML, FIFO, CAS, receipt и Undo. Другие writers не получили допуск. 41/41 static, 64/64 модель допуска, 6/6 main blobs; сборка/xUnit/live SQL/WPF не выполнены. Остаток: прямые stage_src зависимости и неподдержанные legal metadata; claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R03 (№ 000) PARTIAL / RELEASED: [9eeaa668](https://github.com/xBonkx/CsharpGMC/commit/9eeaa668707790c0a7c6b91e456c1c6bdf0b20bc) — edit/move независимой доппозиции юридического черновика с дочерним stage (нулевой gross), без изменения legacy DML/формул; сохранены exact native dependency, contract/base fences, receipt и Undo. 32/32 static, 32/32 модель допуска, 4/4 main blobs; SDK/xUnit/SQL/WPF не выполнялись. Остаток: adjusted stage, фактический stage_src и неподдержанные legal metadata; claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — S-01: по указанию владельца обязательна адресная сверка старого meta.rev-маршрута с новым до нового кода; переиспользовать бизнес/DML core и менять необходимый контроль независимого сохранения. Новые запреты, guards, SQL/снимки и абстракции требуют конкретного риска; непроведённая приёмка готового кода — 500+, известный кодовый пробел — конкретное подключение в 000–099. Правила и общий промпт обновлены, статусы задач не повышены. Только документация; код/версия не менялись, сборки/тесты/SQL/WPF не запускались, полный прогон отложен до разрешённого релиза. [Правила и TODO](docs/S1_REMAINING_STEPS_20261214.md), [промпт](docs/S1_AGENT_PROMPT.md).

16.12.2026 — R03 (№ 000) PARTIAL / RELEASED: [a62e3d3b](https://github.com/xBonkx/CsharpGMC/commit/a62e3d3bfef8b95918b511ff622ef999eff6da01) — убран лишний whitelist raw extra_json/positions.formulas при shared clone; прежние SQL/DML, точный digest, peer protection, receipt/Undo сохранены. 38/38 static; SDK/xUnit/SQL/WPF не выполнены. Остаток stage/legal, claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R03 (№ 000) PARTIAL / RELEASED: [c26bf1b9](https://github.com/xBonkx/CsharpGMC/commit/c26bf1b9a071f22b3ae1fd7bf5253b65e60fb714) — native line evidence в отображённом Snapshot; edit/move связанной формулы при недоступном quantity graph, без округления исходных FLOAT и новых SQL-запросов. 37/37 static; xUnit/SQL/WPF не выполнены. Stage/legal и structural metadata/position.formulas остаются; claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R03 (№ 000) PARTIAL / RELEASED: [7a70ad25](https://github.com/xBonkx/CsharpGMC/commit/7a70ad25f9510060c11c6adb24603547a7c33503) — сохранение точных исторических цен при изменении имени/единицы доппозиции, включая shared clone и Redo. 26/26 static; xUnit/SQL/WPF не выполнены. Stage/legal и structural metadata/formulas остаются кодовым остатком; claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R03 (№ 000) PARTIAL / RELEASED: [PR #224 / main 71e8948b](https://github.com/xBonkx/CsharpGMC/pull/224) — legacy-compatible shared clone с независимыми qty/price в raw positions.formulas и отдельными точными act_lines qty/price/qty_formula. Сохранены raw maps, peer/protected links, terminal readback и own Undo/Redo; лишний derived formula dictionary удалён. 40/40 static; SDK/xUnit/SQL/WPF не выполнялись. Structural m²/import metadata, неподдержанные выражения и stage/legal остаются кодовым остатком; claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R03 (№ 000) PARTIAL / RELEASED: [PR #223 / main 9b100fee](https://github.com/xBonkx/CsharpGMC/pull/223) — штатные edit/move нестадийных доппозиций КС при ручном итоге, разбивке, СМР по системам и ненулевой корректировке особой формы. Exact native financial header, отдельный metadata-only допуск, gross intent/readback и terminal proof, прежний FIFO/Undo. 41/41 static; SDK/xUnit/SQL/WPF не выполнялись. Stage/legal и структурные metadata/formulas остаются кодовым остатком; claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R03 (№ 000) PARTIAL / RELEASED: [PR #222 / main e0b649df](https://github.com/xBonkx/CsharpGMC/pull/222) — штатные правка/перенос доппозиции особой формы без корректировки и ручной разбивки, точный tag/VAT, native DS после журнала, прежние FIFO и Undo; отдельный допуск не открывает add/delete/quantity. 47/47 static; SDK/xUnit/SQL/WPF не выполнялись. Корректировки/ручная разбивка/этапы и несовместимые structural metadata/formulas остаются кодовым остатком; claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R03 (№ 000) PARTIAL / RELEASED: [PR #221 / main 585550db](https://github.com/xBonkx/CsharpGMC/pull/221) — точная собственная отмена/повтор обычного shared copy-on-write доппозиции КС с сохранением исторической цены, защищённых ссылок, native qty/order, terminal receipt/readback и scoped history. 30/30 static; SDK/xUnit/SQL/WPF не выполнялись. Особые/этапные формы R06/R07 и несовместимые structural metadata/formulas остаются кодовым остатком; claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R09.05 (№ 006) PARTIAL / RELEASED: [d967d7df](https://github.com/xBonkx/CsharpGMC/commit/d967d7df8ec0cb8b6d52ca5eb08040924ac3ad71) — источник полного КП до первого target: СМР/процент/транспорт/ПНР и калькулятор Материалов, выбранные пропорциональные суммы в одной транзакции/receipt/Undo; чужая независимая статья сохраняется. 58/58 static, 9/9 main blobs; сборка/xUnit/SQL/WPF не выполнялись. Связанные/защищённые формы остаются кодовым остатком; claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 11:15 — GRID-UNIFY-01.10 PARTIAL: сброс порядка не продолжает перестановку и не очищает настройки нового профиля, если профиль сменился в синхронном событии. 26/26 адресных, кросс-сборка без ошибок. [Проверки](docs/GRID_UNIFY_TODO_20261213.md#grid-check-1612-11-15).

16.12.2026 — R09.05 (№ 006) PARTIAL / RELEASED: [c49386b7](https://github.com/xBonkx/CsharpGMC/commit/c49386b7744a6dbd0975a916af7c906228a70c5a) — комбинированный калькулятор независимого этапа (cost/client/note + итог полного КП, один receipt/Undo), 35/35 static, 6/6 main blobs; сборка/xUnit/SQL/WPF не выполнялись. Защищённые/связанные формы и зависимый полный КП остаются кодовым остатком; claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R09.05 (№ 006) PARTIAL / RELEASED: [25e61ec0](https://github.com/xBonkx/CsharpGMC/commit/25e61ec0f69aba8b670785e4f0a51e5f60ef3bf6) — точная native материальная база денежного этапа в исходном digest и терминальном readback; 10/10 static, 4/4 main blobs; SDK/xUnit/SQL/WPF не запускались. Защищённые/связанные формы, зависимый полный КП и комбинированный транспорт этапа остаются кодовым остатком; claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R03 (№ 000) PARTIAL / RELEASED: [78d66e80](https://github.com/xBonkx/CsharpGMC/commit/78d66e80bbff9baa8a057d2475044228f645f91c) — аудит shared copy-on-write clone: подтверждены точный порядок native изменений forward receipt (qty исходной позиции, extra_clone строки КС, extra_name/unit/qty/price/number акта, сдвиг root order +1), новый native ID с пустым номером/out_of_kp=1, перенос собственной строки КС на новый ID с сохранением qty/id и отдельной исторической цены, очистка старого агрегата только при shared peers, change_log/audit; зафиксирован контракт будущих обратной операции/Undo/Redo (точный swap receipt changes, проверка postimage/witness, возврат строки и её исторической цены на старый ID, восстановление qty/order, guarded удаление неиспользуемого нового ID, exact readback/history/scoped UI). Код не изменялся; сборка/xUnit/live SQL/WPF не выполнялись. Обратимость смены ID, особые формы R06/R07 и приёмка R65–R76 остаются; claim s01-r03-clone-undo-1612-2f6c снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R43.02 (№ 030) PARTIAL / RELEASED: [PR #219 / main 34088311](https://github.com/xBonkx/CsharpGMC/pull/219) — повторная пакетная сверка исторических ссылок на физически удалённые ID людей/авто перед COMMIT. 18/18 static, 1024/1024 model, 3/3 main blobs; SDK/xUnit/live SQL/WPF не выполнены. Scoped Person/Car owner/manifest/FIFO/receipt/Undo отсутствуют, общие механизмы заняты; не CODE READY, claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

- **S-01 / R31.02 (№020), 16.12.2026:** [PR #220](https://github.com/xBonkx/CsharpGMC/pull/220), `f71e7e69`: удаление независимых допзакупок при локальных подписанных КС с точной проверкой сохраняемых подписанных данных до DML и после записи журнала. PARTIAL: остаются исторические владельцы AGR10. 45/45 статических сверок, 5/5 файлов main; сборка/xUnit/SQL/WPF не выполнялись. Claim снят.

16.12.2026 — R32.01 (№ 021) PARTIAL / RELEASED: [main 57454734](https://github.com/xBonkx/CsharpGMC/commit/57454734e05c7dede8032a1bf5fbc21076f15bfa) — exact owned procurement scalar/group/mixed native proof after journal INSERT, including unchanged/inverse; 21/21 static, 5/5 main blobs, SDK/xUnit/live SQL/WPF not run. Remaining: 2500-row atomic scope/admission R60.04 (998/1000 cap); claim released. [Evidence](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.06 (№ 041) PARTIAL / RELEASED: [PR #218 / main a87c345c](https://github.com/xBonkx/CsharpGMC/pull/218) — КС-2/КС-3/ВОР и групповой отчёт повторно проверяют исходный SQL-снимок после подготовки файла; финальный UI guard и rename в одном Dispatcher turn. 18/18 статических признаков, 7/7 main blobs; SDK/xUnit/SQL/WPF не запускались. Остаток: остальные owned exports и точное доказательство независимых уведомлений. Claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 09:44 — R59.06 PARTIAL: при выгрузке КС-2/КС-3/ВОР из owned режима финальная проверка владельца и публикация файла в одной Dispatcher-операции. 306/306 адресных, обе сборки; живые SQL/WPF не запускали. [Проверки](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-0930-act-export).

16.12.2026, 09:40 — S-01 PARTIAL: R03 № 000 подтверждает копию доппозиции и новый native ID после журнала; R10.03 возвращает штатную точную правку СМР одной системы в допустимом договоре/допсоглашении с собственным Undo. 295/295 адресных xUnit, обе сборки; живые SQL/WPF не запускали. [Проверки](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-0930-clone-system).

16.12.2026 — R60.03 (№ 042) PARTIAL / RELEASED: [PR #217 / main 2158de14](https://github.com/xBonkx/CsharpGMC/pull/217) — SQL ограничивает формулы КС прежним пределом 1024 UTF-16 единиц с явным отказом при превышении; ordered TOP-сентинелы ограничивают граф этапов без усечения допустимого состава. 14/14 статических признаков, 4/4 main blobs; SDK/xUnit/SQL/WPF/замеры не выполнялись. Связанные юридические/финансовые owner/receipt маршруты R07.05/R60.02 открыты; claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R31.02 (№ 020) PARTIAL / RELEASED: [PR #215 / main 5ba50e94](https://github.com/xBonkx/CsharpGMC/pull/215) — независимое удаление допзакупок при черновиках КС и договорной сумме этапа, точный SQL FLOAT/NULL stage_sum сохраняется до COMMIT; создание/редактирование и signed guard неизменны. 27/27 static, 5/5 main blobs; SDK/xUnit/SQL/WPF не запускались. Остаток: защита исторической проекции подписанной КС при legacy-паритете (R54.06); claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R08 (№ 005) PARTIAL / RELEASED: [draft PR #216](https://github.com/xBonkx/CsharpGMC/pull/216), head `3859732a` — подготовлено создание особой КС с exact tag/VAT и терминальной проверкой после журнала; 17/17 статических признаков, сборка/SQL/WPF не выполнены. Не в main: точечный dispatch в SqlWriteExecutor занят claim №000, Р4/связанные сценарии открыты. Claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 09:30 — R03 № 000 и R24.02 PARTIAL: обратимая правка/перенос доппозиции КС подтверждаются после записи журнала; очистка одиночного «Факта по счёту» через ПКМ/клавиши сохраняет NULL и Undo. 252/252 адресных, обе сборки; живые SQL/WPF не проверены. [Проверки](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-0930).

16.12.2026 — R60.03 (№ 042) PARTIAL / RELEASED: [main d4b1bd21](https://github.com/xBonkx/CsharpGMC/commit/d4b1bd21587febdab1f2c9e5f2e07edac9a2c60b) — SQL guard пяти MAX полей stage allocation, единый retained formula byte budget между пакетами, ранний учёт разделов. Статическая сверка, 2/2 main blobs; новая xUnit-регрессия/SDK/SQL/WPF не запускались. Связанные финансовые и этапные формы с bounded atomic writer/receipt остаются кодовым остатком; claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R08 (№ 005) PARTIAL / RELEASED: [PR #214 / main 9926d487](https://github.com/xBonkx/CsharpGMC/pull/214) — scoped удаление проверенного черновика особой КС-2 с native gross adjustment и проверкой неизменности тега/правил/НДС после каскада. 12/12 статических признаков, 4/4 main blobs; SDK/xUnit/SQL/WPF не запускались. Создание особых форм и неподдерживаемые финансовые/этапные составы остаются кодовым остатком; claim снят, не CODE READY. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R31.02 (№ 020) PARTIAL / RELEASED: [PR #213 / main 73e970b9](https://github.com/xBonkx/CsharpGMC/pull/213) — точный исходный порядок затронутых систем и проверка опустевшего раздела после удаления; 15/15 статических проверок, .NET/SQL/WPF не запускались. Особые этапы и допуск owner остаются кодовым остатком; claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R62.04 (№ 043) PARTIAL / RELEASED: 22/22 адресных статических признака существующих SQL guards/manifest/ACL diagnostics/bulk проверены. Известный кодовый остаток — обязательный fail-closed restricted principal contract R62.03/.04 для внешних/старых клиентов; диагностический review не запрещает привилегированный обход. Код/статусы родителя без изменений, не CODE READY; SDK/SQL/WPF не запускались, claim снят. [Доказательства и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R63.07 (№ 044) PARTIAL / RELEASED: [PR #212 / main d857da47](https://github.com/xBonkx/CsharpGMC/commit/d857da476e13cf8924ea24e3027ff2ac55a12485) — CLI проверяет legacy admission до проекции/объявления готовности записи; trash roundtrip захватывает guarded revision до исходного снимка. 4/4 static, 4 RED до исправления, 2/2 main blobs; сборка/xUnit/live SQL/WPF не выполнены. Не передано в 500+: контракт restricted runtime principal/запрета внешнего старого writer (R62.03/.04) ещё не завершён; claim снят. [Подробности](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R60.06 (бывший № 042 → № 500) CODE READY / передан основному агенту на приёмку: [4162f25c](https://github.com/xBonkx/CsharpGMC/commit/4162f25c2327221722fd231a14b6b79d09295682). Полный общий lock budget/atomicity mechanism подтверждён: 20/20 статических условий, 9/9 актуальных blobs, без изменения кода; SDK/xUnit/live SQL/WPF/замеры не выполнялись. R60.01–.05 открыты. [Карточка передачи](docs/S1_REMAINING_STEPS_20261214.md#500999-код-завершён--ожидает-приёмки-основным-агентом). Claim снят, рабочая БД/версия/релиз без изменений.

16.12.2026, 09:15 — GRID-UNIFY-01.10 PARTIAL: общий сброс ширины столбцов теперь прекращает изменение и не перезаписывает настройки, если профиль сменился в синхронном callback. 60/60 адресных xUnit, кросс-сборка без ошибок. [Проверки](docs/GRID_UNIFY_TODO_20261213.md#grid-check-1612-09-15).

16.12.2026 — S-01: введена передача CODE READY в № 500–999: код и кодовые зависимости готовы, остаётся фактическая приёмка. Отсутствие стенда не удерживает реализацию в 000–099 и не является BLOCKED для готового кода; известные кодовые пробелы остаются обязательным остатком. Приёмка основным агентом после готовности обязательной реализации в пределах разрешений. Массового повышения статусов не было. Только документация; код/версия не менялись, сборки/тесты/SQL/WPF не запускались, полный прогон отложен до отдельно разрешённого релиза. [Правило передачи](docs/S1_REMAINING_STEPS_20261214.md), [общий промпт](docs/S1_AGENT_PROMPT.md).

16.12.2026 — R59.08 (№ 041) PARTIAL / RELEASED (s01-r5908-history-compare-1612-4d6e): [70a67d59](https://github.com/xBonkx/CsharpGMC/commit/70a67d590338c9fda3e15b887a280e4b89be4c0a) — HistoryWindow/CompareDialog: повторная проверка request/cursor и render/filter generation после rebind, export только после готовой проекции и повторного admission до rename. 17/17 static checks; сборка/xUnit/live SQL/WPF не выполнены, остальные владельцы R59.08 открыты. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 09:13 — S-01 PARTIAL: подтверждение ПНР обычного юридического приложения с исходным ks3_initial_net и правка «Закуп СМР» группы поставщика Сводной проходят существующий путь обработки с точным readback после журнала и собственным Undo. 481/481 адресных xUnit, обе сборки; живые SQL/WPF не запускали. [Проверки](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-0913).

16.12.2026 — R63.08 (бывший № 044 → № 1153) закрыт по реализации и статической сверке: [доказательство f57317d3](https://github.com/xBonkx/CsharpGMC/commit/f57317d37899d7691149102bdc7a11dc4a2b176b). Текущие owned startup/read/refresh/export/write routes не используют глобальный meta.rev: pinned nonce/target/epoch, Snapshot/cursor и local transaction/receipt, legacy entrypoints отказывают до SQL. 45/45 статических признаков, ранее опубликованная матрица и delta сверены; продукт/тесты не переписывались. SDK/xUnit/live SQL/WPF не выполнялись; R59.06 freshness, R63.07, R62.03/.04, недостающие writers и стенд остаются открыты. R63/родительские статусы не повышены; claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.08 (№ 041) PARTIAL / RELEASED (s01-r5908-legal-modal-1612-c81f): [8eb8650d](https://github.com/xBonkx/CsharpGMC/commit/8eb8650dea223718f655c117bb4a125a1c4ab59c) — legal/PDF modal continuations привязаны к исходному visit/snapshot; late open/dispatch/enable блокируются, подтверждённые receipts сохраняются до точного readback, recovery не повторяет DML. 15/15 static checks, сборка/xUnit/live SQL/WPF недоступны. R59.08 открыт для остальных владельцев. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.07 (№ 041) PARTIAL / RELEASED (s01-r5907-cost-editor-1612-4c8f): [PR #211 / main 537224e8](https://github.com/xBonkx/CsharpGMC/pull/211) — standalone Себестоимость: защита живого редактора пяти grids до refresh/filter/rebind, idle row-only readback и блокировка stale writes до сверки. 19/19 static, 4/4 main blobs; сборка/xUnit/live SQL/WPF недоступны. КС и full-publication fallback EstimateView остаются. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 09:00 — сборка восстановлена: оба режима запуска используют один конструктор журнала ошибок, собственный lease сохранён. R09.05 PARTIAL: штатный StageTarget сверяет точные суммы/исходные данные после записи журнала, до COMMIT. 308/308 адресных, обе сборки; живые SQL/WPF не проверены. [Проверки](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-0900).

16.12.2026 — R59.08 (№ 041) PARTIAL / RELEASED (s01-r5908-card-1612-2303-5c1e): [44e2c9fb](https://github.com/xBonkx/CsharpGMC/commit/44e2c9fb8f4daea6307991c6901d36658f5c3802) — карточка реквизитов закрепляет visit перед чтением и после WPF rebind/enable; неподтверждённое отображение отзывается без потери pending receipt, поздние legacy Save/Back/Browse не публикуются. 16 static checks, 28 ordered anchors, 5 baseline/mutation rejects; сборка/xUnit/live SQL/WPF недоступны. Полный R59.08 открыт, статусы/счётчики без изменения. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R62.06 (бывший № 043, № 1152) CODE READY по реализации и статической сверке: [код e86ef811](https://github.com/xBonkx/CsharpGMC/commit/e86ef8115def3d6791544d36395b332f1e3d116b). Owned process закрепляет target/full nonce, launch epoch/tracking generation/floor; повторный допуск не открывает другую базу и legacy, live Snapshot/missing-operation admission проверяют поколение в прежних SQL batches, terminal receipts сохранены. 35/35 static; SDK/xUnit/live SQL/WPF/reconnect не выполнены. R62.03/.04, R63.07/.08, R72.03 и приёмка остаются. Claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).


16.12.2026 — R59.07 (№ 041) PARTIAL / RELEASED (s01-r5907-shipment-refresh-1612-83af): [PR #210 / main 17b14d34](https://github.com/xBonkx/CsharpGMC/pull/210) — Выдача: focus-independent editor fence for refresh/filter/cache/reuse, exact full/sparse publication and pending receipt/idle row settlement. 23/23 static checks, 7/7 main product/test blobs and merged pattern verified. Build/xUnit/live SQL/WPF unavailable. Standalone costs, KS and estimate full-publication fallback remain open. [Evidence](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R38.02 (№ 025 → 1151) закрыт по реализации и статической сверке: [PR #209 / 4686b34b](https://github.com/xBonkx/CsharpGMC/pull/209). Перенос между разделами того же документа: допустимые КП/main/dop, меню/Ctrl+M, реальные корни drag (m²) и Материалы используют существующий native original, FIFO, атомарный writer, receipt/readback и own inverse без legacy fallback. 24/24 адресных static; SDK/xUnit/live SQL/WPF недоступны. R38 и родительские статусы без повышения, приёмка отдельно. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R63.01 (бывший блок № 044, № 1150) закрыт по реализации и статической сверке: [startup bcc907e6](https://github.com/xBonkx/CsharpGMC/commit/bcc907e64eed83a124fcc8caec5c8f5f3b797d78), [проверенный срез 1f56f834](https://github.com/xBonkx/CsharpGMC/commit/1f56f834f620c44aebbf599e36535bb16476a8ca). Явный owned startup и существующие navigation guards исключают возврат к legacy writer; 46/46 static, продукт/тесты не изменены, SDK/xUnit/live SQL/WPF не выполнялись. Родитель R63 и приёмка открыты; микро-ID перенесён в 1000+, claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.07 (№ 041) PARTIAL / RELEASED (s01-r5907-buy-refresh-1612-c29f): [PR #208 / main 43ad535e](https://github.com/xBonkx/CsharpGMC/pull/208) — Закупки: focus-independent editor fence for poll/filter/full and sparse readback/cache lifecycle, idle row settlement and reentrant publication guard. Confirmed receipt retained; no SQL/FIFO/replay changes. 27/27 static checks, 8/8 main product/test blobs and merged pattern verified. Build/xUnit/live SQL/WPF unavailable. Other owners and estimate full-publication fallback remain open. [Evidence](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R62.01 (бывший № 043, № 1149) CODE READY по реализации и статической сверке: [код bcc907e6](https://github.com/xBonkx/CsharpGMC/commit/bcc907e64eed83a124fcc8caec5c8f5f3b797d78). Явный owned startup передаёт один admitted transport, полный cursor/nonce и общую навигацию из одного Snapshot в MainWindow; изоляция профиля, без legacy Undo/чтения/redirect/update. 23/23 адресные static checks; SDK/xUnit/живые Windows, SQL/WPF не выполнены. Родитель R62, R63 и приёмка стенда открыты. Claim снят. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.06 (№ 041) PARTIAL / RELEASED: [PR #207 / 0d04a4c8](https://github.com/xBonkx/CsharpGMC/pull/207) — контроль закупок XLSX/PDF и заявка в цех: staged-файл публикуется только после проверки исходного UI owner; legacy и SQL неизменны. 21/21 static, 2/2 main blobs; SDK/xUnit/live SQL/WPF недоступны. Прочие read owners и SQL freshness/стенд открыты. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R58.06 (№ 040) PARTIAL / RELEASED: [PR #206 / 218f552d](https://github.com/xBonkx/CsharpGMC/pull/206) — КС-2: отдельная retention basis отображённой истории при полном/фоновом восстановлении, без нового SQL-запроса и replay; 21/21 static, 2076/2076 независимых JS случаев (не xUnit). SDK/SQL/WPF недоступны; прочие owners и живая приёмка открыты. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R59.07 (№ 041) PARTIAL / RELEASED (s01-r5907-active-edit-1612-b8e3): [PR #205 / main 611929a3](https://github.com/xBonkx/CsharpGMC/pull/205) — focus-independent existing editor fence at EstimateView reload/cache transfer and delta entry/selection restore; mandatory readback/retry and explicit full publication preserved. 13/13 static checks, 5/5 main blobs; build/xUnit/live SQL/WPF unavailable. Remaining procurement/other owners and full publication fallback proof open. [Evidence](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 08:40 — R24.01 PARTIAL: changed группа закупочных цен Материалов повторно подтверждает точную цену/формулы/владельца/состав после записи журнала, до COMMIT. 386/386 адресных, обе сборки; живые SQL/WPF не проверены. [Проверки](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-0830-materials).

16.12.2026, 08:30 — S-01 PARTIAL: R09.05 проверяет нативные материалы исходника и этапа; R38.06 подтверждает финансовые поля переноса после журнала; R10.04 исправил ложные ошибки в тестовой модели SqlClient. 343/343 адресных xUnit, две сборки, живой SQL/WPF не запускали. [Проверки](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-0830).

16.12.2026 — R60.01 (№ 042) PARTIAL / RELEASED (s01-r6001-cell-budget-1612-c27f): [63a9576a](https://github.com/xBonkx/CsharpGMC/commit/63a9576a548f6c7cf89fc3273bc7256c838a402c) — note/numeric/procurement payloads prepared on demand inside existing 16 MiB canonical intent preflight; mixed import/logical parts yielded into outer intent before scope construction; exact originals, companion dependencies, atomicity and caps unchanged. Product +103/-81, Pilot +33; 19/19 static source checks, independent arithmetic boundary 8×1M UTF-16 accepted / ninth exceeds cap (not runtime). Added read-only preparation probes for note/procurement/mixed rejection before invalid tail and absent journal. Context7 quota exhausted; [Microsoft Learn yield](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/statements/yield) verified. SDK/compiler unavailable, git checkout DNS blocked; build/xUnit/Pilot/live SQL/WPF/measurements not run. Full upstream cell route matrix and runtime remain open; no production DB, DDL, activation, release or version changes. Claim released. [Критерии и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 08:15 — GRID-UNIFY-01.10 PARTIAL: обычное меню столбцов при замене профиля в callback не продолжает команду на оставшихся столбцах и не сохраняет старую видимость. 53/53 адресных xUnit, кросс-сборка без ошибок. [Проверки](docs/GRID_UNIFY_TODO_20261213.md#grid-check-1612-08-15).

16.12.2026 — R04 (№ 001) PARTIAL / RELEASED (s01-r04-delete-terminal-1612-c83d): direct and mixed extra deletion now verify exact native cascade after the existing provisional journal INSERT; [5fc12524](https://github.com/xBonkx/CsharpGMC/commit/5fc12524b0da4a03200e0ff0235898ea272c9804), [970f0149](https://github.com/xBonkx/CsharpGMC/commit/970f01491bea82c4309d1ebfe7925a8fe736f477). Product +23/-4, tests +65/-14; 26/26 static, 6 main files. No SDK/xUnit/SQL/WPF; special/manual/stage routes, structural history and acceptance remain. No working DB, DDL, activation, release. [Критерии и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 08:00 — R55.04 PARTIAL: одиночная правка выдачи `SetQty` подтверждает точный остаточный источник и пару строка/движение после последней записи до COMMIT; 847/847 адресных и обе сборки, живой SQL/WPF не запускали. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-08-00-issue).

16.12.2026 — S-01: по указанию владельца рабочий TODO разделён по конечным стадиям: 000–099 обязательная реализация до переноса на изолированный стенд; 100–199 улучшения без блокировки переноса; 300+ аудит/обкатка, 400+ отдельно разрешённое внедрение; выполненное физически вынесено в 1000+. R-ID, claims, критерии и доказательства сохранены; статусы не повышены. Только документация, код/версия не менялись, сборки/тесты/SQL/WPF не запускались; полный прогон отложен до разрешённого релиза. [Порядок и граница готовности](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 08:00 — S‑01 PARTIAL: интегрирован проверенный пакет R09.05, R16.04, R22.06, R24.01, R25.02, R27.02, R36.06, R44.05; отдельно устранено устаревшее выделение/прокрутка Сводной GRID. 608/608 адресных xUnit, App.Checks и Pilot.E2E скомпилированы; живые SQL/WPF, нагрузка, cutover и выпуск не запускались. [Проверки](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-08-00).

16.12.2026 — R10.04 PARTIAL / RELEASED (s01-r1004-terminal-1612-b79d): [PR #199](https://github.com/xBonkx/CsharpGMC/pull/199) merged `8c127b4a`; SAFE mode native postimage after terminal journal and exact transport_note collateral. Product +31/-7, tests +36/-8; 32 source checks, 56 model cases, 5/5 merge patches verified, peer changes preserved. No SDK/xUnit/CI/live SQL/WPF. Full reversible conversions and parity acceptance open; no working DB/DDL/release. [Критерии](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R06.03 PARTIAL / RELEASED (s01-r0603-special-smr-1612-b71c): [b0162504](https://github.com/xBonkx/CsharpGMC/commit/b0162504ab57d2839c14accadbc0e53156930cca), [66aa9ef0](https://github.com/xBonkx/CsharpGMC/commit/66aa9ef041beb4acbe043f122964bf05ad48721e) in main; special positional SMR uses complete existing native graph, DS/line membership proof and terminal post-journal verification; historical rates, tag fence, FIFO/inverse reused. +61/-10 product, +159/-6 tests. 39/39 static, 4/4 main blobs. No SDK/checkout/CI/live SQL/WPF/measurements. Adjusted/excluded forms, manual/linked cases outside reviewed graph and real acceptance remain open. No working DB, DDL, activation or release. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R10.03 PARTIAL / RELEASED (s01-r1003-system-1612-0730-c9f2): [9678c151](https://github.com/xBonkx/CsharpGMC/commit/9678c15102c2730ab95a422311eab65958abdc05) merged main; existing direct amount proof after generic journal INSERT before COMMIT (changed: no added roundtrip; recorded no-op: bounded final read); same FIFO/CAS/receipt/inverse. +39/-13 product, +25/-7 tests. 20/20 static, 4/4 main blobs, no SDK/checkout/CI/live SQL/WPF/measurements. Linked legal/stage forms and full acceptance remain open. No working DB, DDL, activation or release. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R22.02 PARTIAL / RELEASED (s01-r2202-formula-editor-1612-83d6): [PR #196](https://github.com/xBonkx/CsharpGMC/pull/196), [PR #198](https://github.com/xBonkx/CsharpGMC/pull/198) merged; exact edit generation and pinned reference candidate after WPF events; one arithmetic Parse, SQL/FIFO unchanged. 31 source checks, 128 independent JS combinations, no build/xUnit/live SQL/WPF; linked/derived graph dependencies remain. [Критерии и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R08.02 CODE DONE (статическая сверка, без сборки/тестов): owned Create КС-2 идёт через SqlActLifecycleCommand.CreateOwnedSchema32 с точным Snapshot, общим FIFO/receipt/readback и нативным peer/header witness до/после DML и аудита; другое приложение открывается своим owner-окном, особые/этапные формы остаются в R06/R07, живая приёмка — R65–R76; сборка/xUnit/SQL/WPF не выполнялись; рабочая БД/версия/релиз без изменений.

16.12.2026, 07:00-WAIT — S-01 PARTIAL: R16.04, R22.06, R25.02, R27.02, R36.06, R44.05. Семь независимых доработок зафиксированы, ждут сверки поверх новой версии main. [Проверки](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-07-00-wait).

16.12.2026 — R08.12 CODE DONE (статическая сверка, без сборки/тестов): переход сохранённой КС-3 → связанная КС-2 в owned Snapshot сверяет точный ActInfo, группу/дату и строки (печатную и редактируемую проекции); общий KsWorkspaceProjection/KsGroupReport отклоняет дубли и согласует дату/НДС. Живой стенд, Python parity и подписанные формы остаются в R65–R76; сборка/xUnit/SQL/WPF не выполнялись; рабочая БД/версия/релиз без изменений.

16.12.2026 — R11.05 PARTIAL / RELEASED (s01-r1105-markup-proof-1612-b4e8): [PR #197](https://github.com/xBonkx/CsharpGMC/pull/197) merged `20b33e25`. Legacy exact decimal-zero skip, grouped markup membership proof after business/audit DML in same SQL command; bounded group transport, no new round trip. +52/-14 product, +27/-0 tests. 30 static checks, 14 independent JS membership models, 6 main blobs. No SDK/xUnit/CI/live SQL/WPF/measurements; full bulk scope and other financial routes, linked effects and terminal generic journal acceptance remain open. No working DB, DDL, activation or release. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R52.04 PARTIAL / RELEASED (s01-r5204-schema-constraints-1612-b821): [PR #193](https://github.com/xBonkx/CsharpGMC/pull/193), [PR #194](https://github.com/xBonkx/CsharpGMC/pull/194) merged; generated identities and native root/system/header storage review, SQL/DDL unchanged. Fixture DDL static 174/174 types, 133/133 lengths/nullability, 18/18 text widths. Real restored schema, SDK/xUnit/CI/live SQL/WPF unavailable. [Критерии и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R05.05 PARTIAL / RELEASED (s01-r0505-native-finance-1215-2208-a7e4): [main readback](https://github.com/xBonkx/CsharpGMC/commit/88346098ff6563e39eb445ca9cc1cb988886dd75), [native peer comparison](https://github.com/xBonkx/CsharpGMC/commit/508c4d662294e62e7593500c9af29217cdb33f9f), [rollback-only Pilot regression](https://github.com/xBonkx/CsharpGMC/commit/b8a3080bce12e405332a4a77dddc7926ee1e4aa0). Exact frozen historical material/work rate readback within existing Snapshot; unchanged SQL command count, journal and locks. Product +60/-6, tests +87/-2. 35 source conditions (corrected existing alias assertion), 38 independent JS cases, 7 main blobs verified. SDK/compiler/checkout/CI/live SQL/WPF unavailable; xUnit/Pilot not executed. Connected graph and special/stage evidence remain open; working DB/release/cutover untouched. [Критерии и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R60.05 PARTIAL / RELEASED (s01-r6005-bounded-stage-1612-0715-f8d2): [PR #195](https://github.com/xBonkx/CsharpGMC/pull/195) merged `b45e279c`; 5000-row + 4 194 304 UTF-16 code-unit staging buffer (wide singleton retained), exact index/parent and original SQL transaction; +30/-9 product, +52/-7 tests. 15 source checks, 10 JS model cases, 6 main blobs; no SDK/xUnit/CI/live SQL/WPF/measurements. Full structural/import coverage and real capacity/rollback/latency acceptance remain open. No working DB, DDL, activation, release or generated-ID changes. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R06.04 CODE DONE (статическая сверка, без сборки/тестов): точная сырая запись ks3_optional_deductions:v1 (удержания) входит в снимок и дайджест КС-3 и сверяется ordinal до/после DML и бизнес-аудита наряду с opening marker; лишнего SQL-запроса нет, парсер общий. a6a4ef9a. Этапные формы остаются в R07.03/R07.05, живая приёмка R65–R76; сборка/xUnit/SQL/WPF не выполнялись; рабочая БД/версия/релиз без изменений.

16.12.2026 — R56.04 PARTIAL / RELEASED — s01-r5604-generated-proof-1612-c71e. 16.12 PARTIAL — [da4f109a](https://github.com/xBonkx/CsharpGMC/commit/da4f109a4db7026a9566232e0ec5612c3eac3eea), [194b8b36](https://github.com/xBonkx/CsharpGMC/commit/194b8b36a3d1e3721d337eb49fea3bb591da14ef), [3e8f856e](https://github.com/xBonkx/CsharpGMC/commit/3e8f856e2de34004c9c9b807b918b33d132b43f2), [4d5911f2](https://github.com/xBonkx/CsharpGMC/commit/4d5911f2f49d75e21506e1bd38e870ce89e29354): общий generated-ID artifact проверяет ограниченный фактический набор ID в одном проходе, exact result shape/length до получения byte[] и лимит перед journal INSERT; Excel использует точный размер прежнего graph proof. Root/component Create при явно установленном owned fixture slot привязывает физический ID к operation/session/epoch/hash/nonce, а обычная и journal-only квитанции сверяют его с native ID и деревом в существующем readback. Undo проверяет предыдущий exact hash/ID; в history хранится компактный identity вместо полного intent. Реальный executor переносит существующий финальный native proof Create/Delete после journal INSERT перед COMMIT; сохранены locks, FIFO, число round trips, v1 receipt/feed и прежний fixture без слота (не считается защищённой квитанцией). Новые SQL result sets и metadata probe не измерялись. 28/28 source assertions, 618/618 независимых JS model checks формата/отказов (не C# тесты), включая 100000 ID. Existing xUnit/Pilot расширены, включая rollback-only owned journal trigger; НЕ собраны и НЕ запущены: SDK/csc/msbuild отсутствуют, git/SDK DNS недоступен, push CI runs/status пусты, разрешённый live SQL/WPF отсутствует. Context7 quota exhausted; [Microsoft Learn GetBytes](https://learn.microsoft.com/en-us/dotnet/api/microsoft.data.sqlclient.sqldatareader.getbytes?view=sqlclient-dotnet-core-6.1) сверена. Остальные structural/service owners, защищённый live proof, concurrency/Undo/rollback и производительность не закрыты. Рабочая БД, DDL execution, версия и релиз без изменений. Claim s01-r5604-generated-proof-1612-c71e освобождён (PARTIAL).

16.12.2026 — R63.07 PARTIAL / RELEASED (s01-r6307-reference-publish-1612-0710-c4a9): [PR #190](https://github.com/xBonkx/CsharpGMC/pull/190) merged `ed0e5c9f`; legacy Company/Tags revision consumed before dispatch and cleared on denied read/require, no SQL/scoped changes. 10/10 source checks, SDK/xUnit/CI/live SQL/WPF unavailable. [Критерии и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R60.02 PARTIAL / RELEASED (s01-r6002-smr-bounded-2c7d): [PR #192](https://github.com/xBonkx/CsharpGMC/pull/192) merged `39e373fa`. Existing scoped SMR limits now bound first SQL result and individual formula transport, exact false membership count; best-effort Cancel on rejected read, original calculations unchanged. +57/-11 product, +74/-0 tests. 29 source checks, 56 independent model cases, 2/2 main blobs; SDK/CI/live SQL/WPF unavailable. Full related graph capacity and actual resource evidence remain open. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — R60.01 PARTIAL / RELEASED (s01-r6001-bounded-intent-1612-b7e3): [aa708a1d](https://github.com/xBonkx/CsharpGMC/commit/aa708a1d7ed106dd292339c223a59278d931e505), [d9ce2407](https://github.com/xBonkx/CsharpGMC/commit/d9ce24079f8f3d6e72b2d95632824873e2764231). Exact 16 MiB canonical intent preflight before accumulation; unchanged wire/caps/receipt. 15 static + 802 independent JS checks; SDK/xUnit/SQL/WPF/measurements unavailable. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 07:00-HOLD — S-01 PARTIAL: R07.04, R11.06. Подтверждённая граница допуска исторических цен и связанных итогов. [Проверки](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-07-00-hold).

R63.01 — PARTIAL / RELEASED (s01-chat-r6301-shell-entry-8f29): sticky owned nonce, guards delayed/cached page, object/stage navigation and legacy updater; code +34/-9, tests +50/-0, 16/16 static checks. R62.01 owned startup lease → MainWindow remains blocked, SDK/checkout/CI/live SQL/WPF unavailable; no working DB, release or cutover. [Evidence](https://github.com/xBonkx/CsharpGMC/commit/37086da9e7b48a130084765946be01087320601a).

﻿15.12.2026 — R06.05, R08.05, R08.06 CODE DONE (статическая сверка, без сборки/тестов): SmrBySystem_Changed для допущенной особой формы идёт через scoped SqlActAdjustmentCommand.BySystem (точный FormEvidence, DML только smr_by_system + change_log); подписание/снятие подписи КС-2 закрыты для обычной, связанной и особой формы с точным native pre/post-контролем и аудитом. 27def7f5. Этапные формы относятся к R07.03/R07.05; сборка/xUnit/SQL/WPF и живая приёмка не выполнялись; рабочая БД/версия/релиз без изменений.

15.12.2026 — R52.04 PARTIAL / RELEASED (s01-r5204-schema-native-9c2f): [PR #188](https://github.com/xBonkx/CsharpGMC/pull/188) merged `a31cc8b2`. Exact native owner/nullability/timestamp and disk-based key shape in existing diagnostic. +37/-14 product, +81/-6 tests. 19 source checks, 24 synthetic DDL matches, 53 JS model cases; 2/2 main blobs. SDK/CI/approved actual restored copy unavailable; no live SQL/WPF/DDL/release. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — IN PROGRESS / CLAIM: R58.06 — s01-r5806-feed116-1612 (main; estimate КП and КС-2 forced/idle changed-window refresh history-basis guard: HistoryLost must clear the local scoped Undo/Redo only after settled publication and before new originals/cursor, no new SQL round trips/DDL/writer; focused source/unit test only, no other agents' owners, no live SQL/WPF/Pilot run).

16.12.2026 — R03 (№ 000) PARTIAL / RELEASED (s01-r03-copy-metadata-1612): [9e6c4d8d](https://github.com/xBonkx/CsharpGMC/commit/9e6c4d8dafd7c84c941d17740950dd5b322235d1) — guarded shared copy-on-write admission for exact active qty/price position formulas and opaque non-structural extra_json; +63/-13 product, +60/-0 tests; GmcSmeta.Core.Tests build 0 errors, 68/68 targeted xUnit. No live SQL/WPF/Pilot; reversibility of ID change/linked special forms R06/R07 and acceptance remain, R03 PARTIAL. Claim released; no working DB/release changes. [Evidence](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R49.02 PARTIAL / RELEASED (s01-chat-r4902-meta-b7e4): [PR #185](https://github.com/xBonkx/CsharpGMC/pull/185) merged `894c6d26`. Native exact metadata terminal proof now follows journal INSERT before COMMIT, without extra SQL commands. +13/-5 product, +57/-0 tests. 15/15 static, 5/5 main blobs; SDK/checkout/live SQL/WPF unavailable. Scoped object deletion cleanup and runtime remain open. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 06:30-D — S-01 PARTIAL: R53.07, R58.06. Закупочная сверка имени и единицы, точные регрессии очереди КП. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-06-30-d).

16.12.2026, 06:30-C — S-01 PARTIAL: R46.03. Импорт Excel сохраняет ручные данные сотрудников и текущий допуск. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-06-30-c).

16.12.2026, 06:30-B — S-01 PARTIAL: R53.04, R59.08, R60.01, R21.04, R24.04. Точный допуск переноса, выделение Закупок, ручная площадь КП и ограниченная вставка. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-06-30-b).

16.12.2026, 06:30-A — S-01 PARTIAL: R09.05, R63.07. Точный расчёт СМР этапа и допуск старых справочников. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-06-30-a).

16.12.2026, 06:15 — GRID-UNIFY-01.03/.04 PARTIAL: общий барьер восстановления выделения и активной ячейки; 61/61 адресных xUnit, кросс-сборка без ошибок. [Проверки](docs/GRID_UNIFY_TODO_20261213.md#grid-check-1612-06-15).

16.12.2026, 06:00-C — S-01 PARTIAL: R54.06. Стендовый сценарий сохранения соседнего КС. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-06-00-c).

16.12.2026, 06:00-B — S-01 PARTIAL: R07.05, R54.06, R58.06. Юридическая связь КС, соседние реквизиты и восстановление Сводной. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-06-00-b).

16.12.2026, 06:00-A — S-01 PARTIAL: R31.04, R38.01, R55.05. Удаление закупок, Ctrl+C и финальная сверка Excel. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-06-00-a).

16.12.2026, 05:30-C — S-01 PARTIAL: R57.01. Запоздалое подтверждение Undo/Redo сохраняет независимую историю. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-05-30-c).

16.12.2026, 05:30-B — S-01 PARTIAL: R18.05, R59.06, R22.02. Цена остатка, точный владелец поиска и маркер формулы. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-05-30-b).

16.12.2026, 05:30-A — S-01 PARTIAL: R06.03, R38.06, R43.04, R50.06. КС и денежные поля, НДС организаций, точечный инвентарь Bulk. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-05-30-a).

16.12.2026, 05:00-C — S-01 PARTIAL: R41.02, R24.02. Проверки в профильном списке. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-05-00-c).

16.12.2026, 05:00-B — S-01 PARTIAL: R59.08, R45.03. Проверки в профильном списке. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-05-00-b).

16.12.2026, 05:00-A — S-01 PARTIAL: R24.01, R06.04. Проверки в профильном списке. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-05-00-a).

16.12.2026, 04:30-C — S-01 PARTIAL: R53.03, R59.07. Проверки в профильном списке. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-04-30-c).

16.12.2026, 04:30-B — S-01 PARTIAL: R08.05, R36.03. Проверки в профильном списке. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-04-30-b).

16.12.2026, 04:30-A — S-01 PARTIAL: R24.03, R58.04. Проверки в профильном списке. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-04-30-a).

16.12.2026, 04:00-C — S-01 PARTIAL: R25.05. Проверки в профильном списке. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-04-00-c).

16.12.2026, 04:00-B — S-01 PARTIAL: R53.07, R55.05, R58.06, R54.03. Проверки в профильном списке. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-04-00-b).

16.12.2026, 04:00-A — S-01 PARTIAL: R38.05, R41.03. Проверки в профильном списке. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-04-00-a).

16.12.2026, 03:30-E — S-01 PARTIAL: R56.03. Проверки в профильном списке. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-03-30-e).

16.12.2026, 03:30-D — S-01 PARTIAL: R56.04. Проверки в профильном списке. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-03-30-d).

16.12.2026, 03:30-C — S-01 PARTIAL: R59.07. Проверки в профильном списке. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-03-30-c).

16.12.2026, 03:30-B — S-01 PARTIAL: R63.08. Проверки в профильном списке. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-03-30-b).

16.12.2026, 03:30-A — S-01 PARTIAL: R26.02, R43.02. Проверки в профильном списке. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-03-30-a).

16.12.2026, 03:00-B — S-01 PARTIAL: R40.02, R57.02, R58.04, R60.04. Проверки в профильном списке. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-03-00-b).

16.12.2026, 03:00-A — S-01 PARTIAL: R22.02, R46.02, R63.08, R50.06. Проверки в профильном списке. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md#s01-check-1612-03-00-a).

16.12.2026, 02:30-E — S-01 PARTIAL: R24.04, R59.08. 72/72 адресных xUnit, 0 пропусков. App.Checks cross-target 103 предупреждения/0 ошибок, Pilot.E2E Release 1 предупреждение/0 ошибок, не запускался. Не выполнялись живые SQL/WPF, нагрузка, cutover, выпуск. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 02:30-D — S-01 PARTIAL: R60.05. 67/67 адресных xUnit, 0 пропусков. App.Checks cross-target 103 предупреждения/0 ошибок, Pilot.E2E Release 1 предупреждение/0 ошибок, не запускался. Не выполнялись живые SQL/WPF, нагрузка, cutover, выпуск. Context7 quota, первичная документация Microsoft .NET сверена. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 02:30-C — S-01 PARTIAL: R54.06. 42/42 адресных xUnit, 0 пропусков. App.Checks cross-target 103 предупреждения/0 ошибок, Pilot.E2E Release 1 предупреждение/0 ошибок, не запускался. Не выполнялись живые SQL/WPF, нагрузка, cutover, выпуск. Context7 quota, первичная документация Microsoft Learn сверена. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 02:30-B — S-01 PARTIAL: R41.02, R08.06, R44.03. 145/145 адресных xUnit, 0 пропусков. App.Checks cross-target 103 предупреждения/0 ошибок, Pilot.E2E Release 1 предупреждение/0 ошибок, не запускался. Не выполнялись живые SQL/WPF, нагрузка, cutover, выпуск. Context7 quota, первичная документация Microsoft Learn сверена. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 02:30-A — S-01 PARTIAL: R52.04, R36.06, R53.04, R58.06. 134/134 адресных xUnit, 0 пропусков. App.Checks cross-target 103 предупреждения/0 ошибок, Pilot.E2E Release 1 предупреждений/0 ошибок, не запускался. Не выполнялись живые SQL/WPF, нагрузка, cutover, выпуск. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 02:15 — GRID-UNIFY-01.05/.07 PARTIAL: повторный Ctrl+F выделяет текущий запрос, активный редактор не перехватывается. 7/7 модельных, 54/54 xUnit, App.Checks cross-target 0 ошибок; живой WPF/SQL и выпуск не выполнялись. [GRID TODO](docs/GRID_UNIFY_TODO_20261213.md).

16.12.2026, 02:16 — S-01 PARTIAL: R09.05, R62.01. 45/45 адресных xUnit, 0 пропусков. App.Checks cross-target 103 предупреждения/0 ошибок, Pilot.E2E Release 1 предупреждений/0 ошибок, не запускался. Не выполнялись живые SQL/WPF, нагрузка, cutover, выпуск. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 02:00-B — S-01 PARTIAL: R56.04. 115/115 адресных xUnit, 0 пропусков. App.Checks cross-target 103 предупреждения/0 ошибок, Pilot.E2E Release 1 предупреждение/0 ошибок, не запускался. Не выполнялись живые SQL/WPF, нагрузка, cutover, выпуск. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 02:00-A — S-01 PARTIAL: R24.03, R31.02, R44.02, R60.04. 203/203 адресных xUnit, 0 пропусков. App.Checks cross-target 103 предупреждения/0 ошибок, Pilot.E2E Release 1 предупреждение/0 ошибок, не запускался. Контрольные RED и закреплённые baseline-сбои сверены. Не выполнялись живые SQL/WPF, нагрузка, cutover, выпуск. Context7 quota, официальные Microsoft Learn и SqlClient 6.1.7 сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 01:30-G — S-01 PARTIAL: R08.02. 33/33 адресных xUnit, 0 пропусков. App.Checks cross-target 103 предупреждения/0 ошибок, Pilot.E2E Release 2 предупреждения/0 ошибок, только сборка. Контрольный source RED на исходнике подтверждён. Не запускались живые SQL/WPF, нагрузка, cutover, выпуск. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 01:30-F — S-01 PARTIAL: R42.02. 32/32 адресных xUnit и отдельные 5/5 модальных source tests, 0 пропусков. App.Checks cross-target 103 предупреждения/0 ошибок, Pilot.E2E Release 2 предупреждения/0 ошибок, не запускался. Не запускались живые SQL/WPF, нагрузка, cutover, выпуск. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 01:30-E — S-01 PARTIAL: R27.02. 88/88 адресных xUnit, 0 пропусков. App.Checks cross-target 103 предупреждения/0 ошибок, Pilot.E2E Release 2 предупреждения/0 ошибок (не запускали). RED на удалении точного leaf-guard отдельно воспроизведён. Живые SQL/WPF, нагрузка, cutover, выпуск не выполнялись. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 01:30-D — S-01 PARTIAL: R31.01, R59.08, R16.04, R58.06. 17/17 адресных xUnit, 0 пропусков. App.Checks cross-target 103 предупреждения/0 ошибок, Pilot.E2E Release 2 предупреждения/0 ошибок (не запускали). Не запускались живые SQL/WPF, нагрузка, cutover, выпуск. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 01:30-C — S-01 PARTIAL: R58.04, R60.02, R56.03. 119/119 адресных xUnit, 0 пропусков. App.Checks cross-target 103 предупреждения/0 ошибок, Pilot.E2E Release 2 предупреждения/0 ошибок, не запускался. Два старых source ожидания после пакета A актуализированы точной проверкой раздельного legacy/owned scope и запрета sparse структурного readback для всех трёх форм. Не запускались живые SQL/WPF, нагрузка, cutover, выпуск. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 01:30-B — S-01 PARTIAL: R41.03, R53.07, R60.01, R63.08, R42.03. 114/114 адресных xUnit, 0 пропусков. App.Checks cross-target 103 предупреждения/0 ошибок, Pilot.E2E Release 2 предупреждения/0 ошибок, не запускался. Не запускались живые SQL/WPF, нагрузка, cutover, выпуск. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 01:30-A — S-01 PARTIAL: R31.01, R27.02. 105/105 адресных xUnit и отдельные 4/4 manifest tests, 0 пропусков. App.Checks cross-target 103 предупреждения/0 ошибок, Pilot.E2E Release 2 предупреждения/0 ошибок, не запускался. Offline manifest matrix 15/15 не является живым SQL. В работе совместимость отработана без миграции: 43 предыдущих ключа подтверждает pinned SHA, неизвестные и подменённые ключи отклоняются. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 01:00-E — S-01 PARTIAL: R43.03. 80/80 адресных xUnit, 0 пропусков. App.Checks cross-target 103 предупреждения/0 ошибок, Pilot.E2E Release 2 предупреждения/0 ошибок, не запускался. Широкая строка фильтра Tag совпала также со Stage: 410/415, пять старых stage/КС source ожиданий воспроизведены без патча (ScopedStageSourceOwnershipTests, StageAndPaletteMenuSnapshotSourceTests x2, KsToolbarLayoutSourceTests, EstimateMutationGateCompletionSourceTests); не отключались и прочий UI не менялся. Живые SQL/WPF, нагрузка, cutover, выпуск не выполнялись. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 01:00-D — S-01 PARTIAL: R24.02. 113/113 адресных xUnit, 0 пропусков. App.Checks cross-target 103 предупреждения/0 ошибок, Pilot.E2E Release 2 предупреждения/0 ошибок (не запускали). Старый source-тест поставщика проверяет прежний точный trim после чтения TextBox, а не несуществующий inline вызов. Живые SQL/WPF, нагрузка, cutover, выпуск не выполнялись. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — GRID-UNIFY-01.02 PARTIAL: В detached предпросмотре закупок диапазон отклоняется целиком до первого setter, если Binding указывает на другой объект/элемент/RelativeSource, преобразует значение Converter или использует XPath. Сохранены прямые Default/TwoWay и разрешённые свойства строк; рабочие вкладки и SQL не менялись. RED 1 новый; 67/67 адресных xUnit, App.Checks cross-target 96 предупреждений/0 ошибок, добавлен WPF scenario с внешним источником во второй колонке (не запускался). Рабочая вставка диапазона и фактическая Windows приёмка отдельно. [Результаты и остаток](docs/GRID_UNIFY_TODO_20261213.md).

16.12.2026, 01:00-C — S-01 PARTIAL: R54.06, R59.07. 25/25 адресных xUnit, 0 пропусков. App.Checks cross-target 103 предупреждения/0 ошибок, Pilot.E2E Release 2 предупреждения/0 ошибок (не запускали). Живой SQL/WPF, нагрузка, cutover, выпуск не выполнялись. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 01:00-B — S-01 PARTIAL: R56.04, R21.04, R38.05, R60.02, R31.01, R60.04, R57.04. 118/118 адресных xUnit, 0 пропусков. App.Checks cross-target 103 предупреждения/0 ошибок, Pilot.E2E Release 2 предупреждения/0 ошибок (не запускали). Два устаревших source-ожидания заменены точными актуальными, включая самостоятельный `basis` после note. Живые SQL/WPF, нагрузка, cutover, выпуск не выполнялись. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026, 01:00-A — S-01 PARTIAL: R08.06, R62.01, R60.02, R58.05. 41/41 адресных xUnit, 0 пропусков. App.Checks cross-target 103 предупреждения/0 ошибок. Живые SQL/WPF, нагрузка, cutover, выпуск не выполнялись. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026, 00:30-C — S-01 PARTIAL: R59.06, R62.01, R22.04, R11.04, R36.05. 76/76 адресных xUnit, 0 пропусков. App.Checks cross-target 103 предупреждения/0 ошибок, Pilot.E2E Release 1 предупреждение/0 ошибок, бинарник не запускался. Не запускались живые SQL/WPF, нагрузка, cutover, выпуск. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026, 00:30-B — S-01 PARTIAL: R53.04, R46.02, R57.01, R49.04, R45.06, R50.06. 170/170 адресных xUnit, 0 пропусков; App.Checks cross-target 103 предупреждения/0 ошибок, Pilot.E2E Release 2 предупреждения/0 ошибок, standalone Roslyn inventory 48/48 и scoped scan по исходникам; не запускались живые SQL/WPF, нагрузка, cutover, выпуск. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026, 00:30-A — S-01 PARTIAL: R41.05, R31.02, R24.03, R39.03, R55.03, R63.08, R42.05. 66/66 адресных xUnit, 0 пропусков. App.Checks cross-target Release 0 ошибок; живые SQL/WPF, нагрузка, cutover, выпуск не выполнялись. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026, 00:00-C — S-01 PARTIAL: R21.03, R53.07, R59.08. 106/106 адресных xUnit, 0 пропусков. App.Checks cross-target Release 83 предупреждения/0 ошибок. Не запускались живые SQL/WPF, нагрузка, cutover, выпуск. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

16.12.2026 — GRID-UNIFY-01.02 PARTIAL: В detached предпросмотре перед любым изменением проверяются только редактируемые Default/TwoWay bindings; один физический объект строки и одно имя свойства не могут получить два значения из диапазона, даже при двух колонках-алиасах. До SetValue повторно проверяются тот же вид и текущая начальная ячейка. Штатный доступный одноцелевой ввод и последующая общая селекция сохранены. RED 1/1 намеренно на исходнике; 58/58 адресных xUnit, App.Checks cross-target 97 предупреждений/0 ошибок. SQL и рабочие вкладки не менялись. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

15.12.2026, 00:00-A — S-01 PARTIAL: R08.02, R22.06, R36.02, R43.01, R52.04, R60.05, R10.03, R27.03, R60.03, R57.06. 242/242 адресных xUnit, 0 пропусков. App.Checks cross-target Release 90 предупреждений/0 ошибок, Pilot.E2E Release 2 предупреждения/0 ошибок на том же пакете; к БД не подключались. Context7 quota, официальные Microsoft Learn сверены; живые SQL/WPF, нагрузка, cutover и выпуск не выполнялись. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026, 23:30-D — S-01 PARTIAL: R46.03. 92/92 адресных xUnit, 0 пропусков. App.Checks cross-target Release 103 предупреждения, 0 ошибок. Живой SQL/WPF, нагрузка, cutover, выпуск не выполнялись. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026, 23:30-C — S-01 PARTIAL: R25.05, R44.05, R56.04, R31.03, R57.02, R58.04, R41.02. 169/169 адресных xUnit, 0 пропусков. App.Checks cross-target Release 96 предупреждений/0 ошибок на итоговом смешанном составе. Устаревшие source проверки точного допуска Excel/состава Материалов/target выдачи воспроизведены и обновлены, не отключались. Context7 quota, официальные Microsoft Learn сверены. Не выполнялись живые SQL/WPF, нагрузка, cutover, выпуск. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026, 23:30-B — S-01 PARTIAL: R38.01, R43.02, R42.01, R40.03. 165/165 адресных xUnit, 0 пропусков. App.Checks Release cross-target 0 ошибок; живые SQL/WPF, нагрузка, cutover и выпуск не выполнялись. Context7 quota, официальные Microsoft Learn сверены. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026, 23:30-A — S-01 PARTIAL: R08.12, R40.02, R58.05, R33.04, R60.03. 135/135 адресных xUnit, 0 пропусков. App.Checks Release cross-target 104 предупреждения/0 ошибок, Pilot.E2E Release 2 предупреждения/0 ошибок на том же пакете; ничего не подключалось к БД. Context7 quota, официальные Microsoft Learn сверены; живые SQL/WPF, нагрузка, cutover и выпуск не выполнялись. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026, 23:00-C — S-01 PARTIAL: R45.05, R60.03, R25.05. App.Checks Release: 0 ошибок; общий адресный Core xUnit 251/251, 0 пропусков. Живой SQL/WPF не запускался. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — GRID-UNIFY-01.06 PARTIAL: Существующий regression третьего клика сверяет после Clear все условия до сброса стрелок: поколение, открытое видимое окно, тот же источник и view, отсутствие восстановленной сортировки/компаратора/группировки. Старое однострочное ожидание больше не соответствует реальному guard; продукт не менялся. RED 1/1 на прежнем ожидании, 35/35 адресных xUnit после. Ранее опубликованная защита 9a4b5689 и новый код выборов R59 не дублированы. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

15.12.2026, 23:18 — S-01 PARTIAL: R38.03, R45.04, R55.03, R58.06. Две последовательные группы: 198/198 выбранных xUnit; App.Checks cross-target 104 предупреждения/0 ошибок. Ошибка старого fallback-теста первой группы снята точной проверкой действующего historyBasis. Не включалась ранее падавшая source-проверка ReconciliationIsSeparateAndScopedToTheOpenKp, тест не отключён. Product +257/−39, tests +113/−4, документы отдельно. Context7 quota, официальные Microsoft Learn сверены. Не выполнялись живые SQL/WPF, нагрузка, cutover и выпуск. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026, 23:15 — S-01 PARTIAL: R16.04, R31.01, R22.02, R59.07. 111/111 адресных xUnit; широкая выборка 111/112, одна воспроизведённая старая source-проверка ConfirmedProcurementInverseFallsBackAfterSparseSqlReadFailure ожидает прежнее имя/параметры истории; тест не удаляли. App.Checks cross-target 104 предупреждения/0 ошибок. Product +170/−50, tests +125/−7, документы отдельно. Context7 quota, официальные Microsoft Learn сверены. Не выполнялись живые SQL/WPF, нагрузка, cutover и выпуск. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R49.02 PARTIAL / RELEASED: s01-r4902-meta-chat-2249; [scoped empty-folder route](https://github.com/xBonkx/CsharpGMC/commit/984140bb6c75bc88d74f6faffb5385967229dd33), [cleanup proof](https://github.com/xBonkx/CsharpGMC/commit/23a4258db6ae71e2f076e5d48be65a08fc5bafd0), [R-ID evidence](docs/S1_REMAINING_STEPS_20261214.md). Native displayed original/CAS, shared FIFO/own inverse/journal recovery, same-Snapshot navigation and terminal metadata absence; code +188/-27, tests +107/-2, 23/23 static checks, 10/10 main blobs. No SDK/xUnit/live SQL/WPF/measurements; peer-feed/reconnect, full scoped deletion and runtime verification remain open. No production DB/release changes.

15.12.2026 — R58.03 PARTIAL (focused source only): подтверждённая пустая операция (no-op inverse) не становится шагом истории КС-2 и повтор не может воспроизвести no-op; штатный гейт `pending.Direction!=0 || receipt.Changes.Any(Before!=After)` в `ActsEditorView.ScopedWrites.cs` сохранён, `SqlWriteUndoStep.FromConfirmed` отклоняет полностью неизменённую операцию. Продакшн-код не менялся; новая регрессия `ActsEditorScopedHistorySourceTests`, Release-сборка 0 ошибок, 9/9 адресных xUnit. SQL/WPF/Pilot не выполнялись; R58 открыт. Claim снят, рабочая БД/версия/релиз без изменений.

15.12.2026 — R62.06 PARTIAL / RELEASED: [7090a9ec](https://github.com/xBonkx/CsharpGMC/commit/7090a9ecbcbf6c3a7fefa4c1c90fe0a4386d98a8), [153e0c8b](https://github.com/xBonkx/CsharpGMC/commit/153e0c8bd036f48e3ce4d8e6126843ceaa030b65) — общий owned admission отклоняет dirty-read и неизвестный уровень до provenance SELECT; код +12/-2, тесты +39/-0, 15/15 source checks и 8/8 JS allowlist vectors; xUnit/SQL/WPF/reconnect не выполнялись. Штатный startup/guards и стенд остаются открыты. [R-ID и доказательства](docs/S1_REMAINING_STEPS_20261214.md). Рабочая БД/версия/релиз без изменений.

15.12.2026 — R57.06 PARTIAL — PR #181 / [7848f029](https://github.com/xBonkx/CsharpGMC/commit/7848f029450835ea979c3c8d491a2ce8b8195b7b): actual proof cursor для локальной истории объекта; 12/12 static, матрица 41/41 current adapters. Код +22/-5, тесты +12/-3; сборка/xUnit/live SQL/WPF недоступны, remaining structural/service owners и R70/R74 открыты. Claim снят. [Доказательства](docs/S1_UNDO_REVERSIBILITY_MATRIX_20261215.md).

15.12.2026 — R53.06 CLOSED (code/static only): общий ancestor Closing guard, КП/корзина сохраняют pending/unknown/readback до сверки; КС-3, embedded КС-2 и Закупки удерживают lease до settlement, остальные текущие scoped owners сверены. Код +65/-20, тесты +60/-11 (сумма commit diffs), 57/57 static checks; SDK/checkout недоступны, сборка/xUnit/WPF/live SQL не выполнены, R53.07/R69.04 и forced termination остаются вне code closure. [Доказательства и снятие claim](https://github.com/xBonkx/CsharpGMC/commit/4b2203c1a1b208b71949119054f8f7ca4aab32fd). Рабочая БД/версия/релиз без изменений.

15.12.2026 — R63.07 PARTIAL / RELEASED: [49e11099](https://github.com/xBonkx/CsharpGMC/commit/49e11099a78270382638b0312aaff0c4a1e24d24) — оба CLI Bench cleanup-пути используют общий transaction-owned legacy admission до DML. Код +7/-1, тесты +26/-0; 13/13 source checks. SDK/xUnit/live SQL/WPF не выполнялись; полный критерий и cutover открыты. Claim снят, рабочая БД/версия/релиз без изменений. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md). CLAIM RELEASED s01-r6307-guard-audit-1215-2255.

15.12.2026 — R43.03 PARTIAL / RELEASED: s01-r4303-catalog-native-1215-2255; [8a08475f](https://github.com/xBonkx/CsharpGMC/commit/8a08475f2b760fe49a18d70767512001431d7b96), [ac76573d](https://github.com/xBonkx/CsharpGMC/commit/ac76573dbf3af00186da2c0080f11626ee69bfa2). Legacy exact linked IDs/price-history/target identity after audit and revision; rename exact native fields; code +105/-0, tests +81/-0; 24/24 static checks, 3/3 main blobs. Scoped writer/owner and runtime open; common registry occupied by R41.04/R49.02. No SDK/xUnit/live SQL/WPF/measurements; working DB/release unchanged. [Evidence](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R62.06 PARTIAL / RELEASED: общий owned admission запрещает внешний TransactionScope до SQL, включая Enlist=false; код +4/-0, тесты +25/-0, 14/14 статических сверок, xUnit/SQL/WPF недоступны. [R-ID и доказательства](docs/S1_REMAINING_STEPS_20261214.md). Штатный startup/reconnect и cutover открыты; рабочая БД/версия/релиз без изменений.

15.12.2026 — PARTIAL / RELEASED: R45.06 — s01-r4506-excel-membership-2253. Main 3ed519e / PR #182: native composition witness rejects replaced empty sections before DML, retains existing baseline/transaction; +77/-10 production, +88/-4 tests. 16 source checks, 108 independent JS cases; xUnit/Pilot not run (no SDK/Windows/SQL). Scoped Apply/Undo and live validation remain open. No production DB/release. Details in R45.06 TODO.

15.12.2026, 22:51 — S-01 PARTIAL: R31.01, R27.02, R33.03, R42.03, R06.04, R52.04. Две последовательные группы: 328/328 выбранных xUnit; App.Checks cross-target 104 предупреждения, 0 ошибок. Не включались прежняя source-проверка ThirdClickGridSortResetIsDeferredUntilSortingEventHasReturned и Python parity, требующая стенда. Product +140/−42, tests +124/−6, документы отдельно. Context7 quota, официальные Microsoft Learn сверены. Не выполнялись живые SQL/WPF, нагрузка, cutover и выпуск. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).





15.12.2026 — R56.05 CLOSED (code/static only): единый exact ACK/terminal policy во всех 11 текущих scoped UI routes и protected Core owner; неизвестный COMMIT сверяется только по журналу, без replay, сохраняются pending и файлы. Код +112/-93, тесты +97/-28 (сумма commit diffs); 43/43 source checks, 25/25 JS decision vectors (не xUnit). SDK/checkout/live SQL/WPF/замеры недоступны; R56/SQL-CONCUR-01.15 PARTIAL, R71 открыт. [Доказательства и снятие claim](https://github.com/xBonkx/CsharpGMC/commit/9cdfb2ed704660a006a8c06e1de96bec0366f4ae). Рабочая БД/версия/релиз без изменений.

15.12.2026, 22:44 — S-01 PARTIAL: R06.03, R42.05, R55.05, R09.05, R45.03. 118/118 выбранных xUnit; Windows App.Checks cross-target 104 предупреждения, 0 ошибок. Product +179/−66 строк, tests +167/−0, документы отдельно. Context7 quota, официальные Microsoft Learn сверены. Не выполнялись живые SQL/WPF, нагрузка, cutover и релиз. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R58.06 PARTIAL: [PR #178](https://github.com/xBonkx/CsharpGMC/pull/178), main `7b399d9954b5cf15f583bc9cee19cf4cb230daef`. Единая полная совместимая граница истории для КП, КС-2, стоимостных вкладок и этапов; в закупках полная граница сохраняется отдельно от sparse ACK, при истечении истории — полный readback без повторной записи и сохранения устаревшего Undo. Код +84/-37, тесты +49/-11; 28/28 статических проверок, независимая JS-модель 5441/5441. Сборка/xUnit/SQL/WPF недоступны; CI для SHA отсутствует. R58.06 не закрыта, claim освобождён, рабочая БД не затронута. Подробности — в S1_REMAINING_STEPS_20261214.md.

15.12.2026 — PARTIAL / RELEASED: R25.02 — s01-r2502-focus-1215-2230; [PR #179 / 10a1186f](https://github.com/xBonkx/CsharpGMC/pull/179) merged; ordinary/legal direct component clear, exact native parent/group/source/NULL, shared receipt pre-COMMIT. 52/52 source checks; code +86/-52, tests +169/-7. SDK/checkout/live SQL/WPF unavailable, no compiled/runtime PASS. Signed/derived, supplier-dependent groups and missing procurement evidence remain open. [TODO](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R05.07 CODE DONE (код/статика): exact own quantity/formula inverse (ordinary/full-rest/positional-SMR), one receipt validation before graph reconstruction, native legal guards; commits 6c7dba32/8384c0e7, checklist b6382725. 59/59 static, 2/2 blob; new build/xUnit/live SQL/WPF not executed. Structural barriers R04/R57.06 and special/stage R06/R07 remain. Own claim released.
15.12.2026 — R05.07 PARTIAL (focused unit/source + targeted xUnit): локальная отмена/повтор собственной ordinary-правки количества, формулы и позиционной СМР проверены по коду и адресными xUnit, продакшн-код не менялся. `SqlWriteUndoStep.FromConfirmed`/`CreateInverse` строят обратную операцию из receipt (`After`→`Before`) с одной зависимостью на каждый записанный target (after-значение, фиксирующее состояние после операции) и неизменными чужими guards; повторный inverse возвращает исходные changes/guards. `SqlActQuantityCommand.CreateInverse` восстанавливает qty/formula/historical price/work price/`smr_amount` и агрегаты доппозиций дословно, с точными нативными FLOAT-битами; structural ID-восстановление отклоняется. UI-маршрут `ActsEditorView.ScopedWrites.cs` (ProtocolEpoch, confirmed receipt, cursor, direction −1/+1, свои стеки undo/redo) без изменений. Добавлены регрессии: `SqlWriteUndoStepTests.QuantityFormulaUndoRedoPreservesExactNativeValuesAndRetainedGuards`, `SqlActQuantityPeerEvidenceTests.RowHistoricalChangesKeepExactNativeBitsAndClearOnLineDeletion`, `SqlActQuantityUndoRedoSourceTests.QuantityFormulaUndoRedoRebuildsExactInverseAndOwnHistory`. Release-сборка `GmcSmeta.slnx` — 0 ошибок, 84/84 адресных xUnit, 0 skipped. Живые SQL/WPF/Pilot не выполнены (Pilot blocked посторонними compile errors, `GMC_PILOT_E2E_ADMIN` отсутствует). Structural history, special/stage R06/R07 открыты; родитель R05 остаётся PARTIAL. Claim снят, рабочая БД/версия/релиз без изменений. [R-ID и доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R03.04 CLOSED (code/static + targeted xUnit): [d49e0934](https://github.com/xBonkx/CsharpGMC/commit/d49e0934ead514df47005af151dd35f8184b8f5b) — штатный ordinary-маршрут изменения количества/формулы общей доппозиции проверен: независимый положительный ввод через `ReadScopedExtraAsync`/`SetQuantity`, связанный `@`-ввод через полный displayed graph `CaptureForExtraSheetAsync`/`CreateFormulaOwnedSchema32`; shared planner `BuildFormulaPlan` сохраняет signed/plain peers и пересчитывает агрегат `RoundNativeTotal`, `RequireAfter` отклоняет подмену peer/агрегата/ссылки, private inverse для shared/peers запрещён; `SetQuantity`/`Apply`/`CreateInverse` нативно сверяют чужие строки и финансовые реквизиты до/после записи, возвращают точный receipt и собственную обратную операцию. Добавлены 2 focused unit-регрессии (`SqlActExtraDeleteQuantityTests`) и source-проверка (`KsExtraAsyncAndStagePermissionSourceTests`). Release-сборка `GmcSmeta.slnx` — 0 ошибок, 111/111 адресных xUnit, 0 skipped. Живые SQL/WPF/Pilot не выполнены: `GmcSmeta.Pilot.E2E` blocked 30 посторонними compile errors, `GMC_PILOT_E2E_ADMIN` отсутствует. Exact peer native proof на SQL Server, special/stage R06/R07 и приёмка R65–R76 открыты; родитель R03 остаётся PARTIAL. Claim снят, рабочая БД/версия/релиз без изменений. [R-ID и доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R58.06 PARTIAL: Материалы, Сводная и Итоги — общий HistoryLost checkpoint, сброс собственного Undo/Redo только при доказанной потере истории и подтверждённой публикации. [PR #173](https://github.com/xBonkx/CsharpGMC/pull/173), [#174](https://github.com/xBonkx/CsharpGMC/pull/174), [#175](https://github.com/xBonkx/CsharpGMC/pull/175) merged; 42/42 source checks, 11/11 проверок опубликованных blobs (один тестовый файл участвовал в двух пакетах); код +54/-25, tests +30/-3. Claims сняты, R58.06/R72 открыты. SDK/xUnit/live SQL/WPF/замеры не выполнялись, Context7 quota exhausted, Microsoft Learn сверены; рабочая БД/версия/релиз без изменений. [Доказательства и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R08.05/.06 PARTIAL (статическая сверка, без сборки/тестов): подписание и снятие подписи КС-2 допускают особую форму по точному FormEvidence (id/key/rules, vat_rate bits, rows_exact) с shared Tag fence и повторной сверкой до/после DML. Удаление КС особой формы не подключено. Рабочая БД/версия/релиз без изменений.

15.12.2026 — R06.05 PARTIAL (статическая сверка, без сборки/тестов): штатный переключатель SmrBySystem для обычного неподписанного КП без ручной разбивки переведён на scoped SqlActAdjustmentCommand.BySystem (точный original, FIFO/receipt/readback/own inverse, DML только smr_by_system + change_log). Особые/этапные формы открыты. Рабочая БД/версия/релиз без изменений.

15.12.2026 — R06.02 DONE (статическая сверка, без сборки/тестов): начисления материала в особых формах подключены к общему quantity-маршруту. SqlActQuantityCommand.Read/ReadPlainBatches/после-DML ReadGroup используют точный допуск особой формы (FormEvidence: id/key/rules JSON, vat_rate bits, rows_exact) и общий тег-fence; форма, правила и округление повторно сверяются до и после DML той же Identity. Позиционная СМР особой формы (начисление работ) в допуск не включена. Сборка, xUnit, SQL/WPF не запускались; рабочая БД/версия/релиз без изменений.

15.12.2026 — IN PROGRESS / CLAIM: R63.06 — s01-chat-people-dispatch-2216 (main; PeopleWindow.xaml.cs, PeopleWindow.Host.cs, PeopleWorkspace/PeopleAccessWindows and their existing source tests only; no other references or Core writers).

15.12.2026 — PARTIAL / RELEASED: R25.02 — s01-r2502-clear-supplier-1215-2222; [commits and evidence](docs/S1_REMAINING_STEPS_20261214.md): 547ac812, 34072757, bba3ab77; shared exact supplier modal context guard, 23/23 static checks, 3/3 main blobs. No SDK/checkout/live SQL/WPF; component/signed/linked/group/absent-procurement coverage remains open. Production DB untouched.

15.12.2026 — GRID-UNIFY-01.02/.03 PARTIAL: Вставка в отсоединённом предпросмотре закупок проверяет ту же привязку и отсутствие нового редактора после commit текущей ячейки. После refresh восстанавливает точный якорь и выделение общего fence вместо Clear; при rebind/reset во время выделения устаревшие действия прекращаются. SQL и writers не менялись. RED новой source-регрессии, затем 69/69 адресных xUnit; App.Checks cross-target Release 99 предупреждений, 0 ошибок. WPF smoke добавлен и собран, фактическое исполнение WPF/SQL не проводилось. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

15.12.2026 — R43.04 PARTIAL: [85230549](https://github.com/xBonkx/CsharpGMC/commit/85230549989c4a964c8b1531905e1c919089be1b), [c8fa44c2](https://github.com/xBonkx/CsharpGMC/commit/c8fa44c2fe71006b126378ddf4d49932c73f55f7) — общий company save/delete переиспользует тот же SQL command, typed parameters и проверяет точные ID/поля/ссылки после аудита и BumpRevision, до COMMIT; +1 адресный read только при supplied audit, без нового snapshot/lock. 9/9 source checks, 2/2 main blobs; рабочий код +40/-15, тесты +20/-3. R58.05 — сверка codec/cursor, повторная правка не нужна; persisted owner reconnect/restore открыты. Context7 quota exhausted, Microsoft Learn OUTPUT/SqlClient NextResult сверены. SDK/xUnit/live SQL/WPF не выполнялись; штатный scoped owner/adapter/FIFO/receipt и стенд остаются открыты. Claims сняты, рабочая БД/версия/релиз без изменений. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — S-01 R56.02 PARTIAL: общий marker readback создания этапа проверяет exact operation/full KP/object/agreement/stage-rest; штатная UI-сверка использует тот же reader вместо полного повторного StagesOf. [229f12ca](https://github.com/xBonkx/CsharpGMC/commit/229f12ca66e0edb44d0bb28c384605c900d82736), [2a3b5e66](https://github.com/xBonkx/CsharpGMC/commit/2a3b5e665917ea5f6a329db626b74044b8763631), [2c8994d0](https://github.com/xBonkx/CsharpGMC/commit/2c8994d0289affa9d9214c8e84fafba7877a527b); 12 source checks, 3/3 main blobs; SDK/xUnit/SQL/WPF/замеры не выполнялись. Claim снят. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026, 22:13 — S-01 PARTIAL: R44.03, R18.05, R31.03. Общий подтверждённый пакет с предыдущими изменениями: 364/364 выбранных xUnit; App.Checks cross-target Release 106 предупреждений, 0 ошибок. Не включались две ранее воспроизведённые baseline-проверки ConfirmAndTrashNeverDefaultToDestructiveAction и NativeStagePayloadPreservesJsonAndExactSqlBytes; они не перенастроены. Context7 quota, официальный Microsoft Learn сверён. Живой SQL/WPF, нагрузка, cutover, выпуск не выполнялись. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R43.04 PARTIAL: [61fbe609](https://github.com/xBonkx/CsharpGMC/commit/61fbe609cba07f531d2a763b57bf743c732d9ea1) — общий ApplyCompanyDelete подтверждает physical ID и отсутствие ссылок договоров/соглашений после DELETE в том же DML batch через SqlDmlCount; прежние pre-DML locks сохранены. 9/9 source checks, 2/2 main blobs; рабочий код +11/-3, tests +7/-1. Scoped adapter/owner/FIFO/receipt, проверка после аудита, SDK/xUnit/live SQL/WPF открыты. Claim снят в [R-ID](https://github.com/xBonkx/CsharpGMC/commit/443cebf3841c2e94ea80bcf7e7d7b8a7b9f9d920); рабочая БД/версия/релиз без изменений.

15.12.2026 — R03.03 CLOSED (code/static + targeted xUnit): [cbd88c3f](https://github.com/xBonkx/CsharpGMC/commit/cbd88c3fb688fa4d7ae3815d79f89ce42705b441) — штатный ordinary-маршрут количества/формулы частной доппозиции проверен (direct/linked/zero, exact readback/receipt, peer protection, own inverse с неокруглённым частным агрегатом); исправлены 2 устаревших source-snapshot ожидания, добавлены focused регрессии. Release-сборка 0 ошибок, 108/108 адресных xUnit, 0 skipped. Живые SQL/WPF/Pilot не выполнены (Pilot E2E — 30 посторонних ошибок, нет admin env). R03.04 и special/stage R06/R07 открыты, родитель R03 не закрыт. Claim снят. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — S-01 R60.02/R60.03 PARTIAL: общий потоковый rest digest ограничивает текст одной строки до GetValues и не удерживает предыдущую строку. [81231432](https://github.com/xBonkx/CsharpGMC/commit/812314327aad9f0102ef9dcabed4341e4c9a4eb1), [93230e9c](https://github.com/xBonkx/CsharpGMC/commit/93230e9c5787f1936cf807b46dc48d82b8a39d98); 10 source checks, 2/2 main blobs; SDK/xUnit/SQL/WPF/замеры не выполнялись. Claim снят. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R63.06 PARTIAL / RELEASED (s01-chat-people-dispatch-2216): [8ee4dffd](https://github.com/xBonkx/CsharpGMC/commit/8ee4dffd310e3600beda6154a7e35c449104d3ee), [c668ef63](https://github.com/xBonkx/CsharpGMC/commit/c668ef63e8bd772e6319275ac2939188fc9367a5) — повторный live guard PeopleView перед SQL dispatch и созданием файла допуска после picker. 13/13 static source checks, 2/2 main blobs. Code +4/-0; tests +10/-2. TODO обновлён, claim снят; Context7 quota exhausted, SDK/xUnit/live SQL/WPF не выполнялись. Полный service audit остаётся открытым, рабочая БД/версия/релиз без изменений.

15.12.2026, 22:09 — S-01 PARTIAL: R36.06, R49.04, R59.07, R42.06, R08.02, R33.04, R38.05, R56.04. 289/289 выбранных xUnit; App.Checks cross-target Release 106 предупреждений, 0 ошибок. Не включены два воспроизводимых на исходном срезе сбоя старых проверок: ConfirmAndTrashNeverDefaultToDestructiveAction и NativeStagePayloadPreservesJsonAndExactSqlBytes; их тесты не изменены. Context7 quota, официальные Microsoft Learn сверены. Не выполнялись живые SQL/WPF, нагрузка, cutover и релиз. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R62.06 PARTIAL: [0e4c9ca8](https://github.com/xBonkx/CsharpGMC/commit/0e4c9ca8dcc4233b3811f16e3b33c4d350527348) — диагностическое чтение owned schema review теперь переиспользует общий transport без pooling/idle reconnect, с прежним ApplicationName, admission до открытия, точной provenance внутри transaction и отменой до транспорта. Отдельная restored read-only copy не затронута. 11/11 source checks, 3/3 main blobs; рабочий код +7/-9 строк, existing source regression +13/-0. SDK/xUnit/live SQL/WPF не выполнялись; штатный startup/reconnect и cutover открыты. Claim снят, рабочая БД/версия/релиз без изменений. R65.03: [d214b9ac](https://github.com/xBonkx/CsharpGMC/commit/d214b9ac156201edcc466a91f48eac99dcb7d09b) — по указанию владельца отложены полный аудит 56 падений, LF/CRLF и повторный полный прогон; не закрыты. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R60.06 PARTIAL / RELEASED (s01-chat-scope-budget-2213): [e832eaf6](https://github.com/xBonkx/CsharpGMC/commit/e832eaf6059ef02ae7bc661863511a0dc2143c0a), [b4b7522b](https://github.com/xBonkx/CsharpGMC/commit/b4b7522b318f03905e54891dc1eb56abeee0151a) — одиночный scope использует existing binary lookup вместо линейного прохода большой выборки; shared/exclusive semantics и бюджет/SQL locks не изменены. 10/10 source checks, 2/2 main blobs, 6400/6400 JS model pairs (не xUnit). Код +5/-0, тесты +8/-0 по GitHub diff. R-ID TODO update конфликтовал с concurrent agents; evidence здесь, real lock budget открыт. Context7 quota exhausted, SDK/xUnit/live SQL/WPF/замеры не выполнялись. Claim снят, рабочая БД/версия/релиз без изменений.

15.12.2026 — S-01 R59.06 PARTIAL: КС-3/ВОР проверяют scoped owner, immutable package и поколение выбора до публикации файла. [9240be59](https://github.com/xBonkx/CsharpGMC/commit/9240be59b099f708c220686289fb9e7badbcdde9), [b3b56753](https://github.com/xBonkx/CsharpGMC/commit/b3b567531ed3e9e31fe692a5865427c343287fbc); 13 source/256 JS checks, 2/2 main blobs; SDK/xUnit/SQL/WPF не выполнялись. Claim снят. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).


15.12.2026 — S-01 R52.04 PARTIAL: read-only schema preflight отклоняет гипотетические identity indexes и IGNORE_DUP_KEY на проверяемых таблицах. [58dd79c5](https://github.com/xBonkx/CsharpGMC/commit/58dd79c594b039395dd73859629edea646546144), [78ae9fc7](https://github.com/xBonkx/CsharpGMC/commit/78ae9fc7916e2c97d5a8abf2670b9f999599d8c5); 9 source/16 JS checks, 2/2 main blobs; SDK/xUnit/restored SQL/WPF не выполнялись. Claim снят. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R62.06 PARTIAL / RELEASED (s01-chat-admission-transport-2203): [71abddab](https://github.com/xBonkx/CsharpGMC/commit/71abddab8d41972e88c71970080139a00ab0e8b0), [42402884](https://github.com/xBonkx/CsharpGMC/commit/42402884949b522aabcaa764e8cbfcdeea804d9d) — отключён прозрачный idle reconnect только в owned schema32 transport, прежние provenance/timeout/no pooling сохраняются. 11/11 source checks, 2/2 main blobs. Context7 quota exhausted, Microsoft Learn SqlClient 6.1 сверены; SDK/xUnit/live SQL/WPF не выполнялись. Полный startup/reconnect и стенд открыты. Claim снят, рабочая БД/версия/релиз без изменений. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R56.05 PARTIAL / RELEASED (s01-chat-reconcile-core-2200): [323d979a](https://github.com/xBonkx/CsharpGMC/commit/323d979aa2b26fa97ab26f723358469228569be3), [a7ae00cf](https://github.com/xBonkx/CsharpGMC/commit/a7ae00cf7c889935cb15dffb98b72b5b30689114) — malformed empty session не доказывает чужую terminal operation, исход остаётся неизвестным; existing regression расширена. 10/10 source checks, 2/2 main blobs, 16 JS decision cases (не xUnit). Полный owner recovery/стенд открыт, Context7 quota exhausted, SDK/xUnit/live SQL/WPF отсутствуют. Claim снят, рабочая БД/версия/релиз без изменений. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R58.05 PARTIAL / RELEASED (s01-chat-feed-codec-2156): [cf557720](https://github.com/xBonkx/CsharpGMC/commit/cf557720c30cebdf7c7d9b543d907fbd9a6e0c39), [1055f220](https://github.com/xBonkx/CsharpGMC/commit/1055f2207a32acf0dac44d5a8d1f7f9220d2f20f) — проверка SHA256 и decode одного неизменяемого для вызывающего 105-byte image, v1 layout сохранён; existing regression дополнена повреждёнными полями с корректным хешем. 13/13 source checks, 2/2 main blobs. Полный owner reconnect/restore открыт, SDK/xUnit/live SQL/WPF не выполнялись, Context7 quota exhausted. Claim снят, рабочая БД/версия/релиз без изменений. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — S-01 R50.06 PARTIAL: review-only inventory сохраняет callers динамического DML и EXEC; прямой CSV и runtime не менялись. [439ac327](https://github.com/xBonkx/CsharpGMC/commit/439ac3270120f6e8644ae1bff031dc13e8a13256), [cf09698b](https://github.com/xBonkx/CsharpGMC/commit/cf09698b0a080c39af1c4690a5a192a88527fa02); 8/8 source/JS checks, 2/2 main blobs, SDK/Roslyn/SQL/WPF не запускались; claim снят. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R34.03 PARTIAL / RELEASED (s01-chat-fix-terminal-2155): [PR #166 merged](https://github.com/xBonkx/CsharpGMC/pull/166) — Fix проверяет exact line ID/native note/system/contract и движение date/doc/note/user/fixation owner после всех записей; 25/25 статических сверок, 3/3 merged blobs, 10 новых не запущенных cases. Scoped writer/physical movement IDs/full header/ledger residual и SDK/SQL/WPF остаются открыты. Claim снят. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R63.06 PARTIAL / RELEASED (s01-chat-service-entry-audit-2156): на актуальном main другой агент s01-chat-service-entry-2156 занял тот же маршрут в R-ID TODO, появился коммит b645b3b3. Проверены входы People/Trash/Attachments и Core legacy admission; потенциальный gap повторного UI-допуска PeopleView.MutateAsync после await перед Task.Run и привязка retained PeopleView к исходному connection. Код не опубликован (atomic action failed; main проверен), статус не повышен. Передано владельцу активного маршрута; рабочая БД/версия/релиз не изменены. Context7 quota exhausted, сборка/SQL/WPF не выполнялись.

15.12.2026 — S-01 / R65 разведка main `202b9ded`: Release-сборка `GmcSmeta.slnx` — 0 ошибок, 397 предупреждений. `Core.Tests` на LF checkout: 5921/5979; 2 падения — реальные `reader.GetBoolean` в `SqlServerLetters.cs` и `SqlServerLettersBackup.cs` (нарушение width-independent reader policy), переведены на `SqlFlag.Read`, адресно `SqlIntegerTests` 57/57 PASS. Остальные 56 падений — устаревшие source-snapshot needle/счётчики и тестовые ожидания (выборочно сверены с исходниками, runtime-дефектов не установлено; полный разбор не проводился). CRLF checkout даёт 6 дополнительных ложных падений (локально `core.autocrlf=false`). Статусы R-ID не повышались; живая SQL/WPF/замеры/релиз не выполнялись.


15.12.2026 — R34.02/R34.04 PARTIAL / RELEASED (s01-chat-shipment-absence-2142): [PR #163 merged](https://github.com/xBonkx/CsharpGMC/pull/163) — global physical ID absence после всех записей в том же SQL batch, 16/16 статических сверок, 2/2 merged blobs, 6 новых неподтверждённых xUnit cases. Scoped writer/FIFO/receipt/readback/Undo и живой стенд открыты; SDK/SQL/WPF не запускались. Claim снят. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R22.02/R57.02/R53.06 PARTIAL: [формулы КП d2d43c28](https://github.com/xBonkx/CsharpGMC/commit/d2d43c2858d8567177d567553ee2a282b40bd566), [точный шаг Undo/Redo КС 6e525565](https://github.com/xBonkx/CsharpGMC/commit/6e52556506fd2039f8631fdefd9d4a4c2e7346d5), [защита закрытия КС 733c0d0e](https://github.com/xBonkx/CsharpGMC/commit/733c0d0e0e0d6a63b6199280787c88ad6c21cd0f). 48/48 адресных статических признаков, 6/6 published blobs на момент проверки каждого пакета, 135/135 независимых JS decision cases (не xUnit). Claims сняты, [доказательства и остаток](docs/S1_REMAINING_STEPS_20261214.md). SDK/xUnit/live SQL/WPF/замеры в этом проходе не запускались, Context7 ранее исчерпал квоту. Рабочая БД/версия/релиз без изменений.

15.12.2026 — R53.03/R56.05 PARTIAL: [0fe87019](https://github.com/xBonkx/CsharpGMC/commit/0fe8701979504c8f1e972ecdd200cf172d29bd61), [2043b0cd](https://github.com/xBonkx/CsharpGMC/commit/2043b0cd9bd1ce90029af1e695febcf627d12141) — Закупки сохраняют pending/Closing и собственную историю при отрицательной/неоднозначной journal reconciliation; consistent fence или прямой доказанный отказ допускает завершение, confirmed readback не повторяет DML. 14/14 source checks, 32/32 boolean decision vectors (не .NET), existing regressions обновлены. SDK/xUnit/live SQL/WPF не выполнялись, Context7 quota exhausted. Общий FIFO выдачи и аварийный стенд открыты. Claim снят, рабочая БД/версия/релиз без изменений. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026, 21:40 — S-01 PARTIAL: R16.04 (связь закупки у сохранённых строк), R45.06 (актуальность состава Excel) и адресная сверка R05.05. Общий второй пакет проверен на d2d43c28: 121/121 адресных xUnit (0 skipped), App.Checks cross-target Release 104 предупреждения/0 ошибок. Чужие изменения не затёрты. Context7 quota, официальные Microsoft Learn сверены; живые SQL/WPF, нагрузка и релиз не выполнялись. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R53.04/R53.06 PARTIAL: [323d8758](https://github.com/xBonkx/CsharpGMC/commit/323d87581592627a8a5589885fd717f3447caf83), [f6236176](https://github.com/xBonkx/CsharpGMC/commit/f6236176f5f9847a4c75da9f80899ac7f6de37c9) — КС-3 сохраняет pending/Closing guard после отрицательной/неоднозначной journal reconciliation, освобождает только unused reservation. 16/16 статических сверок, 16/16 независимых boolean decision vectors (не .NET), existing regression расширена. SDK/xUnit/live SQL/WPF не выполнялись, Context7 quota exhausted. Общий structural lifecycle открыт; claim снят. Рабочая БД/версия/релиз без изменений. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026, 21:30 — S-01 PARTIAL: R08.06 (журнал подписи КС‑2), R31.02 (точная связанная закупка), R41.05 (юридические поля архива), R44.05 (терминальная сверка Excel), R57.04 (локальное Undo), R60.01 (нативный текст). Общий пакет: 196/196 адресных xUnit, 0 skipped; App.Checks Release cross‑target, 102 предупреждения, 0 ошибок. Context7 quota, официальные Microsoft Learn сверены. Не проверялись живая SQL/WPF, нагрузка и релиз. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R52.05 закрыт по коду: 143/143 адресных .NET-проверок, прежние форматы эквивалентны. R52.04 и R52 открыты. [Доказательства](docs/S1_ADAPTER_CONTRACT_AUDIT_20261215.md). Остаток S-01: 48 / 145 / 20.

15.12.2026, 21:00 — S-01 PARTIAL: R08.02 (доступность «Новый акт»), R27.02 (единица Сводной), R33.04/R38.05 (нативные проверки выдачи и переноса), R41.03 (состав соглашения), R62.04 (типы количеств). Общий пакет: 176/176 выбранных xUnit (0 skipped) и App.Checks Release cross‑target (102 предупреждения, 0 ошибок). Context7 quota, официальные Microsoft Learn OUTPUT/EXCEPT/SqlClient/WPF сверены; живые SQL/WPF, нагрузка и релиз не выполнялись. [Результаты и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R53.04 PARTIAL: [fc8550f1](https://github.com/xBonkx/CsharpGMC/commit/fc8550f139039f53153dd70f6e0ecb5526c975e6) — безопасное освобождение только не переданного FIFO ticket для первого юридического договора/PDF/свойств объекта; восстановление черновика до отправки и защита pending после неизвестного COMMIT. 14/14 source checks, 32/32 независимых decision cases, 6/6 published blobs. SDK/xUnit/live SQL/WPF не выполнялись, claim снят; остальные structural/service writers открыты. Рабочая БД/версия/релиз без изменений. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R56.04 PARTIAL: [3047cb36](https://github.com/xBonkx/CsharpGMC/commit/3047cb36f68fd7f1656d737db5b2d514fa5859a0), [e3896b6f](https://github.com/xBonkx/CsharpGMC/commit/e3896b6fb4ddab6b2f0bd4ac0777563a5f1181d2) — точные post-audit ID/поля/ссылки тегов и native owner/primary set вложений до receipt; 19/19 source checks итогового main. SDK/xUnit/live SQL/WPF/замеры не выполнялись, claim снят. Остальные structural owners открыты; рабочая БД/версия/релиз без изменений. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R36.04 PARTIAL: [28f00618](https://github.com/xBonkx/CsharpGMC/commit/28f00618da03511b5f20f818a4b6ce17677db950), [b2496415](https://github.com/xBonkx/CsharpGMC/commit/b2496415b4e127c36e06f5d4e6370177cbbbe3b1) — recovered removal marker дополнительно сверяется с immutable physical ID обратной команды; existing Pilot расширен, 10/10 статических проверок. Общий writer удаления произвольной позиции и SDK/xUnit/live SQL/WPF остаются открыты; Context7 quota exhausted. [R-ID](docs/S1_REMAINING_STEPS_20261214.md). Claim снят, рабочая БД/версия/релиз без изменений.

15.12.2026 — **PARTIAL / RELEASED: R57.06 — s01-chat-ks-history-barrier-1215** (КС: подтверждённый no-op/утраченный стек, cursor continuity, allowlist; код cc858110, регрессия 6f2883e5, TODO 403896ae; 10/10 статических проверок, runtime не запускался; cross-owner критерии открыты).

15.12.2026 — R60.02/.03/.05 PARTIAL: [КС и этапы](https://github.com/xBonkx/CsharpGMC/commit/e2a1d0417c58fcd1eb836054b8e5de5badc37c8f), [Excel и перенос](https://github.com/xBonkx/CsharpGMC/commit/85e7c8c9bd6627dc72c857128a88f0d64e67813b). Общие проверки существующих item budgets перенесены до накопления больших наборов, история Excel больше не копируется целиком. 32/32 адресных статических сверки, 12/12 независимых арифметических/ASCII моделей, 10/10 опубликованных blobs. SDK/xUnit/live SQL/WPF/замеры не выполнялись; рабочая БД/версия/релиз без изменений. [R-ID](docs/S1_REMAINING_STEPS_20261214.md). Свои claims сняты.

15.12.2026 — R22.02 PARTIAL: [09f59c3e](https://github.com/xBonkx/CsharpGMC/commit/09f59c3e6c909c543dec62805481c41628af1db2), [fe299915](https://github.com/xBonkx/CsharpGMC/commit/fe299915b5d7f929ebe13a55e53162dfc11cc3a4) — scoped group formula uses exact pinned editor and common resolver, preserves =5 as =(5), no numbered picks/SQL/queue changes. 22/22 static checks, 2/2 main blobs; existing regression expanded, SDK/xUnit/live SQL/WPF unavailable, Context7 quota exhausted. Linked/derived numeric routes remain. [R-ID](docs/S1_REMAINING_STEPS_20261214.md). Claim s01-chat-kp-formulas-1215 released; working DB/version/release unchanged.

15.12.2026 — S-01: закрыты по статической сверке R21.05/R24.05 (общий owner, FIFO, exact readback, Materials own inverse); R59.07 PARTIAL ([код](https://github.com/xBonkx/CsharpGMC/commit/b9dcd5ac40384c5f3f384462bc03b94083bf64a6)), R63.08 PARTIAL, R28.01 открыт из-за linked graph. 75/75 статических признаков, SDK/xUnit/live WPF/SQL не запускались. [Профильный TODO](docs/S1_REMAINING_STEPS_20261214.md), собственные claims сняты.

15.12.2026 — R58.04/R59.08 PARTIAL: [18b74583](https://github.com/xBonkx/CsharpGMC/commit/18b745831d02931143d63f3818657c25abc9e9c1), [5ded678d](https://github.com/xBonkx/CsharpGMC/commit/5ded678d17e25b79e117a5279f50fa1ba3779645) — DirectorView блокирует открытие/экспорт в процессе WPF rebind и повторно проверяет generation после ItemsSource/selection, публикует кэш только после полного обновления UI. 14/14 статических сверок, existing regression расширена; SDK/xUnit/live SQL/WPF не выполнялись, Context7 quota exhausted. Общие критерии остаются открыты. Claim снят, рабочая БД/версия/релиз без изменений.

15.12.2026 — R59.06/R63.08 PARTIAL: [пакет ee91600f](https://github.com/xBonkx/CsharpGMC/commit/ee91600f7f1cfaa253750caa06c5b9893798372c), [5a8dcb2c](https://github.com/xBonkx/CsharpGMC/commit/5a8dcb2cd0d3754d77e3e7e307f1813400ca8e28) — полный SQL result закупочных отчётов и scoped выбор цеха защищены от stale/late результата; 25/25 статических сверок, 5/5 main blobs, без новых SQL round trips. SDK/xUnit/live SQL/WPF не выполнялись, Context7 quota exhausted. [R-ID](docs/S1_REMAINING_STEPS_20261214.md). Claim s01-chat-procurement-export-1215 снят, рабочая БД/версия/релиз без изменений.

15.12.2026 — R58.05/R58.06 PARTIAL: [573fbcd7](https://github.com/xBonkx/CsharpGMC/commit/573fbcd7eb64994b77d2f7abcd49dd95f7aa324c), [b695583c](https://github.com/xBonkx/CsharpGMC/commit/b695583ca08b5ae27a93d75fc8a1110ce52f6a25) — строгая проверка каждого terminal journal key (включая fence/no-op), верхней границы frozen window и SQL GUID order до обработки outcome. Некорректная страница не публикуется. 10/10 статических проверок, расширена существующая регрессия, сборка/xUnit/live SQL/WPF не выполнялись; Context7 quota exhausted. Полный owner lifecycle/стенд остаётся. Claim снят, рабочая БД/версия/релиз без изменений.

15.12.2026 — R62.06 PARTIAL: [225bb33d](https://github.com/xBonkx/CsharpGMC/commit/225bb33d7353fd6a8dcda18f73cfb32f410c8152), [04ce0b1e](https://github.com/xBonkx/CsharpGMC/commit/04ce0b1edda9a39f4dc2f59dff63350e178b97ed): единый запрет Failover Partner для scoped Pilot, 8/8 статических сверок, SDK/xUnit/live SQL/WPF не выполнялись. [Профильный TODO](docs/S1_REMAINING_STEPS_20261214.md). Claim снят, рабочая БД/версия/релиз без изменений.

15.12.2026 — R58.05 PARTIAL: [feed 61d6e400](https://github.com/xBonkx/CsharpGMC/commit/61d6e40075c4e9071630424ca58cc49d93049f8e), [reconcile f0a3a5ab](https://github.com/xBonkx/CsharpGMC/commit/f0a3a5ab2a565320463a7b6e664d2bc77cb07716), [Pilot 9cc465e4](https://github.com/xBonkx/CsharpGMC/commit/9cc465e46039d9efb54bcb3cb463139e93bb56f4), [7eb32915](https://github.com/xBonkx/CsharpGMC/commit/7eb3291525ad9de28f49f29a0b1de747a9dff4d3): strict terminal journal header, malformed fences cannot advance cursor, shared concurrent key guard, no extra SQL roundtrip; corrected retention fixture and 3 synthetic corruption cases. 21/21 source/blob checks; SDK/build/xUnit/live SQL/WPF/measurements unavailable, Context7 quota exhausted (Microsoft Learn reviewed). Full owner reconnect/restore and R72 open. Claim s01-chat-reconnect-1215 released. Working DB/version/release unchanged.

15.12.2026 — S-01, проход 20:30 (UTC+10): [пакет 590fb26c](https://github.com/xBonkx/CsharpGMC/commit/590fb26c13c8755042abfb633b7ecd92be8b4508), R18.05/R32.01/R36.06/R42.06/R57.05/R62.04 остаются PARTIAL. Адресные Core xUnit 168/168, сборка App.Checks cross-target Release прошла. Реальные Windows/SQL отдельно. [Критерии и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R53.06/.07 PARTIAL: [PR #154 / main 6a974f06](https://github.com/xBonkx/CsharpGMC/commit/6a974f06216c0959a3d6786c478581ad656cd27d) — standalone Закупки: общий guard окна и owner chain в обоих режимах, сохранение pending/unknown receipt и незавершённого ввода, без close-time commit/replay/SQL. 21/21 source checks, 3/3 merged blobs, 64/64 independent JS boolean vectors; existing regression расширена, SDK/xUnit/live SQL/WPF не выполнялись, Context7 исчерпан. Embedded lifecycle других owners остаётся. [R-ID и снятие claims](docs/S1_REMAINING_STEPS_20261214.md). Рабочая БД/версия/релиз без изменений.

15.12.2026 — R03.03/.04, R05.05 PARTIAL: [PR #152 / main cd298b83](https://github.com/xBonkx/CsharpGMC/commit/cd298b8305097018969e68784ed40fc6649e3272) — адресная сверка merged PR #93, точное native FLOAT сравнение исторических цен и строк доппозиций в отображённом графе/CAS/readback. 43/43 статических сверки, 2/2 merged blobs, 10/10 independent JS native vectors, 4/4 SMR calculations; существующий Pilot дополнен, не запускался. SDK/build/xUnit/live SQL/WPF отсутствуют, Context7 quota exhausted. Полный focused execution, exact peer evidence всех путей и особые формы остаются. [R-ID и снятие трёх claims](docs/S1_REMAINING_STEPS_20261214.md). Рабочая БД/версия/релиз без изменений.

15.12.2026 — R54.04: завершена статическая сверка 15 существующих structural/restore/file/tag/legal-create scope plans. Регистрация файла/PDF и создание соглашения используют Object Identity S; создание также exact Field(form) S против снятия тега. Metadata-only не получает новый identity fence; без глобальной блокировки, новых DML/DDL или SQL round trips. 124/124 статических сверок, 20/20 независимых JS сценариев; SDK/xUnit/live SQL/WPF/physical locks не выполнялись. [Доказательства](docs/SQL_CONCURRENCY_PROTOCOL_20261213.md), [R-ID](docs/S1_REMAINING_STEPS_20261214.md). R54 и ещё не перенесённые междоговорные writers R38/R42 открыты. Claim снят, рабочая БД/версия/релиз без изменений.

15.12.2026 — R34.02/.04 PARTIAL: [PR #151 / 269103c9](https://github.com/xBonkx/CsharpGMC/pull/151) — общий native survivor witness после DML/audit/revision подтверждает точные header, physical line/movement IDs, nullable scalars и owner в выбранной ведомости; RemoveRows замораживает IDs, Unfix использует SqlDmlCount и проверяет только предусмотренную очистку фиксации. 16/16 финальных статических признаков, 3/3 merged blobs; 20 подготовленных regression cases не запущены. Два чтения ведомости, память/блокировки не измерены; scoped writer/FIFO/receipt/readback/Undo и global deleted-ID proof остаются. SDK/xUnit/live SQL/WPF не выполнялись, Context7 quota exhausted (Microsoft Learn OUTPUT сверено). Claims сняты, рабочая БД/версия/релиз без изменений. [Доказательства](docs/S1_SHIPMENT_LEDGER_BATCH_20261213.md), [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R08.12 PARTIAL: [c5ad8888](https://github.com/xBonkx/CsharpGMC/commit/c5ad8888e49609ddde11382d93f016b03a943029), [26e8d25c](https://github.com/xBonkx/CsharpGMC/commit/26e8d25cad5f33cb9d3c07874c2f98f2ed60d6ef) — точный состав/owner/date удержаний КС-3, запрет тихой потери ненулевой суммы, сохранение явного нуля при неизменном preview; прежний gross из overview. Проверен существующий переход КС-3→КС-2; расширены регрессии скидки/ручной суммы. 12/12 статических сверок, 4/4 модели копеек; SDK/xUnit/live SQL/WPF не выполнялись, Context7 quota. Полная приёмка и legacy special-form parity остаются, claim снят; рабочая БД/версия/релиз без изменений. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R40.03/.04 PARTIAL: [PR #150 / main 31c1fbec](https://github.com/xBonkx/CsharpGMC/commit/31c1fbecc74185f6d20c4a1a5eaf640826fbd530) — общий DeleteSection сверяет точные ID/владельцев каскада и после audit/revision физическое отсутствие и оставшееся native дерево. 38/38 статических сверок, 3/3 merged blobs; source/Pilot расширены, SDK/xUnit/live SQL/WPF не запускались, Context7 quota exhausted. Scoped adapter/receipt/inverse и стенд остаются. [Доказательства](docs/S1_STRUCTURAL_ORDER_20261213.md), [R-ID и снятие claim](docs/S1_REMAINING_STEPS_20261214.md). Рабочая БД/версия/релиз без изменений.

15.12.2026 — R08.12 PARTIAL: [46ddd498](https://github.com/xBonkx/CsharpGMC/commit/46ddd498a3b904f7262a97e9e883b02d27ec2fd9) — общая дата КС-3 и gross из проекции обзора без повторной сортировки/суммирования, локальная дата только собственных актов. Регрессия mixed VAT/adjusted gross сохраняет различие группового native и одиночного legacy НДС. 10/10 статических проверок, 9/9 арифметических и 2/2 моделей даты; SDK/xUnit/live SQL/WPF не выполнялись, Context7 quota. Полная приёмка остаётся, claim снят; рабочая БД/версия/релиз без изменений. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — S-01, проход 20:00 (UTC+10): R08.05/R36.05/R42.01/R46.02/R55.04/R62.06 PARTIAL. Адресные Core xUnit 206/206 и App.Checks cross-target Release прошли. Три прежние статические проверки (Excel staging, строка архива и видимость ведомости) не исправлялись: их проверяемые участки вне этого пакета. Живой Windows/SQL, рабочая БД и выпуск не затронуты. [Критерии и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R10.03 PARTIAL: [64eac2f3](https://github.com/xBonkx/CsharpGMC/commit/64eac2f33ccb04f56b873b76ab5a589e7805613d) — точная native metadata системы ([order], heading, source_num) проверяется после direct SMR DML/audit в той же транзакции; target UPDLOCK/HOLDLOCK только в write path, независимая предыдущая правка не становится CAS. 21/21 статическая сверка, existing source regression расширена; SDK/xUnit/live SQL/WPF/замеры не выполнены, Context7 quota (официальная документация Microsoft Learn сверена). Связанные legal/stage формы остаются. Claim снят, рабочая БД/версия/релиз без изменений. [Доказательства](docs/S1_SMR_SYSTEM_TRANSFER_20261213.md), [R-ID](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R06.03 PARTIAL: direct special-form charge под прежним per-act quantity_graph fence сверяет exact historical native line digest до/после DML/audit, без глобальной блокировки и нового экранного снимка. [Доказательства](docs/S1_KS_SPECIAL_FORM_COVERAGE_20261215.md), [R-ID/claim снят](docs/S1_REMAINING_STEPS_20261214.md). 27/27 статических сверок, positive control и три rollback fault cases подготовлены; SDK/xUnit/live SQL/WPF/замеры не выполнялись. Formula/pos graph PR #93, manual allocations/linked forms открыты. Рабочая БД/версия/релиз без изменений.

15.12.2026 — R08.12 PARTIAL: [PR #149 / main c0e4306](https://github.com/xBonkx/CsharpGMC/commit/c0e4306b3a4f3dc70c15791a2a7dbe01d1500641) — общий reader при первом переходе КС-3 → КС-2 сверяет точные ID и нативные строки выбранного акта в том же Snapshot; не только суммы. Обычный refresh без дополнительного чтения. 24/24 статические сверки, 8/8 merged blobs; SDK/xUnit/live SQL/WPF не выполнялись, Context7 quota exhausted (Microsoft Learn fallback). Legacy VAT/стенд остаются. [Доказательства и снятие claim](docs/S1_REMAINING_STEPS_20261214.md). Рабочая БД/версия/релиз без изменений.

15.12.2026 — R40.02 PARTIAL: общий AddSection для системы/раздела после аудита и revision bump сверяет полный native ID/parent/order, неизменяемые поля, пустоту нового раздела и исходный owner одним дополнительным streaming readback. [Доказательства](docs/S1_STRUCTURAL_ORDER_20261213.md), [R-ID и снятие claim](docs/S1_REMAINING_STEPS_20261214.md). 27/27 статических сверок, три fault cases подготовлены; SDK/xUnit/live SQL/WPF не выполнялись. Scoped UI/adapter/FIFO/receipt/Undo остаются. Рабочая БД/версия/релиз без изменений.

15.12.2026 — R33.02/.03 PARTIAL: exact native created_at/FLOAT при Edit, global ID absence и исходный position/system/object/name при Delete после DML/audit, без дополнительных SQL round trips. [Доказательства](docs/S1_MOVEMENT_BATCH_20261213.md), [R-ID и снятие claim](docs/S1_REMAINING_STEPS_20261214.md). 23/23 статических сверок, SDK/xUnit/live SQL/WPF не выполнялись; scoped adapter/receipt/FIFO/Undo остаются. Рабочая БД/версия/релиз без изменений.

15.12.2026 — S-01, проход 19:30 (UTC+10): R08.14/R36.03/R41.02/R49.04/R59.08/R62.01 остаются PARTIAL. Адресные Core xUnit 238/238 и App.Checks cross-target Release (101 предупреждение, 0 ошибок) прошли. Две старые статические проверки вне изменённых путей (поставщик и поле Metadata) не исправлялись; входы второй побайтно совпадают с базой. Живой Windows/SQL, рабочая БД и выпуск не затронуты. [Подробности, критерии и снятые claims](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R11.04 PARTIAL: [PR #146](https://github.com/xBonkx/CsharpGMC/pull/146), [merge a8316698](https://github.com/xBonkx/CsharpGMC/commit/a8316698da3210365020dce884e0758e9971631d) — exact post-audit membership and unsigned permission for price-like group in existing SQL readback, including source/no-op rows; no additional roundtrip. Existing rollback-only Pilot extended with two trigger faults. 18/18 static checks, 3/3 main changes verified; SDK/build/xUnit/live SQL/WPF not executed. [Evidence and claim released](docs/S1_REMAINING_STEPS_20261214.md). R60/catalog/linked forms remain open, no DB/version/release changes.

15.12.2026 — R33.01 PARTIAL: [код fdafe927](https://github.com/xBonkx/CsharpGMC/commit/fdafe927c2589a4df45048e32618902476baf382), [source 79c64b2f](https://github.com/xBonkx/CsharpGMC/commit/79c64b2fd10eed0832e4f098e9ee180b7dc4812d), [SQL fault 83fc89cc](https://github.com/xBonkx/CsharpGMC/commit/83fc89ccb2b722ca2237e217322af70988f36edb): точный target system/object/native name после всех DML/audit, без новых SQL round trips. 22/22 статических признаков; SDK/build/xUnit/live SQL/WPF не выполнялись. [Доказательства](docs/S1_MOVEMENT_BATCH_20261213.md); scoped adapter/receipt/FIFO остаются. Claim снят, рабочая БД/версия/релиз без изменений.

15.12.2026 — R06.04 PARTIAL / claim released s01-r0604-opening-native-1727: [shared exact opening read](https://github.com/xBonkx/CsharpGMC/commit/acad6af6cdbd9d55fd28338dec56f8f68fadd86c), [fingerprint and post-audit proof](https://github.com/xBonkx/CsharpGMC/commit/d38487b8782352f297ed94195dd53af0f2adc8db), [existing regression](https://github.com/xBonkx/CsharpGMC/commit/78c84f00eeed83f95f6eabb0346acd8af1c48cea): preserve raw opening marker in existing storage alongside parsed opening, NULL distinct from empty and exact whitespace, shared reader replaces duplicate SQL construction without extra calls. Before/after legal group write checks raw and parsed opening; unrelated revision stays independent. 13/13 static source checks on main; SDK/xUnit/live SQL/WPF not executed. Context7 SQL Server OUTPUT is pre-trigger and SQL string comparison pads spaces; 2012 docs not indexed. Other special forms/deductions and runtime remain open; working DB/version/release unchanged.

15.12.2026 — R10.03 PARTIAL: [PR #144](https://github.com/xBonkx/CsharpGMC/pull/144), [41a21211](https://github.com/xBonkx/CsharpGMC/commit/41a212115426f921ca34093ffd08a3d1cb88b679) — exact transaction-local native discount witness in direct system amount readback after audit; independent prior discount survives write/inverse. No additional SQL roundtrip/writer. Existing source/Pilot regression extended, 20/20 static checks; SDK/build/xUnit/live SQL/WPF not executed. [Evidence](docs/S1_SMR_SYSTEM_TRANSFER_20261213.md), [claim released](https://github.com/xBonkx/CsharpGMC/commit/fa2a89917b441e7cbe6edb53a1bc9da3088ef6ce). Linked legal/stage forms remain open; working DB/version/release unchanged.

15.12.2026 — R11.05 PARTIAL / claim released s01-r11-05-markup-1709: [bulk markup owner/display guard](https://github.com/xBonkx/CsharpGMC/commit/9e2f4b95f31b711df92e185f540bd1a4557cb758), [regression](https://github.com/xBonkx/CsharpGMC/commit/ca193685dc136919aac2197a855e847f30ffdf22), [R-ID](docs/S1_REMAINING_STEPS_20261214.md). 12/12 static checks; other financial fields/linked forms and runtime remain open; no DB/release changes.

15.12.2026 — R08.14 PARTIAL; собственный claim s01-r08-14-owner-1709 снят. [Refresh/selection a8cbcd72](https://github.com/xBonkx/CsharpGMC/commit/a8cbcd72292286629069d32285e91113241bbeeb), [reload 53620182](https://github.com/xBonkx/CsharpGMC/commit/53620182f1c746a162ee67bf4023e363ad9a3dd8), [close 2f478662](https://github.com/xBonkx/CsharpGMC/commit/2f478662fb915409399b937a5c290369dedd7670), [existing source regression 11bbd451](https://github.com/xBonkx/CsharpGMC/commit/11bbd45139fd78c080f74f7a636679712716111a): общий guard refresh/resume/read при pending intent или несохранённом начислении; ручная reconciliation и обязательный readback сохранены; после CommitEditor повторная проверка перед сменой акта; Closing защищает исходного owner при незавершённом вводе. Без нового FIFO/SQL/DDL. Context7 /dotnet/wpf: Dispatcher affinity, отмена только незапущенного dispatcher operation. 12/12 адресных статических сверок опубликованных blobs, не xUnit. При записи доказательства обнаружен параллельный claim s01/r08-14-act-owner-1709 в R-ID TODO, появился после собственного опубликованного claim в CURRENT_TASK; чужую отметку не менять, изменения остановлены. Полный owner/navigation и сборка/SQL/WPF не подтверждены; галочки не повышены. Рабочая БД/версия/релиз без изменений.

15.12.2026 — R07.01 PARTIAL: [core](https://github.com/xBonkx/CsharpGMC/commit/a7d6ee769214cfb0f9128768d71d3a4b77e81be4), [loader](https://github.com/xBonkx/CsharpGMC/commit/898cf698039071c602e1f5cc7d709d03cbeed7af), [source](https://github.com/xBonkx/CsharpGMC/commit/04d0fc2dd1fb09d9db4120654036eef6db6d1dec), [Pilot](https://github.com/xBonkx/CsharpGMC/commit/c8464d3d44866db0a5c912d1e7cc4083b1d58cfa). Exact act/contract ID, reused InvalidActLinesPredicate, physical stage parent/object/agreement and declared source root/system in same Snapshot before display; no additional SQL roundtrip or writer admission. Static source and signature checks verified; Context7 Snapshot reviewed. Existing Pilot covers physical stage act, wrong owner and invalid source; SDK/xUnit/live SQL/WPF not executed. Standard stage KP editor navigation not established (main/dop gate), R07.01 remains open; [claim released](https://github.com/xBonkx/CsharpGMC/commit/9c9fa58d1e1fdbae2c45727b67837c97b709d0d5). Working DB/version/release unchanged.

15.12.2026 — R27.04: завершена реализация и статическая сверка финансового readback/own inverse допущенных штатных маршрутов Сводной. [24be979a](https://github.com/xBonkx/CsharpGMC/commit/24be979a39fc6c46445af7778f945da57798c251) — exact receipt identity, native scalar/formula, полный position identity и исходный work_cost для markup в том же bounded Snapshot. [df1cf490](https://github.com/xBonkx/CsharpGMC/commit/df1cf4903ffe95e2d378746177dd793c5367de7a) — перенос СМР проверяет полный source scope, не только receipt targets. Transport owner/note и общий FIFO/CAS/receipt/inverse сохранены. 36/36 статических сверок, существующие source/Pilot regressions расширены; сборка/xUnit/live SQL/WPF не выполнялись. Микро-ID закрыт, claim снят; R27.02/.03, неподключённые связанные формы и фактическая приёмка остаются. Рабочая БД/версия/релиз без изменений. [Доказательства и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R56.01: завершена реализация и статическая сверка exact receipt/readback текущих допущенных ячеек и финансовых маршрутов EstimateView. [PR #139](https://github.com/xBonkx/CsharpGMC/pull/139), [fb5e0110](https://github.com/xBonkx/CsharpGMC/commit/fb5e0110397c437102b0652c6eafc43545e3d55e): скидка проверяет exact operation/session/fingerprint/count, owner epoch/contract/object/agreement/base и native ставки собственных targets одним проходом по отсортированным КС; независимые чужие суммы/row version не блокируют сверку. SAFE СМР использует identity прямых статей; неизвестный financial adapter отклоняется. Общий FIFO, exact receipt, complete Snapshot, journal-only recovery сохранены. 32/32 статических сверки, 5/5 merged blobs совпали, существующие source/unit regressions расширены; сборка/xUnit/live SQL/WPF не выполнялись. Микро-ID закрыт, claim снят; R56.02–.05, недопущенные domain writers и стенд остаются. Остаток по строкам: 48 R-ID до завершения реализации и аудита, 64 всего, 237/342 микро-ID, 20 проходов R64. Рабочая БД/версия/релиз без изменений. [Декомпозиция](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R53.03 PARTIAL: [f3ae8a00](https://github.com/xBonkx/CsharpGMC/commit/f3ae8a00925c89502db002933d8a0172329bc9cd) — закупки резервируют и передают ticket в существующий FIFO синхронно, до первого await; exact complete cursor/session/epoch/loaded owner, pending/Closing guard до admission, unused ticket освобождается при отказе до передачи, UI остаётся responsive. После передачи seal/drain и journal-only recovery без автоматической повторной записи. 32/32 статических сверки, сборка/xUnit/live SQL/WPF не выполнялись. Scoped writer выдачи R33/R34 отсутствует, поэтому R53.03 остаётся открыт; claim снят. Рабочая БД/версия/релиз без изменений. [Доказательства и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R27.03 PARTIAL: [c2dc80d7](https://github.com/xBonkx/CsharpGMC/commit/c2dc80d7aead185410bf8bb78f885db6c9505b4b), [1c3fb3d2](https://github.com/xBonkx/CsharpGMC/commit/1c3fb3d2e07cca34210903c233ec2170732b4cb0) — filtered numeric/markup группы Сводной сохраняют точные видимые targets и отдельное доказательство полного состава из исходного Snapshot; existing membership scan проверяет полный состав, скрытые строки не получают DML/receipt/inverse. Прежний evidence для полной группы сохранён. 37/37 статических сверок, 7/7 JS-моделей, SDK/xUnit/live SQL/WPF не выполнялись. Procurement-dependent/linked/component формы, R27.02/.04 и приёмка остаются; R27.03 открыт, claim снят. Рабочая БД/версия/релиз без изменений. [Доказательства и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R57.01 PARTIAL: [PR #138](https://github.com/xBonkx/CsharpGMC/pull/138), [39203437](https://github.com/xBonkx/CsharpGMC/commit/39203437d790faa02704f764169e249ee6fced58) — единая локальная история КП/Материалов/Сводной/Итогов проверяет complete displayed/observed cursor, enabled kind, exact own confirmed receipt/session/epoch; незавершённый редактор не теряет ввод при Undo/Redo. Подписанные документы допускают inverse только разрешённых внутренних cost_note/cost_color, прежние signed numeric/financial guards сохранены. Общий FIFO/CAS/receipt без дополнительных SQL. 26/26 статических сверок, существующая source regression расширена, сборка/xUnit/live SQL/WPF не выполнялись. Общая скидка без exact inverse, недопущенные domain writers и стенд остаются; R57.01 открыт, claim снят. Остаток по строкам: 48 R-ID до завершения реализации и аудита, 64 всего, 239/342 микро-ID, 20 проходов R64. Рабочая БД/версия/релиз без изменений. [Декомпозиция](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R24.01 PARTIAL: [PR #137](https://github.com/xBonkx/CsharpGMC/pull/137), [7960daa4](https://github.com/xBonkx/CsharpGMC/commit/7960daa481f7667da3cd000f80101ffed455660c) — перед записью закупочной цены Материалов native field/epoch/contract/position/system/parent/name/unit и nullable Plan сверяются с той же display-конверсией, не с фактом; одиночный raw plan и separate effective fact, полный same-group и прежний formatter. Общий FIFO/CAS/receipt/inverse сохранены без дополнительных SQL-запросов. 30/30 статических сверок, source и signed Pilot stale/clear/Undo расширены, сборка/xUnit/live SQL/WPF не выполнялись. Связанные формы/комплектующие пока не допущены, R24.01 открыт, claim снят. Остаток по строкам: 48 R-ID до завершения реализации и аудита, 64 всего, 239/342 микро-ID, 20 проходов R64. Рабочая БД/версия/релиз без изменений. [Декомпозиция](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R27.01: реализован исходный контекст штатного одиночного числового ввода Сводной. [UI и source regression](https://github.com/xBonkx/CsharpGMC/commit/726248462ce5e1c14184ad73d1fbbebc4261cce5), [Pilot](https://github.com/xBonkx/CsharpGMC/commit/0a95c1ac695367a0d1d5cab581ed840721ec5064). До редактирования закреплены row/column/ordered IDs/display и полный cursor/owner/observed/nonce/connection; при изменении контекста ввод не отправляется и не переходит в legacy. Общие Snapshot/FIFO/CAS/receipt/readback/inverse сохранены без дополнительных SQL-запросов. 39/39 статических сверок, SDK/xUnit/live SQL/WPF не выполнялись. Микро-ID закрыт по реализации, claim снят; R27.02–.04, связанные формы и фактическая приёмка остаются. Рабочая БД/версия/релиз без изменений. [Доказательства и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R10.03 PARTIAL: [прямая сумма СМР отдельной системы](https://github.com/xBonkx/CsharpGMC/commit/c29cc1339baf0d94414ebe0df1487ae3737d68e6) и [штатное меню](https://github.com/xBonkx/CsharpGMC/commit/6eade006281fcbfd4fb300c038f54de6be7b23a4) независимого owned KP в systems используют existing system writer/FIFO/receipt/Undo без смены режима или агрегата work_sell, exact native parent/name/NULL, shared fences и post-trigger proof. 37/37 статических сверок, две существующие регрессии расширены; SDK/xUnit/SQL/WPF не запускались. Связанные формы/этапы и полная приёмка остаются, R10.03/R10 открыты. [Доказательства и остаток](docs/S1_REMAINING_STEPS_20261214.md). Claim снят; рабочая БД/версия/релиз без изменений.

15.12.2026 — R52.05 PARTIAL: [ba774599](https://github.com/xBonkx/CsharpGMC/commit/ba7745998def7d3eb30f131304da5765ddb1a03d) — общий размер v1 заголовка и проверка минимального размера journal entries до allocation; wire layout и точные checks сохранены. 12/12 статических сверок, existing notification regression расширена, SDK/xUnit/SQL/WPF не запускались. R52.05 открыт, claim снят; рабочая БД/версия/релиз без изменений. [Доказательства](docs/S1_ADAPTER_CONTRACT_AUDIT_20261215.md).

15.12.2026 — R53.01: общий FIFO штатных КП/Материалов/Сводной/Итогов сверён по реализации. [PR #136](https://github.com/xBonkx/CsharpGMC/pull/136), [ead9f8a9](https://github.com/xBonkx/CsharpGMC/commit/ead9f8a9c563b611c9f01f96c1280ebb3fc778e5): единый guard session/epoch/complete cursor/connection/nonce до reservation; одиночный ввод требует пустого FIFO, исключение до передачи ticket не считается unknown COMMIT, освобождается только unused ticket. Общий FIFO, bounded burst, journal-only recovery, exact receipt/readback и legacy запрет сохранены. 33/33 статических сверки, 4/4 merged blobs совпали, две существующие source regressions расширены; SDK/xUnit/live SQL/WPF не выполнялись. Микро-ID закрыт, claim снят; R53 и недостающие domain writers остаются. Остаток по строкам: 48 R-ID до завершения реализации и аудита, 64 всего, 240/342 микро-ID, 20 проходов R64. Рабочая БД/версия/релиз без изменений. [Декомпозиция](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R26.02 PARTIAL: [пометки и цвет комплектующих](https://github.com/xBonkx/CsharpGMC/commit/4748c4b0068676484c076b2a640cb740427e69f8) подключены через существующий owned note writer/FIFO/receipt/inverse. Нативный parent/system/epoch, одна bounded проекция обоих полей, guard после триггеров, root-only группировка; числовой/закупочный допуск не расширен. 34/34 статических сверок, две существующие регрессии расширены; SDK/xUnit/SQL/WPF не запускались. R26.02/R26 открыты, claim снят. [Доказательства и остаток](docs/S1_REMAINING_STEPS_20261214.md). Рабочая БД/версия/релиз без изменений.

15.12.2026 — R58.01: общий feed четырёх штатных embedded вкладок КП/Материалов/Сводной/Итогов сверён по исходникам; [PR #135](https://github.com/xBonkx/CsharpGMC/pull/135), [f0628e8f](https://github.com/xBonkx/CsharpGMC/commit/f0628e8fdc2c7cf4cd13b561f6e7049e0470d583) — foreground Материалы сохраняют enabled kinds в том же Snapshot/cursor, первый idle poll может использовать общий доказанный unchanged shortcut, без обязательной полной проекции. Changed/history/capability fallback и запрет legacy сохранены. 26/26 адресных статических признаков, 4/4 merged blobs совпали, две существующие source regressions обновлены; SDK/xUnit/live SQL/WPF/замеры не выполнялись. Микро-ID закрыт, claim снят; R58.02–.06 и приёмка остаются. Остаток по строкам TODO: 48 R-ID до завершения реализации и аудита, 64 всего, 244/342 микро-ID, 20 проходов R64. Рабочая БД/версия/релиз без изменений. [Декомпозиция](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R52.05 PARTIAL: [05d93aae](https://github.com/xBonkx/CsharpGMC/commit/05d93aae604796f6551778e397a230c7b17cfab2), [9f460c66](https://github.com/xBonkx/CsharpGMC/commit/9f460c66249b59d4b47550d23418bd697c64ac8a) — единый bounded binary SHA-256 pipeline для request и evidence, прежние форматы/лимиты сохранены; [6075220b](https://github.com/xBonkx/CsharpGMC/commit/6075220b272c675b8b278b1c0c77a87a22c81ab9) — расширен существующий golden test v1/v2. 11/11 source checks, 2/2 независимых binary vectors; SDK/xUnit/SQL/WPF не выполнены, R52.05 открыт, claim снят. Остаток по фактическим строкам: 48 R-ID до завершения реализации и аудита, 64 всего, 245/342 микро-ID, 20 проходов R64. Рабочая БД/версия/релиз без изменений. [Доказательства и остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R15 PARTIAL: [exact inline removal](https://github.com/xBonkx/CsharpGMC/commit/cebc30807b715547c7500017b2b2a4d46d9b525b) переиспользует существующий physical-ID binder и DML возврата/очистки, без старых auxiliary DELETE; inline pruning/legacy/bulk semantics сохранены. 20/20 статических сверок, 2 существующих регрессии расширены, SDK/xUnit/SQL/WPF не запускались. Точный auxiliary cascade остаётся открыт; claim снят. [Доказательства и остаток](docs/S1_REMAINING_STEPS_20261214.md). Рабочая БД/версия/релиз без изменений.

15.12.2026 — R63.02: критерий текущих входов КП/Материалов/Сводной/Итогов закрыт по исходникам; прямой legacy enqueue/worker, group/cost accepted owner, скидка после lock и frozen legacy UndoManager. [КП](https://github.com/xBonkx/CsharpGMC/commit/66f1e7aafd3c839d693aca655360f4ac2506c239), [Undo](https://github.com/xBonkx/CsharpGMC/commit/92355282f43babb02719ef080fdba92a76f3156b), [TODO](docs/S1_REMAINING_STEPS_20261214.md). 25/25 адресных статических сверок, существующие source regressions обновлены; SDK/xUnit/SQL/WPF не запускались. Claim снят, недостающие scoped writers и R63/R62/R74 остаются; рабочая БД/версия/релиз без изменений.

15.12.2026 — R45.01: общий matching planner спецификации закрыт по исходникам; точные пары систем и unmatched root groups, неоднозначность отклоняется, перенос цены из exact MatchingIds без name lookup, исторический pos_id unchanged. [Planner](https://github.com/xBonkx/CsharpGMC/commit/f6033429fce05dc6bf088f7d4798eeb60ddc630f), [source ID](https://github.com/xBonkx/CsharpGMC/commit/8c8da8dd7006fbc4940fdd4c3cd0ebdd1767a716), [регрессии](https://github.com/xBonkx/CsharpGMC/commit/b50cbcd1efcd6ef53b79eccc2ffd454a572abedb). 24/24 адресных статических сверок, 11 новых pure regression cases подготовлены; SDK/xUnit/SQL/WPF не запускались. Claim снят, R45.02–.06 и полный scoped Apply/Undo остаются; рабочая БД/версия/релиз без изменений. [TODO](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R63.03: критерий текущих входов КС/этапов закрыт по исходникам; [КС-2](https://github.com/xBonkx/CsharpGMC/commit/6f6a9d5e94a9e364efd44f1f0f20ea716fcc829f), [КС-3](https://github.com/xBonkx/CsharpGMC/commit/32efa6ff09ecb9881e2374c277316111746fd987), [реквизиты](https://github.com/xBonkx/CsharpGMC/commit/d1a3eefe130719f8747583eea7b0a6f2c34cd1af). 32 штатных legacy write call sites сверены; 15/15 адресных статических проверок, три существующих source regression обновлены; SDK/xUnit/SQL/WPF не запускались. Claim снят, R63/R62/R74 и перенос недостающих writers остаются; рабочая БД/версия/релиз без изменений. [TODO](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R63.04: критерий текущих штатных входов закупок/выдачи закрыт по исходникам; [код](https://github.com/xBonkx/CsharpGMC/commit/cbc235b5631d228d9e4bef1ea1fcf22c58875e61), [regression](https://github.com/xBonkx/CsharpGMC/commit/f7b4d0219d420da2fb5dfa68658cdb31121a5bb9). Общий live legacy admission обоих хозяев закупок перед modal/queue/read/publish/export; 15 procurement + 9 shipment write call sites сверены, общий guarded Revision и transaction protocol lock без дополнительных SQL-запросов. 34/34 статических проверок, SDK/xUnit/SQL/WPF не запускались. Claim снят, R63/R31–R34/R62/R74.05 остаются; рабочая БД/версия/релиз без изменений. [TODO](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R22.05 PARTIAL: [1c19f3a3](https://github.com/xBonkx/CsharpGMC/commit/1c19f3a37e7fd7b4f8fe0f0506de9b241a77dd85) повторно применяет общий plain dependency/active archive/agreement mapping predicate в существующем post-audit SELECT ручной площади; rollback-only Pilot [434b2446](https://github.com/xBonkx/CsharpGMC/commit/434b2446592274e30ef8ec434530bd7c55c79b0c) дополнен появлением дочерней связи. 14/14 статических сверок, SDK/SQL/WPF не запускались; полный граф RefreshAreaParent/linked forms открыт. Claim снят, рабочая БД/версия/релиз без изменений. [TODO](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R31.03 PARTIAL: [7f4fce70](https://github.com/xBonkx/CsharpGMC/commit/7f4fce70f014090701e4287aeb69cf1737bd35ea) — ядро CreateDopFromExtras без meta.rev/COMMIT, bounded hierarchy/act preflight без двух SQL-команд на корень, exact native IDs сохранены, SqlDmlCount. 16/16 static checks; SDK/SQL/WPF не выполнялись. Scoped linked graph/cross-document fences/receipt остаются; claim eab654e6/12deff99 снят. Остаток: 50 R-ID до завершения реализации и аудита, 66 всего, 267 микро-ID, 20 проверок R64. [TODO](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — **R08.03: критерий реализации выполнен, бронь снята** — `main`, s01-r08-03-delete-cascade-1411: штатное удаление обычной КС-2, точный каскад и сохранение защищённых ссылок, формул и соседних актов; финальная сверка после аудита, общий FIFO/receipt. 35/35 статических сверок, Pilot/source регрессии подготовлены, не запущены. Подробнее TODO, 087476d5. R08/S-01 открыты; особые/этапные формы, сборка/SQL/WPF и масштабные проверки отдельно. Остаток на момент сверки: 66 R-ID, 262 вложенных, 20 проходов аудита.

15.12.2026 — R08.04 закрыт критерий штатного подключения реквизитов КС-2; R08.02 PARTIAL — восстановлен штатный scoped create текущего источника (точный tree/editor cursor, общий lifecycle), усилены native after-audit proofs обоих маршрутов; 25/25 статических сверок, существующие регрессии подготовлены. [TODO](docs/S1_REMAINING_STEPS_20261214.md), [a9338bd1](https://github.com/xBonkx/CsharpGMC/commit/a9338bd1c8b74d1825d0886d6a42af37854f0649). Свои claims сняты; другой источник из одного host, специальные/этапные формы, сборка/xUnit/live SQL/WPF открыты; рабочая БД/релиз без изменений. Остаток: 66 R-ID, 268 микро-ID, 20 проходов R64.

15.12.2026 — R26.03: критерий atomic refusal при изменении состава допущенных полных групп Материалов закрыт по исходникам, [580d919d](https://github.com/xBonkx/CsharpGMC/commit/580d919d3af758f4ccc70ea9b342ce903bf23a7f), 13/13 static checks, расширены existing Pilot (departure/equal-count replacement/same-union swap/explicit entering group). SDK/SQL/WPF не выполнялись, parent R26 открыт; собственная бронь 5c9c93a1 снята. Остаток: 50 R-ID до завершения реализации и аудита, 66 всего, 269 микро-ID, 20 проверок R64. [TODO](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R28.03 PARTIAL, **ОСВОБОЖДЕНО** r28-03-rounding-1340: [код f679d0b4](https://github.com/xBonkx/CsharpGMC/commit/f679d0b4892ed75ffbd4a58cc914bbd561e4b20e) — canonical Summary cost сохраняется в Итогах до финального форматирования, как в full build, так и scoped delta; pure grid использует общий amounts. 5 независимых Python decimal примеров; существующие тесты расширены, .NET SDK отсутствует. Полная SQL/WPF сверка всех fact/plan, linked forms, фильтров и client/document totals открыта. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md). Остаток: 66 R-ID, 270 микро-ID, 20 проходов R64.

15.12.2026 — R52.05 PARTIAL: [4bf50670](https://github.com/xBonkx/CsharpGMC/commit/4bf5067079f95be76ec4f032d95e2ca8f1d3c7b6) — общая потоковая JSON evidence для КС и supplier costs, без нового wire format, сверены remaining distinct formats; 12/12 source checks, новый regression не запущен (SDK отсутствует). Claim 51f66d68/159bdfce снят. Остаток: 50 R-ID до завершения реализации и аудита, 66 всего, 270 микро-ID, 20 проверок R64. [Доказательства](docs/S1_ADAPTER_CONTRACT_AUDIT_20261215.md).

15.12.2026 — **ОСВОБОЖДЕНО R37.04**: завершена реализация штатной перестановки выбранных строк внутри системы. Единый существующий planner/atomic writer, без нового DML, без meta.rev и без расширения lock scope. Перед callbacks зафиксированы exact selection/snapshot/owner/nonce/session/connection/complete cursor, проверяется same journal continuation и конкретный enabled kind; indent/transfer имеют свой допуск. Post-COMMIT scope proof использует уже прочитанное native tree: owner/system identity/parent/source, membership, position parent/source/out_of_kp; существующий receipt проверяет полный порядок. Existing Pilot расширен positive/peer-parent/peer-membership/maximum, source check на keyboard/menu/drag. [Код](https://github.com/xBonkx/CsharpGMC/commit/82d19b5fa3d5adf3f73d828564e43ab8c5da9a04); 21/21 адресных статических сверок, 87/87 строковых assertions (не xUnit). Context7 /dotnet/wpf: CommitEdit вызывает CellEditEnding/RowEditEnding и синхронный dispatcher flush; контекст закрепляется до них. R37.05, R38 и R37 целиком открыты до проверки всех зависимых данных и acceptance; сборка/xUnit/live SQL/WPF не выполнялись. Рабочая БД/версия/релиз без изменений. Остаток: 50 R-ID до завершения реализации и аудита, 66 всего, 270 микро-ID, 20 проходов R64.

15.12.2026 — R08.01/.07 завершены по исходным критериям штатного чтения КС-2/КС-3: полный курсор родительского owner при первом bind, exact continuation при reload/feed, точный ключ группы при member report; 20/20 source checks, существующие регрессии подготовлены. [TODO и доказательства](docs/S1_REMAINING_STEPS_20261214.md), [704f928b](https://github.com/xBonkx/CsharpGMC/commit/704f928b4e7d32f277fa00eb91df94efffc5b47b). Свои claims сняты, R08 открыт; сборка/xUnit/live SQL/WPF не выполнялись, рабочая БД/релиз без изменений. Остаток: 66 R-ID, 271 микро-ID, 20 проходов R64.

15.12.2026 — R15 PARTIAL: [9168c66a](https://github.com/xBonkx/CsharpGMC/commit/9168c66a29e095e9e4d49b7cd260f4f62d08fab0) — исходный граф распределения фиксируется до modal confirmation, exact document/nonce/source after dialog; 10 статических проверок, source tests обновлены, SDK/SQL/WPF не запускались. Своя бронь 84e3291a снята. R15.01–.05 ранее отмечены, родитель остаётся открытым из-за auxiliary cascade/зависимых маршрутов. Остаток: 50 R-ID до завершения реализации и аудита, 66 всего, 273 микро-ID, 20 проверок R64. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R50.07 PARTIAL, **ОСВОБОЖДЕНО** r50-07-deferred-exact-1335: [код eaa407ea](https://github.com/xBonkx/CsharpGMC/commit/eaa407ea2f9e66aa84ef20e77d22b8f241144a3f) — вместо wildcard исключений 66/66 точных owner signatures/evidence в 9 файлах, отказ до перезаписи CSV при изменении признаков. 12/12 изолированных Python predicate checks (2 записи), существующий unittest расширен на 66 записей, полный suite не запущен. Штатные guards ПТО/паспортов/металла сверены, активный DeleteObject/metal_entries не исключён. [Доказательства](docs/S1_COVERAGE_MATRIX_20261213.md#r5007--точные-отложенные-owners-15122026-partial). Полный новый Roslyn, транзитивный/external граф R50.06 и полнота R50.07 открыты. Остаток: 66 R-ID, 271 микро-ID, 20 проходов R64.

15.12.2026 — **ОСВОБОЖДЕНО R39.01/.02/.04**: завершены исходные критерии штатного допущенного rename/sibling order/readback; F2 больше не проходит legacy guard. Контекст owner/nonce/session/connection/identity/complete cursor/selected/current row закреплён до commit/modal/menu, после callbacks проверяется same generation. Exact post-COMMIT structural scope дополняет прежний receipt без второго SQL read. Existing Pilot расширен (own readback, unrelated peer rename, peer order/parent/membership supersession); source assertions актуализированы. [Код](https://github.com/xBonkx/CsharpGMC/commit/c5691dfb29df86e1d16b354e84298cf27f885cbb), [регрессии](https://github.com/xBonkx/CsharpGMC/commit/8d0ba239ee139885a84dc57b8842cdaa71745e68); 19/19 адресных статических сверок, 59/59 связанных string assertions (не xUnit). Context7 /dotnet/wpf: ShowDialog выполняет modal dispatcher loop, DataGrid Begin/CommitEdit и routed callbacks могут изменить target. R39.03 и R39 открыты: direct signed KS/live print и legacy name shapes, linked/large runtime parity, сборка/SQL/WPF/замеры. Рабочая БД/версия/релиз без изменений. Остаток: 50 R-ID до завершения реализации и аудита, 66 всего, 273 микро-ID, 20 проходов R64.

15.12.2026 — R52.04 PARTIAL: завершена исходная сверка оставшихся 15 из 40 adapters; расширена схема проверки 43 типов/42 native shapes, PK, tag uniqueness, file ownership FKs, исправлен существующий synthetic metadata test. Actual restored schema/FK actions, права и сборка/SQL/WPF открыты. [Доказательства](docs/S1_ADAPTER_CONTRACT_AUDIT_20261215.md). Свой claim снят; R52.05 уступлен параллельному агенту без правок формата. Остаток: 66 R-ID, 276 микро-ID, 20 проходов R64.

15.12.2026 — R22.05 PARTIAL, **ОСВОБОЖДЕНО** r22-05-manual-area-1328: [код 92992438](https://github.com/xBonkx/CsharpGMC/commit/92992438a41105f31888780355806009a5083f2c) — scoped редактор площади использует native override, не rounded auto; неизменённый ввод не создаёт writer/history. После DML/audit тот же SELECT повторно проверяет nonsummary role. Existing unit/Pilot дополнены, не запускались: нет SDK. Комплектующие/сводный parent, связанные формы/этапы и SQL/WPF открыты. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md). Остаток: 66 R-ID, 273 микро-ID, 20 проходов R64.

15.12.2026 — **ОСВОБОЖДЕНО R50.06 (PARTIAL)**: [77563706](https://github.com/xBonkx/CsharpGMC/commit/77563706fb60072e80df7d39b66b003793572ce5), исправлены scanner/generator для 13 проверенных CLI writer calls, RestoreOnly включается, WR не W; 13/13 source checks, 12/12 extracted Python checks PASS. SDK/полный inventory/внешний Python/SQL/WPF открыты. [Доказательства](docs/S1_COVERAGE_MATRIX_20261213.md). Остаток: 50 R-ID до завершения реализации и аудита, 66 всего, 276 микро-ID, 20 проходов R64. Claim ea13a77f снят.

15.12.2026 — R52.05 PARTIAL, **ОСВОБОЖДЕНО** r52-05-format-dedup-1325: [код 93bd93dc](https://github.com/xBonkx/CsharpGMC/commit/93bd93dc61b901ee26a7a4307383df22550b401f), общий v1 identity codec квитанции/notification, единый G29, независимый Python binary layout 100/112 B, golden xUnit добавлен, не запущен. Пересекающийся claim другого агента R52.04/форматы сохранён; полный R52.05 открыт, SQL/WPF/рабочая БД без изменений.

15.12.2026 — **ОСВОБОЖДЕНО R50.06/.07 (PARTIAL)**: [6510de40](https://github.com/xBonkx/CsharpGMC/commit/6510de40c9a6ebb50e6e6b2208e0b6d5b05ee273), [матрица](docs/S1_COVERAGE_MATRIX_20261213.md). 11 внешних CLI входов, 5 с записью; неучтённый RestoreOnly, 3 cross-type U writers, границы Python/CI и активный metal_entries каскад при отключённом UI. Полнота/свежий scanner, SDK/SQL/WPF и внешний Python открыты; код и БД не менялись. Остаток: 50 R-ID до завершения реализации и аудита, 66 всего, 276 микро-ID, 20 проходов R64. Claim e9f6c130 снят.

15.12.2026 — R52.01–.03: source audit 25 registered adapters, 175/175 статических проверок наличия признаков, раздельно native/group/lifecycle receipts, type/nonce/epoch/fingerprint/shared executor. Отсутствующие owned выдача/движения явно оставлены R33/R34/R63.04, повторная сверка после переноса. [Доказательства](docs/S1_ADAPTER_CONTRACT_AUDIT_20261215.md). Claim снят. R52.04/.05 и общий R52 открыты, реальная schema32/роль, сборка/xUnit/live SQL/WPF не проверены. Product code/рабочая БД/релиз без изменений. Остаток: 50 R-ID до реализации и аудита, 66 всего, 276 микро-ID, 20 проходов R64.

15.12.2026 — R08.13: закрыт статический критерий производного статуса КС-3; R08.05/.06 PARTIAL: точная нативная защита соседних сумм при подписи/снятии подписи КС-2, подготовлены оба Pilot fault-сценария. Свои claims освобождены. Остаток: 66 R-ID, 279 микро-ID, 20 проходов R64. Сборка/тесты/SQL/WPF не выполнялись; R08 открыт. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — **ОСВОБОЖДЕНО R37.03**: штатный drag/drop родителя подраздела, exact displayed context и linked KP с прежними dependency guards. [Код](https://github.com/xBonkx/CsharpGMC/commit/7d710322bc04448e48fb8747539efbdb9213fc58); R37.04/.05 открыты, сборка/SQL/WPF не выполнялись. Остаток 67 R-ID, 283 микро-ID, 20 проходов R64.

15.12.2026 — R49.03/.04 PARTIAL: действующий журнал отправки письма проверяет фактически сохранённые в SQL дату, канал, адресата и путь выпуска после триггеров, до COMMIT. При несовпадении транзакция откатывается. Редактор выставляет статус только после подтверждения; при неизвестном результате повторная запись закрыта до сверки истории. На базе `d4d8e5f4`: 20/20 адресных xUnit; оболочка Windows и Letters.SqlChecks собраны в облаке. SQL-регрессия с триггером добавлена, но не запускалась. Owned writer не включался.

15.12.2026 — R15.05: точный локальный inverse прямого распределения, peer conflict/independent note и inline delete history; claim освобождён. Остаток: 67 R-ID, 285 микро-ID, 20 проходов R64. Сборка/SQL/WPF не выполнялись; R15 parent/auxiliary cascade открыты. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R57.06 PARTIAL: исправлена история подтверждённых Undo/Redo в EstimateView, единая матрица R51.03 сохранена. Остаток: 67 R-ID, 288 микро-ID, 20 проходов R64. Сборка/SQL/WPF не выполнялись. [Доказательства](docs/SQL_CONCURRENCY_UNDO_20261213.md).

15.12.2026 — **ОСВОБОЖДЕНО R37.01–R37.02**: результаты внесены в основной TODO, [код](https://github.com/xBonkx/CsharpGMC/commit/0b1d9dc74e4e2023e10981f6a124043f048240ab); R37.03–.05 открыты. Ветка `s01/r37-01-02-indent-outdent-owner-1215`; повторно завершённые микро-ID не брать. Остаток 67 R-ID, 286 микро-ID, 20 проходов R64.

15.12.2026 — R50.04: завершена статическая инвентаризация структуры/юридических операций и справочников, без изменения writers. Остаток: 67 R-ID, 293 микро-ID, 20 проходов R64. R50.06/.07 и runtime открыты. [Доказательства](docs/S1_PROCUREMENT_STRUCTURE_COVERAGE_20261213.md).

15.12.2026 — R50.01/R50.02: завершена статическая инвентаризация штатных входов КП, Материалов, Сводной, Итогов, КС и этапов (22 групп сценариев). R50 целиком открыт. Остаток: 51 R-ID до завершения реализации и аудита, 67 всего, 296 микро-ID, 20 проходов аудита. [Доказательства](docs/S1_ESTIMATE_KS_STAGE_COVERAGE_20261215.md).

15.12.2026 — R39.01/.02/.04 PARTIAL: exact rename/order после DML/audit, полный native readback порядка и сохранение нетронутого raw prompt. Pilot fault регрессии подготовлены; сборка/SQL/WPF/замеры не выполнялись. Остаток: 67 R-ID, 298 микро-ID, отдельный аудит R64 открыт. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R63.02/R63.05/R46.03 PARTIAL: два editable summary hosts проверяют legacy protocol/context до/после файловых диалогов, scoped report сохранён; legacy undo исключён из owned shell. Source regression подготовлена, не запускалась. Остаток: 51 R-ID до завершения реализации и аудита, 67 всего, 298 микро-ID, 20 проходов аудита. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R61.07/R58.06/R59.06 PARTIAL: SQL-кандидаты сводки ограничены режимом, последнее КП выбирается потоково; полный owned cursor подтверждается до проекции. Сборка/SQL/WPF/замеры не выполнялись. Остаток: 67 R-ID, 298 микро-ID, отдельный аудит R64 открыт. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R46.04 PARTIAL: owned sheet preview/revalidation использует единый существующий text budget на input и SQL candidates; весь план отклоняется при переполнении, legacy/DML/admission без изменений. Core regression подготовлена, не запускалась. Остаток: 51 R-ID до завершения реализации и аудита, 67 всего, 299 микро-ID, 20 проходов аудита. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R50.05/R49.01: завершена статическая инвентаризация импортов и служебных входов (23 группы сценариев), уточнены legacy/owned границы и оставшиеся владельцы. R49/R50 открыты; без сборки/SQL/WPF/внешнего перескана. Остаток: 51 R-ID до завершения реализации и аудита, 67 всего, 299 микро-ID, 20 проходов аудита. [Доказательства](docs/S1_IMPORT_SERVICE_COVERAGE_20261215.md).

15.12.2026 — R18.05 PARTIAL: удаление/восстановление этапа проверяет состав, объёмы и расценки остатка после записи итогов полного КП в той же транзакции. Порядок вычислений и legacy не менялись; если записи не было, повторный запрос не нужен. Также восстановлены два адресных теста без изменения рабочих правил: модель порционного чтения UTF‑16 и проверка закреплённого договора при вставке. На базе `1d8c410d` с правкой: 96/96 адресных xUnit; облачные Pilot E2E и App.Checks Release собраны без ошибок. Живая SQL-проверка триггера и полная приёмка R18 остаются.

15.12.2026 — R46.04/R61 PARTIAL: owned preview с точными ID без полного чтения договора; дубли и missing ID блокируют весь лист, composite поиск и strict revalidation сохранены. Unit/Pilot регрессии подготовлены, не запускались. Остаток: 51 R-ID до завершения кода и аудита, 67 всего, 301 микро-ID, 20 проходов аудита. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R46.04 PARTIAL: owned invoice planning использует общий предел 2500, exact candidate read ограничен общими transport chunks в одной транзакции, outer scope проверяется до подтверждения. Подготовлены регрессии, не запускались; полный bounded DML/стенд открыты. Остаток: 51 R-ID до завершения кода и аудита, 67 всего, 301 микро-ID, 20 проходов аудита. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R46.04 PARTIAL: ранний отказ на 2501-й записи Excel, общий предел, регрессия в существующем App.Checks. Полный owned DML и стенд открыты. Остаток: 51 R-ID до завершения кода и аудита, 67 всего, 302 микро-ID, 20 проходов аудита. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — S-01 R30.01: точный native inline ввод, корректные source stage links и существующие AGR10 приложения/исторические ДС по утверждённой принадлежности. Сохранены ограничения повреждённых/derived rows; основание хранится нативно, без фиктивного agreement. Подготовлены source/typed/owned synthetic SQL регрессии, не запускались. Все 4 микро-ID R30 реализованы по исходникам, родитель R30 остаётся PARTIAL до полного owner/FIFO, размеров и сквозной проверки; переключение не допущено. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).
15.12.2026 — S-01 R16.05: завершена реализация размера/атомарности допущенного массового пакета; set-based удаление с точными физическими ID и readback, 54 статических сверки. R16.01–.04, разрешённый вспомогательный каскад/структурный Undo и SQL/WPF-приёмка открыты. [PR #127](https://github.com/xBonkx/CsharpGMC/pull/127), [доказательства](docs/S1_REMAINING_STEPS_20261214.md).
15.12.2026 — S-01 R16.01/.02: завершены положительный выбранный/полный перенос остатка по реализации, exact displayed vectors и собственный Undo/Redo новых canonical section paths. 70 статических сверок, Pilot/unit расширены, не запущены. R16.03/.04 — точный разрешённый каскад и пользовательские данные; сборка/SQL/WPF и переключение открыты. [PR #130](https://github.com/xBonkx/CsharpGMC/pull/130), [доказательства](docs/S1_REMAINING_STEPS_20261214.md).
15.12.2026 — S-01 R15.01/.02/.03: штатный прямой ввод корня, комплектующие и создание/изменение формул этапа. Точное сравнение scoped количества, защита native FLOAT и подписанных КС/выдачи при изменении на 0.000001, legacy сохранён. 69 статических сверок, unit/Pilot расширены, не запускались. R15.05 и каскад R16.03/.04 открыты, сборка/SQL/WPF и переключение не допущены. [PR #132](https://github.com/xBonkx/CsharpGMC/pull/132), [доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R61.08: завершена реализация и статическая сверка трёх общих оптимизаций recovery/receipt/feed; убраны дубли notification buffer, длинных SQL-native text и per-event allocations в пределах page, сохранены точные evidence/limits/FIFO. Сборка, SQL/WPF и замеры открыты. Остаток: 51 R-ID до завершения кода и аудита, 67 R-ID всего, 304 микро-ID, 20 проходов аудита. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R50.03: инвентарь штатных закупок/выдачи завершён по исходникам: обе формы, XAML/ПКМ/F4, 5 owned adapter types, 8 shipment mutations + IssueViaListBatch, cross-owners Материалов/Сводной. 106/106 сверок точных символов и 71 сохранённое назначение .27/.28. R50 целиком открыт; сканер не перезапускался, внешние/runtime входы R50.06/.07 и недостающие записи R33/R34 остаются. [Матрица](docs/S1_PROCUREMENT_STRUCTURE_COVERAGE_20261213.md#r5003--актуальный-инвентарь-штатных-входов-закупок-и-выдачи-15122026).

15.12.2026 — R47/R65: на базе `533a68b1` устранена ошибка компиляции закупок: общий счётчик текста принимает IDataRecord, как и общая проекция строк. Чтение, лимиты и SQL не изменились. Source guard закупок проверяет перенесённую в SameOwnership сверку владельца. 61/61 адресных xUnit по вложениям, PDF и проекциям; облачные Pilot E2E и App.Checks Release собраны без ошибок на указанной базе с правкой. R47 закрыт по реализации, живые Windows/SQL/сетевые сценарии остаются отдельной приёмкой.

15.12.2026 — R41.01 PARTIAL: штатные F2, ПКМ и inline переименования объекта подключены к прежнему owned adapter/FIFO с одной native целью name, own receipt и recovery; не перезаписывают чужие реквизиты. Совмещённая юридическая карточка, UI-история и стенд открыты. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — S-01 R30.03: нижние реквизиты закупок формируют точный изменённый набор, сохраняют нетронутые native поля и черновик при повторной публикации той же строки; номер счёта защищён от смены выделения и stale menu/dialog, без нормализации неизменённого текста. Адресные source/typed регрессии подготовлены, не запускались. R30.01 и R53.07, стенд и переключение остаются открыты. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — S-01 R30.02/.04 реализация по исходникам: существующий поставщик/очистка native NULL и source CAS; общий ProcurementPane для обоих hosts, единый явный refresh/recovery и автоматическое продолжение только подтверждённого readback. Добавлены адресные source/owned SQL регрессии, не запускались. R30.01/.03, общий FIFO/lifecycle, стенд и переключение остаются открыты. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R47: все пять микро-ID закрыты по реализации и статической сверке; технические вложения и PDF соглашений сохраняют копии и точный pending при неизвестном/противоречивом COMMIT, ручная сверка без replay. Сборка и live SQL/WPF/UNC не выполнены, общий startup и стенд остаются открыты. Остаток: 51 R-ID до завершения кода и аудита, 67 R-ID всего, 310 микро-ID, 20 проходов аудита. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — S-01 R53.06 PARTIAL: общий guard ancestor Closing/Closed подключён к owned закупкам, вложениям, тегам, карточке договора; подтверждённое создание договора с неуспешным readback сохраняет guard. Добавлен адресный WPF-сценарий, не запускался. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — S-01 R53.06/.07 PARTIAL: защита окна сметы не снимается при отменённом Closing; hidden КС-2 сохраняет pending/unknown/readback guard; КС-3 удерживает подтверждённую квитанцию и cache/host до сверки и предоставляет повторное чтение без повторной записи. Расширены существующие source регрессии; сборка/SQL/WPF не выполнялись. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R65: устранены три ошибки компиляции в декларации заявки поставщику и двух тестовых сценариях; поведение и проверки не изменены. Проверено сборкой пакета R18.02/.04.

15.12.2026 — R18.02/.04 PARTIAL: граф расчётного остатка повторно подтверждается после исправления количества или записи сумм; 20/20 адресных xUnit, облачные Pilot E2E и App.Checks Release без ошибок. Живой SQL/WPF не запускался. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — S-01 R53.05: усилена общая проверка результата FIFO/receipt/Undo; противоречивый terminal result не публикуется и требует сверки, независимость после rollback проверяется прежней политикой полных scopes. Микрошаг отмечен по исходникам, R53 открыт; расширены существующие регрессии, сборка/SQL/WPF не запускались (нет SDK). [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R21.01/.02: реализация note input/clear по исходникам закрыта в штатных КП/main/dop, прямых этапах и обычной колонке режима распределения. Общий owner/native receipt/FIFO/own inverse, точные юридические/этапные связи, без расширения numeric writer. 54 статические проверки, C# build/SQL/WPF не выполнялись. R21.03–.05 и фактическая приёмка остаются. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md). Остаток: 52 R-ID до реализации/аудита, 68 всего; 251 реализационных микро-ID, 312 всего, 20 проходов R64.

15.12.2026 — R09.04 закрыт по исходникам: штатные прямые статьи/калькулятор КП, main/dop, в т.ч. самостоятельно связанного КП и особых форм DNS/R4, используют общий native SqlTotalsArticleCommand/FIFO/receipt/readback/own inverse. Общая legal ownership вынесена из charge-specific запрета форм/начальных стоимостей; исходный KS charge/discount predicate не расширен. ДС без собственных этапов не зависит от распределения базового договора. Для фактического изменения legal client article в прежнем dependent batch фиксируются текущие native начисления/ставки/подписи КС, пять точных ключей ledger/order/initial/opening/deductions; digest raw metadata и специальных native полей acts (section JSON, by-system, exact, adjustment, ds_extra) до/после DML/audit, без загрузки полного дерева КС при открытии; локальный диапазон acts и пять метаключей HOLDLOCK, без agreement-exclusive applock. При изменении зависимых данных rollback. Extended owner reader отличает связанное КП без этапов от реальной stage group; прежний узкий KP-only numeric/mode/transfer reader не расширен. Existing Pilot расширен: linked KP exact owner/inverse/канонические Итоги, rollback-only DNS/R4 с opening/initial/deductions, неизменность historical acts/metadata и отказ при audit mutation; прежние защищённые KS charge маршруты не допускаются. [код b58c3d37](https://github.com/xBonkx/CsharpGMC/commit/b58c3d37f6cfd34122fb204c916133a49fcffc22), [PR #111](https://github.com/xBonkx/CsharpGMC/pull/111); предыдущие PR #97/#102. Context7 SQL Server HOLDLOCK / OUTPUT before triggers. Статическая сверка; SDK отсутствует, сборка/SQL/WPF/замеры блокировок не выполнялись. Собственные этапы, зависимые суммы и совместный transport cost/client калькулятор этапа — R09.05, родитель R09 остаётся открыт. Рабочая БД/релиз без изменений. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R21.01/.02 PARTIAL: штатные примечания полного КП с закупками, комплектующими и этапами используют прежние FIFO/native CAS/receipt/own inverse. Дополнительная note-only проекция не даёт прав числового writer; 47 статических проверок, расширены прежние Pilot/source. Прямые этапы и legal/выдача/КС остаются; сборка/SQL/WPF не выполнены. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md). Остаток: 52 R-ID до реализации/аудита, 68 всего; 255 реализационных микро-ID, 316 всего, 20 проходов R64.

15.12.2026 — R09.05 PARTIAL: штатный одиночный ввод клиентского СМР (sum/percent) и транспорта в шапке/Итогах независимого неподписанного этапа без собственного target после первого non-NULL stage_sum подключён к уже существующему SqlStageTargetCommand. Scalar writer по-прежнему запрещает зависимые статьи. Полный group snapshot берётся только при фактической правке; сверяются native mode/percent/SMR/transport, owner/epoch/contract/parent/agreement/company/form, не глобальная версия feed; прежний protected-documents guard сохраняется. Один общий native RestoreStageMoneyCore и existing group locks/CAS/receipt/readback/FIFO/own Undo/Redo, сохранение нетронутых NULL/FLOAT, режима СМР и состава систем; ParentPercent/TotalParentMoney переиспользованы, исходный parent должен быть согласованным для обратимости. Процент добавлен в native DML/receipt только для фактического percent intent, без расширения остальных операций. Existing Pilot расширен: точность, nullable transport, stale displayed input, native parent readback/own history, percent/pos/systems после штатного восстановления этапа; source assertions проверяют общий FIFO. [код 17967e6c](https://github.com/xBonkx/CsharpGMC/commit/17967e6c47ed5fc04edbda45a5983e7b18daf9c2), [PR #108](https://github.com/xBonkx/CsharpGMC/pull/108). Context7 SQL Server transaction app locks / OUTPUT before triggers. Только статическая сверка; SDK/SQL/WPF и замеры физических блокировок не выполнялись. Остаются пропорциональная фаза до первого target, клиентские суммы полного КП с зависимыми этапами, комбинированный transport cost+client калькулятора, специальные связанные формы/КС. R09.04/.05 открыты; рабочая БД/релиз без изменений. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R09.05 PARTIAL: общий reader прямых статей допускает локальные внутренние расходы полного КП, этапов, включая подписанный этап, и независимый ПНР после первого ненулевого stage_sum (точнее: SQL NOT NULL; StageHasTarget=false, документ не подписан). До первого утверждённого этапа ПНР/транспорт/СМР пропорциональны; после первого target существующий ReadStageMoneyRefresh прекращает пропорциональную запись, SyncParentMoney суммирует только СМР/транспорт, не ПНР. Переносимый общий SqlSectionOrderOriginal.OwnedIdentityFrom сохраняет прежние structural predicates в структурном запросе и даёт scalar owner без сканирования позиций/систем. Единый SqlTotalsArticleCommand, FIFO, native CAS/receipt/own inverse, shared parent/base/agreement lifecycle fences; точное stage_of/target present/allocated evidence до и после DML/audit. Шапка/Итоги/Сводная/Материалы используют общий reader, известные stage hints исключают лишнюю попытку independent SELECT. Остаток read-only, расчётный клиентский транспорт в калькуляторе read-only; для зависимых СМР/транспорта и пропорциональных статей требуется общий атомарный денежный план R17/R18, не подменять прямым UPDATE. Расширена действующая Pilot-проверка: signed expenses, отказ proportional PNR, post-target PNR, независимость full/stage/sibling и native history, неизменность parent aggregate; source assertions актуализированы. [код 48df2439](https://github.com/xBonkx/CsharpGMC/commit/48df243930ee239ad058ef534074b5ac1310d067), [PR #105](https://github.com/xBonkx/CsharpGMC/pull/105). Context7 SQL Server transaction applocks/OUTPUT before triggers; статическая сверка, SDK/SQL/WPF и физические lock plans/замеры не выполнялись. R09.04/.05 остаются открыты; рабочая БД/релиз без изменений. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R21.05 PARTIAL: устранён путь зависания mandatory readback на idle WPF row; точный неотправленный ввод сохраняется до отмены при конфликте, cursor-only shortcut не обходит native cell receipts. 28 статических проверок, расширены существующие WPF/source checks; сборка/SQL/WPF не выполнялись, R21 остаётся открыт. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md). Остаток: 52 R-ID до реализации/аудита, 68 всего; 258 реализационных микро-ID, 319 всего, 20 проходов R64.

15.12.2026 — R09.04 PARTIAL: обычные main/dop с сохранёнными черновыми и подписанными КС теперь допускают штатные клиентские статьи неподписанного договора, включая калькулятор транспорта Материалов. Legacy SaveTotalsFieldCore меняет только contract columns, исторические начисления КС не пересчитывает; ActsOfVersion берёт native act amounts, текущий остаток использует canonical Totals. Общий SqlContractDiscountCommand.ReadRates/RatesSql/ReadRatesResult переиспользован для проверки состава, подписей, ставок/manual override и трёх native nullable сумм КС. При фактическом изменении клиентской статьи фиксируются текущая строка договора UPDLOCK/HOLDLOCK и диапазон его КС HOLDLOCK; не подменять первоначальный CAS, не сравнивать ранее подтверждённые чужие начисления со старым UI. После DML и audit проверка добавлена в существующий SQL batch, без отдельного roundtrip; при изменении зависимых сумм rollback. Нет нового agreement-exclusive applock; main/annex логически независимы, фактические SQL locks/планы не измерялись. В прежней Pilot-проверке добавлены linked main/dop, canonical PNR/transport/percent, unchanged signed/draft acts, own inverse/redo и rollback-only подмена подписанного начисления после audit. [код bc83ae21](https://github.com/xBonkx/CsharpGMC/commit/bc83ae21c031c643920718c2c6c5b720c9bf01b9), [PR #102](https://github.com/xBonkx/CsharpGMC/pull/102). Context7 SQL Server transaction applocks/OUTPUT before triggers; статическая сверка, сборка/SQL/WPF не выполнены. Особые формы/начальные суммы КС и этапные случаи остаются открыты; рабочая БД/релиз без изменений. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R21.01–.05/R22/R56 PARTIAL: [PR #99](https://github.com/xBonkx/CsharpGMC/pull/99), [text 326e8b82](https://github.com/xBonkx/CsharpGMC/commit/326e8b82d81b0bfbaa529930630275ba286dd896), [shared native identity 6e524658](https://github.com/xBonkx/CsharpGMC/commit/6e524658afe5507f370dd1b59c091ce84fc69509), [numeric 26cc4115](https://github.com/xBonkx/CsharpGMC/commit/26cc4115998eb306ca56c03a3413cc768f88ae31). В существующих bounded SQL batches для текстовых и числовых полей общий SqlPlainPositionWriteIdentity подтверждает после DML и audit exact system/contract/object, parent/stage_src, name/unit/catalog/form, state/lock и применимое out_of_kp, включая no-op. Собственный name/unit использует целевой параметр; signed purchase/work_cost policy и native NULL/формулы сохранены, raw purchase без явного membership не ужесточён. Нет новой очереди, provider round trip или снимка; дополнительные bounded параметры identity и PK joins требуют замеров. Четыре rollback-only сценария в существующих Pilot (изменённый/no-op текстовый участник, числовая identity и membership), 26 статических проверок источников; устранены конфликты локальных имён в подготовленных probes. Context7 SQL Server OUTPUT: INSERTED pre-trigger, после audit нужен persisted readback; отдельной версии 2016 нет в индексе. Сборка, C# tests, SQL/WPF и замеры не выполнялись (SDK отсутствует). R21 и его микро-ID не закрыты: linked формы, связанные расчёты и полный UI lifecycle остаются; рабочая БД/версия/релиз не затронуты. Остаток по текущему main: 52 R-ID до реализации/аудита, 68 всего; 259 реализационных микро-ID, 320 всего, 20 проходов R64.

15.12.2026 — R09.06: проверены все штатные входы прямых комплексных статей: калькулятор транспорта Материалов и ручная пара cost/note Сводной; действующий общий SqlTotalsArticleCommand, FIFO, native CAS/receipt/readback/own inverse. Материалы используют тот же exact direct article owner для КП/main/dop (одна выборка по Kind из опубликованного снимка); неподписанный юридический документ с КС сохраняет клиентскую сумму read-only и точное свидетельство, внутренний расход доступен. Нетронутый ввод сохраняет SQL NULL, полную исходную точность и прежнюю заметку, без повторного supplier scan; новый расчёт по-прежнему проверяет supplier basis в транзакции. Старый CostSummaryWindow — compatibility/test host, штатных production creation callers не найдено; активный EstimateView в scoped режиме не обращается к legacy SaveTransport/SaveTotalsField. Остальные бизнес-операции (режимы/системы СМР, цены/наценки, Excel, скидка, этапы, особые/связанные КС) имеют свои R-ID, в частности R09.04/.05 остаются открыты. Расширены прежние Pilot/source проверки (no-op, customer-only note, main/dop independence и inverse). Context7 SQL Server OUTPUT/transaction locks. [PR #95](https://github.com/xBonkx/CsharpGMC/pull/95), [код 0ae67469](https://github.com/xBonkx/CsharpGMC/commit/0ae674699d4614ab759e5222b3b410d4bb521d79). Статическая сверка; сборка, SQL/WPF, физические блокировки и замеры не выполнялись; рабочая БД/релиз без изменений. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R09.04 PARTIAL: обычные main/dop без этапов получают отдельную exact legal identity через общий предикат SqlActChargeOriginal.DocumentEligibility (agreement/base/company/rowversion, no special KS metadata), не расширяя KP-only mode/transfer/feed. Шапка, Итоги и прямая статья транспорта Сводной используют существующие SqlTotalsArticleCommand/FIFO/native CAS/receipt/own inverse. Внутренние расходы допускаются при подписи, суммы клиенту только для неподписанного документа без КС; повторная проверка состава и владельца после DML/аудита и при публикации. Shared legal lifecycle scopes и точные field scopes, без дополнительного exclusive родителя; выбор запроса по уже прочитанному Kind без лишнего SQL roundtrip. В существующих Pilot/source проверках добавлены main/annex независимость scope, stale same-field, native Undo/Redo; не запускались. Context7 SQL Server applock/OUTPUT/Serializable. [код 3e724fdd](https://github.com/xBonkx/CsharpGMC/commit/3e724fdd7d851d9a5171a70a03464d0eda3be4a1). [Остаток](docs/S1_REMAINING_STEPS_20261214.md). Суммы при существующих КС, этапы, особые формы и комплексные маршруты остаются открыты; сборка/SQL/WPF/замеры не выполнялись, рабочая БД/релиз без изменений.

15.12.2026 — R09.06 PARTIAL: штатный калькулятор транспорта Материалов обычного независимого КП использует точный исходный снимок cost/amount/note, согласованный список закупов, прежний SqlTotalsArticleCommand, одну FIFO/receipt/readback и собственный Undo/Redo. Подписанный КП сохраняет нативную клиентскую сумму как неизменяемое свидетельство. Для расчёта от закупа общий supplier reader сверяет отпечаток показанных итогов до DML и после аудита под transaction HOLDLOCK; ручная запись/история не перечитывают поставщиков. Отдельный writer/DDL не создан. Расширены прежние Pilot/source проверки (stale supplier, 3 поля, signed, inverse). Context7 SQL Server OUTPUT INTO/trigger timing; статическая сверка, SDK/SQL/WPF/physical locks/замеры не выполнялись. [код 942b579a](https://github.com/xBonkx/CsharpGMC/commit/942b579a919a75be63900f24ecd3e23b38ef39a1). [Остаток](docs/S1_REMAINING_STEPS_20261214.md). R09.04–.06 остаются открыты; рабочая БД/релиз без изменений.

15.12.2026 — R44.03 PARTIAL: owned scoped append подключён к предпросмотру/FIFO и readback. Широкие виды документов, TSV, Undo, дополнительные audit keys и фактическая приёмка открыты. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R44.03 PARTIAL: отключённый owned schema32 append adapter с exact detached payload, локальными fences, durable marker и потоковым before/after digest. UI и приёмка открыты. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R22.01 PARTIAL, `9c6e7113` в main: название/единица одиночных eligible корней обычного КП используют прежний текстовый writer, FIFO, native CAS/receipt/readback и own Undo/Redo. Оригиналы из уже прочитанных identity-полей, changed key получает существующий Contract Membership Exclusive до DML; после DML/аудита сверяется весь name/unit/catalog_id. Undo обновляет свою часть identity только из confirmed receipt и возвращает точные SQL NULL/пробелы. Компоненты, связанные/особые формы, групповой ввод и остальные тексты остаются; R22 не закрыта. Текущий блок R36/R22 завершён в исходниках в описанных границах; по последнему указанию владельца новые участки не начинать. Сборки, тесты, локальные запуски, SQL/WPF и замеры не выполнялись, версия/выпуск без изменений; переключаться нельзя. [Остаток](docs/S1_REMAINING_STEPS_20261214.md), [памятка](docs/DEVELOPMENT_PATTERNS.md).

15.12.2026 — R44.04 дополнительная сверка: проверка обратного членства секций/комплектующих/этапов, включая чужой system_id; нативные NULL расходов и этапных полей нового документа, явный legal link. R44.02/.03/.05 остаются. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R44.04: карты Excel ID/section/root/kit сохраняются при m², точный итоговый граф и rollback Pilot подготовлены. R44.02/.03/.05 открыты; сборка/SQL/WPF не выполнялись. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R44.02/.03/.04 PARTIAL: отделены caller-owned SQL cores нового импорта и append; точные ID/after-image заголовков и новый объект, локальное чтение юридических целей. Подготовлен rollback Pilot; сборка/SQL/WPF не выполнялись. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R44.01 завершён по исходникам: единый исходный Excel snapshot, валидация/точная структура, общий DML разделов и строк. R44.02–.05 открыты. Подготовлен rollback Pilot; сборка/SQL/WPF не проводились. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R44.01/.04/.05 PARTIAL: общий SQL batch Excel для новых КП и добавления разделов, точная карта новых ID, проверка после DML, привязка append к исходному файлу. Сборка и SQL/WPF не выполнялись; scoped admission/receipt и итоговый граф открыты. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).
15.12.2026 — R36.01/.02 PARTIAL, `113d2e94` в main: существующая вставка расширена на непустые разделы и комплектующие независимого обычного КП, прежний расчёт места общий для обоих протоколов. Exact displayed membership/order, changed-only order receipt, точная собственная отмена и подтверждённый новый ID для выбора строки; меню/toolbar/Insert/Shift+Insert через общий FIFO. Удалены empty-only reader и неиспользуемый order helper. Связанные/особые формы, первый несуществующий раздел, copy/paste/delete и приёмка остаются; R36 не закрыта. Тесты не писались/не запускались, сборки/локальные запуски/SQL/WPF/замеры не выполнялись, версия и выпуск не менялись. [Остаток](docs/S1_REMAINING_STEPS_20261214.md), [памятка](docs/DEVELOPMENT_PATTERNS.md).

15.12.2026 — R65: восстановлена компиляция стендового сценария R04.03 (повторное имя переменной, проверки не изменены). Облачная Release-сборка Pilot E2E прошла в проверочном пакете на базе a85d7ff3. SQL/WPF не запускался.

15.12.2026 — R36.01 PARTIAL, код `4204b778` в main: первая позиция пустого раздела/подраздела многосистемного независимого КП использует прежние ApplyAddPosition, очередь, квитанцию и собственную отмену. Исходные данные пустых разделов теперь захватываются пакетно с показанной сметой, без свежего baseline при Insert; родитель проверяется точно. Подключены меню/toolbar/обычный Insert. Вставка в непустую систему, комплектующие, копирование/удаление и фактическая приёмка остаются; R36 не закрыта. Тесты, сборки, локальные запуски, SQL/WPF не выполнялись, версия и выпуск не менялись. [Памятка](docs/DEVELOPMENT_PATTERNS.md), [остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — Постоянное правило владельца: сохранять повторяемые инженерные решения в [общей памятке](docs/DEVELOPMENT_PATTERNS.md), читать применимые записи перед похожей задачей и обновлять их при изменении кода. AGENTS.md содержит формат, границы и требование различать исходники/проверенный runtime. В памятке приведены действующие точки повторного использования S-01 и известные ограничения; это не новый TODO. Запрет на тесты, сборки и локальные запуски сохраняется.

15.12.2026 — По прямому указанию владельца в AGENTS.md уточнён регламент S-01: доказанно лишний код и дублирование удалять в текущем связанном пакете; R52/R64 служат итоговой сверкой, а не основанием откладывать известные проблемы. Необходимые до переключения legacy/защита/восстановление сохраняются. Только документация; код, версия, сборки, тесты, запуски и публикация не затронуты.

15.12.2026 — R61.01–.03 PARTIAL: общий eligibility/проекция КП, Материалов и Сводной без повторной проверки nonce на каждый чанк и неполных пакетов; усилена проверка полноты. Статическая сверка, SQL/WPF и замеры не выполнялись. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R21.01/.02/R22 PARTIAL: единая проверка принадлежности КП для текстового SQL writer и readback; добавлены Pilot-сценарии очистки NULL/пустой строки и исключённых позиций. Статическая сверка; сборка и живой SQL/WPF не выполнены. Связанные формы открыты. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R65: восстановлена компиляция source-теста закупок без изменения его проверок. R18/R37 PARTIAL: точная сверка количества компонента расчётного остатка и отключённая тестовая смена родителя позиции КП с точной отменой. 121/121 адресных xUnit, облачные сборки App.Checks и Pilot E2E без ошибок; штатное подключение R37 и живой SQL/WPF не подтверждены. Остаток: [R18/R37](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R65: убрано повторное имя переменной в тесте R21/R56, сценарий не менялся. Отдельная облачная сборка Pilot E2E Release на базе fd79eaa3: 0 ошибок. Живой SQL/WPF не запускался.

15.12.2026 — R21/R56 PARTIAL: точная квитанция текстовых/числовых ячеек читает фактические значения и формулы после триггеров, без дополнительного SQL round trip. [Код и Pilot](https://github.com/xBonkx/CsharpGMC/commit/a77aa23cbe700b71b9b747d0f407484dd9f1c5f4). Сборка, тесты, SQL/WPF и внедрение не выполнялись. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R59/R63 PARTIAL: создание .gmcs без meta.rev в scoped режиме; общий точный Snapshot метаданных, проверка до/после диалога. [PR #90](https://github.com/xBonkx/CsharpGMC/pull/90). Сборка, тесты, SQL/WPF и внедрение не выполнялись. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R21/R63 PARTIAL: «Обоснование» в КП использует существующую очередь независимых правок и отдельную сверку от «Примечания»; старый экспорт КП проверяет допустимость схемы в тех же двух запросах ревизии без дополнительного обращения к SQL. 75/75 адресных xUnit; облачная App.Checks (Windows-target) Release, 0 ошибок. Живой SQL/WPF, переключение и выпуск не выполнялись. 52 основных R-ID открыты. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R05 PARTIAL: своя отмена и повтор правки доппозиции КС восстанавливают обе исходные цены SQL FLOAT и исходный текст названия/единицы без округления или обрезки; обычный маршрут и формат журнала не меняются. 24/24 адресных xUnit; облачные App.Checks (Windows-target) и Pilot E2E Release, 0 ошибок. Числовой и текстовый сценарий на отдельном черновике подготовлен до установки триггеров и только собран, не запускался. Связанные формулы, большие графы и этапные случаи открыты; 52 основных R-ID. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R16/R28/R49/R57/R62 PARTIAL: перенос остатка сверяет принадлежность разделов; предпросмотр наценки берёт ту же точность, что запись; письмо получает новые реквизиты только после подтверждения SQL; своя отмена требует действующий снимок, а ошибочный тестовый запуск не открывает старый редактор. 108/108 адресных xUnit; облачные App.Checks (Windows-target), Letters.SqlChecks и Pilot E2E Release, 0 ошибок. Живой SQL/WPF, переключение и выпуск не выполнялись. 52 основных R-ID открыты. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R06/R30/R38/R47/R59 PARTIAL: допустимые начисления КС не зависят от недопустимой соседней суммы; поставщик в ПКМ закупок переиспользует общий обработчик; копирование сверяет раздел, порядок и родителя после триггеров; перед копированием вложений читаются только необходимые реквизиты; Ctrl+P читает связанный снимок S‑01. 133/133 адресных xUnit; облачные App.Checks (Windows-target) и Pilot E2E Release, 0 ошибок. Живой SQL/WPF, переключение и выпуск не выполнялись. 52 основных R-ID открыты. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R15/R22/R41/R43/R45/R49 PARTIAL: точная привязка разделов при правке этапа; цвет строк через ПКМ; сверка правил типа после подтверждения карточки; номенклатура только для просмотра в допущенной оболочке; стендовый тест сохранности цен/поставщика; запрет обхода протокола при записи писем. 69/69 адресных xUnit; облачные App.Checks (Windows-target), Pilot E2E и Letters.SqlChecks Release, 0 ошибок. Живой SQL/WPF, переключение и выпуск не выполнялись. 52 основных R-ID открыты. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R06/R27/R47 PARTIAL: нативная сверка начислений основного договора после всех триггеров; одиночная цена материала в Сводной через штатную очередь; копии вложений больше не очищаются после неудачной сверки неопределённой записи. 94/94 адресных xUnit; облачные App.Checks (Windows-target)/Pilot E2E Release, 0 ошибок. Живой SQL/WPF, рабочая БД, переключение и выпуск не выполнялись. 52 основных R-ID открыты. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R09/R36/R46/R62/R66 PARTIAL: стендовый сценарий отката отмены финансов после аудита; точная уникальность квитанции вставки/удаления; явное подтверждение каждой позиции импорта счета; проверка подключения при первом открытии; чистый исходный коммит парного замера. 51/51 адресный xUnit, App.Checks (Windows-target)/Pilot E2E Release в облаке, 0 ошибок; изолированное форматирование счетов и офлайн-контроллер R66 PASS. Живые SQL/WPF, запуск PowerShell и переключение не выполнялись. 52 основных R-ID открыты. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R36/R59 PARTIAL: вставка первой позиции в допущенном тестовом разделе через штатное меню, очередь, чтение и свою отмену/повтор; защита старого сравнения от публикации и экспорта. 101/101 адресный xUnit, App.Checks (Windows-target)/Pilot E2E Release в облаке, 0 ошибок. Живые SQL/WPF, рабочая БД, переключение и релиз не выполнялись. 52 основных R-ID открыты. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R04/R46/R54/R55/R66 PARTIAL: точный объём при удалении черновика КС; отказ записи и отмены связанных счетов; стендовые сценарии имени этапа и родительского КП; офлайн-сравнение парных отчётов. 50/50 адресных xUnit, App.Checks (Windows-target)/Pilot E2E Release в облаке, 0 ошибок, Node 20/20. Живые SQL/WPF, рабочая БД, переключение и релиз не выполнялись. 52 основных R-ID открыты. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R36/R50/R66 PARTIAL: нативная отмена собственной пустой строки и повтор с новым ID в выключенном тестовом маршруте; SQL-реестр и отдельная проба двух native клиентов. 51/51 адресный xUnit, облачные App.Checks (Windows-target) и Pilot E2E Release, 0 ошибок; сканер 29/29, генератор 14/14, офлайн-контроллер R66 PASS. Живые SQL/WPF, рабочая БД, переключение и релиз не выполнялись. 52 основных R-ID открыты. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R07/R46/R55/R62 PARTIAL: три тестовых семейства подмен SQL изолированы после штатного допуска; F5 и послезаписное чтение дерева сверяют режим при переподключении. 58/58 адресных xUnit; облачные App.Checks (Windows-target) и Pilot E2E Release, 0 ошибок. Живые SQL/WPF, рабочая БД, переключение и релиз не выполнялись. 52 основных R-ID открыты. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R09/R36/R42 PARTIAL: точная вставка в существующий пустой раздел только допущенного тестового КП, получение ID позиции и договора совместимо с guard-триггерами, fault-подмены Pilot не меняют общий допуск. Адресные xUnit и Release-сборки App.Checks (Windows-target), Pilot E2E в облаке прошли. Живой SQL, WPF, рабочая БД, переключение и релиз не выполнялись. 52 основных R-ID открыты. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R05/R09/R46/R47/R59/R66 PARTIAL: точная сверка соседних строк КС и финансовых сумм после триггеров, защита ID Excel и владельца списка PDF, чтение истории спецификации в S-01, офлайн-контроллер двух запросов. 81/81 адресных xUnit; App.Checks (Windows-target) и Pilot E2E Release в облаке, 0 ошибок; живой пример ClosedXML без WPF и офлайн R66 PASS. Live Windows/SQL, рабочая БД, переключение и релиз не выполнялись. 52 основных R-ID открыты. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R42/R46/R49 PARTIAL: создание первого юридического договора через существующую карточку в явно допущенном owned fixture; корректные координаты и номера строк Excel; отказ установке архива писем при частичном протоколе. 38/38 адресных xUnit; облачные Release-сборки App.Checks (Windows-target), Pilot E2E и Letters.SqlChecks, 0 ошибок; живой пример смещённого Excel в ClosedXML, без WPF. Живых Windows/SQL, рабочей базы, переключения и релиза не было. 52 основных R-ID открыты. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R25/R36/R45/R50/R66 PARTIAL: повторная сверка группы поставщика и владельца отложенной вставки; точное сравнение метаданных спецификации; актуальный SQL-реестр и офлайн-проверка диагностических отчётов. 13/13 адресных xUnit; App.Checks (Windows-target) и Pilot E2E Release в облаке, 0 ошибок; Node 13/13 и офлайн R66 PASS. Live Windows/SQL, Cutover и релиз не выполнялись. 52 основных R-ID открыты. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R42 PARTIAL: в явно допущенном owned fixture создание юридического договора на пустом объекте получает ID по точному маркеру операции; перечитывает 19 native полей после маркера, не повторяет запись при сверке, проверяет владельца квитанции. Адаптер по умолчанию отключён, штатное окно не подключено. 40/40 адресных xUnit; Pilot E2E Release в облаке, 0 ошибок. Живой SQL, рабочая база и переключение не выполнялись. 52 основных R-ID открыты. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R16/R46/R59/R63/R66 PARTIAL: обновление пустого распределения этапов, проверка только выбранных счетов перед записью, защита владельца «Итогов» и допуска реквизитов КС, учёт незавершённых событий стенда. 27/27 адресных xUnit; App.Checks (Windows-target) и Pilot E2E Release в облаке, офлайн R66 PASS. Live Windows/SQL, Cutover и релиз не выполнялись. 52 основных R-ID открыты. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R15/R41/R46/R54/R59/R63 PARTIAL: защита исходной формулы при распределении этапа, сохранение нетронутых полей карточки, атомарное заполнение пустых счетов Excel в допущенном owned fixture с точной отменой, сравнение native имени этапа в UPDATE, защита истории и справочника от потери допуска. 49/49 адресных xUnit; App.Checks (Windows-target) и Pilot E2E Release в облаке, 0 ошибок. Четыре старые статические проверки EstimateMutationGateCompletionSourceTests отдельно воспроизводятся и без этих изменений. 52 основных R-ID открыты; live Windows/SQL, рабочая база и переключение не выполнялись. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R07/R41/R49/R58/R66 PARTIAL: добавлен тест запрета старой правки объёма КС после появления этапа; кнопка «Свойства» в допущенной карточке КП использует точный исходный снимок и журнал без повторной записи; подсказка номера письма не захватывает годовой lock записи; при смене вкладки отменяется её фоновое чтение; диагностический стенд считает события SqlClient отдельно по фазам. 13/13 адресных xUnit, три Release-сборки в облаке и офлайн R66 PASS. Live Windows/SQL, сопоставимый двухклиентский замер, обновление рабочей базы и переключение не выполнялись. 52 основных R-ID открыты. [Остаток](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R07/R47/R50/R58/R66 PARTIAL: проверка ПНР при связанном этапе, защита владельца вложений, актуальный SQL-реестр, «Сводная» в одном снимке и сопоставимая серия стенда. 20/20 адресных xUnit; облачные App.Checks и Pilot E2E build PASS, R66 offline self-check PASS. Живые Windows/SQL открыты. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R07/R41/R46/R47/R58/R66 PARTIAL: проверки связанного КС и карточки объекта, предпросмотр Excel, защита выделения вложений, обновление Материалов и опциональная диагностика стенда. 56/56 адресных xUnit; App.Checks и Pilot E2E build PASS, R66 offline self-check PASS. Живые Windows/SQL открыты. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

15.12.2026 — R07/R47/R58 PARTIAL: точная сверка сумм КС приложения после записи, восстановление карточки после подтверждённого PDF и обновление открытой «Сводной» по ленте изменений. 68/68 адресных xUnit; облачные App.Checks и Pilot E2E build PASS, живые Windows/SQL открыты. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

14.12.2026 — R08/R62 PARTIAL: в допущенной тестовой схеме КС‑3 открывает связанный КС‑2 только для просмотра; добавлена явная диагностическая проверка допуска при запуске. 28/28 адресных xUnit и App.Checks cross-build PASS, Windows/SQL открыты. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

14.12.2026 — R04/R63 PARTIAL: удаление доппозиции сверяет исходный объём и остаток; выдача проверяет текущий допуск до legacy чтения и отложенной записи. 32/32 адресных xUnit; облачные App.Checks и Pilot E2E build PASS, живые Windows/SQL открыты. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

14.12.2026 — R60 PARTIAL: пакет распределения по этапам заранее проверяет суммарный лимит native целей и зависимостей до построения формул/квитанции. 15/15 адресных xUnit; лимиты, SQL и атомарность не менялись. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

14.12.2026 — R37 PARTIAL: scoped перестановка не разрывает комплект и не ставит дочернюю строку перед её родителем. 48/48 адресных xUnit и Pilot build PASS; смена родителя и живой стенд открыты. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

14.12.2026 — R50/S‑1.01/.03 PARTIAL: обновлены реестр и классификация 823 SQL-кандидатов, без неназначенных владельцев; сканер 29/29, генератор 12/12, два прогона совпали. Runtime/неразрешённые вызовы остаются. [Доказательства](docs/S1_COVERAGE_MATRIX_20261213.md).

14.12.2026 — R55 PARTIAL: квитанция корректировки/скидки КС требует точных ожидаемых native сумм и сохранения сопутствующих статей. 2/2 адресных xUnit и Pilot build PASS; изолированный SQL rollback ещё не запускался. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

14.12.2026 — R08/R53 PARTIAL: вкладка КС‑2 для уже допущенного owned fixture подключена без legacy fallback; при активной записи или неизвестном результате закрытие блокируется. 4/4 адресных xUnit и App.Checks build PASS, живой стенд открыт. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

14.12.2026 — R60 PARTIAL: preflight смешанной вставки прекращает перечисление на первом превышении текущего лимита, не выделяет полный ввод и не расширяет атомарный scope. 4/4 адресных xUnit PASS, SQL/Windows не запускались. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

14.12.2026 — R03/R18 PARTIAL: перенос частной доппозиции не может косвенно менять общий порядок; неверная формула остатка не подтверждается как отсутствие формулы. 17/17 Core xUnit, Pilot build PASS; SQL-сценарии не запускались. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

14.12.2026 — R63 PARTIAL: retained People workspace скрывается при отзыве допуска до TryLeave; прямые и отложенные сохранения перепроверяют допуск, черновик не удаляется. RED исходника, 2/2 проверки и App.Checks build PASS, живой WPF/SQL впереди. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

14.12.2026 — R52/R54 PARTIAL: точная сверка отключённого manifest и запрет изменения начальных ключей/режимов при продолжении захвата. 9/9 адресных xUnit и App.Checks build PASS; Windows/SQL открыты. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

14.12.2026 — R53 PARTIAL: общая проверка порядка резервов предотвращает зависание legacy-очереди. Регрессия: до правки TimeoutException, после 19/19 адресных xUnit PASS. Остальные владельцы, Windows и SQL открыты. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

14.12.2026 — R65 / S‑1.51 PARTIAL: Release-сборки `GmcSmeta.slnx` и отдельного `GmcSmeta.Pilot.E2E` прошли в облаке, 0 ошибок. Исправлены три тестовых файла (имена локальных переменных и импорт StageBatchPlanner); стенд не запускался. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

14.12.2026 — R65 / S‑1.51 PARTIAL: восстановлена компиляция Windows-target App.Checks и Core.Tests; 148/148 адресных xUnit PASS в Linux. Windows runtime, SQL Pilot и полный набор не запускались; счётчики не менялись. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md).

14.12.2026 — R54 PARTIAL: узкая транзакционная защита правила «Обоснование» от конкурентной правки тега; [доказательства](docs/S1_REMAINING_STEPS_20261214.md). Статусы и счётчики без изменения, стенд не запускался.

14.12.2026 — R58/R59 PARTIAL: отмена idle feed КП проходит до публикации; повторная проверка контекста после await, обязательный readback независим. [Доказательства](docs/S1_REMAINING_STEPS_20261214.md). Сборка/SQL/WPF не выполнялись, счётчики без изменения.

14.12.2026 — R54 PARTIAL: общий захват write scopes требует READ COMMITTED; Snapshot отклоняется до SQL. Добавлены проверки отказа Snapshot и освобождения уже захваченного префикса после отрицательного результата applock и явного rollback. Код `7edd3bc7`; Context7 SQL Server (current docs, 2016 unavailable), Superpowers static review; RED/GREEN, сборка, SQL/WPF и замеры не выполнялись. R54 и общий cutover остаются открыты; рабочая БД/версия/релиз не затронуты. [Доказательства R54](docs/S1_REMAINING_STEPS_20261214.md).

14.12.2026 — R43 PARTIAL: полный owned lifecycle тегов, точная карта снятия наследования и journal ID, общие FIFO/readback; [доказательства](docs/S1_REMAINING_STEPS_20261214.md). Компании/поставщики/Undo/startup/feed и стенд открыты.

14.12.2026 — R43 PARTIAL: штатное окно тегов — owned редактирование, FIFO, journal recovery и точный readback; [доказательства](docs/S1_REMAINING_STEPS_20261214.md). Создание/удаление, компании/поставщики, общий startup/feed и стенд открыты.

14.12.2026 — R43 PARTIAL: общий exact SQL writer существующих тегов, native Snapshot, receipt/readback; [доказательства](docs/S1_REMAINING_STEPS_20261214.md). UI, создание/удаление и прочие справочники открыты.

14.12.2026 — R47 PARTIAL: scoped прямое открытие PDF и точечная проверка выбранного файла перед ShellExecute; [доказательства](docs/S1_REMAINING_STEPS_20261214.md). Общий startup/feed и стенд открыты.

14.12.2026 — R47 PARTIAL: карточка соглашения — owned PDF FIFO, точный readback, recovery и открытие; [доказательства](docs/S1_REMAINING_STEPS_20261214.md). Обычный startup/R41/feed и стенд открыты.

14.12.2026 — R47 PARTIAL: scoped история PDF соглашений и проверка выбранной версии без meta.rev/удержания SQL при SHA-256; [доказательства](docs/S1_REMAINING_STEPS_20261214.md). Карточка/owner и стенд открыты.

14.12.2026 — R47 PARTIAL: owned окно вложений — регистрация, роль, удаление метаданных через общий scoped FIFO, journal recovery и readback; [доказательства](docs/S1_REMAINING_STEPS_20261214.md). Соглашения, общий startup/feed и стенд открыты.

14.12.2026 — R47 PARTIAL: файловый этап PDF соглашений — соединение освобождается до копирования, ошибки после COMMIT сохраняют файл; [доказательства](docs/S1_REMAINING_STEPS_20261214.md). Scoped owner/receipt и стенд остаются.

14.12.2026 — R39: разделы полного КП при собственных КС этапов, сохраняются данные и печать актов; [подробности](docs/SQL_CONCURRENCY_TODO_20261213.md). До Code Done — 58 R-ID. Без сборки/стенда.

14.12.2026 — R58: устранена ложная полная перечитка при известных прямых финансовых статьях чужого договора; [доказательства](docs/S1_REMAINING_STEPS_20261214.md). Родитель остаётся открытым; без сборки/стенда.

14.12.2026 — R39: единая structural eligibility и общий предел 10000; [подробности](docs/SQL_CONCURRENCY_TODO_20261213.md). До Code Done — 58 R-ID. Без сборки/стенда.

14.12.2026 — R39: разделы обычного этапа используют общий scoped rename/order и source proof; [подробности](docs/SQL_CONCURRENCY_TODO_20261213.md). До Code Done — 58 R-ID. Без сборки/стенда.

14.12.2026 — R39: main/dop и черновики КС подключены к существующему rename/order; [подробности](docs/SQL_CONCURRENCY_TODO_20261213.md). До Code Done — 58 R-ID. Без сборки/стенда.

14.12.2026 — R39: крупный порядок разделов до 2500 в общей транзакции; [подробности](docs/SQL_CONCURRENCY_TODO_20261213.md). До Code Done — 58 R-ID. Без сборки/стенда и изменения рабочей БД.

14.12.2026 — R39 PARTIAL: обычный полный КП с этапами допускает scoped переименование/перестановку собственных разделов без переподчинения и изменения копий этапов (как штатный legacy). Общий структурный eligibility допускает только собственную группу без КС, внешних ссылок и юридических/архивных зависимостей. Parent State/Structure/Membership fences уже пересекаются со всеми действующими stage writers. Structural-only identity из того же Snapshot не открывает финансовые/position writers; FIFO, CAS, receipt и own inverse прежние. Existing owned Pilot расширен: связанные stage copies/locked stage/rest/quantities/money остаются побайтно неизменны после rename/order/undo. Сборка, SQL/WPF, тесты, замеры не выполнялись. Юридические/особые формы, КС, более 480 разделов и переключение остаются открыты; до Code Done — 58 R-ID, включая R64. Рабочая БД/версия/релиз не затронуты.

14.12.2026 — R39 PARTIAL: полная атомарная перестановка обычных разделов расширена с 96 до 480. Используются прежние exclusive State/Structure/Membership договора и Structure/Identity каждого раздела; дублирующие System field locks убраны только у section-order, точные нативные зависимости, полный transaction-local CAS и receipt/Undo сохранены. Позиции оставлены на самостоятельном лимите 96 (другой план блокировок). SQL пакет не дробится. Существующий Pilot расширен до 480 разделов, peer rename, независимого документа и inverse; тест границ позиции дополнен. Сборка, тесты, SQL/WPF, замеры не выполнялись. Связанные/этапные и более крупные документы, R39 и переключение остаются открыты; до Code Done — 58 R-ID, включая R64. Рабочая БД/версия/релиз не затронуты.

14.12.2026 — R39 PARTIAL: точные нативные порядки разделов (включая NULL) сохраняются из уже загружаемого SQL-снимка сметы только для owned scoped EstimateView. Переименование и перестановка формируют команду непосредственно из отображённого оригинала и общего identity; лишний SQL capture перед записью убран. В транзакции остаются прежние guards, CAS, receipt и inverse. Невоспроизводимый NULL запрещён; невидимая пользователю чужая перенумерация не становится новым оригиналом. Расширены существующие source/Pilot проверки; сборка, SQL/WPF, тесты и замеры не выполнялись. Крупные/связанные деревья остаются ограничены, R39 не закрыт; до Code Done — 58 R-ID, включая R64. Рабочая БД и релиз не затронуты.

14.12.2026 — **R22, частично: цвета и обоснование.** Штатное меню цвета и снятия заливки (точный показанный набор IDs до 32 независимых корней) и допустимое поле basis подключены к общему текстовому CAS/receipt/inverse и FIFO. Прежний note batch получил закрытый список полей только owned schema32, нативные NULL/пустой текст и точный inverse, общий SQL DML без второй очереди. Basis использует прежний парсер правил формы и ограничение 64 символа, повторно проверяется при записи. Дополнительные поля из того же Snapshot, без отдельной загрузки. Pilot расширен: цвет группы, очистка, чужой конфликт, exact Undo. Связанные/подписанные строки, имя/единица и справочник остаются; R22 не закрыта. Сборка, SQL/WPF, тесты не запускались, рабочая БД/версия/релиз не менялись.

14.12.2026 — R22 PARTIAL: ручная площадь независимых позиций КП и её очистка подключены к scoped scalar writer (см. [R22](docs/S1_REMAINING_STEPS_20261214.md)). До Code Done — 58 R-ID, включая R64. Сборка, тесты, SQL/WPF и замеры не выполнялись; рабочая БД и релиз не затронуты.

14.12.2026 — R23 CODE READY (дочерний кодовый шаг, не фактический DONE): групповые числовые операции КП подключены в bounded owned schema32 режиме. [Критерии и остаток](docs/S1_REMAINING_STEPS_20261214.md). До Code Done — 58 R-ID, включая R64; родительские статусы и приёмка не изменены. Сборка, SQL/WPF, тесты и замеры не выполнялись; рабочая БД и релиз не затронуты.

14.12.2026 — S-01 / R03/R05/R08, PARTIAL, не опубликовано: штатная ячейка количества собственной доппозиции КС подключена к существующему scoped FIFO, точному исходному снимку, квитанции, фоновому readback и собственному Undo/Redo. Положительное количество меняется без смены ID; ноль использует существующее удаление и барьер истории. Общие доппозиции, их формулы, непрозрачный JSON и опасные зависимости остаются закрыты. Операции с доппозициями допускаются рядом с корректными обычными формулами: общая проверка ссылок/циклов, без изменения чужих строк. Copy-on-write допускает исторический номер, отдельно подтверждает его штатный сброс у новой копии и сохраняет старую строку. SQL ввода количества и агрегата выделен из прежнего пути в общие helpers с точным количеством изменённых строк, без повторного обхода графа. Синхронизировано с origin/main 98293c9b; готовый граф с fixed extras из 563f6e3e/305f4c9b переиспользован, параллельная реализация удалена. Статически просмотрены CAS/границы транзакции/Undo/сохранение peers/асинхронный capture; git diff --check без замечаний. По прямому запрету владельца сборки, тесты, локальные запуски, SQL/WPF и замеры не выполнялись; полного аудита переключения нет. v1.35.31 сохранена, рабочая БД/установка/релиз не затронуты. Продолжение: общие объёмы/формулы доппозиций, особые и этапные КС, оставшиеся штатные writers, общий startup и запрет смешанных клиентов.
14.12.2026 — R01: the standard EstimateView discount dialog is now connected to the existing owned schema32 contract-discount adapter through an explicit nonce-only binding; ordinary opening keeps the legacy writer. Displayed estimate, exact discount original (rate, ordered act rates, totals digest) and feed cursor share one owned Snapshot; the scoped dialog allows only the total discount. Submission reuses the existing ContractCellSaveQueue scoped FIFO/epoch, exact intent, confirmed receipt, journal-only reconciliation of an unknown COMMIT without replay, mandatory authoritative scoped readback and fail-closed stale/queue/readback guards; the queue is replaced per snapshot and sealed on failure/unload. Added forced discount-column read for the owned fixture and fixed a conflicting local name in scoped ActsEditorView that broke the HEAD build. 5/80 child code steps closed, 58 implementation steps plus R64 and 16 later steps open; parent status unchanged. Targeted app build PASS; SQL/WPF/performance not run; no DB/release.

14.12.2026 — S-1.14/.16/.19/.23 PARTIAL (R21): **Частично 14.12:** штатный одиночный ввод примечаний, qty/price/purchase_price/work_price обычных независимых корней КП подключён к существующим schema32 note/logical numeric adapters, единой очереди EstimateView, собственным inverse и точному readback. Оригиналы и cursor из одного Snapshot; bounded выборка только допустимых строк до 2500, единый бюджет текста, без свежего rebase и отдельного writer. Группы, paste, ввод нескольких ячеек до readback, крупные/связанные КП и фактическая WPF/SQL-приёмка остаются; сборка не запускалась. Рабочая БД и релиз не затронуты.

14.12.2026 — R04/R08: ordinary whole-draft deletion with extras uses existing ApplyDelete/cleanup and one bounded affected-position/peer projection, shared with single-extra checks. Capture exact displayed original before dialog, recheck native cascade in the same writer transaction, receipt for removed/retained extras and peer readback; existing scoped FIFO reused. Existing Pilot covers own and signed shared extras. Unsafe references and special forms remain blocked; R04/R08 partial. No compile/SQL/WPF/performance run; no DB/release.

14.12.2026 — R20 PARTIAL: standard inline distribution/cards read via scoped Snapshot; creation of normal stage and missing rest, rename, money/system dialogs, direct quantity/formula edit, selected batch, put rest, clear and stage deletion use existing native commands, common EstimateView FIFO, exact displayed membership/quantity/formula comparison, receipt/unknown-COMMIT reconciliation and native readback. Reversible stage operations use existing inverse; irreversible operations clear local history. Deletion uses exact pre-confirmation trash proof and post-COMMIT marker/payload digest. Legacy stage write dispatch and navigation from scoped editor blocked; navigation to child, independent burst editing and runtime/perf remain. No build/SQL/WPF run; no working DB.
14.12.2026 — R35/R39 PARTIAL: existing owned section rename and complete bounded section/position reorder adapters now reach standard EstimateView F2, section double-click, context menu, Alt+Up/Down and section anchor picker. Native capture is compared to displayed exact parent/membership/sibling order (not flattened SortKey); the existing planner, FIFO, CAS, receipt-only Undo/Redo, recovery and same-Snapshot native readback are reused. Unsupported cross-system/reparent/large/dependent shapes remain fenced; mouse drag and other structural routes remain. Existing unit/source checks extended; build/SQL/WPF/performance not run; no production DB.
14.12.2026 — R09/R10/R29 PARTIAL: ordinary owned KP header direct amounts (including percent), Totals grid articles and safe SMR metadata switch use existing native scoped adapters, one EstimateView FIFO/reconciliation/readback, same-Snapshot originals, local receipt-only article/mode Undo/Redo, and retained input on rejection. Totals reads use the existing scoped financial projection; unsupported legacy writer routes remain blocked. Unresolved COMMIT blocks new submissions and F5 reconciles original intent only. Safe mode proof adds a bounded evidence read on plain KP load; performance not measured. Destructive mode conversions, independent system amounts, linked/staged documents and general read/write owner coverage remain. No build/SQL/WPF/performance run; no working DB/release.
14.12.2026 — R05/R08 PARTIAL: ordinary full formula graph limit raised from 72 to 96 roots, including historical prices; omit only redundant logical act quantity/formula/history field locks under the existing exclusive quantity_graph and position aggregate fences. Exact CAS/journal evidence, native position fields, fixed-extra locks, SMR/charge locks and final scope budget retained. Standard scoped UI uses the same limit and FIFO; existing Pilot adds a planning-only 96-root historical graph and direct-peer fence check. No compiler/SQL/WPF/performance run, no working DB or release. Larger graphs, extra formulas and stage/special forms remain.
14.12.2026 — R05/R08 PARTIAL: full ordinary formula graphs now include exact fixed native extra-line evidence in the same SQL command; formula-free extras remain immutable, graph and receipt prove unchanged native membership/prices, and positional SMR includes their work in the existing stable rounding order. Position price/quantity gates plus act/contract state fences protect the evidence. Existing Pilot covers stale extra evidence, formula/Undo and positional fixed-extra work. Formulas on extra rows, large graphs and stages/special forms remain guarded; compile/SQL/WPF/performance not run, no working DB/release.
14.12.2026 — R05/R08 PARTIAL: ordinary formula-free non-positional quantity edits now remain available on legal draft acts containing extras, including existing bounded UI capture and exact readback. The existing extra structure fence serializes simultaneous structural writes; a completed unrelated extra edit does not invalidate the ordinary row's own original. Full graphs/positional SMR with extras remain guarded. Existing Pilot covers UI capture, peer extra edit, exact preservation and own inverse. No extra reads; no compile/SQL/WPF/performance run or working DB/release.
14.12.2026 — R05 PARTIAL: ordinary scoped quantity/formula writes preserve historical native act-line material/work prices independently of KP prices; exact changed-price guard, deletion/Undo/Redo with native prices in the same journal/transaction, positional SMR uses native line work price. Shared batch DML reused; no extra SQL reads or new adapter. Existing Pilot extended for stale price, structural history and positional formula. Larger graphs, extras/stages and other unsupported forms remain; compile/SQL/WPF/performance not run, no working DB/release.
14.12.2026 — R03: reused existing extra copy-on-write DML for noncanonical historical notes/basis/cost metadata, with exact unchanged-field digest; nonempty number, formulas, opaque JSON and unsafe references remain blocked. Own inverse restores distinct historical position and native act-line prices in one transaction, without changing ordinary legacy calls. Existing Pilot expanded to cover both cases and signed peer preservation. R03/R04 still partial; shared move/auxiliary dependencies and whole-act deletion remain open. No compile/SQL/WPF/performance run; no DB/release.

14.12.2026 — R02 CODE (ordinary add route): existing dialog, FIFO/COMMIT and native adapter connected; code proof includes exact displayed original, all created values and canonical totals, with the existing Pilot expanded. Broader formula/financial/staged routes tracked under R05–R07; R03/R04 still partial. Static regression checks updated for both menu modes; shared peer query rejects orphan/duplicate membership. 4/80 child code steps closed, 59 implementation steps plus R64 (20 audit passes) and 16 later steps open; parent status unchanged. No compile/SQL/WPF/performance run; no DB/release.

14.12.2026 — R03/R04: ordinary shared extra price changes affect only the current native act-line price and are reversible; canonical shared rows clone on label edit with exact order shift, aggregate old quantity, operation marker and peer line proof. Shared deletion detaches only the current line and confirms the remaining quantity and all peer rows. Existing WPF dialogs use the same path; shared move remains blocked. Existing Pilot covers signed historic reference, price inverse, clone and detach. Noncanonical clone, auxiliary links, formula/manual/other forms, whole-act deletion with extras and runtime acceptance remain open. No compile/SQL/WPF/performance run; no DB/release.

14.12.2026 — R02/R03/R04/R08: ordinary extra add/edit/move/delete now wired into the existing scoped ActsEditorView FIFO, reconciliation, reload, own undo/redo and generated-ID selection; legacy dialogs reused, no new queue or full per-section preload. Selected section capture requires the unchanged displayed sheet and same protocol epoch. Unsupported dependencies stay blocked; shared copy-on-write, quantity/formula/financial breadth and ordinary workspace activation remain open. No compile/SQL/WPF/performance run; no DB/release.

14.12.2026 — R02/R03/R04/R08 compatibility: existing direct charge and signature scoped writers now accept reviewed ordinary acts containing extras, including existing WPF direct charge/signature admission; signature verifies complete displayed line membership and refuses stale extra writes. Whole-act deletion stays explicitly blocked when extras exist; formula/quantity/other lifecycle admission is unchanged. Unknown incoming foreign-key dependencies fail closed in extra operations. Existing Pilot covers charge inverse and signature/reopen with extras and stale signed edit. Compile/SQL/WPF/performance not run, no DB/release.

14.12.2026 — R02/R03/R04 follow-up: exact add receipt binds all input values and checks canonical defaults, quantity/price use original decimal inputs. Scoped and legacy extra ordering share the same KsExtraOrdering planner and bounded DML; exact original sparse order and native edit inverses use own confirmed readback. Existing Pilot covers disabled/signed guard, creation replay, two-session stale conflicts, edit/undo/redo, order/undo, deletion and cleanup. Shared copy-on-write, formula/section/manual/staged cases, non-extra adapters on acts containing extras, regular UI and actual acceptance remain open. No compile/SQL/WPF/performance run; no DB/release.

14.12.2026 — R02/R03/R04 PARTIAL: ordinary draft extra-line add/edit/delete now reuse transaction-local legacy cores in one owned adapter, exact section/act originals, native readback and operation-bound created ID, exact audit and DML counts, positional SMR via existing calculation. Shared rows, external references, formula graphs/manual totals/sections and broader legal/stage forms remain guarded; move/history/UI and runtime acceptance open. No compile/SQL/WPF/performance run; no DB/release.

14.12.2026 — R15/R16/R18: exact selected section originals are captured in the allocation reader's existing SQL batch. Scoped row deletion now verifies child counts and zero auxiliary DML, refuses incoming links/deeper graphs, and prunes only the affected empty canonical section, preserving unrelated/custom sections. Own structural undo/redo of reproducible ordinary copies with an unchanged existing section uses the same allocation adapter; section lifecycle and changed copy metadata remain barriers. Rest money runs after component proof; restore reuses its distribution. Existing structural Pilot covers preserved peer empty section and multi-stage return inverse. Compile/SQL/WPF/performance not run, no DB/release.

14.12.2026 — R19/R48 PARTIAL: owned stage restoration now reuses the ordinary RestoreCore and remapping inside the existing scoped executor, with exact trash/parent/distribution proof, complete native row readback, rollback on over-allocation, verified derived remainder and operation-bound new ID. Shared INSERT is trigger-safe, journal and deletion counts exact. Existing structural Pilot covers disabled admission, stale peer allocations, overrun rollback, new ID and reconciliation. Other trash types, signed calculated SMR and legal relations, regular UI and runtime acceptance remain open. No compile/SQL/WPF/performance run; no DB/release.

14.12.2026 — R19 PARTIAL: owned stage deletion uses the existing validated trash snapshot and lifecycle DML, exact stage/member/financial evidence, guarded external row links and exact affected counts; verified remainder refresh and parent aggregate, transaction-local trash storage with trigger-safe OUTPUT INTO and exact persisted payload. Existing structural Pilot covers disabled admission, populated stage, peer rename stale rejection, derived remainder and journal reconciliation. Signed group with calculated non-sum remainder, legal links, regular UI and scoped trash restore remain open. No compile/SQL/WPF/performance run; no DB/release.

14.12.2026 — R17/R20: owned stage money dialog originals and the actual legacy presentation now share a single Snapshot, feed cursor and native ordered system values (including NULL). Displayed material and SMR/transport inputs are bound to the exact original digest. Target-only and money paths refuse even draft dependent acts or linked documents pending their financial proof; stale commands reject. Existing structural Pilot covers coherent display and a newly introduced draft KS. Regular EstimateView still uses the legacy owner; no activation, compile/SQL/WPF/performance run or DB/release.

14.12.2026 — R17: unsigned proportional stage money now uses the same transaction-local refresh plan and DML as legacy, including exact PNR and system amounts; confirms native original and recomputed desired values, rejects stale/protected state, leaves parent and siblings unchanged. The derived refresh is not undone to an inconsistent state. Existing structural Pilot covers stale derived values and recalculation without applying manual inputs. Normal UI R20 and runtime acceptance open; compile/SQL/WPF/performance not run, no DB/release.

14.12.2026 — R17 follow-up: exact own undo/redo for reversible independent stage SMR/transport and existing systems-mode amounts from the same transactional parent calculation/readback; no second aggregate read for history. Reject lifecycle/mode transitions, non-reproducible native originals and stale aggregate inverse. Existing structural Pilot covers undo/redo and rejection after a later mode change; existing source check adjusted to the shared transaction-local core return. No compile/SQL/WPF/performance run; no DB/release.

14.12.2026 — R17 PARTIAL: existing owned stage target adapter supports explicit independent stage SMR/transport (including first target) and exact full system amount changes through the legacy transaction-local money writers. Shared per-stage parent contributions preserve existing rounding; exact intended stage/system/parent amounts are checked before receipt; stale financial snapshots and protected linked documents reject. Existing structural Pilot expanded. Normal UI, unsigned proportional refresh, exact inverse and runtime acceptance remain open. No compile/SQL/WPF/performance run; no DB/release.

14.12.2026 — R15/R18 PARTIAL: shared stage component sync skips exact no-op quantity/formula writes. If a parent quantity is unchanged but a component actually changes or is missing, the existing signed KS/issued/fixed-shipment guard runs before the first child mutation; reuse a previously checked quantity guard or new-parent proof instead of a duplicate read. Existing section mappings also prove immediate source/destination parent ownership before use. Existing source regression extended; compile/SQL/WPF/performance not run, no DB/release.

14.12.2026 — R18 PARTIAL: existing calculated rest now checks its direct component graph under the allocation transaction even when the root quantity does not change; one batched scan, guarded targeted repair using existing SyncStageChildren/ScaleChild, repeat scan only after repair. Ambiguous links/auxiliary references refuse repair. Existing structural Pilot covers a drifted rest component on formula-only allocation. No compile/SQL/WPF/performance run; no DB/release. Other routes, exact cascades and normal UI remain open.

14.12.2026 — R16: whole-stage clear now uses the same scoped allocation command and exact whole-source membership, including existing zero/tiny allocations. Independent stage-only rows are preserved by the legacy semantics. Shared stage-system lookup no longer recursively reads unused names/paths; existing mapping and source parent read in one SQL command, exact parent ownership and duplicate/cyclic ancestry checks. Existing structural Pilot extends whole-stage clear; source regression updated. Remaining: guarded auxiliary cascade, empty-operation refresh, normal UI, runtime acceptance.

14.12.2026 — R16 follow-up: generalized the same selected-allocation adapter to multi-stage atomic plans, one bounded source/target graph read with shared StageBatchPlanner, one DML/audit group and derived refresh; captures exact membership and source selection (including whole-parent membership when requested), guards signed-target transitions. Existing structural Pilot exercises positive-rest transfer and all-stage selected return with one eight-field receipt, stale-group rejection and coherent totals; special clear-stage independent rows/cascade and normal UI still open. No compile/SQL/WPF/performance run.

14.12.2026 — R15/R16/R18 partial: owned schema32 exact selected stage allocation adapter with root/direct-component native quantity/formula receipts, bounded 200-source SQL reads, exact membership/selected evidence, same existing SetQtyCore and one derived stage money/rest refresh per atomic group. In-place inverse uses transaction readback only after confirmed own receipt. Structural clone/removal verifies root/component membership and copied fields; unreviewed procurement/issue cascades are fail-closed, not a legacy fallback. Existing structural Pilot expanded for disabled admission, formula allocation/clear, exact child receipt, parent-local scope, stale rejection, inverse/redo and rest money. Multi-stage planner, structural undo/cascade and complete existing-rest child verification remain open. Compile/SQL/WPF/performance NOT RUN; no DB/release.

14.12.2026 — R13 follow-up: reuse one complete transaction-bound allocation projection for creation/rest synchronization and clone readback (previously scanned twice); ordinary stage creation avoids parent stored money dependencies, ignores unrelated sibling rename/lock in its stale-numbering comparison and skips source-child scan. Remainder digest limited to copied source roots/direct children, stage allocation quantities, signed-target state and the actual parent form rules. Full clone/financial readback retained. Source review only, no compile/SQL/WPF/performance run.

14.12.2026 — R13 code ready (owned schema32, not accepted): creation verifies native inherited header, full root/component/source and system-parent graph, exact copied fields and quantities, shared formula normalization, complete membership and generated ID. Shared existing proportional financial calculator now optionally checks its exact SQL-native written money and system amounts in a bounded readback, without recalculating or rescanning materials; used by new-rest creation. No new business calculation. Existing structural Pilot adds canonical material/SMR/transport/PNR and scaled component proof. Normal UI R20 and existing-rest synchronization R18 remain open; compile/SQL/WPF/performance NOT RUN; no DB or release.

14.12.2026 — R13 PARTIAL: common owned schema32 stage/rest creation adapter shares legacy allocation, numbering, legal attachment, rest sync and DML; generated ID is confirmed by atomic operation audit and journal, not MAX(id). Exact parent and stage membership, bounded native rest source digest and local object/parent scopes; shared OUTPUT INTO works with guarded tables. Existing structural Pilot expanded for disabled admission, stale numbering, single rest, allocation/total readback, reconciliation and freeze. Full component/derived financial verification and normal UI still pending; compile/SQL/WPF/performance NOT RUN; no DB or release.

14.12.2026 — R12 code ready (owned schema32 read projection, UI binding R20): same existing StageDistributionProjection, stage list, quantities/formulas and remainder plus canonical selected stage totals and mutation advisory now read in one Snapshot and exact feed cursor. No global revision, no writer locks in read-only Snapshot, no extra per-stage provider roundtrip for totals; rejects duplicate remainder and foreign allocation membership. Legacy calls retain their revision fence and projection. Existing structural Pilot seeded a real allocation and verifies coherent before/after rename and target, quantities/remainder and totals. No unused StagesDialog route added (actual screen is inline EstimateView); ordinary activation, compile/SQL/WPF/performance remain open. No DB or release.

14.12.2026 — R14 code ready (owned schema32, not WPF/SQL accepted): stage rename and stage target use common exact scoped command execution, with existing stage policy and shared name/target DML; target confirmation previews the existing parent money algorithm, captures native NULL/float parent and complete stage membership, rechecks under group-local fences and journals the target plus all derived parent fields atomically. No target undo after signing (existing policy); rename own inverse retained. Existing structural Pilot expanded for first target, NULL no-op, parent amounts, stale sibling and signed guard, unrelated contract scope and freeze. Compile/SQL/WPF/performance NOT RUN; normal stage editor binding R20, other stage writers and startup still open. No DB or release.

14.12.2026 — R14 PARTIAL: stage rename moved to owned schema32 common executor/receipt, existing ComposeName and DML reused; exact parent/stage and legal identity, archive/lock/target/rest protections, sibling-independent scopes and confirmed own inverse. Existing structural Pilot expanded for admission, peer conflict, own inverse/redo, signed target/rest rejection and freeze. Stage target aggregate and ordinary UI remain open. Compile/SQL/WPF/performance NOT RUN; no DB or release.

14.12.2026 — S-1: остаток декомпозирован на 80 проверяемых дочерних действий (R-ID), [чек-лист](docs/S1_REMAINING_STEPS_20261214.md); основной TODO и статусы 54 родителей сохранены. Следующая реализация — штатный маршрут скидки договора, затем остальные недостающие операции; Codex/приёмка отдельно. Изменена только документация.

14.12.2026 — S-1.10/.11/.13/.16/.32/.36/.46 PARTIAL: reuse one parameterized two-result native rate/membership reader for contract-discount capture and readback. Parent rate and complete protected draft/signed/override membership are checked in the same caller transaction, including empty membership; readback needs one rather than two provider commands. Added shared contract identity and base structure fences; existing Pilot scenario now verifies same-rate idempotent receipt, unchanged totals and main/annex charge scope isolation. Source anchors and scope/readback shape checked only; compilation, SQL/WPF, network and performance NOT RUN. Ordinary EstimateView routing, stages, extra positions/special forms and cutover acceptance remain open. No database or release. [S-1 TODO](docs/SQL_CONCURRENCY_TODO_20261213.md).

14.12.2026 — S-1.10/.11/.13/.16/.32/.35/.36/.46 PARTIAL: KS selected groups and complete reviewed graphs no longer inherit the 16-cell typing-burst limit. Bound selection at 72 ordinary roots and native other-act evidence at 4096 rows, enforce actual common SQL lock budget before submission; omit redundant read locks for other-act lines already fenced by the exclusive position aggregate and contract lifecycle gates, retain every native original in intent and transaction recheck. Future linked/lifecycle writers must respect those same fences. Sum other-act decimal amounts once per position and index evidence once during UI capture. Existing positional Pilot scenario extended above prior graph limit and checks exact evidence plus shared fence. Static transformations checked; compilation/SQL/WPF/performance NOT RUN. Real large production graphs, other linked/legal shapes, KS-3, stages, normal startup and actual cutover still open. No database or release. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.10/.11/.13/.16/.32/.35/.36/.46 PARTIAL: actual full-rest KS-2 command now combines bounded complete quantity/formula graph, positional SMR if applicable and exact direct remaining charges in one existing FIFO/transaction/receipt/inverse. Reuses KsClosePlan and direct charge CAS/audit, captures contract totals and other-act charge inputs in displayed Snapshot, checks them again under contract-local exclusive lifecycle gates, refuses disabled charge writer. Stale other-act balance rejects whole group; peer changes are not undone. Existing Pilot scenario extended for close/undo/redo and peer conflict. Source transformations checked; compilation/SQL/WPF NOT RUN. Still restricted to reviewed isolated schema32, bounded graphs, ordinary legal shapes; larger/historical price and special linked cases, stages, KS-3 and actual startup/cutover remain open. No database or release. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.10/.11/.13/.16/.32/.35/.36/.46 PARTIAL: complete bounded ordinary positional KS-2 quantity/formula graph now includes exact stored and calculated SMR in the same intent/receipt/inverse. Shared deterministic native rounding helper used by legacy SQL SyncActWork, scoped planner and UI preview; no second money formula or worker. Existing actual grid routes admitted positional edits, independent PNR remains separate; refuse inconsistent stored SMR and incomplete graph. Existing Pilot covers positional formula/quantity/SMR undo/redo and peer PNR, stale source and cycle. Source transformations checked, compilation/SQL/WPF NOT RUN. Large graph, historical price shapes, full-rest quantities+charges, special legal/KS-3/stages and actual startup/cutover remain open. No database or release. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.10/.11/.13/.16/.32/.35/.36/.46 PARTIAL: exact full ordinary KS-2 sum-mode formula graph (up to 32 roots, bounded other-act evidence) uses existing ActCommandPolicy.PlanFormulaUpdates/ActQuantityFormulas and shared set-based quantity mutation. Capture graph in the displayed Snapshot; all graph quantities/formulas participate in exact receipt and inverse. Same graph fence for plain and formula quantity writers; independent charges remain separate. Existing actual grid and selected batches route formula and dependent recalculation through existing scoped FIFO. Correct deterministic logical root ordering across insert/delete. Existing Pilot/WPF scenarios extended; compilation/SQL/WPF NOT RUN. Large graph, other price histories, positional SMR, combined full-rest charges, KS-3/linked scope, stages and actual startup/cutover remain open. No database or release. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.10/.11/.13/.16/.32/.35/.36/.46 PARTIAL: ordinary formula-free sum-mode KS-2 logical line (act,position) supports exact absence/positive qty, atomic insertion/deletion/update and own inverse through existing set-based batch, FIFO and receipt. Restrict to reviewed 7-column leaf act_lines without inbound FKs and exactly reproducible position/line prices; physical identity is disposable, not a restored external key. Exact native limit/prices, membership, other-act balance and after-image retained; all unsupported rows refuse whole batch. Actual grid admits eligible missing rows; existing close-selected, clear-selected and close-sections commands use the same bounded atomic quantity adapter. Existing Pilot/WPF scenarios extended; compilation/SQL/WPF NOT RUN. Large groups, other price histories, formulas, positional SMR, combined full-rest charges, KS-3/linked scope, stages and actual startup/cutover remain open. No database or release. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1 integration follow-up: correct friend-assembly declarations for actual WPF assembly GMC-Smeta-Next and App.Checks (previous scoped UI paths also consumed internal Core APIs), retain existing read lifecycle guard, expose explicit reconciliation completion and preserve rejected raw charge input in existing recovery dialog. Static review only; .NET SDK, Windows WPF and SQL stand unavailable. No DB or release.

14.12.2026 — S-1.10/.19/.20/.32/.35/.36/.46 PARTIAL: actual ActsEditorView has explicit owned-schema32 editable binding for admitted direct charges and existing positive formula-free sum-mode quantities. Originals captured in the same Snapshot as displayed rows; bounded quantity batches; existing real TextBox/DataGrid commit events use the existing scoped FIFO, exact own receipt, local Ctrl+Z/Ctrl+Y and authoritative reload. Unknown COMMIT retains exact intent and raw input, permits journal reconciliation only, never automatic replay; unsupported and legacy commands remain locked. Existing WPF child scenario extended for actual charge/quantity save, undo/redo and signed guard. Structural transformations checked; compilation/SQL/WPF NOT RUN. Ordinary startup, other quantity shapes, grouped/structural KS and KS-3, stages, real cutover still open. No database or release. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.10/.19/.20/.32/.35/.36/.46 PARTIAL: actual ActsEditorView can explicitly bind owned schema32 in read-only mode, using the existing background load/publication/navigation and the same sheet/details/financial projection under one Snapshot with a real feed cursor (no meta.rev or synthetic legacy revision). Existing KS summary/extras readers also accept that transaction. Fixed omitted act-quantity kind in other-tab admission by using the closed installer/executor list. Existing Pilot/WPF checks extended for canonical amounts, multi-act summary, actual editor read-only navigation and other-tab admission. Source transformations checked; build/SQL/WPF NOT RUN. Normal startup, full KS write routing/history, KS-3 groups/export, stages and actual cutover still open. No database or release. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.10/.11/.13/.16/.32/.36/.46 PARTIAL: removed single-act-per-contract exclusion for narrow legal draft direct charges and existing positive formula-free sum-mode quantities. Quantities now retain exact prior signed/draft line IDs and native amounts, check remaining KP balance before dispatch and under existing scope/transaction, reject changed other-act dependencies and preserve them for own inverse. Same ordinary batch, FIFO and receipt; no new writer kind. Existing Pilot fixture expanded to signed prior and peer draft, cross-act conflict and independent direct charges. Structural transformations checked, compilation/SQL/WPF NOT RUN. Normal WPF, formula/insert/delete/positional quantities, explicit KS-3/linked documents and stages, real cutover still open. No database or release. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.10/.11/.13/.14/.16/.32/.36/.46 PARTIAL: existing positive formula-free KS-2 line quantities in narrow sum-mode legal draft scope now use shared ordinary set-based quantity mutation and audit through scoped protocol, existing FIFO, exact native line/limit/price evidence, receipt and own inverse; legacy formula helper no longer receives unused global revision arguments. Admission and freeze include the new quantity kind. Existing owned Pilot and admission scenarios extended (FIFO, Undo/Redo, peer CAS, disabled/signed guard, freeze); source transformations checked, build/SQL/WPF NOT RUN. Normal WPF, inserted/deleted/formula/positional quantities, linked documents/KS-3/stages and real schema32 cutover remain open. No database or release. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.10/.11/.13/.16/.32/.36/.38/.40 PARTIAL: existing owned schema32 KS-2 direct charge command supports explicitly atomic groups of 2–3 PNR/transport/manual sum SMR fields of one exact draft act. Single and group share original/eligibility query, per-field CAS, one bounded DML/OUTPUT with per-changed-field audit, exact outer receipt and local inverse; unchanged members remain original guards. Existing Pilot scenario extended for atomic save/undo/redo, peer conflict and unchanged guard. Structural transformations checked; compilation/SQL/WPF NOT RUN. Normal WPF, quantities, other KS lifecycle and linked effects, actual schema32 and cutover checks remain open. No database or release. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.08/.13/.14/.16/.19/.20/.27/.36/.44/.46 PARTIAL: existing owned schema32 procurement owner supports mixed groups of different non-supplier fields on distinct rows, common group input validation, existing composite adapter/protected FIFO, exact procurement projection from confirmed sub-receipts, atomic own inverse/redo and per-row recovery. Existing WPF scenario extended for partial refusal and save/undo/redo/restore; static transformations checked, compilation/SQL/WPF NOT RUN. Normal startup, full structural/linked/stage/KS coverage, real schema32 and cutover acceptance remain open. No database or release. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.08/.13/.14/.16/.19/.20/.23/.24/.25/.36/.44/.46 PARTIAL: existing owned schema32 editor owner now submits atomic mixed direct note/numeric groups from exact displayed logical originals, through existing protected FIFO and composite SQL adapter; one receipt/publication, whole-group own inverse/redo and per-cell raw recovery. Distinct rows only; no ordinary startup or procurement mixed owner admission. Existing WPF/Pilot scenario extended, 28 structural transformation checks, build/SQL/WPF NOT RUN. 42 PARTIAL/12 NOT STARTED; actual ordinary WPF hookup and full dependency/cutover checks remain open. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.11/.13/.19/.31/.38/.40 PARTIAL: normal stage/rest share existing insertion and identity allocation; stage parent/UI calculated SMR share exact scalar SQL in bounded SqlBatch; system-mode refresh shares full-KP system/material read across eligible stages, common rule parser and existing per-stage rounding/write order. Exact ownership/count guards for stage rename, target, money, system and parent writes. Existing three regression files extended; 34 structural transformation checks, build/SQL/WPF NOT RUN. Legacy global revision remains; no new scoped kind/ordinary admission. 42 PARTIAL/12 NOT STARTED; full dependent receipt and scoped mutation coverage remain open. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.11/.13/.19/.32/.38/.40 PARTIAL: ordinary KS-2 FIFO charge saves use shared SaveDraftCore transaction and exact single-column mutation, no extra pre-read connection, common whitelist with scoped writer. Existing positional SMR sync combines mode and conditional line read in one provider command, retains original Python rounding, excludes signed acts and checks exact update count. Legacy global revision remains; no ordinary scoped admission. Existing source/owned Pilot checks extended, 27 structural checks, build/SQL/WPF NOT RUN. 42 PARTIAL/12 NOT STARTED; quantities/linked effects, normal WPF and cutover remain open. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.10/.11/.13/.16/.19/.32/.36/.40 PARTIAL: existing owned schema32 KS-2 charge command now covers manual sum-mode SMR in addition to transport/PNR, exact mode dependency and same field CAS/receipt/own inverse. Ordinary UI and SaveDraft share charge eligibility policy; existing line integrity predicate reused inside one scoped original SELECT instead of a separate command. Legacy quantity+charge batch reads section allocation flag in its header query. Five existing test files extended, 25 source transformation checks passed, build/SQL/WPF NOT RUN. No new kind/queue/production admission; 42 PARTIAL/12 NOT STARTED. General KS quantities/groups/lifecycle and normal WPF remain open. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.08/.14/.15/.16/.19/.20/.23/.24/.25/.27/.36/.40/.46 PARTIAL: existing scoped owner now uses one protected FIFO admission for note/numeric/procurement/financial projections, whole-group own history invalidation, exact recovery acknowledgement after detach/drain and terminal reconciliation (including detached owner). Shared legacy planning scalar and note input validation; no automatic replay or reopened old context. Two existing regression files extended; 23 structural checks passed, build/SQL/WPF NOT RUN. Normal EstimateView/ProcurementPane admission still not switched; 42 PARTIAL/12 NOT STARTED; actual schema32 and .49/.50 remain open. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.09/.11/.13/.15/.17/.18/.21/.22/.40/.46 PARTIAL: one closed list of 11 owned schema32 kinds for installer/exact adapter/transport; shared catalog-visibility prerequisite in write/feed/freeze/install/review. Terminal journal lookup before business locks in the same SQL preparation batch; confirmed/fenced duplicates need only operation/protocol prefix, fresh writes retain complete ordered domain scope and admission. Exact journal result cardinality; existing five test files extended, 30 static checks passed, build/SQL/WPF NOT RUN. No new writer or ordinary UI admission. 42 PARTIAL/12 NOT STARTED; actual schema32 permissions, normal WPF, remaining writers and .49/.50 remain open. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.11/.13/.15/.31/.38/.40/.46 PARTIAL: five existing stage domain operations isolated from revision/commit; common signed-act/issued/fixed dependency query and one ordered five-statement deletion command; bounded existing SqlDmlCount batch for eligible stage money, explicit ownership, shared exact one-row terminal journal insert. Three existing regression files extended; 17 static checks passed, build/SQL/WPF NOT RUN. No new adapter or production admission. 42 PARTIAL/12 NOT STARTED; complete stage side-effect receipts, remaining writers, actual schema32 and .49/.50 remain open. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.31 PARTIAL, reuse-first: inline and bulk stage quantity mutation share SetQtyCore (preserving legacy epsilon/empty-system/formula differences); five allocation paths share money/rest refresh; ChangeSelectedCore separates existing domain mutation from legacy revision/commit. Two source regressions prepared, NOT RUN. No new scoped admission or actual SQL/WPF acceptance; 42 PARTIAL/12 NOT STARTED unchanged. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.03/.29/.30/.32/.36/.46 PARTIAL: existing bounded section and section-local position order (2–32 nodes), shared typed order CAS and exact own inverse; first narrow linked single-main/single-draft KS-2 PNR/transport charge writer with legal identity/own receipt. Eleven reserved synthetic kinds default-disabled. Ten SQL outcomes/nine unit cases prepared, NOT RUN. Stage allocations, general structural/linked/KS writers, normal UI, actual schema32 and .47/.50 remain open. No working DB/release. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.14/.15/.16/.19/.20/.23/.24/.27/.29/.36/.37/.46 PARTIAL: common isolated procurement UI/owner and exact homogeneous note/numeric/procurement groups (2–32), one protected admission, receipt, history and recovery, companion proof and reentrant publication guard. Two SQL/four unit/four optional WPF outcomes prepared, NOT RUN. Normal tabs, mixed/grouped UI, articles/structure/linked/KS, actual schema32 and .47/.50 not accepted. No working DB/release. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.14/.15/.16/.19/.20/.23/.24/.25/.36/.37/.46 PARTIAL: common isolated schema32 note/numeric WPF owner/control, exact per-cell history, coherent financial mode with selected editable plain roots, same queue/gate/read slot and canonical amount/selected field publication. One SQL/four unit/four optional WPF outcomes prepared, NOT RUN. Actual normal tabs, other writers, real schema32 and .47/.50 remain open. No working DB/release. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.14/.15/.16/.19/.20/.23/.24/.27/.29/.36/.37/.46 PARTIAL: atomic mixed existing cell groups and exact last-own-note Undo/Redo in existing isolated WPF owner on owned synthetic schema32; one outer receipt, constituent admission, eight-kind freeze and protected FIFO. Six SQL outcomes/two unit cases/one optional WPF outcome prepared, NOT RUN. Targeted Windows wrapper `-Schema32NoteWriter -WithWpf`; normal UI, general structure/linked/KS, actual schema32 and .47/.50 not accepted. No working DB/release. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.14/.16/.19/.20/.23/.24/.25/.26/.29/.36/.46 PARTIAL: full financial snapshots/deltas with schema32 discount and canonical fallback, SAFE sum/pos, bounded system SMR transfer and exact section rename on owned synthetic schema32, seven-kind freeze. Twelve SQL outcomes/five unit cases prepared, NOT RUN. Actual schema32, remaining writers, ordinary WPF and .50 not accepted. No working DB/release. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.14/.16/.19/.20/.23/.24/.25/.26/.27/.36/.46 PARTIAL: seven existing procurement fields and nine direct Totals articles on owned synthetic schema32; exact own history and common FIFO/feed, stricter metadata review, four-kind freeze. Eleven SQL outcomes/four unit cases prepared, NOT RUN. Real schema32, financial aggregates, linked/KS/structural writers, ordinary WPF and .50 not accepted. No working DB/release. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.14/.16/.19/.20/.23/.24/.25/.36/.46 PARTIAL: six direct numeric fields on synthetic schema32 (same logical-key engine, scoped FIFO, own undo, mixed note/numeric readback, both kinds freeze); eight additional SQL outcomes/two unit cases prepared, NOT RUN. Real schema32, remaining domains, WPF and .50 not accepted. No working DB/release. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.14/.16/.19/.20/.23/.36/.46 PARTIAL: synthetic schema32 atomic32 notes, exact own Undo/Redo and reused note-only feed/bootstrap with pending protection and freeze refusal; two unit/six synthetic SQL outcomes prepared, NOT RUN. No real schema32, ordinary WPF, database change or release. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.21/.22/.46 PARTIAL: reject older self-consistent guard generations using shared coverage, preserve exact terminal journal evidence; fourth synthetic schema32 scenario and unit assertions prepared, NOT RUN. No migration/release; .50 still NOT STARTED. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

14.12.2026 — S-1.21/.22/.46 PARTIAL: shared protocol barrier and enabled-kind server DML checks, common feed admission, three additional owned schema32 freeze/guard scenarios and one unit prepared; NOT RUN. No DDL/working DB/release, .50 remains NOT STARTED. [Evidence](docs/S1_SCHEMA32_REVIEW_20261214.md).

13.12.2026 — GRID-UNIFY-01.05/.07 PARTIAL: Ctrl+F выбирает связку поля и таблицы одним маршрутом; защита видимости, редактора и выделение запроса общие. Новый синтетический WPF-сценарий подключён к короткому и offline прогонам. 15/15 source xUnit после обновления трёх устаревших проверок ПКМ; App.Checks cross-build PASS, 0 ошибок. WPF/SQL и релиз не запускались. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.01/.02/.03/.05/.11/.12 PARTIAL: на a8b57ca7 собраны реальный App и App.Checks под Windows из Linux (0 ошибок). Исправлены 10 ошибок компиляции тестов Core в двух S‑1 файлах и один неверный ожидаемый тип исключения (`fields`); 125/125 выборочных Core-тестов PASS. Продуктовый код, SQL, WPF-прогон и выпуск не затронуты. [Сборка и тесты](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.01/.03/.05 PARTIAL: выделен адресный `--grid-unification-check` для существующих WPF-проверок ввода/выделения/поиска без полного набора. Изолированная проверка маршрута с заглушками 6/6 PASS; Windows/SQL не запускались. Program.cs +6 строк, сценарии в отдельном классе. [Команда и границы](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.05/.11 PARTIAL: общий слот фонового чтения не перехватывает более новый запрос или отмену, инициированные синхронным callback отмены; superseded token отменён до возврата. Два случая FAIL до исправления, 15/15 адресных xUnit PASS после. WPF/SQL и релиз не запускались. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.05 PARTIAL: КП, Материалы и Сводная сохраняют ручную свёртку при эквивалентном поиске; общий GridSearchQuery определяет эквивалентность. Четыре новых случая воспроизвели сброс до исправления, 26/26 адресных xUnit PASS после. WPF/SQL и релиз не запускались. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.02 PARTIAL: при неправильной форме, кавычках или превышении лимита Excel TSV отклоняется целиком, без выдачи уже разобранных строк. Четыре новых случая воспроизвели дефект до правки; после 21/21 адресных xUnit PASS в Linux. Структурный импорт КП, write routes, SQL, Windows и релиз не менялись. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — S-1.05 PARTIAL: черновой бюджет владельца вынесен в машинную форму `budgets.json` — обычная ячейка ≤11 provider-команд (цель ≤9), atomic32 ≤6+COMMIT, p95 ≤100 мс/без пауз >250 мс, paired network снижение ≥20 %, ресурсы ≥20 % managed/≥50 % bulk commands, 0 ложных конфликтов и peer-commit; workload 100/2500/10000/UI25000, ≥30 операций и 3 повторения. 11 shape checks PASS; SQL/UI/waits/allocations не измерялись. 42 PARTIAL/12 NOT STARTED. [Критерии](docs/S1_SPEED_BUDGETS_20261213.md).

13.12.2026 — S-1.33/.40 PARTIAL: contract-wide source projection вместо per-system position SELECT, общие128-row batches пересекают системы с exact parent mapping; foreign-system parent вызывает полный rollback.17/17 legacy SQL,184/184 unit PASS;259 positions measured18 commands+1 COMMIT/~2.1MB allocations.41 PARTIAL/13 NOT STARTED; total materialized heap/large resource tests и scoped lifecycle открыты. [Доказательства](docs/S1_CONTRACT_POSITION_PROJECTION_20261213.md).

13.12.2026 — S-1.33 начата PARTIAL, .29/.30/.38/.40: общий SqlPositionCopy для сметы и раздела;128-row batches, exact OUTPUT parent mapping внутри/между пакетами, m² remap, raw SQL fields и отказ malformed hierarchy.17/17 legacy SQL,95/95 procurement SQL,184/184 unit PASS; contract258 measured19 commands+1 COMMIT (3 position batches вместо258 calls по source).41 PARTIAL/13 NOT STARTED; scoped lifecycle/own Undo/WPF открыты. [Доказательства](docs/S1_SHARED_POSITION_COPY_20261213.md).

13.12.2026 — S-1.22 начата PARTIAL: concrete additive schema/protocol-v2 plan и rollback без потери подтверждённых data/receipts; schema28/31/32 отделены от S-1 admission,6 конечных частей. Никаких DDL/существующих БД/релиза: installer и actual rollback rehearsal ещё открыты.40 PARTIAL/14 NOT STARTED/0 CODE READY/0 DONE. [План](docs/S1_SCHEMA_ROLLBACK_PLAN_20261213.md).

13.12.2026 — S-1.02/.03 PARTIAL: именованная карта входов/зависимостей/Undo/readback/проверок закупок, выдачи и структуры .27–.30. Исправлены владельцы DeleteMovement и DragSectionCore; snapshot706/179 (288 W/22 WR/396 U),12/12 coverage checks PASS. Остальные9 семейств, полный field-level graph и WPF/scoped migration открыты.39 PARTIAL/15 NOT STARTED; новых SQL запусков нет. [Карта](docs/S1_PROCUREMENT_STRUCTURE_COVERAGE_20261213.md).

13.12.2026 — S-1.34 PARTIAL: исправлены потеря raw float точности при импорте другого поля и INSERT без обязательных responsible/buy_name; preview/параметры заявок/счетов согласованы на128 символов.95/95 procurement SQL +33/33 unit PASS; binary price checks и fixture без defaults, measured10 commands+1 COMMIT.39 PARTIAL/15 NOT STARTED; scoped migration/own import Undo открыты. [Доказательства](docs/S1_SHEET_EXACT_STORAGE_20261213.md).

13.12.2026 — S-1.15/.39/.46 PARTIAL: actual FIFO и Reconcile одновременно с живым SQL worker после DML; DMV подтверждает wait на exclusive operation lock. Late COMMIT возвращает exact receipt, rollback приводит к fence; второй input остаётся неотправленным.194/194 combined SQL PASS; retained/stopped.39 PARTIAL/15 NOT STARTED; physical post-COMMIT ACK loss, deadlock/restart/WPF открыты. [Доказательства](docs/S1_LATE_OUTCOME_QUEUE_20261213.md).

13.12.2026 — S-1.27/.28/.34/.37/.38/.40 PARTIAL: закупочный Sheet257 import пакетирован, supplier lookup/create внутри ordered SQL; общий NOCOUNT-independent exact DML-count batch для импорта/SetProc/движений.91/91 procurement SQL,16/16 legacy SQL,31/31 unit PASS; measured10 commands+1 COMMIT,5 write batches вместо514 отдельных row/audit вызовов по прежнему source. Late error полностью откатывает supplier/data/audit/rev.39 PARTIAL/15 NOT STARTED; scoped migration/own import Undo/WPF/SLA открыты. [Доказательства](docs/S1_SHEET_BATCH_20261213.md).

13.12.2026 — S-1.46 PARTIAL: реальный разрыв собственного SQL connection после DML до COMMIT + SqlClient timeout -2 через actual FIFO. Неотправленный ввод сохранён, rollback data/audit проверен, journal fence блокирует поздний replay; новый operation ID сохраняется один раз.192/192 combined SQL PASS; retained/stopped.39 PARTIAL/15 NOT STARTED без изменения; WPF и потеря ACK уже выполненного COMMIT в реальной сети открыты. [Доказательства](docs/S1_TRANSPORT_FAILURE_QUEUE_20261213.md).

13.12.2026 — S-1.03 начата PARTIAL: проверены наработки GLM, реестр707/179 воспроизведён, все строки назначены;290 W/22 WR/395 U (без ложного read-only). Генератор защищён от неизвестных owners, дублей и stale evidence;11/11 Python +19/19 inventory checks PASS. Полная матрица Undo/readback/test пока только .23; WPF/scoped migration открыты.39 PARTIAL/15 NOT STARTED/0 CODE READY/0 DONE. [Доказательства](docs/S1_COVERAGE_MATRIX_20261213.md).

13.12.2026 — S-1 возобновлён. S-1.46 started PARTIAL; .15/.39/.44 PARTIAL: потеря ACK реального COMMIT в actual scoped FIFO останавливает burst, 7 последующих input не отправлены с точной identity, обычный reload resume запрещён; exact journal reconciliation доказывает COMMIT без повтора, новый контекст очереди сохраняет повторный input и own Undo, чужая цена строки сохранена; незафиксированная операция fenced, поздняя исходная попытка без DML.190/190 combined SQL PASS (187 прежних +3). Инъекция только на seam executor/delegate: физическая потеря сети, deadlock, поздний COMMIT, reconnect и WPF открыты.38 PARTIAL/16 NOT STARTED/0 DONE. [Доказательства](docs/S1_UNKNOWN_COMMIT_QUEUE_20261213.md).

13.12.2026 — ПАУЗА по указанию владельца для сжатия чата. S-1.44 PARTIAL:100 mixed commands в actual FIFO/SQL,1 conflict/1 unsent overlap/98 independent ACK; точные inputs/order/SQL, readback/fresh burst и own Undo через тот же worker.187/187 combined SQL PASS;37 PARTIAL/17 NOT STARTED. Новых проверок не запускать до возобновления. [Точка продолжения](docs/S1_HUNDRED_QUEUE_CHECKPOINT_20261213.md).

13.12.2026 — S-1.42/.43 PARTIAL: два отдельных dotnet процесса, peer COMMIT до release parent для разных смет/строк/независимых полей; same-cell frozen original даёт точный конфликт без потери SQL.185/185 combined SQL PASS. Это backend, не две WPF-сессии/сеть. 36 PARTIAL/18 NOT STARTED. [Доказательства](docs/S1_SEPARATE_PROCESS_20261213.md).

13.12.2026 — S-1.28/.29/.38/.40 review:81/81 procurement/shipment SQL checks PASS на новой retained LocalDB;2500 movements,257-row issue/add/remove/fix/unfix и extra delete, late blockers/rollback/author identity. Устаревший отдельный fixture заменён общей PilotSchema, production guard не ослаблен; shared scenario остаётся одним. Non-owned endpoint rejected before SQL. 34 PARTIAL/20 NOT STARTED; WPF/scoped migration и SLA открыты. [Доказательства](docs/S1_PROCUREMENT_BATCH_REVIEW_20261213.md).

13.12.2026 — S-1.29/.30/.31/.32/.38/.40 review: найден и исправлен NOCOUNT regression — batched delete ошибочно откатывался на audit и meta.rev; общий single-DML @@ROWCOUNT helper сохраняет точную проверку полноты. Retained legacy subset15/15 SQL PASS (включая KS257+charges/system-copy129), targeted314/314 и source223/223 PASS (пересекаются, не суммировать). Только fresh owned LocalDB, базы сохранены/остановлены. 34 PARTIAL/20 NOT STARTED без изменения; WPF/scoped migration открыты. [Доказательства](docs/S1_LEGACY_DML_COUNT_REVIEW_20261213.md).

13.12.2026 — S-1 review свежего main42b200a9: исправлены missing Domain import в procurement writer и compile blockers новых unit tests (typed params targets, xUnit set overloads/async assertions). Адресный Core314/314 и retained candidate protocol181/181 SQL PASS. Это не приёмка всех297 commits: legacy stage/KS/procurement batch, WPF и сеть проверяются отдельно. 34 PARTIAL/20 NOT STARTED без изменения. [Доказательства](docs/S1_RESUME_REVIEW_20261213.md).

13.12.2026 — S-1.32/.38/.40 PARTIAL: ordinary KS-2 quantity batch proves no stored formula/extras, checks all original line IDs/remaining quantities before DML, <=250 rows per typed DML command, one final positional SMR refresh; FIFO formula/extra route remains and reads evidence in 1 instead of 3 commands plus combined price/qty projection. KS-3 document/object scope lookup 2->1, contract-scoped extra metadata removes generated IN text. Owned 257-row Pilot checks prepared, not run; legacy global revision/full receipts and scoped migration open. 34 PARTIAL/20 NOT STARTED. [Подробности](docs/S1_KS_QUANTITY_BATCH_20261213.md).

13.12.2026 — S-1.31/.38/.40 PARTIAL: grouped stage monetary refresh <=250 stages shares parent metadata and one materials scan, common grouped decimal/form-rounding reader; parent percent contributions grouped, system totals streamed, system amount writes <=500 reused by manual/proportional route; existing components read qty/formulas in one command and update <=128 exact linked pairs. Unit + owned 129-component/money regression prepared, not run; legacy global revision and full mutation receipts remain, scoped stage migration/measurements open. 33 PARTIAL/21 NOT STARTED. [Подробности](docs/S1_STAGE_MONEY_CHILDREN_20261213.md).

13.12.2026 — S-1.31/.38/.40 PARTIAL: shared batched stage distribution query (N stage allocation reads ->1, same caller transaction), stage/source ID and qty map for put/clear and <=500 selected IDs/chunk, rest qty read folded into existing-row read, exact retained rest field pairs <=250 per command, shared stage batch audit <=250, selected no-op receipt reuses fenced snapshot. Financial formulas and signed/issued dependency guards unchanged. Two unit cases +257-row owned Pilot regression prepared, not run; global revision and full legacy mutation receipts remain, scoped stage migration/measurements open. 33 PARTIAL/21 NOT STARTED. [Подробности](docs/S1_STAGE_BATCH_20261213.md).

13.12.2026 — S-1.29/.30/.34/.38/.40 PARTIAL: shared structural position ordering <=750 IDs/1500 typed parameters per fill; indent per-row updates replaced by set-based order update, dependency checks fused, clipboard repack and gap combined for Excel/copy/replacement, temp cleanup inside count-returning batch; whole-section deletion 7 DML commands ->1 with exact row/system closure counts; five explicit no-DML rename/move/drag branches reuse the fenced before-image as after-image. Extended three owned Pilot scenarios, not run. Legacy meta.rev/whole-scope guards remain, scoped general structural migration, WPF and measurements open. 32 PARTIAL/22 NOT STARTED. [Подробности](docs/S1_STRUCTURAL_ORDER_20261213.md).

13.12.2026 — S-1.29/.30/.36/.40 PARTIAL: narrow exact scoped rename for one unsigned unlinked schema28 KP section, two result sets in one original/recheck command, typed binary name CAS + audit + exact receipt, own inverse, reserved admission, no meta.rev or full document snapshot on this candidate route; structural notification requires resync. Legacy bulk-delete replaces 1+2N hierarchy commands and materialized names/rows with one locked existence check. Four protocol Pilot scenarios and one legacy corruption regression prepared, not run; general structural writes, WPF, admission and measurements open. 31 PARTIAL/23 NOT STARTED. [Подробности](docs/S1_SECTION_RENAME_20261213.md).

13.12.2026 — S-1.19/.20/.26/.40 PARTIAL: existing system SMR transfer uses shared exact source/original SQL batch, set-based <=256 updates, CAS/OUTPUT validation and no unused second receipt; scoped atomic transfer candidate includes selected system amounts and contract mode, separate admission, same-document dependency scope, exact source and own receipt inverse, common scoped mode/audit DML. Financial system/mode notifications require coherent rebootstrap. 6 theory cases +1 fact +6 protocol Pilot scenarios +1 late-chunk rollback case prepared, not run; direct per-system editing, incremental system totals, WPF and measured physical lock performance open. Latest canonical count includes concurrent structural work: 30 PARTIAL/24 NOT STARTED/0 CODE READY/0 DONE (54 unique IDs). [Подробности](docs/S1_SMR_SYSTEM_TRANSFER_20261213.md).

13.12.2026 — S-1.29/.30 started PARTIAL; .38/.40 updated: structural copy batches <=128 explicit inserts with exact source/new-ID OUTPUT, shared set-based section renumber; deletion dependency DML/renumber one command (previously seven), shared position audit <=250 targets for delete/drag. Old revision, full structural baselines and receipts retained; scoped migration open. Existing owned Pilot fixtures extended with 129 roots +129 children and 257 deletes/linked-stage refusal; source assertions updated. No build/SQL/WPF execution or performance measurement. 30 PARTIAL/24 NOT STARTED. [Подробности](docs/S1_STRUCTURAL_BATCH_20261213.md).

13.12.2026 — S-1.26/.38/.40 PARTIAL: legacy SMR mass markup uses one set-based update and one unsigned-act discovery per <=500 changed rows; system transfer already batched by concurrent main commits (shared exact CAS, <=256 systems, one command with two read results), now covered by the extended Pilot scenario; internal-price eligibility and update share a command; expense deletion and per-ID audit share a command per <=400. Legacy meta.rev/transaction/receipt unchanged. Extended existing 501-position and rounding Pilot cases with 403 systems, 401 expenses, late rollback and only-empty/no-op. Source checks only; build/Pilot/WPF/measurements not run. 28 PARTIAL/26 NOT STARTED/0 CODE READY/0 DONE. [Подробности](docs/S1_SMR_LEGACY_BATCH_20261213.md).

13.12.2026 — S-1.26/.40 PARTIAL: scoped SAFE SMR identity and three evidence results share one provider command instead of two; original narrow KP SQL/decoder shared with articles, no guard/legacy arithmetic changes. Added 1 Pilot scenario (missing document + Snapshot-only capture), strengthened signed no-op Undo refusal. Source checks only; build/Pilot/WPF/measurements not run. 28 PARTIAL/26 NOT STARTED/0 CODE READY/0 DONE. [Подробности](docs/S1_SMR_MODE_SAFE_20261213.md).

13.12.2026 — S-1.19/.20/.26/.40 PARTIAL: legacy SAFE SMR evidence six SQL commands -> one three-result batch, reuse object ID; new scoped exact original + SAFE sum/pos writer uses contract State/Structure/Membership scopes and canonical money proof, no meta.rev, receipt-based own inverse, separate reserved admission. Bounded root/formula evidence; mode notification requires full financial resync. 4 theory cases +1 fact +5 Pilot scenarios prepared, not run; system SMR, percent/systems transitions, structural/linked documents, WPF and measured lock performance remain open. 28 PARTIAL/26 NOT STARTED/0 CODE READY/0 DONE. [Подробности](docs/S1_SMR_MODE_SAFE_20261213.md).

13.12.2026 — S-1.19/.20/.26/.40 PARTIAL: four direct client monetary inputs share existing exact article writer, separate reserved client/history kinds, signed and SMR mode guards, atomic receipt/inverse, shared legacy validation. Explicit client feed masks and exact client-term repricing from confirmed raw contributions without root/numeric reads for eligible article-only window; canonical fallback. 8 theory cases +2 facts +4 Pilot scenarios prepared (SMR-specific case conditional), not run. Mode switch, system SMR, linked/stage/structural operations, later schema, WPF and measurements remain open. 28 PARTIAL/26 NOT STARTED/0 CODE READY/0 DONE. [Подробности](docs/S1_CLIENT_ARTICLES_20261213.md).

13.12.2026 — S-1.19/.20/.25/.26/.40 PARTIAL: exact incremental client totals, bounded immutable numeric evidence for 2500 roots captured within existing canonical numeric SQL batch, raw accumulators reused; up to256 changed roots with work_price readback in existing SELECT, sparse contribution delta + canonical FinishContract, no extra full numeric query when proof holds; ordered full numeric fallback rebuilds basis. Unexpected fields resync, owner/pending guards preserved. 8 theory cases +2 facts +1 new Pilot scenario and strengthened existing checks prepared, not run; actual SQL/WPF performance, direct metadata/linked/structural writes and production admission open. 28 PARTIAL/26 NOT STARTED/0 CODE READY/0 DONE. [Подробности](docs/S1_CLIENT_TOTALS_DELTA_20261213.md).

13.12.2026 — S-1.19/.20/.25/.26/.40 PARTIAL: opt-in client quantity/sale/work price refresh with exact root effects and canonical scoped numeric Totals batch in one Snapshot (no full textual Summary); four SMR modes, VAT/discount projection, whole-row pending guard, formula-only financial reuse. 3 xUnit facts +8 theory cases +3 Pilot scenarios prepared, not run; full numeric scan, direct client amount/mode writers, later-schema admission, WPF and measured performance open. 28 PARTIAL/26 NOT STARTED/0 CODE READY/0 DONE. [Подробности](docs/S1_FINANCIAL_CLIENT_AMOUNTS_20261213.md).

13.12.2026 — S-1.19/.20/.25/.26/.27/.40 PARTIAL: exact financial procurement ID map captured in existing root SELECT (legacy shape unchanged); fact/supplier coalesced with planning updates, exact ID/absence verified, whole-row pending protection, canonical zero/NULL and unchanged customer totals. 3 xUnit +5 Pilot scenarios prepared, not run; component/outside-KP/foreign procurement, client amounts/quantity/SMR dependencies and WPF open. 28 PARTIAL/26 NOT STARTED/0 CODE READY/0 DONE. [Подробности](docs/S1_FINANCIAL_PROCUREMENT_ROWS_20261213.md).

13.12.2026 — S-1.19/.20/.24/.25/.26/.40 PARTIAL: complete-window financial planning-root delta opt-in up to2500 roots / 256 changed roots, exact purchase_price/formula key and work_cost/work_sell, same owner gate with whole-row pending guard, shared row index/buffer and exact missing-cost delta, canonical cost projection; customer totals unchanged. 4 xUnit +3 Pilot scenarios prepared, not run; qty/client totals, procurement, foreign membership proof, WPF and measurements open. [Подробности](docs/S1_FINANCIAL_PLANNING_ROWS_20261213.md).

13.12.2026 — S-1.17/.19/.20/.24/.25/.26/.40 PARTIAL: previous selected financial rows and exact extra delta, coherent article financial snapshot and complete journal window up to1024 operations/16MiB; no partial publish; 28 PARTIAL/26 NOT STARTED/0 CODE READY/0 DONE (54 unique children). [Financial rows](docs/S1_FINANCIAL_ROW_DELTA_20261213.md), [complete snapshot/window](docs/S1_FINANCIAL_ARTICLE_SNAPSHOT_20261213.md). Tests prepared, not run.

13.12.2026 — S-1.26 started PARTIAL; .08/.14/.15/.16/.17/.19/.20/.38/.40 updated: exact five internal Totals articles, single/atomic1–5, one guarded UPDATE/audit/receipt/COMMIT, independent field scopes, own inverse and existing FIFO; coherent narrow article feed with pending guard and selective merge. 4 xUnit +6 Pilot cases prepared not run; customer sums, dependent financial totals, SMR modes, stages/discount, WPF and measurements open. 28 PARTIAL/26 NOT STARTED/0 CODE READY/0 DONE. [Подробности](docs/S1_TOTALS_ARTICLES_20261213.md).

13.12.2026 — S-1.09/.17/.38/.40 PARTIAL: resource-only lock binder (2N+1 → N+1 typed parameters, unchanged lock order/modes), strict completion, exact-sized v1 journal receipt/notification arrays without full intermediate copy. 4 xUnit cases prepared not run; plan/CPU/GC/SQL measurements open. [Подробности](docs/S1_LOCK_RECEIPT_RESOURCE_20261213.md).

13.12.2026 — S-1.28 started PARTIAL; .08/.14/.15/.16/.17/.21/.23/.27/.37/.38/.39/.40 updated: explicit mixed existing-cell group max32 logical cells, one contract/epoch/transaction/outer receipt/Undo, constituent admission, late rollback and conservative existing FIFO recovery. 6 xUnit +10 Pilot cases prepared not run; linked/grouped/movement effects, UI and real acceptance open. 27 PARTIAL/27 NOT STARTED/0 CODE READY/0 DONE. [Подробности](docs/S1_MIXED_CELL_BATCH_20261213.md).

13.12.2026 — S-1.18/.19/.20/.23/.24/.27/.40 PARTIAL: explicit narrow 2500-row position/procurement bootstrap, one Snapshot/cursor and cumulative text budget; shared uniform SQL mask, cached immutable pending snapshots, exact map validation. 6 xUnit +3 Pilot cases prepared not run; 2500-row SQL/WPF timings, linked financial projections and activation open. 26 PARTIAL/28 NOT STARTED/0 CODE READY/0 DONE. [Подробности](docs/S1_LARGE_PROJECTION_20261213.md).

13.12.2026 — S-1.18/.19/.20/.23/.40 PARTIAL: coherent bounded position bootstrap (note + six numeric fields), common Snapshot worker, stable typed masks/shared contract parameter and cooperative cancellation through read stages. 6 xUnit +3 Pilot cases prepared not run; provider interruption, WPF, DDL, full projection and actual timings open. 26 PARTIAL/28 NOT STARTED/0 CODE READY/0 DONE. [Подробности](docs/S1_POSITION_BOOTSTRAP_SQL_SHAPE_20261213.md).

13.12.2026 — S-1.14/.16/.19/.20/.24/.27/.38/.40 PARTIAL: existing supplier/stage/source via shared procurement engine, narrow seven-field procurement feed and coherent bounded bootstrap. 12 xUnit +4 Pilot cases prepared not run; creation/deletion, linked/grouped financial projection, WPF/DDL/release open. 26 PARTIAL/28 NOT STARTED/0 CODE READY/0 DONE. [Подробности](docs/S1_PROCUREMENT_SUPPLIER_FEED_20261213.md).

13.12.2026 — S-1.27 started PARTIAL; .14/.16/.24/.38/.40 updated: existing procurement cost_price/note/order_ref/invoice_ref/due_date single/atomic32 through common scoped protocol, derived order stage, own inverse and exact date/NULL. 13 xUnit +8 Pilot cases prepared not run; supplier/create/delete, linked/movement scopes, procurement feed/WPF, DDL/release open. 26 PARTIAL/28 NOT STARTED/0 CODE READY/0 DONE. [Подробности](docs/S1_PROCUREMENT_FIELDS_20261213.md).

13.12.2026 — S-1.24 started PARTIAL; .14/.16/.25/.37/.38/.40 updated: shared real cost-group key, exact full unfiltered membership/epoch guard, work markup candidate with frozen cost+sell and own inverse. 4 xUnit +4 Pilot scenarios prepared, not run; filtered/linked/procurement/WPF/DDL/release open. 25 PARTIAL/29 NOT STARTED/0 CODE READY/0 DONE. [Подробности](docs/S1_COST_GROUP_MARKUP_20261213.md).

13.12.2026 — S-1.25 started PARTIAL; .14/.16/.19/.20/.38/.40 updated: direct work_cost/work_sell scalar in shared numeric engine, own receipt/inverse, signed cost exception, no formula lock/LOB payload, mixed targeted readback. 3 xUnit +5 Pilot scenarios prepared, not run; grouped/linked effects, WPF, DDL/release unchanged. 24 PARTIAL/30 NOT STARTED/0 CODE READY/0 DONE. [Подробности](docs/S1_SUMMARY_PLANNING_20261213.md).

13.12.2026 — S-1.14/.16/.19/.20/.23/.37/.38/.40 PARTIAL: shared logical numeric writer for qty/price/purchase_price/work_price, coalesced one-query mixed projection, independent logical FIFO after confirmed isolated rollback, 6 xUnit +8 Pilot scenarios prepared not run. Narrow schema28 plain KP only; linked effects/WPF/DDL/release unchanged. 23 PARTIAL/31 NOT STARTED/0 CODE READY/0 DONE. [Подробности](docs/S1_NUMERIC_FIELDS_20261213.md).

13.12.2026 — S-1.14/.16/.19/.23/.38/.40 PARTIAL: logical formula_purchase_price key + SQL-native price, shared physical CAS/lock, single/atomic32 and logical own inverse preserving foreign map keys, bounded physical JSON and existing notification projection. 15 xUnit +7 Pilot cases prepared, not run; WPF/DDL/release unchanged. 23 PARTIAL/31 NOT STARTED/0 CODE READY/0 DONE. [Подробности](docs/S1_FORMULA_KEYS_20261213.md).

13.12.2026 — S-1.14/.16/.19/.20/.23/.37/.38/.40 PARTIAL: shared plain-position original reader, scoped purchase price + exact formulas single/atomic32/own inverse, existing FIFO mixed fields, mixed targeted readback and pending field protection. 17 xUnit +12 Pilot cases prepared, not run; no WPF/DDL/release. 23 PARTIAL/31 NOT STARTED/0 CODE READY/0 DONE. [Подробности](docs/S1_PURCHASE_PRICE_20261213.md).

13.12.2026 — S-1.08/.14/.15/.23/.37/.38/.40 PARTIAL: existing FIFO scoped mode, bounded encoded payload/admission, exact recovery receipts, batched epoch/journal preparation, set-based note UPDATE/audit, numeric legacy constraints audit. 6 xUnit + 2 Pilot scenarios prepared, not run; WPF/DDL/release unchanged. 23 PARTIAL/31 NOT STARTED/0 DONE. [Подробности](docs/S1_SCOPED_FIFO_SQL_20261213.md).

13.12.2026 — S-1.08/.14/.15/.16/.40 PARTIAL: prepared executor, no duplicate reconciliation lookup, candidate scoped burst policy using real FIFO tickets, compact exact receipt/Undo and weak verified-intent cache. 7 xUnit cases (incl. theory variants) + 2 Pilot scenarios prepared, not run; no WPF queue switch/DDL/release. 23 PARTIAL/31 NOT STARTED/0 DONE. [Подробности](docs/S1_FIFO_RECEIPT_20261213.md).

13.12.2026 — S-1.19/.20/.40 PARTIAL: set-based original query, scoped deduplicated note refresh до256 targets, immutable view/pending input, owner ticket и bounded physical worker, guarded background read. 6 xUnit + 2 Pilot scenarios подготовлены, не запускались; WPF/SQL command cancellation/замеры открыты. 21 PARTIAL/33 NOT STARTED/0 DONE. [Подробности](docs/S1_SCOPED_REFRESH_20261213.md).

13.12.2026 — S-1.08/.17/.18/.40 PARTIAL: потоковый bounded fingerprint без полного буфера, chunked exact UTF-16, ограничение input enumeration, allocation-free scope merge, idle feed short-circuit и versioned partial cursor checkpoint. 6 xUnit + расширение Pilot case подготовлены, не запускались; .NET/SQL/WPF недоступны. Runtime writers/DDL не менялись, 20 PARTIAL/34 NOT STARTED/0 DONE. [Доказательства и остаток](docs/S1_RESOURCE_CHECKPOINT_20261213.md).

13.12.2026 — по указанию владельца **S-1** — новое короткое название SQL-CONCUR-01 (отказ от глобальной блокировки через meta.rev и оптимизация SQL). [Единый TODO](docs/SQL_CONCURRENCY_TODO_20261213.md); существующие ID подзадач, статусы и счётчики сохранены. Только документация, код/SQL/релиз не менялись.

13.12.2026 — SQL-CONCUR-01.17/.18 PARTIAL: real journal CT feed, compact atomic notifications, bounded same-COMMIT pages и Snapshot bootstrap; CT/guard reset останавливает новые writes, durable reconciliation сохранён. 14/14 targeted xUnit,68/68 combined SQL PASS. 34 NOT STARTED/20 PARTIAL/0 DONE. По указанию владельца после push — ПАУЗА; WPF/остальные writers ещё не переключены. [Доказательства и остаток](docs/SQL_CONCURRENCY_FEED_20261213.md).

13.12.2026 — SQL-CONCUR-01.16 PARTIAL: по уточнению владельца текущий исполнитель продолжает архитектуру и код. Общий own-receipt inverse и exact note Undo/Redo через общий writer;7/7 xUnit,59/59 SQL PASS. Atomic32 восстанавливает NULL/whitespace, сохраняет foreign price, same-cell/подпись отвергаются без частичного Undo. UI/FIFO ещё открыты. 36 NOT STARTED/18 PARTIAL/0 DONE. [Доказательства](docs/SQL_CONCURRENCY_UNDO_20261213.md).

13.12.2026 — SQL-CONCUR-01: по уточнению владельца дальнейшее проектирование архитектуры/Undo/FIFO приостановлено для передачи ревизии GPT6.2. Проверенная база b36f9098; непроверенный Undo prototype сохранён только в локальных artifacts, исходники восстановлены к проверенному коммиту. Счётчики37 NOT STARTED/17 PARTIAL/0 DONE. [Точка передачи и открытые решения](docs/SQL_CONCURRENCY_ARCHITECTURE_HANDOFF_20261213.md).

13.12.2026 — SQL-CONCUR-01.37–.40 PARTIAL: общий single/batch note engine, явно атомарная группа до32 строк, bounded original-load/DML/audit batches. 54/54 SQL PASS;32 changes —6 commands/1 COMMIT вместо192/32 отдельными saves, original32 —2/1. Conflict/сбой откатывают всю группу; независимый peer одной сметы проходит. WPF paste/Undo/остальные writers ещё открыты. 37 NOT STARTED/17 PARTIAL/0 DONE. [Доказательства](docs/SQL_CONCURRENCY_BATCH_20261213.md).

13.12.2026 — SQL-CONCUR-01: locks/journal/admission объединены в общий SQL batch с обязательным дочитыванием результата. 45/45 SQL PASS; provider trace реального note save 9→7 commands +1 COMMIT, original-load 2+1. Это сокращение служебных обращений, не UI latency/многокомандная паста. Счётчики 41 NOT STARTED/13 PARTIAL/0 DONE без изменения. [Доказательства](docs/SQL_CONCURRENCY_ADMISSION_20261213.md#пакет-служебной-подготовки--13122026).

13.12.2026 — SQL-CONCUR-01.10/.11/.19/.23 PARTIAL: первый реальный position_note adapter, frozen original, precise dependencies/actual receipt и structured conflict; чужая цена сохранена, peer другой строки завершает COMMIT до освобождения scopes. 43/43 combined SQL PASS. Ограничение schema28/plain unlinked КП; WPF и остальные поля не переключены. 41 NOT STARTED/13 PARTIAL/0 DONE. [Доказательства](docs/SQL_CONCURRENCY_NOTE_20261213.md).

13.12.2026 — SQL-CONCUR-01.21 PARTIAL: общий executor/Reconcile и candidate epoch/adapter/SQL guards. 35/35 targeted xUnit, 31/31 SQL probe PASS; независимый peer завершает запись до отпускания scopes первой, legacy SaveCell отвергнут. Это ещё не реальные WPF/domain adapters всей программы. 45 NOT STARTED/9 PARTIAL/0 DONE. [Допуск и границы доказательства](docs/SQL_CONCURRENCY_ADMISSION_20261213.md).

13.12.2026 — SQL-CONCUR-01.13/.15 PARTIAL: shared binary codec, session/request identity, exact actual receipt, transactional journal/terminal fence; 29/29 targeted xUnit и 20/20 combined SQL probes PASS. Потеря ACK имитирована, физический сетевой COMMIT/UI FIFO не приняты. Продуктовые writers ещё не переключены. 46 NOT STARTED/8 PARTIAL/0 DONE. [Доказательства и остаток](docs/SQL_CONCURRENCY_RECEIPTS_20261213.md).

13.12.2026 — SQL-CONCUR-01.07/.09 PARTIAL: общие immutable intent/scalars/targets и ordered scope plan + single-batch SQL lock executor. 18/18 targeted xUnit и 12/12 SQL probes через Core PASS; writers приложения ещё не переключены, финансовые правила/FIFO/meta.rev прежние. 48 NOT STARTED/6 PARTIAL/0 DONE. [Компоненты и остаток](docs/SQL_CONCURRENCY_PROTOCOL_20261213.md).

13.12.2026 — SQL-CONCUR-01.06 PARTIAL: 11/11 SQL primitive probes PASS на новом retained LocalDB: совместимые scopes разных строк/полей, конфликтующие field/structure scopes, late COMMIT/rollback/cursor, фактическая квитанция и exact text CAS. Это не готовый writer; продукт/старый протокол не переключены. 50 NOT STARTED/4 PARTIAL/0 DONE. [Проект и доказательства](docs/SQL_CONCURRENCY_PROTOCOL_20261213.md).

13.12.2026 — SQL-CONCUR-01.04 PARTIAL: retained LocalDB, 2×2500 строк, 5 SQL-сценариев PASS (включая разные поля одной строки/конфликт одной ячейки). На операцию baseline 3 команды + COMMIT, SaveCell 8 + COMMIT; уточнены зависимости м²/КС/этапов. Отдельная сборка Pilot PASS; WPF/сеть/waits и ускорение не проверены. Экземпляры остановлены, БД сохранены. 51 NOT STARTED/3 PARTIAL/0 DONE. [Замер](docs/SQL_CONCURRENCY_BASELINE_20261213.md).

13.12.2026 — SQL-CONCUR-01 IN PROGRESS: .01/.02 PARTIAL, 52 NOT STARTED/2 PARTIAL/0 DONE. Добавлен read-only Roslyn inventory: 751 C#-файл, 661 SQL-кандидат в 156 файлах, 10 script candidates; 19/19 адресных checks PASS, повторный JSON идентичен. Вручную разобрана цепочка SaveCell/базовый снимок/квитанция/FIFO; wrappers, внешние клиенты и полный охват открыты. Продуктовый writer/БД не менялись, SQL/WPF и ускорение не проверялись. [Результат и остаток](docs/SQL_CONCURRENCY_INVENTORY_20261213.md).

13.12.2026 — SQL-CONCUR-01 P0 NOT STARTED: по указанию владельца создан самостоятельный TODO вне Ф61 — 54 конечные подзадачи с зависимостями и критериями закрытия. Цель: независимые правки даже внутри одной сметы без общего замка, меньше SQL-обращений и задержек; реализация проверяемыми частями. Планирование не означает реализацию; Ф61 и четыре основные таблицы/счётчики не менялись. [План](docs/SQL_CONCURRENCY_TODO_20261213.md).

13.12.2026 — PERF-015 → DONE (+1), PERF-016 → PARTIAL. Смета: живое главное окно на одноразовой `GmcSmetaPilot_E2E_*`, 2500 строк. Первая правка через редактор ячейки: 19 команд, 0 на UI-потоке, точный Undo/Redo (сверка всех полей), чужая правка сохранена; снимок Undo на 2500 строк — 150 мс. Серия: порядок сохранён, чтения итогов на каждую правку нет (10 команд против 19), закрытие во время записи отложено, все 400 правок сохранены. Не принято: записи серии не объединяются — отдельное открытие соединения и транзакция на правку, 2500 правок ≈ 6 мин при замере, ≈ 2,4 мин на отправленном дереве 8b7c4ee3 после оптимизаций очереди другим агентом; паста буфером не проверялась. E2E 5/5, xUnit 123/124 (1 падение — чужой тест ProcurementShipmentFinalTargetSourceTests, падает и на чистом origin/main). [приёмка](docs/PERF_015_016_ESTIMATE_WRITE_LIVE_ACCEPTANCE_20261213.md).

13.12.2026 — GRID-UNIFY-01.03/.04/.12 PARTIAL: common RestoreResolvedCells validates requested distinct row refs once per rectangle and retains exact membership, visible-column and owner checks before each mutation. Materials no longer constructs full visible result hash set just for restore. Single-cell retarget now fenced across Unselect/CurrentCell events. WPF/source regression exercises first accepted cell then retired owner. Build/tests not run; SQL/FIFO/Undo unchanged, 12 PARTIAL/0 DONE.

13.12.2026 — GRID-UNIFY-01.04/.05/.06/.10/.12 PARTIAL: native third-click sort reset now has weak per-grid generation fence, visible/source/column and post-refresh ownership checks. Summary sliced fit shares pending editor guard, defers until actual layout after edit, no timers; retained measurement cache, profile/DPI and width rules. Stages local search shares blocked predicate rather than dropping a pending query at active edit. Updated stale stage source checks. Tests/build/WPF not run; SQL/FIFO/Undo unchanged; 12 PARTIAL/0 DONE.

13.12.2026 — GRID-UNIFY-01.06/.07/.12 PARTIAL: GridGroupExpansion shares stable-key collapse/expand in procurement and shipments; string domain identities vs composite contract/system remain separate. Nest-safe restore depth suppresses programmatic/routed events during recycled container binding, preserves default expanded and explicit user changes. No SQL, sort or filter rule changes. Pure/source tests prepared, not run; 12 PARTIAL/0 DONE.

13.12.2026 — GRID-UNIFY-01.04/.09/.10/.12 PARTIAL: общий GridViewportOffsets.FindScrollViewer для КП, Сводной и Итогов, стандартный template part + fallback исключает nested grid/row/cell. Итоги отсоединяют DependencyPropertyDescriptor handler на Unloaded/смене viewer, повторный Loaded не накапливает подписки. Сохранены 11 DIP scrollbar reserve и все sizing policies. Исправлены generic test tuple type и ленивость retired enumeration. Source checks prepared, not run; SQL/FIFO/Undo unchanged; 12 PARTIAL/0 DONE.

13.12.2026 — GRID-UNIFY-01.03/.04 PARTIAL: GridSelectionScope.RestoreKeyedCellsAndCurrent supports composite keys and optional exact owner guard; long wrapper unchanged. Cached ActViewport uses same fenced selection diff, exact live capture, separate section/position identity, current-first, 8/4096 limits and existing document/filter/load checks. Removed independent clear/add loop. Source and WPF composite/stale owner cases prepared, not run; SQL/FIFO/Undo unchanged; 12 PARTIAL/0 DONE.

13.12.2026 — GRID-UNIFY-01.01/.06/.07/.09 PARTIAL: закупки подключены к GridSortMenu.Show/ShowGrouping с собственными ProcurementViewPlanner keys, attachment guard и live sorting semantics; общий name-wrap optional независимо от nested collapse; reset view/sort uses existing filter worker. F4 uses shared cell/row commit. Исправлены устаревшие source assertions name-wrap и selection fence. SQL/FIFO/Undo unchanged; source checks prepared, not run; 12 PARTIAL/0 DONE.

13.12.2026 — GRID-UNIFY-01.03/.04/.05/.12 PARTIAL: GridRowSequence.MissingReferences держит только requested subset и завершает скан при нахождении всех ссылок; GridSelectionScope uses it for large row scopes, capture, replace, group selection вместо full live row hash sets, сохраняет exact reference and small-path checks. GridSearchQuery indexes prepared words instead of per-row interface enumeration; search semantics unchanged. Prepared source/WPF subset/early-stop and readonly-list tests; not run (no .NET SDK in environment); no SQL/writer/FIFO/Undo changes, 12 PARTIAL/0 DONE.

13.12.2026 — GRID-UNIFY-01.03/.07/.12 PARTIAL: закупки/выдача используют общий GridSelectionScope.MatchesRows и GridRowSequence.ContainsIndexedReference для authoritative selection/command guards. Вместо повторного обхода selection и построения full sets проверяется live slot + exact reference, сохраняются доменные eligibility/RowVisible, modal/revision/SQL gates. Movement dialog не строит лишний full valid set; strengthened retired-selection regression and index replacement cases. No writer changes; source/WPF cases prepared, not run; 12 PARTIAL/0 DONE.

13.12.2026 — GRID-UNIFY-01.03/.04 PARTIAL: общий exact-reference CellReferenceComparer и CellRestoreFence в GridSelectionScope для selection replace/restore/group. Fence следит за ItemsSource, same-source collection reset и колонками, снимает handlers в Dispose; stale enumeration/reentrant change прерывает восстановление. Distinct live rows validated once per batch; FullRow command scopes unchanged. WPF/source cases prepared, not run; SQL/FIFO/Undo unchanged; 12 PARTIAL/0 DONE.

13.12.2026 — GRID-UNIFY-01.05 PARTIAL: KsOverviewSearchIndex и оба списка RateTransferDialog используют GridSearchQuery, удалены отдельные lowercase/word loops, любые whitespace delimiters. Сохранены подписи/группы/суммы обзора и точные ID/ручные mappings переноса расценок. Source and 5000-row regressions prepared, not run; SQL/FIFO/Undo unchanged; 12 PARTIAL/0 DONE.

13.12.2026 — GRID-UNIFY-01.05/.11 PARTIAL: GlobalSearchWindow, CatalogPickerWindow, CatalogWindow используют общий GridSearchDebounce и GridSearchRequestSlot для search/page/price history, вместо собственных timers/CTS/generation read lifecycle. Сохранены 150/220 мс coalescing чтения, global semaphore gate, SQL revision check, 200+1 pagination, выбранные позиции/количества, stale result/error fences. CatalogWindow _request оставлен для modal/write generation; mutation не отменяется как read. Source tests updated, not run; SQL writers/FIFO/Undo unchanged, 12 PARTIAL/0 DONE.

13.12.2026 — GRID-UNIFY-01.03/.04 PARTIAL: общий GridSelectionScope.CaptureState для закупок/выдачи/КС-2, independent cells/current anchor, reference-exact visible membership перед захватом стабильного ID. Shared restore больше не требует собственного precheck выдачи; empty capture no scan сохраняется. КС-2 сохраняет исключения ID=0 и порядок currentFirst. WPF/source cases added, not run; SQL/FIFO/Undo unchanged, 12 PARTIAL/0 DONE.

13.12.2026 — GRID-UNIFY-01.05 PARTIAL: выдача использует GridSearchQuery для общего разбиения по whitespace и case-insensitive all-word matching между именем/системой; сохранён query cache, current row values, fixed shipment/filter permissions. ClearAndFocus общий. Намеренно оставлен немедленный DataView filter: действия выдачи читают актуальный RowVisible, перевод в deferred/worker потребует единого published filter scope и WPF-приёмки. Prepared 25000-row and whitespace regressions, not run; SQL/FIFO/Undo unchanged, 12 PARTIAL/0 DONE.

13.12.2026 — GRID-UNIFY-01.05/.11 PARTIAL: закупки используют GridSearchRequestSlot и GridSearchDebounce вместо собственного CTS/generation/pending и Task.Delay(170) на каждый символ. Новая строка сразу отменяет устаревший worker, очистка немедленна при свободном редакторе, прежние 170 мс только для набора. Dirty сохраняется при hide/busy, CancelBuyFilter останавливает таймер, ошибки fenced по owner/attachment/reload/revision/rows/query. SQL writers/mandatory readback/FIFO/Undo unchanged. Source checks updated; Windows/SQL/build/test not run; 12 PARTIAL/0 DONE.

13.12.2026 — GRID-UNIFY-01.03/.04/.11/.12 PARTIAL: общий UniqueIndices для cached authoritative row indices закупок/выдачи и visible procurement index; duplicate ID rejects sparse path, filter reports explicit invalid snapshot. КП skips exact unchanged reusable projection before selection map/viewport capture, uses shared pending-edit and CurrentCell guards; existing structural/revision/neighbor and write paths unchanged. Source checks added; сборка/WPF/замеры не выполнялись; 12 PARTIAL/0 DONE.

13.12.2026 — GRID-UNIFY-01.03/.04/.12 PARTIAL: закупки сохраняют unique visible index по detached BuyDisplayKey, sparse readback с доказанным unchanged plan проверяет все live slots до mutation и заменяет только затронутые visible rows. Удалён полный Select/ToList/keys rebuild и повторная проверка последовательности из sparse path; hidden updates не трогают grid. Общие GridRowSequence.SameReferences/UniqueIndices и PublishBuyDisplayChange сохраняют guards, selection/viewport. Duplicate/stale keys fall back to existing full plan, SQL writer/FIFO/Undo unchanged. App/source checks подготовлены; сборка, WPF и фактические замеры не выполнялись; 12 PARTIAL/0 DONE.

13.12.2026 — GRID-UNIFY-01.01/.04/.05/.10/.11 PARTIAL: общий HasPendingEdit защищает КП/Материалы/Сводную/Итоги, отдельную панель затрат, обычные reload/filter закупок, выдачу, КС-2, этапы и deferred viewport; проверяет реальный ItemCollection и IsEditingItem/IsAddingNew, не зависит от focus. Type-specific settled-view predicates и write queue/commit paths не изменены. WPF/source checks подготовлены, не запускались; 12 PARTIAL/0 DONE, SQL/FIFO/Undo без изменений.

13.12.2026 — GRID-UNIFY-01.09/.10/.12 PARTIAL: общий GridColumnFitSchedule для DocumentColumnFit/LegacyCostColumnFit, один lifecycle attach/visibility/collection/edit/layout, один queued callback с повторной проверкой ownership и cache signature. Сохранены разные правила ширины/minimum/DTO/converter/DPI, document invalidate-on-load и legacy reuse-on-load. GridEditInteraction.HasPendingEdit общий для fit и TableColumnMenu. Summary sliced fit оставлен отдельным. Source tests обновлены; сборка/WPF и замеры не выполнялись; 12 PARTIAL/0 DONE.

13.12.2026 — GRID-UNIFY-01.01/.02/.07 / UNIFY-01.03 PARTIAL: ещё 8 call sites диалогов закупок, этапов, импорта Excel и каталога используют общий GridEditInteraction.TryCommitEditor; вместе с предыдущим блоком 22 новых места. Сохранены short-circuit Cell→Row, pre/post guards, локальные сообщения, SQL/FIFO/Undo. Source tests обновлены; сборка/WPF не выполнялись, 12 PARTIAL/0 DONE.

13.12.2026 — GRID-UNIFY-01.01/.07 / UNIFY-01.03 PARTIAL: ещё 14 call sites КС-2, распределения сумм и паспортов используют общий GridEditInteraction.TryCommitEditor вместо пары Cell/Row. Внешние проверки контекста, validation short-circuit, сообщения, SQL/FIFO/Undo сохранены. Обновлены source tests; сборка/WPF не выполнялись; 12 PARTIAL/0 DONE.

13.12.2026 — GRID-UNIFY-01.01/.02/.07 / UNIFY-01.03 PARTIAL: общий GridEditInteraction.TryCommitEditor используется в 23 существующих command guards КП, Материалов, Сводной, КС-2 и preview paste/selection. Сохранены short-circuit Cell→Row, прежние pre/post document/revision/selection checks, SQL, FIFO, Undo. Это унификация WPF validation/commit, не новый writer. Остальные диалоги и отдельные commit paths требуют дальнейшего аудита. Сборка/WPF не выполнялись; 12 PARTIAL/0 DONE.

13.12.2026 — GRID-UNIFY-01.03/.04/.12 PARTIAL: общие GridViewportOffsets.FindViewport/RealizedRows/RowY для отдельной панели затрат и Сводной; сохранено отличие pixel-anchor intersection, вложенные grids исключаются. Отдельная панель использует один GridRestoreIdentity.FindUnique для выбора, CurrentCell и двух anchors вместо двух проходов и дублирующих dictionary/duplicate sets; общий RestoreCell/RestoreCurrentCell, защита редактора в обоих deferred layout passes. Source checks обновлены, не запускались; SQL/FIFO/Undo и релиз без изменений, 12 PARTIAL/0 DONE. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.05 / UNIFY-01.04 PARTIAL: общий GridSearchDebounce подключён к дереву объектов, этапам, отдельной панели Материалов и письмам; сохранены 180/150/150/200 мс соответственно, Restart для RowEditEnding и coalescing чтения писем не запускает работу inline. StageTableSearch и NavigationSearchIndex используют общий разбор слов (DataView escaping и поиск в одном документе сохранены); отдельная панель Материалов использует GridSearchQuery с несколькими словами по имени/группе/поставщику вместо поиска одной фразы. WPF/source/unit cases подготовлены, не запускались. SQL writers/FIFO/Undo и релиз без изменений; 12 PARTIAL/0 DONE. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.05 / UNIFY-01.04 PARTIAL: GridSearchQuery стал единым matcher КП/Материалов/Сводной/Закупок/КС-2/истории/выбора систем. Закупки сохраняют дополнительные поля и точные фильтры поставщика/систем; КС-2 ищет по имени, теперь любые пробельные разделители, без lowercase-кэша; выбор систем разбирает запрос один раз вместо каждой строки. История использует GridSearchDebounce с прежними 150 мс и немедленной очисткой. SQL/права/FIFO/Undo и режимы не менялись. Подготовлены unit/source cases; сборка, WPF и замеры не выполнялись. 12 PARTIAL/0 DONE. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.03/.04 / UNIFY-01.03/.04 PARTIAL: общий RestoreCellsAndCurrent объединяет поиск уникальных ID выделения и CurrentCell в один проход для закупок/выдачи/КС-2; общий GridViewportOffsets.RestoreDeferred проверяет контекст, ItemsSource и активный редактор, используется этими тремя экранами. Кэш вида КС-2 использует GridRestoreIdentity. Отдельные правила выбора/порядка и SQL/FIFO/Undo сохранены. WPF/source cases подготовлены, не запускались; 12 PARTIAL/0 DONE, релиз не выполнялся. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.03/.04 PARTIAL: Материалы и Сводная используют общий GridSelectionScope.RestoreResolvedCells для восстановления выделения; повторная проверка владельца/снимка и редактора перед каждой ячейкой и перед viewport. Сохранены exact row guards, отдельные identity adapters и FullRow КП. Source/WPF cases подготовлены, не запускались; SQL/FIFO/Undo и релиз без изменений; 12 PARTIAL/0 DONE. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.12 PARTIAL: общий GridProjectionSlot.PublishNow поглощает дублирующий отложенный rebuild Материалов/Сводной/Итогов только после успешной немедленной публикации, без потери новых coalesced requests; убран дублирующий prepared-check в Summary queue. 4 unit + 3 source cases подготовлены, не запускались; SQL/FIFO/Undo и релиз без изменений; 12 PARTIAL/0 DONE. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.08/.12 PARTIAL: единый detached cache bundle Сводной для search/load/SQL readback; Материалы переиспользуют точные grouped/total counts при явной смене вида, включая конвертацию grouped→total с сохранением decimal proof. 2 unit cases и source guards подготовлены, не запускались; SQL/FIFO/Undo и релиз без изменений; 12 PARTIAL/0 DONE. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.05/.06/.11/.12 PARTIAL: явные фильтры систем/цен и раскрытие Материалов/Сводной на больших settled views используют существующий worker без debounce; общий admission, dirty, revision/ownership guard, Undo. Неактивный missing mask больше не инвалидирует projection. Source/WPF checks обновлены, не запускались; 12 PARTIAL/0 DONE. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.05/.06/.11/.12 PARTIAL: большие settled Сводные (>=2500 строк) готовят сортировку/группировку/reset в общем search worker без debounce; общий admission Материалов/Сводной, dirty/Undo guard и exact publication. FIFO/малые документы сохраняют прежний fallback. 2 source cases и WPF сценарии обновлены, не запускались; 12 PARTIAL/0 DONE. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.05/.06/.11/.12 PARTIAL: общий lifecycle GridSearchRequestSlot.IsPending для фоновой смены вида Материалов, все guards видимости/редактора/Undo используют его; поиск КП/Материалов/Сводной дополнительно защищён contract/connection и актуальностью ошибок. 1 unit + 4 source cases подготовлены, не запускались. SQL/FIFO/Undo и релиз без изменений; 12 PARTIAL/0 DONE. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.05/.11/.12 PARTIAL: общий lifecycle GridSearchRequestSlot для фоновой загрузки Материалов/Сводной/Итогов; фиксированный contract/connection до worker, exact ownership/generation/context guard до публикации и ошибок. 1 unit + 4 source cases подготовлены, не запускались. SQL writers/FIFO/Undo и релиз без изменений; 12 PARTIAL/0 DONE. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.11/.12 PARTIAL: общий drain recovery и worker Undo-head proof Материалов/Сводной/Итогов; общий readback отклоняет baseline чужого договора даже при той же ревизии. 2 unit cases и source guards подготовлены, не запускались. SQL writers/FIFO/рабочая БД/релиз без изменений; 12 PARTIAL/0 DONE. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.11/.12 PARTIAL: общий revision-fenced readback Сводной/Материалов/Итогов и FIFO replay pending preview; SQL writers, исходные baselines и локальный Undo сохранены. 9 unit cases и source guards подготовлены, не запускались; 12 PARTIAL/0 DONE. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.02/.03/.04 PARTIAL: один streaming TSV tokenizer для структурного импорта КП и прямоугольной вставки preview; сохранены отдельные лимиты/legacy quotes/форма. Один проход классификации числового столбца КП, общая exact anchor и selection restore для preview. Добавлены regression cases, тесты не запускались. SQL/FIFO/Undo без изменений; 12 PARTIAL/0 DONE. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.03/.07 PARTIAL: общий exact live selection guard КП/Материалов/Сводной, общая публикация ПКМ и placement, один mouse hit для очистки Материалов, Сводная проверяет реальные row references до СМР/поставщика. Source/WPF cases подготовлены, не запускались; SQL/FIFO/Undo и статусы прежние. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.03/.04 PARTIAL: capture проверяет точные live row instances, большой диапазон — один проход текущих строк, пустой capture без сканирования; WPF cases current cell/foreign row/foreign or hidden column подготовлены, не запускались. SQL/FIFO/Undo и статусы прежние. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.03/.04/.06/.07 PARTIAL: общие меню группировки и сортировки КП/Материалов/Сводной, единые guarded choices и команды раскрытия/сброса; общий capture видимых ячеек и точное восстановление CurrentCell Материалов/Сводной. Source-регрессии добавлены/обновлены, не запускались. SQL/FIFO/Undo без изменений; 12 PARTIAL/0 DONE. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.04/.12 PARTIAL: reuse неизменённых position templates внутри изменённой группы Сводной; один pure identity patch plan и skip viewport capture при stable order. WPF/source regression checks расширены, не запускались. SQL/FIFO/Undo без изменений. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.08/.12 PARTIAL: общий ExactDecimalSum, CostSummaryAmounts.Snapshot и bounded delta по точному predecessor для общих сумм Сводной; cancellation/full fallback сохранены, group/filter totals пока прежние. 3 regression cases подготовлены, SDK отсутствует. SQL/FIFO/Undo без изменений. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.08/.12 PARTIAL: общий GridSnapshotBuffer<T> (256 slots/pages) для CostRowPreview и индекса Сводной, copy-on-write touched pages, Freeze и snapshot isolation. Buffer/adapter regression cases подготовлены, не запускались: нет SDK. SQL/FIFO/Undo без изменений. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.08/.12 PARTIAL: общий индекс выбранных ID для последовательных малых preview Материалов/Сводной, stable selector, bounded slots, duplicate order/custom comparer/identity fallback. 5 regression cases подготовлены, не запускались. SQL/FIFO/Undo без изменений. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.05/.12 PARTIAL: sparse refresh индекса Сводной при точном immutable predecessor/labels, общий BuildLookup и ordinal map Материалов. Full fallback сохранён; 2 regression cases подготовлены, не запускались. SQL/FIFO/Undo без изменений. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.08/.12 PARTIAL: CostRowPreview owned snapshots + bounded sparse change evidence, weak predecessor; MaterialsKpPatchPlan и CostSummaryAmounts переиспользуют подтверждённые слоты с full fallback. 4 regression cases подготовлены, не запускались. SQL/FIFO/Undo без изменений. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.08/.12 PARTIAL: общий CostRowPreview для Materials/Summary/SMR markup, no-scan при transport-only и reuse totals при той же коллекции. Подготовлены unit cases, не запускались. SQL/FIFO/Undo без изменений. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.11/.12 PARTIAL: КП использует общий GridProjectionSlot вместо Task.Delay(35), отменяет устаревшие финансовые display calculations, один worker, cancellation в EstimateEditPreview/Calculate. Canonical theory/source checks дополнены, не запускались. SQL/FIFO/Undo без изменений. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.05/.12 PARTIAL: detached refresh индексов Сводной в существующем search worker, общая подготовка индексов для rebuild/readback/search, полная проверка options; отмена CountBySystem в worker Материалов. Regression cases подготовлены, не запускались. SQL/FIFO/Undo без изменений. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.11/.12 PARTIAL: общий GridProjectionSlot Материалов/Сводной/Итогов (DataBind, отдельные slots, coalescing), Итоги используют общий GridPresentationPatch. 4 unit и 3 source cases подготовлены, не запускались; SQL/FIFO/Undo без изменений. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.04/.12 PARTIAL: общий presentation patch Материалов/Сводной, уникальный reuse обеих проекций, общая exact-reference no-op проверка КП/Материалов. Unit/WPF cases подготовлены, не запускались. 12 PARTIAL/0 NOT STARTED/0 DONE. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.09/.10 PARTIAL: общий DocumentNameDisplay КП/Материалов/Сводной, единый cost name editor, общий пакетный show-all/reset столбцов с синхронизацией галочек. Доменные профили и правила сохранены. Source/WPF checks подготовлены, не запускались. 11 PARTIAL/1 NOT STARTED/0 DONE. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.03/.07/.08 PARTIAL: общий exact-row guard для выделения/ПКМ/клавиатуры; общий decimal parser КП/Материалов/Сводной/простой арифметики КС-2, отдельные доменные правила сохранены. 13 unit cases и WPF/source assertions подготовлены, не запускались. 9 PARTIAL/3 NOT STARTED/0 DONE. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.05 PARTIAL: КП подключён к GridSearchRequestSlot, uncached match 2500+ строк на detached index, guards snapshot/revision/query/edit/active, штатная публикация сохранена. Учтена предшествующая приёмка PERF-040; новые тесты/замеры не запускались. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — PERF-009/040 → DONE (+2). Смета: живое главное окно на одноразовой `GmcSmetaPilot_E2E_*`, 2500 строк. Открытие из кэша показывает строки сразу с меткой «проверка актуальности данных…» и запретом правки; проверка — 2 команды вне UI-потока. Ошибка сети (соединение завершено на сервере): явный статус и «Повторить загрузку», повтор разблокирует ту же страницу; после записи второго клиента старый грид не разблокируется и заменяется новой загрузкой. Поиск: 22 нажатия сверены с независимым подсчётом, 0 SQL, серия из 11 нажатий — без перепривязки таблицы. Профиль проверочного процесса изолирован. E2E 5/5 ×2, xUnit 121/121. [приёмка](docs/PERF_009_040_ESTIMATE_LIVE_ACCEPTANCE_20261213.md).

13.12.2026 — GRID-UNIFY-01.05 PARTIAL: единый opt-in GridSearchChrome/PythonIconSearch КП/Материалов/Сводной, общая иконка/placeholder/clear и focus, сохранены TextChanged и размеры панелей. Source и WPF smoke подготовлены, не запускались. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.05 PARTIAL: общий временный search disclosure КП/Материалов/Сводной, ручная свёртка и возврат обычных folds, вложенные группы сохранены. Unit и App.Checks подготовлены, не запускались. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.05 PARTIAL: общий GridSearchRequestSlot Материалов/Сводной, единое ownership/cancellation устаревшего поиска, guards сохранены; три unit cases подготовлены, не запускались. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.05 PARTIAL: один GridSearchDebounce на поле поиска, общий Schedule/active/blocked/clear/focus для КП/Материалов/Сводной. Source и WPF smoke подготовлены, не запускались; SQL/Undo/релиз без изменений. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — Аудит учёта TODO (по указанию владельца): MASTER 421 ID, 304 DONE, 114 открыто (P0 26, P1 75, P2 13); отдельные инициативы/дети не суммируются. Исправлены 79 строк MASTER и 56 строк ACCEPTANCE (разделители/столбцы), синхронизированы ранее принятые SPACE-05/FONT/QA, добавлены пропущенные PERF-047/CTX-014/CTX-037 в приёмку. EXECUTION пересчитан по 198 уникальным строкам; F63 в профильном списке REMOVED, не DONE. Повторный структурный контроль: нет дубликатов, неверного числа столбцов и пропущенных CODE READY в приёмке; CTX-020 PARTIAL приёмки сохранён. AGENTS закрепляет пересчёт по строкам. Только документация, без сборки/SQL/релиза. [Сводка](docs/MASTER_TODO.md#сводка-по-четырём-основным-спискам).

13.12.2026 — PERF-034/020 → DONE (+2). Руководитель и акты: живой WPF на одноразовой `GmcSmetaPilot_E2E_*`. 225 SQL-команд за прогон, 0 на UI-потоке. Сводка: индикатор и запрет экспорта при загрузке, отмена чтения при смене режима и уходе со страницы (по одной публикации), показ последнего режима до прихода строк, возврат без перечитывания (2 команды), запись второго клиента — новое чтение, недоступный сервер — ошибка с «Повторить». Акты: переключение — 9 команд, правка заблокирована при загрузке, серия из 21 выбора — 21 чтение и 1 публикация, ошибка чтения без старых строк, запись в процессе не переключается на другой акт. E2E 5/5, xUnit 118/118. Наблюдение вне критерия: первый показ акта и серия выборов — столл UI ≈0,4 с. [приёмка](docs/PERF_034_020_DIRECTOR_ACTS_LIVE_ACCEPTANCE_20261213.md).

13.12.2026 — UNIFY-01 / GRID-UNIFY-01: закреплён обязательный контракт владельца «один одинаковый механизм — одна общая реализация» в AGENTS.md; критерии потребителей, адаптеров и регрессий обновлены. Только документация, статусы прежние. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.05 PARTIAL: общий GridSearchQuery КП/Материалов/Сводной, все слова/пробельные разделители, OrdinalIgnoreCase; Материалы ищут также по поставщику и смешанным полям. Очистка без typing debounce при свободном редакторе, фоновые worker/guards сохранены. Unit и App.Checks подготовлены, не запускались. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.06 PARTIAL (7 PARTIAL/5 NOT STARTED, 0 DONE): общее меню сортировки/сброс, guard активной вкладки и заголовка КП; сохранены доменные группировки, frozen keys и SQL. Source cases подготовлены, не запускались. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.04 PARTIAL (6 PARTIAL/6 NOT STARTED, 0 DONE): общий поиск уникальных целей восстановления КП/Сводной/GridSelectionScope; общий ScrollViewer/offsets КП/Материалов/Сводной, доменные anchors сохранены. 3 unit и WPF smoke подготовлены, не запускались. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — PERF-027/028 → DONE (+2). Выдача: живой WPF на одноразовой `GmcSmetaPilot_E2E_*`. 247 SQL-команд за прогон, 0 на UI-потоке; при удержанном на сервере SQL (647–700 мс) столл UI 12–21 мс; переключение ведомости — 5 команд (только её строки), возврат на вкладку без перечитывания и перепривязки, запись второго клиента — новый снимок; отменено чтение, ожидавшее на сервере (2 старта, 1 публикация); историческая строка, over-issue, возвраты, ошибка недоступного сервера; 2500 строк. E2E 5/5 ×3, xUnit 115/115. Исправлен ложный PASS `Invoke-IsolatedWpf.ps1` при падении проверки. Наблюдение вне критерия: на 2500 строк переключение занимает UI p50 ≈0,18–0,20 с. [Приёмка](docs/PERF_027_028_SHIPMENT_LIVE_ACCEPTANCE_20261213.md).

13.12.2026 — GRID-UNIFY-01.03 PARTIAL: общий выбор ячейки отклоняет старую строку из другого снимка и повторно проверяет видимость после завершения редактирования. Изолированная WPF-компиляция прошла, живой запуск не выполнен. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.02 PARTIAL: общий расчёт целей вставки и проверка всего диапазона до записи. 15/15 xUnit в изолированном проекте; адаптер предпросмотра компилируется отдельно, Windows-прогон не выполнен. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.02 PARTIAL: вынесен общий разбор Excel TSV, 7/7 сценариев прошли в отдельной .NET-проверке без Windows. Вставка диапазонов в рабочие вкладки не подключена. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.02 PARTIAL: Ctrl+V в активной ячейке «Материалов»/«Сводной» использует общий редактор до передачи фокуса. Вставка диапазонов не изменена; Windows-тесты не запускались. [Подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01.01 PARTIAL: добавлен WPF-сценарий прямого ввода в «Материалах» при фокусе с клавиатуры. Windows-прогон не выполнен; [критерии и остаток](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01 PARTIAL, проход 2 (4 PARTIAL/8 NOT STARTED, 0 DONE): Ctrl+F в видимый поиск, общий keyboard target КП/Материалов/Сводной, защита от повторной очистки; КС-2 свободная сверка без 180 мс, batching сохранён. Source-регрессии подготовлены, не запускались; [подробности](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — GRID-UNIFY-01 PARTIAL (дочерний UNIFY-01, 12 пакетов: 3 PARTIAL/9 NOT STARTED, не суммировать повторно). Общий debounce КП/Материалов/Сводной, устранены искусственные паузы первого сохранения КП/этапов/закупок и свободного readback; защитные ожидания сохранены. Source-регрессии подготовлены, не запускались; см. [GRID-UNIFY-01](docs/GRID_UNIFY_TODO_20261213.md).

13.12.2026 — UX ввода КП/Материалов/Сводной: общий быстрый ввод, первый символ и фокус, прежние guards. WPF/source-регрессии подготовлены, не запускались; счётчики прежние. [Подробности](docs/FUNCTIONAL_BUG_TODO_20261124.md).

13.12.2026 — опубликован v1.35.31: полный release workflow49047812323 SUCCESS,4778 offline/WPF/SQL/two-client/export/package gates PASS; исходники и все замеры F61 в Git. Первый test-viewport отказ и исправление сохранены. BUG-F61 PARTIAL, счётчики прежние. [Релизная приёмка](docs/BUG_F61_LAB_20261213.md).

13.12.2026 — v1.35.31: первый release gate FAIL только на test viewport SUM-VIS-01 A03;4778 unit/SQL/two-WPF/exports PASS. Явная synthetic ширина по образцу A04, production layout прежний. [Приёмка](docs/BUG_F61_LAB_20261213.md).

13.12.2026 — BUG-F61 PARTIAL: в main интегрирован GlmStep14 (readback/Undo, known SQL image, published projections, startup lease, фоновые очереди Материалов/Сводной и возврат при сохранении).282 адресных xUnit PASS, Release build PASS;4 финальных двухклиентных раунда:240 вводов/Undo и оба snapshots PASS, input max56,6мс; navigation pulse до303,9мс остаётся. Все замеры и исходники тестов сохранены; без релиза/повышения DONE. [Отчёт и доказательства](docs/BUG_F61_LAB_20261213.md).

11.12.2026 — BUG-F61 PARTIAL: настроен отдельный домашний GMCF61:14333, доверенный TLS и non-admin SQL runner; добавлен строгий home1433-профиль. 12 xUnit, 13 series и 7 report checks PASS; серверный WPF smoke/cleanup PASS, latency NEEDS_ATTENTION; финальные negative admission/preflight PASS. Три прогона с ноутбука ещё не выполнены. [Отчёт](docs/F61_HOME_ISOLATED_20261211.md).

11.12.2026 — BUG-F61 PARTIAL: домашняя приёмка BLOCKED (TCP GMCF61 14333, недоверенная TLS-цепочка на TCP 1433). Portable собран, 36 адресных offline-проверок PASS. Домашних SQL/WPF-прогонов нет. [Результаты](docs/F61_HOME_LAB_20261211.md).

11.12.2026 — BUG-F61 PARTIAL: домашняя лаборатория — ограниченный memory probe 8 с консервативным бюджетом/stop, UTC CSV и 14 offline decision cases; документированы условия split и безопасной очистки. Windows/SQL/WPF и тесты не запускались; полноценный split не реализован, счётчики прежние. [Инструкция](docs/F61_HOME_LAB_20261211.md).

11.12.2026 — BUG-F61 PARTIAL: домашний ПК SQL → домашний ноутбук; добавлены read-only проверка установки GMCF61/TCP/памяти и пассивный 10-минутный монитор SQL-хоста для сопоставления с замерами ноутбука. SQL guard, рабочая БД и релиз без изменений. Windows/SQL/WPF не проверены, счётчики прежние. [Инструкция](docs/F61_HOME_LAB_20261211.md).

11.12.2026 — BUG-F61 PARTIAL: домашняя серия одной кнопкой 5-Home-Series.cmd (preflight + 3 последовательных теста, configurable 1–5, новый nonce), объединённый ZIP с package SHA/manifest, двумя статусами, per-tab метриками и 20 worst threshold-ratio observations. Превышение времени не прекращает серию, ошибка/неполные данные/cleanup/identity/fixture — stop. Прежние SQL guards без изменений, новый офлайн decision test 11 cases подготовлен, не запущен. Сборка portable и LAN/SQL/WPF ещё не выполнены; split-client и memory pressure открыты. Рабочая БД/релиз без изменений. docs/F61_HOME_LAB_20261211.md.

11.12.2026 — BUG-F61 PARTIAL: домашняя лаборатория по запросу владельца. Отдельный explicit Home target (не офисный DIMA/SERV), named instance GMCF61 TCP 14333, Windows auth/TLS, actual identity/physical host и точный nonce fixture; прежние guards/cleanup и офисные команды сохранены. Portable 3-Home-Check/4-Home-Test, адресные offline target tests и инструкция для Codex: docs/F61_HOME_LAB_20261211.md. Пока оба WPF клиента на одной машине; настоящий split-client и контролируемая память остаются отдельным этапом. Сборка/SQL/WPF/реальная сеть не проверены, рабочего SQL/релиза нет.

11.12.2026 — SUM-VIS-01 A03 → DONE (+1 подпункт; родитель CODE READY). Шапка «Сводной» переведена с `WrapPanel` на `Grid` `*`/`Auto` со `StackPanel` справа — Python `title_row = title + stretch + buttons`; заголовок обрезается многоточием, действия не выталкиваются. Runtime без SQL: две группы без фиксированного `Width`, gap 6, слева группировка → сортировка → перенос → «Без цен» → условный сброс → наценка, справа фильтр 170 и поиск 200; зазор 397 DIP при 1500 и 517 DIP при 1620 (+120 целиком в промежуток); правые края Excel/поиска/таблицы совпадают; при 1100 DIP правая группа целиком на втором ряду, подписи целы. PNG 96/120/144 DPI, `--summary-layout-check` и `--offline-check` PASS, A04/A05/A06 PASS, 41/41 xUnit. SQL/БД/релиз не менялись. [Приёмка](docs/SUM_VIS_01_A03_LAYOUT_ACCEPTANCE_20261211.md)

11.12.2026 — v1.35.30 В ПОДГОТОВКЕ (прямая команда владельца). Срез origin/main d08b5a5e: 60 коммитов Ф61 после v1.35.29. Под новый код обновлены 7 устаревших source-guard ожиданий (контракт сохранён, проверки не ослаблены). Один полный offline xUnit: 4690/4690, 0 fail, 0 skip (5 base.db parity исключены штатным фильтром CI). Далее WPF/экспорт/SQL Pilot/BUG-F61/Materials drag и публикация. Незакоммиченные Ф61 «выделенный доступ» не затрагивались; PERF-063/BUG-F61 PARTIAL, счётчики/статусы без изменений.

11.12.2026 — BUG-F61.01.05/.02.08/.02.09/.02.17 PARTIAL: в измеренном end-to-end пути очереди двух вводов max1506,2 мс после COMMIT обнаружено полное canonical JSON сравнение UndoManager и двусторонняя классификация локального шага на UI. SQL SnapshotCore и audited cell/purchase receipt projections теперь сохраняют внутренний признак SQL readback; только для двух таких снимков без ранее закешированного canonical используется уже существующий exact ordered snapshot comparator CellWriteBaseline (shared rows skipped, те же scalar JSON rules). Public/legacy/cached-canonical snapshots, Equals/GetHashCode и fingerprint неизменны. Selective UndoCellPatch пропускает неизменённые shared SQL rows только при int/long ID и пустой/{} formula map, malformed/nonempty остаются на прежней ветке; order probe для shared SQL row не строит повторный key set, но проверяет id/order/unique/topology как раньше. Локальная история и границы FIFO/COMMIT не перенесены, SQL guard и финансовые расчёты не ослаблены. Добавлены два unit сценария (2501 shared receipt, независимая чужая цена при Undo, malformed shared formula), не запускались: нет SDK/SQL/WPF. Ускорение не измерено; глобальная meta.rev, opening max811,5 мс и нехватка ОЗУ остаются открыты. Без DDL/рабочей БД/релиза, статусы и счётчики прежние.

11.12.2026 — BUG-F61.01.05/.02.09/.04.05 PARTIAL: по critical opening Dispatcher max811,5 мс устранён непрерывный полный проход автоматической подгонки колонок embedded Summary на Dispatcher. Live Request теперь измеряет все отображаемые строки тем же GridDisplayWidthMeasure/точным максимумом, но порциями ≤64 строк с мягким бюджетом 8 мс (одна строка/заголовки могут превысить бюджет), между порциями DispatcherPriority.Background пропускает ввод/render. Нет sampling/приближённых ширин, промежуточные значения не публикуются. Один активный fit, повторные запросы коалесцируются; проверка active/visible/loaded/suspended, version, ItemsSource, font/DPI/header/columns до продолжения и публикации, незавершённый scan disposed при отмене. In-place SummaryRowSequence patch явно инвалидирует measurement даже без collection event. Cache weak source прежний; при ошибке остаются старые ширины, TraceError, без влияния на запись. Синхронный ReadMinimums/GetMinimums сохранён для адресных проверок, не используется live Request. Добавлены WPF parity на 25k строк с поздним максимумом и superseded slice; не запускались (нет SDK/WPF). Это уменьшение непрерывной UI-занятости, не доказанное ускорение открытия; до завершения fit кратковременно остаются прежние ширины, суммарная длительность fit может вырасти. SQL/FIFO/CAS/Undo/финансы без изменений. Остаток: измерить opening и очередь, проверить real WPF layout/selection/DPI и нехватку ОЗУ. Без рабочей БД/DDL/релиза, статусы и счётчики прежние.

11.12.2026 — BUG-F61.01.05/.02.08/.04.05 PARTIAL: по critical opening Dispatcher max811,5 мс устранена повторная UI-работа на холодном открытии Материалов. После фоновой группировки/форматирования worker на новых detached MaterialsRow строит MaterialsVisibleRows (lowercase predicates, parent hierarchy, eligibility) и начальный filtered result с cancellation; Dispatcher принимает их только для совпавшего prepared data/options при отсутствии старых строк/ItemsSource. Memo проверяет актуальные search/system/missing options и раскрытие после заполнения ComboBox; при несовпадении прежняя фильтрация, при обычной сверке/смене вида прежний reuse живых строк и selection. Первичный bind без selected/current material rows не строит лишний HashSet. Финансы, SQL, FIFO, CAS/Undo, revision/cancellation publication guards неизменны. Добавлена адресная App.Checks регрессия 2501 строка (worker handoff, memo parity, stale options, disclosure, cancellation); не запускалась, SDK/WPF отсутствуют. Не доказано, что именно этот индекс вызвал весь gap 811,5 мс; новый замер не выполнен, остаются WPF template/layout, collection binding, Summary и queue max1506,2 мс. Без рабочей БД/DDL/релиза, статусы и счётчики прежние.

11.12.2026 — BUG-F61.01.04/.01.05/.02.08/.02.09 PARTIAL: аудит критического lock-return→ACK (max578,273 мс) обнаружил вложенные синхронные StartupTrace.Measure/Sample в SnapshotCore даже при активной SQL-транзакции. Теперь эти старые snapshot-метрики пишутся только для tx=null; транзакционный SaveSummaryCells измеряется внешней детализацией после Dispose, обычный opt-in trace вне транзакции сохранён. Другие transactional callers без внешнего trace теряют эти две вложенные метрики намеренно; данные/guards не меняются. В штатном горячем ReadRows один GetValue на сохранённый ordinal вместо IsDBNull+GetValue, прежние CLR-типы, DBNull→null, binary skip, порядок колонок, procurement skip и cancellation сохранены. Для N непустых обычных полей исключено N вызовов IsDBNull; это оценка числа обращений, не замер мс. Добавлены source guard и две DataTable-регрессии (2501 строка, типы/null/exclusions, cancellation), не запускались: нет SDK/SQL/WPF. Повторный замер обязателен, ускорение не доказано. SQL-запросы, транзакции, CAS/FIFO/Undo/readback/meta.rev, рабочая БД/DDL/релиз неизменны. Остаток: opening Dispatcher max811,5 мс, очередь max1506,2 мс, нехватка ОЗУ. Статусы/счётчики прежние.

11.12.2026 — BUG-F61.01.04/.01.05/.02.08/.02.09 PARTIAL: по серверным замерам (queue max1506,2 мс, opening Dispatcher max811,5 мс, прежний meta.rev return→ACK max578,273 мс) добавлена адресная opt-in декомпозиция SaveSummaryCells: scope/baseline, cell updates, linked prices/revision, receipt read, receipt projection, COMMIT ACK. Value1 — мкс этапа, Value2 — выделенные managed bytes текущего синхронного writer-потока, не общая память/SQL waits. Замеры в памяти; запись фиксированных фаз только после Dispose транзакции; выключенная трасса не создаёт checkpoints. Исходные общие метрики и unconfirmed outcome сохранены. Незавершённый этап не выдаётся за измеренный; детализация увеличивает накладные расходы opt-in прогона после транзакции. SQL, CAS, FIFO, Undo, настройки и финансовые расчёты неизменны. Source-regression дополнена, сборка/тест/повторный серверный замер не выполнены. Это диагностика для выбора следующей оптимизации, не доказанное ускорение. Остаток: UI opening, разделение клиентских пауз/SQL waits и контролируемая проверка нехватки ОЗУ. Без DDL/рабочей БД/релиза; статусы и счётчики прежние.

11.12.2026 — BUG-F61.01.04/.01.05/.02.08/.02.09 PARTIAL: критический путь одиночного закупа в Материалах/Сводной (очередь max1506,2 мс, lock-return→COMMIT ACK max578,273 мс в прежней detailed трассе). После полного исходного Conflict (целевая цена/формула/identity, весь context/dependencies) PurchaseConflict для singleton использует один проход по парам SQL snapshot positions ORDER BY id, доказывая совпадающие строго возрастающие положительные int/long ID и наличие цели. При preserveGrouping проверяются имя/единица/каталог всех потенциальных членов, как прежде. Два ToDictionary и повторная проверка уже проверенной цели исключены только для доказанного порядка; неподходящие IDs/дубли/неупорядоченные строки, multi и конфликтное продолжение сохраняют прежний путь. Добавлено 5 xUnit cases (unordered fallback, duplicate rejection, target formula/dependency); сохраняются прежние 2501-row tests. Полный CAS, транзакции, FIFO, before/after, Undo/readback, meta.rev не изменены. Сборка/тесты/SQL повторные замеры не выполнялись; ускорение не доказано. Дефицит ОЗУ и пауза открытия max811,5 мс остаются открытой критической приёмкой. Без DDL/рабочей БД/релиза, статус и счётчики прежние. Следующий приоритет — измерить распределение затрат внутри lock/COMMIT и UI opening, не расширять мелкие оптимизации без доказательства.

11.12.2026 — BUG-F61.01.04/.01.05/.02.08/.02.09 PARTIAL: продолжение только критической очереди/meta.rev. CellWriteBaseline.Advance (SaveCell/SaveSummaryCells до COMMIT) перестал безусловно копировать словари всех позиций: сохраняет ссылки на read-only-by-convention фактические строки after, если прежняя проекция не меняет ни одного нужного ключа, точного CLR-скаляра (double/float побитово, разные типы не эквивалентны) или нормализованной пустой карты формул {}. Любой отличающийся/отсутствующий ключ, нестандартный скаляр, непустая карта, неизвестная строка — прежнее копирование и слияние. Оригинальный и подтверждённый снимки не мутируются; список ссылок и ID lookup всё ещё строятся полностью. Подготовлена регрессия 2501 позиции, из них ожидаются 2495 shared rows и 6 copies (чужой закуп, missing key, normalization, signed zero, CLR type, nonempty formula); сохраняется ранее добавленная каноническая parity regression. Это ожидаемый результат тестовой конструкции, не выполненный замер. Сборка/тесты/SQL повторный прогон не выполнены, ускорение и нехватка памяти ещё требуют измерения. Общая meta.rev/FIFO/транзакционные квитанции/локальный Undo прежние; без DDL/рабочей БД/релиза, статус и счётчики прежние.

11.12.2026 — BUG-F61.01.04/.01.05/.02.08/.02.09 PARTIAL: только критическая очередь (DIMA portable max1506,2 мс; ранее detailed meta.rev lock-return→COMMIT ACK max578,273 мс). CellWriteBaseline.Advance, вызываемый SaveCell/SaveSummaryCells до COMMIT после несовпадения original/transaction before, больше не разбирает старую карту формул по одному разу на каждое из семи полей: максимум один раз на строку, для пустых/{} old/current без JSON-объектов. Сохранены точная прежняя нормализация, порядок формул, перенос только собственной подтверждённой ячейки, исходные значения прочих ячеек, контекст after, исключения malformed и все guards. Снимки/словари строк пока копируются прежним способом, глобальная meta.rev не снята, транзакция не перенесена за COMMIT. Подготовлены 3 xUnit cases (2501 строка, побайтовое равенство канонического JSON с прежним алгоритмом, чужой закуп, пустые/непустые карты, malformed). Сборка/тесты/замер не выполнены, причинная доля и ускорение не доказаны; сценарий нехватки ОЗУ из предыдущей записи остаётся критической приёмкой. Рабочая БД/DDL/релиз не затронуты, счётчики прежние.

11.12.2026 — BUG-F61.01.05/.02.08/.02.09/.04.05 PARTIAL (только критические замеры): при обычном открытии Материалов/Сводной из уже полностью опубликованной сметы повторное чтение полного CAS/Undo baseline не требуется. На Dispatcher до запуска worker захватывается существующий immutable baseline только если совпадают contract, expected/server/published/baseline revision, нет pending/refresh/conflict/edit/nested activity и force=false. Оба исходных SQL revision fences, финансовое чтение, cancellation и publication guards сохранены; неподходящие/отсутствующие снимки читаются штатно. Это убирает один полный SQL batch baseline и его копию в памяти при подходящем открытии, не ускоряет саму SQL финансовую проекцию и не применяется к первому открытию внутри незавершённой публикации родителя. Добавлено 8 theory cases, не запускались. Пользователь сообщил отдельный критический сценарий: при множестве открытых приложений/нехватке ОЗУ у коллеги зависает запись. Гипотезы: общий дефицит ресурсов при SQL на том же ПК (DIMA — измеренный SQL host), либо задержка клиентского процесса между запросами внутри SERIALIZABLE/meta.rev. Причина ещё не доказана: прежний прогон с запасом ОЗУ, без наблюдаемых pending grants. При следующей разрешённой адресной приёмке сопоставить свободную память, paging, SQL waits/grants, интервалы meta.rev→COMMIT и очередь/Dispatcher на обеих машинах; сравнить обычный режим с контролируемой нагрузкой только на изолированном стенде, не исчерпывать ресурсы рабочего сервера. Не ослаблять защиту, не повторять неизвестный COMMIT, не менять SQL memory/lock settings без отдельного согласования. Критические ориентиры прежние: queue max1506,2→≤1000 мс, opening UI max811,5→≤250 мс; фактическое ускорение не измерено. Сборка/тесты не выполнены, без DDL/рабочей БД/релиза, статус и счётчики прежние.

11.12.2026 — BUG-F61.01.04/.01.05/.02.08/.02.09 PARTIAL: по указанию владельца только превышения фактических замеров. DIMA portable: очередь двух вводов max1506,2 мс (ориентир 1000), открытие Dispatcher max811,5 мс (250); подробный предыдущий trace: meta.rev request→return max420,736 мс, lock return→COMMIT ACK max578,273 мс. В SaveSummaryCells закупа Сводной объединены уже выполнявшиеся CAS зависимостей и проверка состава группы: на успешной обычной записи один полный проход зависимостей вместо двух, без второго построения двух ID-словарей и повторной проверки группы для multi; singleton Сводной сохраняет проверку всех потенциальных членов. Проверка продолжения после изолированного конфликта остаётся отдельной. Для пустых формул и доказанных SQL-скаляров сравнение ячейки без JSON wrappers с прежней точной числовой семантикой; нестандартные значения/непустые карты прежним путём. Неизвестные/повреждённые формулы и смена группы не игнорируются. Подготовлены 3 xUnit cases (2501 строка, singleton/multi, поздняя смена имени/формулы, истинный конфликт, точные числа). Сборка/тесты/новые замеры не выполнены, причинная доля оптимизированной проверки в задержке не измерена. SQL transaction/meta.rev/FIFO/Undo/readback сохранены; открытие 811,5 мс остаётся отдельным критическим направлением. Без DDL/рабочей БД/релиза, статус и счётчики прежние.

11.12.2026 — BUG-F61.01.05/.02.08/.02.09/.02.17 PARTIAL: по серверной квитанции DIMA (очередь двух вводов p50 606,5/max1506,2 мс, UI max209 мс при правках, 811,5 мс при открытии; SERV→DIMA только 5 SELECT 1 p50 1,7882 мс) выбран общий горячий путь UndoCellPatch. При классификации локального Undo/Redo формулы каждой пары строк разбираются один раз вместо повторного разбора для сравнения и извлечения дельты. Неизменяемые формулы сравниваются без удаления ключей из JSON; отсутствующий ключ отличается от null, вложенные JSON сравниваются прежним DeepEquals. Для ordinal SQL dictionaries сравнение ключей без Union/HashSet на каждую строку; нестандартный comparer сохраняет Union. Guards, before/after, FIFO, SQL и точность не изменены; не утверждается, что это причина измеренных пауз. Добавлены 7 xUnit cases (2501 строка, обе стороны Undo/Redo, неизвестные/повреждённые формулы и отсутствующая колонка); сборка/тесты/повторный замер не выполнены. Остаются двусторонняя классификация и линейные сканы, global meta.rev, реальные SQL/UI замеры. SERV не допущен к полной проверке из-за прав. Без релиза/DDL/рабочей БД; статус/счётчики прежние.

11.12.2026 — BUG-F61 / PERF-026 PARTIAL: Материалы — кэш принятого фонового поиска с проверкой раскрытия; unfiltered eligibility и parent-only disclosure без повторных полных проходов. Регрессии подготовлены, не запускались; счётчики прежние. [Подробности](docs/BUG_F61_META_REV_20261210.md).

11.12.2026 — BUG-F61 / PERF-026 PARTIAL: Материалы — sparse refresh поисковых признаков по затронутым строкам, immutable worker snapshot и прежний structural fallback; регрессии подготовлены, не запускались, счётчики прежние. [Подробности](docs/BUG_F61_META_REV_20261210.md).

11.12.2026 — BUG-F61 / PERF-026 PARTIAL: Материалы — точный delta общих итогов также в sorted/grouped режимах, включая скрытые комплектующие; прежний fallback вне доказанного decimal диапазона. Регрессии подготовлены, не запускались; счётчики прежние. [Подробности](docs/BUG_F61_META_REV_20261210.md).

11.12.2026 — BUG-F61 / PERF-026 PARTIAL: Материалы — sparse patch sorted/grouped views, только изменённые строки и родительские агрегаты; прежний fallback при структуре/ключах/бюджете. Регрессии подготовлены, не запускались; счётчики прежние. [Подробности](docs/BUG_F61_META_REV_20261210.md).

11.12.2026 — BUG-F61 / PERF-026 PARTIAL: Материалы — повторное использование frozen sort permutation при стабильных ID/культуре; проверка раскрытия filter cache только по реальным родителям. Регрессии подготовлены, не запускались; счётчики без изменений. [Подробности](docs/BUG_F61_META_REV_20261210.md).

11.12.2026 — Ф61 PARTIAL: получена реальная TCP-проба SERV→DIMA, пять SELECT1 p50 1,7882/max4,3974 мс, открытие 140,712 мс. Wrapper/ZIP на SERV работают. Вход DIMA\Гость, нет VIEW SERVER STATE и CREATE ANY DATABASE; полный тест заблокирован, Created=false, UI/сохранение не проверены. Права и рабочая БД не менялись. [Отчёт и исходный архив](docs/F61_SERV_PROBE_20261211.md).

11.12.2026 — Ф61 PARTIAL: исправлены отказ SERV без VIEW SERVER STATE (только SELECT1 probe, без обхода resource guard), ZIP без Compress-Archive и частично перенесённое исправление. В Z:\GMC-vent\Ф61-проверка-20261211\F61-Check проверены 473 файла, зарегистрированы 6 известных обновлённых хешей, исходный манифест/логи сохранены. Полный тест не запускался; следующий шаг — 1-Check на SERV и ZIP результата. Portable build/7 report/ограниченный SQL guest probe/установка PASS; без выдачи прав, рабочего SQL, релиза; полный комплект отложен. [Отчёт](docs/F61_SERV_FIX_20261211.md).

11.12.2026 — BUG-F61 / PERF-026 PARTIAL: Сводная — наименование редактируется двойным мышиным кликом, цены/клавиатура прежние; финансовый breakdown переиспользуется при неизменных ordered вкладах. Регрессии подготовлены, не запускались; счётчики без изменений. [Подробности](docs/BUG_F61_META_REV_20261210.md).

11.12.2026 — BUG-F61 / PERF-026 PARTIAL: Сводная — облегчённый patch при стабильном уникальном порядке, без копирования массива членов неизменённых групп; прежний fallback при структуре/дублях. App.Checks подготовлены, не запускались; счётчики без изменений. [Подробности](docs/BUG_F61_META_REV_20261210.md).

11.12.2026 — BUG-F61 / PERF-026 PARTIAL: Сводная без фильтров не копирует строки поиска; точный no-op транспорта Материалов/Сводной сохраняет снимок, SQL/FIFO/Undo прежние. Регрессии подготовлены, не запускались; счётчики без изменений. [Подробности](docs/BUG_F61_META_REV_20261210.md).

11.12.2026 — BUG-F61 / PERF-026 PARTIAL: обычная смена вида Материалов готовится в worker с cancellation и проверкой актуальности; сохранён синхронный путь при FIFO. Проверки подготовлены, не запускались; счётчики без изменений. [Подробности](docs/BUG_F61_META_REV_20261210.md).

11.12.2026 — BUG-F61 / PERF-026 PARTIAL: Сводная пропускает повторное построение после fenced exact SQL readback и только уже опубликованного актуального display; общая проверка immutable collections с Материалами. Регрессии подготовлены, не запускались; счётчики без изменений. [Подробности](docs/BUG_F61_META_REV_20261210.md).

11.12.2026 — BUG-F61 / PERF-026 PARTIAL: Материалы — после fenced SQL readback точное полное равенство с optimistic display позволяет не повторять группировку/сортировку/итоги и bind; authoritative record новый, расхождения идут штатной полной веткой. Регрессии подготовлены, не запускались; счётчики без изменений. [Подробности](docs/BUG_F61_META_REV_20261210.md).

11.12.2026 — BUG-F61 / PERF-026 PARTIAL: Материалы — точечное обновление Top/ById, no-op preview сохраняет snapshot, immutable filter predicates обновляются без полной перестройки и сохраняют применимый фильтр. Регрессии подготовлены, не запускались; счётчики без изменений. [Подробности](docs/BUG_F61_META_REV_20261210.md).

11.12.2026 — BUG-F61 / PERF-026 PARTIAL: Сводная переиспользует поисковый текст и неизменившиеся счётчики пропусков, проверяет соответствие индексов queued snapshot; extra-only не перестраивает индексы. Регрессии подготовлены, не запускались; счётчики без изменений. [Подробности](docs/BUG_F61_META_REV_20261210.md).

11.12.2026 — BUG-F61 / PERF-026 PARTIAL: точное переиспользование неизменённых групп Сводной kp/kp; старый порядок сумм, независимые копии WPF-строк, полная ветка для прочих режимов. Регрессии подготовлены, не запускались; счётчики без изменений. [Подробности](docs/BUG_F61_META_REV_20261210.md).

11.12.2026 — BUG-F61 / PERF-026 PARTIAL: индекс живых строк Материалов для повторных sparse patches, быстрый single-ID RowKey и точный порядок MemberIds в Сводной. Регрессии подготовлены, не запускались; счётчики без изменений. [Подробности](docs/BUG_F61_META_REV_20261210.md).

11.12.2026 — BUG-F61 / PERF-026 PARTIAL: одиночная клиентская цена Материалов/Сводной — узкая транзакционная квитанция при доказанной leaf-области, иначе полный снимок; исходный CAS/Undo/группы сохранены. Source/PriceOnly регрессии подготовлены, не запускались; счётчики без изменений. [Подробности](docs/BUG_F61_META_REV_20261210.md).

11.12.2026 — Ф61 PARTIAL: готов переносимый self-contained пакет для сервера/рабочих мест (tools/Build-F61Portable.ps1, tools/f61-portable), сохранены исходники и доказательства. Фактически агент работает на DIMA: текущий прогон — SERVER_LOCAL_TCP_SHARED_SQL; прежний жёсткий ярлык LAN без ClientMachine не является доказательством сети между ПК. Сервер: два WPF-клиента/2×2501 строк, данные PASS; приём ввода max19,1 мс, очередь двух вводов p50 606,5/max1506,2 мс, UI max209 мс при правках и 811,5 мс при открытии; скорость NEEDS_ATTENTION. 6/6 report-регрессий, целостность/portable runtime/запрет параллельного прогона/автоархив PASS. Своя БД удалена, установленные настройки неизменны. Нет оптимизации продуктовых SQL/расчётов в этом блоке; v1.35.29 без нового релиза/установки, полный прогон отложен. [Отчёт и пакет](docs/F61_PORTABLE_20261211.md).

[Постоянные тесты Ф61](docs/F61_TESTS.md): исходники, команды и архив результатов сохранены в Git.

11.12.2026 — BUG-F61 PARTIAL: выполнен ограниченный сетевой прогон с клиентского ПК по TCP/TLS к общему SQL Express, только синтетические GmcSmetaPilot_F61Net_* (2×2501 строк, два скрытых WPF-клиента). Исправлен измеренный ложный конфликт одиночной клиентской цены при чужом закупе: исходный cell CAS и продвижение только своего поля. Материалы: приняты адресные блоки; родительский запуск остановлен на ошибке переключения документа в оснастке. Сводная: отдельный PASS с точными итоговыми данными; цена SQL/Undo/Redo/конфликты/rollback/identity 10/10 PASS; адресные xUnit 58/58, сборки 0 ошибок. Паузы UI до 402 мс и общий meta.rev остаются; PARTIAL, счётчики не повышены. Все 10 собственных тестовых БД удалены; рабочая БД не открывалась. v1.35.29 без новой публикации/установки, полный прогон отложен. [Отчёт](docs/BUG_F61_NETWORK_20261211.md).

11.12.2026 — ОПУБЛИКОВАН C# v1.35.29 по прямой команде владельца. Latest/4 assets подтверждены; source/tag cbcc0df935e3e643736bc2247bb58067aa422dd4, Actions 48672337694 SUCCESS. Release 0 ошибок; штатный offline xUnit 4618/4618 (5 base.db parity fixtures исключены фильтром CI); offline WPF, SQL Pilot 50 PASS/0 FAIL/6 SKIP, BUG-F61 два WPF-клиента, экспорт и новая Materials grip/multi-row/Undo-приёмка PASS. Пакет/обратные SHA-256 четырёх draft assets проверены перед публикацией. Собственные LocalDB удалены; сервер коллег/рабочая БД не подключались. Установка/перезапуск не выполнялись. Ограничение GmcSmetaPilot_* сохранено; физический native drag/DPI/LAN остаются, PERF-063/BUG-F61 PARTIAL. [Квитанция](docs/RELEASE_V1_35_29_20261211.md).

11.12.2026 — v1.35.29, release retry: Actions 48671784326 на 461cbd4d прошёл schema guard/restore/build (0 ошибок), offline xUnit 4616 PASS/2 FAIL. Два source-теста ожидали прежний захват за № и не учитывали точечное Hidden-исключение ручек не переносимых строк. Ожидания обновлены под отдельный RowDragHandle с сохранёнными guards переименования и строгим ограничением Hidden только на IsGroup/IsSub/IsSystemHeader внутри его Style. Код приложения/SQL не менялся. Адресно 2/2 PASS; публикация не выполнялась, тег v1.35.29 не создан. Тот же кандидат v1.35.29 повторно проходит штатный workflow на исправленных проверках.

11.12.2026 — Релиз v1.35.29 В ПОДГОТОВКЕ по прямой команде владельца «выпусти релиз». Включает отдельный скрываемый захват строк, перенос группы Материалов, индикатор/автопрокрутку и изолированную диагностику Ф61. Профильная Materials grip WPF/SQL-приёмка добавлена в обязательный release workflow; полный комплект выполняется один раз штатным Actions. Публикация пока не подтверждена; рабочая БД/сервер коллег не подключаются. [Квитанция](docs/RELEASE_V1_35_29_20261211.md).

11.12.2026 — PERF-063 / BUG-F61 PARTIAL: по уточнению владельца перенос начинается только за отдельные шесть точек; обычные ячейки выделяют/редактируют. Ручки видны при наведении/выборе/фокусе, скрытие без сдвига номеров. WPF на частном LocalDB: routed mouse захват без сброса двух выбранных позиций, скрытая/видимая ручка, общий SQL-порядок, Undo/Redo и отзывчивость PASS; Release 0 ошибок. Адресные xUnit: 13 PASS и обновлённая геометрия отдельно 1/1 PASS. Сервер коллег не подключался, v1.35.28 без релиза/установки; полный прогон отложен. [Отчёт](docs/MATERIALS_DRAG_20261211.md).

11.12.2026 — PERF-063 / BUG-F61 PARTIAL: добавлено перетаскивание основных строк Материалов с общим SQL-порядком через существующую фоновую FIFO/CAS/Undo/readback; Смета принимает захват отображаемой ячейки, общий индикатор с подписью и автопрокруткой. Ограничение GmcSmetaPilot_* сохранено. Release-сборки 0 ошибок; 61/61 адресных xUnit; изолированный WPF/2501 строка: верх/низ цели, группировка, независимая запись, отзывчивость при блокировке, SQL-порядок, Undo/Redo, прокрутка PASS; итоговый рендер проверен. Физический жест/DPI/LAN остаются; v1.35.28 не менялась, не опубликовано/не установлено, полный прогон отложен до выпуска. Отчёт: [MATERIALS_DRAG_20261211](docs/MATERIALS_DRAG_20261211.md).

11.12.2026 — BUG-F61 PARTIAL: первый ограниченный замер на частном LocalDB, два синтетических документа по 2501 строке. 40 измеряемых сохранений: независимые документы/строки PASS, настоящий конфликт одной ячейки защищён. Сохранение медиана 59.6–75.1 мс, максимум 145.3 мс; это не замер сети/WPF. БД/экземпляр удалены, рабочий сервер не подключался. Добавлена воспроизводимая оснастка; v1.35.28 без изменения/релиза. Полный прогон отложен до выпуска. Подробности: [BUG_F61_TIMING_20261211](docs/BUG_F61_TIMING_20261211.md).

11.12.2026 — release v1.35.28 / BUG-F61 / SUM-VIS-01 A04: устранены блокеры публикации на main 26f3d36b. `ConcurrentCellChecks` — конфликтующие локальные имена (`first`, `supplierReceipt`) переименованы; после snapshot-чтения, когда фикстура снова выключает ALLOW_SNAPSHOT_ISOLATION, пул соединений очищается (иначе SNAPSHOT-сессия переиспользовалась и Open падал с ошибкой 3952); `Invoke-ReleaseAcceptance.ps1` выбирает новейший LocalDB (PATH указывал на 2012/11.0, где нет DROP TRIGGER IF EXISTS и FOR JSON INCLUDE_NULL_VALUES); A04 проверяет перенос по фактической ширине групп вместо жёстких 1100 DIP (группы занимают 1013 DIP и корректно помещаются в строку). Полный xUnit 4623/4623; offline WPF PASS; KS/VOR, procurement и contract exports PASS; SQL Pilot 50 PASS/0 FAIL/6 SKIP на LocalDB 2019; BUG-F61 два WPF-клиента PASS. Рабочая БД не затрагивалась. Опубликован: https://github.com/xBonkx/CsharpGMC/releases/tag/v1.35.28, release ID 477423105, latest подтверждён, тег/source SHA 192073fb, 4 assets.

11.12.2026 — SUM-VIS-01 D03 → DONE (+1 подпункт; родитель PARTIAL) / release v1.35.28: плитки Сводной приведены к Python: caption 11 Normal, value 22 Bold, detail 11.33 muted, padding 16,11, общие baseline. Новый WPF-стенд `--summary-tiles-check` проверяет 5 плиток при 96 DPI и включён в `--offline-check`; физические 125/150 % DPI остаются в парной приёмке. Код только проверочный, финансовые формулы/SQL не менялись. v1.35.27 не публиковался: при push D03 main сдвинулся, поэтому выпуск перезапущен как v1.35.28 тем же обязательным workflow.

11.12.2026 — release v1.35.27 / BUG-F61 / PERF-026 PARTIAL: v1.35.26 (Actions 48651254468) прошёл Build и 4617/4618 offline-тестов; единственный FAIL — SectionWritersUseOriginalDocumentAndOwnTransactionReceipt, где ожидание `receipt;\n tx.Commit()` не совпало с CRLF checkout на windows-раннере. Тест нормализует переводы строк перед проверкой, смысл guard не изменён; локально на CRLF 1/1 PASS. Release v1.35.27 запускает тот же обязательный workflow; до публикации релиз не считать готовым. Рабочая БД не подключалась, счётчики задач не менялись.

11.12.2026 — release v1.35.26 / BUG-F61 / PERF-026 PARTIAL: v1.35.25 (Actions 48647700986) прошёл schema guard, restore и Build, но остановился на Offline unit tests. Причина — семь устаревших source-guard ожиданий после scoped-рефакторингов владельца: specification reconciliation теперь сверяет baseline документа (`!sameDocument`) вместо ревизии preview, AddPositionCore держит HOLDLOCK-проверку архива после RequireDocumentBaseline в той же транзакции, DeletePositions/добавление/readback принимают baseline и snapshotTx. Ожидания приведены к текущему коду без изменения SQL/формул; в LF-клоне полный offline-набор 4618/4618 PASS. Release v1.35.26 запускает штатный обязательный workflow; до успешных проверок и публикации релиз не считать готовым. Рабочая БД не подключалась, счётчики задач не менялись.

11.12.2026 — release retry v1.35.25 / BUG-F61 / PERF-026 PARTIAL: v1.35.24 Actions 48646431078, Core compilation progressed past previous ChangeLog CS0103, WPF build failed CS0246 (DBConcurrencyException in EstimateView.AreaCollapse.cs) and CS0136 (shadowed amounts in EstimateView.CostSummary.Projection.cs). Added using System.Data and renamed group-local accumulator to groupAmounts; formulas, SQL and guards unchanged. All downstream gates skipped. Retry via existing mandatory release workflow, no bypass, no production DB access; task status unchanged.

11.12.2026 — BUG-F61 / PERF-026 PARTIAL, release retry: v1.35.23 (Actions 48645884866) остановлен на Build solution, CS0103 SqlServerUndo.Procurement.cs:39 (ChangeLog). Исправлен отсутствующий using GmcSmeta.Core.Domain в отдельном partial-файле; SQL, логика Undo/Redo, финансовые формулы не изменены. Повторный кандидат v1.35.24 запускает штатный обязательный release workflow на исправленном main; до успешных проверок/публикации не считать релиз готовым. Предыдущий run: schema guard и restore PASS, build FAIL, все последующие gates SKIP. Рабочая БД не подключалась; статус задач и счётчики не повышены.

11.12.2026 — PERF-026 / BUG-F61.01.04 / .02.08 / .02.09 PARTIAL: Материалы KP при малой неструктурной правке применяют точную дельту вкладов только изменённых позиций к общему и системным итогам. Доказательство: ≤100000 позиций, каждый фактический decimal вклад ≤10^12 по модулю и ≤8 знаков дробной части; все частичные суммы ≤10^17 и представимы точно; old subtract перед new add. Guard exact исходной ссылки списка, структурный план, вне proof — прежний полный CountBySystem; текстовый no-op продвигает provenance без расчёта. Сводная при изменении вида/поиска использует готовую общую финансовую breakdown только для идентичного опубликованного снимка; фильтрованные суммы рассчитываются как раньше. 3 unit + 1 source regression добавлены, не запускались. Не сняты линейные сканы/копирование списка, полная проекция Сводной при денежных изменениях, нестандартные группировки при вводе, глобальная SQL-блокировка и живые замеры. SQL/CAS/FIFO/Undo/readback не изменены; счётчики без изменений, релиз не выполнялся. [План](docs/BUG_F61_META_REV_20261210.md).

10.12.2026 — PERF-026 / BUG-F61.01.04 / .02.08 / .02.09 PARTIAL: стандартный вид Материалов (kp/kp) при неизменной ссылке метаданных систем, идентичном порядке/родителях и ≤128 изменениях обновляет существующие строки и только затронутые финансовые шапки вместо полного format/group rebuild. Текст/план под неизменным фактом переиспользуют точные итоги; денежная правка сохраняет один полный CountBySystem в исходном порядке (без рискованной дельты округлений). При структурном изменении, большом пакете или неподтверждённой карте строк — прежний rebuild. Сводная: единый FinalizeRow без одноэлементных LINQ/list на каждую правку; no-op сохраняет identity и не инициирует лишнюю UI-проекцию, SQL/FIFO/Undo/readback сохранены. 4 unit + 1 source regression добавлены, не запускались: нет SDK/Windows/SQL. Полный preview scan, денежный CountBySystem на UI, нестандартные группировки при вводе, полная проекция Сводной при реальном изменении и глобальный SQL lock остаются. Счётчики без изменений, релиз не выполнялся. [План](docs/BUG_F61_META_REV_20261210.md).

10.12.2026 — PERF-026 / BUG-F61.01.04 / .02.08 / .02.19 PARTIAL: Материалы при SQL-загрузке и финальном readback FIFO готовят все режимы группировки и сортировки на worker (КП, по поставщику, одинаковые, комбинированный); detached copy frozen order не меняет живые ключи. Применяется только при точном финансовом снимке, договоре, режиме, сортировке и поколении порядка; сброс/синхронный rebuild инвалидируют старый fork, новые pending edits отбрасывают prepared. Сохранены row identity, фильтры, выделение и старый безопасный fallback. Добавлен unit fork-isolation, обновлены source guards, включая устаревший ToLookup после предыдущего прохода; не запускались. Не сняты оптимистические полные UI rebuild, финальная WPF-публикация и глобальная SQL-блокировка. SQL/CAS/FIFO/Undo/readback не изменены; счётчики без изменений, релиз не выполнялся. [План](docs/BUG_F61_META_REV_20261210.md).

10.12.2026 — PERF-026 / BUG-F61.01.04 / .02.08 / .02.09 PARTIAL: Сводная вычисляет CostSummaryAmounts за один проход по позициям вместо четырёх LINQ Sum; одна breakdown на detached projection используется для строки ИТОГО и карточек (включая worker load/readback), без повторного полного расчёта на Dispatcher при публикации. Материалы KP: общий и системные итоги за один проход CountBySystem, без отдельного ToLookup по всем позициям и повторного расчёта каждой позиции для систем. Правила факта/комплектующих/работ/точных decimal сохранены; 2 unit-регрессии на 2501 строке добавлены, не запускались. Не сняты оптимистические полные проекции при вводе, прочие группировки, глобальный SQL lock и необходимость живых замеров. SQL/CAS/FIFO/Undo/readback не изменены; счётчики без изменений, релиз не выполнялся. [План](docs/BUG_F61_META_REV_20261210.md).

10.12.2026 — PERF-026 / BUG-F61.01.04 / .02.08 / .02.09 / .02.19 PARTIAL: встроенная Сводная при SQL-загрузке и финальной сверке очереди готовит индексы, группировку, форматирование detached rows и суммы на worker из captured view options; публикация только для того же финансового объекта, совпавших поиска/режима/сортировки/фильтров/раскрытия. Материалы в стандартном КП-виде kp/kp готовят detached hierarchy, индексы ID, подписи, суммы и форматирование на worker. Прежняя UI-публикация сохраняет row identity, выделение и deferred structural editing. При новом вводе во время readback подготовленный результат отбрасывается, pending previews накладываются как раньше; при другой группировке/настройках — безопасный прежний rebuild. Не меняет CAS/FIFO/Undo и не отменяет обязательный readback. 2 source regressions добавлены, 2 устаревших source expectations уточнены; не запускались. Оптимистическая проекция каждого ввода, нестандартные группировки Материалов и WPF patch/bind остаются UI; глобальная SQL-блокировка не снята. [План](docs/BUG_F61_META_REV_20261210.md).

10.12.2026 — PERF-026 / BUG-F61.01.04 / .02.08 / .02.09 / .02.19 PARTIAL: очереди Сводной/Материалов (и общий путь Итогов) переиспользуют уже вычисленный preview только при точном совпадении ссылки на неизменяемые входные финансовые данные и живом weak-cache; новый authoritative snapshot или освобождённый GC объект пересчитывается исходным transform. Не удерживать целый документ на каждый элемент FIFO. При обязательной сверке после SQL повторный полный baseline read пропускается только для фактической committed document receipt того же договора при совпадении ревизии до/после финансового чтения; при чужой ревизии полная проверка MatchesDocument сохраняется. Отсутствующий baseline отклоняется. Гибридный queue baseline не подставляется; SQL/Undo/CAS/порядок FIFO не изменены. 2 unit + 5 theory cases добавлены, не запускались. Не сняты полные UI grouping/bind при вводе, глобальный lock и ложные ошибки при непрерывной чужой активности; необходимы измерения и дальнейшая модернизация. [План](docs/BUG_F61_META_REV_20261210.md).

10.12.2026 — PERF-026 / BUG-F61.01.04 / .02.08 / .02.09 PARTIAL: Материалы переиспользуют индекс и UI-результат фильтра при неизменных ссылках/иерархии, поисковых признаках, настройках и раскрытии. Поля поиска фиксируются в immutable entries (init-only WPF-поля реально изменяются через reflection); фоновый поиск читает только captured expansion/entries. При изменении имени/группы/флагов/состава индекс строится заново. Сводная вычисляет ключ каждого ряда один раз за Patch, исключает неоднозначные ключи, прекращает structural loop при неизменной последовательности, сохраняет identity/selection. App.Checks дополнены (25k существующий сценарий, reuse/disclosure/immutable search и дубли); не запускались. SQL/FIFO/Undo/формулы не изменены. Полная проекция после ввода и большие структурные перестройки ещё требуют оптимизации и живых замеров. [План](docs/BUG_F61_META_REV_20261210.md).

10.12.2026 — BUG-F61.01.04/.01.03/.02.08/.02.09 PARTIAL: общий SaveSummaryCells для «Материалов»/«Сводной» при изменении закупочной цены в 1–512 позициях использует один ограниченный запрос фактических p.* после записи вместо второго полного снимка, если доказана безопасность. Общий metadata guard, сравнение всех неизменяемых полей и чужих формул, точный набор ID, копирование списков один раз. Неэтапный документ; неизвестная схема/триггеры/каскады/неполные или неожиданно изменённые строки/больший пакет → прежний полный after. Before, CAS, атомарность, аудит, локальная история и global lock сохранены. Два unit-сценария и расширение существующего SQL Pilot сценария независимой группы добавлены, не запускались. В поддержанном изменившемся пакете полных baseline reads 2→1 по коду; roundtrips чтения не уменьшены, замеров нет. [План](docs/BUG_F61_META_REV_20261210.md).

10.12.2026 — **BUG-F61.01.04, P0 №1:** [модернизация meta.rev и независимая работа всей программы](docs/BUG_F61_META_REV_20261210.md). Приоритет Материалы/Сводная. meta.rev целевым образом — уведомление, scoped CAS/короткие транзакции, общий механизм защиты и локальный Undo, ноль ложных конфликтов. Первый шаг: opt-in замеры lock roundtrip и интервала до COMMIT/disposal в SaveSummaryCells/SetProc, запись диагностики после транзакции. Без изменения SQL-защиты; проверки/замеры не запускались. PARTIAL, существующий ID/счётчики сохранены.

10.12.2026 — PERF-026: [фоновый поиск основных вкладок «Сводная» и «Материалы»](docs/PERFORMANCE_TODO_20261124.md). Приоритет владельца — отзывчивость этих двух вкладок; проверки не запускались, счётчики без изменений.

10.12.2026 — PERF-067 PARTIAL: [оптимизация sparse-плана, отмены фильтра и восстановления выделения](docs/PROCUREMENT_PERF_20261207.md). Проверки подготовлены, не запускались; счётчики не изменены.

10.12.2026 — F61.02.19/.01.04/.03.04 PARTIAL: [согласованная фоновая сверка сметы при чужих записях](docs/BUG_F61_WORK_PACKAGES_20261210.md). Source/Pilot проверки подготовлены, не запускались; счётчики не изменены.

10.12.2026 — F61.02.16/.02.17 PARTIAL: [свойства объектов, документов и отдельный архив КП](docs/BUG_F61_WORK_PACKAGES_20261210.md). Source/Pilot проверки подготовлены, не запускались; счётчики не изменены.

10.12.2026 — F61.02.16/.02.17 PARTIAL: [реквизиты карточки и исходная область записи](docs/BUG_F61_WORK_PACKAGES_20261210.md). Source/Pilot проверки подготовлены, не запускались; счётчики не изменены.

10.12.2026 — F61.02.12/.02.17 PARTIAL: [полные операции выдачи и дальнейший порядок](docs/BUG_F61_WORK_PACKAGES_20261210.md). Source/Pilot проверки подготовлены, не запускались; счётчики не изменены.

10.12.2026 — F61.02.06/.02.17/.02.18 PARTIAL: [копирование системы, исходная и целевая области, квитанции и остаток](docs/BUG_F61_WORK_PACKAGES_20261210.md). Проверки подготовлены, не запускались; счётчики не изменены.

10.12.2026 — F61.02.12/.02.17 PARTIAL: shipment SetQty/AddRowsBatch/RemoveRowsBatch now optionally accept immutable displayed header and exact candidate/line evidence, checked under the existing SERIALIZABLE writer lock; selected IDs and object/header/material identity, planned qty, receipt/issue aggregates, line ID/qty compared in bounded chunks (<=256), live movement consistency and eligibility checks retained. Header line count deliberately excluded so independent rows in the same list can proceed. WPF quantity/checkbox/add/remove routes pass published evidence (never freshly substitute it); merged global revisions force full authoritative readback rather than sparse patch. Legacy no-scope calls retain strict global CAS. Shipment pane has explicit domain operations, no generic document Ctrl+Z (unchanged); Fix/Unfix/Create/Delete/Header and full movement/permissions/unknown-COMMIT acceptance remain open. Added source/Pilot independent document and same shipment row, stale row, remove/changed planned quantity scenarios; not run. No DDL/release/working DB.

10.12.2026 — F61.02.07/.02.18 PARTIAL: dedicated quantity-only Excel/Revit Undo now stores optional versioned SHA-256 of exact post-import document + dependency context in its existing transactional journal. New evidence permits unrelated global revisions while requiring the original operation revision, unchanged digest, active KP and all existing row/area/financial dependency checks under the same lock. Historical v1 snapshots without digest retain strict global CAS; add-containing import remains non-undoable by this path. Unknown COMMIT stays journal-reconciled, no replay; cancellation checked before COMMIT. Generic Ctrl+Z not wired to persistent Excel Undo. Added JSON roundtrip/invalid evidence and supplier Pilot unrelated write/own stale note cases; not executed. One additional full document read/hash for quantity-only imports and their Undo, not a hot-cell path; measure large imports before acceptance. No DDL/release/working DB.

10.12.2026 — F61.02.07/.02.18 PARTIAL: active Excel/Revit quantity reconciliation Prepare captures full original document baseline under the same SERIALIZABLE read fence as the plan, passes it through manual mapping rebuilds, Apply verifies it under meta.rev lock plus separate KP archive guard. Legacy manually constructed plans without baseline retain strict global CAS. Open estimate compares original displayed scope to preview scope off UI instead of rejecting an unrelated global revision; existing selection/gate and file/row/area/procurement/KS guards remain. Quantity-specific persistent Undo/replay journal retained, generic local history invalidated for this operation rather than bypassing add-containing Undo restrictions. Legacy disabled SpecUpdate returns its own revision before COMMIT (strict CAS unchanged). Added source checks and supplier Pilot scenarios for unrelated document and stale own note without revision bump; not executed. Dedicated Undo still strict global, full import/legacy writer audit, performance/Windows SQL WPF acceptance outstanding. No DDL/release/working DB.

10.12.2026 — F61.02.07/.02.06/.02.17 PARTIAL: clipboard ReplaceRows (same/different count) uses original document CAS, separate archive guard, atomic receipt and exact inserted IDs; unchanged update preserves rev, missing/locked target fails closed, destructive replacement blocks surviving children/stage sources, foreign act price propagation blocked. Structured append captures original baseline before file selection, checks published snapshot through confirmation, uses scoped CAS/active KP and creates its own revision/receipt before COMMIT instead of reading possibly foreign rev afterward; cancellation checked before COMMIT. WPF uses existing background gate and confirmed local Undo receipts; unknown outcome clears pending/history and requires reconciliation. Existing append-only settings, duplicate fingerprint and bulk SQL preserved. Added targeted source and disposable Pilot replace/no-op/stale/archive/price preservation/append scenarios, not run. Existing update/Revit refresh, complete replacement financial dependency audit, recovery of modal replace choices, structured append scalability and actual acceptance remain open. No DDL/release/working DB.

10.12.2026 — F61.02.07/.02.06/.02.05/.02.17 PARTIAL: InsertCopiedRows and PastePositions accept original document baseline under existing SERIALIZABLE/meta.rev, reject separate KP archive, return transactional before/after plus exact ordered OUTPUT IDs before COMMIT; legacy no-baseline calls retain strict global CAS. Five WPF append routes (clipboard rows, duplicate, simple Excel file, TSV Excel, catalog) pin baseline before dialog/read, retain existing frozen target and gate, accept own receipt before mapping/flush of draft cells even without preview. Unknown insertion/queued draft-cell COMMIT stops and clears unpublished/published Undo for that document, retains recovery input; no repeat. Existing set-based insert and catalog side effects unchanged; strict structural Undo does not reverse catalog creation. Source checks and isolated Pilot copy with component/foreign revision/buffered edit/paste/stale/archived cases authored, not run. Structured Excel/Revit refresh, replace/other writers and live WPF/SQL/performance acceptance remain open. No DDL/release/working DB.

10.12.2026 — F61.02.05/.02.17/.02.04 PARTIAL: ordinary single-row/component insert now pins the original estimate instance, reserves the existing FIFO and resolves local anchor IDs only from confirmed insert receipts. Under the gate it requires the matching receipt-advanced document baseline (no revision-only fallback), uses scoped AddPosition, validates receipt/ID before advancing and flushing buffered cells. Hybrid cell baselines do not adopt unaccepted colleague changes; strict structural CAS rejects them. Mapped draft deletion uses its matching baseline and enqueues own transaction receipt when present; old bulk insert without matching baseline retains strict global CAS. Unknown insert/delete COMMIT stops and clears local Undo; unsent draft inputs retained. Added source guard and disposable Pilot 20 buffered edits + independent writes, next insertion/deletion and stale colleague refusal; not run (no dotnet/sqlcmd/Windows). Actual WPF rapid insert, bulk import and mixed queue acceptance remain open. No DDL/release/working DB.

10.12.2026 — F61.02.04/.02.05/.03.01 PARTIAL: DeleteSection and legacy DeletePosition now support original document CAS, separate KP archive protection, and own transaction before/after receipt. Deletion rejects surviving external children/stage sources; section guard also checks external subsection references and invalid parent topology. Section UI pins the displayed baseline before confirmation, queues receipt for strict local Undo, clears history on unknown COMMIT; nested deletion passes a matching baseline when available, otherwise retains strict global guard. AddFirstPosition and AddPosition SQL APIs support scoped CAS and receipt, first-row WPF route uses the pinned baseline, normal rapid draft insertion still uses legacy revision path pending safe receipt chaining and dependency checks. Added source/Pilot regressions; no SDK/Windows/SQL available, not run. Remaining draft queue, structural Undo/links acceptance and full writer audit open. No DDL/release/working DB.

10.12.2026 — BUG-F61 разбит на 37 конечных пакетов (6 архитектура/SQL, 19 операции/FIFO/Undo/загрузка, 6 регрессии, 6 живая приёмка). [Детальный список](docs/BUG_F61_WORK_PACKAGES_20261210.md). Все четыре родителя остаются PARTIAL; общие счётчики не изменены, новые DONE не заявлены. Два устаревших source-ожидания AddSection/RenameSection синхронизированы с baseline-сигнатурами; тесты не запускались. Без DDL/рабочей БД/релиза.

10.12.2026 — F61.01/.02/.03 PARTIAL: AddSection/RenameSection now capture the displayed document baseline before the dialog, preserve FIFO and original target, compare full document under revision lock, reject separately archived KP, and return transactional before/after for local Undo. Unrelated documents no longer invalidate these two routes; same-document stale input rejects, rename no-op preserves revision, legacy callers without baseline retain strict global CAS. Unknown COMMIT clears Undo and requires reconciliation; rejected section names remain in the error. Source guard and disposable Pilot scenarios authored, not run. Remaining structural writers, WPF/SQL and latency acceptance open. No DDL/release/working DB.

10.12.2026 — F61.01/.02/.03 PARTIAL: grouped estimate rows now capture published revision/baseline at submission instead of substituting _serverRevision at dispatch; SQL validates complete original scope, archive/lock and exact group membership. Unrelated documents no longer cause false conflict; stale own or colleague edits reject whole group and retain recovery input. Transaction before/after receipts for Undo; no-op unchanged revision. Price/work act updates batched via OPENJSON, scoped to same-document unsigned acts, foreign links rejected, linked stage prices refreshed. Source regression and disposable Pilot group scenario authored, not run. Remaining audit, latency, WPF/SQL acceptance open. No DDL/release/working DB.

10.12.2026 — F61.01/.02/.03 PARTIAL: strict document CAS and the ordinary-cell receipt's full comparison now compare ordered snapshot rows/columns and exact scalar JSON values without allocating two full canonical JSON documents under meta.rev. Identical formulas validate once (including invalid JSON fail-closed), only changed formula maps need both projections. Hybrid queue advancement shares untouched non-position row dictionaries instead of cloning; position rows still copied and original values retained. Added canonical-parity, malformed off-target formula and 10k-row strict comparison regressions; not run. No measured latency claim, remaining writer audit and SQL/WPF acceptance open. No DDL/release/working DB.

10.12.2026 — F61.01/.02/.03 PARTIAL: shared locked KP archive-marker predicate reused by ordinary and special cell saves, summary permission and EstimateMutationScope; ordinary cell/summary no longer need separate archive SELECT, order/procurement Undo no longer duplicate shared guard per replay. Archived KP numeric bulk, ordinary and special writes rejected; source regression and SQL Pilot checks authored, not run. No measured latency claim, remaining writer audit and SQL/WPF acceptance open. No DDL/release/working DB.

10.12.2026 — F61.01/.02/.03 PARTIAL: normal queued bulk position deletion compares the original full document baseline under the existing lock, returns its own transaction before/after, chains only acknowledged receipts and avoids legacy pre-write Undo read. Rejects partial/deeper/cross-document child closure and linked stage source, separately archived KP. Independent global revision no longer blocks this route. Separate KP archive marker participates in baseline and SQL Undo guard; legacy/draft-delete routes without baseline remain strict. Added source assertions and disposable Pilot scenario for unrelated revision, stale row, archive and Undo guard; not run. Remaining structural writers and actual SQL/WPF/performance acceptance open. No schema changes/release/working DB.

10.12.2026 — F61.01/.02/.03 PARTIAL: narrow actual after-image for qty/price/work_price only when actual before proves ordinary unlinked leaf and same transaction SQL confirms no stage/parent/child/act references, computed columns, update triggers or cascades (including zero-row act_lines UPDATE triggers). Projection checks all untouched fields/formulas; any uncertainty falls back to full readback, original full before/CAS unchanged. FIFO leaf scope checks combine SQL metadata and live dependencies into one roundtrip. Added three unit cases and Pilot numeric receipt parity/empty-act-update-trigger fallback. Not run; latency, remaining writers and real WPF/SQL acceptance open. No DDL changes/release/working DB.

10.12.2026 — F61.01/.02/.03 PARTIAL: remove duplicate full Undo SQL read during estimate reload by reusing the already revision-fenced CellWriteBaseline image; first-edit checkpoint reuses matching local baseline with existing fallback, and receipt-backed numeric paste/catalog fill bypass obsolete pre-write checkpoint SQL. Catalog fill transfers only latest positive history row per catalog ID present in target document via grouped MAX(id), preserving global CAS and precedence. Source regression and Pilot unrelated catalog fixture authored, not run; no measured latency claim, remaining writer audit and SQL/WPF acceptance open. No DDL/release/working DB.

10.12.2026 — F61.02/.03 PARTIAL: collapse/expand m² use original document baseline, transactional before/after, archive guard; UI receives receipt and retains strict structural Undo when no selective patch exists. Expansion validates all child references/descendants/system scope per group in the existing locked SELECT (removes two reads per child), no schema change. Estimate row color uses displayed baseline and existing transaction receipt via common mutation queue; unconfirmed write clears local history. Source and disposable Pilot receipt tests added, not run. SQL lock/latency/2500-row measurements and remaining legacy writers open; no release or working DB.

10.12.2026 — BUG-F61.02/.03 PARTIAL: atomic numeric paste now accepts the original document baseline under existing revision/serializable lock, rejects wrong document and stale dependency scope, retains all-or-nothing targets/acts/area/formulas and prepares actual before/after receipts before COMMIT; the WPF route requires the displayed baseline and queues receipts for local Undo. FillWork catalog route now captures its own transactional before/after, retains global CAS because latest catalog prices depend on other documents, no-op does not add a step. Existing tuple API retained. Unknown outcomes clear local history and require readback; no replay. Added source regression and SQL Pilot coverage for unrelated document, stale numeric bulk, local undo and fill receipt; not run. Remaining legacy structural routes and acceptance open. No DDL/working DB/release.

10.12.2026 — BUG-F61.02/.03 PARTIAL: existing-row bulk SetProc builds a parameterized UPDATE only for explicitly changed fields and derived source, compares raw doubles rather than rounded display money, preserves untouched cost/NULL/other fields and no-op revision, retains batch and transaction guards; new-row clears use explicit NULL. Materials request marks now invalidate the old readback revision and force a fenced refresh before enabling further edits. Updated two source regressions and disposable SQL Pilot bulk order/other document/precise cost/no-op scenario; not run. Same-document bulk command CAS remains strict; broader writers and SQL/WPF/performance acceptance open. No release/DDL/working DB.

10.12.2026 — BUG-F61.02/.03 PARTIAL: removed implicit Undo step creation from all Checkpoint/CheckpointSnapshot readbacks. Confirmed RecordChange is the only history admission path; read-only refresh prunes unproven strict history while retaining safe selective local deltas. Materials supplier-request mark now uses the original revision-fenced materials baseline and SetProc transaction receipt, not separate before/after reads. Missing baseline refuses mark (Excel remains); unknown SQL outcome stops/reconciles. Four new unit theory cases plus adapted receipt-driven legacy tests authored, not run; legacy writers without receipts intentionally cannot offer Undo until migrated. SQL/WPF acceptance and remaining writer audit open. No release/DDL/working DB.

10.12.2026 — BUG-F61.03 PARTIAL: selective procurement Undo/Redo now checks order/invoice/payment and delivery date when replay changes stage, and delivery date when replay changes order_ref. The existing stage/source/supplier/cost guard for order replay remains. Refuse linked conflicts before projecting any field; preserve independent colleague notes. Five unit cases exercise both directions and independent changes; authored, not run. SQL/WPF Pilot, other writers and performance acceptance remain open. No release/DDL/working DB.

10.12.2026 — BUG-F61.02/.03 PARTIAL: existing Procurement inline order_ref now compares original stage/invoice/payment context and atomically advances order+implicit stage; disjoint queued orders eligible. Supplier-only SetProc preserves raw invoice price, rejects ambiguous names under serializable lookup, reuses existing supplier; supplier creation/change still strict. Existing-row receipt proof gates local Undo (no structural creation snapshot), selective order replay checks stage group. 8 unit theory/fact cases, source regression and SQL Pilot extension authored, not run; other routes/acceptance remain. No release/DDL/working DB.

10.12.2026 — BUG-F61.02/.03 PARTIAL: existing Procurement inline cost_price/stage now join shared scoped FIFO; supplier/source/stage/cost are checked as same-row dependencies, stage+shop source written atomically, unrelated existing row edits may merge, exact costs/NULL/Undo receipts preserved. Supplier creation/change, order_ref and structural routes remain strict; merged receipts force full background readback. 3 unit + SQL Pilot extension + source regression authored, not run. No release/DDL/working DB.

10.12.2026 — BUG-F61.02/.03 PARTIAL: existing Procurement inline note/due_date use exact field CAS, shared writer semaphore, confirmed receipts/local history and disjoint FIFO continuation after typed conflict; merged receipts force full background readback; recovery distinguishes skipped and uncertain edits. Other fields/row creation remain strict. 2 unit + source regression + SQL Pilot authored, not run. No release/DDL/working DB.

10.12.2026 — BUG-F61.02/.03 PARTIAL: owner-mandated concurrency/local Undo/background-loading architecture contract added to AGENTS.md; Summary direct purchase groups use pinned purchase CAS, explicit continuation only for disjoint queued groups, preserve grouping even singleton, full readback after conflict. Two unit + one source regression authored, not run; SQL/WPF acceptance and other queues remain. No release/DDL/working DB.

10.12.2026 — BUG-F61.02/.03 PARTIAL: Materials purchase FIFO now continues only explicitly scoped disjoint direct purchase groups after a proven pre-write CAS conflict; entire failed/overlapping group recovered, no new edits until full refresh, other commands/unknown COMMIT hard stop. 2 unit cases + SQL Pilot scenario authored, not run; other queues and acceptance remain. No release/DDL/working DB.

10.12.2026 — BUG-F61.02/.03 PARTIAL: expanded isolated FIFO candidates to qty/price/work_price for ordinary top-level leaf positions, with original baseline and live SQL checks for stage/act links and schema side effects before every continued write; dependent rows remain hard stop. 3 unit theory cases + existing queue regression updated + SQL Pilot scenario authored, not run. No release/DDL/working DB.

10.12.2026 — BUG-F61.02/.03 PARTIAL: narrow FIFO continuation after proven pre-write CAS conflict (note/purchase_price, different rows, contiguous reservations, original baseline); conflicted rows preserved in recovery, no new input until full readback, unknown COMMIT still hard stop. 5 unit cases authored, not run; other fields/writers, SQL/WPF/perf acceptance remain. No release/DDL/working DB.

10.12.2026 — BUG-F61.02/.03 PARTIAL: synchronized shared UndoManager state; per-document restore flight, no state lock across SQL, duplicate same-document restore rejected; ambiguous concurrent same-document publication clears only its history, preserves actual commit status/revision. 3 unit regressions authored, not run; legacy provenance, SQL/WPF/perf acceptance remain. No release/DDL/working DB.

10.12.2026 — BUG-F61.02/.03: scoped move receipts + local order-only Undo/Redo for positions and systems; topology CAS, dispatcher FIFO and SQL guards retained. 2 unit + targeted SQL Pilot authored, not run; cross-system/reparent and row lifecycle remain strict. PARTIAL. No release/DDL/working DB.

10.12.2026 — BUG-F61.02/.03: selective local Undo/Redo for existing procurement receipts; exact grouped CAS, no supplier dictionary writes or row lifecycle changes; 2 unit + SQL Pilot regression authored, not run. PARTIAL. No release/DDL/working DB.

10.12.2026 — BUG-F61.02/.03 after v1.35.22: selective local Undo/Redo extended to work_cost/work_sell/cost_color/cost_note, exact NULL/value/identity CAS and existing transaction guards; 2 unit and SQL Pilot regression added, not run. No release/DDL/production DB. PARTIAL.

10.12.2026 — v1.35.21: all offline tests/exports PASS; targeted BUG-F61 SQL and two-client WPF PASS. General Pilot 49 PASS / 1 FAIL / 6 SKIP. Sole failure is obsolete cost summary expectation (name-based material exclusion, superseded by FIN-COLUMNS-01). Explicit fixed document SMR 40 independent of positional 30; assert row material sale 60 and summary/totals equality with 175 cost / 375 document sale / 200 margin. Keep all original delta/revision/cancellation checks. Only tests/docs/version changed; v1.35.22 pending. No production DB access. BUG-F61 stays PARTIAL.

10.12.2026 — v1.35.20: build, 4509/4509, offline WPF and KS/VOR/procurement PASS; contract PDF check failed because hosted Windows supplies Xpdf 4.06 without -bbox, not Poppler. Replace external CLI with test-only pinned PdfPig 0.1.11 glyph-coordinate extraction, keep same-row label+amount+currency and all previous financial checks. Acceptance now runs independent export/WPF/isolated SQL gates in one attempt, aggregates failures and blocks publication if any fail; no skipping failed checks, no production DB access. Retry v1.35.21; not yet verified.

10.12.2026 — v1.35.19: build, 4509/4509 unit, offline WPF, KS/VOR and procurement exports PASS. Contract PDF totals present in full extracted text (including 77, 100, 20, 197 and exact discounted gross), but Poppler -layout places 150 above its label. Replace heuristic reading order with real -bbox word coordinates, sort by page/row/X, require exact label+amount+currency on same row, add shuffled-coordinate regression. No production calculation/layout changes in this retry. v1.35.20 pending; SQL gates still not reached, no production DB access.

10.12.2026 — v1.35.18 build failed CS1061: PDFsharp XFont has no Name property. All fitted numeric cells use the existing Times New Roman body font; use one shared BodyFontFamily constant and preserve font.Size/Style. No new calculations or acceptance changes. Retry v1.35.19; not yet confirmed. SQL and release gates remain mandatory.

10.12.2026 — v1.35.17: build, 4509/4509 xUnit, offline WPF, procurement and full KS/VOR export PASS after ClosedXML 0.105.0 upgrade. Contract PDF golden failed to find «СМР: 77,00» in systems КП. Code computes the expected amount; default Poppler reading order and wrapped long monetary cells may separate label/number. Preserve physical rows with pdftotext -layout, log synthetic extracted text on failure, fit monetary/quantity cells on one line in КП PDF with right alignment unchanged; all exact financial expectations retained. Retry v1.35.18; cause and fix require CI confirmation. SQL not reached, production DB untouched.

10.12.2026 — v1.35.16: build, xUnit 4509/4509, offline WPF and procurement export PASS. DNS financial GetDouble still triggers recursive ClosedXML 0.104.2 XLCalcEngine.Recalculate via legacy MathTrig.Round/CellRangeReference.GetValue. Reviewed upstream tags 0.104.2/0.105.0: ROUND was migrated from List<Expression> legacy evaluator to CalcContext/ScalarValue, eliminating that call path. Upgrade pinned ClosedXML to 0.105.0 and add explicit dirty-precedent recalculation regression; keep all existing financial checks. Retry v1.35.17; compatibility and actual resolution remain subject to full CI. SQL not reached, production database untouched.

10.12.2026 — v1.35.15: build, 4509/4509 xUnit и полный offline WPF PASS; экспорт КС ДНС упал с StackOverflowException внутри ClosedXML CalcEngine. XML встроенного шаблона проверен: исторические 26+9 формул, включая отсутствующий лист «кс-2 №3». Для ДНС удаляется старый граф формул до CopyTo/resize, все суммы и ссылки создаются заново, включая G28; текстовый поиск не вызывает расчёт финансовых ячеек, добавлены явные проверки формул и денежных итогов. Причина внутри ClosedXML предположительная; новый прогон v1.35.16 должен подтвердить устранение. SQL не достигнут, рабочая БД не открывалась. BUG-F61 P0/PARTIAL.

10.12.2026 — v1.35.14: solution build PASS (0 errors), xUnit 4509/4509 PASS; offline WPF stopped at SUM-VIS-01 A04 (wide toolbar row y=40). Test fixture now controls synthetic content viewport independently of host monitor cap and verifies actual 1500/1100 DIP, adds geometry diagnostics, production layout unchanged. Retry v1.35.15; outcome not confirmed. SQL and packaging not reached in prior attempt. BUG-F61 P0/PARTIAL.

10.12.2026 — v1.35.13: Release build PASS, xUnit 4503 PASS / 6 FAIL / 4509, публикация не выполнена. Шесть source-guards сверены с актуальными stage/КС scoped writes, альтернативами FIFO и frozen-order; уточнены проверки исходных снимков/ветвления, без исключения тестов и изменения runtime. Запущен повторный выпуск v1.35.14; результат не подтверждён. BUG-F61 P0/PARTIAL.

10.12.2026 — по прямой команде владельца начата подготовка v1.35.13 через GitHub Actions. Добавлены блокирующие проверки isolated SQL Pilot/двух WPF-клиентов BUG-F61, offline WPF/экспорта, пакета и обратного скачивания draft; публикация только после успеха. Результат ещё не подтверждён; BUG-F61 P0/PARTIAL. Рабочая БД не используется.

10.12.2026 — BUG-F61 P0/PARTIAL: для обычных note/purchase_price в неэтапном документе повторный полный SQL-снимок заменён чтением фактической изменённой строки при безопасной схеме; before/CAS остаются полными, при неизвестных зависимостях/триггерах — прежний полный readback. Квитанция формируется до COMMIT. 3 unit и Pilot parity/fallback подготовлены, не запускались. [Отчёт](docs/BUG_F61_CONCURRENT_CELLS_20261208.md).

10.12.2026 — BUG-F61 P0/PARTIAL: первая оптимизация горячего пути CAS — снимок и связанный контекст читаются одним SQL batch вместо двух; проверка зависимостей сравнивает строки без двух полных JSON-проекций. 3 unit и дополнение Pilot-сценария подготовлены, не запускались. Полные снимки и глобальный lock пока сохранены, фактические замеры/узкие SQL-проекции остаются. [Отчёт](docs/BUG_F61_CONCURRENT_CELLS_20261208.md).

10.12.2026 — BUG-F61 P0/PARTIAL: локальная selective Undo/Redo расширена на 7 прямых статей Итогов, доппозиции КС-2 добавление/правка/порядок/удаление scoped. 3 unit + 2 Pilot сценария, 15 статических условий; сборка/SQL/WPF не запускались. Остаются спецреквизиты КС, Выдача/импорт/массовые операции, зависимые/структурные Undo, legacy/потокобезопасность/perf/read fences и приёмка. [Отчёт](docs/BUG_F61_CONCURRENT_CELLS_20261208.md). Без рабочей БД/DDL/релиза.

10.12.2026 — BUG-F61 P0/PARTIAL: требование владельца отменять только свои действия. Подключены пары before/after и selective SQL Undo/Redo независимых qty/price/purchase_price/work_price/note с формулами, CAS целевой ячейки и сохранением чужих правок. 6 unit + Pilot сценарий, 14 статических проверок; сборка/SQL/WPF не запускались. Зависимые/структурные действия пока строгие, legacy-квитанции/потокобезопасность/perf/приёмка открыты. [Отчёт](docs/BUG_F61_CONCURRENT_CELLS_20261208.md). Без рабочей БД/DDL/релиза.

10.12.2026 — SPACE-18 → DONE (+1). Локальные переопределения стилей: 86 общих ключей (`App.xaml`+`Theme/*.xaml`) и 132 модульных в 18 XAML, пересечение 0, мёртвых 0, `BasedOn` без цели 0. Новый `ModuleStylesAreReferencedAndBasedOnResolves` (11/11 `DesignClosureSourceTests`) и `--style-override-check` на 4 скомпилированных контролах: 24 локальных стиля, 28 общих lookup reference-equal к `Application.Current`, теней 0; режим в `--offline-check`, `--visual-audit` PASS (96/120/144 PNG). Остаток — физические 125/150% DPI и парная Python-съёмка; полный прогон отложен. SQL/БД/релиз не менялись. [Приёмка](docs/SPACE_18_STYLE_OVERRIDE_ACCEPTANCE_20261210.md)

10.12.2026 — BUG-F61 P0/PARTIAL: аудит Undo/Redo, сохранение цепочки при чужой global rev с проверкой фактического документа, защита чужих правок. 4 unit + Pilot сценарий и 10 статических проверок, тесты не запускались. Остаются field-level Undo, legacy/readback/perf и реальная приёмка, прочие ранее перечисленные writers. Без рабочей БД/DDL/релиза.

10.12.2026 — BUG-F61 P0/PARTIAL: scoped создание/подписание/удаление КС-2 и аудит, сохранён исходный юридический состав КС при создании/удалении; Pilot lifecycle сценарий добавлен, 13 статических проверок пройдены, сборка/SQL/WPF не запускались. Остались доппозиции/спецреквизиты КС, Выдача/импорт/массовые операции/независимые поля/FIFO/read fences/perf и реальная приёмка. [Отчёт](docs/BUG_F61_CONCURRENT_CELLS_20261208.md). Без рабочей БД/DDL/релиза.

10.12.2026 — BUG-F61 P0/PARTIAL: scoped этапы (объёмы/FIFO/остатки/создание/удаление/финансы) и исходное полное КП. Pilot-сценарии добавлены, 13 статических условий пройдены, сборка/SQL/WPF не запускались. Остаются Выдача/импорт/доппозиции/массовые операции/КС/SQL/WPF/perf. Без рабочей БД/DDL/релиза.

10.12.2026 — BUG-F61 P0/PARTIAL: scoped движения из Закупок (приход/возвраты/правка/удаление/выдача через закреплённую ведомость), история и подтверждённые квитанции. Pilot-сценарий и source guard добавлены, не запускались. Отдельная Выдача/импорт/доппозиции/этапы/КС/SQL/WPF/perf остаются открыты. [Отчёт](docs/BUG_F61_CONCURRENT_CELLS_20261208.md). Без рабочей БД/DDL/релиза.

10.12.2026 — BUG-F61 P0/PARTIAL: scoped Закупки (inline FIFO, массовые реквизиты, заказ/оплата, детали, заявки, цех); 20 inline правок/чужая смета/локальный конфликт в Pilot добавлены, не запущены. Sparse exact-rev либо full reload; legacy движения/выдача/импорт/доппозиции, заголовок/этапы/КС и SQL/WPF/perf остаются открыты. [Отчёт](docs/BUG_F61_CONCURRENT_CELLS_20261208.md). Без рабочей БД/DDL/релиза.

10.12.2026 — BUG-F61 P0/PARTIAL: scoped Сводная/Итоги, прямые поля, наценка и перенос СМР, transactional Undo receipts и readback. Pilot-сценарий 100 последовательных записей с чужим документом и локальным конфликтом добавлен, не запущен. Остались закупки/заголовок/массовые writers/этапы/КС и SQL/WPF; измерить нагрузку снимков после отдельного RESOURCE_SEMAPHORE. [Отчёт](docs/BUG_F61_CONCURRENT_CELLS_20261208.md#10122026--сводная-и-итоги). Без рабочей БД/DDL/релиза.

10.12.2026 — прямое указание владельца: **BUG-F61 P0/PARTIAL, №1 стабилизации**, одиночные ошибки и невозможность совместной работы. В main добавлены точные собственные квитанции, scoped прямые поля Материалов/цвет/очистка/м²/обоснование и readback; SQL-сценарий смешанных правок написан, не запущен. Следующие проходы — остальные writers и фактическая приёмка, не второстепенный дизайн. [Отчёт](docs/BUG_F61_CONCURRENT_CELLS_20261208.md). SDK/SQL/WPF недоступны; рабочая БД/DDL/версия/релиз без изменений.

10.12.2026 — BUG-F61 P0/PARTIAL, уточнение владельца: разные сметы блокируют КС. В main — scoped КС-2 объёмы/пакеты/суммы/свойства и КС-3 состав/порядок/удержания; 2 unit и отдельный сценарий в Pilot, обновлены source guards. Не запущены SDK/SQL/WPF; создание/удаление/подпись/доппозиции/спецреквизиты, strict read fences и прочие writers остаются открыты. [Отчёт](docs/BUG_F61_CONCURRENT_CELLS_20261208.md#10122026--разные-сметы-и-кс-уточнение-владельца). Без DDL/рабочей БД/релиза.

10.12.2026 — BUG-F61 P0/PARTIAL: повтор ложного конфликта групповой закупки в Материалах; в main подключён атомарный CAS прямого `purchase_price`, добавлены 4 unit-регрессии (не запускались). Остальные маршруты, readback/FIFO и SQL/WPF-приёмка открыты. [Отчёт](docs/BUG_F61_CONCURRENT_CELLS_20261208.md#10122026--повтор-в-материалах). Без DDL, рабочей БД и выпуска.

10.12.2026 — KP-SPEC-IDENTITY-01 PARTIAL: повторный аудит, исправлено подтверждение старой исходной маркировки при неизменном количестве, совпадение сечений при ручном 1:1 свёрнутых деталей. dotnet/csc/sqlcmd недоступны; сборка/SQL/WPF не выполнены. Рабочая БД/релиз без изменений.

10.12.2026 — KP-SPEC-IDENTITY-01 PARTIAL: буфер больше не удаляет src, добавлены защиты от дублей ID/маркировки и отображение имён. Сборка и SQL-тесты не запускались, рабочая БД/релиз без изменений.

10.12.2026 — KP-SPEC-IDENTITY-01 PARTIAL: запоминание последнего исходного имени и количества по positions.id, сохранение src, явное 1:1, Undo JSON. Тесты не запускались; рабочая БД, схема и релиз без изменений.

10.12.2026 — KP-AREA-RECT-01: SQL Pilot дополнен проверками реальных цен/СМР, поставщика круглой строки, порядка и независимой копии обоих новых режимов. Тестовые сценарии написаны, не запускались; задача PARTIAL. [#87](https://github.com/xBonkx/CsharpGMC/issues/87).

10.12.2026 — KP-AREA-RECT-01 PARTIAL, повторная сверка: защищены неоднозначные обозначения круглых деталей и порядок новых строк после развёртки, нормальный отказ не помечается конфликтом. Исходники и тесты обновлены; dotnet/csc/sqlcmd недоступны, Actions для предыдущего push отсутствуют, сборка/приёмка не заявляются. Рабочая БД/релиз без изменений. [#87](https://github.com/xBonkx/CsharpGMC/issues/87).

10.12.2026 — KP-AREA-RECT-01 PARTIAL: добавлены режимы прямоугольных м², общий фильтр, UI/Excel/актуализация, защита смены режима и регрессии. [Задача №87](https://github.com/xBonkx/CsharpGMC/issues/87). Сборка и приёмка не запускались; рабочая БД и релиз не затронуты.

10.12.2026 — KP-AREA-RECT-01: добавлены четыре SQL Pilot-сценария (sys_rect/all_rect, смешанные и изначально только круглые КП): проверка сохранения режима, актуализации, повторного импорта и развёртки. Тесты не запускались.

10.12.2026 — SPACE-15 → DONE (+1). SPACE-15.03 закрыт на 9 реальных диалогах: при `MinWidth` и cap рабочей области 512 DIP pinned-кнопки остаются внутри клиентской области, тело прокручивается, однострочные подписи не обрезаны. Новый стенд `--window-fit-check` включён в `--offline-check`; source-guard запрещает `Height`/`Width`, игнорируемые `SizeToContent`. Release build 0 ошибок, 32/32 профильных xUnit, проверки PASS при DPI 96. SQL/БД/релиз не менялись. [Приёмка](docs/SPACE_15_NARROW_WINDOW_ACCEPTANCE_20261210.md)

10.12.2026 — BUG-F63 снят с активного TODO по указанию владельца: причина вылета найдена. Подробности причины и подтверждение исправления/приёмки не предоставлены; новый DONE не засчитывается. История диагностики и ERR-JOURNAL-01 сохранены.

10.12.2026 — SPACE-19 → DONE (+1). Хвост динамических `new Thickness` закрыт: `KsSelectedGroupDialog`, `AllContractActsWindow.Groups`, `AllContractActsWindow.InitialCosts`, `EstimateView.CellRecovery` и условный `KsToolbarLayout` переведены на роли `Layout*`; шесть новых ролей сохраняют прежние значения 1:1. Allowlist `DynamicUiUsesSemanticInsetsInsteadOfLiteralThickness` сокращён с шести файлов до двух обоснованных (computed-плитки, печать). Release build 0 ошибок, 17/17 профильных xUnit, `--offline-check`/`--toolbar-gap-check`/`--visual-audit` PASS при DPI 96. SQL/БД/релиз не менялись. [Приёмка](docs/SPACE_19_DYNAMIC_INSETS_ACCEPTANCE_20261210.md)

09.12.2026 — SPACE-22 → DONE (+1). Компактный режим: итоги объекта на коротком экране вынесены в общий `ObjectCardLayout.ShowTotals` — порог 560 DIP и явный выбор оператора сохраняются при resize. Добавлены 8 unit-случаев и source-guard; 60 карточек/страницу, сжимаемая ширина карточки, перенос тулбара и восстановление ширины боковой панели перепроверены. Release build 0 ошибок, 29/29 профильных xUnit, `--layout-toggle-check` PASS, `--visual-audit` exit 0 при DPI 96. SQL/БД/релиз не менялись. [Приёмка](docs/SPACE_22_COMPACT_MODE_ACCEPTANCE_20261209.md)

09.12.2026 — SUM-VIS-01 A05 → DONE (+1 подпункт; родитель CODE READY). Split «Без цен» доведён до Python: главная зона `Padding=10,5,3,5`, правый резерв 27 DIP, стрелка 24-DIP hit / 9-DIP glyph, у обеих зон явно снята рамка. Runtime без SQL: один контур radius 7/1 DIP, две независимые зоны с клавиатурным фокусом и automation-именами, normal `#FFF8EC`/`#EACD9C`/`#99631E`, checked `#E8F0FE`/`#2563EB`/`#1E40AF`; меню 4 видов с целыми счётчиками не переключает фильтр; 0, один вид, четыре вида и «Без цен: 1234» без обрезки; при скрытии контура обе зоны скрываются синхронно. PNG 96/120/144 DPI, `--summary-missing-check` и `--offline-check` PASS, A04-регрессия PASS, 32/32 целевых xUnit. SQL/БД/релиз не менялись. [Приёмка](docs/SUM_VIS_01_A05_MISSING_ACCEPTANCE_20261209.md)

09.12.2026 — CTX-009.04 PARTIAL: явное сохранение начальных стоимостей КС-3 вместо Enter из поля суммы, общий порядок Tab/Esc. Расчёты и SQL неизменны. Добавлен source-test, сборка/xUnit/WPF не запускались. [Детали](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00904--начальные-стоимости-кс-3-09122026).

09.12.2026 — SUM-VIS-01 A06 → DONE (+1 подпункт; родитель CODE READY). Production-код не менялся: поиск «Сводной» уже имел требуемое, добавлена runtime-приёмка. На скомпилированной панели без SQL: поле 200×34 `PythonIconSearch`, ведущая лупа `LayoutSmallSearchIcon` 16 DIP `#94A3B8` inset 9, текстовый inset `30,0,32,0`, placeholder «Найти позицию…» исчезает при вводе, clear 26×26 (`IconOnlyX` 14 DIP) только при запросе, очищает текст и возвращает `IsKeyboardFocused`; системный фильтр не затронут. PNG 96/120/144 DPI, `--summary-filter-check` и `--offline-check` PASS, 32/32 целевых xUnit. Фильтрация строк/debounce остаются покрыты существующими SQL/индексными тестами; SQL/БД/релиз не менялись. [Приёмка](docs/SUM_VIS_01_A06_SEARCH_ACCEPTANCE_20261209.md)

09.12.2026 — CTX-009.04 PARTIAL: перенос приложения между карточками и объединение КС-2 в КС-3 требуют явного подтверждения, без автоматического изменения данных по Enter; общая политика фокуса/Tab/Esc. Добавлены два source-сценария; сборка/xUnit/WPF не запускались. БД/релиз без изменений. [Детали](docs/CONTEXT_MENU_TODO_20261124.md#ctx-00904--09122026-partial).

09.12.2026 — SUM-VIS-01 A04 → DONE (+1 подпункт; родитель CODE READY). Верхние действия «Сводной» переведены с `MinHeight=30` на `Height=34/MinHeight=0` — единственная правка production-кода. Панель держит единый ритм 34 DIP (шапка, группировка/сортировка/перенос, split «Без цен», фильтр 170, поиск 200), radius 8/7, padding `10,4,10,4`, иконки 18, gap 6; normal/checked/disabled и акценты `#E8F0FE`/`#2563EB`/`#1E40AF`, `#FFF8EC`/`#EACD9C`; 1500 DIP — одна строка, 1100 DIP — целый перенос правой группы. PNG 96/120/144 DPI, `--summary-toolbar-check` и `--offline-check` PASS, 64/64 целевых xUnit. Физический hover/pressed/focus не снимался; SQL/БД/релиз не менялись. [Приёмка](docs/SUMMARY_TOOLBAR_RHYTHM_ACCEPTANCE_20261209.md)

09.12.2026 — CTX-041.01/02 PARTIAL: F2 в редакторе сметы больше не перехватывается главным окном для переименования папки; клавиатурное меню дерева требует фокусный выбранный узел, без старого выделения. Повтор F2 не вызывает диалог. Добавлены source-регрессии, сборка/xUnit/WPF/Pilot не запускались. БД и релиз без изменений. [Детали](docs/CONTEXT_MENU_TODO_20261124.md#ctx-0410102--09122026-partial).

09.12.2026 — PRC-VIS-01 → DONE (+1). Закупки: поиск сохраняет ведущую лупу `GlyphSearch` 16 DIP `#94A3B8`, placeholder «Найти позицию…», clear 26×26 (скрыт при пустом поле, очищает и возвращает фокус). Фильтр систем: `MinWidth=150`, `MaxWidth=220`, точный `GlyphChevronDown`, подписи 0/1/2/N, полный tooltip, длинное имя с `CharacterEllipsis`, акцент `#E8F0FE`/`#2563EB`/`#1E40AF` SemiBold через `Tag=filtered` независимо от Popup. Очистка поиска не трогает категорию, поставщика и системы; сброс систем очищает `IsSelected`/ids. PNG 96/120/144 DPI, `--procurement-filter-check` и `--offline-check` PASS, целевой xUnit PASS. Production-код не менялся. [Приёмка](docs/PRC_VIS_01_FILTER_ACCEPTANCE_20261209.md)

09.12.2026 — CTX-048.04 PARTIAL: валидатор реестра меню отклоняет заглушки в ключах menu/state/command и пустые по смыслу причины исключений (none/-). Два изолированных Python unittest PASS, штатные регрессии добавлены; полный manifest и штатный прогон ещё не проверены. Приложение, БД и релиз не менялись. [Подробности](tools/local-qa/MENU_INVENTORY.md).

09.12.2026 — SHIP-VIS-04/05 → DONE (+2). Выдача: `RowFilter` 330 DIP 3:4:4, три `Segment` без `GroupName`, «Можно выдать» 1/2/5/6, «В ведомости» 1/5, поиск/договор сохраняются; `Fixed` форсирует «В ведомости», не затирая черновик; 2500 строк сохраняют прокрутку/ячейку. Таблица: 8 колонок, строка 27 DIP, зелёная/голубая палитра, `QtyHint`, предупреждение `#B45309` 14 DIP, «всё» приглушено, группы `#F1F4F9`/`#E8F5FC`; редактор справа/белый с отменой, выделение `GridSelectionBrush`; итоги и tooltip. PNG 96/120/144 DPI, `--shipment-design-check` и `--offline-check` PASS, 108/108 Shipment xUnit. [Приёмка](docs/SHIP_VIS_04_05_ACCEPTANCE_20261209.md)

09.12.2026 — SHIP-VIS-01/02/03 → DONE (+3). Выдача: 190-DIP поиск с адаптивной высотой (`PythonIconSearch`, без локального Height/Padding, 38 DIP в строке тулбара), лупа `#94A3B8`, placeholder, clear 26×26, исходные edit/check/x + tooltip, 900-DIP окно без обрезки; четыре шага blue/green/✓/muted, экспорт → шаг 3, `Fixed` → все, пустой экран; карточки Bold/Wrap + tooltip/accessible name, предупреждение `#B45309`, плашки Ok/Warn, склонение, выделение `#E8F0FE`/`#2563EB`. PNG 96/120/144 DPI, `--shipment-design-check` и `--offline-check` PASS, 108/108 Shipment xUnit. [Приёмка](docs/SHIP_VIS_01_03_ACCEPTANCE_20261209.md)

09.12.2026 — KP-ARCHIVE-01 PARTIAL: реализовано отдельное архивирование самостоятельного КП и возврат в работу через контекстное меню, без переноса папки, изменения ID или строк сметы. Маркер хранится в dbo.meta; схема не менялась. Дерево и карточки используют общий отбор, архивный просмотр без редактирования. КП с зависимыми этапами/документами не архивируются отдельно. Добавлены офлайн-регрессии и SQL Pilot round-trip, запущена целевая проверка Actions 48214928283; результат ещё не подтверждён. Остаток: живой SQL Pilot/WPF, проверка всех альтернативных маршрутов записи и совместимости старых клиентов (старые версии не знают маркер). Рабочую БД не открывали, релиз не запускали.

09.12.2026 — EXCEL-SPEC-UPDATE-ENTRY-01, релиз по прямой команде владельца: актуализация копии КП на штатной разрешённой базе. Уточнение: ApprovedCutover уже входит в IsWritablePilot, прежняя надпись про исключительно тестовые базы была неточной. Проверка фактической SQL-цели теперь использует ту же IsWritablePilot, точное совпадение DB_NAME() с каталогом подключения и READ_WRITE; список разрешённых баз, глобальные guards и схема не менялись. Исправлена CS1503 из Actions v1.35.6 (DbDataReader вместо SqlDataReader). При копировании КП сначала создаётся полная карта разделов, затем remap m2_sys для всех деталей, включая свёртку на всё КП; оригинал не изменяется. Добавлен Pilot-сценарий копии и актуализации с проверкой независимости оригинала. Предыдущий workflow 48189238986 завершился ошибкой сборки, пакет не опубликован. Новый запуск v1.35.7 по разрешению владельца; результат сборки/офлайн-тестов/SQL Pilot пока не подтверждён. Рабочую БД агент не открывал, миграций не запускал.

09.12.2026 — EXCEL-SPEC-UPDATE-ENTRY-01, дополнительная сверка с реальными маршрутами назначения поставщика: SetProc создаёт stage='', справочник статусов использует none («Не заказано»), пакетная расценка — plan. Общее условие ProtectedProcurement теперь разрешает все три незавершённых статуса buy при отсутствии заказа, счёта, сроков, оплаты, фактической цены, прямой поставки и замены. Прочие статусы, цех и связанные документы защищены. Расширена регрессия SQL Pilot specification-supplier: apply/undo для пустого и none, отказ для ordered/invoice/paid/skip/zero/fact/shop_queued/shop_work/stock/issued/unknown. Сверены сигнатуры UI, SQL и логика свёртки/добавления/снимка, без утверждения приёмки. Наличие dotnet/csc/mono/sqlcmd проверено в доступном контейнере — отсутствуют; SQL/WPF/сборка не запускались. Рабочая БД и релиз не затронуты.

09.12.2026 — EXCEL-SPEC-UPDATE-ENTRY-01, повторный статический аудит: исправлена несовместимость IReadOnlyCollection<string> → IReadOnlyList<string> между проекцией свёртки и ExcelExistingSnapshot. В расширенном SQL Pilot specification-supplier предусмотрены проверки снимка смешанной операции (два новых исходных ID, одна новая сводная строка, старая/новая площадь 5,8 → 10,4 м²), запрета автоматического удаления новых ID и точного повторного применения без задвоения. Перепроверены путь UI/очередь/ревизия, расчёт и SQL-запись qty, присоединение только новых ID, защита цен/поставщиков и журнал. Фактическая компиляция/SQL/WPF не выполнялись: в текущей среде нет dotnet/csc/sqlcmd и тестовой SQL-базы. Приёмка остаётся открытой; рабочая БД и релиз не затронуты.

09.12.2026 — EXCEL-SPEC-UPDATE-ENTRY-01 CODE READY для новых исходных деталей существующих систем КП со свёрткой sys/all: preview разрешает добавление однозначных строк, проверяет группу материала/толщины, её защищённость и площадь. В одной SQL-транзакции добавляются только новые IDs, восстанавливается их m2_sys/m2_order, новые детали помещаются в существующую либо новую группу. Существующие группы получают только qty; цены закупки/продажи, СМР, поставщики и старые ID/порядок не меняются. Новые группы получают цены из новых строк Excel (если их нет, нужна расценка); повторный импорт сопоставляет по исходному разделу и не дублирует строки. SQL Pilot specification-supplier расширен сценариями добавления к существующей/новой группе, повторного импорта и защиты закупок в sys/all. Новые/неоднозначные разделы по-прежнему требуют отдельной проверки; откат добавлений с удалением новых ID автоматически не разрешён. Сборка, xUnit, SQL Pilot и WPF не запускались, рабочая БД/релиз не затронуты.

09.12.2026 — EXCEL-SPEC-UPDATE-ENTRY-01 PARTIAL: вместо общего запрета sys/all добавлено сопоставление исходных деталей свёртки по m2_sys и исходному имени/единице; физические IDs/родители/порядок сохраняются. Общая площадь пересчитывается через AreaCellPresentation.SummaryQuantity, запись и Undo меняют исключительно qty деталей и сводных строк в прежней Serializable-транзакции. Защита закупок, документов, формул и несогласованной площади сохраняется, неизвестный режим/повреждённая свёртка отклоняются. Новые несопоставленные позиции в свёрнутом КП пока не добавляются: необходим отдельный групповой сценарий. Source guards и SQL Pilot specification-supplier расширены реальным сворачиванием sys/all и проверкой цен/поставщика/Undo/числа строк/устаревшего плана. Сборка, xUnit, SQL и WPF в этой среде не выполнялись; рабочая БД/релиз не затронуты.


09.12.2026 — EXCEL-SPEC-UPDATE-ENTRY-01 PARTIAL, дополнительная проверка: КП со свёрткой м² (sys/all или неизвестный режим) теперь явно блокируется в preview/apply/undo, чтобы исходные строки Revit не задвоили сводные площади. Полное сопоставление свёрнутых строк остаётся открытой задачей; обычные КП и supplier-only сценарий не менялись. Добавлены source guard и SQL Pilot проверки обоих режимов, включая устаревший план. Исходники проверены; .NET/SQL Server в данной среде отсутствуют, сборка/xUnit/WPF/Pilot не запускались. Рабочая БД/релиз не затронуты.

09.12.2026 — EXCEL-SPEC-UPDATE-ENTRY-01 PARTIAL, повторная проверка: поставщик в обычной записи закупки (buy/plan без заявки, счёта, сроков, оплаты, фактической цены, прямой поставки или замены) больше не блокирует изменение qty. Единое SQL-условие в preview/apply/undo; остальные связи по-прежнему защищены. Существующие цены/поставщики/примечания не записываются. Добавлены source guards и сценарий SQL Pilot specification-supplier: разный Excel/SQL прайс, сохранение supplier_id, qty и Undo, блокировка заявки. Сборка, xUnit, SQL и WPF не запускались: нет .NET/Windows/SQL-среды. Старый структурный режим «Обновить из новой спецификации (изм.)» не изменён; для сохранения структуры использовать отдельную команду «Актуализировать из спецификации». Рабочая БД/релиз не затронуты.

09.12.2026 — EXCEL-SPEC-UPDATE-ENTRY-01 CODE READY (приёмка открыта): отдельная команда «Актуализировать из спецификации…» в меню добавления открытого обычного КП, существующий безопасный preview и SQL writer через очередь сметы. Обычный импорт не менялся; один документ, защита ревизии и Pilot сохранены; без новых иконок (C#-only команда). Проверка исходников: UPDATE только qty, закупочные/клиентские/СМР-цены не перезаписываются, поставщики в procurement не изменяются; прежний запрет изменения объёмов при любой записи procurement (даже только поставщик) сохранён, конфликт показывается. Source regressions добавлены, не запускались. Windows build/xUnit, WPF и SQL Pilot: проверить отмену, сохранение цен/поставщиков/формул/структуры, неоднозначности, повтор и два клиента. Рабочая БД/релиз не затронуты.

09.12.2026 — PRC-VIS-04/05 → DONE (+2). История движений: свёрнутая строка 22 DIP (2/4, chevron 12, SemiBold), сетка 155 DIP read-only/recycling, количество справа, кнопки 32×32 с исходными глифами, placeholder, ленивая загрузка без SQL. Цех: shop-only GlyphSettings 14 `#A21CAF` + tooltip, счётчик `#1E40AF`/SemiBold + Ctrl/Shift, пустой footer без высоты, OneWay-правка поставщика. PNG 96/120/144 DPI, смежные 24/24, `--procurement-history-check` и `--procurement-shop-check` PASS. [04](docs/PRC_VIS_04_HISTORY_COMPACT_ACCEPTANCE_20261209.md), [05](docs/PRC_VIS_05_SHOP_SELECTION_ACCEPTANCE_20261209.md)

09.12.2026 — PRC-VIS-03 → DONE (+1). Плашки закупок: 13 статусов и 4 срока из единой палитры, radius5/SemiBold/alpha70, подсказки, нет плашки без даты; правка/фильтры не менялись. `ProcurementBadgeContractTests` 4/4, смежные 28/28, `--procurement-badge-check` PASS на 96/120/144 DPI. [Приёмка](PRC_VIS_03_PROCUREMENT_BADGES_ACCEPTANCE_20261209.md)

09.12.2026 — PRC-VIS-02 → DONE (+1). На скомпилированной таблице закупок без SQL: ячейка 4/4, заголовок 6/8, `MinRowHeight` 27 DIP с привязкой к шрифту, без чередования; фон подсистемы `#E8F5FC`, верхней группы `#F1F4F9`, `GlyphAlert` 16 DIP `#B45309`. Перенос в обоих режимах (in-memory), 60 строк виртуализируются, выделение сохраняется. `ProcurementGridVisualSourceTests` и смежные 64/64, `--procurement-grid-check` PASS, PNG 96/120/144 DPI. [Приёмка](docs/PRC_VIS_02_PROCUREMENT_GRID_ACCEPTANCE_20261209.md).

09.12.2026 — SPACE-17 → DONE (+1). Тени — presentation chrome, не layout margin: `PythonTile` 18/2/270/0.06, `DirectorTableFrame` 20/2/270/0.047, `ObjectTileShadow` 18/2/270/0.063 и документная карточка 20/2/270/0.055 не задают `Margin`; edge-inset остаётся только у popup/прозрачных окон. У popup выбора системы закупок добавлены `Color=#0F172A` и `Direction=270`. Runtime на скомпилированном `PythonTile` без SQL: слоты и зазор 10 DIP одинаковы с тенью и без, белый край карточки совпадает с layout-слотом на 96/120/144 DPI. Release 0 ошибок, `ShadowLayoutSourceTests` 3/3, `--shadow-layout-check` PASS. [Приёмка](docs/SPACE_17_SHADOW_LAYOUT_ACCEPTANCE_20261209.md).

09.12.2026 — FIN-COLUMNS-01 PARTIAL: материалы/СМР считаются по столбцам без переклассификации по названию; общие суммы Сводной включают отдельные расходы. Сборка 0 ошибок, 112 профильных xUnit PASS, SQL-суммы ДЕМО-КП-1 совпали. WPF/Excel-приёмка не завершена; без релиза. [Отчёт](docs/FINANCIAL_COLUMNS_FIX_20261209.md).

08.12.2026 22:56 (Asia/Vladivostok) — v1.35.4 ОПУБЛИКОВАН: https://github.com/xBonkx/CsharpGMC/releases/tag/v1.35.4, release ID 473732491, latest подтверждён; тег/ProductVersion/source SHA 7c5e8775eefb16e30340ed971902c4b8289eb780. Четыре assets скачаны обратно и проверены по digest/SHA256/составу/версиям/распаковке; автономный launcher с внутренним runtime PASS. Полный комплект: xUnit 4403/4403, offline WPF PASS, SQL 49 PASS/0 FAIL/6 SKIP на приватном LocalDB, экспорт 51/51 и PASS, упаковка 20 PASS. BUG-F62 остаётся P0/PARTIAL, установка/перезапуск не выполнялись, рабочая БД не открывалась. [Подробности](docs/RELEASE_V1_35_4_20261208.md).

08.12.2026 — SPACE-05 → DONE (+1). Одна live-панель (cost/procurement/shipments) резолвит `Layout*PaneMargin` через `DynamicResource`: embedded-дефолт 24,6,24,14, а standalone-окна (`CostSummaryWindow`/`ProcurementWindow`/`ShipmentsWindow`) переопределяют тот же ключ на диалоговый 22,18,22,16; отступ применяется ровно один раз (852×620 / 856×606 при 900×640). Корень `ActsEditorView` без page-margin, `ContractActsWorkspace` владеет им один раз. Скомпилированные контролы без SQL, `SharedSpacingOwnershipTests` 12/12, `--pane-mode-margin-check` и `--offline-check` PASS. [Приёмка](docs/SPACE_05_PANE_MODE_MARGIN_ACCEPTANCE_20261208.md)

08.12.2026 — SPACE-03/04 → DONE (+2). Из Python TEST-сборки извлечены фактические `setContentsMargins` (`ObjectPage`/`DirectorPage`/`KpEditor` root `24,18,24,14`, дочерние блоки `0,0,0,0`/`16,10,16,10`, `CostView`/`TotalsView`/`ContractActsPage` `0,0,0,0`, `SummaryView` `12,8,20,16`, диалоги `22,18,22,16`, формы `22,18,22,18`, `PeopleDialog` `22,16,22,14`, `ContractCard` `18,14,18,14`). Измерено на живом WPF: `PageHost.Padding=0`, `ObjectPage` ровно `24/18/24/14` DIP при 1366×728, ни один внутренний контейнер не повторяет page-отступ; у пейна затрат один отступ 24 DIP и все четыре тела вкладок стоят 24 DIP от его края с горизонтальным margin 0 (различие левого края у более узкой вкладки — центрирование, не второй inset). Сканер всех XAML не нашёл вложенных контейнеров с отступом ≥ 20 DIP; смысловые отступы Python сохранены, составной `LayoutSummaryPageMargin` `36,14,44,30` зафиксирован в матрице и тестом. Новый `PageInsetOwnershipTests`; сборка 0 ошибок, 27/27 профильных xUnit, `--visual-audit` exit 0; контрольная мутация валит тест. Парная пиксельная съёмка Qt и физические 125/150 % DPI не выполнялись. [Приёмка](docs/SPACE_03_04_PAGE_INSET_OWNERSHIP_ACCEPTANCE_20261208.md)

08.12.2026 — FONT-13/SPACE-02 → DONE (+2). Вертикальная база текста и иконки: на живом WPF-дереве измерены реальные шаблоны темы — кнопка тулбара (`IconLabelPlus` + `PythonToolbarButton`, 32 DIP), узлы дерева (`YearNavigationTemplate`/`ObjectNavigationTemplate`, 30 DIP), пункт меню (32 DIP) и chip шапки (20 DIP); смещение центров иконки и подписи 0.00 DIP, отрицательных `Margin`/`Padding` нет. Контрольная мутация (`Bottom` у подписи года) даёт 7.02 DIP и валит `--visual-audit`, после отката снова 0.00 DIP и exit 0. Семантические метрики: страница `24,18,24,14`, встроенная страница `24,6,24,14`, диалог `22,18,22,16`, форма `22,18,22,18`, карточка `18,14,18,14`, тулбар `10,4,10,4`, ячейка `4,3,4,3`, поле формы `0,0,0,9`, inset `12` — отдельные ресурсы, каждый потребляется только своей поверхностью, ни одно `Window` не берёт страничную/ячеечную роль. Новый `TextAndIconBaselineSourceTests`; сборка 0 ошибок, 56/56 профильных xUnit. Парная пиксельная съёмка Qt и физические 125/150 % DPI не выполнялись. [Приёмка](docs/FONT_BASELINE_AND_LAYOUT_METRICS_ACCEPTANCE_20261208.md)

08.12.2026 — FONT-09/10 → DONE (+2). Межстрочный интервал заголовков: в собранном `qss()` нет `line-height`, `UiWrappedHeading` = Wrap + `MaxHeight` без `LineHeight`/`Height`, H1/H2 вертикально центрированы; измерено на реальных ресурсах WPF — многострочный H1 даёт целое число строковых высот, `TextTrimming=None`, обрезки нет. Контраст: muted `#526174` 6.32/5.84/6.16/5.74/4.52/5.52 : 1 на white/page/sidebar/hover/selected/pale blue, disabled `#59697D` 5.61/5.32/4.90, selected row `#1A365D` на `#C9DBFB` 8.68 — все ≥ 4.5 : 1, selection тёмный, отключённые подписи без opacity. Правок кода/палитры не потребовалось; добавлены измеримые регрессии (высота строк, численный контраст). Сборка 0 ошибок, 59/59 профильных xUnit, `--visual-audit` exit 0. Парная пиксельная съёмка Qt и физические 125/150 % DPI не выполнялись. [Приёмка](docs/FONT_LINE_SPACING_AND_CONTRAST_ACCEPTANCE_20261208.md)

08.12.2026 — FONT-07/08 → DONE (+2). Денежные поля сметы и КС сверены с Python `_money_edit` (12 pt = 16 DIP, 600, вправо, `padding: 2px 6px`): размер/вес/выравнивание совпадали, различавшиеся отступы `6,1` и `4,2` сведены к `6,2`. Все веса (`H1` 700, `H2` 600, `AppTitle` 700, `SectionTitle` 8 pt/700, шапки 9 pt/600, `TileLabel` 8.5 pt/600, `TileValue`/`Big` 15 pt/700, итог 18 pt/700, money 600, обычная кнопка 400, primary/tab 600, сегмент 400→600, навигация 400 + SemiBold годам/объектам, системы Bold и группы DemiBold, шапки Сводной Bold) совпадают — расхождений нет. Новый `MoneyFieldAndWeightParityTests`; 69/69 профильных xUnit, `--visual-audit` exit 0. Парная пиксельная съёмка Qt и физические 125/150 % DPI не выполнялись. [Приёмка](docs/FONT_MONEY_FIELDS_AND_WEIGHTS_ACCEPTANCE_20261208.md)

08.12.2026 — SUM-VIS-01 / CTX-027: компактная шапка и нейтральное оформление двух XLSX Сводной; импорт C# v1/v2, формулы и ID сохранены. Сборка/Excel/тесты не выполнены, старый Python v2 не принимает. [Подробности](docs/COST_SUMMARY_VISUAL_TODO_20261125.md).

08.12.2026 — BUG-F62 P0/PARTIAL: после наценки зависание/отказ повторного открытия сметы. В main исправлен lifecycle редактора, recovery при валидации кэша без повторной записи. Клиентский исход неизвестен; тесты написаны, Windows/SQL/сборка не запускались. [Отчёт](docs/BUG_F62_DIRECT_SUMMARY_MARKUP_20261208.md).

08.12.2026 — SUM-VIS-01: максимум две строки заголовков Сводной, ширина по полной строке, без подсказок на цифрах. Статическая сверка и новые регрессии; WPF/сборка не выполнены. [Подробности](docs/COST_SUMMARY_VISUAL_TODO_20261125.md).

08.12.2026 — SUM-VIS-01: Сводная по ширине окна и автоматическое скрытие боковой панели как в Python; код и регрессии в main, приёмка не выполнена. [Подробности](docs/COST_SUMMARY_VISUAL_TODO_20261125.md).

08.12.2026 — v1.35.3 ОПУБЛИКОВАН: https://github.com/xBonkx/CsharpGMC/releases/tag/v1.35.3, release ID 473135612, публикация 08.12.2026 2:04:18 Asia/Vladivostok, public/latest подтверждены. Полный xUnit 4390/4390 и offline WPF PASS на свежем main b7018fde; экспорт/SQL/готовый комплект подтверждены (4 assets, SHA256SUMS). Установка/перезапуск не выполнялись. [Подробности](docs/RELEASE_V1_35_3_20261208.md).

08.12.2026 11:22 (Asia/Vladivostok) — v1.35.2 ОПУБЛИКОВАН: https://github.com/xBonkx/CsharpGMC/releases/tag/v1.35.2, latest ID 473104323; тег/ProductVersion/source SHA 6a09cda6902c2423fb6710c8d6893b5f8115ee62 подтверждены. Четыре assets скачаны обратно и проверены по digest/SHA256/составу/версиям/распаковке; автономный launcher с runtime из пакета PASS. Полный комплект выполнен один раз: xUnit 4389 с одним исправленным UI-guard и 9/9 повтором затронутых тестов, WPF/export PASS, SQL 50 PASS/0 FAIL/6 SKIP на приватном LocalDB, direct markup→SQL→СМР→видимые Итоги PASS. Рабочий SQLEXPRESS не использовался, LocalDB удалён, миграций/установки/перезапуска пользователей не было. BUG-F61 широкий PARTIAL и причина вылета BUG-F63 остаются открыты. [Квитанция и ограничения](docs/RELEASE_V1_35_2_20261208.md).

08.12.2026 — RELEASE v1.35.2: выпуск прямо разрешён владельцем («Собери новый релиз»). Включён свежий main 2c3b6678, BUG-F61 обычных ячеек, ручная наценка BUG-F62, ERR-JOURNAL-01 и регрессии м². Полный xUnit 4389: первый прогон 4388 PASS/1 FAIL; литеральные отступы ErrorJournalWindow исправлены в приложении, затронутые DesignClosure 9/9 PASS. Offline WPF и профильные markup/journal PASS; SQL 50 PASS/0 FAIL/6 SKIP и два WPF-процесса на приватном LocalDB PASS, прямой процент→SQL→перенос→видимые Итоги PASS. Рабочий SQLEXPRESS не использовался, одноразовый LocalDB удалён. Экспорты PASS, упаковка policy 20 PASS. Готовится закрытый кандидат; публичность/готовые артефакты ещё не подтверждены. [Отчёт](docs/RELEASE_V1_35_2_20261208.md).

08.12.2026 — ERR-JOURNAL-01 CODE READY: автоматические безопасные отчёты Dispatcher/AppDomain/UnobservedTask и собственное окно журнала вместо неверного временного файла. Release 0 ошибок, 55/55 профильных xUnit и реальное исключение Dispatcher/WPF без SQL PASS. Готов локальный сборщик CMD/PS1/README для старого вылета у коллеги; Windows PowerShell 5 и ZIP/JSON проверены. BUG-F63 IN PROGRESS: имя аварийного ПК и причина неизвестны, свежего локального лога нет, удалённый доступ запрещён Windows; связь с общей нагрузкой SQL не установлена. После сообщения владельца SQL-нагрузка не возобновлялась. Рабочая БД не открывалась/не копировалась, v1.35.1 не опубликовано/не установлено. [Отчёт](docs/ERROR_JOURNAL_AND_CRASH_20261208.md).

08.12.2026 — BUG-F62 CODE READY: открыт прямой ввод «СМР · наценка, %», одна очередь/расчёт с ПКМ, общий парсер процента и прежние подпись/ревизия/Undo guards. Release 0 ошибок, 87/87 профильных xUnit и настоящий WPF-редактор без SQL PASS. После сообщения о вылете коллеги SQL-нагрузка не возобновлялась, приёмка записи через новую ячейку не заявлена. Перенос СМР в смету остаётся отдельной подтверждаемой командой; по конкретному КП результат пока не известен. v1.35.1 не опубликовано/не установлено, рабочая БД не открывалась/не копировалась. [Отчёт](docs/BUG_F62_DIRECT_SUMMARY_MARKUP_20261208.md).

08.12.2026 — BUG-F61: обычные ячейки исправлены в исходниках (родитель PARTIAL). Сравнение исходного значения/формулы и зависимостей внутри SERIALIZABLE, общий meta.rev/legacy guard сохранён, FIFO/readback/Undo и ввод новой строки проверены. Полный контроль отдельно разрешён владельцем: итоговые 4361/4361 xUnit, offline WPF, SQL 50 PASS/0 FAIL/6 SKIP, два WPF-процесса и SQL 2501 строка, экспорт и локальный комплект PASS. 11 прежних падений воспроизведены на 453c955f; обновлены устаревшие проверки согласованного поведения, COUNT_BIG переведён на строгий SqlInteger. Физический TCP COMMIT, специальные/массовые редакторы и расширенная приёмка остаются открыты; новых DONE нет. v1.35.1/RELEASE_VERSION не менялись, выпуск/установка не выполнялись, рабочая БД не открывалась/не копировалась и фокус не переключался. Подробности: [BUG_F61_CONCURRENT_CELLS_20261208](docs/BUG_F61_CONCURRENT_CELLS_20261208.md).
08.12.2026 — прямой приоритет владельца: **BUG-F61 P0 / NOT STARTED**, ложные конфликты сохранения при независимых правках сотрудников; глобальная meta.rev подтверждена кодом, точный инициатор инцидента неизвестен. [ТЗ](docs/FUNCTIONAL_BUG_TODO_20261124.md#bug-f61--p0--not-started-ложные-конфликты-при-одновременном-редактировании), 4 пакета .01–.04. UNIFY-01 P2 BACKLOG дополнен .02–.09, после P0/P1, по 2–3 за проход, [план](docs/UNIFICATION_TODO_20261207.md). Только TODO, код/SQL/релиз без изменений.

07.12.2026 — SPACE-08/09 → DONE (+2). Ячейка сметы владеет одним inset: `EstimateCell` 4/4, `Money` right/stretch, editor 0/0, ширина внутри cell padding, текст edit/display совпадает; длинное примечание `CharacterEllipsis`; header 6/8. `PythonTabbedPane` Padding=0, тело `0,-1,0,0` с padding 0, header 14/7 без второго margin, все TabControl используют общий стиль. Release 0 ошибок, `CellAndTabInsetSourceTests` 3/3, `--cell-and-tab-inset-check` PASS (96/120/144 DPI). [Приёмка](docs/SPACE_08_09_CELL_TAB_INSET_ACCEPTANCE_20261207.md)

07.12.2026 — FONT-05/06 → DONE (+2), FONT-04 уточнён. Эталон разобран по собранному `smeta.ui.theme.qss()` (Python TEST-сборка, `PYZ-00.pyz`): стиль — `''.join([...])` блоков, действует последнее правило, поэтому `#H1` = 18 pt → `UiH1Size` 24 DIP (ошибочное 21.3333 откатано); `#TileLabel` 8.5 pt/600 muted, `#Crumb`/`#Muted` 10 pt, НДС 9 pt, `#TileValue`/`#Big` 15 pt/700, итог 18 pt/700. Дата/источник акта приведены с 8.5 pt к `UiBodySize` + `UiMutedTextBrush`. 99/99 профильных xUnit, `--visual-audit` exit 0. [Приёмка](docs/FONT_SECONDARY_AND_CARDS_ACCEPTANCE_20261207.md)

07.12.2026 — FONT-03/04 → DONE (+2). Табличный шрифт сверен с Python `kp_editor._apply_zoom_style`: `pt = base × zoom`, `hpt = base × 0.95 × zoom`; C# `TableFont` даёт те же значения на 0.8/1.0/1.25/1.5/1.8, системные строки отличаются только весом. `UiH1Size` исправлен с 18 pt на Qt 16 pt (21.3333 DIP), денежный итог акта переведён на `UiGrandTotalSize` (24 DIP). **Уточнено 07.12.2026:** эффективное правило `#H1` в собранном QSS — 18 pt, `UiH1Size` возвращён в 24 DIP. 55/55 профильных xUnit, `--visual-audit` exit 0, HOME-14 10/10. [Приёмка](docs/FONT_TABLE_AND_HEADING_SIZES_ACCEPTANCE_20261207.md)

07.12.2026 — FONT-01/02 → DONE (+2). Семейство шрифта сверено с фактическим Python-эталоном: `_pick_font` в установленной Python TEST-сборке (PyInstaller `PYZ`, `smeta.ui.theme`) содержит тот же порядок `Segoe UI Variable Text → Segoe UI Variable → Segoe UI`; на Windows 10 19045 первые два недоступны, WPF и Qt сходятся на `Segoe UI`, метрики body равны метрикам установленного семейства. DIP-конверсия одна: 10 pt→13.3333, 8.5 pt→11.3333, 18 pt→24, px-роли 19/22/11/16 без повторного 4/3. 39/39 профильных xUnit, `--visual-audit` exit 0. [Приёмка](docs/FONT_FAMILY_AND_PT_CONVERSION_20261207.md)

07.12.2026 — SPACE-10 → DONE (+1). В окне «Реквизиты для КС-2 / КС-3» прокрутка не добавляет второй отступ: `ScrollViewer.Padding` 0, `ScrollContentPresenter.Margin` 0, единственный inset 12 DIP принадлежит полям, футер вне прокрутки. Собранное окно на 780/650 DIP, `SharedSpacingOwnershipTests` 11/11, `--scrollviewer-inset-check` и `--offline-check` PASS. [Приёмка](docs/SPACE_10_SCROLLVIEWER_INSET_ACCEPTANCE_20261207.md)

07.12.2026 — SPACE-13 → DONE (+1). В окне «Реквизиты для КС-2 / КС-3» верх/низ групп полей приведены к общему ритму 4/7/9/10 DIP: строки подписантов используют `LayoutFormFieldMargin`, футер — `LayoutFormFooterGap`, «Закрыть» — `LayoutDialogActionGap` 8 DIP вместо 9; убрана случайная подпись с 7 DIP. Собранное окно на 780/650 DIP, `SharedSpacingOwnershipTests` 10/10, `--ks-requisites-spacing-check` и `--offline-check` PASS. [Приёмка](docs/SPACE_13_FIELD_GROUP_SPACING_ACCEPTANCE_20261207.md)

07.12.2026 — SPACE-12 → DONE (+1). Соседние элементы cost-панели используют один trailing margin: кнопки затрат СМР 6 DIP вместо 12, «Excel»/«Наценка» — 6 DIP, левый margin режимов «Материалов» 0; при переносе строки сохраняется 4 DIP. Собранный `CostSummaryPane` на 1000/640 DIP, `SharedSpacingOwnershipTests` 9/9, `--toolbar-gap-check` и `--offline-check` PASS. [Приёмка](docs/SPACE_12_TOOLBAR_GAP_ACCEPTANCE_20261207.md)

07.12.2026 — SPACE-11 → DONE (+1). Вложенный `Border` не повторяет внешний inset: header-чипы 9/2 DIP, карточки итогов 16/11 DIP с собственной рамкой/тенью, layout-slot содержимого ровно `Padding + BorderThickness`; внешний край страницы один — 24 DIP. Собранный `EstimateView` на 1615 и 1061 DIP, source-guard 3/3, `--frame-ownership-check` и `--offline-check` PASS. [Приёмка](docs/SPACE_11_FRAME_OWNERSHIP_ACCEPTANCE_20261207.md)

07.12.2026 — FONT-11 → DONE (+1). `VisualRenderingPolicy` теперь применяет `Display`/`ClearType`/`UseLayoutRounding`/`SnapsToDevicePixels` и к `Window`, и к `UserControl` (39 корней: 28+11); локальные `False`/`Ideal`/`Grayscale` не перезаписываются. Новый guard проверяет все 55 XAML. Debug build 0 ошибок, 32/32 профильных xUnit, `--visual-audit` exit 0 при Windows DPI 96. [Приёмка](docs/FONT_RENDERING_POLICY_ACCEPTANCE_20261207.md)

07.12.2026 — FONT-12 → DONE (+1). Числовых `FontSize` в C#/XAML приложения нет: два оставшихся XAML-литерала (`DeletePositionsDialog` 26, `LetterEditorWindow` 16) переведены в роли `UiWarningGlyphSize`/`UiLetterBodySize`, новый guard `XamlFontSizesUseNamedRoles` запрещает возврат числовых размеров. Debug build 0 ошибок, `DynamicTypographySourceTests` 8/8. [Приёмка](FONT_LOCAL_SIZES_ACCEPTANCE_20261207.md)

07.12.2026 — SPACE-06/07 → DONE (+2). Все 79 шаблонов с `ContentPresenter`: три chrome-рамки (`ComboBoxItem` 10,5; дерево актов 1,0; карточка отгрузок 10,7,8,7) получают `Padding` от контрола через `Setter Padding` + `{TemplateBinding Padding}`, визуальные значения не менялись. Второго inset у presenter нет, единственный литерал — документированный сдвиг иконки Qt `7,0,0,0`. Runtime-замер `ComboBoxItem` 20×10 DIP. Release 0 ошибок, `DesignClosureSourceTests` 9/9, `--layout-toggle-check` PASS; полный прогон отложен до релиза. [Приёмка](docs/PADDING_AND_GAP_ACCEPTANCE_20261207.md)

07.12.2026 — SQL-STARTUP-DELAY-20261207 IN PROGRESS: при запуске установленной C# v1.35.1 пустая смета около двух минут, затем самостоятельная загрузка. SQL-подключение процесса подтверждено серверными DMV через master, причина задержки не установлена. Ошибка 15:50:36 относится к предыдущему запуску. Только документация, код/настройки/версия не менялись; сборки/тесты и публикация не выполнялись, полный прогон отложен до релиза. [Диагностика](docs/SQL_STARTUP_DELAY_20261207.md).

07.12.2026 — меню объекта: понятные названия и одна команда создания КП внутри папки; глобальное создание папки вне меню узла. [Описание](docs/CONTEXT_MENU_TODO_20261124.md). Сборка/тесты не запускались, SQL и релиз не менялись.

07.12.2026 — SPACE-14/16 → DONE (+2). Обход реального главного окна при 1366/1920: 4 сетки и 4–5 Auto/Star-строк, пустых строк с высотой нет; отрицательных `Margin`/`Padding` и `new Thickness` с минусом нет, source-guard `NegativeMarginsAndPaddingsAreAbsent`. `--layout-toggle-check` PASS; Release 0 ошибок, `DesignClosureSourceTests` 7/7. [Приёмка](docs/EMPTY_SPACE_ACCEPTANCE_20261207.md)

07.12.2026 — SPACE-20/21 → DONE (+2). Скрытые элементы используют `Collapsed` (source-guard на `Visibility.Hidden`), скрытые кнопка и пустая страница нулевого размера; при скрытии боковой панели контент занимает освобождённые колонки (1366: 1061→1366 DIP, 1920: 1615→1920 DIP), кнопка не перекрывает контент, ширины восстанавливаются. `--layout-toggle-check` PASS; Release 0 ошибок, `DesignClosureSourceTests` 6/6. [Приёмка](docs/HIDDEN_AND_SIDEBAR_ACCEPTANCE_20261207.md)

07.12.2026 — SPACE-19 регрессия закрыта. Диалоги восстановления очереди КС-2 и закупок используют семантические отступы (`LayoutSmallPickerInset`, `LayoutCompactFooterGap`, `LayoutDialogTrailingActionGap`, новый `LayoutRecoveryActionPadding`) вместо литеральных `Thickness`; красный `DynamicUiUsesSemanticInsetsInsteadOfLiteralThickness` снова зелёный. Release 0 ошибок, 5/5 + 6/6 профильных xUnit. Статус SPACE-19 остаётся CODE READY (Windows-приёмка не выполнялась).

07.12.2026 — STATUS-05 → DONE (+1). `PageHost` доходит до нижней границы рабочей области при 1366/1920, освобождённая строка статуса 17 DIP доступна содержимому; таблица «Материалы» остаётся внутри панели, окно разворачивается нативно без `MaxWidth`/`MaxHeight`. `--status-area-check` и `--materials-grid-check` PASS; Release 0 ошибок, 20/20 xUnit. [Приёмка](docs/WORKSPACE_HEIGHT_ACCEPTANCE_20261207.md)

07.12.2026 — STATUS-04 → DONE (+1). Текущий масштаб показан в меню «Настройки» («Размер шрифта · N %»), 90% остаётся доступным и нижней границей, Ctrl+0 сбрасывает масштаб таблицы на 100%, системный PerMonitorV2 DPI сохранён. SQL-free `--status-area-check` PASS; Release 0 ошибок, 9+32+13 профильных xUnit. [Приёмка](docs/STATUS_SCALE_ACCESSIBILITY_ACCEPTANCE_20261207.md)

07.12.2026 — STATUS-03 → DONE (+1). Загрузка сметы заменяется названием документа, «Смета загружена» не остаётся; ошибки сохраняются в `StatusText` красным и доступны через «Настройки» → «Последнее сообщение программы»; постоянной строки нет. SQL-free `--status-area-check` PASS; Release 0 ошибок, `EstimateStatusSourceTests`. [Приёмка](docs/STATUS_LOAD_MESSAGE_ACCEPTANCE_20261207.md)

07.12.2026 — CTX-022.01: повторный статический inventory текущего main: 55 XAML-файлов, 44 DataGrid (42 ключа и Estimate/Stages special routes); 16 C# файлов, 21 место создания (включая 2 factory definitions), 19 потребителей с SetKey/EnableAutoGenerated/RefreshDynamic. Динамические stage/act columns используют stable IDs; inline stages остаются в адаптере Estimate; отключённые модули не менялись. Source guard теперь проверяет число конструкторов/потребителей, а не только наличие маркера в файле. Статический inventory пройден по прочитанным исходникам и поиску; WPF header/scale/restart, smoke и сборка не запускались. CTX-022 остаётся PARTIAL до проверки на Windows, .03 UNVERIFIED. БД/версия/релиз без изменений. [CTX-022](docs/CONTEXT_MENU_TODO_20261124.md).

07.12.2026 — CTX-022.01 PARTIAL: исправлена смена layout key при одновременной замене динамических колонок. Уцелевшие колонки сохраняют исходную идентичность, защиту и ширины по умолчанию, скрытые пользователем поля не превращаются в режимно исключённые; структурная перестройка использует порядок построения колонок, не предыдущий пользовательский DisplayIndex. Добавлен WPF fixture двух профилей с изменением состава и source guards; не запущены. Без SQL/версии/релиза. [CTX-022](docs/CONTEXT_MENU_TODO_20261124.md).

07.12.2026 — CTX-022.01 PARTIAL: унифицированы заголовок меню, галочки, StaysOpenOnClick, защита обязательных столбцов, возврат фактического состояния при отказе и четыре команды layout через TableColumnMenu. Смета сохраняет существующие _uiSettings, правила закупа/Р4/площадей/inline-этапов, проверку актуальности набора колонок и независимые сбросы. Остальные таблицы и этапы используют тот же UI builder. Дополнены source и WPF fixtures, не запускались. Остаток: закончить динамический inventory и Windows ПКМ/перезапуск. Без SQL, схемы, версии, релиза. [CTX-022](docs/CONTEXT_MENU_TODO_20261124.md).

07.12.2026 — UNIFY-01 (P2/BACKLOG, NOT STARTED): по просьбе владельца зарегистрирован отложенный аудит унификации схожих механизмов (сортировка, таблицы, меню, ввод, фильтры, настройки, фоновые операции и др.). Не приоритет, не начинать автоматически; [критерии](docs/UNIFICATION_TODO_20261207.md). Только документация, без изменения кода, БД или релиза.

07.12.2026 — STATUS-01 → DONE (+1). Постоянной строки состояния нет: статус-хост Collapsed/non-docked, 0 высоты при 1366 и 1920, рабочая область заполняет корень, стартовое сообщение временное в PageHost; диагностика сохранена. SQL-free `--status-area-check` PASS; Release 0 ошибок, 1+3 профильных xUnit и offline WPF PASS. [Приёмка](docs/STATUS_BAR_ACCEPTANCE_20261207.md)

07.12.2026 — STATUS-02 → DONE (+1). Технические сервер и база доступны только в «Сведениях о подключении SQL Server»: `ConnectionDetailsText` показывает `Сервер`/`База`, не выводит логин и пароль, статус-хост остаётся Collapsed. SQL-free `--status-area-check` на реальном MainWindow PASS; Release 0 ошибок, 1+3 профильных xUnit и offline WPF PASS. [Приёмка](docs/STATUS_CONNECTION_DIAGNOSTICS_ACCEPTANCE_20261207.md)

07.12.2026 — GRID-19 → DONE (+1). Числовые столбцы документных таблиц больше не сжимаются ниже содержимого: DocumentColumnFit поднимает MinWidth до измеренной ширины, лишнее уходит в горизонтальную прокрутку, ручной resize возвращает минимумы. Реальная панель «Материалы» в WPF без SQL: 1366/1920, 96/144, 0 обрезанных числовых ячеек при свободном месте; Release 0 ошибок, 27 профильных xUnit и offline WPF PASS. [Приёмка](GRID_FORMAT_COLUMNS_HEADER_FOOTER_ACCEPTANCE_20261206.md)

06.12.2026 — GRID-15, GRID-23, HDR-19, TOT-16 → DONE (+4). Текст денег и количества сведён с Python (обычный пробел в разрядах, округление половины к чётному), сохранение столбцов, шапка с длинными счётчиками и итоги при 1366/1920 измерены в живом окне. GRID-19 остаётся открытой: при 1366 в «Материалах» числовые столбцы сжаты без прокрутки. [Приёмка](GRID_FORMAT_COLUMNS_HEADER_FOOTER_ACCEPTANCE_20261206.md)

06.12.2026 — KP-TOT-19–22, ICON-07/11/12/13/15, SPACE-01 → DONE (+10). Парные Qt/WPF замеры «Итогов» КП (полоса под ИТОГО 15 DIP, белая подпись акцентной карточки, интервалы маржи) и каталог иконок 420 образцов × 2 фона; лупа поиска приведена к 16 DIP в 16 окнах, фильтры «Сводной» получили значок, «Убрать из этапов» — векторный крестик. 1041 профильный xUnit (1 отказ до этого блока). [Приёмка](KP_TOTALS_TILES_AND_ICON_ROLES_ACCEPTANCE_20261206.md)

06.12.2026 — HOME-35/36 и KP-TOT-11–18 → DONE (+10). Масштабный тест «Главной» 1/3/100/1000 объектов (виртуализация, двойной щелчок в живом окне, Pilot 4/4) и парные Qt/WPF замеры «Итогов» КП; 19 профильных xUnit. Исправлены высота заголовка «Итогов» (38) и правый отступ чисел (6). Все HOME-01…36 закрыты. [Приёмка](HOME_SCALE_AND_KP_TOTALS_LAYOUT_ACCEPTANCE_20261206.md)

06.12.2026 — HOME-25–34 → DONE (+10). Парные Qt/WPF замеры строк главной, живой WPF на одноразовой SQL-базе (Pilot 4/4, сортировка кликом по заголовку) и 13 профильных xUnit. Исправлен значок неполных данных — векторный жёлтый треугольник вместо контура шрифта. [Приёмка строк](DIRECTOR_HOME_ROWS_ACCEPTANCE_20261206.md)

06.12.2026 — HOME-12/13/15/17/19–24 → DONE (+10). Парные Qt/WPF замеры таблицы главной, живой WPF на одноразовой SQL-базе (Pilot 4/4) и 13 профильных xUnit. Исправлены пропорции колонок (вес 3,0) и положение прогресс-бара (у низа строки, как ProgressDelegate). [Приёмка таблицы](DIRECTOR_HOME_TABLE_ACCEPTANCE_20261206.md)

06.12.2026 — HOME-16 → DONE (+1). Суммы руководителя прижаты вправо, включая отрицательные значения и прочерк «—»: реальный WPF на 1615 DIP и узкой 1061 DIP, живой SQL Pilot 4/4 и 12 профильных xUnit PASS. [Приёмка выравнивания](docs/HOME_16_DIRECTOR_SUMS_ACCEPTANCE_20261206.md)

05.12.2026 — HOME-18 → DONE (+1). Длинные суммы руководителя читаются целиком: исправлен неразрывный пробел ru-RU (NBSP), из-за которого значение обрезалось в узкой ячейке. Реальный WPF на 1615 DIP и узкой 1061 DIP с горизонтальной прокруткой, живой SQL Pilot 4/4 и 12 профильных xUnit PASS. [Приёмка сумм](docs/HOME_18_DIRECTOR_MONEY_ACCEPTANCE_20261205.md)
06.12.2026 — HOME-01/02/04–11 → DONE (+10). Парные Qt/WPF замеры настоящих страниц на одних данных, живой WPF на одноразовой SQL-базе (Pilot 4/4) и 12 профильных xUnit. Исправлены кнопка экспорта (собственный шаблон QToolButton), высота фильтра 34 и строки 40 с многоточием в имени. [Приёмка главной](DIRECTOR_HOME_LAYOUT_ACCEPTANCE_20261206.md)

05.12.2026 — HOME-14 → DONE (+1). Все 10 заголовков руководителя читаются целиком на 1920×1080: реальный WPF в изолированном рабочем столе и живой SQL Pilot 4/4, плюс узкая оболочка 1061 DIP и 11 профильных xUnit PASS. [Приёмка заголовков](docs/HOME_14_DIRECTOR_HEADERS_ACCEPTANCE_20261205.md)

05.12.2026 — BAR-03 → DONE (+1). «Из справочника» видима на обычном несблокированном КП и скрыта на подписанном/этапе; право записи только отключает команды. Живой WPF-каталог, SQL Pilot 4/4 и 36 профильных xUnit PASS. [Приёмка видимости](docs/BAR_03_CATALOG_VISIBILITY_ACCEPTANCE_20261205.md)

05.12.2026 — KP-TOT-01–10 → DONE (+10). Проверены 170 ячеек «Итогов», парные Qt/WPF, 18 профильных xUnit. Исправлен фон строки «ИТОГО». [Приёмка таблицы итогов](docs/KP_TOTALS_GRID_ACCEPTANCE_20261205.md)

05.12.2026 — TOT-11–15, GRID-35, BAR-11 → DONE (+7). BAR-05/06 → N/A по решению о белой подложке. TOT-16 остаётся CODE READY до физических 125% и 150% Windows. Qt/WPF, 59 xUnit и два профильных SQL Pilot прошли. [Приёмка итогов и кнопок](docs/ESTIMATE_FOOTER_DETAIL_ACCEPTANCE_20261205.md)

05.12.2026 — HDR-01–03/07/08/15/17/20 и BAR-16 → DONE (+9). Шапка и широкая панель проверены в Qt/WPF, 61 профильный xUnit PASS. HDR-19 остаётся CODE READY до физических 125% и 150% Windows. [Приёмка шапки](docs/ESTIMATE_HEADER_LAYOUT_ACCEPTANCE_20261205.md)

05.12.2026 — GRID-24–27/29–34 → DONE (+10). Проверены цвета, выделение, рамка и кнопка добавления. Исправлено исчезновение таблицы под раскрытыми итогами в узком окне. Qt/WPF, 15 профильных xUnit PASS. [Приёмка оформления таблицы](docs/ESTIMATE_GRID_CHROME_ACCEPTANCE_20261205.md)

05.12.2026 — GRID-11–14/16–18/20–22 → DONE (+10). Приняты шрифт, геометрия ячеек и редакторов, видимость и ширины столбцов, полосы прокрутки. Qt/WPF, 66 профильных xUnit PASS. [Приёмка геометрии таблицы](docs/ESTIMATE_GRID_LAYOUT_ACCEPTANCE_20261205.md)

05.12.2026 — GRID-01–GRID-10 → DONE (+10). Проверены геометрия и выравнивание таблицы в WPF и Qt. Исправлено выравнивание заголовков площади. 25 профильных xUnit PASS, ревизия демо-БД совпала до и после. [Приёмка таблицы сметы](docs/ESTIMATE_GRID_ACCEPTANCE_20261205.md)

05.12.2026 — TOT-01–TOT-10 → DONE (+10). Проверены карточки итогов и их сворачивание в WPF и Qt. Высота денежных полей приведена к 29 DIP. 25 профильных xUnit PASS, ревизия демо-БД совпала до и после. [Приёмка итогов сметы](docs/ESTIMATE_FOOTER_ACCEPTANCE_20261205.md)

05.12.2026 — BAR-01/02/04/07/08/09/10/12/13/14 → DONE (+10). Проверена панель сметы в WPF и Qt, исправлены интервалы групп и ширина поиска. 31 профильный xUnit и 4 проверки SQL Pilot PASS. [Приёмка панели сметы](docs/ESTIMATE_TOOLBAR_ACCEPTANCE_20261205.md)

05.12.2026 — HDR-04/05/06/09/13/14/16/18 и ICON-01 DONE (+9). Исправлены минимальные ширины «Сводной» и «Итогов», проверены шапка и общие значки в WPF и Qt. 31 профильный xUnit PASS. [Приёмка шапки](docs/DOCUMENT_HEADER_GLYPHS_ACCEPTANCE_20261204.md#приёмка-шапки-05122026)

05.12.2026 — ICON-09 DONE. В реальном WPF проверены размеры кнопок, центрирование и попадание по кнопке за пределами значка. 29 профильных xUnit PASS. [Приёмка ICON-09](docs/TOOLBAR_ICONS_ACCEPTANCE_20261204.md#icon-09)

05.12.2026 — NAV-06/07/08/12/14/16/17/20 → DONE (+8): все NAV-01..21 закрыты. Парная приёмка настоящих C# и Python на демо-БД: 51 состояние панели, общая матрица всех типов строк, 157/157 проверок Qt/WPF. Исправлены строки 33 DIP, положение синей полоски, доли действий, состояния «Из Excel», фокус бренда и живая иконка окна. Release 0 ошибок / 1 предупреждение, 92 профильных xUnit, nav-surface/header-glyph/полный offline WPF PASS. Полный прогон отложен до релиза, QA-14 открыта; v1.35.1 сохранена, рабочая БД не открывалась. [Отчёт](docs/NAV_PAIRED_ACCEPTANCE_20261205.md).

04.12.2026 — HDR-10/11/12 → DONE (+3): значки вкладок КП/договора, калькулятор себестоимости и Закупки/Выдача/КС приняты в 126 WPF-сочетаниях normal/selected/disabled, двух ширинах и трёх шрифтах; независимость выбора кешированных документов PASS, 18 профильных xUnit PASS. Код приложения не менялся, добавлена оснастка. Полный прогон отложен до релиза, QA-14 открыта. v1.35.1 сохранена, не опубликовано/не установлено. [приёмка HDR-10/11/12](DOCUMENT_HEADER_GLYPHS_ACCEPTANCE_20261204.md).

04.12.2026 — ICON-06/08/14 → DONE (+3): общий SvgGlyphViewbox в Материалах/Сводной, исходные viewport шапки 28/20/18 и по одному glyph на экспортах КС-3. Отдельный WPF без SQL: 171 измерение кнопок PASS; 150 подписей без двойных иконок; 29 профильных xUnit PASS. Полный прогон отложен до релиза, физическая DPI-приёмка QA-14 открыта. v1.35.1 сохранена, не опубликовано/не установлено. [приёмка ICON-06/08/14](TOOLBAR_ICONS_ACCEPTANCE_20261204.md).

04.12.2026 — NAV-04/05/09/10/11/13/15 → DONE (+7): реальные шаблоны боковой панели, 42 строки в трёх режимах/трёх ширинах, 15 Qt/WPF-пар и 19 профильных xUnit PASS; исправлен сдвиг подсказки поиска на 1 DIP. Release 0 ошибок / 74 предупреждения. Полный прогон отложен до релиза, физическая DPI-приёмка QA-14 открыта. v1.35.1 сохранена, не опубликовано/не установлено, рабочая БД не открывалась. [приёмка семи NAV](NAV_SURFACE_ACCEPTANCE_20261204.md).

04.12.2026 — BUG-F60 DONE в исходниках: устранён ложный запрет удаления исходного КП из-за legacy-ссылки base_contract_id обычного производного kp/main. Связь сохраняется в строгом kp_source_links, отсоединяется вместе с удалением и восстанавливается на новый ID только без изменения чужой связи/объекта/статуса. Реальные этапы/ДС/акты защищены. Прежний отказ точно воспроизведён на 9d355b82; синтетический SQL с 2501 строкой и NO ACTION FK, rollback/guards/Forget PASS, 147 профильных xUnit PASS, Release 0 ошибок / 74 предупреждения. Полный прогон отложен до релиза. v1.35.1 прежняя, не опубликовано/не установлено, рабочая БД не открывалась/не копировалась. [Отчёт](docs/BUG_F60_KP_SOURCE_DELETE_20261204.md).

04.12.2026 — NAV-02/NAV-03 DONE: оптический размер menu/chevron приведён к реальному Qt QToolButton (16 DIP) при сохранении viewport 20/18 и областей нажатия. Шесть Qt/WPF-пар при 96/120/144 растровом DPI, реальный Windows 96 DPI, вложенное синтетическое дерево и скрытие/возврат панели PASS; профильные 6 xUnit PASS, Release 0 ошибок. Полный прогон отложен до релиза. Не опубликовано/не установлено, v1.35.1 прежняя, рабочая БД не открывалась. [Отчёт](docs/NAV_02_03_ACCEPTANCE_20261204.md).

04.12.2026 — DOC-TEST-POLICY-01: прямое правило владельца записано в AGENTS.md. Полный прогон — только при отдельно разрешённом релизе, один раз без дублирования; при обычной работе — необходимые сборки/точечные проверки и явное указание отложенного полного прогона. Предыдущие требования полного прогона в конце блока заменены. Только документация, код/скрипты/версия v1.35.1 не менялись; сборки/тесты не запускались, не опубликовано/не установлено. [Подробности](docs/CHANGELOG.md).

04.12.2026 — UI-VIEW-BUTTON-BG-01 / RELEASE-SINGLE-BUNDLE-01: «Группировка» и «Сортировка» получили обычный белый стиль без изменения общей темы. Подготовлен один shared-runtime ZIP + два Framework-входа по 37 KB; комплект 73,35 MiB вместо 205,45 MiB (−64,3%). Общая упаковка для локального ReleaseBuilder/скрипта и workflow. Release 0 ошибок, 4265 xUnit (без пяти legacy-сверок), полный offline WPF, 20 packaging-проверок, проверки bootstrap/хешей/ZIP/host и app-local runtime PASS. Новый онлайн-переход и установка не выполнялись. v1.35.1 и RELEASE_VERSION сохранены; не опубликовано/не установлено, рабочая БД не открывалась/не копировалась. [Отчёт](docs/BUTTONS_SINGLE_RELEASE_20261204.md).

04.12.2026 — По прямой команде владельца выпущен C# v1.35.1: перенос отдельной КС-2 в дереве КС-3 требует явного подтверждения даты принимающей КС-3; добавлены движущаяся полупрозрачная копия, синяя линия вставки, локальный слой и прокрутка у края, убран вложенный пункт переноса. Исправлена обратная связь drag. Release 0 ошибок, 4265/4265 релизных тестов PASS; полный offline WPF и профильные 96/144/192 DPI проверены на 082c9e63. Тег/исходники 77640ff6; подтверждены 7/7 SHA-256, latest и точный тег. https://github.com/xBonkx/CsharpGMC/releases/tag/v1.35.1. Рабочая БД, книги и установка не менялись. [Подробности](docs/CHANGELOG.md).

04.12.2026 — По прямой команде владельца выпущен C# v1.35.0: КС-3 с необязательными удержаниями и компактным предпросмотром, автоматические отчётные даты, обновлённые свойства КС-2, подсветка и разделение навигации актов, сохранение итогов оборудования в КП, единые тематические диалоги. Исправлены три регрессии исходных проверок. Release 0 ошибок, 4263/4263 релизных тестов PASS. Тег/исходники 8745ac14; подтверждены 7/7 SHA-256, latest и точный тег. https://github.com/xBonkx/CsharpGMC/releases/tag/v1.35.0. Рабочая БД, книги и установка не менялись. [Подробности](docs/CHANGELOG.md).

04.12.2026 — KP-IMPORT-TOTALS-01 DONE в исходниках: промежуточный итог оборудования больше не теряет СМР/транспорт; несовпадения строк (клиент/закупка/работы) и отсутствие кэша формул вызывают предупреждение с листом/причиной, по умолчанию «Нет». Все 10 КП / 16 листов / 239 позиций и 484 формулы независимо сверены Python: итоговые суммы совпали с Excel. Release 0 ошибок, 4258/4258 xUnit, полный offline WPF и одноразовый SQL 4/4 на 2501 строке PASS. Не опубликовано/не установлено, версии/RELEASE_VERSION и рабочая БД без изменений. Новый ID вне исторической сводки 417. [Подробности](docs/KP_IMPORT_TOTALS_FIX_20261204.md).

04.12.2026 — По прямой команде владельца опубликован C# v1.34.4: исправлено оформление накопительной (целые количества без точек, размеры столбцов, перенос/высота строк, подбор чисел по всем позициям). Тег/исходники 905f1f2c; Release 0 ошибок, 4240/4240 релизных тестов PASS. Подтверждены SHA-256 4/4, обе версии ZIP 1.34.4 / SQL 32, latest и точный тег. https://github.com/xBonkx/CsharpGMC/releases/tag/v1.34.4. Рабочая БД и книги не менялись; установка/перезапуск не выполнялись. В этом шаге только документация; RELEASE_VERSION и Python не менялись. [Подробности](docs/CHANGELOG.md).

04.12.2026 — KS-PROGRESS-LAYOUT-01 DONE в исходниках: размеры столбцов накопительной ограничены, наименования переносятся с расчётом высоты, числовые столбцы учитывают все строки и итоги, шапка объединена по ширине. Release build 0 ошибок / 75 предупреждений; профильный XLSX roundtrip на 220 позициях PASS. Рабочая БД/Excel не открывались, исходная книга по переданному пути отсутствовала; проверено на синтетических данных. Версия сохранена, не опубликовано/не установлено. [Подробности](docs/CHANGELOG.md).

04.12.2026 — UI-BUTTON-RESTORE-01 DONE в исходниках: выяснено, что серые фоны введены 03.12 коммитом 164bb1b3 (UI-BUTTON-CHROME-01). По уточнению владельца восстановлены точные прежние значения белых/прозрачных кнопок и рамок; оба файла темы совпадают с 164bb1b3^. SVG/цвета значков, активные/disabled состояния и исправление групп вкладок v1.34.3 сохранены. Release 0 ошибок, 4245 xUnit и полный offline WPF PASS на свежем main 4f7d3693; SQL не запускался. Не опубликовано/не установлено, версия и RELEASE_VERSION не менялись. [Причина и проверка](docs/RESTORE_BUTTON_THEME_20261204.md).

04.12.2026 — KS-PROGRESS-NUMBER-FORMAT-01 DONE в исходниках: экспорт накопительной (Сводная) больше не оставляет точку после целых количеств; дробные объёмы, исходные значения и деньги сохранены. Release build 0 ошибок / 84 предупреждения; профильный XLSX roundtrip PASS. Рабочая БД/Excel не открывались, окна не переключались. Версия не менялась; не опубликовано/не установлено. [Подробности](docs/CHANGELOG.md).

04.12.2026 — По прямой команде владельца опубликован C# v1.34.3: независимое выделение вкладок кешированных КП/договоров и импорт без справочных цен с сохранением цен из Excel. Исходники/тег 7519c0b67c06bf9583675b1a3f654b9e9450768e. Release 0 ошибок, релизный xUnit 4240/4240 PASS; полная приёмка 4245/4245 + WPF + SQL 4/4 на 2501 позиции. SHA-256 всех четырёх вложений, обе версии архивов 1.34.3 / SQL 32, stable/latest и тег подтверждены. https://github.com/xBonkx/CsharpGMC/releases/tag/v1.34.3. Рабочая БД/данные не менялись, отдельная установка не выполнялась. [Отчёт](docs/TAB_SELECTION_IMPORT_PRICES_20261204.md#выпуск-v1343).

04.12.2026 — KP-TAB-SELECTION-01 / IMPORT-NO-CATALOG-PRICE-01 DONE в исходниках: исправлен сброс выделения вкладок между кешированными документами (глобальные RadioButton.GroupName заменены локальной группировкой по панели); отменена подстановка справочных цен при новом импорте, цены из самого Excel сохраняются. Регрессия вкладок FAIL до / PASS после, 4245 xUnit, полный WPF, SQL 4/4 на 2501 позиции PASS, Release 0 ошибок. По прямой команде владельца готовится v1.34.3; публикация пока не подтверждена. Рабочие данные и Python не менялись. [Отчёт](docs/TAB_SELECTION_IMPORT_PRICES_20261204.md).

04.12.2026 — По отдельной команде владельца опубликован C# v1.34.2: простой импорт Excel как в Python, объёмы/цены/три режима м² и удаление/восстановление КП. Локальная релизная сборка 0 ошибок, 4240/4240 релизных xUnit (штатный фильтр пяти legacy-проверок локальной base.db); полная приёмка исходников ранее 4245/4245, WPF и SQL 4/4 PASS. Все четыре вложения подтверждены по SHA-256 GitHub, обе версии архивов 1.34.2 / SQL 32, latest и тег на 3c85525b подтверждены. https://github.com/xBonkx/CsharpGMC/releases/tag/v1.34.2. Рабочая БД/схема не менялись; отдельная установка не выполнялась. [Отчёт](docs/EXCEL_IMPORT_PYTHON_PARITY_20261204.md#выпуск-v1342).

04.12.2026 — EXCEL-IMPORT-PYTHON-01 / KP-TRASH-DIRECTORY-01 DONE в исходниках: новый импорт сразу открывает простой предпросмотр Python; шапка и системы в B, пустые единицы без потери строк, цены из справочника, три варианта м² одной транзакцией; удаление/восстановление КП с проверенными справочными связями и обратимостью м². 4245 xUnit, полный offline WPF, четыре локальных XLSX (238/1188/276/276 строк), 102 числовых примера Python, синтетический SQL 4/4 на 2501 позиции PASS; Release 0 ошибок. v1.34.1 сохранена, не опубликовано/не установлено, рабочая БД не открывалась. [Отчёт и границы](docs/EXCEL_IMPORT_PYTHON_PARITY_20261204.md).

03.12.2026 — CTX-047.02 DONE. Повторно проверен инвентарь Python: 163/163 файлов и 1415/1415 строк и категорий. Родитель остаётся открытым, общий счётчик без изменений. [Приёмка](docs/CTX_04702_PYTHON_INVENTORY_20261129.md#контрольная-приёмка-03122026).

03.12.2026 — CTX-047.01 и CTX-048.01 DONE. Сверены 1173/1173 пути и 2530/2530 строк инвентаризации C#; Python-тесты схемы и валидатора меню 6/6 PASS. Родители открыты, основной счётчик без изменений. [Приёмка](docs/CTX_04701_CSHARP_INVENTORY_20261129.md#контрольная-приёмка-ctx-04701-и-ctx-04801--03122026).

03.12.2026 — NAV-01/18/19/21 и ICON-02/03/04/05/10/16 DONE. Приняты общие иконки и контуры бокового дерева в WPF и Python. [Результаты](docs/DESIGN_SCANNER_QA_20261201.md#приёмка-иконок-и-дерева-03122026).

03.12.2026 — BUG-F59 и пакеты .01–.03 DONE. Закрыта приёмка сортировки «Сводной» на 2505 позициях и исправлен сброс по третьему щелчку заголовка WPF. [Результаты](docs/BUG_F59_SUMMARY_SORT_20261202.md#приёмка-03122026).

03.12.2026 — QA-06/07/11 DONE. Парные кадры четырёх вкладок КП проверены фоном. KP-COST-PARITY-01 P1 / NOT STARTED — проверить одинаковое разнесение материалов и СМР на «Итогах» и согласованность со «Сводной». [Отчёт](docs/DESIGN_SCANNER_QA_20261201.md#приёмка-qa-0607-и-qa-11-03122026).

03.12.2026 — KS-PRINT-LONG-TEXT-01 DONE. Исправлен перенос длинного слова при печати КС-2 из Excel и в PDF. [Приёмка](docs/KS_EXPORT_PARITY.md#ks-print-long-text-01).

03.12.2026 — ARCH-SIZE-01 и ARCH-SIZE-08 DONE. Закрыты дочерние ARCH-SIZE-01.01/.02. Проверены полный инвентарь, карта типов и сравнение роста. [Результаты](docs/ARCHITECTURE_SIZE_TODO_20261126.md#приёмка-инвентаризации-исходников-03122026).

03.12.2026 — Приняты 4 задачи печати КС; исправлена формула длинного акта. [Результаты](docs/KS_EXPORT_PARITY.md#приёмка-стандартных-печатных-форм-03122026).

03.12.2026 — KS-DATE-LABEL-01 DONE. Подписи даты составления напечатаны в КС-2 и КС-3. [Приёмка](docs/KS_EXPORT_PARITY.md#приёмка-стандартных-печатных-форм-03122026).

03.12.2026 — KS-PRINT-ONCE-01 DONE. Заголовки таблиц и списков печатаются на первой странице соответствующей формы. [Приёмка](docs/KS_EXPORT_PARITY.md#приёмка-стандартных-печатных-форм-03122026).

03.12.2026 — UI-BUTTON-CHROME-01 CODE READY. Обычные вкладки и инструменты получили различимую заливку и рамку; визуальная приёмка кнопок открыта.

03.12.2026 — v1.34.1 опубликован: исправлено сетевое подключение с SERV к утверждённой базе GmcSmetaPilot_Cutover_20261125 по DNS-имени DIMA. Защита записи принимает `tcp:DIMA,1433` наряду с `tcp:192.168.1.46,1433`; лаунчер выбирает DIMA, если имя разрешается, иначе прежний IP. TLS проверяется по сертификату DIMA. Полный xUnit 4236/4236 PASS, Release 0 ошибок; рабочая БД и схема не менялись. [CHANGELOG](docs/CHANGELOG.md).

03.12.2026 — KS-VAT-BOLD-01 DONE. Подпись и сумма НДС выделены жирным в КС-2 Excel и PDF. [Приёмка](docs/KS_EXPORT_PARITY.md#приёмка-стандартных-печатных-форм-03122026).

03.12.2026 — KS-COMPANY-HEADER-01 DONE. Проверены оба юрлица в Excel и PDF, включая основное соглашение и ДС. В прямой PDF КС-3 добавлена строка подрядчика. [Приёмка](docs/KS_EXPORT_PARITY.md#приёмка-реквизитов-и-юрлиц-кс-03122026).

03.12.2026 — KS-PRINT-REKV-01 DONE. КС-2 и КС-3 печатают по одной линии подписи на сторону. Приняты предупреждение, переход к точной карточке и повторная подготовка экспорта после сохранения. [Приёмка](docs/KS_EXPORT_PARITY.md#приёмка-реквизитов-и-юрлиц-кс-03122026).

03.12.2026 — KS-DS-HEADER-01 DONE. Пустые строки ДС скрыты, заполненные реквизиты выводятся. [Приёмка](docs/KS_EXPORT_PARITY.md#приёмка-стандартных-печатных-форм-03122026).

03.12.2026 — LAUNCHER-OFFLINE-01 CODE READY: первая установка из локального доверенного комплекта выпуска без GitHub, проверка SHA-256/метаданных, сохранение штатного запуска установленной копии и защиты указателя. Добавлены синтетические тесты; build/xUnit/Windows offline acceptance не запускались. Релиз и рабочая БД без изменений. [Инструкция и остаток](tools/launcher/README.md).

03.12.2026 — PDF КП показывает посистемные итоги и сверенные с Excel суммы. [Проверки](docs/CONTRACT_EXPORT_PARITY.md#посистемный-смр-в-pdf-кп).

03.12.2026 — в Excel КП сохраняется собственный СМР раздела без печатных материалов. [Проверка](docs/CONTRACT_EXPORT_PARITY.md#посистемный-смр-в-excel-кп).

03.12.2026 — экспорт КП доступен сразу после переноса СМР. В «Материалах» добавлен ввод единицы и количества одним щелчком. [Результаты](docs/INTERACTION_UNDO_SUMMARY_20261202.md#экспорт-кп-после-переноса-смр-и-ввод-в-материалах).

02.12.2026 — TRANSPORT-SMR-PARITY-01: сверены два окна с Python. Исправлен расчёт транспорта и проверен перенос СМР. [Проверки](docs/INTERACTION_UNDO_SUMMARY_20261202.md#окна-транспорта-и-переноса-смр).

02.12.2026 — ESTIMATE-TOOLBAR-01: проверка кнопок вкладки «Смета» и исправление сортировки и суммы группы. [Результаты](docs/INTERACTION_UNDO_SUMMARY_20261202.md#проверка-кнопок-сметы).

02.12.2026 — COST-TAB-CHECK-02: живая проверка кнопок, мгновенных правок и отмены на трёх вкладках. [Результаты](docs/INTERACTION_UNDO_SUMMARY_20261202.md#проверка-кнопок-трёх-вкладок).

02.12.2026 — COST-TAB-QUEUE-01: перенос фонового ввода из «Сводной» на «Материалы» и «Итоги». [Реализация и проверки](docs/INTERACTION_UNDO_SUMMARY_20261202.md#фоновые-правки-материалов-и-итогов).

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


15.12.2026 — R11.04 PARTIAL / claim released s01/r11-04-bulk-price-1726b: [PR #145](https://github.com/xBonkx/CsharpGMC/pull/145) merged `0cf18c28`: numeric paste pins contract, connection, scoped session, view/stage state and exact anchor/current row/column/range, rechecks after modal and legacy gate, rejects active editor; captured SQL and Undo target. Existing FIFO/atomic writer/receipt/readback preserved, no extra SQL. Context7 /dotnet/wpf nested Dispatcher loop. Existing AtomicPasteEvidenceSourceTests extended; 11/11 source checks, both merged blobs verified. SDK/xUnit/live SQL/WPF not executed. R60, R43, R11.06 and R11.04 remain open; working DB/version/release unchanged.

15.12.2026 — S-01 R54.03/.06/R63.07 PARTIAL: [PR #153](https://github.com/xBonkx/CsharpGMC/pull/153) merged (`ed51b1a1`), four stage object-identity fences corrected, 23 static checks/5 merged blobs. Legacy Core guard audit 94 transaction entries; own claims released. Remaining tag/rule fences, retained UI/external paths, SDK/live SQL/WPF/performance checks. [TODO](docs/S1_REMAINING_STEPS_20261214.md).


15.12.2026 — R34.01/R34.03 PARTIAL / RELEASED (s01-chat-shipment-fix-2212): [PR #171 merged](https://github.com/xBonkx/CsharpGMC/pull/171) — shared native header proof AddRows/Fix, удалён дублирующий owner COUNT Fix, прежний terminal batch и guards. Код +91/−69, тесты +31/−5; 24/24 static, 4/4 merged blobs, 6 новых не запущенных cases. Owned writer/IDs/generated fixed_at/aggregate residual и runtime открыты. Claim снят. [R-ID](docs/S1_REMAINING_STEPS_20261214.md).
