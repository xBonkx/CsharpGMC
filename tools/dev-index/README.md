# GMC Forge — семантический индекс

Отдельный локальный инструмент разработки (DEV-INDEX-01). Не участвует в сборке и поставке ГМЦ-Сметы, не открывает БД и не отправляет исходники наружу. Требуется установленный .NET SDK 10 и Python 3.11+. Roslyn берётся из SDK; отдельные NuGet-пакеты не устанавливаются.

## Один индекс на рабочую копию

В PowerShell из корня Forge checkout:

```powershell
$repo = (Get-Location).Path
$cache = 'D:\GMC-dev-index-cache\dev-3012'
$index = Join-Path $cache 'index.json'
New-Item -ItemType Directory -Force -Path $cache | Out-Null
# Собирается только инструмент, не приложение.
dotnet build tools/dev-index/engine/GmcSmeta.DevIndex.csproj -c Release
$dll = Join-Path $repo 'tools/dev-index/engine/bin/Release/net10.0/GmcSmeta.DevIndex.dll'
dotnet $dll build --repo $repo --out $index
python -B tools/dev-index/mcp/server.py --repo $repo --index $index query status '{}'
python -B tools/dev-index/mcp/server.py --repo $repo --index $index query definition '{"symbol":"AssignScopedMaterialsSupplierAsync","limit":5}'
python -B tools/dev-index/mcp/server.py --repo $repo --index $index query callers '{"symbol":"AssignScopedMaterialsSupplierAsync","limit":5}'
python -B tools/dev-index/mcp/server.py --repo $repo --index $index query task_context '{"query":"R33","limit":10}'
```

У каждой рабочей копии должен быть свой cache/index (не делить кеш по репозиториям или параллельным веткам). Изменение HEAD, tracked исходника или состава входных файлов требует повторного индексирования; сервер штатно отклоняет несовпадающий снимок. Не менять файлы продукта, чтобы получить индекс. Не запускать повторный индекс/компиляцию каждым агентом: передавать существующий проверенный cache path и короткие запросы. После смены SDK или локальных пакетов перестроить индекс.

## Проверяемый кеш

Новый engine записывает неизменяемый граф и отдельный `index.json.proof.json`. Команда `dotnet $dll verify-cache --repo $repo --index $index` повторно проверяет фактические входы, toolchain, зависимости, worktree и digest графа; оригинальный SHA графа не меняется. При явной проверке MCP `--verify-cache` допускает переиспользование только подтверждённого графа и возвращает исходный и проверенный SHA отдельно. По умолчанию сохраняется строгая проверка текущего HEAD. Смена исходника, toolchain или рабочей копии требует нового графа. Сторонняя неподдерживаемая конфигурация может не иметь cache proof; обычное индексирование остаётся доступным.

Для другого локального checkout используйте `gmc index status --repo ROOT`, а для явного создания недостающего кеша — `gmc index ensure --repo ROOT` (детерминированный каталог по worktree/graph key). Существующий проверенный отдельный индекс можно передать как `--candidate-index`: он не переносится и не пересобирается. Опциональный `--mcp-snippet` только печатает настройки, не сохраняет их и не меняет доверие Codex. При существующих App-only изменениях `index ensure --reuse-core <prior-index.json>` явно предлагает предыдущий доказанный Core; engine сам выбирает безопасный cold fallback. Не применять чужую копию индекса.

Реальное сравнение отдельного App-only изменения: одинаковые определения, связи и диагностика; 103,14→72,71 с (−29,5%), пик working set 881→1475,5 МиБ. Core/config/reference/inventory изменения — полный пересчёт; ускорение не включается автоматически.

## MCP на этой рабочей копии

Тот же Python-процесс умеет JSON-RPC MCP по локальному stdio. Клиенту передают абсолютный путь к файлу `mcp/server.py`, аргументы `--repo <root> --index <outside.json> stdio`. Для поддерживаемого локального Codex штатная форма регистрации: `codex mcp add gmc-forge -- python -B <absolute-server.py> --repo <root> --index <absolute-index> stdio`. Не указывать произвольные чужие каталоги и не запускать внешний сервер. Для другой рабочей копии запускать с её root/index; статические аргументы MCP не следует переносить на другой checkout вслепую. Разовый CLI доступен и без регистрации. Каждый MCP-вызов обязан передать `workspace` — абсолютный текущий корень, полученный в собственной рабочей копии через `git rev-parse --show-toplevel`; сервер сверяет его до чтения индекса. Другой checkout (даже тот же SHA) или отсутствие workspace отклоняются. Не копировать путь из результата status. Для разового CLI достаточно явного `--repo`; переключение сервером на произвольный путь запрещено.

Вызовы возвращают краткие файлы/строки, стабильные symbol ID, точные входящие/исходящие вызовы, `implementations` (реализации/переопределения/наследование), `impact` (консервативные прямые зависимости) и XAML/route/task evidence. При неоднозначном имени использовать ID; при неизвестной связи не трактовать отсутствие результата как отсутствие функциональности. MCP `source_excerpt` по exact `symbol` возвращает до 20 строк до/40 после определения (1–3 объявления), проверяя SHA байтов; не читает произвольные пути и не восстанавливает пропуски. Локальные Git-чтения MCP, route/context, affected/arch и дочерний verifier не дозагружают отсутствующие объекты partial clone и не меняют окружение родительского процесса; отсутствующая история требует явного получения вне Forge. Точный текстовый поиск `rg`/`git grep` по известному имени часто дешевле и быстрее. Forge применяют для проверяемых отношений и контекста, а не для замены простого поиска.

## Единый CLI Forge

```powershell
python -B tools/gmc-forge/gmc.py --repo $repo --index $index context R33 --brief
python -B tools/gmc-forge/gmc.py --repo $repo --index $index find --mechanism queue --compact
python -B tools/gmc-forge/gmc.py --repo $repo --index $index route MaterialsSupplier_Click
python -B tools/gmc-forge/gmc.py --repo $repo --index $index refs AssignScopedMaterialsSupplierAsync
python -B tools/gmc-forge/gmc.py build --log D:\build.log --exit-code 0
```

Контекст по ID, поиск механизма, route и refs используют один уже построенный индекс, не подменяют доказательство принятого сценария. `context --brief` / MCP `context_pack` с `brief=true` убирает повтор текста строки и лишние упоминания, сохраняет статус, явный остаток и доказательства с координатами; полный вывод доступен без флага. `build/test/perf/audit` без команды только читают указанный лог; значение `--exit-code` передавать лишь при наблюдаемом завершении. Для явного запуска добавить `-- <executable> <arguments>` и новый путь лога. Generic perf/audit возвращает COMPLETED, а не неподтверждённый PASS. Логи не перезаписываются.

Карточка канонического ID (например `R33`) показывает варианты каталога без выбора runner. Если нужны только указатели, MCP `scenario_refs` (`workspace`, `task_id`, `limit` 1–8) работает без Roslyn: список по R33 или точные исходники/тест/runner/история по варианту. Не заменяет полный `context_pack` и не запускает сценарий. `audit_docs(scenarios=true)` / `gmc audit --docs --scenarios` проверяет весь каталог: точные устаревшие указатели отдельно от недоступной истории. В пределах одного запроса повторные успешно прочитанные Git blobs переиспользуются по SHA/пути (8 МиБ оценочного бюджета, 64 файла); dirty/HEAD и недоступные объекты не кешируются. Для планирования сценария: `gmc verify ID --repo ROOT --index CACHE --verify-cache`. `READY_PLAN_ONLY` не является запуском или приёмкой. Для стенда — `gmc lab --plan`; точные обязательные поля metadata-only manifest и границы текущего runner описаны в [контракте lab](../gmc-forge/lab/README.md). После проверенного fixed fixture binding `gmc lab --plan ... --draft-build-review JSON --draft-build-sha SHA` собирает черновик metadata из существующих доказательств, не создаёт файл и не устанавливает approval. До fresh fixture/native допуска реальный запуск запрещён.

Для нескольких связанных read-only запросов MCP используйте `query_batch` с одним `workspace` и до шести `{name, arguments}`; `compact=true` возвращает общие поля `sharedIdentityKeys` только во внешнем объекте, общие для всех успешных элементов. Проверка снимка до и после пачки обязательна; обнаруженный конфликт свежести отменяет всю пачку. Один реальный warm batch: шесть одинаковых ответов за 3,69 с вместо 10,80 с по отдельности (байты немного выросли, токены не измерены).

Дополнительный read-only MCP `lab_evidence` включается только явным аргументом запуска `--lab-evidence-root D:\GMC-dev-index-cache\lab-evidence`. Запрос по `evidence_id` B (`forge-run-1bb2a4125c9f480e8ae14aa1275701b4`) или C (`forge-run-346d727aa73a4b7c84b1f46802bbab84`) возвращает проверенную обезличенную сводку соответствующей приёмки, в том числе SHA сборки и признак исторической приёмки. Не читает сырые логи/SQL, не запускает сценарии и не подтверждает текущий build по старому результату. Другие worktree и непроверенные ID отклоняются. При чистом точном HEAD `lab_evidence` проверяет Git ancestry и повторно HEAD/clean, не загружает Roslyn; другие semantic queries сохраняют проверку актуального индекса. D/E/F опубликованы отдельно как FAILED_NOT_ACCEPTED; F `forge-run-d88711b2f261438da4784e5ebb1eb689`: J41 точная отрицательная сверка, app exit неизвестен, strict2500=false.

```powershell
python -B tools/gmc-forge/gmc.py affected --base <local-full-ancestor-SHA> --repo $repo --index $index --verify-cache
python -B tools/gmc-forge/gmc.py check-main --repo $repo
python -B tools/gmc-forge/gmc.py audit --docs --repo $repo
python -B tools/gmc-forge/gmc.py perf --trace <exact-live-input.csv> --expected-sha <source-commit>
python -B tools/gmc-forge/gmc.py perf --physical-log <exact-wpf.log> --physical-mode chaos-27001 --expected-sha <source-commit> --exit-code <observed-exit> --physical-proof <exact-run-evidence.json>
```

В MCP `todo_queue` (`workspace`, `scope=product|forge`, `mode=development|acceptance`, необязательные `group`, `requested_family`) показывает кандидатов из четырёх канонических продуктовых таблиц без загрузки индекса. `scope=forge` — только ID/статус/приоритет активной очереди Forge, без product group/family/acceptance. Общая сводка — ID/статус/приоритет, одна группа — задача и остаток; `unmappedCandidates` отдельно показывает до 3 подходящих по режиму ID без группы, только для обзора. MCP `todo_card` (`workspace`, один `task_id` или 1–5 различных `task_ids`) возвращает точную запись TODO и остаток без Roslyn. Пакет читает те же Git-документы один раз (общие `sharedFields` + `cards`, порядок входа), сохраняет каждый критерий/конфликт/остаток; свыше общего бюджета запрос отклоняется. Реальные 4 ID: 4→1 вызов, 13 028→12 286 байт, медиана 3 пар 1,845→0,502 с. `scenarios=true` добавляет точные указатели или список вариантов на том же pinned HEAD; зарегистрированный alias/variant сопоставляется с каноническим TODO. `context_pack` нужен для семантического маршрута. Сверять claims и критерии, не запускать автоматически.

Генерируемый реестр всех явных активных источников по карте: `python -B tools/gmc-forge/gmc.py inventory --repo ROOT --output C:\private\todo-<sha>.json` (новый абсолютный файл вне checkout, без перезаписи; без `--output` весь JSON в stdout). `--summary --limit 12` или MCP `todo_inventory(workspace,limit)` возвращает компактную сводку без Roslyn. Пин Git SHA, источники/строки, literal статус, приоритет, критерий, остаток, зависимости, parent-child и source role сохраняются; зеркала объединяются по exact identity, отдельные очереди и приёмку не суммировать с родителями. `REVIEW_REQUIRED`, неизвестный статус/приоритет, отсутствующая строка, checked и ссылка на архив не доказывают DONE или право взять задачу. Claims не читаются автоматически: присоединять точный live server snapshot отдельно. Исторические предложения и deferred не становятся active. Не вести второй ручной список.

В MCP `audit_docs` с `workspace` и необязательным `limit` (1–50) вызывает тот же аудит Git HEAD без чтения/перестроения индекса. Возвращает SHA, битые ссылки, повтор ID и точные несовпадения итогов и четырёх секционных строк обоих агрегатов MASTER с каноническими строками; `queueCoverage` отдельно сверяет открытые, неизвестные и закрытые ID в группах приёмки (обзор, без автоизменений). Рабочие правки не проверяет. Отдельный вызов, не `query_batch`.

`affected` (CLI и MCP: `workspace`, `base` = полный локальный SHA предка, `limit`) — консервативные кандидаты на чистом HEAD из того же графа, не разрешение пропускать тесты. При лимите 32 KiB сохраняется прежде всего упорядоченный список сценариев, затем проекты, затем файлы; `*Total` и `truncated` показывают неполный вывод. `directPointerEvidence` различает точную добавленную строку зарегистрированного test/runner/task и изменение файла без доказанного изменения указателя; body/удаления остаются review, область проверок не сужается. Отдельный вызов, не batch. `check-main` читает только существующий безопасный CI точного remote SHA; локальный diff по именам (обе стороны rename) не скачивает blob. Явный remote ref отдельно, никаких сборок/релизов. `audit --docs` проверяет ограниченный перечень текущих документов по Git HEAD, не удаляет файлы. `perf --trace` не запускает приложение. `queueOperationOutcomes` считает только уникальные ordered queue markers одного intact session/operation; повторы, неоднозначности и оборванный маршрут отдельно, `receiptMarkers` — сырые события, не число операций. Peer/paint/SQL count без доказуемой корреляции остаются UNKNOWN. `perf --physical-log` выводит диагностические tri-state editor/shutdown/drain markers только при точной связке с наблюдаемыми слотами, не прибавляет PASS. Для отдельного RemoteSqlBench read-only профиля: `gmc perf --sql-profile --expected-sha SHA --run-evidence evidence.json --operation-profile sql-operation-profile.json --artifact-assertion reviewed-pair.json`; точный run/source и оба SHA, provider Execute и roundtrips отдельно, не число запросов WPF/SQL Server. Неполные счётчики UNKNOWN; связь с F не утверждается.

`find_mechanism compact=true` / `gmc find --mechanism CATEGORY --compact`: поля `id`, `callerId`, `calleeId`, `symbolId`, `sourceId`, `targetId` в отображённых строках индексируют общую точную таблицу `symbolIds` (с нуля). Счётчики и границы прежние; нет утверждения о runtime. Подходит для `query_batch`.

Дополнительные проверки:

```powershell
python -B tools/gmc-forge/gmc.py audit --arch --repo $repo --index $index --base <local-full-ancestor-SHA> --verify-cache
python -B tools/gmc-forge/gmc.py mutation FORGE-EXIT-01 --repo $repo --sha <exact-current-SHA>
Get-Content <coordinator-scope.json> -Raw | python -B tools/gmc-forge/gmc.py dispatch-plan --repo $repo --index $index --verify-cache
```

Архитектурный аудит (`gmc audit --arch` / MCP `audit_arch`: `workspace`, полный локальный `base`, `limit`) использует общий граф, точные контакты и существующие тесты-кандидаты; не запускает их и не объявляет защиту принятой. Отдельный вызов, не batch. Mutation проверяет один фиксированный тест инструмента на временной копии (исходник → дефект → восстановление); продукт и исходный checkout неизменны. Dispatch-plan принимает только явно подтверждённую текущую карту владения/файлов/механизмов; допуск проверяет общие Git-карточки по тому же SHA перед загрузкой семантического графа. Dirty/неполный TODO или scope дают HOLD; запусков агентов нет. Для закрепления работ между ПК — отдельный центральный `gmc claims` (init/serve/check/acquire/release), только подтверждённый Git SHA и атомарный конфликт-check; [инструкция LAN](../gmc-forge/dispatch/CLAIMS_LAN.md).

## Границы

- Индекс v1: tracked C# Core/App + явно связанный launcher source, доступные reference packs/локальные зависимости. К нему привязаны исходные файлы и SHA. Динамические вызовы, незагруженные WPF generated members/BAML и неподтверждённые binding/SQL/Undo связи не реконструируются. Статические compiler diagnostics индекса не являются ошибками сборки приложения.
- XAML/TODO — ограниченное чтение актуальных tracked источников, точная связь с Roslyn при доказуемом соответствии класса/обработчика. Синтаксические и предполагаемые маршруты маркируются отдельно; результаты не доказывают выполнение SQL.
- Никаких секретов, БД или внешнего MCP. Контекст/каталог/анализ воздействия должны переиспользовать этот общий индекс, а не строить вторую копию графа.

## Проверки

```powershell
dotnet $dll self-test-cache
python -B tools/dev-index/mcp/test_server.py
python -B tools/dev-index/routes/test_routes.py
python -B tools/dev-index/routes/test_context_pack.py
python -B tools/gmc-forge/mechanisms/test_registry.py
python -B tools/gmc-forge/output/test_compact_output.py
python -B tools/gmc-forge/test_gmc.py
# Реальный интеграционный тест, использует уже собранный index и временный scratch вне репозитория:
New-Item -ItemType Directory -Force -Path (Join-Path $cache 'qa-scratch') | Out-Null
python -B tools/dev-index/tests/acceptance.py --repo $repo --index $index --scratch (Join-Path $cache 'qa-scratch')
```

Сводная очередь и оставшиеся критерии: [GMC Forge TODO](../../docs/DEVTOOLS_TODO.md). Сборка продукта, WPF и SQL-приёмка не входят в проверки этого инструмента.
