# Текущая работа S‑01

- 02.01 — CTX-038 закрыт. В обоих меню КС-2 проверены общий красный крестик, отсутствие локального Foreground и приглушение недоступной команды до 60%. Изолированный WPF, 2 500 строк, один клиент без SQL. Серый цвет заблокированной команды по A1862 не подтверждён.
- 02.01 — Групповая КС-3, №636 и №639. В редакторе проверены открытие и возврат, смена договора, группы и вкладки. В отдельном окне проверены отложенный показ, отзыв устаревшего отчёта и доступность команд. WPF на отдельном рабочем столе, данные заданы тестом без SQL. [Открытая приёмка](docs/S1_ACCEPTANCE.md).
- 02.01 — Сводка руководителя, №522 и №562. В WPF проверены восстановление выделения, сброс устаревшей ячейки и публикация курсора после привязки. Снимки заданы в тесте, SQL не запускался. [Открытая приёмка](docs/S1_ACCEPTANCE.md).
- 02.01 — По решению владельца снят временный деморежим, удалены его лаунчер и очередь. Сохранены рабочий запуск и изоляция S‑01. Статусы [S2](docs/S2_LEGACY_TODO.md) уточнены.
- 01.01 — DEV-DISPATCH-15: автообновление Forge, проверка второго ПК открыта. [Подробности](docs/DEVTOOLS_TODO.md).
- 02.01 — [DEV-TEST-STAND-02 передан PC2](docs/DEVTOOLS_TODO.md#pc2-lab). Бронь PC1 снята. Живой допуск пары к Test_Home остаётся HOLD.

- 01.01 — №589 (R43.20) принята: реальный WPF/SQL Test_Home ID193, три закупки 5329–5331 со смешанными поставщиками 59/60/NULL → 62 одной атомарной командой CT333; Undo/Redo/Undo CT334–336, исходные ID и source восстановлены, справочник62 сохранён. Другой реальный клиент CT337 изменил одну закупку→61; сохранение удержанного диалога REFUSE фактически не применилось (J/CT337, новых квитанций/имени нет, подтверждённое состояние сохранено). Свой Undo второго клиента CT338, все шесть строк точно как CT332 SHA FB7AE7BC80A40462E7965AD1D062C7771A0590C30BA7C85093E2FB6FCF286DBF, справочник59/60/61/62. Текст отказа и синхронное обновление неактивного окна не заявлены. Доказательство в Git.

- 01.01 — Подтверждены живые приёмки A1117 (2500 строк, одна forward SQL-выборка журнала, J4, точное Undo; Enter 68/271 мс), A1266 (четыре состояния round_rows, Core 50/50 и WPF), A1346 (10/10 реальных показов Итогов, 31 layout, 36 решений edit/admission), A1012 (3300 строк, 122 кадра, 0 drift/invalidations; реальные layout/scroll/resize/font/manual), A1006 (КС-2 2500 строк: viewport+4, tail≤64, фокус/выделение сохранены, первый экран 743 мс, готовность 997 мс, J0), №813 (5 фактических внутренних расходов, 5 Undo, J12 с отдельной idle SQL-сессией, полная сверка, Enter 9–58 мс, без повторного полного чтения). №843 (10/10 собственных parent readback без повторного полного чтения; чужая запись при открытом редакторе, full fallback 1, собственный Undo сохраняет чужую цену, inverse восстанавливает, J4, две SQL-сессии, 4 квитанции, 7 таблиц точно сверены). SQL в A1117/A1006/813/843; A1268 и A1239 остаются открытыми. Смена физического DPI не проверялась. Доказательства в Git.

- 31.12 — [PERF-068.01](docs/PERFORMANCE_TODO_20261124.md#perf-068) PARTIAL. Зависимые вставки до ответа SQL, точечная публикация WPF и проверка двух клиентов.
- 01.01 — [DEV-SCENARIO-03](docs/DEVTOOLS_TODO.md): 13/13 вариантов, 89/89 ссылок, 27/27 тестов; A1000 найден, backend review HOLD, живого запуска нет.
- 31.12 — [GMC Forge DEV-DISPATCH-15](docs/DEVTOOLS_TODO.md) Windows rebind CODE READY, проверка PC2 после rollover. LAN MCP, complete scope cap50 + actual claims_plan verified snapshot. Explicit confirmed external coordination permits exact disjoint registered optimizations; default unknown HOLD, actual atomic acquire mandatory; deterministic rollover preflight verified live; read-only scope_draft resolves exact declarations and suggests direct reads without authorization; claims_plan reports bounded exact conflict witness/read-write direction (same gate); host-only pair-status returns current owner/pin metadata (no code or secret). PC2 отдельно. [Инструкция](tools/gmc-forge/dispatch/CLAIMS_LAN.md).

- 31.12 - [Parallel TODO](docs/EXECUTION_TODO_20261128.md): AGR-07.03 (KS-3 merge number), CTX-045.01 (replace accepted payload), PERF-060.01 (10000 typed Del admission160880->80904 B), PERF-064.01 (actual 500-cell request paste), PERF-065.01 (10000 x20 native stage display1.8MB->0.2MB). Integrated 128/128 Core, App.Checks 0 errors, actual KS merge and isolated replace3/3, actual request paste100/500 and full offline WPF no SQL. Native acceptance separate; previous evidence in EXECUTION_TODO/Git.

- 31.12 — [Параллельные TODO](docs/EXECUTION_TODO_20261128.md): PERF-060.01 (выбор при отказе), CTX-008.03 (повтор AddExtra), PERF-053.05 (raw clocks), PERF-007.02 (ненужный snapshot), PERF-050.05 (history batch) — интегрированная адресная проверка Core 104/104, App.Checks build 0 ошибок, WPF grid-unification exit0 (без SQL); native live приёмка отдельно.

- 30.12 — Экспорт КП из меню дерева принят в WPF на двух изолированных LocalDB. Проверены 32 файла, включая восемь вариантов на 2 500 строках и восемь для ДС. Итоги и НДС совпали с экраном. Отмена, устаревшая цель и неподходящий режим СМР не создали файлов. Записей в обоих журналах операций нет.

- [R36.04–05 · удаление собственной группы м²](docs/S1_REMAINING_STEPS_20261214.md#r36-own-area-delete) — кандидат LocalDB, сквозная приёмка открыта.

- 30.12 — Остатки: №965 конфликт/неизвестный ответ; R25.21 лимит/чужая вставка/неизвестный ответ; R41.20 номер, stale-date и другие связные формы; CTX-035 допустимый mixed-active/restore и независимый stale; A1017 подтверждённо отвергнутая кнопка Redo (координация общего обработчика истории). Общая сборка 0 ошибок, 742/742; полностью принятые сценарии убраны из рабочих списков.

- 30.12 - [Поставщик A2065](https://github.com/xBonkx/CsharpGMC/blob/5df964aeb0aa045f586e4d0d287548ac9fd4cb7c/docs/S1_COMPLETED.md#s01-accept-a2065) actual PASS; [доступность A2066](https://github.com/xBonkx/CsharpGMC/blob/5df964aeb0aa045f586e4d0d287548ac9fd4cb7c/docs/S1_COMPLETED.md#s01-accept-a2066) 15/15 READY + isolated client role PASS, production CLI/real Windows guest отдельно; [старый V1 отказ A2067](https://github.com/xBonkx/CsharpGMC/blob/5df964aeb0aa045f586e4d0d287548ac9fd4cb7c/docs/S1_COMPLETED.md#s01-accept-a2067) actual PASS, held stale B Yes открыт. 155/155 targeted.

- 30.12 - Функции: [складской отбор выдачи A2062](https://github.com/xBonkx/CsharpGMC/blob/5df964aeb0aa045f586e4d0d287548ac9fd4cb7c/docs/S1_COMPLETED.md#s01-accept-a2062), [повторный приход A2063](https://github.com/xBonkx/CsharpGMC/blob/5df964aeb0aa045f586e4d0d287548ac9fd4cb7c/docs/S1_COMPLETED.md#s01-accept-a2063), [новый черновик письма A2064](https://github.com/xBonkx/CsharpGMC/blob/5df964aeb0aa045f586e4d0d287548ac9fd4cb7c/docs/S1_COMPLETED.md#s01-accept-a2064) — actual WPF/SQL PASS; old/stale, ДС и прочие варианты отдельно. Общая сборка 0 ошибок, 325/325 targeted, 5 проверок Shipment Design PASS.

- 30.12 - [Функции: штатная выдача списка допуска](https://github.com/xBonkx/CsharpGMC/blob/5df964aeb0aa045f586e4d0d287548ac9fd4cb7c/docs/S1_COMPLETED.md#s01-accept-a2061): D/B actual PASS, точная собственная квитанция, повторное открытие и отказ устаревшей выдачи. Остальные люди/авто R43.02; штатное развёртывание адаптера отдельно.

- 30.12 - [P0 Одна цепочка 31 ввод до ACK](docs/S1_INPUT_WAVE_20261229.md#postrelease-linked-cross-tab-long-note-31): 30 числовых (КП 3 / Материалы 12 / Сводная 15), возврат в КП и примечание; 31/31 до первого ACK, 31 Undo и точное восстановление. Несколько текстовых вводов и 39 смешанных остаются открытыми.

- 30.12 - [P0 Смешанная история 31 ввод](docs/S1_INPUT_WAVE_20261229.md#postrelease-linked-mixed-history-31): 26/26 до ACK и после их подтверждения ещё 4 числа + примечание до ACK; 31 Undo → 31 Redo → 31 Undo, 124 точных SQL-квитанции, исходные данные восстановлены. Единая цепочка 31 до первого ACK и 39 смешанных вводов остаются открытыми.

- 30.12 - [P0 терминальное примечание после возврата](docs/S1_INPUT_WAVE_20261229.md#postrelease-returned-terminal-note): фактический отказ 48,56 мс → 5/5 до ACK, примечание Enter 9,83 мс, грязный Escape без refresh, J18 со старым J8 неизменным и 5 собственными Undo. Прочие текстовые/39 открыты.

- 30.12 - [P0 количество после возврата/отмены редактора](docs/S1_INPUT_WAVE_20261229.md#postrelease-returned-parent-quantity-escape): реальный отказ 7,76 мс → 5/5 до ACK, пятый Enter 8 мс, J10 собственных операций/Undo. Изменённый Escape, Сводная и текст/39 открыты; baseline примечания отказан без записи, J8.

- 30.12 - [P0 возвращение в КП до ACK](docs/S1_INPUT_WAVE_20261229.md#postrelease-parent-return-before-ack): Материалы 20,74 мс, Сводная 28,12 мс, точные четыре собственных Undo J8 в каждой проверке. Новый ввод после возврата и mixed 39 отдельно открыты.

- 30.12 - [P0 30/30 числовых вводов на трёх вкладках](docs/S1_INPUT_WAVE_20261229.md#postrelease-linked-cross-tab-numeric-30): Enter p95 31,77 мс, 30 Undo J60, точное восстановление; возврат в КП до ACK отказан, 39 смешанных вводов открыты.
- 30.12 - [P0 устаревшая форма копирования](docs/S1_INPUT_WAVE_20261229.md#postrelease-copy-modal-stale-form): реальный отказ B до SQL, A автоматически открыт, J1; инверсия копии не доказана.

- 30.12 · [Договоры и КС-2](docs/CHANGELOG.md#contracts-3012). Переход без сброса поиска и цвета, выбор договора только при нескольких вариантах, проверка ДС с пустым прежним номером основания. 46 тестов, 6 SQL-сценариев и два шаблона WPF прошли. Акт № 9 на данных владельца не проверен. [Памятка](docs/DEVELOPMENT_PATTERNS.md#contract-transition-3012). Без выпуска.


- 30.12 - [P0 количество в Материалах после хвоста КП](docs/S1_INPUT_WAVE_20261229.md#postrelease-borrowed-materials-qty): baseline 3/4, исправление 4/4 до ACK (четвёртый Enter 13,14 мс), авторитетное отображение и 4 собственные Undo J8. Общий strict text/длинный сценарий открыты.
- 30.12 - [P0 количество в Сводной после хвоста КП](docs/S1_INPUT_WAVE_20261229.md#postrelease-borrowed-summary-qty): baseline 3/4, исправление 4/4 до ACK (четвёртый Enter 11,37 мс), точное авторитетное отображение и 4 собственные Undo J8. Материалы проверены отдельно выше, общий strict text открыт.
- 30.12 - [P0 независимое копирование двух КП](docs/S1_INPUT_WAVE_20261229.md#postrelease-independent-copy-pair): baseline второй пункт недоступен; кандидат B реально виден за 792,27 мс при том же A native wait/J1, затем J2 обе точные карты, последняя заказанная B открыта. Нативная Undo этой схемы не подтверждена и не обходилась.
- 30.12 - [P0 независимая корзина двух КП](docs/S1_INPUT_WAVE_20261229.md#postrelease-independent-trash-pair): baseline второй пункт недоступен; кандидат B реально завершён и виден за 1,522 с при A native wait/J1, две собственные обратные операции J4, точные 13/616 строк и 188/8027 финансовых ячеек. Однотипное копирование проверено отдельно выше.
- 30.12 - [P0 количество → другая существующая единица](docs/S1_INPUT_WAVE_20261229.md#postrelease-linked-qty-existing-unit): baseline Commit отменялся; реальный независимый seed и исправленный A/B Enter 39,26/10,95 мс до ACK, J6 (2 seed+4 тест), точный граф/каталог. Отсутствующий ключ и strict text остаются открыты.
- 30.12 - [P0 название → количество до ACK](docs/S1_INPUT_WAVE_20261229.md#postrelease-reverse-linked-label-qty): baseline второй редактор закрыт; исправление A/B Enter 65,62/16,05 мс до ACK, J4 после двух собственных Undo, полный нативный граф и каталог восстановлены. Обратная цепочка с новым каталожным ключом также подтверждена отдельно (64,86/16,91 мс, J4, один намеренно сохранённый новый ключ). Общий strict text пока открыт.
- 30.12 - [P0 количество → намеренно новое имя каталога](docs/S1_INPUT_WAVE_20261229.md#postrelease-linked-qty-new-label): A/B Enter 37,66/11,08 мс до ACK, J6 с повтором того же созданного ID; конкурирующее создание проверено нативно (отказ B). Также живой unit того же ключа J4 9,63 мс. Отсутствующий ключ единицы и общий strict text открыты.

- 30.12 - [P0 количество → реальное другое имя с существующим ключом](docs/S1_INPUT_WAVE_20261229.md#postrelease-linked-qty-existing-label): A/B Enter 37,70/11,23 мс до ACK, J4 после двух Undo; отсутствующий ключ безопасно отклонён, J2. Исторический baseline; новый ключ и другая существующая единица проверены отдельно выше, общий strict text открыт.

- 30.12 - [P0 количество → написание наименования с прежним ключом каталога](docs/S1_INPUT_WAVE_20261229.md#postrelease-linked-qty-retained-label): реальные A/B Enter 37,24/10,62 мс до ACK J0; две собственные отмены J4, точные граф, связанные копии и каталог. Новый ключ, единица и общий strict text не закрыты.

- 30.12 - [P0 примечание → отдельное количество до ACK](docs/S1_INPUT_WAVE_20261229.md#postrelease-linked-note-qty-tail): живые A/B Enter 26,47/16,99 мс, обе приняты и отображены при J0; два собственных Undo J4, полный граф восстановлен. Несколько последовательных текстовых редакторов и имя/единица остаются открыты.

- 30.12 - [P0 количество → отдельное примечание до ACK](docs/S1_INPUT_WAVE_20261229.md#postrelease-linked-qty-note-tail): живые A/B Enter 40,58/15,24 мс, обе приняты и отображены при J0; два собственных Undo J4, полный граф восстановлен. Обратный порядок, имя/единица и общий strict text остаются открыты.
- 30.12 - [P0 одиночная правка → полная группа СМР до ACK](docs/S1_INPUT_WAVE_20261229.md#postrelease-linked-summary-system-work-continuation): реальный A (30,34 мс) и группа B из 3 (29,12 мс) приняты до SQL ACK, J0, затем J2 и 2 Undo J4; вторая группа/пересечение закрыты. Обратная последовательность и общий текстовый ввод открыты.

- 30.12 - [P1 повторное чтение связанной Сводной после СМР](docs/S1_INPUT_WAVE_20261229.md#postrelease-linked-summary-work-warm-read): 30 точных native warm reads, 30 полных чтений позиций исключены; Сводная 8,98 → 7,43 с, общее завершение 28,51 → 27,04 с. 30 Undo J60; отдельная чужая нативная квитанция отказала в reuse, J6 точное восстановление.

- 30.12 - [P0 адресная запись полной группы СМР](docs/S1_INPUT_WAVE_20261229.md#postrelease-linked-summary-system-work-addressed): 104 826 → 267 областей, сохранение той же реальной группы 5,94 → 2,40 с; Undo/Redo/Undo 1,44/1,56/1,59 с, J4 точное восстановление. Смешанные группы до ACK и другие варианты остаются открыты.

- 30.12 - [P0 групповой СМР связанной Сводной по системе](docs/S1_INPUT_WAVE_20261229.md#postrelease-linked-summary-system-work): реальная группа 3 позиции, один атомарный ввод → Undo → Redo → Undo J4, полный граф восстановлен. Enter 52,63 мс, сохранение 5,94 с; адресная оптимизация затем проверена (см. выше); смешанный ввод до ACK и остальные варианты открыты.

- 30.12 - [P0 адресная запись СМР связанной Сводной](docs/S1_INPUT_WAVE_20261229.md#postrelease-linked-summary-work-addressed): 30/30 до ACK, 30 Undo J60; 104 795 → 165 областей блокировки на правку; фоновое сохранение 132,13 → 28,51 с, Enter p95 23,59 мс. Связанные группы и текстовые сценарии остаются открыты.

- 30.12 — [P0 СМР 30 физических строк связанной Сводной](docs/S1_INPUT_WAVE_20261229.md#postrelease-linked-summary-work-thirty): 30/30 до ACK, 30 Undo J60, Enter p95 24,77 мс. Фоновое завершение 132,13 с, основные затраты на доменные блокировки ~95,55 с; адресный Work writer затем проверен (см. выше); группы открыты.

- 30.12 — [P0 ранний клик по вкладке](docs/S1_INPUT_WAVE_20261229.md#postrelease-linked-early-tab-retry): один реальный клик, автоматический переход до ACK на Материалы/Сводную за 238/233 мс, по J8; отдельная отмена пользовательским действием J6.

- 30.12 — [P0 СМР физические строки связанной Сводной](docs/S1_INPUT_WAVE_20261229.md#postrelease-linked-summary-work-tail): 2/2 до ACK (22,78/8,92 мс), 2 Undo J4, полный граф восстановлен; очередь 30 СМР и группы открыты.

- 30.12 — [P0 linked mixed переход на вкладки](docs/S1_INPUT_WAVE_20261229.md#postrelease-linked-mixed-qty-cross-tabs): Материалы 46,37 мс / Сводная 68,90 мс после передачи первого билета до ACK, по 4/4 +4 Undo J8; ранний клик безопасно отклонён. Обычный соседний Enter p95 7,73 мс (17), дальний переход измеряется отдельно.

- 30.12 — [P0 linked mixed количество/цена/закупка](docs/S1_INPUT_WAVE_20261229.md#postrelease-linked-mixed-qty-tail): 30/30 реальных вводов до ACK, J60 и полный Undo. Enter p95 40,22 мс; следующий редактор 70,74 мс, завершение очереди 19,75 с; межвкладочный/текстовый strict остаётся открыт.

- 30.12 · [№06.1 · Корзина старых копий КП с закупками и группами м²](docs/S1_INPUT_BURST.md#populated-kp-procurement-trash-2812) — CODE READY, проверены перенос и восстановление с откатом на тестовой БД.

- 30.12 · [AGR-05 · Добавить документ в Договорах](docs/AGREEMENT_ANNEX_TODO_20261127.md#agr-05) — CODE READY для приложения, ДС и копии. Приёмка на двух клиентах открыта.

- 30.12 — [P0 linked strict: ускорена exact область больших SQL locks](docs/S1_INPUT_WAVE_20261229.md#postrelease-financial-json-lock): 104795 scopes, live price locks 4.0–4.8→3.2–3.6 с, J4 exact B/C, остаётся 4/114 RED. Следующее: scoped rest-copy sale и общий FIFO.

- 29.12 — [P0 strict live mixed doc13 RED](docs/S1_INPUT_WAVE_20261229.md#postrelease-strict-live13-red): 4/114 planned, 111 attempted, J4 exact (все SQL confirmed), после price блок/долгий settle; separate clean qty отказ Materials/Summary. Не закрывать.

- 29.12 — [Ускорено чтение больших групповых цен](docs/S1_INPUT_WAVE_20261229.md#postrelease-company-group-price-direct): 21 native пара 3116→468 мс, 72/72 actual WPF; doc27 group phase 303→59 мс, общий UI отдельно.

- 29.12 — [Ускорен cold Summary СМР missing-work](docs/S1_INPUT_WAVE_20261229.md#postrelease-company-missing-work-json): 9 native пар 6101→523 мс, 36/36 live, doc27 ~1.23→0.66 с; group prices и rapid-input/F5 отдельно.

- 29.12 — [Живые 72 переключения вкладок + диагностика cold Сводной](docs/S1_INPUT_WAVE_20261229.md#postrelease-real-tab-latency): missing work до 603 мс, group prices до 276 мс; следующий узкий SQL маршрут. Native J12 неизменён; write/F5 отдельно.

- 29.12 — [Повторная живая проверка компактного меню КП](docs/S1_INPUT_WAVE_20261229.md#postrelease-compact-kp-live): реальный popup 7 скрытых/3 сохранённых пунктов, J12 unchanged; 4/4 source checks, исправлена устаревшая граница теста.

- 29.12 — [Ускорено чтение области актов при открытии сметы](docs/S1_INPUT_WAVE_20261229.md#postrelease-act-graph-scope): 53/53 exact membership, 24 native пары 1408→645 мс, 4/4 actual WPF; общая загрузка не доказана быстрее, ввод/Undo отдельно.

- 29.12 - **После 1.40, проход 32 (QA ONLY):** Сводная КП с организацией, Same план закупки A→own ACK/read→план B: существующая очередь уже верна, 40→44→52, клиентская сумма 80, supplier/procurement/NULL fact сохранены. 9/9 synthetic WPF, код +0/−0, тесты +81/−36, App.Checks 0 ошибок. Аналогичные уведомления Материалов/Сводной уже точечные. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-32).

- 29.12 - **После 1.40, проход 31:** №05.3 при точечной сверке КП неизменная чистая строка с тем же точным native sale proof не пересчитывает сумму и не уведомляет UI (1000→0). Код +1/−1, тесты +120/−0, source-linked RED→GREEN 3/3, Core98/98, App 0 ошибок. Переназначение существующего поставщика: реальные conflicting scopes + отдельные transition/receipt, не ослаблять. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-31).

- 29.12 - **После 1.40, проход 30:** №02.1 ручной ввод первого известного поставщика в обычных Материалах (без организации) переведён на тот же FIFO, что ПКМ. Независимая цена B/итог видны до ACK, exact generated receipt/Undo, отказ/unknown/escape. 8/8 synthetic WPF, Core144/144, App/App.Checks 0 ошибок; код +2/−2, тесты +282/−2. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-30). Actual SQL/скорость отдельно.

- 29.12 - **После 1.40, проход 29:** №02.1 Materials cost_note A→КП note B…J, убран искусственный предел третьего ввода для всей точной same-visit серии (общий лимит FIFO сохранён). 10 actual synthetic native receipts/Undo, отказ/unknown B восстанавливает 8 неотправленных, отказ D оставляет 3. 13/13 WPF, Core119/119, App 0 ошибок; код +11/−7, тесты +73/−31. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-29).

- 29.12 - **После 1.40, проход 28:** №02.1 actual RED→GREEN Materials cost_note A→КП note B→независимая КП note C во время B, общий FIFO, три native квитанции/Undo и точная сверка, отказ/unknown/stale/peer защищены. Код +85/−23, тесты +163/−7, 9/9 synthetic WPF, Core119/119, App/App.Checks 0 ошибок. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-28). Более длинные/смешанные серии и live отдельно.

- 29.12 - **После 1.40, проход 27:** массовый выбор поставщика в Материалах — общий временный индекс полного состава групп для 3 синхронных фаз, 5 485 206→40 038 проверок на модели, 613 проверок. Код +30/−11, тесты +119/−5; App 0 ошибок, Core 114/115 (один прежний source-test). №02.1 actual RED: Materials cost_note A→КП note B→независимая note C отказана; исправление отдельно. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-27).

- 29.12 - **После 1.40, проход 26 (QA ONLY):** КП с организацией, Same A→own ACK/read→disjoint B, реальные native procurement IDs/NULL fact, суммы 80→84→92 до ACK. Общая проверка трёх вкладок, 8/8 synthetic WPF, код +0/−0, тесты +62/−20, App.Checks 0 ошибок. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-26). Существенных повторных обходов Итогов не найдено.

- 29.12 - **После 1.40, проход 25 (QA ONLY):** Материалы с организацией: две независимые Same-группы с положительными поставщиками/закупками проходят A→own ACK/read→B, суммы 80→84→92 до ACK. Общая тестовая модель с Сводной, 6/6 synthetic WPF, код +0/−0, тесты +224/−128, App.Checks 0 ошибок. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-25). R49.22 (P1) остаётся в существующей очереди: история допуска подключена, новый Excel требует typed list_issue.

- 29.12 - **После 1.40, проход 24:** устранён воспроизведённый ложный отказ второй независимой Same-группы в Сводной КП с организацией и поставщиками после точной квитанции/сверки A; суммы 80→84→92 до ACK, нативные источники/квитанции/Undo сохранены. 4/4 synthetic WPF, Core 177/177, App/App.Checks 0 ошибок; код +72/−12, тесты +187/−13. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-24). Живая скорость/SQL отдельно.

- 29.12 — **После 1.40, проход 23 (QA ONLY):** Сводная ordinary no-company Same группы СМР 50% → own ACK/read → другая группа 20%; exact work_cost10 unchanged, work_sell NULL→15/12, суммы60+48=108 до ACK, собственные Undo. 3/3 synthetic WPF incl supplier/no-supplier regression, код +0/−0, тест +56/−13, App.Checks 58 предупреждений/0 ошибок. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-23).

- 29.12 — **После 1.40, проход 22 (QA ONLY):** ordinary no-company Same Сводная с exact native supplier: группа A uniform → ACK/read → B mixed suppliers, цена/суммы до ACK, supplier/procurement/plan/fact/cost неизменны, обе квитанции/Undo. 2/2 WPF selectors, код +0/−0, тест +52/−11, App.Checks 58 предупреждений/0 ошибок. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-22). Company retained supplier/Materials graph отдельно.

- 29.12 — **После 1.40, проход 21 (QA ONLY):** независимые Same группы КП и Материалов A→own ACK/read→disjoint group B фактически PASS на неизменном b2d0806: суммы 80→84→92 до ACK, точные квитанции/Undo, missing receipt refusal. Код +0/−0, тесты +166/−16, объединённый App.Checks 58 предупреждений/0 ошибок. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-21). Живая SQL/скорость отдельно.

- 29.12 — **После 1.40, оптимизация, проход 20 (CODE READY):** полный native Snapshot обычного КП с company>0 сразу использует existing extended article reader, исключён гарантированно пустой plain SELECT. Same группы Сводной A→own ACK/read→disjoint B фактически PASS (80→84→92, own Undo), добавлена регрессия без изменения product. Код +6/−1, тест +107/−10; App Release 200 предупреждений/0 ошибок, Core 40/40. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-20).

- 29.12 — **После 1.40, оптимизация, проходы 18–19 (CODE READY):** лишняя нормализация одинакового цвета группы убрана (модель 10 000→1); общий stable unique order Сводной и Материалов сокращает восстановление строк после чужой правки, SQL остаётся авторитетным. Код +45/−19, тест +83; App Release 200 предупреждений/0 ошибок, Core 84/84. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-19). Unknown/pre-dispatch аудит без правки.

- 29.12 — **После 1.40, оптимизация, проход 17 (CODE READY):** обычный КП после возврата, exact direct SQL nonapplication/no peer conflict: восстанавливается только matching rejected qty/price raw из последнего native source до readback. Unknown/peer/новый редактор не затронуты, обязательная сверка остаётся. Код +44/−11, тест +91/−1; App.Checks+App 257 предупреждений/0 ошибок, Core 158/158, WPF 21/21. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-17).

- 29.12 — **После 1.40, оптимизация, проход 16 (CODE READY):** обычный КП qty/price A после фактического возврата теперь завершает точный положительный visual token; все 4 A/B сохраняют суммы, квитанции/Undo, шесть stale controls. Код +45/−3, тест +129/−5; App.Checks+App 257 предупреждений/0 ошибок, Core 157/157, WPF 10/10. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-16). Definite reject/unknown display отдельно.

- 29.12 — **После 1.40, оптимизация, проход 15 (CODE READY):** Сводная и Материалы используют один точный общий helper передачи владельца очереди после возврата; отдельные native proof неизменны. 33 synthetic WPF, код +17/−15; App Release 179/0, App.Checks 58/0 предупреждений/ошибок, Core 101/101. КП четыре A/B после возврата работают, выявлены отдельные RED stale positive/reject display. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-15).

- 29.12 — **После 1.40, оптимизация, проход 14 (CODE READY):** №22 ordinary no-company КП — Материалы qty/price A → уход/возврат → exact own ACK → независимое qty/price B, четыре комбинации. Общий существующий FIFO, native editor capture, exact обе квитанции/Undo, видимые суммы до ACK, Escape/unknown/stale. 13 WPF synthetic, код +136/−49, тест +93/−9; App Release 179/0, App.Checks 58/0 предупреждений/ошибок, Core 136/136. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-14). Параллельная QA 48a8eb5 сохранена.

- 29.12 — Повторная QA двух изменений 1.40 на b9d0ebe46: real WPF одинаковый popup 0→2 без переоткрытия, реальная смена Договоры→КП→Договоры заменяет узел, старый popup закрыт и старые команды не открывают диалог; штатные свойства/ДС отменены, журнал/состав прежние. Локальный fx publish Core 1.40.0+b9d0ebe461c0e983cf60f661feee96d2d4ececd1; три независимых процесса App.Checks с байт-в-байт опубликованными App/Core DLL, свежий изолированный профиль, legacy env выключен, опция on→restart on→off→restart off, CSV exact SHA. Проверка обычного установленного лаунчера и релиз отдельно; пользовательская БД/профиль не затронуты.

- 29.12 — **После 1.40, оптимизация, проход 13 (CODE READY):** №22 Материалы ordinary no-company КП — qty/price A после возврата и точной собственной квитанции получает авторитетную сверку, старый writer не возрождается. Pending rebind сохранён, B пока защищён. 5 synthetic WPF, код +94/−3, тест +133/−2; App Release 179/0, App.Checks 58/0 предупреждений/ошибок, Core 136/136. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-13).

- 29.12 — **После 1.40, оптимизация, проход 12 (CODE READY):** №22 ordinary no-company КП — Сводная qty/price A → уход/возврат → exact own ACK → независимое qty/price B: 4 комбинации через единый handoff. 10 synthetic WPF, код +3/−3, тест +17/−10; App.Checks+App 257 предупреждений/0 ошибок, Core 84/84. В Материалах точно воспроизведены 2 RED возврата, далее отдельный этап. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-12).

- 29.12 — **После 1.40, оптимизация, проход 11 (CODE READY):** №22 ordinary no-company КП — Сводная qty/price A → уход/возврат → exact own ACK → независимая literal customer price B: один общий handoff, typed sale/qty proof, прежняя очередь. 10 synthetic WPF вариантов, включая Escape, unknown, stale A/B, same ID, Undo. Код +56/−36, тесты +15/−21; App.Checks+App 257 предупреждений/0 ошибок, Core 83/83. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-11). Живая SQL-приёмка и другие варианты отдельно.

- 29.12 — **После 1.40, оптимизация, проход 10 (CODE READY):** Сводная возвращает авторитетную сверку ранее подтверждённой literal client price A без возобновления старого writer; 4 synthetic WPF варианта. Штатное меню КП «Строки из Excel (скопированные)» подключено к существующей вставке Ctrl+V/ПКМ с exact cell/owner/clipboard fence. Код +99/−13, тесты +105/−4, App Release 200 предупреждений/0 ошибок, Core 94/94. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-10). Живая приёмка отдельно.

- 29.12 — **После 1.40, оптимизация, проход 9 (CODE READY):** №22 ordinary no-company КП: Сводная qty A → уход/возврат → exact own ACK → независимая цена B через существующую очередь. Реальный routed WPF synthetic RED→GREEN 9 вариантов, обе квитанции/Undo, Escape сохраняет A, unknown не повторяется. Код +82/−3, тест +91/−1; App.Checks+App 236 предупреждений/0 ошибок, Core 83/83. [Проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-9). Живая SQL-приёмка и другие варианты №22 отдельно.

- 29.12 — **После 1.40, оптимизация, проход 8 (CODE READY):** Сводная не вычисляет второй канонический ключ неизменной строки; при холодном переходе КП → Материалы переиспользуются точные проверенные пары строк до/после, fallback сохранён. Код +24/−7, App Release 200 предупреждений/0 ошибок, Core 57/57. [Границы и измерения модели](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-8).

- 29.12 — **После 1.40, оптимизация, проход 7 (CODE READY):** обычное КП без организации: следующая физическая строка другой развёрнутой группы допускается по существующему FIFO при точной собственной квитанции предыдущей группы. Измерение изменённых строк использует общий точечный поиск. Код +7/−3, App Release 200 предупреждений/0 ошибок, Core 95/95. [Границы и открытые риски](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-7). Живая приёмка отдельно.

- 29.12 — **После 1.40, оптимизация, проход 6 (CODE READY):** первая запись известного поставщика в обычной Сводной с организацией использует общую очередь Материалов; независимая цена другой строки допускается до ACK, точные квитанции и собственный Undo сохранены. Код +115/−24, App Release 179 предупреждений/0 ошибок, Core 39/39. [Границы и проверка](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-6). Живая приёмка отдельно.

- 29.12 — Меню приложений 1.40: живая проверка на изолированной копии ДНС 12.2/Эдельвейс и допущенного MAIN. После загрузки без повторного открытия 0→2 доступных команды; точные причины защиты миграции/подписанных КС и отсутствующего переноса. Реальные свойства и создание ДС открыты и отменены, 83/83 Core, журнал и состав не изменились. Перенос MAIN и корзина не закрыты; без релиза.

- 29.12 · После 1.40.0 · КС-2 — [открытие с фильтром, A1898](docs/S1_ACCEPT_A1000.md#s01-accept-a1898) и [удаление черновика, R08.21](docs/S1_ACCEPT_500.md#r08-21-empty-keys) — CODE READY. На тестовой базе проверено до подтверждения и отмены, без удаления.

- 29.12 — Диагностика производительности: переключатель в «О программе», локальная настройка, асинхронный CSV без данных сметы, ограниченная ротация; старый запуск через переменные окружения сохранён. Core 39/39, сборка 0 ошибок, реальное окно About PASS (включение/выключение и повторная инициализация), без SQL. Без релиза.

- 29.12 · **После 1.40, оптимизация, проход 5 (CODE READY):** Сводная КП компании пропускает заведомо пустые plain SQL только после полного exact native checkpoint; массовый ввод в обычный indexed ItemsSource не копирует весь список при каждой точной проверке; общие document fitters сохраняют подтверждённые header minima. Код +33/−11, App Release 200 предупреждений/0 ошибок, Core 92/92; 51 624 модельные проверки. [Приёмка и остатки](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-5). 1.40/рабочая БД без изменений.

- 29.12 · **После 1.40, оптимизация, проход 4 (CODE READY):** подтверждённая копия КП отображается до optional Undo schema check (exact receipt/target/nav сохранены, transient retry только чтение на явное действие); literal СМР запоминает переход до exact ACK, Итоги переиспользуют готовый ordinary prewarm. Код +96/−13, App + App.Checks сборка 258 предупреждений/0 ошибок, Core 62/62. [Приёмка и остаток №21](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-4). Релиз/рабочая БД без изменений.

- 29.12 · **После 1.40, оптимизация, проход 3 (CODE READY):** shared strict SQL packet в сравнении КП и организациях, single validation при восстановлении anchor и без повторного header measurement Сводной. Native LocalDB proof предыдущего packet: 3→2 TDS обращения, совпадение 83 kind и курсоров, J0/rollback. Код +31/−23, интегрированная App Release 200 предупреждений/0 ошибок, 57/57 Core; 24 624 модельные проверки. [Приёмка и конкретные остатки](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-3). Релиз/рабочая БД без изменений.

- 29.12 · **После 1.40, оптимизация, проход 2 (CODE READY):** общий SQL bootstrap вместо двух запросов выполняет один пакет в том же Snapshot; пустой опрос Сводной не копирует view sets; выбор/вставка КП используют точный текущий индекс. Код +85/−22, сборка 199 предупреждений/0 ошибок, Core 23/23, модельные 70/70 и source checks PASS. [Живая приёмка и остаток](docs/S1_INPUT_WAVE_20261229.md#postrelease-opt-2). Релиз и рабочая БД без изменений.

- 29.12 · **После 1.40, оптимизация (код):** 11 горячих проверок принадлежности строки КП используют существующий exact slot + fallback (20 006 сравнений со старым результатом PASS; синтетически 100 000 поисков последней строки 951→6,78 мс). Общая подготовка цены группы не читает SQL-реестр при пустых/непригодных кандидатах; обязательные проверки для непустых сохранены. App Release: 199 предупреждений, 0 ошибок; адресная проверка маршрутов PASS, живая скорость отдельно. Код +16/−16. Остаток P0 уточнён в S1_START; рабочая БД, лаунчер и опубликованный 1.40 не менялись.

- 29.12 · **Релиз [v1.40.0 S-01](https://github.com/xBonkx/CsharpGMC/releases/tag/v1.40.0) опубликован** — точный проверенный коммит `3ab6e63f`, публичный latest и SHA-256 всех пяти артефактов подтверждены. Однократный переход рабочей базы завершён: 40 исходных таблиц / 74 407 строк сохранены, контрольный снимок и резервная копия проверены, роль/протокол после COMMIT подтверждены, MULTI_USER восстановлен. Сверка 55 документов × 3 вкладки, 60 КС‑2, 83 группы КС‑3, 60 отдельных КС‑3: 0 расхождений; полный Core-прогон 13 609 passed, 0 failed, 9 skipped. Оба пакета и автономная проверка копий старых загрузчиков PASS; фактическое первое обновление со старого ярлыка и обычный пользователь, полная живая КС‑2 №4, повторная двухклиентская приёмка и собственный Undo копирования КП остаются отдельными проверками. Закупки/выдача P2 не расширялись. Установленная программа не запускалась/не обновлялась автоматически.

- 29.12 · **Подготовка выпуска 1.40.0.** Повторная финансовая сверка актуального 3cbabc93 — 0 расхождений и пропусков по 55 документам, 60 КС‑2, 83 группам КС‑3 и 60 отдельным КС‑3. SQL Server 2017: явный проверяемый новый rollback backup вместо недоступного InstanceDefaultBackupPath. Полный первый прогон: 13 488/13 618, 121 ошибка, 9 пропусков. Исправлены устаревшие проверки (79 классов, все прежние защиты сохранены); единственная проверка результата теперь проверяет сохранение нативной соседней формулы. Один общий повтор всех ранее падавших методов: 161/161. Финальный полный прогон, упаковка, проверка фактического офиса и согласованное внедрение отдельно открыты; релиз не опубликован.

- 29.12 · **КС и установщик офиса (код).** Два неподписанных акта на свежей изолированной копии (№5.1 — 150 строк, №4 — 949 строк) получили точный нативный допуск EDIT/CREATE при пустом номере MAIN у реального владельца; подпись и сверка сохранены. Повторный запуск WPF прошёл, проверка редактора прервана закрытием окна и остаётся открытой. Подготовлен отдельный согласуемый one-time установщик протокола и роли с точным финансовым proof, rollback backup, запретом принудительного отключения клиентов и повтора неизвестного COMMIT. 11 прежних optional-команд проверены на копии (две команды выдачи P2 отложены; собственный Undo копирования требует отдельной проверки). Финальный повтор сверки и реальное внедрение пока не выполнены.

- 29.12 · **Финансовая сверка на свежей рабочей копии: PASS, 0 расхождений.** Exact старый 1.35.31 de5d310 против 11cfc197 + ограниченная подготовка 17 старых физических форматов (без замены NULL/значений; одно расширение nvarchar), частная тестовая привязка. Все 55 документов × Смета/Сводная/Итоги, 60 КС‑2 (31 подписанная), 83 группы КС‑3, 60 отдельных КС‑3; исходные 40 таблиц/74 407 строк сохранены. Обе копии из одного COPY_ONLY/CHECKSUM/VERIFYONLY backup; рабочая БД неизменна. Подготовка старого автоперезапуска и единственной утверждённой привязки офиса в пакете. Живая приёмка КС, точный финальный SHA, пакет и согласованное внедрение отдельно открыты.

- 29.12 · **Подготовка релиза S‑01.** Владелец подтвердил свежий COPY_ONLY/VERIFYONLY backup 12:48:58, SHA-256 копии проверен. Имя рабочей базы неизменно. КС‑2: точное открытие неподписанного акта у фактического владельца, общая проверка нескольких MAIN, безопасная диагностика ошибки открытия. Лаунчер: общий профиль запуска, выпуск с административным RuntimeSetup и явной привязкой без legacy fallback. Фактический переход протокола, права и полная сверка каждой КС/КП/ДС на двух отдельных копиях ещё открыты; релиз не опубликован.

- 29.12 · №01.4 #11, №01.4.02 · [Поставщик → Сводная](docs/S1_INPUT_BURST.md#tvins-supplier-2912). Исправлена проверка смены строки, SQL 4/4 и 2/2 на дубликате. [Памятка](docs/DEVELOPMENT_PATTERNS.md#supplier-handoff-2912). Без релиза. Тестовый ярлык c3fdccf с ReadyToRun проверен. [Замеры](docs/S1_INPUT_BURST.md#tvins-cold-2912).

- 29.12 · №01.4 #11 и №01.4.02 · [Общая сверка групп на ТВИНС](docs/S1_INPUT_BURST.md#tvins-materials-label-2912). Ярлык 5e33072, Материалы 6/6 групп без перезагрузки, 1,56 и 0,25 с после последнего Enter. SQL на трёх вкладках проверен, имена восстановлены. [Памятка](docs/DEVELOPMENT_PATTERNS.md#waiting-input-2812). Без релиза.

- 30.12 — [S-01 · ввод во время сверки](docs/S1_INPUT_WAVE_20261229.md#input-during-history). В Материалах и Сводной можно вводить числа в независимые позиции во время сверки отмены. При конфликте исходный ввод доступен в «Несохранённых правках». Проверены 2 и 3 клиента.

- 29.12 · P0 №01.1 · [Материалы и Сводная при группировке](docs/S1_INPUT_WAVE_20261229.md#same-label-enter) · CODE READY. Открыта проверка на двух клиентах с изолированной БД.

- 29.12 - P1 retained positive Same literal qty own Undo/Redo sparse CLOSED on fresh corrective HistoryB (6/6 exact sparse, 2/2 control full, J12 exact own restore); group retail, vacancy and other roles remain separate OPEN. [Evidence](docs/S1_INPUT_WAVE_20261229.md#p1-retained-same-quantity-own-history-sparse-readback-bounded-closed).

- 29.12 - P0 Summary Same retained procurement: actual TVINS idle qty and both directions merged literal sale <-> one independent literal qty CLOSED B and reverse SmrTransferB (2/2 preACK each, J4 exact own Undo each); forward one group + two retained qty + one vacancy qty now CLOSED KsVolumeA (4/4 preACK, J8 exact own Undo); 30-entry group-first mixed series CLOSED GeneralA (30/30 preACK incl22 src records, J60 own Undo and full restore); positive src-only standalone qty and prepared reverse CLOSED fresh SrcSnapshotA (1+2 actual inputs preACK, J6 own Undo exact); reverse with unprepared first, repeated groups/overlap/fact/other roles and cross-tab/strict latency remain OPEN; offscreen scroll latency separate. [Evidence](docs/S1_INPUT_WAVE_20261229.md#p0-summary-same-positive-existing-procurement-and-sql-null-fact-open).

- 29.12 - P0 Summary Same repeated/third groups, overlap/other roles, longer possible mixed series OPEN. Actual one merged +11 independent quantities now CLOSED E (12/12 preACK and exact all monetary values, J24 own restoration); strict visible/scroll and cross-tab latency separate. [Evidence](docs/S1_INPUT_WAVE_20261229.md#p0-one-real-same-merged-price--eleven-distinct-singleton-quantities-open-groupfooter-paint).

- 29.12 - [P1 Материалы Same: literal sale history без полных снимков](docs/S1_INPUT_WAVE_20261229.md#p1-materials-same--точечная-сверка-undoredo-literal-цены): actual 3/3 sparse, full3→0, J4 exact; другие Undo/формулы/qty остаются открыты.

- 29.12 - Cross-tab latency P0: QuickReturn C live J4 exact, return->editor85.864ms, exact dispatcher Render46.70ms of70.98ms wait; specific false-block CLOSED, residual geometry/layout/dispatcher and historical long lock separate OPEN. [Evidence](docs/S1_INPUT_WAVE_20261229.md#p0-quickreturn-c-actual-dispatcher-attribution-latency-open).

- 29.12 - [СМР без ожидания подготовки первой SQL-команды](docs/S1_INPUT_WAVE_20261229.md#p0-смр--три-реальных-ввода-до-подготовки-первой-команды): обычная и ТВИНС полная System группа, 3/3 без pump (Accepted0/Prepared0 до третьего), J6 exact. Остальные selectors/сложные поля/межвкладочная задержка открыты.

- 29.12 - [Адаптивный приоритет точного первого kickoff](docs/S1_INPUT_WAVE_20261229.md#p0-точечное-ускорение-уже-запланированного-начала-при-переключении): два реальных перехода быстрее по замеру, J8 exact; обычное КП30/30/J60 без повышения. Cross SLA≤50 открыт.

- 29.12 - [СМР два literal поля, повтор своего поля](docs/S1_INPUT_WAVE_20261229.md#p0-смр--чередовать-закупку-и-цену-клиенту-в-одной-группе): оба обычных направления и ТВИНС B1 prepared-prefix до ACK, J6 own Undo exact. Unprepared/прочие selectors остаются P0.

- 29.12 - [Материалы Same: два независимых singleton label до ACK](docs/S1_INPUT_WAVE_20261229.md#p0-материалы-same--одиночное-имяединица-через-общую-очередь), J4 exact; merged guard реальный, дальний scroll остаётся P0.

- 29.12 - [Связанное КП13 30/30 до реального SQL wait, два перехода вкладок](docs/S1_INPUT_WAVE_20261229.md#p0-два-перехода-во-время-sql-записи). Quantity Rest17 strict PASS/J60; переходы до ACK работают, но 165–232 мс; остальные linked/mixed/группы и естественная блокировка остаются P0.

- 29.12 — [КП/Сводная 30/30 и точечный Undo СМР](docs/S1_INPUT_WAVE_20261229.md#3030-live-кп-и-сводная--p1-точечный-групповой-undo). Три вкладки ТВИНС 30/30 distinct проверены; сложные linked/cross-tab/повторы остаются P0. Групповой Undo nonNULL точечный, Materials sale history RED остаётся P1.

- 29.12 — [Материалы 30/30 live и обратный быстрый ввод](docs/S1_INPUT_WAVE_20261229.md#3030-live-материалы-same-и-обратный-same-root-ввод). 60 exact receipts, 30 own Undo; name/unit↔literal Work preACK оба направления на независимом root. КП/Сводная 30/30 и offscreen/cold остаются P0.

- 29.12 — [Третий пакет: настоящий ввод до ACK](docs/S1_INPUT_WAVE_20261229.md#третий-принятый-пакет-2912-ранний-ввод-в-общей-очереди). Материалы group↔qty 4/4, Сводная singleton name/unit 2/2, СМР→текст same-root 4/4 (prepared/unprepared); 30/30 и обратный маршрут остаются P0.

- 29.12 — [СМР/текст и company sparse: второй пакет](docs/S1_INPUT_WAVE_20261229.md#второй-принятый-пакет-2912-mixed--company-sparse). Два mixed native J4 и повторный СМР group до ACK; новые RED перехода group↔qty и длинный lock остаются P0.

- 29.12 — [Быстрый ввод: живые групповые сценарии и остаток](docs/S1_INPUT_WAVE_20261229.md). ТВИНС qty+цена 2/2 до ACK, Summary singleton 4/4, СМР повтор в System 2/2 до ACK, Undo и полная сверка PASS. Общая серия 30/30 и блокировки вкладок остаются P0.

**P0 · [№01.2 — точечная синхронизация между клиентами](docs/S1_INPUT_BURST.md#peer-delta-p0).** [Приёмка одного КП на 2–3 клиентах](docs/S1_INPUT_BURST.md#same-kp-clients) ожидает прогона. [S-02](docs/S2_LEGACY_TODO.md) P2, параллельная безопасная чистка.

- 28.12 — функциональные пачки S-01/P1/P2, [остаток](docs/S1_ACCEPT_A1000.md#s01-accept-a1972): 7 точных живых сценариев приняты, sys-корзина восстановлена с independent 1424/1424. Общая сборка PASS, 976/976 Core. S2: две недостижимые обёртки удалены; активное сохранено.

- 28.12 · «Новое КП» → «+ Новый объект» работает через штатную форму объекта. Проверить на копии пустой список, отмену, выбор по подтверждённому ID при одинаковых названиях и создание КП после «Продолжить».
- 28.12 · [Копия КП и раздела, замер корзины](docs/S1_INPUT_BURST.md#kp-copy-position-plan-2812). Ускорена первая вставка позиций, остаётся проверка через приложение.

- 28.12 · [Быстрый ввод, группы и Undo](docs/S1_INPUT_BURST.md#live-group-ack-2812): [ТВИНС · повтор неизменённой цены при соседней сверке](docs/S1_INPUT_BURST.md#tvins-group-noop-2812) ждёт живой проверки. **13/28** исходных сценариев открыты, 15 переданы в приёмку. [Индекс групп, показ цены и переименование (№5, устранено повторное чтение комплектующих)](docs/S1_INPUT_BURST.md#group-key-reuse-2812) ждёт замера. P0: group names КП/Summary System СМР, следующий независимый ввод и обычная отмена во всех трёх вкладках. Проходы 32–40: точечные нативные сверки, удержание редактора и cold Summary NRE, общий selected ACK, групповые SQL-пакеты и обычный Undo. Новый P0: Сводная 62 отказа открытия редактора при пустой очереди, ошибочное сравнение компании agreement vs КП устранено; % СМР и групповые названия через общий маршрут, актуальная подробность [Pass41](docs/S1_INPUT_BURST.md#2812--pass41--direct-label-preparation-physical-markup-ack-and-entered-preview). Живой замер и двухклиентская приёмка отдельно.

- 28.12 · [Ввод при сверке соседнего столбца](docs/DEVELOPMENT_PATTERNS.md#waiting-input-2812). Изолированная проверка трёх таблиц прошла. Прежние сбои Enter и двух проверок исходников см. CHANGELOG.
- 29.12 · КП · [Цвет кнопки «Сохранить в Excel / PDF» при смене этапа](docs/S1_INPUT_BURST.md#phase-024) — CODE READY. [Итоги и оформление при вводе](docs/DEVELOPMENT_PATTERNS.md#kp-input-2812). Без выпуска.
- 28.12 · КП, Действия. [Совместное сохранение реквизитов](docs/DEVELOPMENT_PATTERNS.md#kp-header-2812). Осталась ручная проверка 18 команд на разрешённой SQL-копии, включая доступность после загрузки и перечитывание реквизитов.

- 28.12 · №01.4/01.5 · [Групповые цены: 13/28 открытых сценариев](docs/S1_INPUT_BURST.md#fast-input-scenarios-20261228). Двенадцатый проход: #3 supplier group↔physical, #17 palette 2–32, #16 linked qty→fixed-only price, #21 company first supplier ACK, #25 общий native prewarm. Реальный скриншот 10:07 показал legacy launch (старое «О программе»); добавлены диагностика и отказ bare S-01 EXE, старый writer не менялся. Живая скорость/корректный запуск отдельно.

- 28.12 · №01.4.01 · [ТВИНС, обе цены групп Материалов](docs/FINAL_QA_20261227.md#tvins-group-prices) — CODE READY, проверено через Enter и SQL на копии.

- [OFFICE-SQL-01](docs/SQL_MIGRATION_RELEASE_TODO.md#office-sql-access) · автоматическое пополнение прав роли при запуске S-01 и ручная диагностика CODE READY. 255/255 адресных тестов, включая две сессии LocalDB. Перед выпуском нужна однократная настройка группы на сервере и приёмка на двух офисных ПК.

- 27.12 21:03 - [FQA-02](docs/FINAL_QA_20261227.md#fqa-02--actual-native-input-opening-and-rate-transfer): live strict mixed input RED, exact redundant owner query removed and native customer-rate transfer/Undo/Redo PASS. Shared build 0 errors; other actual checks continue.

- 27.12 20:49 — [FQA-01](docs/FINAL_QA_20261227.md#fqa-01--current-main-baseline): fresh main baseline, actual supplied backup restored to isolated copy; obsolete test API compile fix, build 0 errors and addressed 3/3 PASS. Detached Excel review real PASS, live SQL/UI final acceptance in progress. Version and release unchanged.

**Актуальная цель (указание владельца 28.12):** исправить все 28 выявленных сценариев, сначала групповые цены/СМР в КП, Материалах, Сводной. Общий FIFO, допуск по реальной зависимости, не по поставщику/организации; НДС, формулы, факт, подпись, чужие правки, собственный Undo и unknown COMMIT сохраняются. КС после основных. Рабочая БД, release и версия не изменяются; фактическая скорость в живой приёмке отдельно.



- 27.12 20:31 — [A1969](docs/S1_ACCEPT_A1000.md#s01-accept-a1969): последний отдельный opt-in вариант КП добавлен в штатный локальный Pilot installer. Exact forward indices+receipt; own full Undo schema сообщается отдельно и проверяется при actual undo. Все четыре optional команды ждут изолированной приёмки, production/default install не изменены.

- 27.12 20:22 — [A1968](docs/S1_ACCEPT_A1000.md#s01-accept-a1968): явная подготовка локального Pilot для пустой корзины, общий mixed typed seek proof. Rate SQL побайтно прежний. Собственная отмена варианта КП допускает exact five native letter tables только с полной проверкой текущих и исторических soft links; иной schema/owner остаётся закрытым.

- 27.12 20:16 — [A1967](docs/S1_ACCEPT_A1000.md#s01-accept-a1967): разворот м² после открытия не блокируется собственной FIFO reservation, меню пустых КП/ДС используют один exact Capture до включения кнопки и one-shot подготовленную команду при клике. Реальная изолированная приёмка отдельно.

- 27.12 20:10 — [A1966](docs/S1_ACCEPT_A1000.md#s01-accept-a1966): перенос расценок — existing exact receipt inverse подключён к собственной общей истории, optional missing-receipt fence, explicit local Pilot activation через существующую административную процедуру; default registry неизменён. Реальный transfer/Undo/Redo после подключения на тестовой копии остаётся.

- 27.12 20:02 — [A1965](docs/S1_ACCEPT_A1000.md#s01-accept-a1965): Excel КП общий расчёт высоты КС, кнопка «Скопировать расценки» единый допуск, 2 заведомо пустых capability-запроса actual StageRest исключены при первом чтении. Codex ведёт отдельно блокировки ввода Материалов/Сводной. Для подключения rate transfer осталось native own history + безопасное включение optional capability и приёмка.

- 27.12 19:58 — [A1964](docs/S1_ACCEPT_A1000.md#s01-accept-a1964) · №01.5. Исправлена отмена Enter для названия и единицы в Сводной. Общая приёмка ввода остаётся открытой.

- 27.12 19:34 — [A1963](docs/S1_ACCEPT_A1000.md#s01-accept-a1963): live Totals stale editor/navigation, Summary early complete tiles, context menu and Actions admission; exact guards retained. Build and live acceptance separately.

- 27.12 19:21 — [A1962](docs/S1_ACCEPT_A1000.md#s01-accept-a1962): supplier selection live root cause Work by name, owner explicitly requires supplier for монтаж too. Supplier-only exact native Work/ordinary roots and color company route; DEMO active picker helper, unlock stale status. Build/acceptance отдельно.

- 27.12 19:12 — independent TODO pass: CTX-008.01 KP archive exact admission, AGR-06.02 attachment native floor, PERF-068.01 accepted section focus, CTX-045.01 contract dialog validator, CTX-047.03 Materials menu mapping. Build/acceptance entry separately. Live Materials supplier rectangle 19:13 includes montage Work; selection policy clarification in progress.

- 27.12 19:02 — [A1960](docs/S1_ACCEPT_A1000.md#s01-accept-a1960): company exact Same groups supplier, common context menu selection/lookup, 3 N/A BAR rows to existing archive, no new DONE. Live separately.

- 27.12 18:53 — [A1959](docs/S1_ACCEPT_A1000.md#s01-accept-a1959): company mixed supplier explicit KP roots existing+absent one native atomic writer, no markup dependency; 05.1 three exact extra-read cases removed in code. User live acceptance pending.

- 27.12 18:45 — [A1958](docs/S1_ACCEPT_A1000.md#s01-accept-a1958): КС exact accepted note covered transition, ordinary quantity unrelated formula reverse proof + shared editor handoff, DS text narrow CAS; Materials live supplier menu/color first company physical path (mixed/complete group remains). Live отдельно.

- 27.12 18:33 — [A1957](docs/S1_ACCEPT_A1000.md#s01-accept-a1957): grouped СМР selector filter epoch pinned; native domain overlap проверяется worker once by exact prefix, receipts linear, redundant generic projection proof removed. Ordinary writer unchanged. Live отдельно.

- 27.12 18:26 — [A1956](docs/S1_ACCEPT_A1000.md#s01-accept-a1956): live still stuck unsent grouped СМР after earlier ACK; shared confirmed idle group continuation, exact valid draft recovery; общий handoff Materials/KП; one proven rolled-back 1205 retry. 15/15 simulated dispatch checks; live 2500/two-client separately.

- 27.12 18:13 — [A1955](docs/S1_ACCEPT_A1000.md#s01-accept-a1955): live screenshot stuck raw СМР on 2500 same groups. Принятый native editor не отправляет повторный SQL, точное завершение успешной записи и одна worker-проверка группы; changed slots вместо обхода всех. Живой повтор/замер отдельно, другие P0 остаются.

- 27.12 18:02 — [A1954](docs/S1_ACCEPT_A1000.md#s01-accept-a1954): stable Summary name/search/system input; общий group FIFO Материалов/Сводной, actual company и exact group receipt; repeat Materials qty exact CAS и footer; deferred sort сохраняется, color pending не блокирует переход (cover до ACK). 10/10 isolated Core proof; live отдельно, 13 критериев открыты.

- 27.12 17:32 — [A1953](docs/S1_ACCEPT_A1000.md#s01-accept-a1953): actual company physical color→B, independent work rates in same group, full parent return КП + D, control owner fix. 54/54 Core, live WPF/SQL отдельно. Упор на проверку P0 до КС; открытые критерии сохраняются.

- 27.12 17:19 — [A1952](docs/S1_ACCEPT_A1000.md#s01-accept-a1952): 4 цены через один групповой FIFO; принятый prefix не отменяется при смене вкладки; одна ordinary окраска→price, supplier markup prepare worker. 44/44 Core; компания цвет→B, третий warm экран+следующий ввод, supplier lock остаются. КС после основных.

- 27.12 17:08 — [A1951](docs/S1_ACCEPT_A1000.md#s01-accept-a1951): company Same/System retail/plan, N непересекающихся групп СМР; общий префикс КП→Материалы/Сводная. 39/39 изолированных проверок, сборка 0 ошибок. N material group, обратный/третий переход и supplier lock ещё открыты. КС после основных.

- 27.12 16:55 — [A1950](docs/S1_ACCEPT_A1000.md#s01-accept-a1950): actual company group WorkCost/WorkSell/markup, physical sorted/color КП, sorted warm Materials, owner-bound admitted prefix и N company КП→Материалы. Изолированно 32 проверки; live DEMO и Summary N/прочие owner-aware поля открыты. Оперативная очередь 01.4.01–13: 10+3, КС после основных.

- 27.12 16:40 — [A1949](docs/S1_ACCEPT_A1000.md#s01-accept-a1949): адресные четыре зависимости (note, markup, supplier selection hash, один disjoint price-tail). 22 изолированных проверок. Повторный аудит — пять новых блокировок, для №01 приоритет три вкладки и общий FIFO; КС отложена.

- 27.12 16:28 — [A1948](docs/S1_ACCEPT_A1000.md#s01-accept-a1948), независимый СМР в обычных группах: write/readback не зависит от материала/счёта, только supplier-view membership; 10 изолированных проверок. Плюс четыре адресных открытых пункта аудита (01.3/02.1/05.1).

- 27.12 16:19 — групповой ввод цен на всех применимых вкладках [A1947](docs/S1_ACCEPT_A1000.md#s01-accept-a1947): сняты ложные ограничения ordinary numeric и исправлен общий terminal formula/group; СМР одинаковых с exact procurement witness; 9 Core checks, App Release 0 ошибок. Общий групповой ввод ещё открыт (смешанный/связанный состав, серии и live отдельно).

- 27.12 16:07 — только пять пользовательских регрессий [A1946](docs/S1_ACCEPT_A1000.md#s01-accept-a1946): КП qty→Сводная price, КП qty→name readback, договорный итог Материалов, общий этап подготовки, закуп СМР early preview. Кодовый результат не заменяет живую приёмку; остальные проходы на паузе.

- 27.12 16:04 — 13-я пачка: bounded native opening peak grant29→9.4MB, final wide0/no sort, 167668 native values exact; same indexed previous main CPU53ms/ready925 vs candidate935.6ms, reads5614→21185 explicit memory/read tradeoff. Actual bulk WPF Del Cancel/Del/own Undo/Redo/Undo PASS, strict meta.rev0. Ordinary30 exact UI/durable/Undo J60 again, p95 Enter/next36.04/44.38ms but max86.10/99.08; cold qty CPU78.12 pending pure prep/preview. Fixed Materials first559.4/18+4 and tail≤64, footer assertion RED; addressed purchase verifier failed prewrite because startup trace env was cleared after capture (actual linked owner correct), J0, history not run. Release0/600 Core128/128, product +74/−4. A1943/A1944 accepted, A1938/A1939/A1945 open; six parent, 28 numbered+7 phase audit remain.
- 27.12 · №02.4 · [Единая рамка активной ячейки и выделение цветных строк](docs/S1_INPUT_BURST.md#color-024) · CODE READY.
- Следом: exact ordinary pure command and accepted FIFO cold kickoff, fixed Materials correct footer oracle, addressed verifier capture before owned startup and fresh exact route. Further opening logical reads only with relevant multi-client/tempdb evidence; no blind new broad query.
- [Отчёт и доказательства](docs/CHANGELOG.md), [аудит SQL и ввода](docs/S1_INPUT_BURST.md), [приёмка](docs/S1_ACCEPT_A1000.md), [принято](https://github.com/xBonkx/CsharpGMC/blob/5df964aeb0aa045f586e4d0d287548ac9fd4cb7c/docs/S1_COMPLETED.md), [передача по шагам](docs/S1_HANDOFF.md).
- [Предыдущие подробности CURRENT_TASK](https://github.com/xBonkx/CsharpGMC/blob/61ff28938bafac040b672c47248c8a382fd8b98f/CURRENT_TASK.md).
