# Архив · пакеты реализации

[Открытые записи](EXECUTION_TODO_20261128.md) · [Порядок учёта](PROJECT_WORKFLOW.md#todo)

Сохранять исходные статусы, даты, критерии и доказательства. При регрессии вернуть строку в её рабочий раздел с актуальным статусом. Исторические отметки не означают повторной проверки.

## Функциональные дефекты

| ID | Приоритет | Тип | Конкретный пакет | Критерий окончания | Статус | Evidence / агент |
|---|---|---|---|---|---|---|
| BUG-F59.01 | P1 | C | Безопасная сортировка сводных | Явная сортировка одним обновлением с восстановлением выделения, текущей ячейки и прокрутки. При активном вводе, загрузке или занятой сводной смена вида блокируется с объяснением. После подтверждения ввода сортировка доступна во время фоновой записи по COST-TAB-CHECK-02. Третий щелчок сбрасывает порядок после Sorting event. | DONE | [Приёмка](https://github.com/xBonkx/CsharpGMC/blob/78ead1ca0c815bdba50ec86b5c809ffb1b1e51d2/docs/BUG_F59_SUMMARY_SORT_20261202.md#приёмка-03122026) |
| BUG-F59.02 | P1 | T | Сборка и автоматические проверки сортировки | Release build, полный xUnit, App.Checks --offline-check; исправить только выявленные регрессии, не отключать проверки. | DONE | [Приёмка](https://github.com/xBonkx/CsharpGMC/blob/78ead1ca0c815bdba50ec86b5c809ffb1b1e51d2/docs/BUG_F59_SUMMARY_SORT_20261202.md#приёмка-03122026) |
| BUG-F59.03 | P1 | A | Windows/WPF приёмка сводных | Проверить все варианты сортировки и группировки, третий щелчок, выделение/прокрутку, активный edit/write и большую сводную; подтвердить отсутствие падения. | DONE | [Приёмка](https://github.com/xBonkx/CsharpGMC/blob/78ead1ca0c815bdba50ec86b5c809ffb1b1e51d2/docs/BUG_F59_SUMMARY_SORT_20261202.md#приёмка-03122026) |

## Контекстные меню

| ID | Приоритет | Тип | Конкретный пакет | Критерий окончания | Статус | Evidence / агент |
|---|---|---|---|---|---|---|
| CTX-047.01 | P1 | C | Инвентарь C# | Закрепить SHA и полный список XAML/CS кандидатов: popup, keyboard, editor/default, dynamic; каждый просмотрен или исключён с причиной. | DONE | 29.11: [pinned C# UI inventory](https://github.com/xBonkx/CsharpGMC/blob/e55151eb92ce59cbf41f5ce3abd8abef016fc1aa/docs/CTX_04701_CSHARP_INVENTORY_20261129.md) — 332 WPF sources scanned, 2530 lexical candidates, 841 explicit non-UI/test/tool exclusions; 1173/1173 paths accounted; semantic mapping separate; 03.12: [Контрольная приёмка](https://github.com/xBonkx/CsharpGMC/blob/e55151eb92ce59cbf41f5ce3abd8abef016fc1aa/docs/CTX_04701_CSHARP_INVENTORY_20261129.md#контрольная-приёмка-ctx-04701-и-ctx-04801--03122026). |
| CTX-047.02 | P1 | C | Инвентарь Python | Закрепить SHA и полный список .py: QMenu/QAction, right-click, shortcut, exec и editor/default; каждый кандидат классифицирован. | DONE | 29.11: [full pinned Python inventory](https://github.com/xBonkx/CsharpGMC/blob/3ca8de51692d71f4b5ba06337714d86dfd9226ff/docs/CTX_04702_PYTHON_INVENTORY_20261129.md), `2ea46ffc`; 163/163 files, 1415/1415 lexical candidates classified by kind/source role, no omissions; semantic command mapping CTX-047.03/048 and GUI acceptance separate; 03.12: [контрольная приёмка](https://github.com/xBonkx/CsharpGMC/blob/3ca8de51692d71f4b5ba06337714d86dfd9226ff/docs/CTX_04702_PYTHON_INVENTORY_20261129.md#контрольная-приёмка-03122026).; [исходный JSON-инвентарь](https://github.com/xBonkx/CsharpGMC/blob/5cb2790dd9cff1e2de2fb8ee000edbe9f1922194/docs/CTX_04702_PYTHON_INVENTORY_20261129.json). |
| CTX-048.01 | P1 | C | Схема manifest | Все исходные обязательные поля, уникальный ключ и валидация; повторно использовать существующие инструменты. | DONE | tools/local-qa/MENU_INVENTORY.md; hardened validation, resolved source locations; tests added, execution unverified; full inventory pending; 03.12: [Контрольная приёмка](https://github.com/xBonkx/CsharpGMC/blob/e55151eb92ce59cbf41f5ce3abd8abef016fc1aa/docs/CTX_04701_CSHARP_INVENTORY_20261129.md#контрольная-приёмка-ctx-04701-и-ctx-04801--03122026). |

## Архитектура

| ID | Приоритет | Тип | Конкретный пакет | Критерий окончания | Статус | Evidence / агент |
|---|---|---|---|---|---|---|
| ARCH-SIZE-01.01 | P1 | C | Полный отчёт по физическим файлам | Запустить существующий inventory по pinned SHA, проверить exclusions, размеры и top-30. | DONE | [Приёмка](ARCHITECTURE_SIZE_TODO_20261126.md#приёмка-инвентаризации-исходников-03122026) |
| ARCH-SIZE-01.02 | P1 | C | Логические partial классы и зависимости | Связь частей, ответственность и крупные методы, конечный список кандидатов; без дробления ради метрики. | DONE | [Приёмка](ARCHITECTURE_SIZE_TODO_20261126.md#приёмка-инвентаризации-исходников-03122026) |
| BASELINE-01 | P0 | T | Восстановить зелёный полный прогон xUnit: 24 упавших source/lifecycle контракта после интеграций динамических колонок/гридов (маркер FixedLedgerProblem уже обновлён, 97e2ff7e); каждый контракт сверять с намерением политики без ослабления проверок; реальные дефекты кода выносить отдельными ID | Полный `dotnet test GmcSmeta.slnx -c Release` 4038/4038; для каждого контракта зафиксирована причина расхождения (переименование/перемещение/регрессия) | DONE | 29.11: [базис восстановлен](https://github.com/xBonkx/CsharpGMC/blob/78ead1ca0c815bdba50ec86b5c809ffb1b1e51d2/docs/BASELINE_PASS_20261129.md) — 4014→4038/4038; 22 контракта — maintenance после интеграций, 2 реальных дефекта: BUG-F56 fitToPage (97e2ff7e) и пропуск 8.3-алиасов в demo-гварде (.NET 10 GetFullPath разворачивает короткие имена; raw-проверка до нормализации) |
