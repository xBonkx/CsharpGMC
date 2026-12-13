# SQL-CONCUR-01 — исторический срез архитектурной ревизии

**Уточнение владельца после создания документа:** архитектуру и реализацию продолжает текущий исполнитель до остановки владельцем. Предложенная ниже передача/пауза отменена; это исторический срез b36f9098. [Текущий план](SQL_CONCURRENCY_TODO_20261213.md).

13.12.2026. По первоначально неверно понятому сообщению владельца тяжёлую архитектуру предлагается передать GPT 6.2; текущий исполнитель не продолжает проектирование Undo/FIFO/cutover. Другой агент автоматически не запущен. Базовый проверенный код: **b36f9098**, отправлен в origin/main.

## Цель владельца

Независимые изменения разных документов, строк одной сметы и разных независимых полей одной строки не должны упираться в общий meta.rev либо эксклюзивный замок сметы. Нужны пакетные SQL-записи, меньше обращений/задержек, точные конфликты, сохранность ввода и собственный Undo. На этом ПК только тестовая БД. [Самостоятельный TODO](SQL_CONCURRENCY_TODO_20261213.md) вне Ф61:54 конечных задач,37 NOT STARTED/17 PARTIAL/0 DONE.

## Проверенное состояние

- Общие immutable intent/originals, ordered logical scope plan, shared executor, epoch/admitted adapters, candidate SQL guards, exact receipt/journal и terminal fence. Session context — compatibility fence, не авторизация.
- Первый реальный ограниченный adapter: note обычного unlinked КП, schema28, без company. Shared parents/dependencies + Exclusive note field; проверки подписи, архива, identity и принадлежности в mutation transaction. UI writers приложения пока старые.
- Общий single/batch engine, явно атомарная группа1–32 notes. Read originals/validation/DML+audit пакетно; один общий receipt/COMMIT. Независимые FIFO-команды автоматически в atomic group не объединяются.
-54/54 адресных SQL checks PASS на retained isolated fixture;32 отдельных saves192 commands/32 COMMIT, atomic32 —6/1. Это provider commands, не TCP packets, не end-to-end UI latency. Два workers одного процесса не заменяют две WPF-сессии.

Подробные доказательства: [note](SQL_CONCURRENCY_NOTE_20261213.md), [batch](SQL_CONCURRENCY_BATCH_20261213.md), [admission](SQL_CONCURRENCY_ADMISSION_20261213.md), [receipts](SQL_CONCURRENCY_RECEIPTS_20261213.md), [protocol](SQL_CONCURRENCY_PROTOCOL_20261213.md), [inventory](SQL_CONCURRENCY_INVENTORY_20261213.md). Последний fixture: `artifacts/sql-concurrency/baseline-20261213T074016Z`, retained/stopped. Полный suite не запускался.

## Что требуется решить архитектурной ревизии

1. Проверить полноту scopes/конфликтов: зависимости membership/structure/state/identity, допустимый mixed mode, отсутствие скрытых общих range locks и эксклюзивного document guard. Guard admission пока не доказывает корректность всех adapters.
2. Утвердить точные originals и их жизнь в существующих FIFO/gates: repeated pending edits, cancel/close/document generation, confirmed receipt publication, unknown COMMIT и durable pending intents. Не создавать вторую очередь.
3. Определить общий Undo/Redo по своим receipts. Важный неразрешённый случай: normal input Trim нельзя применять к inverse, который обязан точно восстановить SQL NULL/whitespace. Нового рабочего Undo ещё нет.
4. Согласовать journal ownership/notification scopes и commit-version cursor; Change Tracking проверен пока на probe table, не внедрён на реальный журнал. Identity insert order не является commit order. Retention/epoch/terminal fences нельзя очищать без доказанного протокола.
5. Проверить поддержку schema31/32 и legal/company/agreement ownership, linked stages/acts, формулы/агрегаты/округления; сформировать конечную матрицу остальных writers. Текущий note adapter намеренно отвергает эти случаи.
6. Утвердить границы atomic groups и независимых FIFO-команд, лимиты по числу/времени, backpressure, поведение конфликтов и сохранность истории. Нужны bulk/create/delete/generated IDs, сейчас intent адресует существующие положительные ID.
7. Утвердить migration/permissions/compatibility/rollback и порядок cutover только после полного покрытия действующих writers. Не включать candidate guards на БД старого приложения.

## Как работать, не мешая друг другу

Текущий AGENTS требует одного агента, изменяющего проект. Без отдельного изменения этого правила безопасный вариант: GPT6.2 делает read-only архитектурную ревизию/решения, текущий исполнитель — read-only инвентарь и анализ имеющихся измерений; затем один согласованный исполнитель вносит код. Параллельное редактирование Core/очереди/общих tests не начинать автоматически. Если владелец назначит отдельные области параллельной реализации, сначала зафиксировать границы файлов/контрактов и соблюдать их.

Незавершённый, не собранный и не проверенный набросок Undo убран из исходников и сохранён только локально: `artifacts/sql-concurrency/undo-prototype-unverified-20261213`. Он не часть b36f9098 и не доказательство готовности. Чужой untracked `tools/f61-lab/.packages/` сохранён.

DDL/migration существующих БД, выпуск и полный релизный прогон этим документом не разрешены. Фикстуры не удалять, hosts не менять, отключённые ПТО/паспорта/металл не включать. Текущие результаты — проверяемый backend-образец для ревизии, не утверждённая архитектура всей программы.
