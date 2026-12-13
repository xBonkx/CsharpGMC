# Границы Step8

- Read scope: один договор, системы, позиции, закупки и supplier context опубликованного точного SQL baseline. Межсоединительного общего кэша нет: вызов из существующей view, привязанной к connection/document. DTO собираются в Task.Run, не на UI.
- Write scope: отсутствует; writer/FIFO/транзакции/COMMIT/конфликты/meta.rev/Undo не менялись. Специальные writer-тесты для новой операции неприменимы; новую общую двухклиентную приёмку не заявляем.
- До чтения: прежний CapturePublishedCostBaseline с force/edit/busy/unsettled gates. В worker: guarded Open, SQL revision, ContractId/IsSqlReadback/equal revision. После: прежний SQL revision fence и cancellation/version/detached/ConfirmCostTabRevision. Старый SQL fallback сохранён.
- Financial parity: те же Money.FromDouble, null/defaults, order/id, out_of_kp, LEFT JOIN, fact??plan, transport/locked, Work/Area. Неоднозначные suppliers/дубли/недостающие поля дают fallback, а не угадывание. Cancellation не поглощается.
- Новая проекция вынесена отдельно; EstimateView.Materials.cs изменён на3 строки вызова существующего worker. Размеры всех затронутых файлов до/после и diff в manifest.json; отдельного расширения ответственности UI-класса нет.
- Проверка жизненного цикла здесь unit/source guards; отдельные реальные WPF close/cancel/error эксперименты Step6 не выдаём за выполненные для этого шага. Живые Step8 проверки — parity и read-only FirstMaterials.
- Свежий retained workflow не трогает hosts и не содержит DROP DATABASE. После ошибки сохраняет базу и логи. Метаданные ownership не удалять. Старые cleanup-команды закрыты актуальными constraints.
