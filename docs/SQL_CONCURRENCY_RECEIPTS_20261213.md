# SQL-CONCUR-01.13/.15 — квитанция, идентичность команды и сверка исхода

13.12.2026 · PARTIAL. Общие компоненты Core и test-only SQL-проверки; действующие writers/очереди приложения ещё не переключены. [План](SQL_CONCURRENCY_TODO_20261213.md), [области защиты](SQL_CONCURRENCY_PROTOCOL_20261213.md).

## Реализовано

- SqlWriteIntent требует operation ID и client session ID, хранит исходные ожидания/цели/atomic group и вычисляет SHA256-отпечаток всего запроса. Это идентичность содержимого, не аутентификация и не замена SQL-проверки прав. Порядок входных списков/культура не меняют отпечаток; смена original/desired/dependency/type/session/group меняет его.
- Общий versioned SqlWriteBinaryCodec используется и отпечатком, и квитанцией. Сохраняет точные UTF-16 code units, CLR-типы, signed zero, null, даты/offset; decimal scale нормализуется согласно SqlWriteValue equality. Номера entity фиксированы; v1 fingerprint проверен независимым бинарным golden vector.
- SqlWriteReceipt принимает только полный точный набор фактических before/after, совпадающий с подготовленными SQL-native значениями команды; чужая/пропущенная/дублированная цель отвергается до COMMIT. Это транзакционное свидетельство, не объявление успеха и не COMMIT ACK. Domain adapters обязаны брать actual из SQL, а не создавать его из входного текста.
- SqlWriteReceiptStore записывает квитанцию той же транзакцией, читает её только под Exclusive operation lock и проверяет session/hash/version/размер/содержимое. Миграцию/таблицу автоматически не создаёт; пока действует Pilot guard. Не запускает транзакцию, повтор или собственный writer.
- Состояния Lookup — **NotRecorded / Recorded / Fenced**, транзакционные наблюдения. Recorded/Fenced не заменяют подтверждение текущего COMMIT. При повторном запросе Recorded даёт прежнюю фактическую квитанцию; другой запрос/сеанс с тем же operation ID отвергается.
- Отсутствие записи не является разрешением на повтор: FenceIfUnrecorded сохраняет terminal fence для этого operation ID. После подтверждения COMMIT такого fence запоздавший writer, обязанный делать Lookup перед каждой мутацией, видит Fenced и не выполняет команду. Если запись уже есть, fence не затирает её. Если исходная транзакция ещё удерживает operation lock, сверка ждёт/отказывает, а не объявляет «операции нет».
- Для reconciliation требуется ReadCommitted: старый Snapshot мог бы увидеть ложное отсутствие после ожидания operation lock. Snapshot остаётся правильным для согласованного Change Tracking feed, но не для этой проверки исхода.
- Границы памяти: ≤100000 целей/ожиданий, ≤100000 receipt changes, ≤1000000 UTF-16 units на скаляр, ≤16 MiB request/receipt payload. Переполнение — явный отказ подготовки/транзакции, не усечение, approximate receipt или молчаливое разбиение атомарной группы. Поток приложения/обработка ввода будут подключены отдельно.

Exclusive operation resource сортируется раньше entity scopes, устраняя разные порядки дедупликации одного ID. Проверка реального владельца lock использует [APPLOCK_MODE](https://learn.microsoft.com/en-us/sql/t-sql/functions/applock-mode-transact-sql). После любого SQL/codec/guard отказа caller должен откатить попытку; успех не публикуется до ACK либо последующей подтверждённой сверки. Cleanup журнала/fences не реализован: нельзя удалять их только по retention Change Tracking, пока допускаются поздние попытки; срок допустимости команд/эпоха и политика хранения остаются задачей .22.

**15.12, дополнение (R56.05):** при сверке совпадающей terminal identity общая Lookup подтверждает целостность обеих частей свидетельства: receipt декодируется прежним codec, notification сопоставляется по native length и SHA2_256 с canonical notification этой же квитанции/epoch; fence требует NULL в обеих LOB. Некорректное matching evidence остаётся Unconfirmed, не запускает Apply и не создаёт новый fence. [Код](https://github.com/xBonkx/CsharpGMC/commit/eca5d4a3e0e0c4f6889b4eb52c61a2749a0148e2); проверка исходников и подготовленные unit/Pilot cases, сборка/SQL/WPF/измерения не выполнялись. Не считать полным recovery всех UI owners.

## Фактические проверки

**29/29 targeted xUnit PASS**: intent/scope/fingerprint/receipt; неизменяемость, точный владелец, недопустимые originals, разные типы/null/текст/даты, scalar roundtrip, повреждённый/усечённый/чужой payload, count/version/trailing data и oversized scalar. После material budget-правок выполнен адресный повтор; только rename не служил причиной нового полного прогона.

**20/20 SQL probes PASS**: предыдущие 12 и 8 journal/fence cases. Два независимых соединения проверили:

1. COMMIT выполнен, in-memory receipt намеренно отброшен: новое соединение нашло actual receipt без повторного UPDATE.
2. Новый original или session под тем же operation ID отвергнут.
3. Journal lookup без operation lock отвергнут.
4. Pending транзакция не была принята за отсутствие; после её COMMIT квитанция найдена.
5. Мутация и квитанция откатились вместе.
6. После durable terminal fence поздняя исходная попытка не получила разрешения записи; повтор fence сохранил результат.
7. Fence не переписал ранее подтверждённую квитанцию.
8. Snapshot journal lookup отвергнут до чтения устаревшего отсутствия.

Артефакты: `artifacts/sql-concurrency/baseline-20261213T062638Z/{baseline.json,instance.json}`, LocalDB `GmcSqlConcur_eda2b0f4`, БД `GmcSmetaPilot_SqlConcur_e9ce89e7760c`. Source base `3b2bd264` + новые компоненты этого блока; исходное поле SourceSha указывает базовый HEAD, не хеш незакоммиченных исходников. Предварительный 17-case journal probe также PASS. Все созданные экземпляры остановлены, БД сохранены; удаления/hosts не было.

Это имитация потерянного ACK путём отбрасывания результата, **не физический сетевой обрыв COMMIT**, не два WPF-процесса и не приёмка очереди UI. Новая gmc_write_operations создана только внутри свежего synthetic fixture; outcome/receipt CHECK и Binary payload пока являются проверяемым проектом схемы, не миграцией действующей базы.

## Конкретный остаток

Общий transaction orchestrator должен технически обеспечивать operation lock → Lookup → admission/domain checks → mutation → Record → COMMIT ACK и остановку/сверку при неизвестном исходе. Подключить существующие FIFO/Undo, подготовку exact domain scopes, server-side mixed-client admission, уведомления именно рабочего журнала и retention/epoch. Полноту guards ни отпечаток, ни квитанция не заменяют. .13/.15 остаются PARTIAL; ускорение и готовность всех writers не заявлены. Полный прогон — только при отдельно разрешённом релизе.

## 15.12.2026 — R56.05: точное свидетельство конфликта на границе FIFO (PARTIAL)

Ранее проверка Target/Expected/Entered/Current выполнялась только внутри разрешения isolated continuation; обычный отказ мог вернуть чужой либо противоречивый Conflict владельцу UI. Общий `SqlWriteConflict.MatchesIntent` использует существующий бинарный поиск по каноническому набору Changes, проверяет точный native original/entered и реально изменившийся Current (SQL NULL остаётся допустимым значением, отсутствие CLR evidence — нет). `SqlWriteQueueMode.DispatchAsync` применяет проверку к любому conflict до публикации и до передачи в burst policy; некорректный результат заменяется Unconfirmed без чужого Conflict/Receipt, сохраняется исходный intent, дальнейшая отправка прекращается и необходима сверка. `SqlWriteBurstPolicy` переиспользует тот же предикат, не ослабляя требования exact field scopes и непрерывных reservations. Без нового SQL, снимка, очереди, протокольного формата или изменения легального ACK.

[Общий предикат](https://github.com/xBonkx/CsharpGMC/commit/2b751e7f8f16f5c6ba9e3a96e937e265ae60167f), [граница FIFO](https://github.com/xBonkx/CsharpGMC/commit/2da0959fa25575fe46ad22697ced87fe0ceea4fb), [политика burst](https://github.com/xBonkx/CsharpGMC/commit/02757c841f3da27fce3556204576e4ee2f54d20e), [регрессии](https://github.com/xBonkx/CsharpGMC/commit/d30ab7d14d5c87aca6f23ce9bc51edcf9d955d8f). Расширена существующая теория invalid dispatch шестью случаями и добавлены два варианта корректного отказа (включая native NULL). Выполнены 12/12 адресных проверок опубликованного исходного текста; xUnit/сборка не запускались: нет SDK и локального checkout. Context7 не требовался: внутренний контракт и существующий поиск, без новых внешних API. Прямой executor оставлен без изменений, чтобы не пересекаться с активным PR #114; его нормализация и полный аудит всех recovery owners остаются открыты. SQL/WPF, физический обрыв COMMIT и замеры не выполнялись. R56.05/R56 не закрывать. Рабочая БД, версия и релиз без изменений.
