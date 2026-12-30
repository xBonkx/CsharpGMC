# Документация GMC-Смета — карта чтения

## Начать работу

Для S‑01 открыть [команды и указатель](S1_START.md), затем раздел своего R-ID в едином указателе и нужный пункт [SQL](SQL_CONCURRENCY_TODO_20261213.md). Пример поиска по карточке — `rg -n --max-columns 180 --max-columns-preview 'R27[.]02\b' S1_REMAINING_STEPS_20261214.md` из docs. В карточке заменить сводку. Подробности добавлять только по ссылке «История» у ID. Для переданных задач искать в [приёмке](S1_ACCEPTANCE.md), для завершённых — в [доказательствах](https://github.com/xBonkx/CsharpGMC/blob/5df964aeb0aa045f586e4d0d287548ac9fd4cb7c/docs/S1_COMPLETED.md).

1. [Рабочие задачи](EXECUTION_TODO_20261128.md) — конкретные пакеты незавершённой реализации, тестов и приёмки.
2. [Приёмка старых CODE READY](ACCEPTANCE_TODO.md) — список практических проверок; не дублировать родительские ID и доказательства.
3. [AGENTS.md](../AGENTS.md) — обязательные правила, SQL и релиз.
4. [CURRENT_TASK](../CURRENT_TASK.md) — короткий чекпоинт. Не читать исторический индекс целиком.
5. [MASTER_TODO](MASTER_TODO.md) — родительский реестр и сводка; не суммировать с дочерней очередью.

## Профильные источники — читать только по выбранному ID

| Область | Источник |
|---|---|
| Устаревший код | [S-02](S2_LEGACY_TODO.md) · P2, параллельно |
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

Завершённые задачи больше не хранятся отдельно в рабочем дереве. История до очистки: [MASTER](https://github.com/xBonkx/CsharpGMC/blob/5df964aeb0aa045f586e4d0d287548ac9fd4cb7c/docs/MASTER_DONE.md) · [Приёмка](https://github.com/xBonkx/CsharpGMC/blob/5df964aeb0aa045f586e4d0d287548ac9fd4cb7c/docs/ACCEPTANCE_DONE.md) · [Пакеты](https://github.com/xBonkx/CsharpGMC/blob/5df964aeb0aa045f586e4d0d287548ac9fd4cb7c/docs/EXECUTION_DONE.md) · [S‑01 по номеру](https://github.com/xBonkx/CsharpGMC/blob/5df964aeb0aa045f586e4d0d287548ac9fd4cb7c/docs/S1_COMPLETED.md). Открывать по ID; [правила удаления](PROJECT_WORKFLOW.md#todo).
[S‑01: единый план](S1_START.md) · [Изолированный стенд и доказательства](../tools/f61-lab/README.md).
[PERF-015/016 — правка, Undo, серия правок и закрытие сметы во время записи](PERF_015_016_ESTIMATE_WRITE_LIVE_ACCEPTANCE_20261213.md) (015 DONE, 016 PARTIAL).

Полные отчёты, прежние правила/чекпоинты и старые исторические планы хранятся в Git, не в рабочей очереди. [Перечень архивов с датами и точными ссылками на отдельные документы](https://github.com/xBonkx/CsharpGMC/blob/8a7a5a39923ebe725dedf53e34ee2ff047c8ce6e/docs/README.md#архивы). Основные снимки: [до очистки 26.12](https://github.com/xBonkx/CsharpGMC/tree/78ead1ca0c815bdba50ec86b5c809ffb1b1e51d2/docs), [следующая очистка](https://github.com/xBonkx/CsharpGMC/tree/7e7dab0957a0a60631027af6185f377c9c06a100/docs), [до сокращения](https://github.com/xBonkx/CsharpGMC/tree/7c26a7f0600f77f8fb3c4ee8816fafb378d65fc5/docs). Локально — `git show 7c26a7f06:docs/MASTER_TODO.md` с нужным путём и SHA (shallow clone может требовать получения commit).

## Как вести документацию дальше

Параллельность и распределение задают [актуальные правила](../AGENTS.md) и последнее поручение владельца; не создавать отдельные коммиты занятости. Подробное доказательство — **один** профильный документ/отчёт. Список задач: статус и короткая ссылка. MASTER: статус родителя, сводка, краткое evidence. CURRENT_TASK: свежая сводка и короткая ссылка. Старую сводку оставлять в pinned-снимке, а не превращать рабочий файл в журнал. Не дублировать отчёты. При сокращении сохранять pinned snapshot, ссылки, критерии и доказательства.
