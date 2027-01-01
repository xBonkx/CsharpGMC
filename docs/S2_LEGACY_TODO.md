# S-02 · Удаление устаревшего кода GMC-Сметы

P2 · 28.12.2026: владелец поручил параллельную безопасную чистку legacy. 8 открытых задач (6 PARTIAL, 2 NOT STARTED). Очередь отдельная от четырёх списков [MASTER](MASTER_TODO.md), [S-01](S1_START.md) и унификации. Сначала стабилизировать соответствующий сценарий S-01. Повторно использовать его приёмку и ссылаться на существующий ID при пересечении.

На [0cc5b70](https://github.com/xBonkx/CsharpGMC/tree/0cc5b70be49507b22cfbf597b5b9232c732cdda2) в просмотренных исходниках найдено 107 мест прямого вызова SqlServerDatabase.Revision / RevisionAsync в 41 файле. Это ориентир для проверки достижимости. Часть веток обслуживает старый режим. Косвенные вызовы, SQL-строки и другие способы чтения сюда не входят.

| ID | Где начать | Критерий окончания | Статус |
|---|---|---|---|
| S2-01 | SqlWriteClientAdmission.cs, Revision, ReadLegacyRevision, LockLegacyRevision, meta.rev | Для каждого пути указать вызывающую команду, режим, замену, тест и решение оставить / перенести / удалить. Отложенные модули только отметить. | PARTIAL |
| S2-02 | EstimateView.Cells, IdentityCells, Groups, ScopedCells | Удалить доказанно недостижимые обработчики после проверки XAML, привязок, горячих клавиш и динамических вызовов. Ввод, отмена и восстановление после ошибки проверены. | PARTIAL |
| S2-03 | EstimateView.Materials, CostSummary, CostTotals, CostFinancialSnapshot | Перевести оставшиеся рабочие чтения на локальные снимки. На первом открытии и возврате без изменений нет лишней загрузки всего договора. | PARTIAL |
| S2-04 | CostTabQueue, CostSummary.Queue, ContractCellSaveQueue | После приёмки замены убрать старые ветки записи по одной. Подтвердить FIFO, конфликт, отсутствие повтора при неизвестном результате и Undo. | PARTIAL |
| S2-05 | MainWindow.SqlServer, DocumentMutation, ObjectCards, ExcelImport | Проверить создание, копию, архив и импорт. Исключить переход S-01 на старый путь при ошибке. Проверить отмену и повторное открытие. | PARTIAL |
| S2-06 | ActsEditorView.Loading, PreSign, ContractActsWorkspace, SqlServerStages | Проверить КС-2, КС-3, остатки, этапы, подпись и повторное открытие. Защищённые суммы и документы сохраняются. | PARTIAL |
| S2-07 | ProcurementPane.Loading, ShipmentsPane.Loading, SqlServerProcurement, SqlServerShipments | Проверить план, факт, движение, выдачу, связи и конкурентное изменение. Убирать только заменённые ветки. | NOT STARTED |
| S2-08 | После S2-01–07, SQL и Undo | Сверить остаток с картой вызовов. Доказать отсутствие обращения к meta.rev из S-01 в строгом режиме. Сохранить явно нужную совместимость. Приложить результаты по клиентам и перечень исключений. | NOT STARTED |

Для каждой задачи указать SHA, удалённые и оставшиеся пути, разницу строк, проверки и пробелы. На изменённых путях сравнить замеры [совместной работы](S1_INPUT_BURST.md#same-kp-clients). Не удалять по одному совпадению имени. Без изменения схемы, рабочей БД и [отложенных модулей](DEFERRED_PTO_METAL_20261201.md).

28.12, df96d4bd: S2-02 убран OrdinaryCellMoneyView (нет вызовов, активный точный RootSaleOwner); S2-04 убран EnqueueMaterialNoteAfterSupplier (нет вызовов, действующий EnqueueMaterialInputAfterSupplier). Продукт −6 строк, focused Core PASS. S2-06 активные совместимые ветки сохранены. Родительские задачи открыты.

28.12, e97faacde: S2-03 общий точный native original для fallback Итогов, 1 повторное чтение → 0, +42/−12, Core PASS; [A1984](S1_ACCEPT_A1000.md#s01-accept-a1984) native differential открыт. S2-05 проверены 81 private/local методов, все действующие; удалений нет.

28.12, b6e98ac24: удалены обе недостижимые private перегрузки MaterialsSystemLabel (−6 строк), общая MaterialsProjection.SystemLabels и подготовленная карта сохранены; git grep без ссылок, адресные Core PASS. Остальные активные S2 маршруты открыты.

28.12, 9bd14b7a8: S2-03 plain Сводная без лишних четырёх денежных сложений на видимый вклад, общий CostSummaryAmounts; +13/−10, [A1995](https://github.com/xBonkx/CsharpGMC/blob/5df964aeb0aa045f586e4d0d287548ac9fd4cb7c/docs/S1_COMPLETED.md#s01-accept-a1995) exact controlled WPF 3300 PASS. Native скорость отдельно.

28.12, 3d2f6f660: S2-03 shared raw leaf label formatter, 1–2 discarded formats removed, +12/−20; [A2000](https://github.com/xBonkx/CsharpGMC/blob/5df964aeb0aa045f586e4d0d287548ac9fd4cb7c/docs/S1_COMPLETED.md#s01-accept-a2000) controlled WPF parity PASS. Native speed separately.

28.12, 0e68c9e7f: S2-03 shared search/missing index одно перечисление вместо двух, 2500 visits вместо5000; 16 masks + duplicate/cancel, [A2002](https://github.com/xBonkx/CsharpGMC/blob/5df964aeb0aa045f586e4d0d287548ac9fd4cb7c/docs/S1_COMPLETED.md#s01-accept-a2002) controlled actual parity. Native SQL/ms отдельно.
