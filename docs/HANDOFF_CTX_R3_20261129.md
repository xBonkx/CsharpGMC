# ТЗ r3 — продолжение работ по CTX (приёмка + исправление CTX-020.01), 29.11.2026

Рук-off для следующей сессии агента. Владелец не программист — технические параметры определять самостоятельно, не задавать технических вопросов. Прочти канонический корневой [AGENTS.md](../AGENTS.md) свежего клона (брони, статусы, экономия токенов, push fast-forward без force).

## Состояние main
`dce0696a` — r2 приёмки CTX завершена ([отчёт §r2](ACCEPTANCE_CTX_20261129.md)): 28 ID CODE READY, **CTX-020 PARTIAL** — дефект silent-write. Базис на `fc6fc8f0`: 4039/4039 Release, E2E 48/48, Golden 36/36.

**Дефект (repro 6×, свежие инстансы):** «Снять блокировку сметы» и «Удалить» (строка сметы) после confirm-диалога молча не persistятся: SQL без изменений (`locked=True` / строка на месте), meta.rev не меняется, change_log не пополняется, ошибки пользователю нет. При этом «Заблокировать…», «Добавить строку», price-batch, indent — persist нормально. Код: `EstimateView.Header.cs` SaveHeaderMutationAsync/LockToggle_Click, `SqlServerWorkspace.SetContractLocked`, удаление строк — `EstimateView.Cells.cs` (путь grid-Delete).

**Demo-состояние** (`GmcSmetaPilot_Test_Agreement_Demo_e390aff745b0`, записи только через demo-режим приложения): КП-2 (contract id=2) `locked=True` (не снимается из-за дефекта); КП-1 (id=1) содержит пустую строку id=2822 (не удаляется из-за дефекта); у ДЕМО-001 (id=3) создан акт «КС-2 № ДЕМО-КС-1» (легитимно, r2). После исправления — восстановить: unlock КП-2 → `locked=False`, удалить строку id=2822 → КП-1 cnt=100.

## Задачи (приоритет)
1. **CTX-020.01 (EXECUTION_TODO, P0)** — исправить silent-write: найти причину (подозрение: после lock не публикуется новая meta.rev в `_serverRevision`/`_publishedEstimateRevision` → CheckRevision даёт DBConcurrencyException → catch глушит; проверить также путь удаления строк). Исправить + показать ошибку пользователю (SetStatus error), а не молча. Регресс-тесты Core.Tests: persist unlock, persist удаления строки. Прогон 4039+/4039+.
2. **Живое восстановление demo** (свой инстанс v1.12.0 `--demo`, записи только через приложение): unlock КП-2 → SQL `locked=False`; удалить пустую строку КП-1 → `cnt=100`. SQL-читать через `System.Data.SqlClient` (sqlcmd нет): `Server=lpc:.;Database=<база>;Trusted_Connection=True;TrustServerCertificate=True`.
3. **Приёмка CTX r3** — забронировать в [ACCEPTANCE_TODO](ACCEPTANCE_TODO.md) (единый реестр броней; отдельный коммит брони до проверок, push до начала), повторить живьём с SQL-верификацией unlock/удаление → CTX-020 CODE READY (DONE только при полном исполнении исходного критерия MASTER). Обновить [отчёт §r2](ACCEPTANCE_CTX_20261129.md) ДОПОЛНЕНИЕМ (не плодить копии).
4. **Two-client stale-guard живьём** (CTX-002/010): A правит ячейку «Кол-во» строки 2 грида сметы КП-1 (двойной клик по колонке «Кол-во», ввод, Enter); B (второй свой инстанс `--demo`, та же база) ПКМ по той же строке → команда записи («Удалить»/«Добавить строку») → ждать сообщение «Смета изменилась…» (#32770 или статус-строка). Грабли r2: убедиться, что A находится именно на гриде сметы (rect.x≈558, не 807 — иначе правка уйдёт в грид актов КС-2).
5. **«Очистить {поле}» (CTX-024)**: заполнить clearable-поле строки материалов живьём (или найти строку с заполненным), ПКМ → «Очистить {поле} Backspace» → SQL-проверка очистки → undo.
6. После каждого блока: статусы per ID в ACCEPTANCE_TODO, evidence, пересчёт сводок; финальный полный Release-прогон; push fast-forward; перед push перечитать обе очереди (ACCEPTANCE_TODO и EXECUTION_TODO_20261128), после push — перечитать main.

## Среда
- Windows 10, dotnet 10, SQL Server default instance `localhost` (MSSQLSERVER), sqlcmd НЕТ — SQL из PowerShell через System.Data.SqlClient.
- Свой инстанс: `dotnet build src/GmcSmeta.App -c Release -p:Version=1.12.0` → `src/GmcSmeta.App/bin/Release/net10.0-windows/GMC-Smeta-Next.exe --demo GmcSmetaPilot_Test_Agreement_Demo_e390aff745b0`.
- E2E: `GMC_PILOT_E2E_ADMIN='Server=localhost;Database=master;Trusted_Connection=True;TrustServerCertificate=True' dotnet run --project tests/GmcSmeta.Pilot.E2E -c Release` (48/48, своя БД, сама удаляет). Golden: `GMC_KS_GOLDEN_OUTPUT=<каталог> dotnet run --project tests/GmcSmeta.KsGoldenChecks/GmcSmeta.KsGoldenChecks.csproj -c Release` (36/36; не запускать при живом инстансе приложения — DLL lock).
- UIA-харнесс переиспользовать: `C:\Users\user\gmc-acc-ctx-r2\uia\` (common.ps1 + common2.ps1 [foreground-guard] + common3.ps1 [BG-клики] + туры-примеры r2: tour_slot1d/1e, tour_kp1b/1c, tour_acts2/6, tour_2client, tour_delrow3). НОВЫЙ уникальный ID агента (прошлые: zcode-acc-ctx-20261129, zcode-acc-ctx-r2-20261129 — завершены).
- Открытый leftover прошлых агентов НЕ ТРОГАТЬ: `GMC-Smeta-Next.exe` PID 34132 из `gmc-accept-acc1`. Открытые экземпляры владельца (Python-эталон, launcher) не трогать. Владелец работает за машиной (Revit поверх): перед серией кликов спросить про GUI-слот; фокус чужих окон не воровать.

## Грабли r2 (реальные ошибки, экономь время)
- ContextMenu (ПКМ-меню) физически не держится открытым в неактивном окне (StaysOpen=false) — интерактив требует активного окна владельца (GUI-слот), фоном — только UIA-паттерны (Invoke/Select/Expand) и дампы.
- WPF переиспользует hwnd попапа одного ContextMenu — дампить ВСЕ HwndWrapper-попапы (Dump-MenuByHwnd-стиль, без фильтра known-hwnd), меню опознавать по содержимому.
- Кнопки тулбаров — часто НЕ ControlType.Button (кастом) — искать по имени среди всех элементов или координатно; NameProperty в UIA — ТОЧНОЕ равенство (contains — руками по FindAll).
- MessageBox-подтверждения: ловить #32770 с ретраем до ~10 с (появляется не мгновенно); «Да» через InvokePattern.
- Строки грида в UIA не экспонируются (виртуализация) — клики по координатам от rect грида; якорная строка — по содержимому пунктов меню («(413)» и т.п.).
- Меню «Действий» после успешного confirm иногда требуется переоткрыть; после неудачной записи приложение входит в conflict-состояние (Write-команды disabled до «Обновить из SQL Server»).
- PowerShell 5.1: `@($rect.Y + 45, ...)` падает (op_Addition на Object[]) — собирать массив через `+=`; s/// с `/` в replacement — только s{}{}; .ps1 с кириллицей — UTF-8 c BOM либо ASCII-only через [char]0x04xx; heredoc в bash — один на вызов (мульти обрывается); $pid — reserved (использовать $procId).
- MSYS sed ломает UTF-8-CRLF — правки очередей только perl с open '<:raw'; `(\r?\n)$` с /m не матчится после поглощённого \n — якорить группой.
- Excel COM после таймаута оставляет EXCEL.EXE-сироты — убивать; быстрый разбор xlsx — unzip + grep XML.
