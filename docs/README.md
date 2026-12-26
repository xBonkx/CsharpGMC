# Документация GMC-Смета — карта чтения

## Начать работу

Для S‑01 открыть [команды и указатель](S1_START.md), затем раздел своего R-ID в едином указателе и нужный пункт [SQL](SQL_CONCURRENCY_TODO_20261213.md). Пример поиска по карточке — `rg -n --max-columns 180 --max-columns-preview 'R27[.]02\b' S1_REMAINING_STEPS_20261214.md` из docs. В карточке заменить сводку. Подробности добавлять только по ссылке «История» у ID. Для переданных задач искать в [приёмке](S1_ACCEPTANCE.md), для завершённых — в [доказательствах](S1_COMPLETED.md).

1. [Рабочие задачи](EXECUTION_TODO_20261128.md) — конкретные пакеты незавершённой реализации, тестов и приёмки.
2. [Приёмка старых CODE READY](ACCEPTANCE_TODO.md) — список практических проверок; не дублировать родительские ID и доказательства.
3. [AGENTS.md](../AGENTS.md) — обязательные правила, SQL и релиз.
4. [CURRENT_TASK](../CURRENT_TASK.md) — короткий чекпоинт. Не читать исторический индекс целиком.
5. [MASTER_TODO](MASTER_TODO.md) — родительский реестр и сводка; не суммировать с дочерней очередью.

## Профильные источники — читать только по выбранному ID

| Область | Источник |
|---|---|
| Функциональные дефекты | [BUG TODO](FUNCTIONAL_BUG_TODO_20261124.md) |
| Скорость | [PERF TODO](PERFORMANCE_TODO_20261124.md), [benchmark](REMOTE_SQL_BENCHMARK.md) |
| Меню | [CTX TODO](CONTEXT_MENU_TODO_20261124.md) |
| Дизайн | [UI TODO](UI_VISUAL_TODO_20261124.md), [сводная](COST_SUMMARY_VISUAL_TODO_20261125.md), [WPF audit](WPF_VISUAL_AUDIT.md) |
| Договоры | [AGR TODO](AGREEMENT_ANNEX_TODO_20261127.md), [модель](AGREEMENT_STORAGE_PROPOSAL_20261127.md), [карта](MAP.md) |
| Совместная запись и скорость SQL | [SQL-CONCUR-01: отдельный TODO, 54 подзадачи](SQL_CONCURRENCY_TODO_20261213.md) |
| Архитектура | [ARCH TODO](ARCHITECTURE_SIZE_TODO_20261126.md) |
| Лишнее, устаревшее, быстродействие, тесты исходников | [Аудит кода 20.12.2026](CODE_AUDIT_20261220.md) — статический срез по `9f616b7e4`, предложения не являются поручением |
| Тестовый режим | [DEMO TODO](DEMO_MODE_TODO_20261128.md) |
| Перенос, выпуск, SQL | [Python parity](PYTHON_0664_TO_0679_PARITY.md), [SQL release](SQL_MIGRATION_RELEASE_TODO.md), [миграция](MIGRATION.md), [Pilot E2E](SQL_PILOT_E2E.md), [Remote setup](REMOTE_SQL_SETUP.md) |
| Экспорт | [КС](KS_EXPORT_PARITY.md), [Golden КС](KS_FORMS_GOLDEN_ACCEPTANCE.md), [Golden документы](DOCUMENTS_GOLDEN_ACCEPTANCE.md), [DOCX](DOCX_PARITY_ACCEPTANCE.md), [договоры](CONTRACT_EXPORT_ACCEPTANCE_20261121.md) |
| Будущие улучшения | [контрагенты](COUNTERPARTIES_TODO_20261127.md) — отложено, не блокирует релиз |
| Новые возможности после S‑01 | [S1_FUTURE_FEATURES](S1_FUTURE_FEATURES.md) — не блокируют S‑01, не Code Done |
| КС-2/КС-3 2.0 | [Единое рабочее пространство](KS_WORKSPACE_V2_TODO.md) — активная реализация по указанию пользователя, без отдельного реестра; [UX TODO v1.19](KS_WORKSPACE_UX_TODO_20261130.md) |
| ГРАНД-Смета → КС-2/КС-3 | [GRAND-KS-01](GRAND_KS_IMPORT_TODO_20261202.md) — P1, read-only XML reader в работе; [финансовый аудит](GRAND_KS_FINANCIAL_AUDIT_20261202.md) |
| Выпуски и подтверждённая приёмка | [CHANGELOG](CHANGELOG.md) |

Прочие `*_PARITY*`, `*_ACCEPTANCE*`, `DESIGN_PASS_*` и профильные аудиты — адресные критерии и доказательства, не второй активный TODO. Сохраняются, поскольку на них ссылаются задания и история; не перечитывать целиком и не копировать в MASTER/CURRENT_TASK. `ROADMAP`, `SMALL_TASKS`, старые SQL/переносные документы — исторический контекст, не самостоятельный счётчик новых задач. Исторический план зачистки файлового backend не означает разрешение его поддерживать.

## Архивы

26.12.2026: отчёты по полностью принятым задачам, старые версии регламентов и устаревшие исторические планы убраны из рабочей папки. Их полные тексты доступны в [снимке до очистки](https://github.com/xBonkx/CsharpGMC/tree/78ead1ca0c815bdba50ec86b5c809ffb1b1e51d2/docs); ссылки из реестров указывают на точную версию. Статусы, ID, открытые критерии и действующие инструкции оставлены.

Дополнение: два прежних журнала S‑01/SQL, устаревшие передачи между агентами и отдельные отчёты завершённых подпунктов перенесены в [следующий исторический снимок](https://github.com/xBonkx/CsharpGMC/tree/7e7dab0957a0a60631027af6185f377c9c06a100/docs). Рабочие карточки, актуальные SQL-критерии и очереди приёмки сохранены.

[Завершённые задачи MASTER](MASTER_DONE.md) · [Приёмка](ACCEPTANCE_DONE.md) · [Пакеты](EXECUTION_DONE.md) · [S‑01 по номеру](S1_COMPLETED.md). Открывать по ID для проверки доказательств, регрессии или пересчёта. [Как переносить](PROJECT_WORKFLOW.md#todo).

[Снимок до сокращения](https://github.com/xBonkx/CsharpGMC/tree/7c26a7f0600f77f8fb3c4ee8816fafb378d65fc5/docs). Локально — `git show 7c26a7f06:docs/MASTER_TODO.md` с нужным путём.

[S‑01: единый план совместного редактирования](S1_START.md) · [Изолированный стенд и доказательства](../tools/f61-lab/README.md).

13.12.2026: [PERF-015/016 — смета: правка, Undo, серия правок и закрытие во время записи](PERF_015_016_ESTIMATE_WRITE_LIVE_ACCEPTANCE_20261213.md), PERF-015 DONE, PERF-016 PARTIAL.

13.12.2026: [PERF-009/040 — смета: открытие из кэша с проверкой актуальности и живой поиск](https://github.com/xBonkx/CsharpGMC/blob/78ead1ca0c815bdba50ec86b5c809ffb1b1e51d2/docs/PERF_009_040_ESTIMATE_LIVE_ACCEPTANCE_20261213.md), DONE.

13.12.2026: [PERF-034/020 — руководитель и акты: живой WPF, отмена, последний режим, быстрые переходы](https://github.com/xBonkx/CsharpGMC/blob/78ead1ca0c815bdba50ec86b5c809ffb1b1e51d2/docs/PERF_034_020_DIRECTOR_ACTS_LIVE_ACCEPTANCE_20261213.md), DONE.

13.12.2026: [PERF-027/028 — выдача: живой WPF, SQL вне UI-потока, кэш по ревизии](https://github.com/xBonkx/CsharpGMC/blob/78ead1ca0c815bdba50ec86b5c809ffb1b1e51d2/docs/PERF_027_028_SHIPMENT_LIVE_ACCEPTANCE_20261213.md), DONE.

Исправление 01.12.2026: [STAGE-UNDO-01 — Undo/Redo внутри открытого этапа](https://github.com/xBonkx/CsharpGMC/blob/7e7dab0957a0a60631027af6185f377c9c06a100/docs/STAGE_UNDO_FIX_20261201.md), данные/связи/остаток, SQL и реальный WPF.

Приёмка 01.12.2026: [BUG-F33 — цены СМР, Undo/Redo и отказ COMMIT](https://github.com/xBonkx/CsharpGMC/blob/78ead1ca0c815bdba50ec86b5c809ffb1b1e51d2/docs/ACCEPTANCE_BUGF33_20261201.md).


- [Полный CURRENT_TASK до очистки 20.12](https://github.com/xBonkx/CsharpGMC/blob/bfd6a24655f428700a047270c6e9d9e26b78f06b/CURRENT_TASK.md) — исходный журнал со всеми записями. Открывать по дате или ID.
- [Старые Issues](https://github.com/xBonkx/CsharpGMC/blob/78ead1ca0c815bdba50ec86b5c809ffb1b1e51d2/docs/ARCHIVE_OPEN_ISSUES.md) — указатель на сохранённые полные тела 35 задач.
- [CURRENT_TASK 25.11](https://github.com/xBonkx/CsharpGMC/blob/78ead1ca0c815bdba50ec86b5c809ffb1b1e51d2/docs/CURRENT_TASK_ARCHIVE_20261125.md), [до №64](https://github.com/xBonkx/CsharpGMC/blob/78ead1ca0c815bdba50ec86b5c809ffb1b1e51d2/docs/CURRENT_TASK_ARCHIVE_THROUGH_64.md) — исторические чекпоинты.
- [Старые правила root](https://github.com/xBonkx/CsharpGMC/blob/78ead1ca0c815bdba50ec86b5c809ffb1b1e51d2/docs/ARCHIVE_AGENTS_ROOT.md), [C#](https://github.com/xBonkx/CsharpGMC/blob/78ead1ca0c815bdba50ec86b5c809ffb1b1e51d2/docs/ARCHIVE_AGENTS_CSHARP.md) — не действуют вместо актуального AGENTS.
- [Полный MASTER до очистки](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/docs/MASTER_TODO.md), [полный CURRENT_TASK до очистки](https://github.com/xBonkx/CsharpGMC/blob/c00f4c32d3faea3e9db33a31ca07c0207df3a376/CURRENT_TASK.md) — закреплённые версии со всеми подробностями.
- Для локального чтения исторического файла: `git show c00f4c32d3faea3e9db33a31ca07c0207df3a376:путь/к/файлу` (в shallow clone сначала получить соответствующий commit).

28.11.2026: исторические тексты не удалены из Git, но из рабочей копии убраны дублирующие длинные журналы и тела архивов; прежние пути и заголовки сохранены как указатели. Профильные критерии и текущие строки статусов не заменены архивом.

## Как вести документацию дальше

Параллельность и распределение задают [актуальные правила](../AGENTS.md) и последнее поручение владельца; не создавать отдельные коммиты занятости. Подробное доказательство — **один** профильный документ/отчёт. Список задач: статус и короткая ссылка. MASTER: статус родителя, сводка, краткое evidence. CURRENT_TASK: свежая сводка и короткая ссылка. Старую сводку оставлять в pinned-снимке, а не превращать рабочий файл в журнал. Не дублировать отчёты. При сокращении сохранять pinned snapshot, ссылки, критерии и доказательства.
