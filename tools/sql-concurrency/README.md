# SQL-CONCUR-01: воспроизводимая инвентаризация исходников

Связь: [отдельный TODO](../../docs/SQL_CONCURRENCY_TODO_20261213.md), подзадачи .01–.03. Утилита не подключается к SQL и не меняет исходники приложения. Читает исходники и записывает только два явно заданных отчёта: JSON и CSV с тем же базовым именем. Требуется установленный .NET 10 SDK; Roslyn берётся из SDK, SQL-клиент и дополнительные NuGet-пакеты не используются.

Из корня checkout:

```powershell
dotnet run --project tools/sql-concurrency/SqlWriteInventory -- --self-test
dotnet run --no-build --project tools/sql-concurrency/SqlWriteInventory -- . artifacts/sql-concurrency/inventory.json
```

Первый запуск собирает только эту утилиту. Не включать её в продуктовый solution/release. JSON содержит диагностические пометки, кандидатов из скриптов и имена вызываемых методов. CSV — компактный список SQL-кандидатов с точными file/method/line и видами свидетельств. Отчёты не содержат исходный SQL, значения параметров или строки подключения.

Используется синтаксическое дерево C#: комментарии не становятся вызовами, перегрузки и локальные функции различаются, обычные/raw/interpolated строки распознаются. Ищутся не только LockRevision/BeginTransaction, но и ExecuteNonQuery, ExecuteScalar/Reader (запись может использовать OUTPUT), bulk copy, конструирование команд, CommandText и общие execution API. SQL-подобные строки — кандидаты, а не утверждение исполнения. Включены SELECT/OUTPUT INTO, BULK INSERT, EXEC/permissions, изменение trigger и смешанные статические/динамические цели; расширенные идентификаторы включают schema-qualified и временные цели.

Охват: C# и скрипты в src/tools/.github, скрипты также в корне (SQL, PowerShell, Python, shell, Windows BAT/CMD, YAML); исключены bin/obj/publish/artifacts, пакеты, reparse directories и собственные fixtures утилиты. Тестовые C#-наборы не входят в продуктовый инвентарь. SQL-миграции и reference schema отмечаются отдельно, не выполняются. Не обрабатывать отчёт как разрешение запускать инструменты/модули.

Границы достоверности:

- Нет semantic call graph: wrapper без собственного SQL может отсутствовать; вызов helper и его транзитивные таблицы требуют ручной сверки. Имена Calls не разрешены до конкретного метода.
- DirectTables — только текстовые кандидаты из строк текущего метода, не готовая матрица зависимостей. Динамические имена, SQL aliases, склейка строк и SQL-комментарии требуют проверки; UPDATE alias может не назвать реальную таблицу.
- Path category — подсказка для разбора, не доказательство доступности/отключения модуля. Disabled UI entry points подтверждаются отдельно.
- Неизвестные execution API, reflection, делегаты и внешние клиенты не могут считаться покрытыми этим анализом. Скриптовые совпадения могут относиться к тестовым примерам и чтениям.
- Ошибка C# parse даёт exit 1 и запись diagnostics. Неактивная ветвь #if отдельно помечается, но сама по себе не даёт exit 1; поддерживаемые конфигурации проверяются вручную. При ошибке нельзя объявлять полный охват.
- Exit 0 означает завершённый синтаксический проход, а не проверенную безопасность SQL, полноту writers или приёмку совместной работы.

29 адресных self-checks подготовлены для рискованных случаев инвентаризации, включая комментарии, границы методов, local function, overload, dynamic/raw/interpolated SQL, mixed targets, SELECT/OUTPUT INTO, bulk, EXEC, trigger/permissions, script candidates, отсутствие транзакции, ошибки parse и скрытую #if-ветвь. Расширенные проверки пока не запускались; прежние 19 PASS относятся к историческому проходу. Они не заменяют SQL/WPF-проверки продукта.

## Бюджеты скорости .05

`budgets.json` — машинная форма чернового бюджета владельца из раздела S-1.05 (provider-команды, p95/паузы, ресурсы, workload), `test_budgets.py` проверяет только полноту и внутреннюю согласованность (11 проверок, без SQL и сборки). Числа `provisional` до paired benchmark .04/.48. [Критерии и границы](../../docs/S1_SPEED_BUDGETS_20261213.md).

```powershell
python tools/sql-concurrency/test_budgets.py
```

## Локальный SQL baseline

`tools/sql-concurrency/Invoke-Baseline.ps1` собирает Pilot harness и создаёт новый собственный LocalDB/синтетический Pilot fixture с двумя документами по 2500 строк. Выполняет только `--sql-concurrency-baseline`, не полный E2E-набор. Нужен установленный SqlLocalDB.exe. Wrapper не подключается к пользовательскому экземпляру, не меняет hosts и ничего не удаляет; завершившийся экземпляр останавливается, данные сохраняются. Результаты — в artifacts/sql-concurrency/baseline-*/baseline.json и instance.json. Не запускать многократно без причины: каждый прогон сохраняет отдельную тестовую БД. [Область доказательства и результат](../../docs/SQL_CONCURRENCY_BASELINE_20261213.md).

`-ProtocolProbe` запускает отдельный test-only эксперимент логических SQL locks, атомарной квитанции и уведомлений Change Tracking в новом fixture. Это не готовый writer приложения и не его полная приёмка. [11 проверок и границы доказательства](../../docs/SQL_CONCURRENCY_PROTOCOL_20261213.md).


`-LegacyBatchProbe` — адресный retained S-1 subset существующих public-API Pilot cases. Только свежий собственный `GmcSqlConcur_<8hex>` LocalDB без пользовательских БД; создаёт nonce-owned `GmcSmetaPilot_E2E_*`, сохраняет БД и останавливает экземпляр. Проверяет SMR501/403, stages257/129, structural paste/delete, procurement movements, financial parity, KS257 quantities+charges и system copy129 roots+children. Сценарии получают отдельные workspace-объекты, потому что некоторые намеренно архивируют/подписывают fixture. Не запускает полный E2E/release suite, не включает WPF. Результат — report.json/report.md и instance.json в baseline-*; ProtocolProbe и LegacyBatchProbe взаимоисключающие. [Результаты ревизии](../../docs/S1_LEGACY_DML_COUNT_REVIEW_20261213.md).


`-ProcurementBatchProbe` запускает существующие Procurement.SqlChecks на общей PilotSchema через отдельный retained entrypoint, без CI DROP path. Fresh owned LocalDB/master/Integrated Security и отсутствие пользовательских БД проверяются до CREATE. Провенанс, checks count, исходный SHA и retained flags — procurement.json; instance.json подтверждает остановку. Старый отдельный неполный Schema SQL удалён; обе lifecycle ветви используют один набор сценариев и текущий общий fixture. Несколько probe switches одновременно отвергаются до provisioning. [81 проверка](../../docs/S1_PROCUREMENT_BATCH_REVIEW_20261213.md).

## Schema32 — адресная проверка нового протокола и WPF

```powershell
.\tools\sql-concurrency\Invoke-Baseline.ps1 -Schema32NoteWriter -WithWpf
```

Это не миграция и не релиз. Wrapper собирает только нужные harnesses, создаёт новый собственный LocalDB, запускает текущий synthetic schema32 probe (шесть документов по 2500 строк, дополнительное дерево из четырёх позиций, два отдельных юридически связанных документа по одной строке с черновым/подписанным актом, одиннадцать reserved kinds, staged enable и final freeze), затем — опциональный WPF child до freeze. В child два независимых UI owner/session в одном WPF-процессе, реальное редактирование, собственные Undo/Redo, адресное чтение и конфликт. Обычная программа и рабочая БД не подключаются. Для SQL-only omit `-WithWpf`. Existing explicit `GMC_S1_WPF_CHECK_EXE` is still supported; the wrapper restores its previous value. `-WithWpf` is allowed only with `-ProtocolProbe` or `-Schema32NoteWriter`.

На Windows нужны .NET 10 SDK и SqlLocalDB.exe. Если child/runner завершился ошибкой или timeout, экземпляр сохраняется работающим для проверки: нельзя останавливать/удалять его до выяснения pending COMMIT. При нормальном завершении сохраняются файлы БД и evidence; экземпляр останавливается. Тесты новой версии подготовлены, не запущены. [S-1 evidence](../../docs/S1_SCHEMA32_REVIEW_20261214.md).
