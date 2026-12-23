24.12.2026 · S-01. Прежний №07 (R41.21/22) убран из S1_START.md. Карточка A1121 в S1_ACCEPT_A1000.md дополнена и включена в указатель S1_ACCEPTANCE.md после A1120. Карта номеров для CURRENT_TASK.md и очереди — №01–06 без изменений, №08–17 → №07–16, 17.1–17.4 → 16.1–16.4. Проверена непрерывность нумерации. Только документация, без сборки, смены версии и релиза.

23.12.2026 — S-01: комплексное исправление Enter/FIFO по сообщению владельца — [приёмка №A1031–A1036](S1_ACCEPT_A1000.md#s01-accept-a1031). Единый допуск/отзыв только own confirmed readback, точные disjoint native scopes, все 5 вкладок проходят настоящий WPF held writer/readback. КС переиспользует FIFO и act-specific receipt series. Production +717/−101; 254/269 (15 прежних), 5/5 WPF Enter, дополнительно 13/14 checks и strict synthetic SQL R11 6/6. Родительские №01–17 открыты; legacy/installation guards не отключались. Версия и релиз без изменений.

23.12.2026 — S-01: семь сценариев — [приёмка №A1024–A1030](S1_ACCEPT_A1000.md#s01-accept-a1024). Стабильные ширины Сводной при 6 прокрутках, retail sorting, shared header 2→1 SELECT, actual retained discount visits, 7 percent inverse, Ctrl+D несмежных семей, multi 1:1 mapping. Родительские №01–17 открыты, мгновенный ввод/суммы приоритет. Production +281/−188; результаты проверок в карточке. Версия и релиз без изменений.

23.12.2026 — S-01: шесть сценариев — [приёмка №A1018–A1023](S1_ACCEPT_A1000.md#s01-accept-a1018). Ранний поиск/fold Сводной: сохранён real prefix и фоновый latest view; холодные Итоги 2→1 SELECT, cold accepted discount, 8 direct inverse article, multi Ctrl+D, явная 1:1 mapping. Родительские №01–17 открыты, без перенумерации. Production +368/−89; результаты проверок в карточке. Версия и релиз без изменений.

23.12.2026 — S-01: шесть сценариев — [приёмка №A1012–A1017](S1_ACCEPT_A1000.md#s01-accept-a1012). Срочный баг дёрганья Сводной: нет fit от невидимого хвоста и обратного resize/reflow цикла, 3300 строк/0 invalidations. Один проход расчёта этапов, независимый Факт по счёту, точечный Undo/Redo ПНР/транспорта, multi-formula Ctrl+V, новые ключи repeat append. №09/10 и ранний поиск/сворачивание конкретно заблокированы; родительские №01–17 открыты. Production +520/−120. Сборка и проверки в карточке. Версия и релиз без изменений.

23.12.2026 — S-01: шесть сценариев — [приёмка №A1006–A1011](S1_ACCEPT_A1000.md#s01-accept-a1006). Общий OpeningGridRows КС, 2→1 проекция финансового графа, независимая пометка той же строки, Ctrl+D, прямые комплектующие repeat append, общие legal signer поля/допуск. Архив пары и catalog merge/price всё ещё без native protected writer; №01–17 без перенумерации, полного родительского закрытия нет. Production +604/−213, проверки в карточке. Версия и релиз без изменений.

23.12.2026 — S-01: шесть конкретных сценариев — [приёмка №A1000–A1005](S1_ACCEPT_A1000.md#s01-accept-a1000). Настоящий каскад КП в общем binder, одна карта membership, независимая пометка после fixed-sum, формульная семья в существующем разделе, смешанный append с unchanged и организация подписанта. №01–17 без перенумерации: полного родительского закрытия нет. Числовые 500–999 исчерпаны; новые коды приёмки A1000+ не пересекаются с архивом 1000+, прежние ID сохранены. Production +695/−168, адресные проверки в карточке. Версия и релиз без изменений.

23.12.2026 — S-01 №03/04/12/13/15/17.2/17.3: шесть независимых сценариев CODE READY, [№994–999](S1_ACCEPT_662.md#s01-accept-994). Код +621/−339 без тестов/docs. Общие BindOpeningRows, native ReadOnlyDictionary/graph decoder ownership, DiscountPriceDisplay/AcceptedMoneyImage/lease, exact formula map и typed existing bulk/Undo, multi-key membership/CreateSummaryBatch и common target-only append removal. Убраны отдельный overlay Сводной, повторная копия numeric/graph originals и scan Contract, повторный расчёт принятой скидки между вкладками. №05 mixed sale+plan не включён, для него нужен atomic mixed field/inbound act dependency proof. Windows Release `dotnet build GmcSmeta.slnx`: 469 предупреждений / 0 ошибок. Адресные xUnit 229/231 PASS, 0 пропусков. Два прежних EmbeddedCostReadbackProjectionSourceTests (SummaryReadbackPreparesDetachedRowsAndRejectsSupersededOptions, SummaryIndicesFollowTheCurrentQueuedSnapshot) воспроизведены с исходными src fd124c3 и тем же бинарником. `--materials-prewarm-check` PASS (включая SummaryCheckedOpeningChecks на 2601 строке без SQL), `SummaryRowSequenceChecks.Run`, `SummarySelectedFirstSupplierChecks.Run` PASS. Полный прогон, живая SQL/WPF на 2500+ строк/двух клиентах, native append SQL acceptance и №785 не выполнялись. БД/версия/релиз без изменений. Целиком новых закрытых родителей нет, №01–17 сохранены.

23.12.2026 — S-01 №03/05/13/15/17.3/17.4: шесть независимых сценариев CODE READY, [№988–993](S1_ACCEPT_662.md#s01-accept-988). Код +754/−161 без тестов/docs. Общие indexed independence/receipt FIFO и Project, AcceptedMoneyImage/lease, ReuseMaterialRows/MaterialsMerge, CreateCellsCore/RequireSummaryPlanClearFacts, bulk SqlServerPaste и existing protected identity, SqlExcelAppend/SystemRemoval/target-only proof/audit. Убраны широкое чтение mixed literal series, повторный расчёт фиксированной скидки и форматирование листьев. №17.1: MONEY ACTIVATION STOP, подтверждённое расхождение row/contract и writer FinancialDigest/early/pending proof; никаких новых dormant mechanisms и денежной правки. Windows Release `dotnet build GmcSmeta.slnx`: 469 предупреждений / 0 ошибок. Адресные xUnit 232/238 PASS, 0 пропусков. Шесть прежних source-сбоев SpecificationUpdateEntrySourceTests (2), MaterialsViewMenuSourceTests (2), EmbeddedCostReadbackProjectionSourceTests (2) воспроизведены с исходными src a212fdd и тем же тестовым бинарником. `--materials-visible-check` PASS (2601 warm regroup, 25000 positions filter/reference), `SummaryPriceExchangeChecks.Run` и `SummaryTransportExchangeChecks.Run` PASS (реальные XLSX). Полный прогон, живая SQL/WPF на 2500+ строк/двух клиентах, native append SQL acceptance и №785 не выполнялись. БД/версия/релиз без изменений. Целиком новых закрытых родителей нет, №01–17 сохранены.

23.12.2026 — S-01 №17.1 (согласованная инфраструктура доказательства) и №06 (CODE READY), [№986–987](S1_ACCEPT_662.md#s01-accept-986). Код +563/−86 без тестов/docs. Один общий OrdinarySaleEvidence/OrdinarySalePublication, native Python rounding helper, TagRules exact false, существующий SqlLinkedFinancialGraph и raw data из readback всех трёх представлений в том же Snapshot; дополнительные запросы не добавлены, суммы не переключены. №17.1 остаётся открытой до first-frame/accepted postimage/aggregate/Undo proof по всем трём. №03: подтверждён blocker target-only inverse ExcelAppendV2/duplicate audit; legacy не включён. Windows Release `dotnet build GmcSmeta.slnx`: 469 предупреждений / 0 ошибок. Адресные xUnit 230/233 PASS, 0 пропусков. Три прежних source-сбоя EstimateReloadSchedulingSourceTests.Audit2500ReusesStageRowsRestoresEscapeAndPreparesGroupsOffDispatcher, SqlMaterialsPlannedPurchaseTests.SummaryIndentForARegularSystemPositionDoesNotBlockIdentityInput и ScopedMaterialsFeedSourceTests.SupplierRequestUsesTheEstimateOwnerAndChecksExactAckAndUndo воспроизведены с исходными src 8df537f и тем же тестовым бинарником. 14 golden ожиданий независимо сверены CPython. Живая SQL/WPF на 2500+ строк/двух клиентах, полный прогон и №785 не выполнялись. БД/версия/релиз без изменений. Целиком новых закрытых родителей нет, №01–17 сохранены.

23.12.2026 — S-01 №05/06/13/15/17.3/17.4: шесть независимых сценариев CODE READY, [№980–985](S1_ACCEPT_662.md#s01-accept-980). Код +619/−343 без тестов/docs. Общие PrepareCheckedMaterialsGridAsync/BindOpeningRows, ReadCellOriginals/native terms/Project, AcceptedMoneyImage/EstimateEditPreview/Totals, SystemNote и inverse, SummaryPriceExchange/CreateCellsCore/RequireSummaryPlanClearFacts, ProtectedDeletionQueries/линейный accumulator. Убраны отдельный слой предпросмотра, повторное полное финансовое чтение пары qty+price и повторный расчёт принятой скидки между вкладками. №17.1: выявлен источник TagsSql и необходимость сквозного native DTO/tag; денежная политика не изменена. Windows Release `dotnet build GmcSmeta.slnx`: 469 предупреждений / 0 ошибок. Адресные xUnit 203/207 PASS, 0 пропусков. Четыре прежних source-сбоя MaterialsPrewarmSourceTests (1), EmbeddedCostReadbackProjectionSourceTests (2), ScopedMaterialsFeedSourceTests (1) воспроизведены с исходными src 6790378 и тем же тестовым бинарником. `--materials-prewarm-check` PASS (синтетический WPF, в том числе 6204 позиции, delayed success/failure, без SQL), `SummaryPriceExchangeChecks.Run` и `SummaryTransportExchangeChecks.Run` PASS (реальный XLSX). Полный прогон, живая SQL/WPF на 2500+ строк/двух клиентах, №785 не выполнялись. БД/версия/релиз без изменений. Целиком новых закрытых родителей нет, №01–17 сохранены.

23.12.2026 — S-01 №04/06/12/13/15/17.2/17.3: шесть независимых сценариев CODE READY, [№974–979](S1_ACCEPT_662.md#s01-accept-974). Код +598/−204 без тестов/docs. Общие механизмы BindOpeningRows, единый CompanyQuantity/MaterialOperandSql, AcceptedMoneyImage/EstimateEditPreview/Totals, CreateSummaryBatch и native range, ProtectedDeletionQueries/NumberRows/KsFinancialPolicy. Убран один SQL roundtrip планов, повторный расчёт принятой группы между вкладками, O(строки×кандидаты) расчёт удаления; реальная коллекция Материалов дополняется, не заменяется. Два guard №972 исправлены. №17.1: общий raw DTO/tag ещё отсутствует, округление не изменено. Windows Release `dotnet build GmcSmeta.slnx`: 467 предупреждений / 0 ошибок. Адресные xUnit 275/280 PASS, 0 пропусков. Пять прежних source-сбоев MaterialsViewMenuSourceTests (2), EmbeddedCostReadbackProjectionSourceTests (2), SqlMaterialsPlannedPurchaseTests (1) воспроизведены с исходными src e0ad996 на тех же assertions и бинарнике. `--materials-prewarm-check` PASS (синтетический WPF, в том числе 6601 строка, смена владельца и сохранение selection, без SQL), `SummarySelectedFirstSupplierChecks.Run` PASS. Полный прогон, живая SQL/WPF на 2500+ строк/двух клиентах и №785 не выполнялись. БД/версия/релиз без изменений. Целиком новых закрытых родителей нет, №01–17 сохранены.

23.12.2026 — S-01 №06/12/13/15/17.4: пять независимых сценариев CODE READY, [№969–973](S1_ACCEPT_662.md#s01-accept-969). Работа №17.3 qty→тёплый КП не дублирована: параллельный main 0d105d1 уже реализовал общий AcceptedMoneyImage, [№968](S1_ACCEPT_662.md#s01-accept-968); перед сборкой обновлён baseline, совпадающий diff исключён. Код +478/−120 без тестов/docs. Переиспользованы KsActAllocation.Resolve, #956 literal owner/native proof и SqlLinkedFinancialGraph.Project, EstimateEditPreview/Totals/Statistics и ScopedDocumentMoneyDisplay, EnqueueScopedBurstInput/ReadReceiptValues, ProtectedDeletionQueries/DeleteExtraLineCore/NumberRows/ProjectActSections. Убраны полный обход Line при ручной разбивке и повторное широкое финансовое чтение при точном собственном literal postimage. Windows Release `dotnet build GmcSmeta.slnx`: 464 предупреждения / 0 ошибок. Адресные xUnit 255/256 PASS, 0 пропусков. Прежний source-сбой SqlMaterialsPlannedPurchaseTests.SummaryIndentForARegularSystemPositionDoesNotBlockIdentityInput воспроизведён на той же assertion с исходными src 0d105d1 и тем же тестовым бинарником. Полный прогон, живая SQL/WPF на 2500+ строк/двух клиентах и №785 не выполнялись. БД/версия/релиз без изменений. Целиком новых закрытых родителей нет, №01–17 сохранены.

23.12.2026 — S-01 R38.03 / R18. Создание КП из остатка этапов передано в [приёмку №964](S1_ACCEPT_662.md#s01-accept-964). В S1_START прежние №02–20 стали №01–19, подпункты 20.1–4 стали 19.1–4. R-ID и номера приёмки сохранены.

23.12.2026 — S-01 №07/17/20.1–4: общий company SQL для quantity/plan (пара 2→1), один обход native graph, общая подготовленная sale проекция Материалы→тёплый КП, повторный КП literal ClientBasis без полного скана, процент СМР в общем FIFO, multiselect очистки плана — [№959–963](S1_ACCEPT_662.md#s01-accept-959). №20.1 — 15 golden Python, без одностороннего изменения округления. Код +538/−123, чистые +415; тесты +273/−9. Windows-target Release App.Checks 142 предупреждения/0 ошибок, Core.Tests 319/325 PASS; 6 прежних source-сбоев воспроизведены на 9062716. 20 родительских вопросов остаются; рабочая БД, версия и релиз не менялись. Живая приёмка отдельно.

23.12.2026 — S-01 №07/17/20.1–4: round_rows=true, единый owner-scoped numeric proof batch Сводной (по коду 10 000 IDs: 40→1 для этой фазы), pending закуп Материалы/Сводная → КП, один guarded native/display SELECT literal КП, FollowingArticle семь рублёвых статей percent-mode, typed очистка плана отфильтрованного ДС — [№953–958](S1_ACCEPT_662.md#s01-accept-953). Код +393/−106, чистые +287; тесты +271/−23. Windows-target Release App.Checks 142 предупреждения/0 ошибок, Core.Tests 251/251 PASS. Четыре родительских остатка №20 уточнены, функциональные №07/17 не закрыты целиком; 20 родительских вопросов. Живая приёмка отдельно. Рабочая БД, версия и релиз не менялись.

23.12.2026 — S-01 №20.1–3/20.5–7: Money.Amount (явные прежние способы округления), общий Money.Format/EditorText для обычной цены, negative plain probe, AfterOwnLiteral/ConfirmInserts, готовая price pair и повторное использование OpeningSummaryBatch/OwnedTotals.Opening — [№947–952](S1_ACCEPT_662.md#s01-accept-947). Код +293/−123, чистые +170; тесты +231/−20. Windows-target Release App.Checks 142 предупреждения/0 ошибок, Core.Tests 376/383 PASS; семь прежних source-сбоев воспроизведены на исходном b5a009e; один изменённый assertion первого экрана актуализирован и проходит. Прежние 20.2/20.6/20.7 перенесены в приёмку; прежние 20.3→20.2, 20.4→20.3, 20.5→20.4, 20.1 без изменения. Остаток — четыре чётких подпункта №20; 20 родительских вопросов. Двухклиентская приёмка №785 дополнена как release gate. Рабочая БД, версия и релиз не менялись.

23.12.2026 — S-01 №14–19: повтор qty/price после независимых строк, эквивалентный поиск Сводной, CountBySystem после пассивного префикса, возврат к статье Итогов, параллельная подготовка Undo/Redo первого раздела и формула+плановый закуп в общем PreviewContractInputs — [№941–946](S1_ACCEPT_662.md#s01-accept-941). Код +232/−108, чистые +124; тесты +273/−43. Windows-target Release App.Checks 142 предупреждения/0 ошибок, Core.Tests 342/348 PASS; шесть прежних source-сбоев воспроизведены на исходном 2e5eae7. По запросу владельца аудит 5 мест дублирования SQL/проекций и отдельный вопрос №20 (7 подпунктов, критерий завершения) в S1_START. Родительская очередь 20 (добавлен №20), рабочая БД, версия и релиз не менялись. Живая приёмка отдельно.

23.12.2026 — S-01 №14–19: общая серия qty/price, повторное использование строк при фильтре Сводной, один обход BuildLookup для Материалов, смешанный префикс FollowingArticle, параллельная подготовка пакетного Undo/Redo и единый PreviewContractInputs нескольких независимых формульных корней — [№935–940](S1_ACCEPT_662.md#s01-accept-935). Код +241/−150, чистые +91; тесты +269/−28. Windows-target Release App.Checks 142 предупреждения/0 ошибок, Core.Tests 351/354 PASS; три прежних source-сбоя воспроизведены на исходном 6047206. Живая приёмка отдельно. Все 19 родительских вопросов остаются; рабочая БД, версия и релиз не менялись.

23.12.2026 — S-01 №14–19: серия цены КП, reuse detached templates Сводной, КС-3 порядок/группы, пять внутренних расходов в общем FollowingArticle, typed batch preview Undo/Redo, графовое количество обычной позиции с компанией в общем PreviewContractInputs — [№929–934](S1_ACCEPT_662.md#s01-accept-929). Код +187/−116, чистые +71; тесты +311/−76. Windows-target Release App.Checks 142 предупреждения/0 ошибок, Core.Tests 418/421 PASS; три прежних source-сбоя воспроизведены на исходном da94a9d. Живая приёмка отдельно. Все 19 родительских вопросов остаются; рабочая БД, версия и релиз не менялись.

23.12.2026 — S-01 №14–19: повтор literal цены одной строки КП в существующем FIFO с AdvanceOwnedLogical, FoldInFirstSeenOrder Материалов/Сводной, единый обход секций КС-2 перед первым экраном, повтор СМР sum в FollowingSale, формульные семьи и общий PreviewContractInputs графовой формулы — [№923–928](S1_ACCEPT_662.md#s01-accept-923). Код +268/−68, чистые +200; тесты +264/−10. Windows-target Release App.Checks 142 предупреждения/0 ошибок, Core.Tests 366/366 PASS. Живая приёмка отдельно. Все 19 родительских вопросов остаются; рабочая БД, версия и релиз не менялись.

23.12.2026 — S-01 №14–19: независимая закупочная цена A → СМР B, единая группировка поставщиков Материалов/Сводной, общие DisplayNumber и DirectParentLabels, повтор транспорта в общем FollowingSale, первая формульная семья Ctrl+V, единый PreviewContractInputs для Материалов/Сводной — [№917–922](S1_ACCEPT_662.md#s01-accept-917). Код +269/−195, чистые +74; тесты +189/−60. Windows-target Release App.Checks 138 предупреждений/0 ошибок, Core.Tests 351/351 PASS. Живая приёмка отдельно. Все 19 родительских вопросов остаются; рабочая БД, версия и релиз не менялись.

23.12.2026 — S-01 №14–19: независимая закупка A → продажа B между вкладками, точная группировка поставщиков через ToRec, общий разбор метаданных КП/Материалов и сокращение промежуточного списка, восемь статей Итогов в единой сверке WithClientLines, предварительное удаление своей ветки, точный прогноз формулы обычной строки — [№911–916](S1_ACCEPT_662.md#s01-accept-911). Код +220/−122, чистые +98; тесты +201/−16. Windows-target Release App.Checks 138 предупреждений/0 ошибок, Core.Tests 279/283 PASS; 4 прежних source-сбоя на точном основании ec6c80c8 воспроизведены отдельно. Живая приёмка отдельно. Правило одной общей реализации с несколькими потребителями закреплено в AGENTS.md и S1_START. Все 19 родительских вопросов остаются; рабочая БД, версия и релиз не менялись.

23.12.2026 — S-01 №14–19: переключение расчётных вкладок после принятого FIFO, подтверждение скрытой вкладки Итогов, унификация поставщика/текстовых проекций Сводной, нумерация КС и общие нулевые колонки, LocalCopyRows и общий RemoveOwnedInsertDrafts, точный прогноз формулы комплектующей — [приёмка №905–910](S1_ACCEPT_662.md#s01-accept-905). Код +375/−233, чистые +142; тесты +187/−12. Windows-target Release App.Checks 138 предупреждений/0 ошибок, Core.Tests 208/208. Холодная вкладка ждёт подтверждённый снимок, независимый ввод в другой вкладке и КС остаются под guard. Живая приёмка отдельно; рабочая БД, версия и релиз не менялись. Все 19 родительских вопросов остаются.

23.12.2026 — S-01 №15–19: приоритет Итоги и вставка строк, шесть сценариев CODE DONE ([№899–904](S1_ACCEPT_662.md#s01-accept-899)). QuietTotalsPreview и повторное использование OwnedTotals; штатные локальные черновики, FIFO и native receipt/order для последовательных Insert; предварительная вставка Ctrl+D/V/Excel; существующий TextRows и индекс Сводной, same-Snapshot closed qty/KS legal graph, MaterialPlanLeaf из опубликованного снимка. Код +466/−103, чистый прирост +363; тесты +207/−17. Общая Windows-target Release сборка 0 ошибок, после исправления close guard — повторная 130 предупреждений/0 ошибок. Итоговые адресные Core.Tests 253/253. Живая приёмка и замеры отдельно; рабочая БД, версия и релиз не менялись. Все 19 родительских вопросов остаются; готовые фрагменты вынесены в приёмку.

23.12.2026 — S-01 №14–19: шесть независимых сценариев CODE DONE, [приёмка №893–898](S1_ACCEPT_662.md#s01-accept-893). Переиспользованы FIFO/native proof, TextRows и индекс Сводной, пакетное чтение ActsOfVersion, FollowingPnr/квитанции, штатная вставка и Undo, MaterialMoneyBatch. Код +219/−136, чистый прирост +83; тесты +248/−15. Windows-target Release App.Checks 142 предупреждения/0 ошибок, адресные Core.Tests 208/208 без пропусков. Живая WPF/SQL и замеры отдельно. Все 19 родительских вопросов остаются, закрытые фрагменты вынесены в приёмку.

S‑01 · №16, полосы заголовка Сводной — [приёмка №892](S1_ACCEPT_662.md#s01-accept-892). Presenter и опорный заголовок переиспользуются между LayoutUpdated, геометрия прежняя. Release 0 ошибок.

S‑01 · №17, клиентская СМР в режиме «процент» — [приёмка №891](S1_ACCEPT_662.md#s01-accept-891). Точечная сверка пересчитывает СМР из материалов и процента, остальные статьи и режимы сохраняют полную сверку. Release 0 ошибок, два адресных теста PASS.

S‑01 · №16, фильтр Материалов при смене раскрытия — [приёмка №890](S1_ACCEPT_662.md#s01-accept-890). Условия отбора сохраняются для текущего фильтра, при сворачивании/разворачивании групп перестраивается только видимый список. Фоновый `Filter` и экспорт не используют UI-кэш. Release 0 ошибок, `--materials-visible-check` PASS, два уточнённых source-теста проходят. Живая WPF-приёмка отдельно.

S‑01 · №16, диалог «Заказ / оплата» — [приёмка №889](S1_ACCEPT_662.md#s01-accept-889). Список поставщиков назначается одним `ItemsSource` без построчных уведомлений; для >32 имён полный отсортированный список готовится фоном. Фильтр, дубли, сортировка и текст прежние. Release 0 ошибок, `--supplier-completion-check` PASS, source-тесты 3/3.

S‑01 · №16, подсказки поставщика — [приёмка №888](S1_ACCEPT_662.md#s01-accept-888). Массовые диалоги и inline-редакторы поставщика Материалов, Сводной и Закупок (включая scoped-маршрут) снимают массив имён на UI, сразу дают первые 32 подсказки, а полный нормализованный список и справочник SQL готовят в фоне. Release 0 ошибок, `--supplier-completion-check` PASS, новые source-проверки 2/2. Живая WPF-приёмка отдельно.

S‑01 · Приказы об ответственных (прежний №10) — [приёмка №887](S1_ACCEPT_662.md#s01-accept-887). Штатный scoped-маршрут: генерация DOCX, публикация файлов, локальный CAS ответственного/организации/объекта/договора, подтверждённая регистрация без meta.rev, история из readback и восстановление после сбоя. Release 0 ошибок, 71/71 адресных xUnit и 31/31 проверок живого SQL на изолированной LocalDB (`--s01-order-issue-live`); исправлены ошибка чтения строки ожидания и nullable CompareExchange, найденные SQL-проверкой. 19/19 проверок реальной генерации DOCX (`--s01-order-issue-document-check`): два шаблона, нумерация и уникальное имя при чужом файле, подстановка полей OrderSnapshot, откат только своих файлов при ошибке/отсутствующем шаблоне; три реальных встроенных шаблона приказов проверены без записи в профиль. Живая WPF-приёмка отдельно. Прежние №11–20 в S1_START стали №10–19; R-ID и номера приёмки сохранены.

S‑01 · «Материалы → Подставить закуп из справочника» (прежний №01) — [приёмка №885](S1_ACCEPT_662.md#s01-accept-885). Прежние №02–22 в S1_START стали №01–21. R-ID и номера приёмки сохранены.

S‑01 · «Копировать систему» (прежний №01) передано в [приёмку №884](S1_ACCEPT_662.md#s01-accept-884). В S1_START прежние №02–23 стали №01–22. Идентификаторы R38 и приёмки сохранены.

S‑01 · №01 и первый экран КП — [приёмка №882–883](S1_ACCEPT_662.md#s01-accept-882). Обычные системы с подразделами, переносимые м² и все видимые столбцы при открытии готовы по коду. Остаток №01 в [очереди](S1_START.md). Release 0 ошибок, 454 предупреждения, 140/140 xUnit, 2/2 App.Checks без SQL. Живая приёмка отдельно.

22.12.2026 — S-01, двадцать пятый проход №07/12/19–22: шесть независимых сценариев CODE READY, [приёмка №876–881](S1_ACCEPT_662.md#s01-accept-876), остатки в [S1_START](S1_START.md). Производственный код +717/−155 строк без тестов/docs. Переиспользованы MaterialsOrder frozen keys, FIFO/VerifyTerminal/native CAS, SqlEstimatePriceDiscount.Scale/ApplyCore и EstimateEditPreview, ReadNativeBatch и SummaryFirstSupplierPreview, SqlEmptyObjectAgreementCreate/AttachNewDocument/ExcelPositionBatch.Verify, DeleteExtraLineCore/KsQuantityPreview; meta.rev не возвращён. Windows Release `dotnet build GmcSmeta.slnx`: 454 предупреждения / 0 ошибок. Адресные xUnit 356/358 PASS, 0 пропусков. Два старых source-сбоя MaterialsViewMenuSourceTests: ExplicitMaterialsFiltersDeferMembershipReplacementDuringRowEdit воспроизведён на той же assertion с исходными src 410cce9f; ExplicitViewChoiceRefreshesFrozenKeysAndUsesPythonResetIcon падает выше обновлённого assertion на baseline, прежний неизменённый `foreach (var kid in children[p.Id])` отсутствует в baseline и неизменённых Materials.cs/Hierarchy. `SummarySelectedTypedSupplierChecks.Run` PASS, в том числе 33 строки. Полный прогон, живая SQL/WPF на 2500+ строк/двух клиентах, SQL E2E и №785 не выполнялись. БД, версия, теги и установка без изменений. Все №01–23 сохранены: нет целиком закрытого родителя; нумерация плотная.

22.12.2026 — S-01, двадцать четвёртый проход оптимизации и штатных команд №03/08/14/15/20–22. Три оптимизации, один условный адаптер и два исправления ложных допусков: [приёмка №870–875](S1_ACCEPT_662.md#s01-accept-870); №03/08/14/15 не закрыты целиком, новые конкретные блокеры — [S1_START](S1_START.md). Производственный код +480/−161 строк без тестов/docs. Переиспользованы SortRecs/AccumulateSummaryGroup, ProjectPublication/ProvesCellWrites/WithClientArticles, CopyFormulaValuesMatch и first-section writer с Undo/Redo, agreement card FIFO/CAS/receipt, CanOfferOwnedKpCopy и DopCommand.CaptureAsync. Windows Release `dotnet build GmcSmeta.slnx`: 454 предупреждения / 0 ошибок. Итоговый адресный xUnit 223/226 PASS, 0 пропусков: три прежних source-сбоя воспроизведены с исходными src 2d3ca981 и тем же тестовым бинарником (`EstimateDocumentActionsSourceTests.ScopedContractDiscountUsesOneOwnedSnapshotFifoAndReadback`, `DocumentActionsDoNotDuplicateRefreshOrContractCardTools`, `AgreementPdfHistorySourceTests.ReenteringThePdfCardRepaintsTheExistingRecoveryControlWithoutReplayOrReread`). Один source-assertion AgreementCardTests уточнён после переиспользования общего admission; пересобран только тестовый проект, PASS. `SummaryWideProjectionChecks.Run` PASS (чистая проекция 3100 строк без SQL). Полный прогон, живая SQL/WPF на 2500+ строк/двух клиентах, fixture адреса и №785 не выполнялись. БД, версия, теги и установка без изменений. Все №01–23 сохранены: нет целиком закрытого родителя; нумерация плотная.

22.12.2026 — S-01, двадцать третий проход оптимизации и штатных команд №01/02/11/20–22. Шесть блоков CODE READY: [приёмка №864–869](S1_ACCEPT_662.md#s01-accept-864); остатки — [S1_START](S1_START.md). Производственный код +711/−131 строк без тестов/docs. Переиспользованы `CopyGraphInTransaction`, `CreateOwnedTransport`, CostSummary ranges/search, `OwnExpense.Project`/`WithClientArticles`, `ApplyAddCatalogFirstSection`/`InsertCopiedRootsInScopedTransaction`, `SqlCatalogFillWorkRanges`, `ApplyFinancialCellsCore`, FIFO, канонические расчёты, snapshot/feed, receipt/readback и Undo; meta.rev не возвращён. Windows Release `dotnet build GmcSmeta.slnx`: 454 предупреждения / 0 ошибок; адресные xUnit 206/207 PASS, 0 пропусков. Прежний source-сбой `EstimateKeyboardRouteSourceTests.ScopedSectionCommandsKeepOwnerAcrossEditorMenuAndModalCallbacks` воспроизведён на той же assertion с исходными src `aab3653c` и тем же тестовым бинарником. `SummaryTransportExchangeChecks.Run` и `SummaryPriceExchangeChecks.Run` (физические XLSX) PASS. Полный прогон, живая SQL/WPF на 2500+ строк/двух клиентах и №785 не выполнялись. БД, версия, теги и установка без изменений. Все №01–23 сохранены: нет целиком закрытого родителя; нумерация плотная.

22.12.2026 — S-01, двадцать второй проход оптимизации и штатных команд №01/06/11/20–22. Шесть блоков CODE READY: [приёмка №858–863](S1_ACCEPT_662.md#s01-accept-858); остатки — [S1_START](S1_START.md). Производственный код +807/−175 строк без тестов/docs. Переиспользованы `CopyGraphInTransaction`, `CreateCells(price)`, канонические `Totals.CalculateOneFromRows`, `TryReadOwnArticle`, `ApplyAddCatalogFirstSection`/`InsertCopiedRootsInScopedTransaction`, `PreparePurchaseRates`, native FIFO, snapshot/feed, receipt/readback и Undo; meta.rev не возвращён. Windows Release `dotnet build GmcSmeta.slnx`: итоговая общая сборка 125 предупреждений / 0 ошибок; предыдущие попытки остановлены на типе reader helper (2 CS1503) и конфликте локальной переменной (1 CS0136), исправлены без изменения условий проверки. Адресные xUnit 204/205 PASS, 0 пропусков. Прежний source-сбой `EstimateKeyboardRouteSourceTests.ScopedSectionCommandsKeepOwnerAcrossEditorMenuAndModalCallbacks` воспроизведён на той же assertion с исходными src `27d4d0a5` и тем же тестовым бинарником. `SummaryPriceExchangeChecks.Run` (физический XLSX) и `--rate-transfer-check` (реальный WPF-диалог без показа/SQL) PASS. Полный прогон, живая SQL/WPF на 2500+ строк/двух клиентах и №785 не выполнялись. БД, версия, теги и установка без изменений. Все №01–23 сохранены: нет целиком закрытого родителя; нумерация плотная.

22.12.2026 — S-01, двадцать первый проход оптимизации и штатных команд №05/06/17/18/20/21. Шесть блоков CODE READY: [приёмка №852–857](S1_ACCEPT_662.md#s01-accept-852); остатки — [S1_START](S1_START.md). Производственный код +973/−235 строк без тестов/docs. Переиспользованы штатные bulk writer, FIFO, native snapshot/feed, `CollapseAreaInTransaction`, `ExpandOwnAreaBySystemInTransaction`, `SqlServerRateTransfer.OwnedCommand`, `RenameUnmerged`, canonical `WithExpense`/`FinishClientArticles`, receipt/readback и Undo; meta.rev не возвращён. Windows Release `dotnet build GmcSmeta.slnx`: итоговая инкрементальная общая сборка 15 предупреждений / 0 ошибок; первоначальная остановлена на синтаксисе WPF-теста (контекстный `from`), исправлено переименованием локальной переменной; reflection-вызов RefreshRows уточнён под необязательный аргумент. Адресные xUnit 288/288 PASS, 0 пропусков после синхронизации счётчика опционального manifest с явным новым kind и сохранением прежних 44 ключей, пересобран только тестовый проект; `--rate-transfer-check` (реальный WPF-диалог без показа и SQL) и `SummaryRowSequenceChecks.Run` PASS. Полный прогон, живая SQL/WPF на 2500+ строк/двух клиентах и №785 не выполнялись. БД, версия, теги и установка без изменений; opt-in каталога не включён. Все №01–23 сохранены: нет целиком закрытого родителя; нумерация плотная.

22.12.2026 — S-01, двадцатый проход оптимизации и штатных команд №05/12/16/18/20/23. Шесть блоков CODE READY: [приёмка №846–851](S1_ACCEPT_662.md#s01-accept-846); остатки — [S1_START](S1_START.md). Производственный код +938/−228 строк без тестов/docs. Переиспользованы `PreparedEstimateGroup`, native after-journal, `FindOrCreateAreaSystem`/`CollapseAreaInTransaction`, `DeleteScopedExtraAsync`, `LetterEditorWindow`, нативный snapshot/feed, канонические Итоги, `EstimateEditPreview`, writer, receipt, readback и Undo; meta.rev не возвращён. Windows Release `dotnet build GmcSmeta.slnx`: 454 предупреждения / 0 ошибок; адресные xUnit 311/317 PASS, 0 пропусков. Шесть прежних source-сбоев (`LettersWindowLifecycleTests.UnknownLetterSaveUsesItsExactHistoryAttemptWithoutUnlockingWrites`, `ScopedObjectLetterHeadersTests.GlobalScopeProjectsOnlyHeadersForAdmittedActiveOwnersAndKeepsFullList`, `MainMenuDoesNotRouteScopedSessionsToTheLegacyUnfilteredArchive`, `SqlScopedFormulaPostJournalTests.EstimateSameWorkFormulaMovesTheExactGroupWitnessBehindTheJournal`, `DirectFormulaCreationAndItsInverseUseTheExistingPostJournalWitness`, `SqlActExtraTerminalEditMoveTests.ExtraFinancialMetadataOptInDoesNotWidenOtherWritersOrUndo`) на тех же assertions воспроизведены после восстановления исходных src от `02459349` тем же тестовым бинарником. Полный прогон, живая SQL/WPF, 2500+ строк на двух клиентах и №785 не выполнялись. БД, версия, теги и установка без изменений. Все №01–23 сохранены: нет целиком закрытого родителя; прежний закрытый №05 «Превратить позиции в раздел» уже перенесён в приёмку №791, нумерация плотная.

22.12.2026 — S-01, девятнадцатый проход оптимизации и штатных команд №01/10/20–23. Шесть сценариев CODE READY: [приёмка №840–845](S1_ACCEPT_662.md#s01-accept-840); остатки — [S1_START](S1_START.md). Производственный код +527/−142 без тестов/docs. Переиспользованы `CopyGraphInTransaction`, `SqlKpCopyReceiptMap`, `CreateSummaryPlanClear`, существующие FIFO/Dependencies, нативный snapshot/feed, канонические Итоги, `EstimateEditPreview`, structural inverse, writer, receipt, readback и Undo; meta.rev не возвращён. Windows Release `dotnet build GmcSmeta.slnx`: 454 предупреждения / 0 ошибок; адресные xUnit 233/237 PASS, 0 пропусков. Четыре прежних source-сбоя `EstimateReloadSchedulingSourceTests` (`Audit2500ReusesStageRowsRestoresEscapeAndPreparesGroupsOffDispatcher`, `ScopedIdleFeedKeepsCancellationAndContextThroughPublication`) и `EstimateDocumentActionsSourceTests` (`ScopedContractDiscountUsesOneOwnedSnapshotFifoAndReadback`, `DocumentActionsDoNotDuplicateRefreshOrContractCardTools`) на тех же assertions воспроизведены после восстановления исходных src от `91ce49e6` тем же тестовым бинарником. `SummaryVacantAddendumClearChecks.Run` PASS в собранном App.Checks. Полный прогон, живая SQL/WPF, 2500+ строк на двух клиентах и №785 не выполнялись. БД, версия, теги и установка без изменений. Все №01–23 сохранены: нет целиком закрытого родителя, сквозная нумерация плотная.

22.12.2026 — S-01, восемнадцатый проход оптимизации №18–23. Шесть сценариев CODE READY: [приёмка №834–839](S1_ACCEPT_662.md#s01-accept-834); остатки — [S1_START](S1_START.md). Производственный код +495/−140 строк без тестов/docs. Переиспользованы действующие FIFO/Dependencies, нативный snapshot/feed, канонические Итоги, `EstimateEditPreview`, групповой preview, structural inverse, writer, receipt, readback и Undo; meta.rev не возвращён. Windows Release `dotnet build GmcSmeta.slnx`: 453 предупреждения / 0 ошибок; адресные xUnit 227/231 PASS, 0 пропусков. Четыре прежних source-сбоя класса EstimateMutationGateCompletionSourceTests на тех же assertions воспроизведены после восстановления исходных src от `066fc9f9` тем же тестовым бинарником. `SummarySelectedTypedSupplierChecks.Run`, `SummarySelectedFirstSupplierChecks.Run`, `SummaryTypedSupplierPreviewChecks.Run` и `SummaryFirstSupplierPreviewChecks.Run` PASS в собранном App.Checks. Полный прогон, живая SQL/WPF, 2500+ строк на двух клиентах и №785 не выполнялись. БД, версия, теги и установка без изменений. Все №01–23 сохранены: нет целиком закрытого родителя, сквозная нумерация плотная.

22.12.2026 — S-01, семнадцатый проход оптимизации №18–23. Шесть сценариев CODE READY: [приёмка №828–833](S1_ACCEPT_662.md#s01-accept-828); остатки — [S1_START](S1_START.md). Производственный код +402/−139 строк без тестов/docs. Переиспользованы действующие FIFO/Dependencies, нативный snapshot/feed, канонические Итоги, `EstimateEditPreview`, групповой preview, structural inverse, writer, receipt, readback и Undo; meta.rev не возвращён. Windows Release `dotnet build GmcSmeta.slnx`: 453 предупреждения / 0 ошибок; адресные xUnit 196/200 PASS, 0 пропусков. Четыре прежних source-сбоя класса EstimateMutationGateCompletionSourceTests на тех же assertions воспроизведены после восстановления исходных src от `4be034c7a` тем же тестовым бинарником. `SummarySelectedFirstSupplierChecks.Run`, `SummaryTypedSupplierPreviewChecks.Run` и `SummaryFirstSupplierPreviewChecks.Run` PASS в собранном App.Checks. Полный прогон, живая SQL/WPF, 2500+ строк на двух клиентах и №785 не выполнялись. БД, версия, теги и установка без изменений. Все №01–23 сохранены: нет целиком закрытого родителя, сквозная нумерация плотная.

22.12.2026 — S-01, шестнадцатый проход оптимизации №18–23. Шесть сценариев CODE READY: [приёмка №822–827](S1_ACCEPT_662.md#s01-accept-822); остатки — [S1_START](S1_START.md). Производственный код +555/−148 строк без тестов/docs. Переиспользованы действующие FIFO/Dependencies, нативный snapshot/feed, канонические Итоги, `EstimateEditPreview`, групповой preview, structural inverse, writer, receipt, readback и Undo; meta.rev не возвращён. Windows Release: итоговая сборка 125 предупреждений / 0 ошибок; первоначальная остановлена на двух CS0126 в новом Undo/Redo, исправлен защитный отказ без legacy fallback. Адресные xUnit 192/192 PASS, 0 пропусков после синхронизации трёх точных source-assertions с изменёнными вызовами и пересборки только тестового проекта; `SummaryTypedSupplierPreviewChecks.Run` и `SummaryFirstSupplierPreviewChecks.Run` PASS в собранном App.Checks. Полный прогон, живая SQL/WPF, 2500+ строк на двух клиентах и №785 не выполнялись. БД, версия, теги и установка без изменений. Все №01–23 сохранены: нет целиком закрытого родителя, сквозная нумерация плотная.

22.12.2026 — S-01, пятнадцатый проход оптимизации №18–23. Шесть узких сценариев CODE READY: [приёмка №816–821](S1_ACCEPT_662.md#s01-accept-816); остатки — [S1_START](S1_START.md). Производственный код +610/−138 строк без тестов/docs. Переиспользованы действующие FIFO/Dependencies, канонические Итоги, нативный snapshot/feed, групповой preview, structural inverse, writer, receipt, readback и Undo; meta.rev не возвращён. Windows Release 452w/0e, 194/198 адресных xUnit, четыре прежних `EstimateMutationGateCompletionSourceTests` source-сбоя (`BatchDraftEditsUseCommittedIdsAndNeverInvalidateTheirOwnInsert`, `CostTabsOnlyWriteTheirOwnCurrentPublishedRows`, `StageCellBurstUsesProjectedPredecessorsAndStopsOnFirstFailure`, `QueuedMovePickersPinPreviewUntilMenuOrDialogFinishes`) воспроизведены на исходных src `d78d05a93` тем же бинарником, `SummaryFoldedFilterOwnerChecks.Run` PASS. Живой SQL/WPF, 2500+ строк на двух клиентах и №785 не принимались; БД, версия, теги и установка без изменений. Все №01–23 сохранены: нет целиком закрытого родителя, сквозная нумерация плотная.

22.12.2026 — S-01, четырнадцатый проход оптимизации №18–23. Шесть узких сценариев CODE READY: [приёмка №810–815](S1_ACCEPT_662.md#s01-accept-810); остатки — [S1_START](S1_START.md#оптимизация-отклика-и-открытия-вкладок--текущий-приоритет). Производственный код +459/−130 строк без тестов/docs. Переиспользованы действующие FIFO/Dependencies, канонические Итоги, нативный snapshot/feed, накопитель, структурный inverse, writer, receipt, readback и Undo; meta.rev не возвращён. Windows Release 452w/0e, 163/163 адресных xUnit, `SummaryMaterialRenamePreviewChecks.Run` PASS. Живой SQL/WPF, 2500+ строк на двух клиентах и №785 не принимались; рабочая БД, версия, теги и установка без изменений. Все №01–23 сохранены: нет целиком закрытого родителя, сквозная нумерация плотная.

22.12.2026 — S-01, тринадцатый проход оптимизации №18–23. Шесть узких сценариев CODE READY: [приёмка №804–809](S1_ACCEPT_662.md#s01-accept-804); остатки — [S1_START](S1_START.md#оптимизация-отклика-и-открытия-вкладок--текущий-приоритет). Производственный код +446/−83 строки без тестов/docs. Переиспользованы действующие FIFO/Dependencies, канонические итоги `EstimateEditPreview`, группировка/нумерация, writer, receipt, readback и Undo; meta.rev не возвращён. Windows Release 451w/0e, 191/191 адресных xUnit, `SummaryWorkRenamePreviewChecks.Run` PASS. Живой SQL/WPF, 2500+ строк на двух клиентах и №785 не принимались; рабочая БД, версия, теги и установка без изменений. Все №01–23 сохранены: нет целиком закрытого родителя, сквозная нумерация плотная.

22.12.2026 — S-01, двенадцатый проход оптимизации №18–23. Шесть узких сценариев CODE READY: [приёмка №798–803](S1_ACCEPT_662.md#s01-accept-798); остатки — [S1_START](S1_START.md#оптимизация-отклика-и-открытия-вкладок--текущий-приоритет). Производственный код +410/−92 строк без тестов/docs. Переиспользованы штатные FIFO, канонические Итоги, нумерация, структурный inverse, writer, receipt, readback и Undo; meta.rev не возвращён. Windows Release 451w/0e, 203/204 адресных xUnit, 1 прежний CRLF source-сбой `CachedActReturnRefreshesSettingsAndCannotReviveAnOldMenuVisit` (сам тест и все читаемые им файлы совпали с `2e312402f`, LF=-1/CRLF=4942). `SummaryFirstSupplierPreviewChecks.Run` PASS. Живой SQL/WPF, 2500+ строк на двух клиентах и №785 не принимались; рабочая БД, версия, теги и установка без изменений. Все №01–23 сохранены: нет целиком закрытого родителя, сквозная нумерация плотная.

22.12.2026 — S-01, одиннадцатый проход оптимизации №18–23. Шесть узких сценариев CODE READY: [приёмка №792–797](S1_ACCEPT_662.md#s01-accept-792); остатки — [S1_START](S1_START.md#оптимизация-отклика-и-открытия-вкладок--текущий-приоритет). Производственный код +390/−101 строк, без тестов и документации. Прежние FIFO, расчёт Итогов, writer, receipt, readback и Undo переиспользованы; meta.rev не возвращён. Windows Release 451w/0e, 149/152 адресных xUnit; три прежних source-сбоя `Audit2500ReusesStageRowsRestoresEscapeAndPreparesGroupsOffDispatcher`, `ScopedGroupPriceUsesExactProjectedOwnerAndShowsOnlyAfterAdmission`, `ScopedIdleFeedKeepsCancellationAndContextThroughPublication` воспроизведены на исходниках `e308d1d2c` с тем же тестовым бинарником. `--materials-prewarm-check`, `SummaryPinnedOwnerChecks.Run` PASS. Живой SQL/WPF, 2500+ строк на двух клиентах и №785 не принимались; рабочая БД, версия, теги и установка без изменений. Все №01–23 сохранены: нет целиком закрытого родителя, сквозная нумерация уже плотная.

22.12.2026 — S‑01, №05 (R40): «Превратить позиции в раздел» для выборок из разных корневых разделов и прямых комплектующих — CODE READY, приёмка №791. `SqlPositionToSectionCommand` расширен: исходный раздел каждой позиции определяется по её `system_id`, новый раздел ставится после старого преемника своего исходного раздела с сохранением порядка выбора; прямые комплектующие переносятся с корнем, более глубокая вложенность по-прежнему отклоняется моделью. Undo/Redo переиспользуют существующие квитанцию, атомарную запись и обратное чтение, сохраняя исходный раздел и родителя каждой комплектующей; бюджет блокировок учитывает различные исходные и созданные разделы. UI-проверка больше не требует один раздел. После удаления №05 пункты S1_START №06–18→№05–17, №19–24→№18–23; R-ID, приёмка и исходные связи сохранены, карта перехода — здесь. Проверки: 6/6 адресных `SqlPositionToSectionTests`; попутная `EstimateContextSelectionSourceTests` остановилась на прежнем несовпадении ожидания CopySystem вне задачи. Общая сборка Windows, SQL/WPF, живой стенд и полный прогон не выполнялись; рабочая БД, версия и релиз без изменений.
22.12.2026 — S‑01, десятый проход оптимизации. №19/20/24: две прямые разные цены одной обычной строки Материалов и до четырёх ставок Сводной через штатный FIFO, отдельные токены с общей точной финансовой/фильтровой проекцией, отказ одной не стирает другую; без формул, связанных закупок/факта и перекрёстных ожиданий, qty пока отдельно. №21: Сводная и канонические итоги одним SQL-пакетом, Материалы публикуют пассивные строки до графа актов, включая короткие/свёрнутые списки. №22: одиночная своя cost_note Материалов использует адресный readback КП с точной нативной пометкой и полным авторитетным расчётом. №23: штатная копия листового раздела/подраздела до SQL; допустимое удаление собственной копии скрывает точное дерево после проверки и допуска. №24: сумма обычной полной группы КП по подготовленной цене из округлённых сумм членов. Сохранены штатный FIFO, формулы, форматтеры, построители, квитанции и Undo. Законченные узкие сценарии из S1_START вынесены в приёмку №786–790, живой контроль №785 не выполнен; остаток №19–24 и функционал №01–18. Код +563/−135 (чистые +428), тесты +268/−24. App.Checks Release под Windows: 124 предупреждения, 0 ошибок; 250 адресных xUnit прошли, три прежних source-сбоя воспроизведены на исходном main, один прежний исключён по предыдущему проходу. Живой WPF/SQL, фактическое время и полный прогон отдельно; БД, версия и релиз без изменений.

22.12.2026 — S‑01, девятый проход оптимизации. №19 — FIFO разных обычных строк договора/ДС/этапа, соседних комплектующих без м² и явных строк Материалов по поставщику; №20 — штатный отбор по точному ожидаемому имени/единице и известному поставщику, повторное применение готового кадра по освобождению редактора, раздельные счётчики при сохранении владельцев очереди; №21 — холодные Итоги одним SQL-пакетом без неиспользуемых названий разделов; №22 — устранён повторный пакет проверки одиночного количества КС‑2 при доказательстве по свежему native original; №23 — внешние TSV и каталог, включая первый раздел, показывают строки и суммы после подтверждения до SQL; №24 — предварительные финансовые группы/шапки/плитки Материалов с точными исходниками, суммы и стоимость работ обычной строки КП по точному native значению. Переиспользованы FIFO, форматтеры, канонические расчёты, существующие построители и доказательства квитанций. Прежний №25 (только живой контроль отклика) перенесён в открытую приёмку №785, не выполнен. Остались шесть кодовых групп №19–24, функционал №01–18, Закупки и выдача в P2. Код +644/−151 (чистые +493), тесты +240/−2. App.Checks Release под Windows: 131 предупреждение, 0 ошибок; 199 адресных xUnit прошли, один прежний source-сбой PendingEstimatePriceTests воспроизведён на исходном main. Живой WPF/SQL, скорость и полный прогон отдельно; рабочая БД, версия и релиз без изменений.

22.12.2026 — S‑01, восьмой проход оптимизации и перенос закупок/выдачи в P2. Старые функциональные №13–19 вынесены в P2.1–P2.7 в S1_REMAINING_STEPS, родительские R31/R33/R34 перенесены из P1 в P2; старые №20–25→13–18, №26–32→19–25; R-ID и IDs приёмки сохранены. №19 — FIFO имени/единицы независимых корневых строк КП, Материалов и Сводной с пакетной сверкой номенклатуры; №20 — штатная сортировка/фильтр точного предварительного состава, один Reset без смены объектов строк; №21 — пассивная порция КС‑3 перед доказательствами записи, первый экран КП проходит через 2 500/10 000 свёрнутых позиций; №22 — собственный прямой ACK КС‑3 с точным SQL-постобразом, пакеты sparse КП по 500 строк; №23 — внутренние Ctrl+D/V целых пачек и семейств с черновыми ID в worker; №24 — предварительные суммы реализации, закупа и маржи Материалов; №25 — сняты 60 мс прежней очереди КС‑2. Переиспользованы FIFO, форматтеры, финансовые расчёты и построители строк. Код +684/−134 (чистые +550), тесты +201/−6. App.Checks Release под Windows: 129 предупреждений, 0 ошибок. 213 адресных xUnit прошли; два прежних source-сбоя воспроизведены на исходном main и исключены. Живая SQL/WPF-приёмка и скорость отдельно; рабочая БД, версия и релиз без изменений.

22.12.2026 — S‑01, седьмой проход оптимизации. Старые №27 (предварительный показ поставщика Материалов во всех штатно допущенных сценариях) и №29 (предварительные изменения КС‑3: номер, дата, состав, порядок, вычеты и начальные стоимости) CODE READY, переданы в приёмку №783–784. После уплотнения остались №26–32 (старые №28→27 и №30–34→28–32). №26 — общий FIFO восьми прямых статей Итогов обычного КП; №27/31 — точные предварительные агрегаты частично затронутых групп и итог при доказуемой договорной сумме; №28 — чтение КП и реквизитов одним SQL-пакетом и переиспользование сумм разделов; №29 — точечная сверка собственной одиночной заметки КП; №30 — визуальная вставка строки, комплектующего и раздела до SQL без настоящего ID до квитанции. Переиспользованы очередь, точные финансовые расчёты и построители строк. Код +572/−128 (чистый +444), тесты +266/−22. App.Checks Release под Windows: 129 предупреждений, 0 ошибок; 278 адресных xUnit прошли, четыре прежних MaterialsSupplierActionSourceTests воспроизведены на исходном main. Живые SQL/WPF, скорость и полный прогон отдельно; БД, версия и релиз без изменений.

22.12.2026 — S‑01, шестой проход оптимизации. Старые №28 (Материалы: перенос всех штатно допущенных сочетаний, включая несколько разделов, комплектующие, м², работы и свёрнутое назначение) и №30 (КС‑2: точные предварительные объёмы/итоги и визуальный черновик новой/скопированной доппозиции без ID до квитанции) CODE READY, переданы в приёмку №781–782. После уплотнения старые №26–27 сохранились, №29→28, №31–36→29–34; R-ID и приёмку не перенумеровывали. №26 — FIFO пяти прямых статей себестоимости обычного КП; №27 — временное дерево известных поставщиков, свободный ввод как пожелание; №28/33 — точные видимые суммы/маржа обычных строк Сводной; №29 — предварительный порядок КС‑2 в неподписанной КС‑3; №30 — первый экран КП до служебных проверок и устранение лишней SQL-проверки при открытии этапных Итогов из Сводной; №32 — снятие собственной одиночной вставки КП до SQL. Переиспользованы очередь, точный план, расчёты и построители. Код +747/−151, тесты +272/−2. App.Checks Release под Windows: финальная сборка 109 предупреждений, 0 ошибок; 229 адресных xUnit прошли. Два старых source-сбоя SummaryViewSourceTests воспроизведены на родительском main и исключены. Живая приёмка/скорость отдельно, БД, версия и релиз без изменений.

22.12.2026 — S‑01, пятый проход оптимизации. №26 — общий FIFO для независимых количества/цены/закупа обычных строк Материалов и закупа Сводной; №27 — массовые наценки в обе стороны и дополнительные известные поставщики; №28 — предварительный перенос между двумя полными обычными разделами по postimage штатного плана (ограничения состава сохранены, 10 000 относится к операции); №29 — очищаемые значения при «Без цен», специальный транспорт, фоновая сортировка/фильтр уже поверх первого экрана+4; №30 — сдача выданного, массовые объёмы и доппозиции с подтверждёнными исходниками; №32 — снято повторное чтение КС‑3, дерево и индекс готовятся в фоне; №34 — цвет видимых строк КП и полных групп через прежний PendingCellDisplay. Переиспользованы очередь и квитанции КП, план переноса, старые форматтеры/точные расчёты; границы оставлены в S1_START (11 пунктов, нумерация не менялась). Код +615/−142, тесты +220/−16. App.Checks Release под Windows: 122 предупреждения, 0 ошибок; 178 адресных xUnit прошли. Три старых source-несоответствия воспроизведены на исходном main, семь ранее установленных исключены. Живая скорость, SQL, WPF и полный прогон отдельно; БД, версия и релиз без изменений.

22.12.2026 — S‑01, четвёртый проход оптимизации. №30 (по нумерации 8569ea5, Итоги) CODE READY, передан в приёмку №780: для штатных редактируемых статей связанных и многоэтапных смет используется тот же расчёт выбранного документа при точном совпадении нативного исходника и старых итогов. После удаления №30 предыдущие №31–37 стали №30–36; R-ID и приёмку не перенумеровывали. №26 — независимый ввод закупочной/клиентской цены СМР; №27 — предварительный показ массовых действий Материалов; №28 — снят лимит UI 256, штатный предел писателя 10 000; №29 — наценки на все/выделенные/пустые позиции и очистка плановой цены; новый №30 — итоги КС‑2 для пакетных, точных, формульных и дополнительных строк при проверяемом нативном снимке; №32 — порционное отображение и форматтер КС‑2 в фоне после SQL. Переиспользованы очередь, точное чтение/квитанции, калькуляторы, начальная проекция. Код +498/−126, тесты +259/−13. 194 адресных xUnit прошли; три прежних сбоя MaterialsNoteClearSourceTests воспроизведены на исходном main, ещё семь ранее установленных source-несоответствий исключены. App.Checks Release под Windows: 127 предупреждений, 0 ошибок. Живая скорость, SQL, WPF и полный прогон отдельно; БД, версия и релиз без изменений.

22.12.2026 — S‑01, третий проход оптимизации и уплотнение открытой очереди по поручению владельца. Старые функциональные №01–07 без изменений, №10–19 → №08–17, №21–28 → №18–25; старый №29 → №26, №31–41 → №27–37. R-ID и приёмку не перенумеровывали. Закрытые прежние №08/09/20/30 в приёмке №777/776/778/779. В текущих №26/27/29/30/31/33: ввод цены клиенту Сводной в общей очереди количества; немедленные наценки Материалов и Сводной и дополнительные поставщики; зависимые строки, плитки и НДС обычных Итогов; общий предварительный итог КС‑2 для одиночных округляемых объёмов и начислений; viewport Материалов до окончания чтения оснований записи. Переиспользованы штатные подготовленные команды, FIFO, PendingCellDisplay, таблица и расчёты Итогов и КС, существующий построитель первого экрана. Остальные маршруты оставлены в S1_START. Код +393/−100, тесты +163/−13. Общие адресные xUnit: 210 прошли; шесть старых source-проверок повторно воспроизведены на исходном main, две прежние проверки очереди исключены по предыдущему проходу. App.Checks Release под Windows: 125 предупреждений, 0 ошибок; живой WPF/SQL и полный прогон не проводились. [Живые замеры отдельно](S1_START.md#оптимизация-отклика-и-открытия-вкладок--текущий-приоритет). БД, версия и релиз без изменений.

22.12.2026 — S‑01, второй проход оптимизации №29–41. №30 передан в отдельную приёмку №779: штучные количества и комплектующие, включая формулы, отображаются до SQL. №29 — независимые изменения количества Сводной через существующую очередь; №31/33 — визуальный отклик цен комплектующих и поставщиков, пакетная очистка отдельных цен; №34 — плитки Итогов для обычной строки; №35 — суммы изменённых объёмов КС‑2; №37 — первый экран Сводной до конца чтения служебных доказательств. Переиспользованы очередь КП, PendingCellDisplay, прежние расчёты и снимки; оставшиеся границы в S1_START. Код +386/−91, тесты +115/−18. 299 адресных xUnit прошли; семь прежних source-проверок исключены (шесть воспроизведены на родительском коде, седьмая ожидает отсутствующий уже там текст). App.Checks Release под Windows: 122 предупреждения, 0 ошибок. Живая скорость, SQL, WPF и полный прогон не проверялись. БД, версия и релиз без изменений.

22.12.2026 — S‑01, первый проход по оптимизации №29–41. Обычное количество Материалов/Сводной, пометки и групповые цены Материалов, одиночный поставщик и транспорт Сводной показываются до SQL. КС‑2 — подготовленные видимые пакетные объёмы и изменённые суммы; построение «Сводной по выполнению» в фоне. Холостая сверка Материалов без копирования индекса; точечное чтение собственной одиночной цены СМР Сводной с полным fallback. Переиспользованы PendingCellDisplay, очередь/квитанция и адресное чтение КП, прежние расчёты. Код +270/−75, тесты +106/−3. Общая финальная проверка вместе с №08/20: 254 адресных xUnit прошли, три прежних сбоя отдельно воспроизведены и исключены (ShipmentCommittedReadbackSourceTests.LiveEditorBlocksReadbackBeforeMutationAndPreservesReceipt, WorkspaceRefreshSourceTests.KsProgressExportStagesOffUiAndRejectsSupersededSummary, ScopedMaterialsFeedSourceTests.AllScopedMaterialsEditorsRequireOriginalVisitAndSnapshot). App.Checks Release под Windows: 116 предупреждений, 0 ошибок; живые замеры/SQL/WPF не выполнялись. [Остаток №29–41](S1_START.md#оптимизация-отклика-и-открытия-вкладок--текущий-приоритет). Версия и БД без изменений.

22.12.2026 — S‑01, №08/20 переданы в приёмку №777–778. Исправлена сборка и разные пространства ID первого раздела/позиций с точным readback и собственной отменой; в ведомостях проверка несохранённых реквизитов теперь опирается на опубликованный курсор S‑01, подтверждённое отбрасывание и редактирование выданной ведомости сохранены. 115 адресных xUnit прошли, один прежний сбой ShipmentCommittedReadbackSourceTests.LiveEditorBlocksReadbackBeforeMutationAndPreservesReceipt воспроизведён на исходном main. App.Checks Release под Windows: 116 предупреждений, 0 ошибок. Код +84/−85, тесты +56/−1. №21 остаётся открытым: не гарантирован адресный индекс движений ведомости и обновление реестра адаптеров установленных БД; черновик не включён. Живая SQL/WPF-приёмка и полный прогон не проводились; версия, установка и БД без изменений.

22.12.2026 — S‑01, v1.35.31, только документация, выпуск не публиковался. В S1_START.md уточнены три открытых препятствия, реализованная скидка №09 перенесена в S1_ACCEPT_662.md под №776, обновлены S1_ACCEPTANCE.md, CURRENT_TASK.md и DEVELOPMENT_PATTERNS.md. На 078d33e42 Core Release остановился до тестов из-за пяти CS0136 в SqlRootPositionInsertCommand.cs:47–54. Для изоляции на родителе 5cbb4b020 App Release собран с 102 предупреждениями без ошибок, 97 из 98 адресных xUnit прошли. ScopedContractDiscountUsesOneOwnedSnapshotFifoAndReadback:378 ищет старый текст условия. В EstimateView.CostTotals.cs:271 проверки контекста и продолжения курсора сохранены после новой проверки financial is null. Тест не меняли. SQL, WPF и полный прогон не выполнялись, полный комплект отложен до релиза.

21.12.2026 — S-01, производительность КП на 2 500 позиций, v1.35.31 без изменения, не опубликовано. Полное чтение после обычных правок и Esc заменено адресной сверкой или локальным восстановлением при доказанном контексте. Включено повторное использование строк этапов, подготовка групп и вставки вынесена из потока окна. Проверка среды включена в существующий пакет подготовки записи. Изменены EstimateView (Cells, ScopedCells, ScopedDiscount, FinancialGraph, Work, xaml.cs), EstimateReader.Sparse, SqlPositionFeedBootstrap, SqlWriteNotificationFeed, SqlRuntimeAdmission, SqlWriteExecutor, SqlWritePreparation и профильные тесты. Release App 0 ошибок, 109 предупреждений, 91 адресная проверка xUnit и 2 проверки моделей строк прошли с учётом повторов. Рабочая БД, установка и версия не менялись. Подробности и остатки в [аудите](CODE_AUDIT_20261220.md). Полный прогон при выпуске.

19.12.2026 — S01 КС: исправлен P0-допуск обычного MAIN с номером приложения и связанного ДС. Прежняя бизнес-логика и native guards сохранены, нет изменений данных БД/прав/протокола. 74/74 адресных xUnit и read-only restricted SQL proof; сохранение/подпись/экспорт отдельно. v1.35.31, без публичного релиза. [Доказательство](S1_KS_WORKSPACE_LIFECYCLE_20261217.md#p0-обычное-основное-приложение-с-номером-19122026).

19.12.2026 — Домашний S01: батник пересборки из свежего main для существующего ярлыка, без DDL и выпуска; отдельный каталог/atomic pointer, удаление закрытых старых версий и временных исходников, защита активной сборки. Обычный runtime больше не подписан «изолированным стендом», номер версии берётся из RELEASE_VERSION. 9/9 filesystem checks, 16/16 source regressions. [Границы](S1_HOME_RUNTIME_SETUP_20261219.md#ручная-пересборка-из-main-для-того-же-ярлыка).

19.12.2026 — S-01: отдельная административная установка протокола в существующую schema32 тестовую БД с привязкой к GUID, сохранением исходных значений и строгим runtime principal contract. Исправлен неподдерживаемый permission в допуске; проверен обычный Windows startup под реальной ограниченной учёткой. 127/127 адресных xUnit. v1.35.31 без публичного релиза; функциональная приёмка отдельно. [Доказательство](S1_HOME_RUNTIME_SETUP_20261219.md).

18.12.2026 — S-01 очередь P0 №4 / R54 (прежний №036): CODE DONE / CODE READY, приёмка №661. Полный критерий общего контроля конкурентности и остатки R54.03/.06 сверены с main 4d3466974985624bf1089ad82d23f5e26d25736f. Переиспользованы прежние scopes/CAS, stage/KS DML, Tag Identity, архив/подпись, FIFO/journal/own inverse и runtime contract R62/R63. Прикладной код не менялся; актуализированы пять существующих source regression файлов. 298/298 адресных xUnit (191+107), без исключений и пропусков; Core/Core.Tests Release собраны без ошибок, с прежними предупреждениями. Исходные пять source failures разобраны и исправлены в тестах. App/Pilot не собирались; живые SQL/WPF/два клиента/ACL/нагрузка не запускались, полный suite — при отдельно разрешённом релизе. v1.35.31, рабочая БД/ACL/DDL/установка/релиз без изменений. Остаток: 28 родительских строк, 129 вложенных микро-строк обязательной реализации и отдельно 162 карточки приёмки. Карта/границы/проверки: docs/S1_DEPENDENCY_RIGHTS_MATRIX_20261215.md; JSON docs/evidence/S01_R54_CODE_READY_20261218.json; наработки docs/DEVELOPMENT_PATTERNS.md.

Интеграция: сохранены четыре параллельных UI/history/cache коммита до main `0d8f67125c4957f55843e615b77869c220a953b8`. Проверенные Core/Db и файлы регрессий имеют прежние SHA256; из-за изменения `EstimateView.ScopedDiscount.cs` повторена только читающая его адресная проверка `StageProportionalTerminalTests.ParentArticleHasOneGroupAndExactTerminalProof` — 1/1 PASS. Остальные успешно выполненные проверки без изменения зависимостей не повторялись. №660 занят параллельной работой R21; R54 передан на первый свободный №661.

18.12.2026 — **S-01 очередь P0 №3 / R59 (прежний №041): CODE DONE / CODE READY, приёмка №659.** Полный критерий чтения/публикации сверен с main 9804a9c86b5618fba3461780915ae91842d9f824. Существующие readers/Snapshot/FIFO/readback/exact export proof переиспользованы; в новом PeopleView добавлены live shell floor, visibility visit/cancellation и optional guard прежнего binder, pending receipt сохранён. Два файла приложения и восемь существующих тестовых файлов; 383/383 адресных xUnit, App.Checks Release 100 предупреждений/0 ошибок (только сборка), новые guards RED2 → GREEN. Два исходных supplier/area source failures исключены явно, не засчитаны. Live SQL/WPF/два клиента/Excel/PDF/нагрузка/Pilot не запускались, полный suite — при отдельно разрешённом релизе. v1.35.31, рабочая БД/ACL/DDL/установка/релиз/переключение прежние. Остаток: 29 родительских реализаций, 131 вложенная микро-строка, 160 карточек приёмки; уровни не суммировать. [Карта/проверки/приёмка](S1_SCOPED_REFRESH_20261213.md#итог-интеграции-и-границы-18122026), JSON evidence/S01_R59_CODE_READY_20261218.json; [наработки](DEVELOPMENT_PATTERNS.md).

18.12.2026 — S-01 №2 P0 / R63 (прежний №044): CODE DONE / CODE READY, приёмка №658. На main 48107e9b464a0471d8b35cca39b598bf6f4d968d прежний кодовый остаток R63.07 закрыт обязательным restricted runtime contract R62/d712bc360; общий legacy admission, SQL guards, FIFO/journal/Undo переиспользованы. Изменена только документация, код и v1.35.31 прежние. 227/227 адресных xUnit; Core/Core.Tests Release без ошибок. Две известные baseline ошибки явно исключены, не засчитаны. SQL/WPF/старые клиенты/два клиента/нагрузка/Pilot не запускались; полный прогон отложен до отдельно разрешённого релиза. Рабочая БД/ACL/DDL/установка/публикация/переключение без изменений. Доказательства: docs/S1_RUNTIME_STARTUP_20261218.md (раздел R63), docs/evidence/S01_R63_CODE_READY_20261218.json; наработки docs/DEVELOPMENT_PATTERNS.md.

## 18.12.2026 — S-01 №1 P0 / R62: штатный запуск, CODE DONE / CODE READY

Раньше новый shell допускался только как LocalDB fixture; штатного schema32 principal contract не было. Теперь явный `--s01-runtime` в обычном EXE получает ту же retained lease и навигацию в одном Snapshot, сохраняет обычный профиль и закрепляет deployment/target/epoch/tracking generation. Переиспользованы прежние owner/FIFO/executor/journal/readback/Undo, guards и DML/расчёты. Runtime rights proof отделён от fixture provenance; effective restricted permissions/approved SID, object-only grant template и pre-SQL отказ legacy/fixture admin не дают новому startup тихо вернуться на meta.rev. Terminal receipt recovery сохранён независимо от живого epoch; новая запись/fence повторно требуют полного admission.

Затронуты `StartupEntryPoint`/`App`, общий `SqlWorkspaceStartupAdmission`, `SqlWriteClientAdmission`/`SqlServerWorkspace`, `DemoMode` binding, `SqlWritePreparation`/`SqlWriteProtocolAdmission`, footprint/business table policy и fixture admin guards; новые `SqlRuntimeAdmission`/`SqlRuntimeSecurity`, адресные тесты и процессная ветка App.Checks. Подробный перечень критериев/файлов/размеров: [R62](S1_RUNTIME_STARTUP_20261218.md). Документация TODO/MASTER_TODO/CURRENT_TASK/MAP/DEVELOPMENT_PATTERNS обновлена; история R62 перенесена в единственный №657, галочка приёмки открыта.

Проверки: итоговые 247/247 адресных xUnit (0 skipped); 25/25 App.Checks process contract без SQL/WPF; 6/6 SQL-фрагментов TSql130Parser без ошибок; Core Release 9w/0e, итоговый App.Checks Release 92w/0e; diff check PASS. Два прежних тестовых сбоя воспроизведены на чистом базовом main и явно исключены, одна затронутая source-проверка обновлена и прошла. Live SQL/WPF, старые EXE/Python, реальные роли/права, два клиента, reconnect/COMMIT и нагрузка не запускались; отдельный Pilot не разрабатывался/не запускался. Полный прогон отложен до отдельно разрешённого релиза. SQL contract — подготовленный шаблон, к рабочей БД не применялся. Версия v1.35.31 прежняя; **не опубликовано/не установлено, переключение не выполнялось**. База `02120e51c5cb86eef82433949bdb626dd41e5c62`, реализация — [d712bc360](https://github.com/xBonkx/CsharpGMC/commit/d712bc36037d098445fa1dc15359694f19ba7886).

## 18.12.2026 — S-01 №019/R30: CODE DONE / CODE READY, приёмка №656

v1.35.31 сохранена; исходники не опубликованы как релиз и не установлены. Раньше owned Закупки запрещали нового поставщика и наследовали ненужные numeric-only ограничения КП. Теперь ввод/кнопка/ПКМ используют прежний ReuseOrCreateScoped, protected supplier envelope, закупочный DML/source/CAS, общий FIFO, post-journal native readback и собственный Undo; raw имя сохраняется при отказе. Native owner-проекция допускает независимую скалярную закупку в КП с комплектующими/КС/выдачами/движениями, не расширяя Материалы и редактор сметных чисел. Новых SQL/DDL/калькуляторов/очередей нет.

127/127 адресных xUnit, App.Checks Release 92w/0e и Pilot Release 1w/0e (только компиляция). Шесть старых source-сбоев воспроизведены на неизменном main; профильный legal assertion актуализирован, пять адресно исключены из финального фильтра, не объявлены исправленными. Новая owned SQL matrix скомпилирована, не запускалась. Живые SQL/WPF, два клиента и нагрузка не проверены; полный suite — только при отдельно разрешённом релизе. Рабочая БД, установка, права/схема и переключение не менялись.

[Карта до кода, все изменённые файлы, прежнее/новое поведение, причины, полнота R30 и точные проверки](S1_PROCUREMENT_FIELDS_20261213.md#s01-r30-code-ready-1812). [Передача всего номера](S1_REMAINING_STEPS_20261214.md#s01-accept-656), [наработки](DEVELOPMENT_PATTERNS.md), JSON evidence/S01_R30_CODE_READY_20261218.json. Код/документация передаются одним коммитом; публикация Git и релиз различаются.

## 18.12.2026 — S-01 №24 P1 / R43.24 (прежний №030): PARTIAL / CODE READY (переключение active автомобилей)

**Задача и статус:** перенести штатное переключение `dbo.cars.active` (`SetActiveBatch` для автомобилей) на scoped-маршрут S-01. Родительский №24 (прежний №030) не закрыт: в owned-режиме доступно только переключение active автомобилей; создание/правка/удаление/порядок/импорт людей и автомобилей, а также active людей остаются вне этого переноса и явно отключены в scoped-окне без legacy fallback.

**Стало/почему:** добавлен типизированный адаптер `SqlCarActiveCommand` (`fixture32_car_active`, append-only `SqlWriteEntity.Car = 13`) с исходным снимком всего справочника, проверкой показанных original-значений под `UPDLOCK,HOLDLOCK` до DML, точной квитанцией и terminal-проверкой `VerifyCarActive` одним `OPENJSON`-batch после записи provisional receipt в том же журнале/транзакции до COMMIT. Общее ядро `SqlServerPeopleAccess.ApplyActiveCore` переиспользует прежний `UPDATE dbo.cars SET active=@active WHERE id=@id` с `SqlDmlCount` для legacy `SetActiveBatch` и scoped-адаптера; `meta.rev`, `AppLock` и собственный `COMMIT` в scoped-маршруте не используются. Undo/Redo строятся через `SqlWriteUndoStep.FromConfirmed(...).CreateInverse(...)`; readback и `AssessReadback` подтверждают точные значения и продолжение курсора. Scoped UI вынесен в `PeopleWindow.Scoped.cs`: только переключение active автомобилей и Ctrl+Z/Ctrl+Y, с собственными `OrderedWriteGate`/`ContractCellSaveQueue` и запретом inline-редактирования; меню и workspace получают owned nonce/cursor/admission через существующий shell.

**Файлы:** `src/GmcSmeta.Core/Db/SqlCarActiveCommand.cs`, `SqlServerPeopleAccess.cs`, `SqlServerPeopleAccess.Snapshot.cs`, `SqlWriteIntent.cs`, `SqlWriteProtocolAdmission.cs`, `SqlWriteExecutor.cs`; `src/GmcSmeta.App/PeopleWindow.Scoped.cs`, `PeopleWindow.xaml`, `PeopleWindow.xaml.cs`, `PeopleWindow.InlineEdit.cs`, `MainWindow.PeopleWorkspace.cs`, `MainWindow.Navigation.cs`; новые/обновлённые адресные тесты, включая `CarActiveWriteSafetyTests.cs`, `SqlFixtureAdapterManifestTests.cs`, `SqlSchema32NoteAdmissionTests.cs` и прежние source-регрессии.

**Проверки:** сборка `GmcSmeta.App` и `GmcSmeta.Core.Tests` успешна (0 ошибок); адресный прогон новых и затронутых регрессий — 92/92 PASS, 0 пропусков. Расширенный прогон с `SqlSchema32NoteAdmissionTests` — 147/149 PASS; два падения (`LogicalNumericGroupRequiresExplicitIdentityAndBoundsBeforeSql`, `FinancialCaptureRejectsOrdinaryTargetsBeforeNetwork`) воспроизведены на неизменённом чистом HEAD `4daa8ed9a` и к этой правке не относятся. Живой SQL/WPF, два клиента, нагрузка, полный прогон `GmcSmeta.slnx` и релиз не выполнялись; Context7 через поиск инструментов недоступен (0 items), внешние источники не использовались. Версия, рабочая БД и схема не менялись; №24 (прежний №030) остаётся открытым.

## 18.12.2026 — S-01 №013/R22 CODE DONE / CODE READY; приёмка №655

**Версия/публикация:** v1.35.31 сохранена. Исходники подготовлены к приёмке, не установленное обновление; релиз, рабочая БД, права/схема и переключение не изменялись.

**Было:** новый name/unit путь обновлял только текст, обходя штатную привязку каталога; группы и связанные/площадные компоненты не имели полного маршрута. Ручная площадь исключала сводного м² родителя, а часть формул и очисток не проходила итоговую native сверку после записи общего журнала. Независимый basis блокировался при отображении этапов.

**Стало/почему:** штатные редакторы подключены к прежним бизнес-операциям через `SqlEstimateIdentityOriginal`/`SqlEstimateIdentityCommand`/`EstimateView.IdentityCells`. Exact displayed Snapshot, owner/system/parent/source, полный исходный group и реальные area operands фиксируются до подготовки; native catalog ID/key, parent quantity и собственный inverse подтверждаются в той же транзакции после provisional receipt. Old/new catalog links сохраняются в защищённом artifact для recovery/Undo/Redo; общие dictionary entries не удаляются. `SaveSpecialCellCore` и `RequireAreaSummaryMutable` выделены из прежних методов и переиспользованы двумя протоколами, без нового калькулятора, revision wrapper или второй очереди. Quantity formula владеет только своим ключом и native FLOAT, не чужой картой формул. Групповые price/purchase/work формулы и их явная очистка используют уже существующий terminal proof. Согласованные basis/палитра/пустой ввод сохраняют прежнюю бизнес-политику. Все применимые части R22 переданы целиком, общие R21/R24/R26/R62 и S-01 не закрывались.

**Файлы:** новые Core `SqlEstimateIdentityOriginal.cs`, `SqlEstimateIdentityCommand.cs`, `.Sql.cs`; App `EstimateView.IdentityCells.cs`. Точечные подключения — `EstimateView.Cells/Formulas/FinancialGraph/ScopedCells/ScopedDiscount` и публикация в `.xaml.cs`; общий `SqlServerDatabase.cs`, `.SpecialColumns.cs`, `SqlPurchasePriceKeyCommand`, `SqlWriteExecutor`/`SqlWriteProtocolAdmission`. Новые `SqlEstimateIdentityTests`, адаптация source anchors в трёх затронутых test files. Карта, границы ответственности и размеры — [профильное доказательство](S1_FORMULA_KEYS_20261213.md#s01-r22-code-ready-1812); документированы MAP, DEVELOPMENT_PATTERNS, MASTER/CURRENT и единый TODO.

**Проверки:** 140/140 адресных xUnit PASS, 0 пропусков; App.Checks Release 100 предупреждения/0 ошибок (компиляция, без запуска). Три прежних соседних source-сбоя воспроизведены отдельным VSTest на офлайн HEAD 50a49b987 (3/3 expected failures), не исправлялись/не скрывались в общем статусе. Промежуточные ошибки новых тестов/исходниковых anchors и ошибочный kind из-за C#14 contextual `field` исправлены, итог проверен повторно. Живой SQL/COMMIT/rollback/WPF, два клиента, late triggers, SQL journal-only recovery, планы/замеры и Pilot не выполнялись. Полный suite отложен до отдельно разрешённого релиза. JSON: `evidence/S01_R22_CODE_READY_20261218.json`.

## 18.12.2026 — S-01 №026 / R39: CODE DONE / CODE READY, не опубликовано

Задача: перенести штатные переименование и перестановку разделов сметы на независимое сохранение. Раньше новый допуск запрещал подписанную КС, отдельные связанные/исторические документы и физический этап со stage_sum; общий preview отвергал same-parent порядок при >10 000 позиций, а order проверял native дерево до последней записи журнала. Теперь отдельный label/order owner использует прежние проверки принадлежности и exact parent↔physical-stage graph, сохраняя строгий допуск прочих writers. По уточнению владельца подписанная КС повторно печатается с актуальными названиями/порядком сметы, как раньше; новой исторической печати и новых команд разделов в КС нет.

Существующие planner, set-based DML, transactional bulk staging, FIFO, CAS, receipt/recovery, readback и собственные Undo/Redo переиспользованы. Native tree/collateral проверяются после журнала, включая no-op; финансовое переподчинение сохраняет строгую проверку владельца до/после. Preview освобождён только от нерелевантного position cap для same-parent section order.

Файлы: `EstimateView.ScopedDiscount.cs`, `SqlSectionOrderCommand.cs`/`.Reparent.cs`, `SqlSectionRenameCommand.cs`, `SqlWriteExecutor.cs`, `EstimateMovePreview.cs`, `EstimateMovePreviewTests.cs`, `SqlSectionOrderTerminalTests.cs`; профильный TODO, CURRENT_TASK, общая памятка и статусы. Модульная структура не менялась.

Проверки: 52/52 адресных xUnit PASS, Release App.Checks/App 99 предупреждений/0 ошибок, git diff --check; два старых source-сбоя первой выборки отдельно описаны и исключены, не объявлены PASS. Живые SQL/WPF/два клиента/экспорт/нагрузка и полный прогон не выполнялись; полный прогон до отдельно разрешённого выпуска. [Полное доказательство и приёмка №654](S1_SECTION_RENAME_20261213.md#s01-r39-code-ready-1812). Версия **v1.35.31** сохранена; рабочая БД/права/схема/установка не менялись, релиз не опубликован.


## 17.12.2026 — S-01 №008/R11: CODE READY

Цены и массовые наценки теперь имеют полный scoped маршрут с исходным native графом, предварительным расчётом desired, прежними калькуляторами/DML и точным terminal proof после журнала. Материалы поддерживают оба направления и прежние fact/plan/skip/formula правила; СМР включает supplier rows и прежний sync актов. Собственный inverse восстанавливает только подтверждённые native значения; большой пакет сохраняет один COMMIT и точные scopes. [Код f18a13140](https://github.com/xBonkx/CsharpGMC/commit/f18a131406f14953da9c604c5cc6f809bc1692c8), [критерии и приёмка №577](S1_PURCHASE_PRICE_20261213.md#s01-r11-code-ready-1712). 140/140 адресных xUnit и 6 SQL случаев; WPF/два клиента/нагрузка/финальный LOB-read и полный suite не выданы за выполненную приёмку. Версия и выпуск не менялись.

## 17.12.2026 — S-01 №007/R10: CODE READY, не опубликовано

Прежний scoped маршрут отвергал связанный/этапный transfer и более 256 систем; direct system amount запрещал сохранённые КС/valid stage links, SAFE mode имел лишний KP-only допуск и не проверял journaled no-op после журнала. Теперь существующий ownership и native witness из R09 подключены к прежним агрегату/DML/округлению/FIFO/receipt/readback/own inverse; точный source witness добавлен в прежний batch. Исключительный scope локален договору, no-op не пишет business DML. Разрушающие conversions, которых нет в действующем C# legacy, не добавлены; SAFE и подтверждаемый transfer сохраняют прежние правила.

Файлы: EstimateView.ScopedDiscount/ScopedStructure.cs; SqlServerSmrMode.cs; SqlSmrModeCommand.cs; SqlSystemSmrTransfer.cs/.Witness.cs/Command.cs; SqlTotalsArticleCommand.cs; видимость общего SqlStageTargetCommand.ReadArticleFinancialWitness; профильные unit/source/Pilot checks. Код de473da46/937af946f/478bbc089. 142/142 адресных xUnit; Release App.Checks 99w/0e, Pilot 1w/0e, только компиляция. SQL/WPF/COMMIT/два клиента/нагрузка не запускались; полный прогон отложен до отдельно разрешённого релиза. Версия v1.35.31 без изменения, установки/публикации нет. [Передача №575](S1_TOTALS_ARTICLES_20261213.md#s01-r10-code-ready-1712).


## 17.12.2026 — S-01 №006/R09: scoped финансовые статьи legal/stage — CODE READY, не опубликовано

Прежде новый режим запрещал финансовые статьи при КС/юридическом parent и использовал KP-only rename guard. Теперь две существующие UI точки получают точный финансовый owner через общий direct-article reader; legal KP/main/dop и этапные суммы идут через прежние SqlTotalsArticleCommand/SqlStageTargetCommand/StageMoneyAllocation и caller-owned DML. Lifecycle/подпись/immutable target границы сохранены. После всех DML/журнала проверяются native peer КС/строки/metadata и нетронутые расходы/notes; compound cost/note проверяет прежний exact postimage. Metadata fingerprint переведён с JSON на общий exact native UTF-16 codec; NULL/длина/непарный суррогат различимы. Нового калькулятора/очереди/DDL/fallback нет.

Файлы: EstimateView.Materials.cs/ScopedDiscount.cs; SqlServerStages.Money.cs; SqlStageTargetCommand.cs/.ParentArticle.cs/.FinancialArticles.cs; SqlTotalsArticleCommand.cs/.ParentGroup.cs; существующие source/unit тесты и новый StageFinancialArticleTests; SqlSchema32StructuralChecks/GroupArticleChecks. Реализация ff277f17f. Итоговые 74/74 адресных xUnit PASS, Release App.Checks 99 предупреждений/0 ошибок, Pilot 1 предупреждение/0 ошибок. Исправлены устаревшие source literals supplier-create/capture, тесты не отключались. Pilot matrix KP/main/dop × form × mode с post-journal peer fault только подготовлена/скомпилирована. Live SQL/WPF/COMMIT/два клиента/нагрузка не выполнялись, полный прогон отложен до отдельно разрешённого релиза.

R09 передан в едином TODO №536; галочки приёмки открыты, вся S-01 не DONE, переключение не разрешено. v1.35.31/RELEASE_VERSION, рабочая БД и установка без изменений; релиз/тег/публикация отсутствуют. Полная карта, риски, результаты и остаток: [S1_TOTALS_ARTICLES_20261213.md](S1_TOTALS_ARTICLES_20261213.md#s01-r09-code-ready-1712), [JSON](evidence/S01_R09_CODE_READY_20261217.json). Полезные наработки сохранены в DEVELOPMENT_PATTERNS.md.


## 17.12.2026 — S-01 №005/R08: полный lifecycle КС через общего owner — CODE READY, не выпуск

**Проблема и прежнее поведение:** создание/удаление, подпись adjusted special linked КС, реквизиты ДС и группы всё ещё имели narrow initial-only/двухдокументные допуски, отдельный отказ Р4 и неполное native доказательство соседей. Скалярный кодек не подходил для длинных чужих примечаний.

**Новое поведение и причина:** прежние ApplyCreate/ApplyDelete/ApplySignature/ApplyDraftFields/ApplyPlan и бизнес-политики работают через общий legal/native original, FIFO и одну caller-owned транзакцию. Native owners/tags/строки/исторические цены/DS проверяются до DML и после provisional journal; Р4 ledger меняется прежним core и входит в точный результат/readback. Raw SQL NULL, отсутствие и регистр ключа сохраняются. Обычный DS не привязан к чужой независимой сумме; собственная отмена сохраняет прежний смысл. Длинный native text хешируется потоком с NULL/empty/UTF-16 proof; journal mutation codec не изменён. Узкая параллельная правка tagged ДС 0a9473426 интегрирована общим owner вместо нового частного пути.

**Файлы:** ActsEditorView.ScopedWrites.cs; SqlActLifecycleCommand.cs; SqlActSignatureCommand.cs; SqlActPropertiesCommand.cs; SqlKsGroupCommand.cs; SqlActChargeCommand.cs; SqlActAdjustmentCommand.cs; SqlActReceiptReadback.cs; SqlServerKsExplicitGroups.cs; SqlNativeValueWitness.cs; SqlReadCancellation.cs; профильные typed/source tests и новая отдельная SqlSchema32ActLifecycleCoverageChecks.cs. Продукт 11 файлов +358/−406, тесты 10 +344/−165. Полная карта, риски, размеры и история: [S1_KS_WORKSPACE_LIFECYCLE_20261217.md](S1_KS_WORKSPACE_LIFECYCLE_20261217.md).

**Документация и постоянное правило (указание владельца 17.12.2026):** повторно используемые APIs, ограничения и способы проверки записаны в существующую памятку S-01. В AGENTS.md закреплена проверка наличия полезных наработок перед завершением работы и запись найденного в подходящий существующий документ; для S-01 — docs/DEVELOPMENT_PATTERNS.md. Эта часть меняет только правила/документацию и не требует дополнительной сборки.

**Проверки и статус:** 149/149 адресных xUnit, 0 пропусков; финальные Release App.Checks 99 предупреждений/0 ошибок, Pilot 1/0; diff-check PASS. Rollback-only матрица только скомпилирована. Live SQL/WPF/COMMIT, два клиента, нагрузка и cutover не проверены; два прежних source FAIL дерева перечислены в профильном отчёте. Полный комплект отложен до отдельно разрешённого релиза. Код [26cdc84a7](https://github.com/xBonkx/CsharpGMC/commit/26cdc84a70abb50effde24f412980ca3df3b745c) в main; №005 физически передан в приёмку №535, галочка открыта, claim снят. v1.35.31 / RELEASE_VERSION без изменений; рабочая БД, установка, релиз и теги не затронуты.

## 17.12.2026 — S-01 №004/R07: код завершён, приёмка №534 (не опубликовано)

**Раньше/причина:** полный graph КС юридического документа с дочерним этапом требовал существующую extra, UI не пробовал его для обычных строк. Ordinary linked KS-3 initial/opening/deductions оставались в узком PNR admission, несмотря на готовый общий financial witness. Adjustment header требовал отсутствие child stage.
**Теперь/способ:** прежний full graph работает без фиктивной extra; exact reporting witness R06 подключён к ordinary legal формам; adjustment использует тот же legal owner с дочерним stage. Сохранены старые DML/calculators/исторические цены и формулы, Snapshot originals, FIFO/CAS/terminal post-journal proof/readback и own inverse/штатный history barrier. Физический этап КП не получает нового редактора КС: его не было в legacy.
**Файлы/размер:** production `ActsEditorView.ScopedWrites.cs`, `SqlActQuantityCommand.cs`, `SqlActChargeCommand.cs`, `SqlActAdjustmentCommand.cs` (+17/−20); три existing Core tests и два Pilot fixture (+81/−32). Нет новых модулей, MAP не меняется. [Код](https://github.com/xBonkx/CsharpGMC/commit/464956a4e), [точная карта, история, полнота и приёмка](S1_REMAINING_STEPS_20261214.md#s01-accept-534).
**Проверки:** 94/94 адресных xUnit, 0 skipped; финальные Release App.Checks 79 предупреждений/0 ошибок, Pilot 1/0; diff-check PASS. Первый RED 5 ожиданий исправлен под штатный тип отказа и снятый extra guard; финальный повтор после правки прошёл. Owned rollback-only matrix подготовлена/скомпилирована, не исполнялась. Живые SQL/WPF/COMMIT/два клиента/нагрузка не проверены, полный прогон отложен до отдельно разрешённого релиза. Context7 SQL OUTPUT/AFTER triggers проверен.
**Статус/версия:** R07 перенесён с №004 в №534 CODE READY, не runtime DONE; claim снят. v1.35.31 не повышена, рабочая БД/DDL/установка/публикация/теги не затронуты. S-01 целиком и рабочее переключение не готовы.

## 17.12.2026 — S-01 №003/R06: реализация завершена, CODE READY (не опубликовано)

**Проблема/раньше:** scoped special charge отказывал поддержанным legacy связанным начислениям с initial/opening/deductions, кроме узкого ручного sum/vat_top. Полный positional/material metadata graph требовал существующую extra даже при обычном составе. Запрет скидки DNS/vat_top также выключал независимый штатный checkbox. **Теперь/способ:** прежние бизнес-DML, расчёты и FIFO подключены через точный special financial admission, shared native legal graph/сырые KS-3 keys/transaction-local collateral proof после provisional journal; own CAS и inverse сохраняют незатронутое, checkbox имеет отдельную flag-only capability. Ненужный повтор graph на каждом input/внутри full-rest не добавлен. Подробное соответствие legacy→scoped и причины каждого изменения — [матрица](S1_KS_SPECIAL_FORM_COVERAGE_20261215.md).

**Файлы:** `ActsEditorView.ScopedWrites.cs`; Core `SqlActChargeCommand.cs`, `SqlActQuantityCommand.cs`, `SqlActAdjustmentCommand.cs`, `SqlActReceiptReadback.cs`; профильные Core tests `SqlLinkedInitialChargeTests`, `ActMutationLineScopeTests`, `SqlActAdjustmentAggregateProofTests`, `SqlActQuantityPeerEvidenceTests`, `SqlActQuantityUndoRedoSourceTests`; существующий `SqlSchema32LinkedChargeRollbackChecks.cs`. Продукт +159/−57, тесты +200/−13; docs отдельно. [Коммит реализации](https://github.com/xBonkx/CsharpGMC/commit/0901a5c37ecb939c49a953873be2697d00401b79).

**Проверки:** ожидаемый контрольный RED; итог 82/82 профильных xUnit PASS, Release App.Checks 86 предупреждений/0 ошибок и Pilot 1 предупреждение/0 ошибок, diff-check PASS. Три старых source FAIL воспроизведены на прежнем исходнике и исправлены адресно; прочие устаревшие source anchors/CRLF актуализированы под тот же business proof. Нативная rollback-only matrix 5 режимов/полей с stale/journal/no-op faults и own Undo/Redo скомпилирована, не выполнялась. Живые SQL/WPF/COMMIT/два клиента/нагрузка не проверены; точная приёмка в №533/R65–R76/R60/R73. Полный комплект отложен до отдельно разрешённого выпуска.

**Статус/версия:** R06 физически перенесён с №003 в №533 CODE READY; галочки приёмки открыты, R06.20/№509 не дублирован. Собственный claim снят. v1.35.31 не повышена; рабочая БД/DDL/установка/публикация/теги не затронуты. Это завершение кода одной задачи, не готовность всей S-01/рабочего переключения.

## 16.12.2026 — S01: CMD-лаунчер не разбирался Windows PowerShell 5.1 (не опубликовано)

Раньше UTF8 без BOM с русскими строками вызывал четыре ParserError в powershell.exe из CMD; прежняя проверка через PS7 это пропустила. Теперь Start-S01Test.ps1 сохранён с BOM, чтение JSON явно UTF8; исправлены обе собственные тестовые установки. Добавлен Test-S01Launcher.ps1 для проверки реальным PS5. До правки parser FAIL(4); после на обеих копиях parser/Report/owned startup CheckOnly PASS. C#/app binaries/версия/RELEASE_VERSION не менялись, приложение не собиралось, окна не переключались; общего прогона/релиза нет. Файлы, причины и ограничения: [отчёт](S01_STRICT_META_REV_20261216.md).

## 16.12.2026 — S01: пустые Итоги при первом переключении вкладки (не опубликовано)

Раньше owned загрузка Итогов начиналась до показа панели; событие видимости меняло feed visit, и актуальный результат ошибочно отбрасывался. Теперь существующая строка Visibility выполняется до загрузки, как у Материалов/Сводной. В EstimateView.xaml.cs только перенос одной строки (+1/−1), SQL/расчёты/guards/FIFO/Undo неизменны, версия/RELEASE_VERSION не менялись. Добавлена адресная WPF-оснастка OwnedS01TabChecks и один selector App.Checks.Program. Реальный red Totals timeout → green 14/14 вкладочных переходов на двух synthetic КП/2500 строк, просмотрены PNG, строгих SQL-ошибок 0; Release build и probe новой отдельной копии s01-tabsfix-20261216 PASS. Предварительные отказы оснастки и её настройки описаны отдельно. Общий прогон и полная WPF/writer/DPI-приёмка не выполнялись, отложены по правилам релиза. Релиза/рабочего внедрения нет. [Подробности](S01_STRICT_META_REV_20261216.md), [WPF evidence](evidence/S01_WPF_TABS_20261216.json).

## 16.12.2026 — S01: отработка отчёта и адресная проверка четырёх owned читателей (не опубликовано)

По команде владельца разобран активный отчёт: пять событий относятся к намеренным контрольным запретам, новых ошибок пользовательских действий нет. Добавлен отдельный Pilot read-only selector для настоящих читателей Сметы, Материалов, Сводной и Итогов: два независимых SQL-worker/КП по 2500 строк, полные результаты с/без диагностического запрета совпали по SHA-256 в восьми проверках; новых блокировок 0. Прежде такой адресной дифференциальной проверки не было; теперь результаты сохраняются в JSON. Код приложения, SQL, расчёты, версия и установка не менялись; изменены только тесты/документация. Pilot build 0 ошибок; общий прогон/полная WPF-приёмка не выполнялись, отложены по правилам релиза. Файлы, причины предварительных остановок оснастки и ограничения — [отчёт](S01_STRICT_META_REV_20261216.md); [машинное доказательство](evidence/S01_STRICT_OWNED_READ_20261216.json).

## 16.12.2026 — S01: строгий тестовый запрет meta.rev и отчёт мест обращения (не опубликовано)

Раньше тестовая owned-сборка не останавливала команду на уровне SqlClient и не собирала адресный отчёт зависимостей глобальной ревизии. Теперь отдельный opt-in запуск блокирует явное/параметризованное и неоднозначное обращение до выполнения SQL; пишет только методы/имена файлов/строки/причины и группирует их в CSV/Markdown. Остальные доказанно безопасные ключи meta разрешены. Режим диагностический, без замены SQL-защиты/writer/FIFO/Undo. Подготовлена отдельная локальная сборка с синтетической БД примечаний; исправлен выбор SQL2019 вместо SQL2012 по PATH и проверен provenance после retained restart. Версия/RELEASE_VERSION не менялись; релиза и рабочего внедрения нет.

Проверки: Release publish 0 ошибок; 25/25 адресных unit; реальный SQL запрет sync/async/read/batch, отсутствие частичной записи и изменения meta.rev; разрешённый scoped note save/receipt/readback/restore; headless startup/restart, legacy/Cutover deny и группировка отчёта PASS. Полная WPF/двухклиентская UI-приёмка и общий прогон не выполнены, полный прогон отложен до отдельно разрешённого релиза. Файлы, причины предыдущих остановок, ограничения и карта маршрута — [подробный отчёт](S01_STRICT_META_REV_20261216.md).

## 16.12.2026 — S-01 R03: независимая доппозиция при сохранённых финансовых данных КС-3

16.12.2026 — R03 (№ 000) PARTIAL / RELEASED: [PR #225 / 9d2f3620](https://github.com/xBonkx/CsharpGMC/pull/225) — edit/move независимой доппозиции при начальных стоимостях, optional deductions Р4 и imported opening КС-3. Прежние DML, CAS/FIFO/terminal receipt/Undo сохранены; 3 raw ключа — collateral текущей транзакции, не операнд Undo. Остальные writers сохраняют прежний допуск. 34/34 static, 6/6 main blobs; сборка/xUnit/live SQL/WPF не выполнены. Остаток: прямые stage_src зависимости; claim снят. Один bounded SELECT трёх точных ключей на metadata header read (capture/pre/post), прежние key builders/ReadStorageValues и native binary fingerprint, без загрузки юридического дерева и новых блокировок. Повреждение, добавление или удаление метаданных после журнала отвергает транзакцию; более ранняя независимая корректировка не откатывается. Подготовлены unit/source и rollback-only differential Pilot для обычной/Р4, peer correction, edit/move/Undo/Redo, five journal faults; не запущены. [Карта старого/нового маршрута и остаток](S1_REMAINING_STEPS_20261214.md).

## 16.12.2026 — S-01 R25.05: точная смена поставщика для выбранного подмножества

16.12.2026 — R25.05 (№ 015) PARTIAL / RELEASED: [0a142c2e](https://github.com/xBonkx/CsharpGMC/commit/0a142c2e59eca7bc64bc8b2cd5853709fbfc3e8d) — существующий SupplierTransition подключен к явно выбранному подмножеству независимых корней одной группы поставщика; состав обеих групп проверяется, DML и Undo сохранены. Разные ключи/группы и зависимые маршруты остаются открыты; 20 static, 741 JS model, 3/3 main blobs; SDK/xUnit/SQL/WPF не выполнены. Claim снят, №000 не затронут. [Карта маршрута и остаток](S1_REMAINING_STEPS_20261214.md).

## 16.12.2026 — S-01 R03: корректировка gross особой формы при дочернем этапе

16.12.2026 — R03 (№ 000) PARTIAL / RELEASED: [aff0cef8](https://github.com/xBonkx/CsharpGMC/commit/aff0cef890e78a42f6078272a84bf9d9a569e0a4) — edit/move независимой доппозиции особой формы с ненулевой корректировкой gross и дочерним stage; разделены прежние opt-in gross/form и requireUnstaged, сохранены exact tag/gross/DS/manual/sections, старые DML, FIFO, CAS, receipt и Undo. Другие writers не получили допуск. 41/41 static, 64/64 модель допуска, 6/6 main blobs; сборка/xUnit/live SQL/WPF не выполнены. Остаток: прямые stage_src зависимости и неподдержанные legal metadata; claim снят. Переиспользован прежний ReadGroup, два существующих условия допуска независимы; UpdateExtraLineCore/MoveExtraLineCore и общий FIFO/journal/Undo без изменений. Расширена существующая rollback-only special extra rehearsal (положительный сценарий, gross/sections fault, узкий допуск остальных writer), не запущена. [Карта старого/нового маршрута и остаток](S1_REMAINING_STEPS_20261214.md).

## 16.12.2026 — S-01 R03: допуск независимой правки доппозиции при дочернем этапе

16.12.2026 — R03 (№ 000) PARTIAL / RELEASED: [9eeaa668](https://github.com/xBonkx/CsharpGMC/commit/9eeaa668707790c0a7c6b91e456c1c6bdf0b20bc) — edit/move независимой доппозиции юридического черновика с дочерним stage (нулевой gross), без изменения legacy DML/формул; сохранены exact native dependency, contract/base fences, receipt и Undo. 32/32 static, 32/32 модель допуска, 4/4 main blobs; SDK/xUnit/SQL/WPF не выполнялись. Остаток: adjusted stage, фактический stage_src и неподдержанные legal metadata; claim снят. Изменено только условие requireUnstaged в отображаемом и транзакционном header; существующие UpdateExtraLineCore/MoveExtraLineCore и общий FIFO/journal/Undo без изменений. Расширена существующая linked-stage проверка, не запущена. [Карта старого/нового маршрута и остаток](S1_REMAINING_STEPS_20261214.md).

## 16.12.2026 — S-01: обязательный старый маршрут как основа точечной миграции

Проблема: общих указаний переиспользовать код оказалось недостаточно — в приведённом владельцем диалоге агент описывал поддержку существующих формул/metadata как доработку нового механизма и после уточнения снял лишние ограничения. Эта запись не утверждает аудит упомянутых коммитов и не объявляет их ошибочными: изменён порядок последующей работы, без пересмотра прикладного кода.

Раньше промпт сразу требовал довести новый сквозной маршрут. Теперь до нового кода обязательна короткая адресная карта: SHA main, старые UI/SQL/Undo методы, переиспользуемый core и транзакционные границы, новый маршрут, конкретная разница и минимальная необходимая правка. Это запись в существующем доказательстве, не отдельный реестр. Бизнес-логику КС, формул, этапов, импорта, исторических цен, metadata, каскадов и Undo сохранять; общий caller-owned core при необходимости выделять из действующего метода, не копировать алгоритм и не вызывать legacy-оболочку со своим meta.rev/COMMIT. Изменять прежде всего конкурентный контроль, подтверждение и восстановление сохранения; новый guard/SELECT/снимок/receipt-поле/абстракция требует конкретного риска и невозможности переиспользования существующего решения.

Дополнительный запрет нового режима для штатного старого сценария рассматривать как пробел подключения: доказанно лишний запрет снять, необходимую защиту сохранить до безопасного переноса гарантий. Эталон старого поведения не доказывает независимую конкурентность; механическое удаление meta.rev запрещено. Прогресс не измерять строками или числом статических assertions. Адресно сравнить обычный и затронутый связанный сценарий; конкурентный конфликт и собственную отмену проверять отдельно в пределах разрешений. При отсутствии кодовой разницы — передача в 500+ с точным остатком приёмки; известный пробел — конкретный старый метод/неподключённый путь в 000–099. Массовой переоценки задач, переписывания или аудита программы не выполнялось.

Файлы: AGENTS.md, docs/S1_AGENT_PROMPT.md, docs/S1_REMAINING_STEPS_20261214.md, CURRENT_TASK.md, docs/MASTER_TODO.md, docs/SQL_CONCURRENCY_TODO_20261213.md, docs/CHANGELOG.md; короткая запись в документации Python-зеркала. Проверки документации: точные исходные task/checkbox/claim-строки и ID сохранены, блоки 500+/1000+ сохранены, ссылки нового текста — PASS; git diff --check — PASS. Прикладной код, RELEASE_VERSION и установленная версия не менялись. Сборки, тесты, локальные запуски, SQL/WPF и замеры не выполнялись; полный прогон отложен до отдельно разрешённого релиза. Обновление программы не публиковалось и не устанавливалось.

## 16.12.2026 — S-01: передача готовой реализации в 500+ и общий промпт агентов

Раньше открытый родитель мог оставаться в обязательном блоке при всех закрытых микро-ID лишь из-за недоступной живой приёмки; агенты останавливались на отсутствии SDK/Windows/SQL/WPF. По прямому указанию владельца реализация и фактическая приёмка теперь учитываются отдельно: 500–999 — CODE READY / Код завершён, ожидает приёмки. Реализация считается завершённой, пункт исключается из кодового остатка и повторного выбора агентами реализации; общая приёмка остаётся открытой, checkbox не повышается до DONE. Проверяет основной агент в чате владельца после готовности обязательной реализации, в пределах разрешений.

Перенос требует адресного доказательства полного кодового критерия и зависимостей на свежем main; одних галочек детей недостаточно. Известные отсутствующие функции/гарантии и дефекты остаются в 000–099. Карточка передачи содержит прежний №/ID, коммиты и SHA, доказательство полноты, реальные проверки и точный остаток приёмки, ссылки на существующие 300+ без дублирования кампании. История и ID сохраняются, новые дубли задач не создаются; готовый микро-ID передаётся отдельно от незаконченного родителя. При дефекте на приёмке тот же ID возвращается в свободный № 000–099; после фактической приёмки переносится в 1000+. Сам перенос не разрешает запуски, рабочую БД, полный прогон, релиз или внедрение.

Общий промпт сохранён в docs/S1_AGENT_PROMPT.md: явный GitHub-репозиторий, независимая среда без требования путей владельца, случайный выбор свободного обязательного ID, опубликованный claim с защитой от конкурентной записи, запрет конфликтов общего кода, успешная остановка после передачи в 500+. AGENTS и единый TODO уточняют прежние требования полного закрытия; статусы текущих задач массово не менялись и код не проверялся заново.

Файлы: AGENTS.md, docs/S1_REMAINING_STEPS_20261214.md, docs/S1_AGENT_PROMPT.md, CURRENT_TASK.md, docs/MASTER_TODO.md, docs/SQL_CONCURRENCY_TODO_20261213.md, docs/CHANGELOG.md; краткая запись в документации Python-зеркала. Проверки документации: сохранность исходных checkbox/ID/claims/доказательств, единственный блок 500–999 и корректность локальных ссылок; проверка структуры и ссылок — PASS; git diff --check — PASS. Прикладной код, RELEASE_VERSION и установленная версия не менялись. Сборки, тесты, локальные запуски, SQL/WPF и замеры не выполнялись; полный прогон отложен до отдельно разрешённого релиза. Публикации/установки обновления программы нет.

## 16.12.2026 — S-01: конечные стадии TODO и граница переноса на стенд

По прямому указанию владельца изменена только документация. Раньше выполненные части, реализация, оптимизация и приёмка находились вперемешку в тематических разделах, а широкие требования улучшать каждый маршрут позволяли затягивать завершение. Теперь единый дочерний TODO физически упорядочен: № 000–099 — необходимые механизмы; № 100–199 — желательные улучшения; 200–299 — резерв; 300–399 — аудит, сборки, тесты и обкатка; 400–499 — отдельно разрешённый выпуск и рабочее внедрение; выполненные родители и микро-ID вынесены в конец с № 1000+. Номер очереди отделён от неизменного R-ID, поэтому коммиты, ссылки, claims и исходные критерии сохраняются. Родительские S-1.XX и статусы не повышены. R61 уже закрыт в актуальном main, поэтому открытые желательные задачи не придуманы ради наполнения диапазона.

Уточнён результат первого блока: готовые исходники для переноса на изолированный стенд и обкатки; необязательные улучшения не задерживают эту стадию даже внутри широкого R-ID. Рабочее внедрение требует критической приёмки и отдельного разрешения. Новая обязательная задача требует конкретного отсутствующего штатного результата либо доказанного дефекта/риска; повторять завершённые аудиты без изменений или улучшать код бесконечно не требуется. Права на запуск стенда, рабочую БД, DDL, выпуск и внедрение не расширены.

Файлы: AGENTS.md, docs/S1_REMAINING_STEPS_20261214.md, docs/SQL_CONCURRENCY_TODO_20261213.md, docs/MASTER_TODO.md, CURRENT_TASK.md, docs/CHANGELOG.md; краткая ссылка в документации Python-зеркала. Проверки: адресная проверка сохранности всех R-ID/микро-ID, галочек, исходных текстов доказательств и claims, уникальности номеров и диапазонов; git diff --check — PASS. Проверка документации: все 442 уникальных R-ID/микро-ID, точные тексты галочек и доказательств, статусы и claims сохранены; 212 уникальных номеров очереди, все закрытые строки находятся в 1000+. Код, RELEASE_VERSION и установленная версия не менялись; сборки, тесты, локальные запуски, SQL/WPF и замеры не выполнялись. Полный прогон отложен до отдельно разрешённого релиза. Статус: документация подготовлена, обновление программы не публиковалось и не устанавливалось.

## 15.12.2026 — S-01 R54.04: точные структурные scope plans

15.12.2026 — R54.04: завершена статическая сверка 15 существующих structural/restore/file/tag/legal-create scope plans. Регистрация файла/PDF и создание соглашения используют Object Identity S; создание также exact Field(form) S против снятия тега. Metadata-only не получает новый identity fence; без глобальной блокировки, новых DML/DDL или SQL round trips. 124/124 статических сверок, 20/20 независимых JS сценариев; SDK/xUnit/live SQL/WPF/physical locks не выполнялись. [Доказательства](SQL_CONCURRENCY_PROTOCOL_20261213.md), [R-ID](S1_REMAINING_STEPS_20261214.md). R54 и ещё не перенесённые междоговорные writers R38/R42 открыты. Claim снят, рабочая БД/версия/релиз без изменений.

## 15.12.2026 — S-01 R06.03: защита исторических строк начислений особой формы

15.12.2026 — R06.03 PARTIAL: direct special-form charge под прежним per-act quantity_graph fence сверяет exact historical native line digest до/после DML/audit, без глобальной блокировки и нового экранного снимка. [Доказательства](S1_KS_SPECIAL_FORM_COVERAGE_20261215.md), [R-ID/claim снят](S1_REMAINING_STEPS_20261214.md). 27/27 статических сверок, positive control и три rollback fault cases подготовлены; SDK/xUnit/live SQL/WPF/замеры не выполнялись. Formula/pos graph PR #93, manual allocations/linked forms открыты. Рабочая БД/версия/релиз без изменений.

## 15.12.2026 — S-01 R40.02: терминальная проверка создания системы

15.12.2026 — R40.02 PARTIAL: общий AddSection для системы/раздела после аудита и revision bump сверяет полный native ID/parent/order, неизменяемые поля, пустоту нового раздела и исходный owner одним дополнительным streaming readback. [Доказательства](S1_STRUCTURAL_ORDER_20261213.md), [R-ID и снятие claim](S1_REMAINING_STEPS_20261214.md). 27/27 статических сверок, три fault cases подготовлены; SDK/xUnit/live SQL/WPF не выполнялись. Scoped UI/adapter/FIFO/receipt/Undo остаются. Рабочая БД/версия/релиз без изменений.

## 15.12.2026 — S-01 R33.02/.03: точное подтверждение редактирования и удаления движения

15.12.2026 — R33.02/.03 PARTIAL: exact native created_at/FLOAT при Edit, global ID absence и исходный position/system/object/name при Delete после DML/audit, без дополнительных SQL round trips. [Доказательства](S1_MOVEMENT_BATCH_20261213.md), [R-ID и снятие claim](S1_REMAINING_STEPS_20261214.md). 23/23 статических сверок, SDK/xUnit/live SQL/WPF не выполнялись; scoped adapter/receipt/FIFO/Undo остаются. Рабочая БД/версия/релиз без изменений.

## 15.12.2026 — S-01 R22.01: названия и единицы через общий текстовый writer

Код `9c6e7113`, **PARTIAL / Не опубликовано**. Раньше owned-редактор КП не подключал name/unit к имеющемуся текстовому writer. Теперь одиночные допустимые независимые корневые строки используют тот же SqlSchema32NoteCommand/SqlNoteWriteBatchAdapter, SQL CAS/аудит, очередь EstimateView, readback и own Undo/Redo. Применяется прежний ValidateCellInput: trim и ограничение единицы 32 символами. Оригиналы name/unit переиспользуют уже декодированные SQL identity-значения в Snapshot, без новых SELECT-колонок/запросов или копирования строк; полнота проекции проверяется перед публикацией. Связанные/особые документы, компоненты, root с компонентами и групповой ввод по-прежнему вне текущей plain eligibility, остальные поля R22 остаются открыты.

Name/unit меняют членство в группах. Перед DML берётся существующий Contract Membership Exclusive из контракта SqlCostGroupOriginal, через общий упорядоченный PrepareScope. No-op не повышает Membership lock, обычные note/basis маршруты сохраняют прежнюю защиту. После UPDATE и аудита тот же итоговый SELECT доказывает не только текстовую цель, но и весь ожидаемый name/unit/catalog_id; @after повторно используется без дублирования желаемого текста. Подмена второй части ключа/каталога не может стать успешной полной квитанцией. Изменяемая часть identity advances только из собственной подтверждённой квитанции, остальные исходные зависимости не перечитываются. Exact inverse сохраняет прежние SQL NULL, регистр и пробелы, без повторного trim. Name/unit не добавлены в быстрый burst: после ключевого изменения требуется полный авторитетный readback, чтобы следующие поля не использовали старую identity.

Изменены `EstimateView.ScopedCells.cs`, `SqlNoteWriteBaseline.cs`, `SqlNoteWriteBatchAdapter.cs`, `SqlNoteWriteSql.cs`, `SqlPlainPositionRead.cs`, `SqlPositionFeedProjection.cs`; добавлены записи в CURRENT_TASK, R22.01, DEVELOPMENT_PATTERNS и CHANGELOG. Новых моделей, writer, очередей, protocol kind или модулей нет. Изменение identity инвалидирует проекции строки; маршруты обычных примечаний и schema28 не расширяют допуск новых полей.

Выполнена статическая сверка исходников, текущих scoped callers, зависимостей групп/подготовки inverse и Git diff. Тесты не писались и не запускались, сборки, локальные запуски, SQL/WPF и замеры не выполнялись по прямому указанию владельца. Context7 `/microsoftdocs/sql-docs`: transaction-owned applocks живут до COMMIT/rollback; использован существующий ordered lock mechanism, без захвата нового замка внутри Apply. Документация не доказывает runtime; Code Done для R22.01/R22 не объявлен. Версия, рабочая БД, выпуск и установка не менялись; полный прогон отложен до отдельно разрешённого релиза. По последнему указанию владельца после фиксации этого блока работа остановлена, новые участки не начинались.

## 15.12.2026 — S-01 R36.01/.02: вставка в существующее дерево и комплектующие

Код `113d2e94`, **PARTIAL / Не опубликовано**. Раньше owned-адаптер допускал только первую пустую позицию пустого раздела. Теперь существующие `SqlRootPositionInsertCommand` и `ApplyAddPosition` поддерживают вставку в непустой раздел и комплектующую обычного независимого КП. Прежний расчёт места вынесен в общий `PlanAddPosition`: нормализация выбранной комплектующей к корню, вставка после всей группы, добавление в конец раздела, сдвиг native order. Новых writer, очереди или protocol kind нет; допуска связанных/особых документов и автосоздания первого раздела не добавлено.

Исходный полный нативный состав берётся из показанного Snapshot; первоначальный capture переиспользует NativePositionOrders, без N+1 или второго чтения всех позиций. В транзакции проверяются identity, parent, stage_src, nullable out_of_kp, order и отсутствие чужой иерархии; shared SQL core проверяет защищённый parent и точное количество сдвинутых строк. После DML и аудита доказываются новая пустая строка и всё итоговое дерево. В receipt входят только действительно сдвинутые order и существующий creation marker. Own Undo удаляет только доказанную неизменённую собственную строку без зависимостей, восстанавливает прежние order через общий SqlScopedOrderWrite и проверяет отсутствие удалённого ID/ссылок после аудита. Прежняя защита последующих изменений созданной строки сохранена; это не общий delete writer.

Меню/toolbar/Insert/Shift+Insert используют единый допуск, исходный снимок, FIFO и readback. Подтверждённый native ID передаётся в существующий guarded selection/editor только при непрерывном cursor/epoch и точном совпадении структурной квитанции; дополнительного SQL для выбора строки нет. Неприменимый empty-only reader и неиспользуемая локальная проекция Orders удалены; проверка структурного readback общая. Capture/доказательство дерева вынесены в один partial `SqlRootPositionInsertCommand.Membership.cs` (100 строк), без дублирования мутации.

Приложение: EstimateView.ScopedDiscount.cs, ScopedRootInsert.cs, ScopedStructure.cs, Sections.cs, TemporaryView.cs, Undo.cs, EstimateView.xaml.cs. Core: SqlRootPositionInsertCommand.cs/.Membership.cs, SqlSectionOrderCommand.cs, SqlServerPositions.Insert.cs. Документация: CURRENT_TASK, профильные R36.01/.02, MAP, DEVELOPMENT_PATTERNS и CHANGELOG. Размеры: основной адаптер 313→349, общий insert core 160→176, ScopedDiscount 626→625, EstimateView.xaml.cs 1647→1648; в большом WPF partial добавлена только точка существующей публикации, а поведение и проверки остаются в профильных partial. Новых исключений для файлов >4000 нет.

Выполнена статическая сверка исходников, ссылок/вызовов и Git diff; тесты не писались и не запускались, сборки, локальные запуски, SQL/WPF и замеры не выполнялись по прямому указанию владельца. Context7 `/microsoftdocs/sql-docs`: OUTPUT предшествует AFTER-триггерам, поэтому оставлено окончательное чтение после DML/аудита в той же транзакции; документация не заменяет приёмку. Code Done для микро-ID или R36 не объявлен: остальные формы/маршруты и фактические проверки открыты. Номер версии, рабочая БД, выпуск и установка не менялись; полный прогон отложен до отдельно разрешённого релиза.

## 15.12.2026 — S-01 R36.01: первая позиция пустого раздела без нового writer

Код `4204b778`, **PARTIAL / Не опубликовано**, v1.35.31 без изменения. Раньше owned-вставка была доступна только в единственной пустой корневой системе и получала новый Original непосредственно перед командой. Теперь тот же `SqlRootPositionInsertCommand` и прежний `ApplyAddPosition` допускают пустые разделы и подразделы многосистемного независимого черновика КП. Точный parent раздела входит в Original/intent и сверяется в транзакции, после вставки и при собственной отмене/повторе. Условия независимого черновика, пустоты целевого раздела и защиты связей не ослаблены.

Оригиналы допустимых пустых разделов читаются одной ограниченной выборкой в Snapshot показанного документа и публикуются вместе с ним. Нажатие Insert больше не заменяет исходный Original более свежими SQL-данными. Общие имя/денежные поля договора передаются и хранятся один раз, без N+1 по разделам. Существующие очередь, точный новый ID, аудит, readback и own Undo/Redo переиспользованы; меню/toolbar/обычный Insert получают одинаковый допуск, остальные неподдержанные структурные сочетания не разблокированы.

Приложение: `SqlRootPositionInsertCommand.cs`, `EstimateView.ScopedDiscount.cs`, `EstimateView.ScopedRootInsert.cs`, `EstimateView.Undo.cs`, `EstimateView.xaml.cs`. Документация: CURRENT_TASK, профильный R36.01, CHANGELOG и общая памятка с объяснением повторяемого решения. Выполнена только статическая сверка исходников и Git diff; тесты не писались и не запускались, сборки, локальные запуски, SQL/WPF и замеры не выполнялись по прямому указанию владельца. Непустые разделы, комплектующие и другие штатные вставки/удаления остаются в R36; переключение, рабочая БД, релиз и установка не выполнялись. Полный прогон отложен до отдельно разрешённого выпуска.

## 15.12.2026 — Постоянная памятка повторяемых инженерных решений

По прямому запросу владельца знания из текущей работы должны помогать похожим задачам и сохраняться при переходе в другой чат. Ранее примеры и ограничения были распределены по профильным документам и коммитам; теперь `AGENTS.md` требует читать и поддерживать общую `docs/DEVELOPMENT_PATTERNS.md`. Формат записи: проблема/применимость, существующий код, гарантии, ограничения, проверки и ссылки на коммиты. Одна тема обновляется на месте, без копии TODO, больших листингов и отдельного документа на каждый микро-ID.

Начальные записи объясняют исходные значения показанного снимка, повторное использование транзакционного ядра, общие FIFO/receipt/Undo, проверки зависимостей до/после переноса и окончательное чтение после триггеров. Явно отмечено отсутствие runtime-приёмки последних структурных изменений; примеры не разрешают запусков и не доказывают готовность к переключению. Ссылки добавлены в `CURRENT_TASK.md` и `docs/MAP.md`.

Затронуты только `AGENTS.md`, `CURRENT_TASK.md`, `docs/DEVELOPMENT_PATTERNS.md`, `docs/MAP.md`, `docs/CHANGELOG.md`. Проверка — сверка текста, точек подключения в исходниках и Git diff; код приложения не менялся, тесты/сборки/локальные запуски/SQL/WPF не выполнялись. Версия v1.35.31 прежняя; релиз и установка отсутствуют. Исходная работа R36.01 остаётся в работе.

## 15.12.2026 — S-01: обязательная очистка лишнего кода в процессе работы

Прямое указание владельца: выявленное дублирование, избыточность и переусложнение устранять по ходу перехода без `meta.rev`; доказанно лишний код удалять в текущем связанном пакете. Ранее правила уже требовали минимизировать новый код и проверять качество перед коммитом, но не связывали так явно текущую очистку с ролью аудита R52/R64. Теперь прямо запрещено откладывать известные устранимые проблемы до итогового аудита; перед удалением обязательна сверка назначений, вызовов и зависимостей. Необходимые до безопасного переключения legacy-маршруты, защита данных и восстановление сохраняются по действующим критериям.

Затронуты `AGENTS.md`, `CURRENT_TASK.md`, `docs/CHANGELOG.md`. Проверка — чтение изменённого текста и Git diff; код приложения не менялся, тесты, сборки, локальные запуски и SQL/WPF не выполнялись. Версия v1.35.31 не менялась; выпуск и установка не выполнялись. Это изменение правил, а не подтверждение готовности S-01.

## 14.12.2026 — S-01: количество и формулы рядом с доппозициями КС (R03/R05/R08)

Статус: **PARTIAL / Не опубликовано**, версия **v1.35.31** не менялась. Без тестов, сборок, запусков приложения и подключения к БД по прямому указанию владельца. Полный прогон отложен до отдельно разрешённого релиза.

Прежде scoped-ячейка количества доппозиции была закрыта, любой сохранённый текст формулы в акте запрещал операции с доппозициями, а исторический номер общей строки запрещал штатное копирование при изменении имени/единицы. Теперь:

- Положительное количество отдельной собственной доппозиции редактируется штатной ячейкой КС. После завершения WPF-редактора точный оригинал выбранного раздела читается в фоне и сравнивается с отображённым листом/epoch. При смене контекста или новом незавершённом вводе запись отклоняется; исходный текст сохраняется в существующем восстановлении. До SQL ACK отображается подтверждённое значение.
- Используется существующий SqlActExtraCommand/ContractCellSaveQueue, без нового adapter kind или отдельного writer. Сравнение полного исходного раздела/строк/peers, запись количества act_lines и positions, пересчёт позиционной СМР, аудит и receipt находятся в общей транзакции. Имена, цены, формулы, другие строки и peers проверяются после записи; ID сохраняются. Собственный подтверждённый положительный ввод имеет точный inverse/redo; ноль использует штатный Delete с существующим барьером истории. Общие положительные количества, невоспроизводимые исходные float и формулы самой доппозиции ещё не допускаются.
- Прежние UPDATE количества и общего объёма из ApplyWithFormula выделены в общие UpdateActLineQuantityCore/UpdateExtraQuantityTotalCore. Прежний и scoped-пути используют один DML и TotalLinesFor; SqlDmlCount требует ровно одну строку. Scoped-путь не повторяет обход графа или ClosedByActs: отсутствие ссылок обычных формул на доппозицию уже доказано исходным capture, СМР считает прежний SyncActWork.
- Доппозиции разрешены рядом с обычными формулами: в существующий SQL batch добавлена условная bounded-проекция обычных корней, только при наличии формул. Общий ActQuantityFormulas проверяет ссылки и циклы; доппозиция не может быть источником или владельцем формулы. Нет отдельного SQL roundtrip; без формул полный состав корней не читается. Полный лист и все чужие строки остаются точными зависимостями.
- Copy-on-write общей строки допускает её исторический номер, в том числе NULL. Старое значение остаётся в исходном digest; legacy SQL сохраняет оригинал и очищает номер новой копии, а receipt явно подтверждает extra_number. Остальные поля, порядок, чужие строки и признаки канонической копии подтверждаются. Непрозрачный JSON, формулы позиции и опасные ссылки остаются заблокированы; общий перенос по-прежнему запрещён прежними правилами.

Переиспользованы новые origin/main 563f6e3e/305f4c9b (фиксированные доппозиции полного графа/СМР); независимая аналогичная реализация удалена до фиксации. Новые подключения КП/этапов/структуры из origin/main сохранены.

Файлы: src/GmcSmeta.App/ActsEditorView.ScopedWrites.cs, ActsEditorView.xaml.cs; src/GmcSmeta.Core/Db/SqlActExtraCommand.cs, SqlServerActs.Extras.cs, SqlServerActs.cs. Структура модулей не менялась. Проверки: чтение затронутых маршрутов и вызовов, статическая сверка транзакции/CAS/own inverse/сохранности peers/нового ввода, git diff --check без замечаний. Компиляция, тесты, SQL/WPF, аварии COMMIT и производительность не проверялись; тесты не добавлялись и не запускались. Не является финальным аудитом R64 или готовностью к переключению; остаются специальные/этапные КС, общие количества/формулы доппозиций, остальные writers, штатный startup и защита от смешанных клиентов. Рабочая БД, DDL, установка, теги и публикация не затронуты.
13.12.2026 — PERF-015 → DONE (+1), PERF-016 → PARTIAL. Смета: живое главное окно на одноразовой `GmcSmetaPilot_E2E_*`, 2500 строк. Первая правка через редактор ячейки: 19 команд, 0 на UI-потоке, точный Undo/Redo (сверка всех полей), чужая правка сохранена; снимок Undo на 2500 строк — 150 мс. Серия: порядок сохранён, чтения итогов на каждую правку нет (10 команд против 19), закрытие во время записи отложено, все 400 правок сохранены. Не принято: записи серии не объединяются — отдельное открытие соединения и транзакция на правку, 2500 правок ≈ 6 мин при замере, ≈ 2,4 мин на отправленном дереве 8b7c4ee3 после оптимизаций очереди другим агентом; паста буфером не проверялась. E2E 5/5, xUnit 123/124 (1 падение — чужой тест ProcurementShipmentFinalTargetSourceTests, падает и на чистом origin/main). [приёмка](PERF_015_016_ESTIMATE_WRITE_LIVE_ACCEPTANCE_20261213.md).

13.12.2026 — PERF-009/040 → DONE (+2). Смета: живое главное окно на одноразовой `GmcSmetaPilot_E2E_*`, 2500 строк. Открытие из кэша показывает строки сразу с меткой «проверка актуальности данных…» и запретом правки; проверка — 2 команды вне UI-потока. Ошибка сети (соединение завершено на сервере): явный статус и «Повторить загрузку», повтор разблокирует ту же страницу; после записи второго клиента старый грид не разблокируется и заменяется новой загрузкой. Поиск: 22 нажатия сверены с независимым подсчётом, 0 SQL, серия из 11 нажатий — без перепривязки таблицы. Профиль проверочного процесса изолирован. E2E 5/5 ×2, xUnit 121/121. [приёмка](PERF_009_040_ESTIMATE_LIVE_ACCEPTANCE_20261213.md).

13.12.2026 — PERF-034/020 → DONE (+2). Руководитель и акты: живой WPF на одноразовой `GmcSmetaPilot_E2E_*`. 225 SQL-команд за прогон, 0 на UI-потоке. Сводка: индикатор и запрет экспорта при загрузке, отмена чтения при смене режима и уходе со страницы (по одной публикации), показ последнего режима до прихода строк, возврат без перечитывания (2 команды), запись второго клиента — новое чтение, недоступный сервер — ошибка с «Повторить». Акты: переключение — 9 команд, правка заблокирована при загрузке, серия из 21 выбора — 21 чтение и 1 публикация, ошибка чтения без старых строк, запись в процессе не переключается на другой акт. E2E 5/5, xUnit 118/118. Наблюдение вне критерия: первый показ акта и серия выборов — столл UI ≈0,4 с. [приёмка](PERF_034_020_DIRECTOR_ACTS_LIVE_ACCEPTANCE_20261213.md).

13.12.2026 — PERF-027/028 → DONE (+2). Выдача: живой WPF на одноразовой `GmcSmetaPilot_E2E_*`. 247 SQL-команд за прогон, 0 на UI-потоке; при удержанном на сервере SQL (647–700 мс) столл UI 12–21 мс; переключение ведомости — 5 команд (только её строки), возврат на вкладку без перечитывания и перепривязки, запись второго клиента — новый снимок; отменено чтение, ожидавшее на сервере (2 старта, 1 публикация); историческая строка, over-issue, возвраты, ошибка недоступного сервера; 2500 строк. E2E 5/5 ×3, xUnit 115/115. Исправлен ложный PASS `Invoke-IsolatedWpf.ps1` при падении проверки. Наблюдение вне критерия: на 2500 строк переключение занимает UI p50 ≈0,18–0,20 с. [Приёмка](PERF_027_028_SHIPMENT_LIVE_ACCEPTANCE_20261213.md).

13.12.2026 — опубликован v1.35.31: полный release workflow49047812323 SUCCESS,4778 offline/WPF/SQL/two-client/export/package gates PASS; исходники и все замеры F61 в Git. Первый test-viewport отказ и исправление сохранены. BUG-F61 PARTIAL, счётчики прежние. [Релизная приёмка](BUG_F61_LAB_20261213.md).

13.12.2026 — v1.35.31: первый release gate FAIL только на test viewport SUM-VIS-01 A03;4778 unit/SQL/two-WPF/exports PASS. Явная synthetic ширина по образцу A04, production layout прежний. [Приёмка](BUG_F61_LAB_20261213.md).

13.12.2026 — BUG-F61 PARTIAL: в main интегрирован GlmStep14 (readback/Undo, known SQL image, published projections, startup lease, фоновые очереди Материалов/Сводной и возврат при сохранении).282 адресных xUnit PASS, Release build PASS;4 финальных двухклиентных раунда:240 вводов/Undo и оба snapshots PASS, input max56,6мс; navigation pulse до303,9мс остаётся. Все замеры и исходники тестов сохранены; без релиза/повышения DONE. [Отчёт и доказательства](BUG_F61_LAB_20261213.md).

11.12.2026 — SUM-VIS-01 A03 → DONE (+1 подпункт; родитель CODE READY). Шапка «Сводной»: `WrapPanel` → `Grid` `*`/`Auto` + правый `StackPanel`, как Python `title_row = title + stretch + buttons`; Excel теперь совпадает по правому краю с поиском и таблицей. Фиксированного `Border Width=10` нет: две группы без `Width`, gap 6; зазор = свободное место (397 DIP при 1500, 517 при 1620), при 1100 DIP правая группа целиком переносится, подписи не обрезаны. PNG 96/120/144 DPI, `--summary-layout-check` и `--offline-check` PASS, A04/A05/A06 PASS, 41/41 xUnit. SQL/БД/релиз не менялись. [Приёмка](docs/SUM_VIS_01_A03_LAYOUT_ACCEPTANCE_20261211.md)

11.12.2026 — v1.35.30 В ПОДГОТОВКЕ по прямой команде владельца «собирай 35.30». Срез origin/main d08b5a5e: 60 коммитов Ф61 после v1.35.29 — фоновая подготовка строк/площадей/фильтра Материалов, точечные patch и readback Сводной/Материалов, переиспользование baseline и кэшей, сокращение аллокаций/CAS/Undo, переносимая диагностика SERV. Все пункты PARTIAL: ускорение на рабочем сервере не доказано, глобальный meta.rev и нехватка ОЗУ остаются. Один полный комплект на итоговых исходниках; незакоммиченная работа «выделенный доступ» в релиз не входит. [Квитанция](RELEASE_V1_35_30_20261211.md).

11.12.2026 — Ф61 PARTIAL: получена реальная TCP-проба SERV→DIMA, пять SELECT1 p50 1,7882/max4,3974 мс, открытие 140,712 мс. Wrapper/ZIP на SERV работают. Вход DIMA\Гость, нет VIEW SERVER STATE и CREATE ANY DATABASE; полный тест заблокирован, Created=false, UI/сохранение не проверены. Права и рабочая БД не менялись. [Отчёт и исходный архив](F61_SERV_PROBE_20261211.md).

11.12.2026 — Ф61 PARTIAL: исправлены отказ SERV без VIEW SERVER STATE (только SELECT1 probe, без обхода resource guard), ZIP без Compress-Archive и частично перенесённое исправление. В Z:\GMC-vent\Ф61-проверка-20261211\F61-Check проверены 473 файла, зарегистрированы 6 известных обновлённых хешей, исходный манифест/логи сохранены. Полный тест не запускался; следующий шаг — 1-Check на SERV и ZIP результата. Portable build/7 report/ограниченный SQL guest probe/установка PASS; без выдачи прав, рабочего SQL, релиза; полный комплект отложен. [Отчёт](F61_SERV_FIX_20261211.md).

11.12.2026 — Ф61 PARTIAL: готов переносимый self-contained пакет для сервера/рабочих мест (tools/Build-F61Portable.ps1, tools/f61-portable), сохранены исходники и доказательства. Фактически агент работает на DIMA: текущий прогон — SERVER_LOCAL_TCP_SHARED_SQL; прежний жёсткий ярлык LAN без ClientMachine не является доказательством сети между ПК. Сервер: два WPF-клиента/2×2501 строк, данные PASS; приём ввода max19,1 мс, очередь двух вводов p50 606,5/max1506,2 мс, UI max209 мс при правках и 811,5 мс при открытии; скорость NEEDS_ATTENTION. 6/6 report-регрессий, целостность/portable runtime/запрет параллельного прогона/автоархив PASS. Своя БД удалена, установленные настройки неизменны. Нет оптимизации продуктовых SQL/расчётов в этом блоке; v1.35.29 без нового релиза/установки, полный прогон отложен. [Отчёт и пакет](F61_PORTABLE_20261211.md).

11.12.2026 — BUG-F61 / PERF-026 PARTIAL, НЕ ОПУБЛИКОВАНО: ограниченный сетевой стенд на отдельной синтетической БД общего SQL (2 WPF-клиента, 2×2501 строк); измерен и исправлен ложный конфликт одиночной клиентской цены после чужого закупа. SaveSummaryCells переиспользует cell CAS в прежней транзакции и продвигает только собственную цену; общий meta.rev и строгие зависимые/групповые guards сохранены. Сборки Pilot/App.Checks 0 ошибок; адресные xUnit 58/58; Материалы — принятые блоки в остановленном на ошибке оснастки запуске, Сводная — отдельный PASS, адресный SQL/Undo/Redo/ошибки/конфликты 10/10 PASS. Измерены очереди 0.75–2.67 с за два ввода, Dispatcher gap до 402 мс, revision wait/hold до 421/578 мс с оговоркой накладных расходов trace. Все 10 собственных тестовых БД удалены; рабочая БД не открывалась. Продукт: SqlServerCostSummary.cs, SqlServerDatabase.CellConcurrency.cs; новая оснастка и полный перечень файлов/прежнего и нового поведения/проверок/остатка — [отчёт](BUG_F61_NETWORK_20261211.md). Версия v1.35.29/RELEASE_VERSION не менялись, установки и нового релиза нет; полный прогон отложен до отдельно разрешённого выпуска.

11.12.2026 — ОПУБЛИКОВАН C# v1.35.29 по прямой команде владельца. Latest/4 assets подтверждены; source/tag cbcc0df935e3e643736bc2247bb58067aa422dd4, Actions 48672337694 SUCCESS. Release 0 ошибок; штатный offline xUnit 4618/4618 (5 base.db parity fixtures исключены фильтром CI); offline WPF, SQL Pilot 50 PASS/0 FAIL/6 SKIP, BUG-F61 два WPF-клиента, экспорт и новая Materials grip/multi-row/Undo-приёмка PASS. Пакет/обратные SHA-256 четырёх draft assets проверены перед публикацией. Собственные LocalDB удалены; сервер коллег/рабочая БД не подключались. Установка/перезапуск не выполнялись. Ограничение GmcSmetaPilot_* сохранено; физический native drag/DPI/LAN остаются, PERF-063/BUG-F61 PARTIAL. [Квитанция](RELEASE_V1_35_29_20261211.md).

11.12.2026 — v1.35.29, release retry: Actions 48671784326 на 461cbd4d прошёл schema guard/restore/build (0 ошибок), offline xUnit 4616 PASS/2 FAIL. Два source-теста ожидали прежний захват за № и не учитывали точечное Hidden-исключение ручек не переносимых строк. Ожидания обновлены под отдельный RowDragHandle с сохранёнными guards переименования и строгим ограничением Hidden только на IsGroup/IsSub/IsSystemHeader внутри его Style. Код приложения/SQL не менялся. Адресно 2/2 PASS; публикация не выполнялась, тег v1.35.29 не создан. Тот же кандидат v1.35.29 повторно проходит штатный workflow на исправленных проверках.

11.12.2026 — Релиз v1.35.29 В ПОДГОТОВКЕ по прямой команде владельца «выпусти релиз». Включает отдельный скрываемый захват строк, перенос группы Материалов, индикатор/автопрокрутку и изолированную диагностику Ф61. Профильная Materials grip WPF/SQL-приёмка добавлена в обязательный release workflow; полный комплект выполняется один раз штатным Actions. Публикация пока не подтверждена; рабочая БД/сервер коллег не подключаются. [Квитанция](RELEASE_V1_35_29_20261211.md).

11.12.2026 — PERF-063 / BUG-F61 PARTIAL: по уточнению владельца перенос начинается только за отдельные шесть точек; обычные ячейки выделяют/редактируют. Ручки видны при наведении/выборе/фокусе, скрытие без сдвига номеров. WPF на частном LocalDB: routed mouse захват без сброса двух выбранных позиций, скрытая/видимая ручка, общий SQL-порядок, Undo/Redo и отзывчивость PASS; Release 0 ошибок. Адресные xUnit: 13 PASS и обновлённая геометрия отдельно 1/1 PASS. Сервер коллег не подключался, v1.35.28 без релиза/установки; полный прогон отложен. [Отчёт](MATERIALS_DRAG_20261211.md).

11.12.2026 — PERF-063 / BUG-F61 PARTIAL: добавлено перетаскивание основных строк Материалов с общим SQL-порядком через существующую фоновую FIFO/CAS/Undo/readback; Смета принимает захват отображаемой ячейки, общий индикатор с подписью и автопрокруткой. Ограничение GmcSmetaPilot_* сохранено. Release-сборки 0 ошибок; 61/61 адресных xUnit; изолированный WPF/2501 строка: верх/низ цели, группировка, независимая запись, отзывчивость при блокировке, SQL-порядок, Undo/Redo, прокрутка PASS; итоговый рендер проверен. Физический жест/DPI/LAN остаются; v1.35.28 не менялась, не опубликовано/не установлено, полный прогон отложен до выпуска. Отчёт: [MATERIALS_DRAG_20261211](MATERIALS_DRAG_20261211.md).

11.12.2026 — BUG-F61 PARTIAL: первый ограниченный замер на частном LocalDB, два синтетических документа по 2501 строке. 40 измеряемых сохранений: независимые документы/строки PASS, настоящий конфликт одной ячейки защищён. Сохранение медиана 59.6–75.1 мс, максимум 145.3 мс; это не замер сети/WPF. БД/экземпляр удалены, рабочий сервер не подключался. Добавлена воспроизводимая оснастка; v1.35.28 без изменения/релиза. Полный прогон отложен до выпуска. Подробности: [BUG_F61_TIMING_20261211](BUG_F61_TIMING_20261211.md).

11.12.2026 — v1.35.28 ОПУБЛИКОВАН: https://github.com/xBonkx/CsharpGMC/releases/tag/v1.35.28, release ID 477423105, latest подтверждён; тег/source SHA 192073fb, четыре assets (launcher, start EXE, zip 71.3 МБ, SHA256SUMS). Полный комплект на итоговых исходниках: xUnit 4623/4623, offline WPF PASS, KS/VOR + procurement + contract exports PASS, SQL Pilot 50 PASS/0 FAIL/6 SKIP и BUG-F61 с двумя WPF-клиентами PASS на изолированном LocalDB 2019. Исправлены блокеры: конфликтующие имена Pilot E2E, переиспользование SNAPSHOT-сессии после выключения snapshot isolation, выбор старого LocalDB 2012 из PATH и хрупкая проверка A04 на 1100 DIP. Схема SQL 32, рабочая БД/установка не затронуты. [Подробности](CURRENT_TASK.md).

10.12.2026 — SPACE-18 → DONE (+1). Локальные переопределения стилей: 86 общих ключей (`App.xaml`+`Theme/*.xaml`) и 132 модульных в 18 XAML, пересечение 0, мёртвых 0, `BasedOn` без цели 0. Новый `ModuleStylesAreReferencedAndBasedOnResolves` (11/11 `DesignClosureSourceTests`) и `--style-override-check` на 4 скомпилированных контролах: 24 локальных стиля, 28 общих lookup reference-equal к `Application.Current`, теней 0; режим в `--offline-check`, `--visual-audit` PASS (96/120/144 PNG). Остаток — физические 125/150% DPI и парная Python-съёмка; полный прогон отложен. SQL/БД/релиз не менялись. [Приёмка](SPACE_18_STYLE_OVERRIDE_ACCEPTANCE_20261210.md)

10.12.2026 — SPACE-15 → DONE (+1). SPACE-15.03 закрыт на 9 реальных диалогах: при `MinWidth` и cap рабочей области 512 DIP pinned-кнопки остаются внутри клиентской области, тело прокручивается, однострочные подписи не обрезаны. Новый стенд `--window-fit-check` включён в `--offline-check`; source-guard запрещает `Height`/`Width`, игнорируемые `SizeToContent`. Release build 0 ошибок, 32/32 профильных xUnit, проверки PASS при DPI 96. Физические 125/150 % DPI и multi-monitor отложены. SQL/БД/релиз не менялись. [Приёмка](SPACE_15_NARROW_WINDOW_ACCEPTANCE_20261210.md)

10.12.2026 — SPACE-19 → DONE (+1). Хвост динамических `new Thickness` закрыт: `KsSelectedGroupDialog`, `AllContractActsWindow.Groups`, `AllContractActsWindow.InitialCosts`, `EstimateView.CellRecovery` и условный `KsToolbarLayout` переведены на роли `Layout*`; шесть новых ролей сохраняют прежние значения 1:1. Allowlist `DynamicUiUsesSemanticInsetsInsteadOfLiteralThickness` сокращён с шести файлов до двух обоснованных (computed-плитки, печать). Release build 0 ошибок, 17/17 профильных xUnit, `--offline-check`/`--toolbar-gap-check`/`--visual-audit` PASS при DPI 96. SQL/БД/релиз не менялись. [Приёмка](SPACE_19_DYNAMIC_INSETS_ACCEPTANCE_20261210.md)

09.12.2026 — SPACE-22 → DONE (+1). Компактный режим: итоги объекта на коротком экране вынесены в общий `ObjectCardLayout.ShowTotals` — порог 560 DIP и явный выбор оператора сохраняются при resize. Добавлены 8 unit-случаев и source-guard; 60 карточек/страницу, сжимаемая ширина карточки, перенос тулбара и восстановление ширины боковой панели перепроверены. Release build 0 ошибок, 29/29 профильных xUnit, `--layout-toggle-check` PASS, `--visual-audit` exit 0 при DPI 96. [Приёмка](SPACE_22_COMPACT_MODE_ACCEPTANCE_20261209.md)

09.12.2026 — SUM-VIS-01 A05 → DONE (+1 подпункт; родитель CODE READY). Split «Без цен» доведён до Python: padding `10,5,3,5`, правый резерв 27 DIP, стрелка 24-DIP hit / 9-DIP glyph, у обеих зон снята рамка. Runtime без SQL: один контур radius 7/1 DIP, две независимые зоны с фокусом и именами автоматизации, normal `#FFF8EC`/`#EACD9C`/`#99631E`, checked `#E8F0FE`/`#2563EB`/`#1E40AF`; меню 4 видов не переключает фильтр; 0/один вид/четыре вида/1234 без обрезки; обе зоны скрываются синхронно. PNG 96/120/144 DPI, `--summary-missing-check` и `--offline-check` PASS, A04 PASS, 32/32 xUnit. [Приёмка](SUM_VIS_01_A05_MISSING_ACCEPTANCE_20261209.md)

09.12.2026 — SUM-VIS-01 A06 → DONE (+1 подпункт; родитель CODE READY). Production-код не менялся: поиск «Сводной» уже реализован, добавлена runtime-приёмка без SQL: поле 200×34 `PythonIconSearch`, ведущая лупа `LayoutSmallSearchIcon` 16 DIP `#94A3B8` с inset 9, текстовый inset `30,0,32,0`, placeholder «Найти позицию…» скрывается при вводе, clear 26×26 (`IconOnlyX` 14 DIP) виден только при запросе, очищает текст и возвращает клавиатурный фокус; подпись системного фильтра не меняется. PNG 96/120/144 DPI, `--summary-filter-check` и `--offline-check` PASS, 32/32 целевых xUnit. Фильтрация/debounce покрыты существующими тестами. [Приёмка](SUM_VIS_01_A06_SEARCH_ACCEPTANCE_20261209.md)

09.12.2026 — SUM-VIS-01 A04 → DONE (+1 подпункт; родитель CODE READY). Верхние действия «Сводной» переведены с `MinHeight=30` на `Height=34/MinHeight=0` (единственная правка production-кода). Скомпилированная панель без SQL держит единый ритм 34 DIP: шапка, группировка/сортировка/перенос, split «Без цен», фильтр систем 170, поиск 200; radius 8 (контур «Без цен» — 7), padding `10,4,10,4`, иконки 18 DIP, gap 6. Normal/checked/disabled и акценты `#E8F0FE`/`#2563EB`/`#1E40AF`, `#FFF8EC`/`#EACD9C`; hover/pressed/focus проверены как триггеры общего шаблона и focus-стиль. 1500 DIP — одна строка, 1100 DIP — правый блок переносится целиком и остаётся выровненным. PNG 96/120/144 DPI, `--summary-toolbar-check` и `--offline-check` PASS, целевой xUnit 64/64. SQL, БД и релиз не менялись. [Приёмка](SUMMARY_TOOLBAR_RHYTHM_ACCEPTANCE_20261209.md)

09.12.2026 — SHIP-VIS-04/05 → DONE (+2). Скомпилированная панель выдачи без SQL: `RowFilter` 330 DIP 3:4:4, три `Segment` без `GroupName`, «Можно выдать» 1/2/5/6, «В ведомости» 1/5, поиск/договор пересекаются; `Fixed` форсирует «В ведомости», блокирует подложку и не затирает черновик; возврат в черновик восстанавливает сегмент. На 2500 строках сохранены прокрутка и выбранная ячейка, реализуются только видимые строки. Таблица: 8 колонок (MinWidth≥48, имя */240), строка 27 DIP, зелёная `#ECFDF3`/голубая `#EEF4FF`, `QtyHint`, предупреждение `#B45309` 14 DIP, «всё» приглушено, группы `#F1F4F9`/`#E8F5FC`; редактор справа на белом фоне с отменой, выделение `GridSelectionBrush`; итоги «1 позиция»/«40% · осталось 3 позиции» и tooltip 2 из 5. PNG 96/120/144 DPI, `--shipment-design-check` и `--offline-check` PASS, 108/108 Shipment xUnit. [Приёмка](SHIP_VIS_04_05_ACCEPTANCE_20261209.md)

09.12.2026 — SHIP-VIS-01/02/03 → DONE (+3). Скомпилированная панель выдачи без SQL: 190-DIP поиск с адаптивной высотой (`PythonIconSearch`, без локального Height/Padding; 38 DIP в строке тулбара), лупа `#94A3B8`, placeholder «Найти…», clear `IconOnlyX` 26×26, исходные `IconLabelMore/Edit/Check/Upload/X` и tooltip, окно 900 DIP без обрезки. Четыре шага: current `#E8F0FE`/`#1E40AF` Bold, done `#15803D` `✓`, pending muted, три разделителя 12 DIP; успешный экспорт → шаг 3 done/шаг 4 now, `Fixed` → все done, пустой экран скрывает панель. Карточки: Bold/Wrap + полный tooltip/accessible name, предупреждение `#B45309`, плашки `#FEF3E2`/`#B45309` SemiBold и `#E7F6EC`/`#15803D` Normal, склонение 1/2/4/5/11/21/22/25, выделение `#E8F0FE`/`#2563EB`. PNG 96/120/144 DPI, `--shipment-design-check` и `--offline-check` PASS, 108/108 Shipment xUnit. [Приёмка](SHIP_VIS_01_03_ACCEPTANCE_20261209.md)

09.12.2026 — PRC-VIS-04/05 → DONE (+2). История движений: свёрнутая строка 22 DIP, сетка 155 DIP read-only/recycling, количество справа, 32×32 действия, placeholder, ленивая загрузка без SQL. Цех: shop-only GlyphSettings 14 `#A21CAF` + tooltip, счётчик `#1E40AF`/SemiBold + Ctrl/Shift, пустой footer без высоты, OneWay-правка поставщика. PNG 96/120/144 DPI, смежные 24/24, `--procurement-history-check` и `--procurement-shop-check` PASS. [04](PRC_VIS_04_HISTORY_COMPACT_ACCEPTANCE_20261209.md), [05](PRC_VIS_05_SHOP_SELECTION_ACCEPTANCE_20261209.md)

09.12.2026 — PRC-VIS-03 → DONE (+1). Скомпилированная панель закупок без SQL: все 13 статусов и 4 срока совпали с `ProcurementBadgePalette`, `CornerRadius=5`, `BorderThickness=1`, `MinHeight=18`, SemiBold, подсказки статуса/срока. Без даты плашка срока `Collapsed` и не занимает места, высота строки не меняется; правка стадии/даты и фильтры не менялись. Пиксельно проверены альфа-70 край и скругление, PNG 96/120/144 DPI. `ProcurementBadgeContractTests` 4/4, смежные 28/28, `--procurement-badge-check` PASS. [Приёмка](PRC_VIS_03_PROCUREMENT_BADGES_ACCEPTANCE_20261209.md)

09.12.2026 — PRC-VIS-02 → DONE (+1). Скомпилированная таблица закупок без SQL: ячейка 4/4, заголовок 6/8, `MinRowHeight` 27 DIP с привязкой к шрифту (`RowHeight` — MultiBinding, не константа), без чередования; фон подсистемы `#E8F5FC`, верхней группы `#F1F4F9`, `GlyphAlert` 16 DIP `#B45309`. Перенос проверен в обоих состояниях общей настройки (in-memory, файл профиля не менялся), длинное имя растит строку только при Wrap, иначе `CharacterEllipsis`; 60 строк виртуализируются, выделение ячейки сохраняется. `ProcurementGridVisualSourceTests` и смежные 64/64, `--procurement-grid-check` PASS, PNG 96/120/144 DPI. [Приёмка](PRC_VIS_02_PROCUREMENT_GRID_ACCEPTANCE_20261209.md)

09.12.2026 — SPACE-17 → DONE (+1). Тени проверены как presentation chrome, а не layout margin: `PythonTile` 18/2/270/0.06, `DirectorTableFrame` 20/2/270/0.047, `ObjectTileShadow` 18/2/270/0.063 и документная карточка 20/2/270/0.055 не задают `Margin`; только popup/прозрачные окна держат edge-inset своего корня. У popup выбора системы закупок исправлены отсутствовавшие `Color=#0F172A` и `Direction=270`. Runtime на скомпилированном `PythonTile` без SQL: слоты и зазор 10 DIP одинаковы с эффектом и без, белый край карточки совпадает с layout-слотом на 96/120/144 DPI. Release 0 ошибок, `ShadowLayoutSourceTests` 3/3, 18/18 смежных, `--shadow-layout-check` PASS. [Приёмка](SPACE_17_SHADOW_LAYOUT_ACCEPTANCE_20261209.md)

08.12.2026 22:56 (Asia/Vladivostok) — v1.35.4 ОПУБЛИКОВАН: https://github.com/xBonkx/CsharpGMC/releases/tag/v1.35.4, release ID 473732491, latest подтверждён; тег/ProductVersion/source SHA 7c5e8775eefb16e30340ed971902c4b8289eb780. Четыре assets скачаны обратно и проверены по digest/SHA256/составу/версиям/распаковке; версия 1.35.4, schema 32, автономный launcher PASS. Полный комплект выполнен один раз: xUnit 4403/4403, offline WPF PASS, SQL 49 PASS/0 FAIL/6 SKIP на приватном LocalDB, экспорт 51/51 и PASS, упаковка 20 PASS. Рабочая БД/установка не затронуты, BUG-F62 P0/PARTIAL не повышен. [Подробности](RELEASE_V1_35_4_20261208.md).

08.12.2026 — v1.35.3 ОПУБЛИКОВАН: https://github.com/xBonkx/CsharpGMC/releases/tag/v1.35.3, release ID 473135612, публикация 08.12.2026 2:04:18 Asia/Vladivostok, public/latest подтверждены. Свежий main b7018fde: безопасное восстановление выделения живых строк Сводной после структурного обновления (d521b548/bbcf728a/b7018fde). Release 0 ошибок/344 предупреждения, полный xUnit 4390/4390 и изолированный offline WPF PASS. Экспорт/SQL/готовый комплект подтверждены (4 assets, SHA256SUMS). Схема 32, рабочая БД/установка не затронуты. [Подробности](RELEASE_V1_35_3_20261208.md).

08.12.2026 11:22 (Asia/Vladivostok) — v1.35.2 ОПУБЛИКОВАН: https://github.com/xBonkx/CsharpGMC/releases/tag/v1.35.2, latest ID 473104323; тег/ProductVersion/source SHA 6a09cda6902c2423fb6710c8d6893b5f8115ee62 подтверждены. Четыре assets скачаны обратно и проверены по digest/SHA256/составу/версиям/распаковке; автономный launcher с runtime из пакета PASS. Полный комплект выполнен один раз: xUnit 4389 с одним исправленным UI-guard и 9/9 повтором затронутых тестов, WPF/export PASS, SQL 50 PASS/0 FAIL/6 SKIP на приватном LocalDB, direct markup→SQL→СМР→видимые Итоги PASS. Рабочий SQLEXPRESS не использовался, LocalDB удалён, миграций/установки/перезапуска пользователей не было. BUG-F61 широкий PARTIAL и причина вылета BUG-F63 остаются открыты. [Квитанция и ограничения](RELEASE_V1_35_2_20261208.md).

08.12.2026 — RELEASE v1.35.2: выпуск прямо разрешён владельцем («Собери новый релиз»). Включён свежий main 2c3b6678, BUG-F61 обычных ячеек, ручная наценка BUG-F62, ERR-JOURNAL-01 и регрессии м². Полный xUnit 4389: первый прогон 4388 PASS/1 FAIL; литеральные отступы ErrorJournalWindow исправлены в приложении, затронутые DesignClosure 9/9 PASS. Offline WPF и профильные markup/journal PASS; SQL 50 PASS/0 FAIL/6 SKIP и два WPF-процесса на приватном LocalDB PASS, прямой процент→SQL→перенос→видимые Итоги PASS. Рабочий SQLEXPRESS не использовался, одноразовый LocalDB удалён. Экспорты PASS, упаковка policy 20 PASS. Готовится закрытый кандидат; публичность/готовые артефакты ещё не подтверждены. [Отчёт](RELEASE_V1_35_2_20261208.md).

08.12.2026 — ERR-JOURNAL-01 CODE READY: автоматические безопасные отчёты Dispatcher/AppDomain/UnobservedTask и собственное окно журнала вместо неверного временного файла. Release 0 ошибок, 55/55 профильных xUnit и реальное исключение Dispatcher/WPF без SQL PASS. Готов локальный сборщик CMD/PS1/README для старого вылета у коллеги; Windows PowerShell 5 и ZIP/JSON проверены. BUG-F63 IN PROGRESS: имя аварийного ПК и причина неизвестны, свежего локального лога нет, удалённый доступ запрещён Windows; связь с общей нагрузкой SQL не установлена. После сообщения владельца SQL-нагрузка не возобновлялась. Рабочая БД не открывалась/не копировалась, v1.35.1 не опубликовано/не установлено. [Отчёт](ERROR_JOURNAL_AND_CRASH_20261208.md).

08.12.2026 — BUG-F62 CODE READY: открыт прямой ввод «СМР · наценка, %», одна очередь/расчёт с ПКМ, общий парсер процента и прежние подпись/ревизия/Undo guards. Release 0 ошибок, 87/87 профильных xUnit и настоящий WPF-редактор без SQL PASS. После сообщения о вылете коллеги SQL-нагрузка не возобновлялась, приёмка записи через новую ячейку не заявлена. Перенос СМР в смету остаётся отдельной подтверждаемой командой; по конкретному КП результат пока не известен. v1.35.1 не опубликовано/не установлено, рабочая БД не открывалась/не копировалась. [Отчёт](BUG_F62_DIRECT_SUMMARY_MARKUP_20261208.md).

08.12.2026 — BUG-F61: обычные ячейки исправлены в исходниках (родитель PARTIAL). Сравнение исходного значения/формулы и зависимостей внутри SERIALIZABLE, общий meta.rev/legacy guard сохранён, FIFO/readback/Undo и ввод новой строки проверены. Полный контроль отдельно разрешён владельцем: итоговые 4361/4361 xUnit, offline WPF, SQL 50 PASS/0 FAIL/6 SKIP, два WPF-процесса и SQL 2501 строка, экспорт и локальный комплект PASS. 11 прежних падений воспроизведены на 453c955f; обновлены устаревшие проверки согласованного поведения, COUNT_BIG переведён на строгий SqlInteger. Физический TCP COMMIT, специальные/массовые редакторы и расширенная приёмка остаются открыты; новых DONE нет. v1.35.1/RELEASE_VERSION не менялись, выпуск/установка не выполнялись, рабочая БД не открывалась/не копировалась и фокус не переключался. Подробности: [BUG_F61_CONCURRENT_CELLS_20261208](BUG_F61_CONCURRENT_CELLS_20261208.md).
## 08.12.2026 — SPACE-05 DONE: режимная панель владеет одним отступом

08.12.2026 — SPACE-05 → DONE (+1). Одна live-панель (cost/procurement/shipments) резолвит `Layout*PaneMargin` через `DynamicResource`: embedded 24,6,24,14, standalone-окна переопределяют тот же ключ на 22,18,22,16, отступ применяется ровно один раз; корень `ActsEditorView` без page-margin, `ContractActsWorkspace` владеет им один раз. Скомпилированные контролы 900×640 DIP без SQL, `SharedSpacingOwnershipTests` 12/12, `--pane-mode-margin-check` и `--offline-check` PASS. [Приёмка](SPACE_05_PANE_MODE_MARGIN_ACCEPTANCE_20261208.md)

Изменения приложения: production-XAML/код не менялся — механизм режимного отступа уже был корректен; добавлены WPF-проверка `PaneModeMarginChecks` и CLI-флаг `--pane-mode-margin-check`, source-guard `PaneMarginIsDynamicAndHostScopedForEmbeddedAndStandalone`. Физические 125/150 % DPI и парная Python-визуальная приёмка отложены; полный прогон отложен до релиза; v1.35.3 не менялось.

## 07.12.2026 — SPACE-08/09 DONE: ячейка и вкладка владеют одним отступом

07.12.2026 — SPACE-08/09 → DONE (+2). Ячейка сметы: `EstimateCell` 4/4, `Money` right/stretch, editor 0/0, содержимое ровно внутри cell padding, текст edit/display совпадает; длинное примечание обрезается `CharacterEllipsis`, header сохраняет 6/8. Общая вкладка `PythonTabbedPane`: `Padding=0`, тело `0,-1,0,0` с padding 0, header 14/7 без второго margin, все `TabControl` используют общий стиль. Release 0 ошибок, `CellAndTabInsetSourceTests` 3/3, `--cell-and-tab-inset-check` PASS (96/120/144 DPI). [Приёмка](SPACE_08_09_CELL_TAB_INSET_ACCEPTANCE_20261207.md)

Изменения тестов: добавлены `CellAndTabInsetSourceTests.cs` (3 source-guard) и `CellAndTabInsetChecks.cs` (offline WPF-замер ячейки и вкладки, DPI-render) плюс режим `--cell-and-tab-inset-check` в `Program.cs`. Исходники приложения не менялись. Физические 125/150 % DPI и парная Python-приёмка отложены; полный прогон отложен до релиза; v1.35.1 не опубликовано.

## 07.12.2026 — SPACE-06/07 DONE: отступ шаблона принадлежит контролу

07.12.2026 — SPACE-06/07 → DONE (+2). Все 79 шаблонов с `ContentPresenter`: `ComboBoxItem` (10,5), дерево актов (1,0) и карточка отгрузок (10,7,8,7) получают `Padding` от контрола через `Setter Padding` + `{TemplateBinding Padding}`, визуальные значения не менялись. Второго inset у presenter нет; единственный литерал — документированный сдвиг иконки Qt `7,0,0,0`. Runtime-замер `ComboBoxItem` 20×10 DIP. Release 0 ошибок, `DesignClosureSourceTests` 9/9, `--layout-toggle-check` PASS. [Приёмка](PADDING_AND_GAP_ACCEPTANCE_20261207.md)

Изменения приложения: `BaseControlStyles.xaml`, `AllContractActsWindow.xaml`, `ShipmentsPane.xaml` — padding перенесён в `Setter` соответствующего стиля, рамки используют `TemplateBinding`; добавлены source-guard `ControlTemplatesTakeChromePaddingFromTheControl`, `ContentPresentersDoNotAddASecondInset` и runtime-проверка `AuditComboBoxItemPadding`. Физические 125/150 % DPI и парная Python-приёмка отложены; полный прогон отложен до релиза; v1.35.1 не опубликовано.

## 07.12.2026 — SPACE-10 DONE: прокрутка не добавляет второй отступ

07.12.2026 — SPACE-10 → DONE (+1). В окне «Реквизиты для КС-2 / КС-3» прокрутка не добавляет второй отступ: `ScrollViewer.Padding` 0, `ScrollContentPresenter.Margin` 0, единственный inset 12 DIP принадлежит полям, футер вне прокрутки. Собранное окно на 780/650 DIP, `SharedSpacingOwnershipTests` 11/11, `--scrollviewer-inset-check` и `--offline-check` PASS. [Приёмка](SPACE_10_SCROLLVIEWER_INSET_ACCEPTANCE_20261207.md)

Изменения приложения: production-XAML не менялся — подтверждено, что 28.11-исправление уже корректно; добавлены WPF-контроль `ScrollViewerInsetChecks` и CLI-флаг `--scrollviewer-inset-check`, source-guard `ScrollViewersDoNotAddInnerPadding`. Физические 125/150 % DPI и парная Python-приёмка отложены; полный прогон отложен до релиза; v1.35.1 не опубликовано.

## 07.12.2026 — SPACE-13 DONE: группы полей КС-2/КС-3 используют общий ритм

07.12.2026 — SPACE-13 → DONE (+1). В окне «Реквизиты для КС-2 / КС-3» верх/низ групп полей приведены к общему ритму 4/7/9/10 DIP: строки подписантов используют `LayoutFormFieldMargin`, футер — `LayoutFormFooterGap`, «Закрыть» — `LayoutDialogActionGap` 8 DIP вместо 9; убрана случайная подпись с 7 DIP. Собранное окно на 780/650 DIP, `SharedSpacingOwnershipTests` 10/10, `--ks-requisites-spacing-check` и `--offline-check` PASS. [Приёмка](SPACE_13_FIELD_GROUP_SPACING_ACCEPTANCE_20261207.md)

Изменения приложения: `KsRequisitesWindow.xaml` — общие метрики для строк подписантов, подписи, футера и кнопки «Закрыть»; добавлены WPF-контроль `KsRequisitesSpacingChecks` и CLI-флаг `--ks-requisites-spacing-check`, source-guard `RequisitesFieldGroupsUseSharedVerticalRhythm`. Физические 125/150 % DPI и парная Python-приёмка отложены; полный прогон отложен до релиза; v1.35.1 не опубликовано.

## 07.12.2026 — SPACE-12 DONE: соседние кнопки используют один интервал

07.12.2026 — SPACE-12 → DONE (+1). Соседние элементы cost-панели используют один trailing margin: кнопки затрат СМР 6 DIP вместо 12, «Excel»/«Наценка» — 6 DIP, левый margin режимов «Материалов» 0; при переносе строки сохраняется 4 DIP. Собранный `CostSummaryPane` на 1000/640 DIP, `SharedSpacingOwnershipTests` 9/9, `--toolbar-gap-check` и `--offline-check` PASS. [Приёмка](SPACE_12_TOOLBAR_GAP_ACCEPTANCE_20261207.md)

Изменения приложения: `CostSummaryPane.xaml` — односторонние margin у кнопок затрат, действий «Сводной» и wrap-clearance у элементов панелей; добавлены WPF-контроль `ToolbarGapChecks` и CLI-флаг `--toolbar-gap-check`, source-guard `CostToolbarsUseSingleTrailingMargins`. Физические 125/150 % DPI и парная Python-приёмка отложены; полный прогон отложен до релиза; v1.35.1 не опубликовано.

## 07.12.2026 — SPACE-11 DONE: вложенная рамка не повторяет отступ страницы

07.12.2026 — SPACE-11 → DONE (+1). Вложенный `Border` не повторяет внешний inset: header-чипы 9/2 DIP, карточки итогов 16/11 DIP с собственной рамкой/тенью, layout-slot содержимого ровно `Padding + BorderThickness`; внешний край страницы один — 24 DIP. Собранный `EstimateView` на 1615 и 1061 DIP, source-guard 3/3, `--frame-ownership-check` и `--offline-check` PASS. [Приёмка](SPACE_11_FRAME_OWNERSHIP_ACCEPTANCE_20261207.md)

Изменения приложения: код приложения не менялся; добавлен WPF-контроль `FrameOwnershipChecks` в offline-набор и CLI-флаг `--frame-ownership-check`. Физические 125/150 % DPI и парная Python-приёмка отложены; полный прогон отложен до релиза; v1.35.1 не опубликовано.

## 07.12.2026 — FONT-11 DONE: округление и рендеринг текста согласованы для окон и UserControl

07.12.2026 — FONT-11 → DONE (+1). `VisualRenderingPolicy` теперь применяет `Display`/`ClearType`/`UseLayoutRounding`/`SnapsToDevicePixels` и к `Window`, и к `UserControl` (39 корней: 28+11); локальные `False`/`Ideal`/`Grayscale` не перезаписываются. Добавлен guard на все 55 XAML. Debug build 0 ошибок, 32/32 профильных xUnit, `--visual-audit` exit 0 при Windows DPI 96. [Приёмка](FONT_RENDERING_POLICY_ACCEPTANCE_20261207.md)

Изменения приложения: расширена `VisualRenderingPolicy`, усилены source/WPF проверки. Физические 125/150 % DPI и парная Python-приёмка отложены; полный прогон отложен до релиза; v1.35.1 не опубликовано.

## 07.12.2026 — FONT-12 DONE: числовых FontSize в XAML и code-behind нет

07.12.2026 — FONT-12 → DONE (+1). Числовых `FontSize` в C#/XAML приложения нет: два оставшихся XAML-литерала (`DeletePositionsDialog` 26, `LetterEditorWindow` 16) переведены в роли `UiWarningGlyphSize`/`UiLetterBodySize`, новый guard `XamlFontSizesUseNamedRoles` запрещает возврат числовых размеров. Debug build 0 ошибок, `DynamicTypographySourceTests` 8/8. [Приёмка](FONT_LOCAL_SIZES_ACCEPTANCE_20261207.md)

Изменения приложения: два XAML-литерала заменены именованными ролями; добавлен source-guard в `DynamicTypographySourceTests`. Полный прогон отложен до релиза; v1.35.1 не опубликовано.

07.12.2026 — SQL-STARTUP-DELAY-20261207 IN PROGRESS: при запуске установленной C# v1.35.1 пустая смета около двух минут, затем самостоятельная загрузка. SQL-подключение процесса подтверждено серверными DMV через master, причина задержки не установлена. Ошибка 15:50:36 относится к предыдущему запуску. Только документация, код/настройки/версия не менялись; сборки/тесты и публикация не выполнялись, полный прогон отложен до релиза. [Диагностика](SQL_STARTUP_DELAY_20261207.md).

## 07.12.2026 — SPACE-14/16 DONE: пустые строки не резервируют высоту, отрицательных отступов нет

07.12.2026 — SPACE-14/16 → DONE (+2). Обход реального главного окна при 1366/1920: 4 сетки и 4–5 Auto/Star-строк, пустых строк с высотой нет; отрицательных `Margin`/`Padding` и `new Thickness` с минусом нет, source-guard `NegativeMarginsAndPaddingsAreAbsent`. `--layout-toggle-check` PASS; Release 0 ошибок, `DesignClosureSourceTests` 7/7. [Приёмка](EMPTY_SPACE_ACCEPTANCE_20261207.md)

Изменения приложения: код приложения не менялся; расширены `LayoutToggleChecks` и source-guards. Полный прогон отложен до релиза; v1.35.1 не опубликовано.

## 07.12.2026 — SPACE-20/21 DONE: скрытые элементы не резервируют место, боковая панель освобождает колонки целиком

07.12.2026 — SPACE-20/21 → DONE (+2). В XAML/C# нет `Visibility.Hidden`: скрытые кнопка «Показать объекты» и пустая страница нулевого размера, это закреплено source-guard. При скрытии боковой панели контент занимает освобождённые колонки (1366: 1061→1366 DIP, 1920: 1615→1920 DIP), кнопка не перекрывает контент, обратное переключение возвращает ширины 300/5/1061 и 300/5/1615. `--layout-toggle-check` PASS; Release 0 ошибок, `DesignClosureSourceTests` 6/6. [Приёмка](HIDDEN_AND_SIDEBAR_ACCEPTANCE_20261207.md)

Изменения приложения: код приложения не менялся; добавлены `LayoutToggleChecks` и source-guard. Полный прогон отложен до релиза; v1.35.1 не опубликовано.

## 07.12.2026 — SPACE-19: восстановлены семантические отступы в диалогах очереди

07.12.2026 — исправлена регрессия на `main`: литеральные `Thickness` в `ActsEditorView.QuantityQueue.cs` и `ProcurementPane.CellQueue.cs` заменены на существующие роли (`LayoutSmallPickerInset`, `LayoutCompactFooterGap`, `LayoutDialogTrailingActionGap`) и новую `LayoutRecoveryActionPadding` (12,4,12,4) в `Theme/LayoutMetrics.xaml`. Визуальные значения не изменились. `DesignClosureSourceTests` 5/5, `KsActTransitionSourceTests` + `ProcurementInlineEditScopeSourceTests` 6/6, Release 0 ошибок. Статус SPACE-19 остаётся CODE READY: Windows-приёмка не выполнялась, полный прогон отложен до релиза.

## 07.12.2026 — STATUS-05 DONE: рабочая область доходит до низа без потери высоты

07.12.2026 — STATUS-05 → DONE (+1). `PageHost` доходит до нижней границы рабочей области при 1366/1920, освобождённая строка статуса 17 DIP доступна содержимому; таблица «Материалы» остаётся внутри панели, окно разворачивается нативно без `MaxWidth`/`MaxHeight`. `--status-area-check` и `--materials-grid-check` PASS; Release 0 ошибок, 20/20 xUnit. [Приёмка](WORKSPACE_HEIGHT_ACCEPTANCE_20261207.md)

Изменения приложения: код приложения не менялся; расширены `StatusAreaChecks`, `MaterialsGridAuditChecks` и `DesignClosureSourceTests`. Полный прогон отложен до релиза; v1.35.1 не опубликовано.

## 07.12.2026 — STATUS-03 DONE: завершение загрузки не остаётся постоянной плашкой

07.12.2026 — STATUS-03 → DONE (+1). Загрузка сметы заменяется названием документа, «Смета загружена» не остаётся; ошибки сохраняются в `StatusText` красным и доступны через «Настройки» → «Последнее сообщение программы»; постоянной строки нет. SQL-free `--status-area-check` PASS; Release 0 ошибок, `EstimateStatusSourceTests`. [Приёмка](STATUS_LOAD_MESSAGE_ACCEPTANCE_20261207.md)

Изменения приложения: код приложения не менялся; расширены `StatusAreaChecks` и `EstimateStatusSourceTests`. Полный прогон отложен до релиза; v1.35.1 не опубликовано.

## 07.12.2026 — STATUS-04 DONE: масштаб 90% и Ctrl+0 доступны без нижней строки

07.12.2026 — STATUS-04 → DONE (+1). Текущий масштаб показан в меню «Настройки» («Размер шрифта · N %»), 90% остаётся доступным и нижней границей, Ctrl+0 сбрасывает масштаб таблицы на 100%, системный PerMonitorV2 DPI сохранён. SQL-free `--status-area-check` PASS; Release 0 ошибок, 9+32+13 профильных xUnit. [Приёмка](STATUS_SCALE_ACCESSIBILITY_ACCEPTANCE_20261207.md)

Изменения приложения: код приложения не менялся; расширены `StatusAreaChecks` и `HeaderAndSidebarCompletionTests`. Полный прогон отложен до релиза; v1.35.1 не опубликовано.

## 07.12.2026 — STATUS-01 DONE: постоянная строка состояния не занимает высоту

07.12.2026 — STATUS-01 → DONE (+1). Постоянной строки состояния нет: статус-хост Collapsed/non-docked, 0 высоты при 1366 и 1920, рабочая область заполняет корень, стартовое сообщение временное в PageHost; диагностика сохранена. SQL-free `--status-area-check` PASS; Release 0 ошибок, 1+3 профильных xUnit и offline WPF PASS. [Приёмка](STATUS_BAR_ACCEPTANCE_20261207.md)

Изменения приложения: код приложения не менялся; расширен `StatusAreaChecks` и его режим `--status-area-check`. Полный прогон отложен до релиза; v1.35.1 не опубликовано.

## 07.12.2026 — STATUS-02 DONE: сервер и база только в диагностике подключения

07.12.2026 — STATUS-02 → DONE (+1). Технические сервер и база доступны только в «Сведениях о подключении SQL Server»: `ConnectionDetailsText` показывает `Сервер`/`База`, не выводит логин и пароль, статус-хост остаётся Collapsed. SQL-free `--status-area-check` на реальном MainWindow PASS; Release 0 ошибок, 1+3 профильных xUnit и offline WPF PASS. [Приёмка](STATUS_CONNECTION_DIAGNOSTICS_ACCEPTANCE_20261207.md)

Изменения приложения: `MainWindow.Navigation.cs`; добавлен `StatusAreaChecks` и режим `--status-area-check`. Полный прогон отложен до релиза; v1.35.1 не опубликовано.

## 07.12.2026 — GRID-19 DONE: числовые столбцы не сжимаются ниже содержимого

07.12.2026 — GRID-19 → DONE (+1). Числовые столбцы документных таблиц больше не сжимаются ниже содержимого: DocumentColumnFit поднимает MinWidth до измеренной ширины, лишнее уходит в горизонтальную прокрутку, ручной resize возвращает минимумы. Реальная панель «Материалы» в WPF без SQL: 1366/1920, 96/144, 0 обрезанных числовых ячеек при свободном месте; Release 0 ошибок, 27 профильных xUnit и offline WPF PASS. [Приёмка](GRID_FORMAT_COLUMNS_HEADER_FOOTER_ACCEPTANCE_20261206.md)

Изменения приложения: `DocumentColumnFit.cs`, `TableColumnMenu.cs`; добавлен `MaterialsGridAuditChecks` и режим `--materials-grid-check`; обновлены source guards. Полный прогон отложен до релиза; v1.35.1 не опубликовано.

## 06.12.2026 — GRID-15, GRID-23, HDR-19, TOT-16 DONE: формат чисел, столбцы, шапка, итоги

06.12.2026 — GRID-15, GRID-23, HDR-19, TOT-16 → DONE (+4). Текст денег и количества сведён с Python (обычный пробел в разрядах, округление половины к чётному), сохранение столбцов, шапка с длинными счётчиками и итоги при 1366/1920 измерены в живом окне. GRID-19 остаётся открытой: при 1366 в «Материалах» числовые столбцы сжаты без прокрутки. [Приёмка](GRID_FORMAT_COLUMNS_HEADER_FOOTER_ACCEPTANCE_20261206.md)

Изменения приложения: `Money.cs`, `NumberText.cs`; добавлен `GridAuditChecks`. GRID-19 открыта, SPACE-02…06 не начинались. Полный прогон Core.Tests: 4302 PASS / 1 отказ до блока; v1.35.1 не опубликовано.

## 06.12.2026 — KP-TOT-19…22, ICON-07/11/12/13/15, SPACE-01 DONE: плитки «Итогов», роли иконок

06.12.2026 — KP-TOT-19–22, ICON-07/11/12/13/15, SPACE-01 → DONE (+10). Парные Qt/WPF замеры «Итогов» КП (полоса под ИТОГО 15 DIP, белая подпись акцентной карточки, интервалы маржи) и каталог иконок 420 образцов × 2 фона; лупа поиска приведена к 16 DIP в 16 окнах, фильтры «Сводной» получили значок, «Убрать из этапов» — векторный крестик. 1041 профильный xUnit (1 отказ до этого блока). [Приёмка](KP_TOTALS_TILES_AND_ICON_ROLES_ACCEPTANCE_20261206.md)

Изменения приложения: `EstimateTotalsPanel.xaml(.cs)`, `Theme/LayoutMetrics.xaml` (лупа 16 DIP), 16 XAML окон и панелей, `CostSummaryPane.xaml`, `EstimateView.InlineStages.Batch.cs`. Полный прогон отложен до релиза; v1.35.1 сохранена, не опубликовано.

## 06.12.2026 — HOME-35/36 и KP-TOT-11–18 DONE: главная при 100+ объектах, геометрия «Итогов»

06.12.2026 — HOME-35/36 и KP-TOT-11–18 → DONE (+10). Масштабный тест «Главной» 1/3/100/1000 объектов (виртуализация, двойной щелчок в живом окне, Pilot 4/4) и парные Qt/WPF замеры «Итогов» КП; 19 профильных xUnit. Исправлены высота заголовка «Итогов» (38) и правый отступ чисел (6). Все HOME-01…36 закрыты. [Приёмка](HOME_SCALE_AND_KP_TOTALS_LAYOUT_ACCEPTANCE_20261206.md)

Изменение приложения: `src/GmcSmeta.App/Theme/ReportTableStyles.xaml`. Полный прогон отложен до релиза; v1.35.1 сохранена, не опубликовано.

## 06.12.2026 — HOME-25–34 DONE: строки главной — жёлтый значок, предупреждения, сортировка, контейнер

06.12.2026 — HOME-25–34 → DONE (+10). Парные Qt/WPF замеры строк главной, живой WPF на одноразовой SQL-базе (Pilot 4/4, сортировка кликом по заголовку) и 13 профильных xUnit. Исправлен значок неполных данных — векторный жёлтый треугольник вместо контура шрифта. [Приёмка строк](DIRECTOR_HOME_ROWS_ACCEPTANCE_20261206.md)

Изменение приложения: `src/GmcSmeta.App/DirectorView.xaml`. Полный прогон отложен до релиза; v1.35.1 сохранена, не опубликовано.

## 06.12.2026 — HOME-12/13/15/17/19–24 DONE: таблица главной — пропорции колонок и прогресс-бар

06.12.2026 — HOME-12/13/15/17/19–24 → DONE (+10). Парные Qt/WPF замеры таблицы главной, живой WPF на одноразовой SQL-базе (Pilot 4/4) и 13 профильных xUnit. Исправлены пропорции колонок (вес 3,0) и положение прогресс-бара (у низа строки, как ProgressDelegate). [Приёмка таблицы](DIRECTOR_HOME_TABLE_ACCEPTANCE_20261206.md)

Изменение приложения: `src/GmcSmeta.App/DirectorView.xaml`. Полный прогон отложен до релиза; v1.35.1 сохранена, не опубликовано.

## 06.12.2026 — HOME-16 DONE: суммы руководителя выровнены вправо

06.12.2026 — HOME-16 → DONE (+1): суммы таблицы руководителя прижаты к правому краю, включая отрицательные значения и прочерк «—». Проверены реальные шаблоны `DirectorView` в изолированном WPF: каждая денежная ячейка имеет `TextAlignment=Right`, `HorizontalAlignment=Stretch` и заполняет ширину содержимого ячейки, поэтому правый край текста совпадает с краем ячейки. Проверка выполнена на 1615 DIP и узкой 1061 DIP, а также на живом SQL Pilot `GMC_PILOT_E2E_CASE=director-home16` — 4/4 PASS на одноразовой базе `GmcSmetaPilot_E2E_*` с положительными, отрицательными и пустыми суммами. 12 профильных xUnit PASS, Release 0 ошибок. Продуктовый XAML и расчёты не менялись; полный прогон отложен до релиза, QA-14 (физические 125%/150%) остаётся открытой, версия и `RELEASE_VERSION` не менялись, рабочая БД не открывалась. [Отчёт](HOME_16_DIRECTOR_SUMS_ACCEPTANCE_20261206.md).

## 05.12.2026 — HOME-18 DONE: денежные значения руководителя не обрезаются

05.12.2026 — HOME-18 → DONE (+1): длинные суммы таблицы руководителя читаются целиком на разных строках и при изменении размера окна. Живой прогон выявил реальный дефект: `Money.Format` использует ru-RU `N2` с неразрывным пробелом (`U+00A0`), поэтому `-98 765 432 109 876,60` было одним неразрывным токеном 146,4 DIP и обрезалось в ячейке 133 DIP. В `DirectorView.xaml.cs` добавлен `DisplayText`, заменяющий `U+00A0`/`U+202F` на обычный пробел для `Total`, `Closed`, `Margin`, `SmrMargin`, `OutCost`, `Earned`; группировка цифр сохранена, значение переносится. Проверены реальные шаблоны `DirectorView` на 1615 DIP и узкой 1061 DIP с горизонтальной прокруткой, а также живой SQL Pilot `GMC_PILOT_E2E_CASE=director-home18` — 4/4 PASS на одноразовой базе `GmcSmetaPilot_E2E_*`. 12 профильных xUnit PASS, Release 0 ошибок. `Money.Format` и остальные экраны не менялись; полный прогон отложен до релиза, QA-14 (физические 125%/150%) остаётся открытой, версия и `RELEASE_VERSION` не менялись, рабочая БД не открывалась. [Отчёт](HOME_18_DIRECTOR_MONEY_ACCEPTANCE_20261205.md).
## 06.12.2026 — HOME-01/02/04–11 DONE: главная — шапка, фильтр, карточки и строки 40

06.12.2026 — HOME-01/02/04–11 → DONE (+10). Парные Qt/WPF замеры настоящих страниц на одних данных, живой WPF на одноразовой SQL-базе (Pilot 4/4) и 12 профильных xUnit. Исправлены кнопка экспорта (собственный шаблон QToolButton), высота фильтра 34 и строки 40 с многоточием в имени. [Приёмка главной](DIRECTOR_HOME_LAYOUT_ACCEPTANCE_20261206.md)

Изменение приложения: `src/GmcSmeta.App/DirectorView.xaml` (+39/−2). Полный прогон отложен до релиза; v1.35.1 сохранена, не опубликовано.

## 05.12.2026 — HOME-14 DONE: заголовки руководителя читаются целиком

05.12.2026 — HOME-14 → DONE (+1): на экране 1920×1080 все 10 заголовков таблицы руководителя читаются полностью, длинные подписи «Докуплено вне сметы», «Выдано на объект» и «Просрочено поставок» переносятся без обрезки. Проверены реальные шаблоны `DirectorView` в изолированном WPF на ширине оболочки 1615 DIP и дополнительно на узкой 1061 DIP, а также живой SQL Pilot `GMC_PILOT_E2E_CASE=director-home14` — 4/4 PASS на одноразовой базе `GmcSmetaPilot_E2E_*`. 11 профильных xUnit PASS, Release 0 ошибок. Продуктовый XAML и расчёты не менялись; полный прогон отложен до релиза, QA-14 (физические 125%/150%) остаётся открытой, версия и `RELEASE_VERSION` не менялись, рабочая БД не открывалась. [Отчёт](HOME_14_DIRECTOR_HEADERS_ACCEPTANCE_20261205.md).

## 05.12.2026 — BAR-03 DONE: видимость «Из справочника» приведена к Python

05.12.2026 — BAR-03 → DONE (+1): кнопка «Из справочника» снова видима на обычном несблокированном КП и скрыта на подписанном документе и на этапе/остатке, как в Python `_fit_toolbar`/`_sync_lock`. Отсутствие права записи больше не скрывает кнопку, а только отключает команды; обработчики и защита записи сохранены. В `EstimateVisualPolicy` разделены видимость `ShowAddActions(locked, stageView)` и доступность `CanUseAddActions(locked, stageView, canEdit)`, `UpdateAddToolbarVisibility` использует `_doc.IsStage`. Release build 0 ошибок, 36 профильных xUnit PASS, живой WPF открыл каталог с реальной кнопки, `GMC_PILOT_E2E_CASE=estimate-toolbar` — 4/4 PASS на одноразовой базе с 2500+ строками. Полный прогон отложен до релиза, QA-14 (125%/150%) открыта; версия и `RELEASE_VERSION` не менялись, рабочая БД не открывалась, релиз не публиковался. [Отчёт](BAR_03_CATALOG_VISIBILITY_ACCEPTANCE_20261205.md).

## 05.12.2026 — NAV-06/07/08/12/14/16/17/20 DONE: парная приёмка восьми задач навигации

05.12.2026 — NAV-06/07/08/12/14/16/17/20 → DONE (+8): все NAV-01..21 закрыты. Реальные C# и Python на демо-БД, 51 состояние панели и общая матрица всех типов строк; 157/157 числовых и пиксельных проверок Qt/WPF. Исправлены строки 33 DIP, положение и форма синей полоски, доли действий по правилу QBoxLayout, пять состояний «Из Excel», фокус бренда, живые иконки 16/16/32 и SHA app.ico. Release 0 ошибок / 1 предупреждение NU1510, 92 профильных xUnit, nav-surface/header-glyph/полный offline WPF PASS. Полный прогон отложен до релиза, QA-14 открыта; v1.35.1 сохранена, не опубликовано/не установлено, рабочая БД не открывалась. [Отчёт](NAV_PAIRED_ACCEPTANCE_20261205.md).

Оснастка сравнивает настоящие приложения, а не исходники: C# `--demo` на его демо-БД и Python `main.py` на своей, одинаковые 1920×1080 и общая матрица `navigation_matrix.json`. Снято 12 реальных и 39 матричных состояний на 270/300/420 DIP, все типы дерева и normal/selected/expanded/collapsed. Сверка проверяет высоту 33, начало элемента после 16-DIP ветви, полоску 3 DIP и полный фон, иконку 17 в 7 DIP, текст через 5/3 DIP, вес/цвет/дату/предел имени, доли 141/125 против 151/115, зазор 6 и иконка/текст 4, пять состояний кнопки, отсутствие рамки фокуса при старте, одну клавиатурную рамку и `WM_GETICON`. Общий зазор иконка/подпись 6→4 затронул шапку документа; отдельный HDR-маршрут PASS. Счётчики ACCEPTANCE_TODO пересчитаны по фактическим строкам: 36/245 дизайна и 99/373 всего. Новые файлы оснастки не входят в приложение; `MainWindow.xaml` 752→789 строк, `StretchPairPanel.cs` 75. Подробности, команды и ограничения — в отчёте.

## 04.12.2026 — HDR-10/11/12 DONE: приёмка значков вкладок документа

04.12.2026 — HDR-10/11/12 → DONE (+3): значки вкладок КП/договора, калькулятор себестоимости и Закупки/Выдача/КС приняты в 126 WPF-сочетаниях normal/selected/disabled, двух ширинах и трёх шрифтах; независимость выбора кешированных документов PASS, 18 профильных xUnit PASS. Код приложения не менялся, добавлена оснастка. Полный прогон отложен до релиза, QA-14 открыта. v1.35.1 сохранена, не опубликовано/не установлено. [приёмка HDR-10/11/12](DOCUMENT_HEADER_GLYPHS_ACCEPTANCE_20261204.md).

Прежняя реализация уже содержала List/Materials/Calculator/Download/Upload/File, но её состояния на конкретных вкладках не были приняты. Теперь проверены семь вкладок с viewport 18×18, Canvas 24×24, Stroke 1,9 и gap 6; active/inactive/disabled Stroke следует Foreground, выбранный glyph белый, доступный выбор исключителен и Checked приходит один раз. Включено ранее записанное решение владельца о калькуляторе вместо Python building. Код приложения и поведение не менялись. Новый DocumentHeaderGlyphChecks.cs, CLI-маршрут Program.cs; обновлены исходный TODO, три реестра, MAP и CURRENT_TASK. Release 0 ошибок, первая сборка 83 предупреждения, итоговая после уточнения оснастки 2; 18 xUnit PASS, профильный WPF PASS. Рабочая БД, версия/RELEASE_VERSION и установка без изменений; это исходники, не опубликованный релиз. Полные доказательства и ограничения — в отчёте.

## 04.12.2026 — ICON-06/08/14 DONE: общий компонент основных иконок

04.12.2026 — ICON-06/08/14 → DONE (+3): общий SvgGlyphViewbox в Материалах/Сводной, исходные viewport шапки 28/20/18 и по одному glyph на экспортах КС-3. Отдельный WPF без SQL: 171 измерение кнопок PASS; 150 подписей без двойных иконок; 29 профильных xUnit PASS. Полный прогон отложен до релиза, физическая DPI-приёмка QA-14 открыта. v1.35.1 сохранена, не опубликовано/не установлено. [приёмка ICON-06/08/14](TOOLBAR_ICONS_ACCEPTANCE_20261204.md).

Прежде 14 Viewbox в EstimateMaterialsPanel.xaml и EstimateSummaryPanel.xaml локально дублировали настройки 18×18/Uniform/центрирования/hit test. Теперь используется существующий SvgGlyphViewbox, прежние размеры, цвета, подписи и Margin сохранены; малые стрелки не увеличены. Шапка и отчёты приняты по уже реализованному: новый вид им не придумывался. Оснастка: новый ToolbarIconChecks.cs, маршрут Program.cs; существующий DesignAuditSourceTests учитывает наследование размера из общего стиля. Release после XAML: 0 ошибок / 83 предупреждения, итоговая сборка после правок оснастки: 0 ошибок / 2 предупреждения. Обновлены исходный TODO, три реестра, MAP и CURRENT_TASK; подробности, размеры файлов, ограничения и команды — в отчёте. Версия и RELEASE_VERSION прежние, рабочая БД/установка не менялись.

## 04.12.2026 — семь задач дизайна боковой панели DONE

04.12.2026 — NAV-04/05/09/10/11/13/15 → DONE (+7): реальные шаблоны боковой панели, 42 строки в трёх режимах/трёх ширинах, 15 Qt/WPF-пар и 19 профильных xUnit PASS; исправлен сдвиг подсказки поиска на 1 DIP. Release 0 ошибок / 74 предупреждения. Полный прогон отложен до релиза, физическая DPI-приёмка QA-14 открыта. v1.35.1 сохранена, не опубликовано/не установлено, рабочая БД не открывалась. [приёмка семи NAV](NAV_SURFACE_ACCEPTANCE_20261204.md).

Прежнее поведение: подсказка поиска начиналась на X=30, введённый текст — на X=31 DIP. Причина — рамка TextBox 1 DIP; отступ внешней подсказки исправлен на 31/33 без изменения содержимого поля и кнопок. Остальные шесть ID приняты по уже реализованным контурам, центрам, маркеру и вложенности. Файлы приложения: MainWindow.xaml; оснастка: NavigationSurfaceChecks.cs, Program.cs, navigation_surface_reference.py. Обновлены исходный TODO, три реестра, MAP и CURRENT_TASK. Полные доказательства, команды, размеры файлов и ограничения — в профильном отчёте. Версия и RELEASE_VERSION прежние; это проверенные исходники, не установленное обновление.

04.12.2026 — BUG-F60 DONE в исходниках: устранён ложный запрет удаления исходного КП из-за legacy-ссылки base_contract_id обычного производного kp/main. Связь сохраняется в строгом kp_source_links, отсоединяется вместе с удалением и восстанавливается на новый ID только без изменения чужой связи/объекта/статуса. Реальные этапы/ДС/акты защищены. Прежний отказ точно воспроизведён на 9d355b82; синтетический SQL с 2501 строкой и NO ACTION FK, rollback/guards/Forget PASS, 147 профильных xUnit PASS, Release 0 ошибок / 74 предупреждения. Полный прогон отложен до релиза. v1.35.1 прежняя, не опубликовано/не установлено, рабочая БД не открывалась/не копировалась. [Отчёт](BUG_F60_KP_SOURCE_DELETE_20261204.md).

04.12.2026 — NAV-02/NAV-03 DONE: оптический размер menu/chevron приведён к реальному Qt QToolButton (16 DIP) при сохранении viewport 20/18 и областей нажатия. Шесть Qt/WPF-пар при 96/120/144 растровом DPI, реальный Windows 96 DPI, вложенное синтетическое дерево и скрытие/возврат панели PASS; профильные 6 xUnit PASS, Release 0 ошибок. Полный прогон отложен до релиза. Не опубликовано/не установлено, v1.35.1 прежняя, рабочая БД не открывалась. [Отчёт](NAV_02_03_ACCEPTANCE_20261204.md).

## 04.12.2026 — DOC-TEST-POLICY-01: полный прогон перенесён на релиз

По прямой команде владельца изменено постоянное правило AGENTS.md. Раньше в конце обычного блока выполнялся полный прогон, затем xUnit повторялся при публикации. Теперь при обычной работе допускаются необходимые сборки и точечные проверки изменённого поведения; полный xUnit/WPF и общие кампании приёмки выполняются только при отдельно разрешённом выпуске, одним комплектом без повторного запуска того же набора вручную и из скрипта. После новых исправлений/ошибок повторяются затронутые проверки. До выпуска обязательно указывать, что полный прогон отложен, и сохранять фактические границы приёмки. Новое правило прямо заменяет прежнее требование полного прогона в конце каждого блока. Разрешение на публикацию остаётся отдельным.

Изменены только документы: AGENTS.md, CURRENT_TASK.md, docs/MASTER_TODO.md и docs/CHANGELOG.md; правило и служебные записи синхронизированы в GMC-vent. Исходники программы и релизные скрипты не менялись. Проверка: git diff --check; сборки и тесты не запускались, поскольку это изменение документации. Версия и RELEASE_VERSION остаются v1.35.1; не опубликовано/не установлено, рабочая БД не открывалась/не копировалась.

04.12.2026 — UI-VIEW-BUTTON-BG-01 / RELEASE-SINGLE-BUNDLE-01: «Группировка» и «Сортировка» получили обычный белый стиль без изменения общей темы. Подготовлен один shared-runtime ZIP + два Framework-входа по 37 KB; комплект 73,35 MiB вместо 205,45 MiB (−64,3%). Общая упаковка для локального ReleaseBuilder/скрипта и workflow. Release 0 ошибок, 4265 xUnit (без пяти legacy-сверок), полный offline WPF, 20 packaging-проверок, проверки bootstrap/хешей/ZIP/host и app-local runtime PASS. Новый онлайн-переход и установка не выполнялись. v1.35.1 и RELEASE_VERSION сохранены; не опубликовано/не установлено, рабочая БД не открывалась/не копировалась. [Отчёт](BUTTONS_SINGLE_RELEASE_20261204.md).

## 04.12.2026 — v1.35.1: перенос КС-2 в дереве КС-3

04.12.2026 — По прямой команде владельца выпущен C# v1.35.1. Перенос отдельной КС-2 в дереве КС-3 теперь требует явного подтверждения даты принимающей КС-3; отложенный Drop и прежние исправления даты вошли в релиз. Убран вложенный пункт переноса отдельной КС-2, добавлены движущаяся полупрозрачная копия, синяя линия вставки тем же EstimateInsertionAdorner с привязкой к принимающей КС-3, локальный слой и прокрутка у края. Исправлена обратная связь drag. Release 0 ошибок, 4265/4265 релизных тестов PASS; полный offline WPF и профильные 96/144/192 DPI проверены на 082c9e63. SQL end-to-end и ручной OLE-перенос не выполнялись, рабочая БД не открывалась и не копировалась. Рабочая БД, книги и установка не менялись.

## 04.12.2026 — v1.35.0: КС-3, свойства КС-2 и итоги КП

04.12.2026 — По прямой команде владельца выпущен C# v1.35.0. В КС-3 добавлены необязательные удержания аванса и гарантии с защитой финансовой истории и хранением в составе соглашения, компактный предпросмотр формы и экспорт удержаний; отчётные даты подставляются автоматически. Свойства КС-2 переработаны в компактную сгруппированную форму с сохранением привязки и дат, удаление подписанных актов требует явного подтверждения. В дереве КС убраны чекбоксы, отмеченные акты подсвечиваются, режимы навигации разделены визуально, КС-2 открывается двойным кликом, drag-and-drop показывает допустимость. Итоги оборудования в КП сохраняют СМР и транспорт, расхождения Excel вызывают предупреждение. Все сообщения идут через единый тематический WPF-диалог. Исправлены регрессии исходных проверок: семантический отступ редактора удержаний, единственный врез карточки предпросмотра КС-3 и актуальная проверка идентичности строки при отметке. Release 0 ошибок, 4263/4263 релизных тестов PASS. Рабочая БД, книги и установка не менялись.

## 04.12.2026 — KP-IMPORT-TOTALS-01: итоги оборудования и предупреждения

04.12.2026 — KP-IMPORT-TOTALS-01 DONE в исходниках: промежуточный итог оборудования больше не теряет СМР/транспорт; несовпадения строк (клиент/закупка/работы) и отсутствие кэша формул вызывают предупреждение с листом/причиной, по умолчанию «Нет». Все 10 КП / 16 листов / 239 позиций и 484 формулы независимо сверены Python: итоговые суммы совпали с Excel. Release 0 ошибок, 4258/4258 xUnit, полный offline WPF и одноразовый SQL 4/4 на 2501 строке PASS. Не опубликовано/не установлено, версии/RELEASE_VERSION и рабочая БД без изменений. Новый ID вне исторической сводки 417. [Подробности](KP_IMPORT_TOTALS_FIX_20261204.md).

Прежнее поведение: в восьми вариантах двух КП терялись СМР и транспорт (215–280 тыс. руб. на вариант), блок получал ложное Ok=true. Причина — «Итого за оборудование» закрывало документ как общий итог. Исправлено распознавание промежуточного итога, добавлены неуспешные проверки строк и кэша формул, подробности в вопросе перед импортом. Затронуты ExcelImportParser.cs, ExcelWorkbookReader.cs, ExcelImportPreviewWindow.cs и профильные Core/WPF/SQL проверки. Исторический аудит воспроизведён на установленной 1.34.4, после правки все окончательные итоги совпали. Рабочие КП не исправлялись; текущая установленная 1.34.4 остаётся прежней до отдельного выпуска. RELEASE_VERSION v1.34.1 сохранён. Полный список файлов, проверки и доказательства — в связанном отчёте.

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

## 04.12.2026 — KS-PROGRESS-LAYOUT-01: размеры столбцов накопительной

Статус: DONE в исходниках / не опубликовано, не установлено. По запросу владельца исправлены размеры полей в экспорте «КС-2 / КС-3 → Сводная → Экспорт Excel».

Прежний общий AdjustToContents учитывал длинный заголовок/сводку в A1–A3 и длиннейшее наименование в B: колонка номера могла разрастаться от текста шапки, наименования растягивали таблицу без переноса. При этом числа ниже строки 200 не участвовали в подборе ширины.

Теперь A1–A3 объединены по всей ширине таблицы с переносом, высоты строк 32/20/32 pt. Ширина номера — 8, наименования — 72, единицы — 10 символов Excel. Наименования переносятся по ширине; высота каждой строки рассчитывается по метрикам шрифта и границам слов с запасом, в пределах лимита Excel 409 pt. Шапка таблицы имеет высоту 36 pt для двух строк. Числовые столбцы подбираются по строкам 5–конец (включая итоги и строки после 200), в диапазоне 14–28 символов. Сохранены числовые значения, итоги, форматы целых/дробных/денег, порядок строк и закрепление первых пяти строк и двух столбцов. Рабочая БД и открытый Excel не использовались; окна не переключались.

Файлы: `src/GmcSmeta.App/KsProgressWorkbook.cs` (158→207 строк, +50/−1), `tests/GmcSmeta.App.Checks/SummaryExcelChecks.cs` (135→165 строк, +30/−0). Структура модулей не менялась, новые иконки не добавлялись.

Проверки: Release build GmcSmeta.App.Checks вместе с приложением — 0 ошибок / 75 предупреждений. `--summary-excel-check` — PASS: XLSX сохранён/повторно открыт, проверены ширины, объединения, переносы, шапка, длинное наименование (8 повторов фразы), длинное название отчёта, 220 позиций, большая цена на строке 226, сохранность числа и закреплений. Все существующие проверки этой команды (суммы, дробные/целые количества, пустые колонки актов, отмена, обычная и редактируемая сводная) также PASS. Полный xUnit/WPF и визуальный Excel не запускались: профильная проверка ограниченного изменения оформления выполнена на синтетических данных. Указанный пользователем файл `Downloads/Сводная — Договор № Д23-01-25-ОВ от 23.01.2025 — 2с 2026 (22%).xlsx` отсутствовал на диске при проверке, чужие книги из Downloads не изменялись. Основание исправления — исходники экспортёра и ранее приложенный скриншот.

`RELEASE_VERSION` сохранена (`v1.34.1` в исходниках, последний опубликованный выпуск v1.34.3). Публикация, тег и установка не выполнялись; готовую книгу владельца не меняли. Для появления исправления в установленной программе нужен отдельный выпуск по прямой команде владельца.

## 04.12.2026 — возврат прежнего вида кнопок (не опубликовано)

UI-BUTTON-RESTORE-01. По вопросу владельца «раньше было норм, почему стали серые?» установлена точная причина: отдельная правка 164bb1b3 от 03.12.2026 заменила белые/прозрачные фоны на #E9EEF5 и рамки на #B8C5D6. Она вошла в v1.34.2; исправление выделения v1.34.3 не меняло этой палитры. Теперь точно восстановлены прежние значения двух файлов темы, без нового дизайна. SVG-значки и цвета штрихов этой правкой не менялись и сейчас не перекрашивались; активные, hover/pressed/disabled состояния сохранены.

Файлы: Theme/ActionStyles.xaml, EstimateViewResources.xaml, существующие ожидания EstimateTypographyAndToolsSourceTests.cs. Оба файла целиком совпадают с 164bb1b3^, что подтверждено git diff --exit-code. Release 0 ошибок, полный xUnit 4245/4245 и полный offline WPF PASS; проверки повторены на свежем main 4f7d3693 с сохранением независимой правки формата количества КС. SQL не запускался, так как изменены только ресурсы оформления. [Причина, таблица прежних значений и доказательства](RESTORE_BUTTON_THEME_20261204.md).

Не опубликовано и не установлено. Новая версия и тег не создавались, RELEASE_VERSION сохранён; разрешение на уже завершённый v1.34.3 не распространяется на следующий выпуск. Рабочая БД/цены/импорт и Python-код не менялись, исходные Excel не переписывались.

## 04.12.2026 — KS-PROGRESS-NUMBER-FORMAT-01: точки после целых количеств

Статус: DONE в исходниках / не опубликовано, не установлено. По скриншоту владельца исправлен экспорт «КС-2 / КС-3 → Сводная → Экспорт Excel».
Ранее единый формат `#,##0.###` оставлял в Excel десятичный разделитель после целых чисел: `3.`, `0.`, `37.`. Теперь для целых отображаемых количеств применяется `#,##0`: `3`, `0`, `37`. Формат выбирается по прежней точности отображения до трёх знаков, поэтому малое значение, округляемое к нулю, тоже не оставляет точку. Исходное числовое значение ячейки не округляется и не преобразуется в текст. Дробные объёмы (43.804, 38.357, 5.447), пустые столбцы актов и денежные форматы с двумя знаками сохранены.

Затронуты `src/GmcSmeta.App/KsProgressWorkbook.cs` (147→158 строк), `tests/GmcSmeta.App.Checks/SummaryExcelChecks.cs` (108→135 строк), `tests/GmcSmeta.App.Checks/Program.cs` (добавлен фоновый запуск существующей XLSX-проверки `--summary-excel-check`). Правка охватывает количества по смете, по отдельным актам, сдано всего, остаток и выдано. Новые самостоятельные модули/иконки не добавлялись, структура приложения не менялась.

Проверки: Release build проекта GmcSmeta.App.Checks вместе с приложением — PASS, 0 ошибок / 84 предупреждения. Запуск `dotnet tests/GmcSmeta.App.Checks/bin/Release/net10.0-windows/GmcSmeta.App.Checks.dll --summary-excel-check` — PASS: сериализация и повторное чтение XLSX, все пять типов целых количеств, отрицательное целое, дробные количества, отображаемый ноль при сохранённом исходном 0.0001, денежные форматы, суммы, пустые колонки актов и отмена. Также прошли входящие существующие проверки обычной/редактируемой сводной. Рабочая БД и открытый Excel не использовались; окна не переключались. Проверка в самом Excel не выполнялась. Полный xUnit/WPF не запускался: изменение ограничено числовым оформлением XLSX, проверено профильным сценарием с roundtrip.

Версия: `RELEASE_VERSION` сохранена (`v1.34.1` в исходниках; последний опубликованный выпуск v1.34.3). Релиз, тег, установка и изменение уже выгруженной книги не выполнялись. Новая выгрузка с исправлением будет доступна после отдельной команды владельца на выпуск.

## 04.12.2026 — опубликован v1.34.3

По отдельному указанию владельца «как подправишь релиз выпускай» опубликован https://github.com/xBonkx/CsharpGMC/releases/tag/v1.34.3. Вошли изоляция выделения вкладок документов и отмена справочных цен при импорте; значения цен из Excel сохранены. Исходники/тег `7519c0b67c06bf9583675b1a3f654b9e9450768e`. После полных 4245 xUnit, WPF и SQL 4/4 выполнена штатная локальная релизная сборка (0 ошибок) и 4240/4240 релизных тестов с установленным фильтром пяти legacy-сверок локальной base.db. Оба ZIP, лаунчер и manifest загружены через черновик; SHA-256 4/4 совпали с GitHub digest. Версия 1.34.3 / SQL 32 внутри архивов, latest и коммит тега проверены отдельно. [Доказательства](TAB_SELECTION_IMPORT_PRICES_20261204.md#выпуск-v1343).

В этом шаге изменена только документация выпуска: CURRENT_TASK, CHANGELOG, MASTER_TODO, EXECUTION_TODO и профильный отчёт. Прикладной код/SQL, рабочие данные и Python дополнительно не менялись. RELEASE_VERSION не переписывался, номер передан штатному локальному издателю. Отдельная установка и перезапуск рабочей программы не выполнялись.

## 04.12.2026 — исправление серой активной вкладки и импорт без справочных цен

Задачи KP-TAB-SELECTION-01 / IMPORT-NO-CATALOG-PRICE-01. До правки одинаковый RadioButton.GroupName объединял вкладки кешированных документов в одном окне: переключение другого КП снимало активное выделение первого. Теперь группы ограничены своей родительской панелью; синяя заливка и белый значок активной вкладки сохраняются. В импорте v1.34.2 было заполнение по положительной истории каталога; по новому прямому указанию владельца SQL-запрос, счётчик и обещание заполнения убраны. Спецификация загружается с количествами без справочных цен; цены из файла сохранены.

Файлы: EstimateView.xaml, MainWindow.ExcelImport.cs, SqlServerExcelImport.cs, ExcelImportParser.Special.cs, DocumentTabScopeChecks.cs, App.Checks/Program.cs, PilotExcelScheduleParity.cs. Регрессия WPF воспроизведена до и прошла после; Release 0 ошибок, 4245/4245 xUnit, полный offline WPF PASS; SQL 4/4 на 2501 синтетической позиции в трёх режимах, отсутствие автоподстановки при существующей истории, явные 123/45 из Excel, stale/корзина/expand/rollback PASS. [Подробности](TAB_SELECTION_IMPORT_PRICES_20261204.md).

Владелец отдельно разрешил следующий выпуск после исправления: готовится v1.34.3, ещё не опубликовано/не установлено. Новая версия прикладного кода пока не назначалась в RELEASE_VERSION. Рабочая БД и существующие цены не менялись, исходные XLSX не переписывались; Python-код/версия не менялись.

## 04.12.2026 — опубликован v1.34.2 по отдельной команде владельца

Выпуск с исправлениями импорта Excel и корзины КП: https://github.com/xBonkx/CsharpGMC/releases/tag/v1.34.2. Исходники/тег `3c85525bffa59741b276f3e0917eefd21bbbad0d`. Повторная локальная Release-сборка — 0 ошибок; штатные релизные xUnit — 4240/4240 PASS (пять legacy-проверок локальной base.db исключены установленным фильтром). Полная приёмка этих исходников до упаковки — 4245/4245, WPF, реальные файлы и SQL 4/4 PASS. Все четыре загруженных файла совпадают с локальными SHA-256, оба ZIP содержат 1.34.2 / SQL 32; опубликованный stable/latest и точный коммит тега проверены через GitHub API. Описание правок и причины — в предшествующей записи и [профильном отчёте](EXCEL_IMPORT_PYTHON_PARITY_20261204.md#выпуск-v1342).

Код и SQL-схема дополнительно не менялись; компилируемая версия передана штатному издателю как 1.34.2, RELEASE_VERSION не переписывался, поэтому устаревший Actions-процесс не запускался. Отдельная чистая копия main использована для сборки; чужие изменения в Desktop сохранены. Эта запись меняет только документацию. Рабочая БД не открывалась/не копировалась; отдельная установка/перезапуск программы не выполнялись.

## 04.12.2026 — простой импорт Excel как в Python, м² и удаление КП — не опубликовано

Задачи: EXCEL-IMPORT-PYTHON-01, KP-TRASH-DIRECTORY-01. До правки появлялся лишний вопрос о режиме, поля приложений занимали окно КП, спецификации с шапкой и системами в B считались ценовыми сметами без итогов, не было сворачивания м² при загрузке и подстановки последних цен. Корзина отклоняла обычные справочные связи компании/каталога/поставщика. Теперь один понятный предпросмотр с тремя режимами Python; все строки, включая пустую/необычную единицу, сохраняются, цена подставляется по последней положительной истории. Импорт и м² атомарны; корзина проверяет наличие справочных записей, сохраняет ID и перепривязывает исходные системы м² для обратного разворачивания. Формулы Area.cs уже совпадали с Python и не менялись.

Затронуты MainWindow.ExcelImport/SqlServer, ExcelImportPreviewWindow, ExcelImportParser/Special, SqlServerExcelImport, SqlServerDatabase.AreaCollapse, TrashRestoreSafety/ExternalDependencies/Restore, AreaCollapsePlan и профильные Core/WPF/Pilot проверки. Полный список, причины, сравнение каждого шага и ограничения — [в отчёте](EXCEL_IMPORT_PYTHON_PARITY_20261204.md).

Проверки: Release 0 ошибок, 4245/4245 xUnit; полный offline WPF с реальными вопросами/отменой; четыре локальные книги — 238/1188/276/276 позиций; 102 числовых примера Python и площади строк всех четырёх книг; SQL 4/4 PASS на 2501 синтетической позиции в трёх режимах, включая stale, отсутствие справочника, корзину, expand и rollback. Предыдущий тайм-аут нативного обработчика вопросов оснастки исправлен EndDialog собственного UI-потока; итоговый прогон PASS. Версия v1.34.1 не повышена, выпуск и установка не выполнялись. Рабочая БД не открывалась/не копировалась; исходные XLSX не изменялись. Обновление следующей редакцией уже свёрнутого КП остаётся прежним отдельным ограничением.

03.12.2026 — v1.34.1 опубликован: сетевое подключение к утверждённой базе GmcSmetaPilot_Cutover_20261125 разрешено по имени `tcp:DIMA,1433` (сертификат SQL выписан на DIMA), прежний адрес `tcp:192.168.1.46,1433` сохранён; лаунчер предпочитает DIMA при успешном разрешении имени, иначе использует IP. Причина: на SERV адрес 192.168.1.46 не проходил TLS, а имя DIMA проходило, но защита записи его отклоняла. Полный xUnit 4236/4236 PASS, Release 0 ошибок, 7 вложений. Рабочая БД/схема не менялись. https://github.com/xBonkx/CsharpGMC/releases/tag/v1.34.1

02.12.2026 — v1.28.0 опубликован локальной сборкой: https://github.com/xBonkx/CsharpGMC/releases/tag/v1.28.0. Код/тег 63e19065, финальный Release build 0 ошибок, 4208/4208 xUnit PASS, полный WPF PASS; SQL/WPF 4/4 на 2501 позиции, отказ/восстановление/Undo/Redo/гонка кэша PASS. Исправлены массовый поставщик и общий справочник, отмена 14 путей записи материалов, наценка/клавиатура, фоновая очередь сводной без Reset/скачка, повторное открытие при вложенной загрузке и 5-минутный пропуск проверки GitHub. Четыре вложения; отдельная установка нового выпуска не выполнялась. Рабочая БД/схема не менялись. [Отчёт](INTERACTION_UNDO_SUMMARY_20261202.md).

02.12.2026 — AUTOUPDATE-LEAN-01 / MATERIAL-INPUT-01 DONE: неизменившийся лаунчер больше не скачивается повторно (метка исходников/SDK, legacy fallback); 4 вложения вместо 7; закупочная/клиентская цена в материалах вводятся одним щелчком. Финальный Release build 0 ошибок, 4201/4201 xUnit, упаковка 19/19 в PS7 и PS5, полный WPF PASS. v1.27.0 собрана локально без Actions и опубликована: https://github.com/xBonkx/CsharpGMC/releases/tag/v1.27.0. Код/тег ba3a58de83929c518d31f146b71195ab44480f92; GitHub SHA-256 всех 4 файлов совпали с локальными. Отдельная установка не выполнялась; рабочая БД/схема не менялись. [Отчёт](AUTOUPDATE_LEAN_20261202.md).

02.12.2026 — SUPPLIER-UX-01 DONE: поставщик в копировании расценок и атомарном Undo, ввод одним щелчком, автодополнение с Enter в материалах/сводной/закупках. Полный релизный xUnit 4188/4188, Release build 0 ошибок, полный offline WPF PASS, синтетический SQL 4/4 на 2501 позиции. v1.26.0 собрана локально без Actions и опубликована: https://github.com/xBonkx/CsharpGMC/releases/tag/v1.26.0. Код/тег: 0a0dd77dd1522fc1dd4ba551bab243dabc423f3a; отдельная установка не выполнялась. При подготовке устранены старые source-несогласованности окна удаления и подключены два неизменных отступа к теме. Рабочая БД/схема не менялись. [Подробности](SUPPLIER_UX_20261202.md).

01.12.2026 — QA-01–05 → DONE: приняты пять инструментов дизайн-аудита; добавлен пропущенный TextAlignment в XAML-инвентарь. 6/6 приёмочных сценариев, два self-test, 7948 записей/0 XML-ошибок, 4180 xUnit, полный offline WPF PASS, Release 0 ошибок/316 предупреждений. Дизайн 5/253 DONE, общий список 68/417 DONE, остаётся 349. C# v1.22.0 сохранена; релиз/установка не выполнялись, рабочие БД не открывались/не копировались. [Отчёт](DESIGN_SCANNER_QA_20261201.md).

01.12.2026 — STAGE-UNDO-01 DONE: внутри открытого этапа Undo/Redo больше не отклоняются общим запретом stage_of. Сохранены права/подписи/архив и связи; снимок проверяет полное КП/соседние этапы, количество/остаток восстанавливаются одной транзакцией. Добавлены два Core partial и реальные SQL/WPF-сценарии; все файлы, прежнее/новое поведение и проверки: [отчёт](STAGE_UNDO_FIX_20261201.md). Release 0 ошибок/316 предупреждений, 4180 xUnit, SQL/WPF 4/4, обычный Undo BUG-F33 4/4, полный offline WPF PASS. v1.22.0 сохранена; релиз/установка не выполнялись, рабочие БД не открывались/не копировались.

01.12.2026 — BUG-F33 → DONE: заполнение цен СМР принято на синтетическом SQL и в штатном WPF-редакторе: пустые цены/повтор, связанные КС, Undo/Redo, подпись/архив/устаревшая ревизия, поздний откат и отказ на границе COMMIT. SQL/WPF 4/4 PASS, 4180 xUnit PASS, Release 0 ошибок, полный offline WPF PASS фоново. Прикладной код и v1.22.0 сохранены; без релиза/установки. [Отчёт](ACCEPTANCE_BUGF33_20261201.md).

01.12.2026 — По прямому решению владельца отключены в исходниках АОСР/ПТО с его сертификатами/реестрами, паспорта, склад и учёт/реестр металла. Скрыты команды и заблокирован запуск независимо от старого режима; данные/реализации сохранены. Семь родительских ID, пять окон и два пакета перенесены из активного TODO в отложенную область, без новых DONE; начатая приёмка F38/F40 прекращена. Release 0 ошибок, 4180 xUnit и полный offline WPF PASS. v1.22.0, не опубликовано/не установлено. [Отчёт](MODULES_DISABLED_20261201.md), [архив области](DEFERRED_PTO_METAL_20261201.md).

01.12.2026 — BUG-F32 → DONE: выгрузка склада принята на одноразовой локальной SQL-базе: 1508/1510 движений, все семь листов, два клиента между страницами и после формирования XLSX, файловый отказ без потери прежнего файла. Release 0 ошибок, 4180 xUnit PASS, полный offline WPF PASS фоново. Прикладной код и v1.22.0 сохранены, без релиза/установки. [Отчёт](ACCEPTANCE_BUGF32_20261201.md).

01.12.2026 — RATE-CRASH-01 DONE: локальный WER подтвердил StackOverflowException v1.22.0; выбор источника больше не перестраивает собственный список, исправлен обратный фильтр объектов. Release 0 ошибок/316 предупреждений; загруженный WPF-диалог (100 выборов) и полный offline WPF PASS на отдельном рабочем столе без SQL/переключения окон. xUnit: 4178 PASS, 2 прежних FAIL проверок заголовка на текущем main. v1.22.0 сохранена, не опубликовано/не установлено. [Отчёт](RATE_TRANSFER_CRASH_20261201.md).

30.11.2026 — PERF-039 → DONE: оставшийся WPF-сценарий поиска/очистки возвращает исходные раскрытия года/объектов, находит lazy-документ, выдерживает замену запроса/нет совпадений/повторный цикл. Прикладной код не менялся. Release App.Checks 0 ошибок, полный offline WPF PASS, 4118 xUnit PASS. v1.21.0 сохранена, без релиза/установки. [Отчёт](ACCEPTANCE_PERF039_20261130.md).

30.11.2026 — BUG-F47 → DONE: освобождение SQL-соединения принято для Open/OpenAsync, повторных отказов входа и схемы с последующим восстановлением; пул теста 1 не исчерпывается, guards сохранены. Прикладной код не менялся. Release 0 ошибок/305 предупреждений, 4118 xUnit PASS, SQL 4/4 PASS. v1.21.0 сохранена, без релиза/установки. [Отчёт](ACCEPTANCE_BUGF47_20261130.md).

30.11.2026 — BUG-F36 → DONE: реальный SQL подтвердил проверку имени/единицы, границу 32/33 символа, no-op, обычное переименование и слияние с сохранением истории цен. Прикладной код не менялся; добавлен приёмочный сценарий. Release Pilot.E2E 0 ошибок, полный xUnit 4116 PASS, SQL 4/4 PASS. v1.21.0 сохранена, релиз/установка не выполнялись. [Отчёт](ACCEPTANCE_BUGF36_20261130.md).

30.11.2026 — BUG-F34 и BUG-F35 → DONE: SQL подтвердил перенос СМР с округлением по системе как в Python, сохранность систем без цен, пакет 501 строка, откат последнего чанка, NULL/0, no-op, Undo/Redo и ограничения подписи/архива. Прикладной код не менялся, добавлены приёмочные сценарии. Release 0 ошибок/305 предупреждений, 4116 xUnit PASS, SQL 5/5 PASS. v1.21.0 сохранена; релиз/установка не выполнялись. [Отчёт](ACCEPTANCE_BUGF34_F35_20261130.md).

30.11.2026 — Небольшой блок TODO: BUG-F27 и BUG-F28 → DONE. Связи ДС/подписанные КС и архив/этапы приняты на одноразовой SQL-базе; исправлены два пропущенных @id в архивных UPDATE. Release 0 ошибок, 4116 xUnit PASS, offline WPF PASS, SQL 5/5 PASS. v1.21.0 сохранена, релиз/установка не выполнялись. [Отчёт](ACCEPTANCE_BUGF27_F28_20261130.md).

30.11.2026 — По запросу владельца закреплён новый порядок TODO: обычно 2–3 связанные задачи за проход до фактического DONE вместо прежних квот 5/20–30. Изменена только документация/инструкции; статусы задач не повышались, код/версия не менялись, сборка и релиз не выполнялись.

## 30.11.2026 — КС: независимость подписи сметы, создание и оформление (не опубликовано)

Раньше подписанная смета блокировала свойства, подпись и создание КС; теперь защищённость определяется самим актом и доступностью документа. Создание сначала показывает даты и период, исправлен NULL пустой даты ДС. Шапка/кнопка «Изменить» и отступы аккуратнее; по запросу удалены кнопка обновления и плашка «Сдано / остаток». Причины, механизм, все файлы/размеры, границы разрешённого чтения рабочей БД и проверки: [профильный отчёт](KS_UI_LOCK_FIX_20261130.md). Release 0 ошибок; 4116 PASS; offline WPF/рендер PASS; изолированный SQL 4/4 PASS. Версия v1.20.0 сохранена; код отправляется в main, релиз/установка не выполнены.

## 30.11.2026 — KS-V2-10: исправлено открытие КС v1.17.0; не опубликовано

Ранее новый workspace падал с XamlParseException: NonBlankToolTip был объявлен только внутри редактора. Объявление перенесено из ActsEditorView.xaml в Theme/BaseControlStyles.xaml; ресурс доступен всем частям КС, поведение подсказок сохранено. LazyContractActsChecks.cs и Program.cs расширены автономной проверкой; обновлены CURRENT_TASK, MASTER_TODO, EXECUTION_TODO и профильный TODO. Полные причины, файлы/размеры и доказательства: [KS_WORKSPACE_V2_TODO](KS_WORKSPACE_V2_TODO.md#30112026--ks-v2-10-ошибка-staticresource-при-открытии-кс-исправлено-не-опубликовано).

Проверки: Release 0 ошибок/2 предупреждения; 4101 тест PASS; полный offline WPF и финальный --ks-resource-check PASS. Рабочая БД не открывалась. Версия 1.17.0 сохранена; исходники отправляются в origin/main этим коммитом; релиз/установка не выполнялись, общий KS-V2-10 PARTIAL.

## 30.11.2026 — ЗБ2: реквизиты рабочего договора ID 9

По отдельному разрешению владельца заполнены ранее пустые номер/дата договора
29-01 от 29.01.2025, заказчик ООО «Фактория», адрес, подписант и полное описание
стройки. Причина пустых шапок — незаполненная общая карточка; исправлено штатным
сохранением с проверкой ревизии. Проверено чтение всех четырёх связанных документов,
точное сохранение финансовых строк/ДС и остальных юридических карточек; итог
КС-3 №6 8 501 009,00 не изменился. ОКПО не внесены: полей в модели нет.
Данные уже применены; исходные XLSX, код, схема и версия v1.16.0 не менялись,
релиз/установка не выполнялись. Файлы, старое/новое поведение, проверки и снимки:
[подробный отчёт](ZB2_REQUISITES_20261130.md).

## 30.11.2026 — AGR-07.03: конфликт имён Excel при открытии КС

Удалены локализованные пользовательские имена `Область_печати` и
`Заголовки_для_печати`, конфликтующие со встроенными именами русского Excel.
Сохранены штатные OOXML-области печати и заголовки; данные/формулы/оформление
не менялись. 5 профильных проверок PASS, 8/8 XLSX открыты с предупреждениями
Excel, копирование листов PASS. Файлы, причина, проверки и ограничение COM-печати:
[отчёт](KS_ZB2_EXPORT_20261130.md). Версия 1.15.0 сохранена; исходники отправляются
в main, релиз/установку выполняет владелец. Рабочая БД не открывалась.

## 30.11.2026 — прежняя Excel-форма КС и шапка/подписанты Р4

Раньше обычная форма отличалась от бланка владельца; Р4 теряла книжную КС-3, часть шапки и корректные строки подписей. Восстановлены шаблон, печатные параметры и раздельные роли; исправлено обнуление печатного СМР для позиций «Монтаж…» без изменения общей суммы. По разрешению владельца заполнены реквизиты юридического договора Р4, финансовый SHA-256 до/после совпал. Файлы, причины, выполненные проверки и незавершённая последняя COM-проверка: [отчёт](KS_EXCEL_FORM_PARITY_20261130.md). Код изменён; версия 1.14.0 сохранена. Исходники подготовлены к push в main, релиз/установка не выполнялись.

# Журнал изменений C#

## 27.11.2026 — KP-STAGE-REORDER-01: порядок родительского КП с этапами — CODE READY, не опубликовано

Запрос владельца: двигать позиции вверх/вниз и менять местами разделы именно в родительском КП.
Ранее SQL запрещал перестановку разделов при наличии этапов; в режиме этапов WPF не начинал
перетаскивание раздела, меню/Alt-команды принимали только позиции. Alt-клавиши также могли
теряться из-за WPF Key.System. Теперь разделы переставляются вместе с содержимым мышью
за номер строки, через меню «Переместить вверх/вниз» и Alt+↑/↓; подраздел — среди соседей.
Существующая перестановка позиций внутри системы проверена вместе с комплектующими.
Показывать этапы можно, но необходим исходный порядок без поиска/временной сортировки.

SQL родительского КП меняет только systems.order. ID, parent_id, system_id, объёмы,
распределение и документы этапов (включая подписанный) не меняются. Смена родителя
подраздела/системы позиции при наличии этапов отклоняется; signed/revision/Pilot guards
сохранены. Новых иконок нет. Очередь записи и сохранение фокуса раздела сохранены.

Файлы: EstimateView.DragDrop.cs, .Sections.cs, .TemporaryView.cs, .Undo.cs,
новый .SectionOrder.cs (выбор соседа и вызов прежнего SQL API),
SqlServerDatabase.DragDrop.cs; PilotCases.cs и новый PilotParentReorderCases.cs.
Проверки: Release: 0 ошибок / 178 предупреждений; 1861/1861 xUnit; полный offline WPF PASS; git diff --check PASS. SQL: отдельная одноразовая синтетическая v28 на локальном
SQLEXPRESS, 4 PASS / 0 FAIL / 0 SKIP с проверкой удаления базы; перестановка позиций
с комплектующими, разделов и подразделов, неизменность JSON этапов и исходных связей,
отказы cross-system/reparent/stale/signed. Подпись родителя задаётся только fixture SQL,
чтобы не смешивать проверку перестановки с legacy-ограничением locked_by тестовой v28.
Физическое перетаскивание/клавиатура, DPI и Undo/Redo этой операции отдельно не проверены.
Рабочая БД не открывалась. Сборка проверочная; версия v1.0.8 сохранена, выпуск/установка
не выполнялись. Коммит и push исходников — по запросу владельца; это не обновление клиента.

Размеры до→после: EstimateView.DragDrop.cs 369→371, EstimateView.Sections.cs 695→698, EstimateView.TemporaryView.cs 475→478, EstimateView.Undo.cs 266→268, EstimateView.SectionOrder.cs 0→25; SQL DragDrop 317→323.
Крупных файлов >1000 строк не затронуто, исключений по размерам нет.

## 27.11.2026 — экономия токенов

27.11.2026 — по прямому запросу владельца усилено обязательное правило экономии
токенов в AGENTS.md: точный объём, точечные чтения и вывод, достаточные проверки,
отсутствие повторов и конфликтующих сборок, короткая документация и завершение
после commit/push. Только документация; код/версия/БД/релиз не менялись.
Проверка: git diff --check; сборка и тесты не требуются. Статусы продуктовых ID
и их счётчики без изменений.


Метрики блока до этой строки отчёта: 58 файлов; код +1317/−61 (41 файлов); тесты +408/−1 (7 файлов); документация +282/−2 (10 файлов).
Крупные затронутые файлы (до→после): KsExcelForms.cs: 515→519; SqlServerActs.cs: 1156→1159; SqlServerDatabase.cs: 765→771; SqlServerStages.cs: 1359→1362; SqlServerTrashRestore.cs: 601→605; SqlServerWorkspace.cs: 1163→1191; Documents.cs: 1286→1288.
Новые независимые компоненты вынесены в отдельные файлы; новых исключений размера нет.
Обычный C# CLI после рабочей миграции успешно открыл профиль schema 32; база ONLINE/MULTI_USER.

## 27.11.2026 — самостоятельные договоры, схема 32 применена; релиз не опубликован

По отдельному разрешению владельца выполнена миграция рабочей C#-базы
DIMA\SQLEXPRESS / GmcSmetaPilot_Cutover_20261125: 31 → 32. Перед ней выполнены
COPY_ONLY/CHECKSUM backup и VERIFYONLY; резервная копия реально восстановлена
в новую отдельную GmcSmetaPilot_Test_Agreement_*. На копии проверены повторный
expand, пустой откат и принудительный rollback после полного backfill. Рабочая
миграция прошла в единой транзакции DDL+данные, без отключения пользователей:
SINGLE_USER WITH NO_WAIT из собственного соединения, затем MULTI_USER.
Созданы 10 самостоятельных договоров и 22 связи существующих документов.
Все исходные значения 37 таблиц / 59718 записей совпали по точным хешам старых
колонок; финансовые снимки документов, КС-2 и групп КС-3 совпали до/после.
ID, исходные number/date, финансовые поля, связи ДС, история и старые пути
документов не менялись. CHECKDB прошёл. По указанию владельца основные номер/дата
для Эдельвейс ЗРА, ДНС 1.3, Р4 и ЗБ2 оставлены пустыми; ДС сохранены отдельно.

Карточка договора хранит собственные номер/дату/подрядчика/предмет/сроки и
печатные реквизиты; возможны договор без приложений и несколько договоров
на объекте. У приложения отдельный необязательный номер. Добавлены явный
выбор договора, наследование приложениями/ДС/этапами, связь при копировании,
импорте и переносе. Неоднозначные привязки блокируются. Общая группировка
КС-3 не изменена; печать с разными явными юридическими ID блокируется, а не
получает реквизиты первого договора. Подписанный PDF юридического договора
имеет отдельное неизменяемое хранение с SHA-256 и новыми именами файлов;
существующие вложения приложений/ДС не переинтерпретируются.

В обычных КС, ДНС и Р4 разделены реквизиты договора и ДС, заполнены поля дат
ДНС, сохранён ds_extra. Р4 получает текущие реквизиты и подписантов вместо
данных исходного бланка; название утверждённой формы сохранено. Финансовые
формулы не менялись. На синтетике проверены XLSX/PDF трёх форм, суммы,
повторное открытие XLSX; текст всех трёх PDF содержит раздельные даты договора
и ДС. Фоновые проверки настоящих шаблонов сетки: 300–25000 строк, масштабы
100/125/150%, видимые строки следуют offset, 19–29 контейнеров. Измерения
Dispatcher/layout не являются FPS или физической приёмкой мышью/DPI.

Проверки: Release-сборка успешна (178 предупреждений в полном прогоне,
0 ошибок); финальный dotnet test Release — 1845/1845. Одноразовая синтетическая
SQL v28: 30 PASS, 0 FAIL, 6 честно отмеченных SKIP (включая физический TCP drop
и полный WPF relaunch); проверен DsExtra через штатный reader. На восстановленной
копии: независимый CRUD, две записи договора на объект, наследование приложения/ДС,
защита от чужого объекта и устаревшей ревизии. Фоновый реальный WPF load/save
карточки на этой копии прошёл без активации окна и без мыши пользователя.
Ручная приёмка всех таблиц, реальная медленная сеть, активное выделение текста
и все DPI главного окна остаются в профильных TODO; DONE по ним не выставлен.

Отчёты/план/подтверждённый backup: ../artifacts/agreement-migration-20261127/.
Рабочая резервная копия:
E:/sql/MSSQL14.SQLEXPRESS/MSSQL/DATA/GmcSmetaPilot_Cutover_20261125_before_agreements_20261127_045623_0d55253f.bak.
В Git нет паролей, строк с SQL-паролями, backup или выгрузки рабочих записей.

ВАЖНО ДЛЯ АГЕНТА ВЫПУСКА: рабочая схема уже 32; установленная 1.0.6 её не
поддерживает. Выпустить новый клиент из main. RELEASE_VERSION намеренно
не повышен: его изменение автоматически публикует релиз, а владелец прямо
поручил в этом чате только push, выпуск выполнит отдельный агент. approved-schema
и WritableSchemaVersion теперь 32, проверки профиля/manifest остаются включены.
Новый код поддерживает согласованные профили 31/32 и изолированные legacy v28
проверки; произвольные базы/будущие схемы не допускаются. Релиз, установка и
публикация в этом блоке не выполнялись. Старую программу до обновления не запускать.

Затронутые группы файлов:
- SqlServerAgreements/AgreementFiles, AgreementCardView/Legal, ContractDialog/Legal,
  Workspace.AgreementCard/создание/копия/свойства, Domain/Documents: собственное
  хранение юридических реквизитов и принадлежность документов; раньше они
  вычислялись из приложений и отсутствовали до первой сметы.
- SqlServerKsPrintData/KsRequisites/KsLegalRequisites, KsPrintedRequisites,
  KsCustomerForms/KsExcelForms/KsPdfForms, Acts/ActList: правильный источник
  номера/даты/подрядчика, отдельные ДС и ds_extra; раньше дата ДС попадала
  в реквизиты основного договора и сохранялись данные Р4-бланка.
- SqlServerExcelImport/Stages/Procurement.Extras/ContractTransfer,
  Trash/TrashRestore/TrashRestoreSafety: наследование и сохранение новых связей
  в существующих транзакциях, проверка принадлежности, сохранность при lifecycle.
- SqlSchemaCompatibility/SqlServerDatabase/SqlMigrationPlan, approved-schema,
  AgreementMigration, SQL proposals, MigrationFingerprint/FinanceSnapshot:
  управляемый переход с backup/restore, точной сверкой, откатом и проверкой клиентов.
- BackgroundEstimate/AgreementChecks, KsLegalRequisitesTests, KsRequisitesChecks,
  Export/App.Checks Program, PilotExtendedCases: фактические проверки выше.
Новые компоненты выделены в отдельные файлы; существующие крупные классы менялись
для вызова этих компонентов внутри прежних транзакций, без переноса расчётов.


## 27.11.2026 — правила общения и экономии лимита

По прямому указанию владельца закреплено: владелец не программист, SQL Server,
рабочую C#-базу, пути и версии агент выясняет самостоятельно. Вопросы — только
о результате, действительно неоднозначном выборе или необходимом разрешении,
обычным языком и с уже найденными техническими параметрами. Добавлены правила
связанных небольших блоков, точечных чтений и проверок без неоправданных повторов;
нагрузочные измерения не запускать одновременно с тяжёлыми тестами.
Изменены AGENTS.md, CURRENT_TASK.md и этот журнал. Только документация: код,
версия и релиз в этом коммите не меняются, сборка/тесты для него не требовались.
Проверка: git diff --check. Остальные текущие программные изменения продолжаются
отдельно и не входят в этот коммит.

## 27.11.2026 — живая прокрутка и регрессии свежего main; релиз не опубликован

27.11.2026 Codex/main, база c6caa73 — PERF-042/045, QA-16, AGR-09/10/11 PARTIAL.
По скриншоту владельца отключено отложенное обновление строк при drag бегунка:
смета, материалы, сводная, закупки, выдача, КС, этапы, журнал металла и сертификаты ПТО.
Виртуализация/Recycling/Pixel и размеры бегунка сохранены; SQL/расчёты не менялись.
Исправлено отсутствие общего меню столбцов SourceGrid в карточке реквизитов:
отдельный профиль agreement.sources, обязательный столбец «Документ», кнопка действий
не скрывается через меню. Исправлена тестовая WPF-фикстура прокрутки: реальный Window
инициализирует theme template, вместо обращения к null Template у неприсоединённого grid.
Добавлены WPF routed-event проверки двойного щелчка по соседним/повторным ячейкам,
Cancel/Commit и BeginningEdit/read-only guards; это синтетические события, не физическая мышь.
Сборка main до правок: 0 ошибок/178 предупреждений; исходный xUnit 1838/1839,
исходный WPF остановился на null Template. После правок: dotnet build GmcSmeta.slnx
0 ошибок/165 предупреждений; dotnet test GmcSmeta.slnx --no-build 1839/1839;
полный --offline-check прошёл на Windows без SQL. На 0/30/300/1000/2499/2500/10000/
25000/300 строках проверена live policy; при прокрутке больших списков offset контента
совпадает с scrollbar offset, реализовано 18–19 строк. Это тест bounded containers,
не измерение p50/p95/p99 и не доказательство отсутствия лагов на рабочих данных.
Предложение модели и перехода AGR-10: [самостоятельный договор](AGREEMENT_STORAGE_PROPOSAL_20261127.md).
Остаток: физическая мышь/колесо/клавиатура, все рабочие таблицы, DPI/плавность,
2500+ реальных синтетических сметных позиций с их полными шаблонами, медленная сеть,
SQL Pilot/два клиента, печать/экспорт. Модель требует согласования, исполнимых миграций
ещё нет; БД/DDL/Cutover не открывались. Версия 1.0.6 не повышена, релиз не выпускался.

Реестр пересчитан по строкам: 418 уникальных ID (35 UNVERIFIED, 321 PARTIAL,
62 CODE READY), 0 DONE; прежние 407 в сводке отставали от уже существующих строк.
AGR: 11 PARTIAL. Новых ID нет, ни одна задача не выдана за полностью принятую.

Затронуты: девять перечисленных экранов (XAML/два code-built grid), AgreementCardView.xaml,
EstimateScrollingChecks.cs, GridEditingChecks.cs, App.Checks/Program.cs,
DeferredGridScrollingSourceTests.cs, CURRENT_TASK и профильные документы/TODO.
Независимые production-компоненты не добавлялись; крупных классов новой функциональностью
не расширяли, замены флага выполнены точечно. Размеры крупных затронутых файлов не изменились: EstimateView.xaml 1062→1062,
EstimateSummaryPanel.xaml 839→839, MetalRegisterWindow.cs 634→634,
ProcurementPane.xaml 617→617, ShipmentsPane.xaml 595→595. AgreementCardView 104→105.
Независимая тестовая проверка вынесена в GridEditingChecks.cs; новых исключений размера нет.


## 26.11.2026 — Windows/SQL-приёмка C# f75d466, код без изменений

Приняты отдельные сценарии переходов КС-2 и SQL-переноса договора с ДС.
Проверена передача отложенной прокрутки в шаблон реальной таблицы сметы.
Общий WPF-прогон остановился из-за отсутствующего шаблона в тестовом DataGrid.
В отдельном окне КС список актов отключается, пока идёт загрузка. Эти
наблюдения и оставшиеся сценарии отражены в `docs/MASTER_TODO.md`,
`docs/PERFORMANCE_TODO_20261124.md`, `docs/PYTHON_0664_TO_0679_PARITY.md`,
`docs/KS_EXPORT_PARITY.md` и `CURRENT_TASK.md`.

Сборка Release: 0 ошибок, 110 предупреждений. Core: 1458/1458. SQL Pilot:
30 PASS, 0 FAIL, 6 SKIP. Экспорт КС: 21 PASS, 0 FAIL, 1 SKIP. Синтетический
экспорт КП прошёл, текст PDF и SQL-экспорт пропущены. В этом сеансе обновлена
только документация. Номер версии сохранён, нового выпуска нет.

## 26.11.2026 — PARITY-STAGES-01, цены этапов и остатка, не опубликовано

- `SqlServerStages.SystemMoney.cs`, `SqlServerDatabase.cs`,
  `SqlServerNumericPaste.cs`, `SqlServerPriceLike.cs` и
  `SqlServerCostSummary.cs`. После изменения цены в полном КП открытый
  этап и остаток сохраняли старую цену, поскольку запись обновляла только
  исходную позицию. Теперь копии выбранных позиций, их неподписанные
  строки КС и пропорциональные суммы этапов пересчитываются в той же
  транзакции. Подписанные этапы, этапы с договорной суммой и остаток с
  историческим КС сохраняют свои данные.
- `tests/GmcSmeta.Pilot.E2E/PilotCases.cs`, `PilotExtendedCases.cs` и
  `Program.cs`. Добавлена SQL-проверка четырёх маршрутов правки цены,
  защиты подписанного этапа и остатка с КС. Исправлены условия тестов:
  для отказа журнала используется реально изменённая цена, превышение
  остатка проверяется после подтверждения, выдача выполняется из
  основного договора. Атрибут проверки даёт компилятору сведения для
  анализа nullable-значений.
- Release без ошибок, 1343 автотеста, SQL Pilot E2E 23 PASS, 0 FAIL, 6 SKIP.
  На синтетической SQL v28 подтверждены массовое распределение 2502 строк,
  очистка и восстановление остатка, конфликт двух клиентов и копеечная
  сверка цен и итогов с Python `bc2a835`. Данные и номер рабочего выпуска
  не менялись. [Отчёт](STAGES_PARITY_ISSUE32.md#26112026--sql-приёмка-объёмов-и-цен-parity-stages-01).

## 26.11.2026 — PARITY-IMPORT-01, исправления импорта, не опубликовано

- `src/GmcSmeta.Core/Db/SqlServerExcelImport.cs`. Запись импорта откатывалась
  при сравнении ключей справочника, если правила сравнения пилотной базы
  отличались от `tempdb`. Временный ключ теперь наследует правила сравнения
  выбранной базы через `COLLATE DATABASE_DEFAULT`. Первый отказ подтверждён
  на локальном SQLEXPRESS, ревизия и числа строк после него не изменились.
- `src/GmcSmeta.App/ExcelImportPreviewWindow.cs`. В колонке и отчёте СМР
  выводилась только общая сумма из итоговой строки. Для формы с отдельными
  расценками теперь показывается сумма работ по позициям, как при сохранении.
  На синтетическом ДС предпросмотр показывает 61 ₽ вместо 0 ₽.
- `src/GmcSmeta.Core/Domain/ExcelImportParser.cs` и
  `tests/GmcSmeta.Core.Tests/ExcelImportParserTests.cs`. При успешном
  распознавании Revit в отчёт попадало сообщение о шапке ценовой таблицы
  из предыдущей попытки разбора листа. Теперь успешное распознавание
  завершает обработку листа. Добавлена проверка отсутствия ложного сообщения.
- Release собрался без ошибок, прошли 1343 автотеста и 8 офлайн-проверок WPF.
  На чистой синтетической SQL v28 ценовое КП, ДС и Revit прошли запись и
  повторное открытие. Три дубля и строка с отрицательным количеством отклонены
  без частичной записи и смены ревизии. Результаты внесены в
  `docs/MASTER_TODO.md`, `docs/PYTHON_0664_TO_0679_PARITY.md` и `CURRENT_TASK.md`.
  Локальная сборка 1.0.0 на базе `9680a6c`, номер выпуска не менялся.
  Рабочие базы не открывались, релиз не публиковался.

## 25.11.2026 — v0.1.5, MIG-REL-01, не опубликовано

- `src/GmcSmeta.Cli/SqlLive.cs`. Раньше CLI мог продолжить проверку после отрицательного результата проверки базы и пропустить скидку и ручную разбивку КС при отсутствии подходящих актов. Теперь неподходящая база отклоняется до подключения, а скидка и JSON разбивки записываются и перечитываются на временном акте подходящего договора. Прогон на выделенной v31 прошёл вместе с Undo/Redo.
- `src/GmcSmeta.Core/Db/SqlServerStages.cs`. SQL отклонял копирование раздела этапа из-за зарезервированного имени `order`. После экранирования запись количества и остаток проверены на 1058 строках. Удаление заблокировано проверкой восстановления корзины.
- `tests/GmcSmeta.ContractExport.Checks/Program.cs` и `GoldenChecks.cs`. Добавлен импорт System.IO для сборки отдельного проекта. Проверка OOXML учитывает, что ведомость выдачи содержит готовые количества и не требует формул. Для форм КП проверка формул сохраняется. Оба экспортных прогона завершились успешно. Извлечение части PDF-текста пропущено без pdftotext.
- `src/GmcSmeta.Core/GmcSmeta.Core.csproj`. Транзитивный Pkcs 9.0.11 заменён прямым указанием версии 10.0.13 с исправлениями CVE-2026-70162 и CVE-2026-84008. Повторная сборка не выдала соответствующих предупреждений NuGet.
- `CURRENT_TASK.md`, `docs/MASTER_TODO.md`, `docs/SQL_MIGRATION_RELEASE_TODO.md`, `docs/PYTHON_0664_TO_0679_PARITY.md`. Записаны результаты миграции снимка, сборки, 1256 тестов, сверки с Python и оставшиеся проверки.

## 25.11.2026 — локальный запуск v0.1.5 на настольной копии
Настольный «ГМЦ-Смета С.exe» теперь запускает локальную сборку C# из 3eaa131 и передаёт настройку подключения только дочернему процессу. Раньше запуск показывал окно ручного подключения. Восстановленная из настольного base.db SQL-копия v31 получила разрешённое имя GmcSmetaPilot_Test_Schema31 на локальном SQLEXPRESS. Предыдущая тестовая БД сохранена как GmcSmetaPilot_Test_Schema31_PreDesktop1125. Старая версия EXE сохранена в LocalAppData/GmcSmetaDesktopTest. Проверен запуск с рабочего стола: открыто главное окно C#, SQL Server подтвердил два сеанса приложения в каталоге с 36 документами. Рабочая БД не использовалась. Исходники приложения и номер версии не менялись. Сборка установлена только локально, релиз не опубликован.

## 25.11.2026 — повторная проверка перед рабочим подключением
C# v0.1.5, main b277c6e. Release: 0 ошибок, 49 предупреждений. Пройдены 1256 тестов. На настольной SQL-копии GmcSmetaPilot_Test_Schema31 проверены чтение 36 документов, скидки договора и КС, сохранение разбивки, жизненный цикл КС-2 и Undo/Redo. Производственный переход остаётся заблокирован открытой проблемой удаления этапов с восстановлением из корзины и незавершённой двухклиентской приёмкой. Рабочая БД не открывалась. Код не менялся, релиз не опубликован.

## 25.11.2026 — этапы, два клиента, КС ДНС и карточки, v0.1.5
- Этапы. Сохранение в корзину и восстановление открытого этапа разрешены через выделенный маршрут. Внутри SERIALIZABLE проверяются исходное КП, номер этапа, принадлежность разделов и позиций, внешние ссылки и доступные объёмы, затем пересчитывается остаток. Записи с защищённой историей по-прежнему блокируются, перенос этапа к другому объекту запрещён. Раньше общий guard отклонял все этапы. Файлы SqlServerStages.cs, SqlServerTrash.cs, SqlServerTrashRestore.cs, TrashRestoreSafety.cs. На настольной SQL v31 прошли создание, изменение количества, удаление и восстановление этапа с новым ID и проверкой остатка на таблице из 1058 строк.
- Два SQL-клиента. На локальной v31 два независимых соединения одновременно попытались сохранить разные скидки с одной ревизии. Одна запись прошла, другая получила конфликт. После обновления второй клиент записал исходную скидку. Аналогично проверены конфликт и повтор после обновления при редактировании объёма этапа. Это проверка путей ядра. Визуальная двухоконная приёмка остаётся открыта.
- КС ДНС. На настольной копии Python aa6b34d и C# различались на 6–17 коп. в 5 из 18 актов ДНС. Убрано раннее округление SQL-количеств и цен до шести знаков, для round_rows добавлено округление произведения до девяти знаков перед округлением до копейки. Файлы SqlServerActs.cs, KsFinancialPolicy.cs, KsActMoneyGoldenTests.cs. Повторная сверка оплачиваемых итогов прошла по всем 36 актам, включая 18 ДНС, при допуске менее половины копейки. Накопительные КС-3 и внешний вид экспорта в этом прогоне не сверялись.
- Карточки. Раньше каждый объект запускал финансовый расчёт по всей базе. Теперь Workspace.cs читает финансовые данные только для показанных документов. MainWindow.xaml.cs повторно использует загруженные карточки той же ревизии с проверкой метаданных и повторным чтением ревизии. На 9 карточках ЖК «Анна корпус 1» в пяти сравнениях финансовый запрос занял 132–935 мс по всей базе и 86–133 мс по документам объекта, результаты совпали. Это замер этапа расчёта, а не полного открытия окна.
- Release собрался без ошибок, 1257 тестов прошли. Версия v0.1.5, подготовлена локальная тестовая сборка. Публичный релиз и подключение к рабочей базе не выполнялись.

## 25.11.2026 — рабочий запуск C# на DIMA, v0.1.5
По явному указанию владельца создан согласованный SQLite-снимок рабочего base.db через Backup API в режиме чтения. Пользователь подтвердил закрытие всех клиентов Python. После подтверждения ревизия исходника совпала с ревизией снимка. Исходный сетевой файл не изменялся. Отдельный base БЭКАП.db проверен на целостность и сохранён отдельно.
Снимок уже имел схему 31. Импорт в GmcSmetaPilot_Test_Current1125 сверил 26 таблиц и 57 992 строки. С помощью расчётов Python совпали итоги 36 документов, 38 актов и одной группы этапов. Подтверждены 25 активных доверенных внешних ключей. DBCC CHECKDB прошёл. До переключения сделан BACKUP COPY_ONLY CHECKSUM и RESTORE VERIFYONLY WITH CHECKSUM, файл E:/sql/MSSQL14.SQLEXPRESS/MSSQL/DATA/GmcSmeta_Cutover_20261125_before_first_CSharp_write.bak. Уже проверенный каталог переименован в GmcSmetaPilot_Cutover_20261125.
Раньше C# отклонял все рабочие Cutover-каталоги. SqlSchemaCompatibility.cs и SqlServerDatabase.cs добавляют узкое исключение только для нового каталога через .\SQLEXPRESS. Open и OpenAsync подтверждают фактический DIMA\SQLEXPRESS и Shared memory, затем проверяют схему 31, required columns и READ_WRITE. Другие Cutover и сетевые адреса остаются заблокированы. SqlSchemaCompatibilityTests.cs проверяет границы допуска. Удалённые ПК не переключены: при проверке TLS на TCP сертификат сервера не доверен.
На DIMA «ГМЦ-Смета С.exe» открывает рабочую SQL-базу напрямую. Отдельный «ГМЦ-Смета C# (тест).exe» открывает прежнюю копию. Проверены фактический SQL-сеанс процесса и главное окно, штатное чтение 36 документов без ошибок и расхождений. Тестовые записи в рабочие документы не выполнялись. Release собрался без ошибок, 1258 тестов прошли. Локально установлено, публичный релиз не опубликован. Для новых изменений на DIMA использовать рабочий C#; старый SQLite сохранён как источник до перехода.

## 25.11.2026 — сборка v0.1.6 и развёртывание на других ПК, PARTIAL
Используется публичный GitHub Releases. Отдельное вложение GMC-Smeta-CSharp-Start.exe устанавливается локально и создаёт рабочий ярлык, переиспользует существующие SHA-256, версионную установку и фоновую проверку. Файлы OfficeLauncher.cs, Program.cs, AppPaths.cs, AppInstaller.cs, csharp-release.yml. Пароли и токены для рабочего запуска не используются.
SqlSchemaCompatibility.cs, SqlServerDatabase.cs и тесты допускают точный TCP-адрес рабочего каталога только при Windows-аутентификации и проверяемом TLS, без отмены проверки сертификата и замены имени/закреплённого сертификата в строке. Проверяются фактический DIMA/SQLEXPRESS, TCP и схема 31; локальное подключение остаётся Shared memory. Остаток: на сервере нужен SQL-сертификат, доверенный клиентами, и подтверждённые Windows-учётные записи. DIMA в рабочей группе. Сетевой TLS сейчас завершается ошибкой недоверия. Рабочая БД для проверки сборки не менялась. Публикация v0.1.6 запрошена через workflow, результат проверяется отдельно.

### Результат публикации v0.1.6 — 25.11.2026
Опубликовано в публичных GitHub Releases локальным скриптом с DIMA. GitHub Actions для выпуска не использовались. В tools/publish-release.ps1 добавлено рабочее вложение и загрузка файла через Invoke-WebRequest с заголовком внутри процесса. В Test-ReleaseSchema.ps1 исправлена интерполяция PowerShell перед двоеточием. Контроль схемы 28 по умолчанию прошёл и рабочая схема 31 не менялась. Выпуск собран из 992a9a3. Локально успешно прошли 1258 тестов и сборка лаунчера. Выпущены оба ZIP и два EXE с контрольными суммами.
В общей папке dist размещён «Установить ГМЦ-Смету C#.url», который ведёт на официальный latest/download/GMC-Smeta-CSharp-Start.exe. На DIMA проверены установка из публичного GitHub без токена, рабочий ярлык, запуск установленной 0.1.6, реальный SQL-сеанс C# и завершение фонового запроса GitHub отдельным процессом. На других ПК запуск ещё не проверен. Для сетевого этапа нужны доверенный сертификат на DIMA и доступ под Windows-учёткой сотрудника, работающая ранее SQLite-установка не переключалась. Сетевой SQL-сертификат на текущем сеансе не установлен, сервер не перезапускался.

### 25.11.2026 — TLS и доступ из офисной сети, v1.0.0
На DIMA установлен самоподписанный сертификат SQL Server с SAN DIMA и 192.168.1.46. Ключ неэкспортируемый, служба SQLEXPRESS получила чтение ключа. Перед коротким перезапуском проверено отсутствие пользовательских сеансов, кроме служебной телеметрии. SQL error log подтвердил загрузку сертификата. Публичный сертификат сохранён локально как DIMA-SQL-Office.cer. SHA-256 2F85A2F52A19A3D0409ECBEA269757992157A442AB76143F2DF1CA8D54295557. На DIMA он добавлен в доверенные сертификаты компьютера. В Windows Firewall добавлено правило входящего TCP 1433 для Ethernet, локального адреса 192.168.1.46 и источников 192.168.1.0/24. Другие существующие правила не изменялись.
ODBC подтвердил TCP и шифрование с проверкой сертификата. C# ранее завершал начальное согласование по тайм-ауту 5 секунд. В SqlServerDatabase.cs тайм-аут точного офисного TCP-профиля увеличен до 20 секунд. С контрольной проверкой сертификата C# прочитал 36 рабочих документов без ошибок и расхождений. Записи в рабочие документы не делались. Новый выпуск готовится напрямую из main без GitHub Actions. На других ПК ещё нужны доверие публичному сертификату и проверка Windows-доступа с учёткой сотрудника.

### Результат выпуска v1.0.0 — 25.11.2026
Сборка v0.1.7 остановлена до публикации по решению владельца. v1.0.0 собрана из a5a6cc6 и опубликована напрямую в GitHub Releases без GitHub Actions. Сборка Release прошла без ошибок, 1253 офлайн-теста прошли (5 сверок с локальным db/base.db исключены обычным фильтром выпуска). Все 7 вложений подтверждены. Проверено обновление установленной сборки и лаунчера с 0.1.6 до 1.0.0 на DIMA. Сетевые Open и OpenAsync проверены с обязательной валидацией TLS; SQL сообщил encrypt_option TRUE. Рабочие документы не менялись. Общая ссылка установки latest не менялась. Подключение с компьютера сотрудника остаётся непроверенным.

## 25.11.2026 — проверка копеечного паритета Python/C#, исправление после v1.0.0, не опубликовано
Сверка Python aa6b34dcf0314df93086a297f01d549ff58cf705 и C# на согласованном SQLite-снимке v31 от 25.11.2026 15:40 и его отдельном SQL-импорте GmcSmetaPilot_Test_ParityCurrent1125. Импорт проверил 26 таблиц, 57 992 строки и 25 внешних ключей. Рабочая база не открывалась. Изменения после снимка вне прогона.
- До правки суммы материалов, СМР, НДС, транспорта, ПНР и итогов 36 документов, а также 38 КС-2, включая 20 ДНС, уже совпадали до копейки. В четырёх одиночных КС-3 накопительные суммы расходились на копейку. В некоторых групповых КС-3 по пустому номеру договора C# выделял документы по отдельности, Python объединял их внутри объекта.
- SqlServerActs.cs и KsGroupReport.cs теперь используют расчёт одиночной КС-3 от суммарной оплаты с выделением НДС после сложения, как Python ks3_figures. Промежуточные суммы предыдущих актов также выделяют НДС из оплаты. Правило импортированного начального остатка сохраняется. SqlServerKsContractScope.cs теперь совпадает с Python по объединению основного договора и ДС внутри объекта при пустом номере, не объединяет разные объекты.
- После правок совпали 36 документов, 38 КС-2 и 38 одиночных КС-3 с предыдущими суммами. Совпали 55 групповых расчётов КС-3 по 13 исходным документам, состав групп, суммы периода, накопительный итог года и с начала работ. Совпали количество и остаток по 1058 строкам таблицы этапов.
- Добавлен тест накопительного округления и обновлены ожидаемые значения для одиночной КС-3 и пустого номера договора (Ks3FullTotalsTests.cs, KsContractScopeTests.cs, KsGroupReportTests.cs). Release собрался без ошибок, 1259 тестов прошли, экспортные проверки XLSX/PDF, включая ДНС и Р4, прошли на синтетике. Сверка визуального оформления реальных файлов Python/C# в этот прогон не входила.
- Текущая опубликованная версия v1.0.0. Исправление готово в main, сборка для автообновления в этом прогоне не публиковалась.

## 25.11.2026 — номер сборки в заголовке, подготовка v1.0.1
До изменения окно при старте показывало устаревший номер Python 0.66.4, а после подключения теряло номер версии. В MainWindow.xaml и MainWindow.xaml.cs заголовок при запуске и после подключения показывает версию текущей сборки C# без суффикса коммита. Режим КС только для чтения сохраняет своё предупреждение. Локальная Release-сборка с параметром Version=1.0.0 запущена на тестовом SQL Server, подтверждён заголовок «ГМЦ-Смета v1.0.0 — C# · SQL Server». Рабочая БД при проверке не использовалась. По последнему указанию владельца v1.0.1 включает эту правку и сверенные с Python исправления КС-3. Публичный выпуск выполняется локальным скриптом.

### Результат выпуска v1.0.1 — 25.11.2026
Выпуск из 806018e опубликован напрямую в GitHub Releases без Actions и назначен latest. Проверены все семь вложений, сборка без ошибок и 1254 офлайн-теста. Обновление рабочего лаунчера и приложения на DIMA с v1.0.0 до v1.0.1 прошло. Установленная сборка на тестовой БД показала заголовок «ГМЦ-Смета v1.0.1 — C# · SQL Server». Копеечные проверки и исправления КС-3 из 1f94d95 входят в этот релиз. Рабочая база при проверках не использовалась, миграция не требовалась.

## 26.11.2026 — OFFICE-UPDATE-01, фоновое обновление с рабочего стола

**Причина и поведение.** Особый настольный DesktopCutoverLauncher1125.exe запускал фиксированный app-cutover-1125 и обходил GitHub Releases. Ярлык «ГМЦ-Смета С» теперь ведёт без дополнительных параметров на офисный GMC-Smeta-CSharp-Start.exe. Установленная версия стартует сразу. Офисный лаунчер в фоне проверяет выпуск, показывает WPF-плашку с версией, фирменным ICO и ходом скачивания, проверяет SHA-256, распаковывает пакет и атомарно переключает installed.txt для следующего запуска. Ошибка уже начавшейся фоновой загрузки показывает краткий статус. Диагностические команды сохраняют консольный вывод.

**Файлы.** Program.cs, ConsoleUi.cs, GitHubReleases.cs, AppInstaller.cs, GmcSmeta.Launcher.csproj, UpdateWindow.xaml и .xaml.cs в tools/launcher/GmcSmeta.Launcher, README лаунчера, MASTER_TODO и CURRENT_TASK. Источник фирменной иконки тот же src/GmcSmeta.App/Assets/app.ico, уже используемый приложением как ApplicationIcon. Плашка — отдельный интерфейс C#-лаунчера. Новые пиктограммы не добавлялись.

**Проверки.** Release собрался, 1330 офлайн-тестов прошли. Изолированный прогон на Windows стартовал синтетический EXE версии 1.0.1 и затем загрузил, проверил и подготовил настоящий публичный пакет 1.0.2 в отдельной папке, рабочий EXE из пакета не запускался. Проверены отрисовка окна при 96 DPI, фирменный ICO в собранном EXE, цель и аргументы ярлыка, вывод --check. SHA-256 установленного лаунчера 0517C1FD08C7AD8D9E6FB8FFB49C849E490B865DAE5A11D2457DA01C7E0C09EB. Хеш рабочего installed.txt совпал до и после настройки, приложение осталось 1.0.1 (fx). Рабочая БД не открывалась. Проверка на других DPI и рабочих станциях не проводилась.

**Версия и публикация.** Номер локальной сборки лаунчера 1.0.2 соответствует уже опубликованному тегу и позволяет не заменять исправленный лаунчер прежним вложением того же выпуска. Изменённый лаунчер и ярлык установлены только на DIMA. Резерв обоих прежних EXE находится в LocalAppData/GmcSmetaDesktopTest/launcher-backup-20261126-1e6e7432. Публичные файлы и приложение не переустанавливались. Следующий публичный выпуск должен включать эту исходную правку.

## 26.11.2026 — плашка автообновления и подготовка офисного доступа к SQL

**Плашка.** Обычная рамка Windows окружала карточку, логотип масштабировался
из ICO. В UpdateWindow.xaml и .xaml.cs окно стало прозрачным по краям, с одной
скруглённой карточкой, тенью и кнопкой скрытия. Для логотипа используется
неизменённый оригинал Python smeta/assets/app.png 256×256 из актуальных локальных
исходников bc2a835. Геометрия кнопки совпадает с _P["x"] в smeta/ui/theme.py.
GmcSmeta.Launcher.csproj включает PNG как ресурс. Закрытие карточки не отменяет
загрузку. Проверены отсутствие нативного заголовка, прозрачность углов,
исходный размер PNG, отрисовка при 96/144 DPI и кнопка скрытия.
Release собрался с 88 предупреждениями и без ошибок. Все 1330 офлайн-тестов прошли.
Локально заменён только лаунчер 1.0.2 на DIMA, предыдущая копия в
LocalAppData/GmcSmetaDesktopTest/launcher-card-backup-20261126. Установленный
C# 1.0.2 и хеш installed.txt совпали до и после. Публичный выпуск не изменён.

**SQL.** Сервер уже слушает TCP с доверенным на DIMA сертификатом. Проверка
SQL только в master подтвердила транспорт TCP, NTLM и encrypt_option TRUE.
Python и C# используют разные рабочие каталоги одного экземпляра. Добавлен
tools/sql-migrations/Test-OfficeSqlConnection.ps1, его копия и открытый
сертификат размещены в общей папке. Сверены SHA-256, на DIMA прошёл запрос
с проверкой TLS. Подменённый сертификат отклонён. Результат с двух рабочих ПК
ещё нужен. Рабочие каталоги и права не изменялись. См. SQL_MIGRATION_RELEASE_TODO.md
и OFFICE-SQL-01.

## 26.11.2026 — SQL-проверка для сотрудников без PowerShell

Раньше клиентская проверка запускалась командой PowerShell. Добавили
tools/sql-migrations/OfficeSqlCheck.cs и вспомогательный «Проверить SQL.exe»
в общей папке. EXE запускается двойным щелчком, проверяет файл сертификата и
при необходимости предлагает импорт для текущего пользователя. Запрос к master
проводится с Windows-аутентификацией и проверкой TLS, окно показывает результат.
Сборка WinForms AnyCPU прошла. На DIMA подтверждён вход в master, подменённый
сертификат отклонён. Хеш EXE в общей папке совпал с локальным. Входы и импорт на
ПК сотрудников не проверены. Релиз приложения не собирался и не публиковался,
код и версия основной программы, рабочие базы и SQL-права не менялись.

## 26.11.2026 — первая ревизия TODO порта, КП и КС

В PYTHON_0664_TO_0679_PARITY.md убраны пять выполненных записей о скидках,
разбивке и сравнении расчётов. Проверка разбивки больше не описана как
отсутствующая реализация. Результаты в KS_EXPORT_PARITY.md, оставшиеся
критерии в активном списке, MASTER_TODO и CURRENT_TASK. Код и версия не
изменились. Выполнены 12 тестов локального Python bc2a835, прямое сравнение
48 денежных величин, 25 xUnit и 21 golden-сценарий КС, синтетические XLSX/PDF
КП и чтение текста PDF. Парные Excel/PDF на тестовых договорах и SQL Pilot
остаются открыты. Выпуск не собирался и не публиковался. Рабочую базу не открывали.

## 26.11.2026 — рабочий порядок Git

В AGENTS.md записано указание владельца сразу отправлять готовые коммиты в origin/main без force push. Изменена документация. Сборка и выпуск приложения для этого правила не требуются.

## 26.11.2026 — импорт приложений с работами, сверка КП, ДС и Revit

C# принимал подписи групп позиций за разделы при пустой строке или строчном
начале следующей позиции. Дата из шапки пропадала при написании «2026г».
ExcelImportParser.cs теперь при распознавании подписи ищет следующую строку
позиции в пределах трёх строк и учитывает общий первый термин. Дата читается
рядом с буквенным окончанием. Добавлен сценарий в ExcelImportParserTests.cs.

Проверены 11 книг, 7 Python-тестов, четыре WPF-предпросмотра и 1331
офлайн-тест C#. На реальном приложении число разделов 183 → 123, дата
совпала с Python, 426 строк сохранились. В ДС совпали 32 строки и итог,
в Revit — 39 систем и 276 позиций. В MASTER_TODO и чек-листе переноса
снята завершённая сверка Revit, оставлена приёмка сохранения на изолированной SQL.
Версия приложения 1.0.2, новый релиз не опубликован. Рабочая база не открывалась.

## 26.11.2026 — удалено окно ручного подключения к тестовому SQL

Раньше при запуске без GMC_SMETA_SQL_CONNECTION открывалась форма с сервером,
базой, логином и профилями. По запросу владельца убраны SqlConnectionDialog.xaml
и его обработчики, а в App.xaml.cs добавлена короткая подсказка открыть программу
с рабочего ярлыка. При наличии строки подключения приложение использует прежний
маршрут. Файлы старых профилей на диске сохранены. Ограничения SQL Pilot, TLS
и штатный лаунчер не менялись.

На изолированном рабочем столе Windows проверено, что форма не появляется,
подсказка закрывается и приложение завершается до подключения к SQL с кодом 1.
Release и 1331 офлайн-тест прошли. Обновлены REMOTE_SQL_SETUP, MASTER_TODO,
PERFORMANCE_TODO, UI_VISUAL_TODO и CURRENT_TASK. Версия 1.0.2, в опубликованном
релизе изменение пока отсутствует. Рабочая база не открывалась.

## 26.11.2026 — исправлены и приняты формулы объёма КС-2

Ссылочные формулы раньше отклоняли //, а некоторые вложенные деления на ноль
могли превращаться в нулевой объём. ActQuantityFormulas.cs теперь вычисляет
целую часть по правилам Python и отклоняет деление на ноль до дальнейшего
расчёта. ActQuantityFormulaTests.cs расширен на 7 случаев. Прямое сравнение
с Python прошло по 24 случаям. Release собрался, 1338 офлайн-тестов прошли.
На изолированной SQL v28 с 2505 позициями приняты записывающие маршруты,
пакетный пересчёт, откат, Undo/Redo и конфликт двух соединений. В WPF приняты
ввод, подсветка, отмена, сохранение и повторный показ. Задача снята с
MASTER_TODO. Версия 1.0.2, релиз не опубликован. Рабочая база не открывалась.

23.12.2026 · R44.22 №02 частично. Ctrl+Shift+V через EstimateView.ExcelReplace.cs при равной длине отклонял второй уровень. В SqlEstimateIdentityCommand.ExcelReplace.cs проверяем всех потомков и исключаем из запрета только подтверждённые ID. Сами потомки не переписываются. Release Core и ScopedExcelReplaceTests.cs 6/6, без живой SQL-приёмки. Версия прежняя, без выпуска. SqlEstimateIdentityCommand.cs и .Sql.cs: для отсутствующего ключа при равной длине ResolveCellCatalog(owned:true) получает ID в транзакции. ReverseExcelCatalog сверяет квитанцию для отмены и повтора. Справочник сохраняется. Проверка SQL заблокирована ошибкой SSL SQL Express и отказом создания изолированного LocalDB.

23.12.2026 · R44.22, смежная правка. В src/GmcSmeta.Core/Db/SqlServerUndo.cs InsertRows принимал только boxed long для parent_id. RestoreOrder через SqlInteger.RequireInt64 ставит родителей перед потомками, проверяет дерево до записи. SET IDENTITY_INSERT OFF выполняется в finally, при ошибке отключения соединение исключается из повторного использования через ClearPool. Без изменения прав. Core Release, SqlRestoreOrderTests и ScopedExcelReplaceTests 8/8. SQL Express недоступен (SSPI). Замена разного числа строк S-01 ещё не подключена. Версия прежняя, без публикации релиза.

23.12.2026 · R44.22. В SqlEstimateIdentityCommand.ExcelReplace.cs Ctrl+Shift+V при равной длине раньше отклонял любую закупку, движение, строку выдачи или акта у комплектующей. Теперь сверяются значения и состав связей без их перезаписи, чужие и защищённые документы отклоняются. ScopedExcelReplaceTests.cs и SqlRestoreOrderTests, Release Core 12/12, без живой SQL-приёмки. Версия прежняя, без релиза.

23.12.2026 · R44.22, прежний №02. EstimateView.ExcelReplace.cs больше не требует равного числа строк. В SqlEstimateIdentityCommand.cs, .Sql.cs и .Resize.cs подключена одна транзакция с локальным снимком, квитанцией, отменой и повтором. Переиспользованы SqlServerPaste.DeleteReplaced и InsertCopiedRootsInScopedTransaction, проверка каталога SqlRootPositionInsertCommand.ExcelClipboard.cs, точная запись порядка SqlServerPositions.cs и восстановление ID SqlServerUndo.cs. При нарушении связей замена отклоняется. Версия прежняя, без выпуска. WPF Release 0 ошибок, 122 предупреждения. ScopedExcelReplaceTests и SqlRestoreOrderTests 16/16. Изолированная Windows/SQL-приёмка №886 открыта. В S1_START прежний №01 сохранён, №02 передан в приёмку, №03–21 стали №02–20.

24.12.2026 · S-01 №07/R41. В AgreementCardView.PaintSignerEditors добавлен ранее отсутствовавший лимит ввода ФИО, должности и организации заказчика из Basis.Get(field). KsRequisitesWindow.PublishOwned использует тот же CustomerSignerEditor.ApplyLimit (KsRequisitesWindow.Scoped.cs). Проверено 13/13 тестов, WPF TextBox 255/2000/сброс 0, Debug без ошибок. Версия прежняя, без выпуска. Связанные формы и смена компании остаются открыты.

24.12.2026 · S-01 №07. Раньше в защищённом режиме подрядчик и форма связанных документов были недоступны. AgreementCardView и SqlAgreementCompanyCommand используют очередь карточки, справочник SqlServerAgreements.Companies, квитанцию и отмену четырёх реквизитов. EstimateView.ScopedContractHeader и SqlServerWorkspace.ContractHeaderCommand используют общую проверку комплекта с карточкой. SqlWriteExecutor, SqlWritePreparation и SqlWriteProtocolAdmission подключают отдельный допуск. SqlRuntimeInstaller и SqlSchema32AgreementSubjectChecks используют общую подготовку индексов. Добавлены сценарии SqlContractHeaderCommandTests. Только статическая сверка, без сборки и запуска по просьбе владельца. Версия прежняя, релиз и изменения БД не выполнялись.
