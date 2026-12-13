# BUG-F61: журнал промежуточных шагов

Обновлять перед экспериментом и после проверки. Все пути относительно лаборатории. Не повторять завершённые проверки без изменения кода, ошибки или нового вопроса. HANDOFF_STATE.json показывает активный запуск; этот журнал объясняет зачем он нужен.

## Постоянные ограничения

Только C:\Users\user\Documents\GMC-F61-Lab. Git/релиз/замена установленного клиента отдельно. Hosts не менять, базы не удалять. Живые проверки только Run-RetainedF61.ps1 с сохраняемым fixture GmcSmetaPilot_E2E_2b7822cc95f6. LAB_CONSTRAINTS.json имеет приоритет над старыми cleanup-инструкциями. SQL .13:14333, строгий TLS; пароль не выводить. Память сервера ранее нагружал владелец, текущая нагрузка без телеметрии неизвестна. Не создавать новую нагрузку памяти.

## Уже установлено — сначала читать результаты

| Шаг | Что сделано | Вывод / где доказательства |
|---|---|---|
| 1 | Убран debounce обязательного readback | Частичный выигрыш сохранён; Results/GLM/Step1 |
| 3 | Независимый readback и локальный Undo | Поведение проверено; Results/GLM/Step3 |
| 4a | Повторное использование точного SQL-image в writer | Принят в лабораторную основу; Results/GLM/Step4 |
| 5 | Объединение revision/scope SQL | Хвост хуже, не принят; Results/GLM/Step5 |
| 6A/B | Раннее чтение SQL при старте | B ускоряет workspace, общий хвост не решён; отдельно сохранён, Results/GLM/Step6 |
| 7 | Полный первый путь до Материалов | Нет нового product code; Results/GLM/Step7 |
| 8 | DTO Материалов из актуального опубликованного SQL-baseline | Этап −19%, полный путь −7% на4 процессах/вариант; 269 targeted +live parity PASS; текущая основа Step4+Step8 |
| 9 | Generated JSON metadata UI-настроек | Локальный cold load75→61мс; общий WPF-выигрыш не подтверждён, кандидат отдельно; Source/GLM восстановлена к Step8 |
| 9: диагностика | Visual tree и cumulative client GC |14/2502 визуальных строк: виртуализация работает. Выделения≈62МБ за открытие; сумма GC134–225мс. Это не working set, не одна пауза и не память SQL-ПК |

## Step10 — завершён, 13.12.2026

Гипотеза: какая доля длинных UI-интервалов совпадает с GC клиента; что остаётся при повторном открытии в том же процессе. Не считать весь interval GC-паузой. До изменения финансового кода нужны измерения.

План одного блока:
1. В отдельном диагностическом режиме Probe добавить cumulative GC deltas к каждому16мс dispatcher pulse и интервалы по этапам. Не вызывать GC.Collect/UpdateLayout.
2. Открыть тот же документ повторно через обычную навигацию в одном WPF-процессе, отдельно проверить ссылку на cached view и фактическую готовность Материалов. Данные не редактировать.
3. Сохранить сырой JSON/снимки/логи и сводку. Профилированные/диагностические цифры не смешивать с предыдущими ABBA speed comparisons.
4. Сделать вывод и следующий конкретный шаг; product source остаётся Step4+Step8, пока нет обоснованного улучшения.

Уточнение владельца: не зацикливаться на большой паузе, оптимизировать критические участки в целом. Подробный pulse/GC и warm-reopen режим пока **не реализован и не запускался**, отложен; это не блокер общей оптимизации.

Выбранный следующий вопрос после обзора: тестовый driver принудительно задаёт Pooling=False; BuildGuardedConnectionString приложения этот параметр не меняет. В прошлых профилях transport нескольких последовательных Open занимает заметное время. До новых product-изменений нужен ABBA–ABBA одной неизменной сборки Step8 с явными Disabled/Enabled, чтобы отделить стоимость режима стенда от продукта. Master/ownership/snapshot остаются unpooled, меняется только клиентская строка; TLS/guard/revision остаются прежними. Default старого режима пока не менять, данные старых сравнений не переписывать.

Завершено:8/8 PASS; full-path median4052→3922мс (−3,2%), Materials1046→857мс. Product code не менялся; это режим стенда, не source-ускорение. Результаты Results/GLM/Step10/RESULT.md. Старые сравнения не переписывать, следующий блок обоих вариантов в явном Enabled. Step9 ABBA и269 тестов Step8 не повторялись.

## Step11 — завершён: интеграция двух полезных участков

Начато: совместить сохранённый Step6b (раннее workspace-чтение с владением lease/cancellation/yield) и принятый Step8 (DTO Материалов из baseline). До этого они проверялись отдельно, **эта комбинация ранее не измерялась**. Три production-файла Step6b и3 целевых тестовых файла переносятся поверх Step8 без пересечения с Materials-кодом. Проверить затронутые lease/lifecycle/cancellation/Materials guards и реальный Startup lifecycle; затем ABBA одной политики Pooling=Enabled, по4 процесса Step8/combined. Это один связанный шаг сокращения полного пути, не новая механика writer/Undo.

Промежуточный checkpoint: GlmStep11 собран,87/87 адресных тестов PASS (`Results/GLM/Step11/targeted-tests.log`). Реальный StartupProbe PASS, в том числе Close immediately/completed/failed/during initialize, отменённый результат не опубликован и соединение освобождено (`lifecycle.log`). Сбалансированный FirstMaterials блок ещё идёт; **не повторять сборку,87 тестов или lifecycle без изменений/ошибки**. Общего вывода о скорости пока нет.

Итог Step11:8/8 FirstMaterials PASS, Startup lifecycle PASS, live DTO parity PASS. Full-path median4300→3578мс (−16,8%), workspace-ready1795→1195мс (−33,4%), но max UI-gap1145→1229мс. Сохранён текущий лабораторный кандидат Source/GLM=Step4+6b+8; Step8 остаётся контрольным пакетом. Writer/Undo не менялись; двухклиентная регрессия этой комбинации ещё нужна. Полный отчёт Results/GLM/Step11/RESULT.md, патчи и cumulative сохранены. Hosts/базы не чистили. Стенд READY, активных проверок нет.

Следующая работа: Сводная/Итоги — измерить фактические SQL read sets и подготовку/публикацию, искать повторную обработку вместо уже существующих batch/cache. По подтверждённому узкому месту делать следующий небольшой шаг. Не повторять Step9/10/11 блоки без причины; GC остаётся инструментом, не единственным приоритетом.

## Step12 — завершён: повторное чтение baseline в Итогах

Обзор: Materials/Summary уже вызывают CapturePublishedCostBaseline, но LoadCostTotalsAsync всегда повторяет ReadCellWriteBaseline после финансового чтения. Финансовая проекция/SQL batch остаются прежними. Выбран маленький шаг: capture тем же общим settled/published/revision guard до начала загрузки Итогов, затем publishedBaseline ?? SQL read. Два SQL revision fences и token/version/Close/ConfirmCostTabRevision оставить. Это новая комбинация использования механизма для Итогов, не повтор Step8 DTO-проекции.

Сначала расширить read-only Probe для первого открытия Итогов и подтвердить базовый путь на Step11, затем production-правка и targeted checks, ABBA Step11/12 с Pooling=Enabled. Проверять одинаковую финансовую проекцию, canonical/context hash baseline, неизменность SQL-снимка и снижение команды на1. Попутно найдена недостижимая reuse-проверка TotalsSnapshotReady при загрузке Summary (требует visible totals); записана как отдельная следующая возможность, **не менять в этом блоке**.

Checkpoint12A: новый FirstTotals probe собран и прошёл на Step11 (`Results/RetainedTests/20261212T142922Z-Builds-Probe-GlmStep11-app-FirstTotals`):8 строк/5колонок,9 команд totals phase, baseline не переиспользован, но его canonical/context совпали с родителем. После этого внесены2 строки production-интеграции и2 source guard tests, GlmStep12 собран.

Checkpoint12B: первый targeted запуск96/97 PASS. Единственная ошибка — в новом source-text тесте маска fence не учитывала существующий ConfigureAwait(false); production fence не менялся. Маску исправили, исходный лог сохранён targeted-attempt1.log. Повторяется только новый2-тестовый класс;95 остальных проверок не повторять без причины. Кандидат FirstTotals и итоговое сравнение ещё не подтверждены.

Checkpoint12C: исправленный класс2/2 PASS; кандидат FirstTotals PASS, same-reference baseline false→true, финансовые DTO/отображаемые строки/canonical/context hash совпали с предварительным Step11. Runtime fallback с искусственно снятой только UI-меткой опубликованной ревизии PASS: SQL baseline заново прочитан, canonical/context прежние, данные не менялись. ABBA блок идёт. Важно:2 legacy TotalsParityTests умеют молча return при отсутствии db/base.db/totals_python.json; эти fixtures здесь отсутствуют, поэтому не считать зелёный xUnit-статус доказательством Python financial parity. Остальные95 проверок, включая2 новых, прошли по фактическим assertions; live financial evidence сравнивает два варианта на синтетическом fixture.

Итог Step12:8/8 обычных FirstTotals PASS. Команд9→8 в каждом процессе; baseline ref false→true; все финансовые/display/canonical/context hashes и ревизии совпали. Totals-stage median595→469мс (−21,2%), full-path3641→3180мс (−12,7%, часть вариативность других этапов). Данные не менялись, fixture сохранён. Source/GLM оставлен текущим лабораторным кандидатом Step4+6b+8+12; Step11 контроль сохранён.95 содержательных targeted checks PASS (не97:2 legacy no-op без fixtures); missing-publication runtime fallback PASS. Patched source/test2файла, cumulative25файлов, хеши всех23 Step11-файлов прежние. Results/GLM/Step12/RESULT.md и INSTRUCTION.md. Стенд READY, активных тестов нет. Hosts/базы не чистили, Git/релиза не было.

Следующий конкретный вопрос: при переходе Итоги→Сводная cache guard TotalsSnapshotReady требует видимую вкладку totals и потому не позволяет reuse в summary. Сначала измерить этот переход/фактические запросы, затем отдельная модель скрытого опубликованного financial snapshot; settled/edit/revision/connection guards не ослаблять. Это ещё не реализовано и не измерено. Повторять Step12 ABBA/95 проверок/fallback без причины не нужно. Runtime Totals lifecycle и двухклиентная регрессия всего кандидата остаются открыты.

## Step13 — завершён: продолжение ввода и навигация при сохранении

Новый приоритет владельца: **Материалы и Сводная**, прокрутка работает, но следующая ячейка не редактируется до окончания сохранения. Убрать этот момент; позволить переходить между вкладками/сметами, оставляя принятое сохранение в фоне. Предупреждать о незавершённых/неподтверждённых правках при закрытии программы, не при обычной навигации. Screenshot 97ab6690 показывает точный диалог «В смете есть введённые, но неподтверждённые правки… Закрыть без копирования списка?».

Установлено по коду до правок:
- Обычные cell queues уже async; MaterialsCellReady допускает собственную очередь, SummarySnapshotReady допускает pending=1 при активном summary worker. Снимать все revision/conflict guards не требуется и опасно. Старый network test вызывает Queue* напрямую, не реальный DataGrid.BeginEdit/Commit, поэтому может не обнаруживать UI row-transaction проблему.
- Materials CellEditEnding не ждёт Task, Summary тоже сохраняет через очередь; Summary имеет FinishIdleRowEdit, Materials — пока нет аналогичного завершения idle row в CellEditEnding.
- ApplyEstimateMode откладывает смену вкладки до завершения worker через _costTabAfterSaveMode/_summaryAfterSaveMode. CheckContext cost queue требует видимый тот же mode и ActiveEstimateWriter; скрытый/отсоединённый worker сейчас нельзя просто оставить после удаления запрета.
- Cache уже pin-ит pending/draft views; Unloaded сохраняет mandatory readback при unsettled writes. Это переиспользовать, не создавать второй writer.
- Точный диалог screenshot найден только в SaveHost_Closing, подписка Window.Closing в EstimateView.QueueSave.cs. ShowPage напрямую меняет PageHost.Content, не вызывает этот handler. Поэтому переносить диалог вслепую нельзя: нужно выяснить реальный источник события/версии и проверить сценарий.

Следующие действия: отдельный воспроизводящий WPF-тест настоящего cell editing при удержанной очереди; затем безопасное продолжение writer при уходе из active page с сохранением исходного CAS/Undo/SQL identity и pinned state; проверка navigation+app-close. SQL fixture не удалять, hosts не менять, остальные оптимизации отложены. Product changes Step13 ещё не внесены.

Checkpoint13A: настоящий DataGrid.BeginEdit/CellEditEnding на Step12 при удержанном application gate: следующая ячейка уже принимается на Материалах5,9мс и Сводной5,2мс. Это simulated queue wait, не реальная SQL-транзакция; перед отправкой тестовая правка осознанно отклонена, recovery проверена, SQL snapshots неизменны. Уход из сметы сохраняет pending view в cache; app-close блокируется; переключение вкладки откладывается (TabSwitchDeferred=true). Логи materials-before.log/summary-before.log. Первый запуск теста ошибочно выбирал row при SelectionUnit=Cell; исправлен только тест, исходный лог сохранён. Основной ввод не переписывать как якобы сломанный.

Checkpoint13B: candidate GlmStep13 собран. Для принятых Materials/Summary queue entries добавлен точный owned cached-view context вместо зависимости от видимой страницы; SQL writers/CAS/Undo не менялись. Новая admission по-прежнему только active page. Materials/Summary tab change больше не откладывается; после окончания скрытого сохранения запускается чтение актуальной видимой вкладки. Totals delay оставлен прежним, вне запроса.202/202 целевых тестов PASS (`targeted-tests.log`).

Далее один реальный held-SQL-lock сценарий на каждой вкладке с2 UI cell commits, переключением вкладки/сметы, подтверждением SQL после ухода и2 Undo. Для этого отдельный сохраняемый write fixture (Manual/retained-write-fixture.json), не read-only эталон. Перед записью Dirty=true, только после точного восстановления snapshot Dirty=false; если не восстановлено — никакого автоповтора/удаления базы. Эти live проверки ещё не подтверждены.

Checkpoint13C: оба одиночных сценария с реальной SQL UPDLOCK/HOLDLOCK прошли на GlmStep13: Materials second input15,5мс, Summary68,8мс (единичные измерения, не статистический benchmark). На обеих: вкладка переключилась сразу, уход в другую смету разрешён, старая view pinned, обе правки подтвердились SQL после ухода;2 Undo вернули точный snapshot, ложного recovery/close warning нет. Write fixture GmcSmetaPilot_E2E_f94a34f71c97 сохранён, Dirty=false. Read-only fixture не меняли.

Новый прямой запрос: два независимых WPF-клиента на ноутбуке, один в первой смете, другой во второй. Подготовлен coordinator с отдельными desktop/process/profile, общим owned SQL-lock до принятия обоими2 cell edits, barriers, проверкой SQL и локальных Undo каждого. Отдельные раунды Materials и Summary. Перед запуском Dirty=true, после snapshot equality обоих документов Dirty=false; никакого удаления fixture. Эти2-процессные проверки ещё не подтверждены.

Checkpoint13D: первый TwoClientMaterials на GlmStep13 **не прошёл**. Оба независимых процесса записали свои значения в разные документы; A выполнил2 Undo и вернул snapshot, но тест остановился на closing guard, B дождался таймаута перед своим Undo. Старый guard сохранённой/позже устаревшей страницы оставался прикреплённым. Отдельно выявлена проблема самого теста: сигнал restored стоял после close-check и не давал B восстановиться при UI-ошибке A. Перенесён до close-check, добавлен журнал close-state и запрет модального вызова при небезопасных flags.

Данные восстановлены **явным bounded recovery**, не повтором сценария: проверены ownership/DB/result scope и полное отличие snapshot только в двух известных synthetic purchase_price значениях B=510/511. Существующий SaveSummaryCells CAS вернул сохранённые значения10/10; полные snapshots документов1/2 совпали с original. Audit в Results/RetainedTests/20261212T234321Z-Builds-Probe-GlmStep13-app-TwoClientMaterials/explicit-recovery.json, лог Results/GLM/Step13/explicit-recovery.log. Никаких DROP/KILL/ручной замены всего документа; fixture сохранён, Dirty=false. Исторический прогон остался BLOCKED, не переименован в PASS.

Кандидат13b: после успешного drain только при отсутствии unsettled writes/recovery/активных editors снимается ненужный window-close guard. Pending/unknown/failure guard остаётся. Сборка, адресные close/recovery тесты и повтор TwoClientMaterials выполняются; их итог ещё не записан. Не повторять исходные202 теста, ownership/protocol не менялись.

Итог13c: первая13 попытка двух клиентов остаётся BLOCKED с explicit-recovery audit, данные восстановлены до повторения.13b TwoClientMaterials PASS; финальный13c добавил idle row completion Материалов и проверял только Cell commit, без Row commit в тесте.65/65 финальных адресных тестов PASS (ранее202/202 и41/41, наборы пересекаются). Два независимых WPF-процесса на ноутбуке, сметы1/2: TwoClientMaterials и TwoClientSummary оба PASS. В4 UI-действиях second input7,8–10,1мс до release SQL lock, immediate tab/document navigation, background SQL confirmed, own Undo и snapshots обоих документов восстановлены, pending app-close защищён, после подтверждения ложного warning нет. Core DLL побайтно прежний.

Source/GLM теперь текущий кандидат Step4+6b+8+12+13c; Builds/GlmStep13c/Benchmarks/GlmStep13c/Builds/Probe-GlmStep13c/app сохранены. Полный source diff8файлов и cumulative29файлов в Results/GLM/Step13. Read fixture2b7822cc95f6 и write fixturef94a34f71c97 оба сохранены; write Dirty=false/DataRestored=true. Стенд READY, активных клиентов нет. Hosts/базы не чистили, установленную программу не заменяли, Git/релиза нет.

Не повторять очереди/навигацию13c как неизученную гипотезу. Остаток: релизная интеграция, другие bulk-операции вне обычных cell queues, дополнительные сценарии конфликтов при необходимости (Core-протокол не менялся). Summary←Totals reuse остаётся отдельной отложенной возможностью. При следующей правке сначала читать Step13/RESULT.md и INSTRUCTION.md.

## Step14 — завершён лабораторный блок: непрерывный ввод и возврат до завершения записи

Разрешён следующий рабочий сценарий:30 правок подряд на каждом из2 одновременных независимых WPF-клиентов, разные сметы, уход и возврат при задержанном SQL, продолжение ввода и проверка каждого значения/локальных Undo. Новое постоянное правило владельца: live рабочие проверки этого стенда по умолчанию на2 клиентах. Записано в корневой AGENTS.md и LAB_CONSTRAINTS.json, отдельные technical probes не выдавать за2-client acceptance.

Непроверенный до этого случай: MainWindow cached re-entry выключает IsEnabled и ждёт опустошения очереди перед revision validation. Даже13c, разрешающий уход, может поэтому блокировать ввод при немедленном возврате. Сначала отдельное воспроизведение без SQL dispatch, затем ограниченный fast path только для собственной здоровой accepted cost queue и того же cached view/metadata/connection. Обычная cache validation для чужой/устаревшей/ошибочной страницы остаётся прежней. Core writers не менять.

План30 правок:29 до ухода и1 после возврата, чтобы уложиться в существующие30 Undo steps и точно вернуть owned snapshot без потери первого шага истории.1SQL transaction lock удерживается coordinator до принятия обоими30 правок; затем оба процесса подтверждают данные, выполняют собственные Undo и восстанавливают оба snapshot. Не принимать тест за успешный, если возврат прошёл только после release/finish.

Checkpoint14A: baseline13c TwoClientBurstMaterials завершён как diagnostic, не UX acceptance: оба приняли29, PendingReturnEnabled=false,30-я до release недоступна. После release все29 каждого подтверждены,29 Undo/actor и оба snapshots восстановлены, Dirty=false. Run20261213T000814Z. Изменять FIFO/Undo не потребовалось.

Checkpoint14B: GlmStep14 собран; fast resume ограничен своей здоровой cost queue, exact cached owner/connection/metadata и отсутствием failure/draft/refresh. Общее cache validation сохранено, attach-race после окончания drain идёт через authoritative reload. Summary не начинает competing load при активном собственном worker.114/114 целевых тестов PASS. Реальный burst run на Материалах в процессе: оба вернулись при SQL lock и приняли30-ю, все значения подтверждены, Undo/restore ещё проверяется. Финальные input timings теперь dispatcher post→end с отдельным wait/execution, не сравнивать напрямую с прежними synchronous method-only числами.

Checkpoint14C — финал: Held Materials/Summary и LiveBurstDrain Materials/Summary PASS, всего4 раунда ×2 независимых WPF-процесса ×30 вводов=240; столько же собственных Undo. Оба документа полностью восстановлены в каждом раунде.114/114 адресных tests PASS. В live варианте15 вводов до ухода,1 после возврата при lock,14 во время drain;40 последующих вводов суммарно наблюдали уже полученные собственные SQL receipts. Все inputs post→end <=56,6мс (live <=45,7мс), input UI-pulse <=161,5мс. Возврат88–224мс. Наблюдаемые writing pulse <=99,4мс, navigation pulse до303,9мс: навигация ещё превышает ориентир250мс, не объявлять всю F61 мгновенной. Phase — метка на момент тика, причинность отдельных пауз этим не доказана.

Сохранены Step14 RESULT/INSTRUCTION/MODEL, CSV240 вводов и8 сводок, исходники/patch/manifest, cumulative32 исходных файла. Новый diff6 файлов +114/-1, production5 файлов +58/-1. Core DLL неизменна. Reproduction tools без секретов. Корневые AGENTS/LAB_CONSTRAINTS закрепляют2 клиента, default runner TwoClientMaterials/GlmStep14/PoolingEnabled. HANDOFF и инструкции актуализированы. Не повторять уже пройденный burst без новой причины. Остаток: навигационные хвосты, другие поля/bulk, конфликтные/ошибочные сценарии при изменении протокола и релизная интеграция отдельно. Текущее давление памяти SQL-ПК неизвестно. Никаких hosts/удаления баз/Git/замены установленного приложения.
