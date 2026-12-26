# Отложенные механики ПТО и металла — решение владельца 01.12.2026

АОСР/ПТО, сертификаты и реестры ПТО, паспорта вентиляции, склад и учёт/реестр
металла отключены в исходниках интерфейса. Эти механики сейчас не актуальны; возвращать их
в работу только по отдельному прямому запросу владельца. Сохранённые документы,
файлы, SQL-таблицы и исходники реализации не удаляются.

Это архив области работ, **не активный TODO**. Снятие задачи с активного списка
не означает DONE: ниже сохранены прежние статусы и исходные критерии. Общие
задачи по интерфейсу, производительности, контрагентам и изоляции тестовых данных
продолжаются только для доступных модулей; отложенные части исключены из их объёма.
Письма, допуски, приказы, КС и обычные справочники остаются отдельными механиками.

Незавершённый текущий блок BUG-F38/F40 остановлен по этому решению. Черновая
приёмка удалена из исходников, её временные синтетические SQL-базы удалены.
Промежуточный успех F38 не используется для повышения его статуса.

## Исходные записи, снятые с активных списков


### Источник: docs/MASTER_TODO.md — прежняя смешанная область CTX-014

| [CTX-014](https://github.com/xBonkx/CsharpGMC/blob/4ece8d0cc2b232d193c463ef17f075c2d3f0e42a/csharp/docs/CONTEXT_MENU_TODO_20261124.md#L107) | P2 | : глобальный SidebarMenuHeader шаблон MainWindow.xaml:63+ — проверить направление первого popup (вниз), подменю вправо, Esc, фокус, привязку PlacementTarget, галочку ПТО, эксклюзивный выбор размера шрифта, иконки каждого пункта. | CODE READY | [последняя запись по ID](https://github.com/xBonkx/CsharpGMC/blob/4ece8d0cc2b232d193c463ef17f075c2d3f0e42a/csharp/docs/CONTEXT_MENU_TODO_20261124.md#L47) | CTX-014.01/.02 CODE READY: [main popup/icon evidence](CONTEXT_MENU_TODO_20261124.md#ctx-01402--main-popup-and-python-icon-parity-20261129); CTX-049.02/.03 Windows/DPI/Pilot acceptance pending |

### Источник: docs/MASTER_TODO.md

| [BUG-F31](https://github.com/xBonkx/CsharpGMC/blob/4ece8d0cc2b232d193c463ef17f075c2d3f0e42a/csharp/docs/FUNCTIONAL_BUG_TODO_20261124.md#L207) | P1 | склад металла читает WPF-контрол из worker и допускает устаревший снимок записи | CODE READY | [статус и описание исправления](https://github.com/xBonkx/CsharpGMC/blob/4ece8d0cc2b232d193c463ef17f075c2d3f0e42a/csharp/docs/FUNCTIONAL_BUG_TODO_20261124.md#L207) | Windows/SQL Pilot и регрессия по критерию источника |
| [BUG-F32](https://github.com/xBonkx/CsharpGMC/blob/4ece8d0cc2b232d193c463ef17f075c2d3f0e42a/csharp/docs/FUNCTIONAL_BUG_TODO_20261124.md#L212) | P1 | отчёт склада смешивает остатки и журнал разных ревизий | DONE | [Фактическая SQL/Excel-приёмка](https://github.com/xBonkx/CsharpGMC/blob/748d67d37220d5b76a216f89527d166025a68245/docs/ACCEPTANCE_BUGF32_20261201.md) | Все исходные сценарии PASS |
| [BUG-F37](https://github.com/xBonkx/CsharpGMC/blob/4ece8d0cc2b232d193c463ef17f075c2d3f0e42a/csharp/docs/FUNCTIONAL_BUG_TODO_20261124.md#L242) | P0 | удаление файлов ПТО после неопределённого COMMIT | CODE READY | [статус и описание исправления](https://github.com/xBonkx/CsharpGMC/blob/4ece8d0cc2b232d193c463ef17f075c2d3f0e42a/csharp/docs/FUNCTIONAL_BUG_TODO_20261124.md#L242); приёмка: офлайн-контракты 47/47 + живые SQL PTO 37/37, Letters 11/11, Passports 23/23 — [отчёт](ACCEPTANCE_BUGF29_F58_20261129.md) | живая инъекция потери ack COMMIT (шов в прод-коде отсутствует, требуется решение владельца)
| [BUG-F38](https://github.com/xBonkx/CsharpGMC/blob/4ece8d0cc2b232d193c463ef17f075c2d3f0e42a/csharp/docs/FUNCTIONAL_BUG_TODO_20261124.md#L247) | P1 | карточка ПТО перезаписывала реквизиты коллеги | CODE READY | [статус и описание исправления](https://github.com/xBonkx/CsharpGMC/blob/4ece8d0cc2b232d193c463ef17f075c2d3f0e42a/csharp/docs/FUNCTIONAL_BUG_TODO_20261124.md#L247); приёмка: офлайн-контракты 47/47 + живые SQL PTO 37/37, Letters 11/11, Passports 23/23 — [отчёт](ACCEPTANCE_BUGF29_F58_20261129.md) | живая инъекция потери ack COMMIT (шов в прод-коде отсутствует, требуется решение владельца)
| [BUG-F39](https://github.com/xBonkx/CsharpGMC/blob/4ece8d0cc2b232d193c463ef17f075c2d3f0e42a/csharp/docs/FUNCTIONAL_BUG_TODO_20261124.md#L251) | P0 | потеря PDF паспорта при неизвестном COMMIT и экспорт устаревшей версии | CODE READY | [статус и описание исправления](https://github.com/xBonkx/CsharpGMC/blob/4ece8d0cc2b232d193c463ef17f075c2d3f0e42a/csharp/docs/FUNCTIONAL_BUG_TODO_20261124.md#L251); приёмка: офлайн-контракты 47/47 + живые SQL PTO 37/37, Letters 11/11, Passports 23/23 — [отчёт](ACCEPTANCE_BUGF29_F58_20261129.md) | живая инъекция потери ack COMMIT (шов в прод-коде отсутствует, требуется решение владельца)
| [BUG-F40](https://github.com/xBonkx/CsharpGMC/blob/4ece8d0cc2b232d193c463ef17f075c2d3f0e42a/csharp/docs/FUNCTIONAL_BUG_TODO_20261124.md#L256) | P1 | паспорта записывали неизменённые снимки и игнорировали неуспешный CommitEdit | CODE READY | [статус и описание исправления](https://github.com/xBonkx/CsharpGMC/blob/4ece8d0cc2b232d193c463ef17f075c2d3f0e42a/csharp/docs/FUNCTIONAL_BUG_TODO_20261124.md#L256); приёмка: офлайн-контракты 47/47 + живые SQL PTO 37/37, Letters 11/11, Passports 23/23 — [отчёт](ACCEPTANCE_BUGF29_F58_20261129.md) | живая инъекция потери ack COMMIT (шов в прод-коде отсутствует, требуется решение владельца)
| [BUG-F45](https://github.com/xBonkx/CsharpGMC/blob/df262db35cb169a464d19cd7ad7d3658fa04a610/csharp/docs/FUNCTIONAL_BUG_TODO_20261124.md#L279) | P0 | восстановление архива ПТО удаляло файлы при неопределённом COMMIT | CODE READY | [bd7aa7a](https://github.com/xBonkx/CsharpGMC/commit/bd7aa7aee740c4f1e8faf60f73ac6cf555923497), статическая проверка; SQL не запускался; приёмка: офлайн-контракты 47/47 + живые SQL PTO 37/37, Letters 11/11, Passports 23/23 — [отчёт](ACCEPTANCE_BUGF29_F58_20261129.md) | живая инъекция потери ack COMMIT (шов в прод-коде отсутствует, требуется решение владельца)
| [WIN-13](https://github.com/xBonkx/CsharpGMC/blob/4ece8d0cc2b232d193c463ef17f075c2d3f0e42a/csharp/docs/UI_VISUAL_TODO_20261124.md#L703) — АОСР — PtoWindow, PtoEditorWindow | PARTIAL: Python source comparison, forms/search/tables; парная приёмка по матрице |
| [WIN-14](https://github.com/xBonkx/CsharpGMC/blob/4ece8d0cc2b232d193c463ef17f075c2d3f0e42a/csharp/docs/UI_VISUAL_TODO_20261124.md#L704) — Сертификаты/ВОР — PtoCertificatesWindow, PtoVorWindow | PARTIAL: Python source comparison, forms/search/tables; парная приёмка по матрице |
| [WIN-16](https://github.com/xBonkx/CsharpGMC/blob/4ece8d0cc2b232d193c463ef17f075c2d3f0e42a/csharp/docs/UI_VISUAL_TODO_20261124.md#L706) — Паспорта — PassportsWindow | PARTIAL: Python source comparison, forms/toolbars/tables; парная приёмка по матрице |
| [WIN-19](https://github.com/xBonkx/CsharpGMC/blob/4ece8d0cc2b232d193c463ef17f075c2d3f0e42a/csharp/docs/UI_VISUAL_TODO_20261124.md#L709) — Склад металла — MetalWarehouseWindow | PARTIAL: stock palette/register formula presentation/preview; парная приёмка по матрице |
| [WIN-20](https://github.com/xBonkx/CsharpGMC/blob/4ece8d0cc2b232d193c463ef17f075c2d3f0e42a/csharp/docs/UI_VISUAL_TODO_20261124.md#L710) — Учёт металла — MetalRegisterWindow | PARTIAL: stock palette/register formula presentation/preview; парная приёмка по матрице |

### Источник: docs/ACCEPTANCE_TODO.md

| [BUG-F31](https://github.com/xBonkx/CsharpGMC/blob/508b323c6a8cfa73d0da9017bb7e43314d59534f/docs/MASTER_TODO.md#L463) | P1 | склад металла читает WPF-контрол из worker и допускает устаревший снимок записи | Windows/SQL Pilot и регрессия по критерию источника | CODE READY | — |
| [BUG-F32](https://github.com/xBonkx/CsharpGMC/blob/508b323c6a8cfa73d0da9017bb7e43314d59534f/docs/MASTER_TODO.md#L464) | P1 | отчёт склада смешивает остатки и журнал разных ревизий | Windows/SQL Pilot и регрессия по критерию источника | DONE | [SQL: 1508/1510 движений, семь листов, два клиента, late revision и файловый отказ](https://github.com/xBonkx/CsharpGMC/blob/748d67d37220d5b76a216f89527d166025a68245/docs/ACCEPTANCE_BUGF32_20261201.md) |
| [BUG-F37](https://github.com/xBonkx/CsharpGMC/blob/508b323c6a8cfa73d0da9017bb7e43314d59534f/docs/MASTER_TODO.md#L469) | P0 | удаление файлов ПТО после неопределённого COMMIT | Windows/SQL Pilot и регрессия по критерию источника | CODE READY | [Офлайн-контракты PtoArchive/PtoEditor/AuxiliaryWriteReceiptGuard + живой Pto.SqlChecks 37/37 (rev-guard, THROW-откат); для DONE не хватает живой инъекции потери ack COMMIT — шва в прод-коде нет](docs/ACCEPTANCE_BUGF29_F58_20261129.md) |
| [BUG-F38](https://github.com/xBonkx/CsharpGMC/blob/508b323c6a8cfa73d0da9017bb7e43314d59534f/docs/MASTER_TODO.md#L470) | P1 | карточка ПТО перезаписывала реквизиты коллеги | Windows/SQL Pilot и регрессия по критерию источника | CODE READY | [Конфликт ревизий карточки ПТО живьём в Pto.SqlChecks 37/37 (DBConcurrencyException, данные первого клиента целы); не хватает двухклиентского WPF-сценария и инъекции ack COMMIT](docs/ACCEPTANCE_BUGF29_F58_20261129.md) |
| [BUG-F39](https://github.com/xBonkx/CsharpGMC/blob/508b323c6a8cfa73d0da9017bb7e43314d59534f/docs/MASTER_TODO.md#L471) | P0 | потеря PDF паспорта при неизвестном COMMIT и экспорт устаревшей версии | Windows/SQL Pilot и регрессия по критерию источника | CODE READY | [PassportWindowLifecycle 6/6 + живой Passports.SqlChecks 23/23 (RegisterExport rev-guard); не хватает инъекции неопределённого COMMIT](docs/ACCEPTANCE_BUGF29_F58_20261129.md) |
| [BUG-F40](https://github.com/xBonkx/CsharpGMC/blob/508b323c6a8cfa73d0da9017bb7e43314d59534f/docs/MASTER_TODO.md#L472) | P1 | паспорта записывали неизменённые снимки и игнорировали неуспешный CommitEdit | Windows/SQL Pilot и регрессия по критерию источника | CODE READY | [No-op паспорт без bump rev — живьём в Passports.SqlChecks 23/23; не хватает WPF-сценариев неуспешного CommitEdit](docs/ACCEPTANCE_BUGF29_F58_20261129.md) |
| [BUG-F45](https://github.com/xBonkx/CsharpGMC/blob/508b323c6a8cfa73d0da9017bb7e43314d59534f/docs/MASTER_TODO.md#L477) | P0 | восстановление архива ПТО удаляло файлы при неопределённом COMMIT | Windows/SQL Pilot: приёмка по источнику | CODE READY | [PtoArchiveLifecycle 5/5 + PtoBackupScope 8/8 (Restore валидирует scope до записи); не хватает живого Restore на копии с инъекцией ack COMMIT](docs/ACCEPTANCE_BUGF29_F58_20261129.md) |

### Источник: docs/EXECUTION_TODO_20261128.md — прежняя смешанная область CTX-008.05

| CTX-008.05 | P0 | C | ПТО, письма, паспорта, металл, справочники | Инвентарь мутаций по CTX-047; каждому обработчику подтверждён guard либо исправление. | CODE READY | 29.11: [auxiliary command scope and merge/copy guards](CONTEXT_MENU_TODO_20261124.md#ctx-00805-auxiliary-final-0130); exact catalog destination, PTO list revision and copy source, letter copy source transaction guards; 4 regression methods authored, existing source assertions updated; Windows/Pilot acceptance pending |

### Источник: docs/EXECUTION_TODO_20261128.md — прежняя смешанная область CTX-014.01

| CTX-014.01 | P2 | C | Главное меню: фокус и состояния | Esc, PlacementTarget, ПТО и эксклюзивный выбор шрифта; команда срабатывает на правильной цели. | CODE READY | [CTX-014.01](CONTEXT_MENU_TODO_20261124.md): font-scale owner/current indicator, source checks; native WPF Esc/focus and live menu verification pending CTX-049.02 |

### Источник: docs/EXECUTION_TODO_20261128.md — прежняя смешанная область AGR-08.02

| AGR-08.02 | P1 | C | Письма, приказы, допуски, паспорта и ПТО | Правильный legal vs construction scope и исторические тексты; не переписывать архив. | CODE READY | 29.11: [auxiliary legal snapshots](AGREEMENT_ANNEX_TODO_20261127.md#agr-0802-auxiliary-snapshots-20261129) — exact scope and immutable snapshot provenance; six xUnit methods and disposable SQL case authored; Windows/build/SQL acceptance pending |

### Источник: docs/EXECUTION_TODO_20261128.md — прежняя смешанная область DEMO-05.01

| DEMO-05.01 | P1 | C | Изоляция всех файловых путей | APPDATA/LOCALAPPDATA, журналы, ПТО/письма/паспорта, настройки; нет записи в office profile. | PARTIAL | 29.11: [protected data export roots](DEMO_MODE_TODO_20261128.md#demo-0501-protected-export-roots-0150); new files in original AppData/other DEMO rejected before render, 3 regression methods authored; MainWindow/shared workspace paths and Windows acceptance remain |

### Источник: docs/EXECUTION_TODO_20261128.md — прежняя смешанная область CTR-06.01

| CTR-06.01 | P2 | B | ПТО, письма, АОСР | Выбор участников и исторические снимки реквизитов. | NOT STARTED | — |

### Источник: docs/EXECUTION_TODO_20261128.md

| PERF-047.04 | P2 | C | Паспорта и ПТО | Список, карточка, сертификаты/ВОР, выпуск, архив; worker и защищённый readback. | CODE READY | 29.11: [atomic VOR and lifecycle](PERFORMANCE_TODO_20261124.md#perf-pto-atomic-20261129) |
| PERF-047.05 | P2 | C | Склад и учёт металла | Балансы, журнал, листы, импорт/экспорт; scope, защита записи, ограниченные проекции. | CODE READY | docs/PERFORMANCE_TODO_20261124.md; guarded cancellable balances/journal/register, bounded workbook read, failed-save refresh fence; existing lazy sheets and staged export retained |

### Источник: docs/FUNCTIONAL_BUG_TODO_20261124.md

## BUG-F31 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: склад металла читает WPF-контрол из worker и допускает устаревший снимок записи
- LoadJournal обращался к HistorySearch.Text внутри Task.Run (поток UI недоступен); быстрые запросы могли менять журнал не по текущей странице. RunOperation/ImportOpening/AddLot/Pay/Receive брали новую revision после предпросмотра, ошибки Reload оставляли старый снимок, неопределённая запись не блокировала повтор.
- Исправлено: параметры журнала захватываются в UI, поколение запроса, исключения перехватываются; перед загрузкой старый snapshot инвалидируется; команды используют исходный MetalSnapshot и revision, проверка перед записью, закрытие при busy запрещено, неизвестный результат записи требует ручной сверки и повторного открытия. DBConcurrencyException обрабатывается отдельно. После окна реестра перечитывается склад.
- Приёмка: открытие склада, поиск и смена страницы, ошибки чтения, одновременные операции двух клиентов, смена snapshot при подтверждении, получение партии, потеря связи при COMMIT. Блокировка при любой непредвиденной ошибке записи намеренно консервативна.



### Источник: docs/FUNCTIONAL_BUG_TODO_20261124.md

## BUG-F32 — P1 — DONE (01.12.2026): отчёт склада смешивает остатки и журнал разных ревизий
- MetalWarehouseReport.Export использовал старый dashboard и живой paged journal; при добавлении движений между страницами возможны повтор/пропуск строк и неверные итоги. SaveAs прямо в существующий файл мог повредить предыдущую выгрузку при ошибке.
- Исправлено: проверка revision dashboard до и после всех страниц и формирования листов, запись временного XLSX с публикацией после успеха. При конфликте предыдущий файл сохраняется. Движения/расчёты склада не изменены.
- Приёмка: отчёт с >1000 движений, параллельное добавление операции, перезапись существующего XLSX при ошибке, сверка всех семи листов.

Приёмка F32 01.12.2026: DONE — [реальный SQL, два клиента, 1508/1510 движений, семь листов и сохранность XLSX](https://github.com/xBonkx/CsharpGMC/blob/748d67d37220d5b76a216f89527d166025a68245/docs/ACCEPTANCE_BUGF32_20261201.md). Release, 4180 xUnit и полный offline WPF PASS. F31 остаётся CODE READY: его отдельная Windows/SQL-приёмка не выполнена. Рабочая БД не затронута.



### Источник: docs/FUNCTIONAL_BUG_TODO_20261124.md

## BUG-F37 — P0 — исправлено в коде, Windows/SQL-приёмка открыта: удаление файлов ПТО после неопределённого COMMIT
- 29.11.2026: статическая сверка и конкретные сценарии отказа SQL/файлов; фактическая приёмка не выполнена. [Отчёт](ACCEPTANCE_FILE_RECOVERY_20261129.md).
- AddAttachment, ImportCertificate, BuildDelivery удаляли файл/папку при любой SQL-ошибке, даже если COMMIT уже прошёл, а подтверждение потерялось. SQL мог ссылаться на удалённый оригинал. Выпуск регистрировался без проверки revision после генерации. Объединённый PDF повторно читал исходные файлы вместо уже проверенных копий.
- Исправлено: отдельное исключение PtoCommitUncertainException для фазы COMMIT; оригинал/папка сохраняются, при ошибке до COMMIT прежняя очистка остаётся. UI регистрации выпуска передаёт revision, SQL проверяет её под блокировкой; старый вызов сохранён для совместимости. PDF собирается из проверенных копий. Неопределённый результат требует ручной сверки, потенциальные сиротские файлы намеренно сохраняются.
- Приёмка: отключение сети на COMMIT сохранения приложения/сертификата/выпуска, сверка SQL и файлов, обычный rollback, изменение акта во время выпуска, контроль хеша копий. Статическая проверка выполнена; Windows build и SQL Pilot не запускались.



### Источник: docs/FUNCTIONAL_BUG_TODO_20261124.md

## BUG-F38 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: карточка ПТО перезаписывала реквизиты коллеги
- ObjectProfile не возвращал revision, SaveObjectProfile выполнял безусловный UPSERT. Исправлено: JSON и revision читаются одной командой, ожидаемая revision проверяется внутри транзакции, запись проверяет число затронутых строк. Ошибка в обработчике диалога перехватывается, повтор сохранения старого снимка блокируется.
- Приёмка: два клиента открывают одну карточку; первый сохраняет, второй получает конфликт; сохранённые поля первого неизменны. Проверить создание новой карточки и повторное открытие после ошибки. SQL check дополнен проверкой конфликта, но не запускался.



### Источник: docs/FUNCTIONAL_BUG_TODO_20261124.md

## BUG-F39 — P0 — исправлено в коде, Windows/SQL-приёмка открыта: потеря PDF паспорта при неизвестном COMMIT и экспорт устаревшей версии
- 29.11.2026: статическая сверка и конкретные сценарии отказа SQL/файлов; фактическая приёмка не выполнена. [Отчёт](ACCEPTANCE_FILE_RECOVERY_20261129.md).
- RegisterExport проверял только object_id/id, не revision; после неизвестного COMMIT UI удалял опубликованный PDF, хотя журнал мог уже ссылаться на него.
- Исправлено: обязательная revision, проверка под serializable и блокировкой объекта, отдельное исключение фазы COMMIT, сохранение файла и остановка дальнейшей пакетной генерации при неизвестном результате. Обычный отказ до COMMIT очищает новый файл. SQL check проверяет конфликт ревизии.
- Приёмка: изменение паспорта вторым клиентом, обычный отказ SQL, потеря сети при COMMIT, повторная сверка истории и файла; рабочая БД не используется.



### Источник: docs/FUNCTIONAL_BUG_TODO_20261124.md

## BUG-F40 — P1 — исправлено в коде, Windows/SQL-приёмка открыта: паспорта записывали неизменённые снимки и игнорировали неуспешный CommitEdit
- SaveBatch на каждом переходе/закрытии создавал новую ревизию, запись истории и перезаписывал каталог даже без правок. Collect/CollectSection/вставка измерений не проверяли результат завершения редактирования.
- Исправлено: сравнение JSON (Revision исключена из сериализации) после проверки optimistic revision, без изменения истории/каталога на точном no-op; проверка CommitEdit, сохранение выбранного раздела при отказе, обработка ошибки в кнопке шаблона и вставке. SQL check дополнен проверкой no-op. Приёмка: переход между разделами с ошибкой в ячейке, повтор Save/Close, вставка, обычное редактирование, сравнение истории/каталога. Статические проверки выполнены, Windows/SQL не запускались.



### Источник: docs/FUNCTIONAL_BUG_TODO_20261124.md

## BUG-F45 — P0 — исправлено в коде, Windows/SQL-приёмка открыта: восстановление архива ПТО удаляло файлы при неопределённом COMMIT
- 29.11.2026: статическая сверка и конкретные сценарии отказа SQL/файлов; фактическая приёмка не выполнена. [Отчёт](ACCEPTANCE_FILE_RECOVERY_20261129.md).
- PtoBackup.Restore удалял опубликованный каталог при любой ошибке Import, включая потерю подтверждения фиксации SQL. Pilot guard срабатывал только после распаковки и публикации файлов.
- Исправлено: Import использует общий PtoCommitUncertainException; при неопределённом COMMIT каталог сохраняется, путь сообщается пользователю. При обычном отказе до COMMIT очистка остаётся. Pilot guard проверяется до действий с архивом. Приёмка: обрыв на COMMIT, обычный rollback, запрет production до изменения файлов, сверка записей и SHA-256. Сиротские файлы при неопределённом исходе сохраняются намеренно.



### Источник: docs/UI_VISUAL_TODO_20261124.md

- [ ] АОСР — PtoWindow, PtoEditorWindow
- [ ] Сертификаты/ВОР — PtoCertificatesWindow, PtoVorWindow
- [ ] Паспорта — PassportsWindow
- [ ] Склад металла — MetalWarehouseWindow
- [ ] Учёт металла — MetalRegisterWindow

### Источник: docs/CONTEXT_MENU_TODO_20261124.md — прежняя смешанная область

- [ ] CTX-012 P1: меню карточки объекта MainWindow.xaml.cs:544+ vs object_view.py:254–260. Сверить импорт, завершение/возврат, год, удаление, паспортное расширение C#, разделители, архивные ограничения. Сверить подписанный PDF object_view.py:151–152 с вложениями C# и фактическим сценарием выбора/открытия.

### Источник: docs/CONTEXT_MENU_TODO_20261124.md — прежняя смешанная область

- [ ] CTX-013 P1 подтверждено: MainWindow.Navigation.cs:19–89 и MainWindow.xaml:418–432 vs main_window.py:1282–1325. Разное размещение Настроек (в Сервис), ПТО, писем, склада, справочников, журнала/корзины; в проверенном динамическом меню не видно «Найти везде Ctrl+P», «Как работать F1», резервного копирования и SQL-подключения. Проверить альтернативные точки входа, добавить меню по эталону для доступных функций. Не переносить SQLite команды; адаптировать подключение SQL Server, резервирование по архитектуре.

### Источник: docs/CONTEXT_MENU_TODO_20261124.md — прежняя смешанная область

- [ ] CTX-014 P2: глобальный SidebarMenuHeader шаблон MainWindow.xaml:63+ — проверить направление первого popup (вниз), подменю вправо, Esc, фокус, привязку PlacementTarget, галочку ПТО, эксклюзивный выбор размера шрифта, иконки каждого пункта.
