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

## MCP на этой рабочей копии

Тот же Python-процесс умеет JSON-RPC MCP по локальному stdio. Клиенту передают абсолютный путь к файлу `mcp/server.py`, аргументы `--repo <root> --index <outside.json> stdio`. Для поддерживаемого локального Codex штатная форма регистрации: `codex mcp add gmc-forge -- python -B <absolute-server.py> --repo <root> --index <absolute-index> stdio`. Не указывать произвольные чужие каталоги и не запускать внешний сервер. Для другой рабочей копии запускать с её root/index; статические аргументы MCP не следует переносить на другой checkout вслепую. Разовый CLI доступен и без регистрации.

Вызовы возвращают краткие файлы/строки, стабильные symbol ID, точные входящие/исходящие вызовы, `implementations` (реализации/переопределения/наследование), `impact` (консервативные прямые зависимости) и XAML/route/task evidence. При неоднозначном имени использовать ID; при неизвестной связи не трактовать отсутствие результата как отсутствие функциональности. Точный текстовый поиск `rg`/`git grep` по известному имени часто дешевле и быстрее. Forge применяют для проверяемых отношений и контекста, а не для замены простого поиска.

## Границы

- Индекс v1: tracked C# Core/App + явно связанный launcher source, доступные reference packs/локальные зависимости. К нему привязаны исходные файлы и SHA. Динамические вызовы, незагруженные WPF generated members/BAML и неподтверждённые binding/SQL/Undo связи не реконструируются. Статические compiler diagnostics индекса не являются ошибками сборки приложения.
- XAML/TODO — ограниченное чтение актуальных tracked источников, точная связь с Roslyn при доказуемом соответствии класса/обработчика. Синтаксические и предполагаемые маршруты маркируются отдельно; результаты не доказывают выполнение SQL.
- Никаких секретов, БД или внешнего MCP. Контекст/каталог/анализ воздействия должны переиспользовать этот общий индекс, а не строить вторую копию графа.

## Проверки

```powershell
python -B tools/dev-index/mcp/test_server.py
python -B tools/dev-index/routes/test_routes.py
# Реальный интеграционный тест, использует уже собранный index и временный scratch вне репозитория:
New-Item -ItemType Directory -Force -Path (Join-Path $cache 'qa-scratch') | Out-Null
python -B tools/dev-index/tests/acceptance.py --repo $repo --index $index --scratch (Join-Path $cache 'qa-scratch')
```

Сводная очередь и оставшиеся критерии: [GMC Forge TODO](../../docs/DEVTOOLS_TODO.md). Сборка продукта, WPF и SQL-приёмка не входят в проверки этого инструмента.
