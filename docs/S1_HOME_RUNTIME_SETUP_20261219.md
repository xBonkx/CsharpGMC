# S-01 — установка и штатный домашний запуск, 19.12.2026

Объём: подготовка одной существующей тестовой БД и штатный вход обычной Windows-сборкой; функциональная приёмка №657–659 и других R-ID не выполнялась. По последующему указанию владельца вместо миграции F61_Home выбрана уже существующая более новая тестовая БД схемы 32. Новая БД не создавалась, F61_Home и рабочие БД не изменялись. Основа исходников — main `6449032aefe0f395bef886be7868a187cc8e2042`; версия остаётся v1.35.31, публичного выпуска нет.

## Точная установленная цель

| Параметр | Значение |
|---|---|
| Windows / SQL Server | WIN-PJILKU9M5U1 / localhost, SQL 17.0.1000.7 |
| Транспорт приложения | tcp:localhost,1433; Windows Integrated Security; Encrypt=true; TrustServerCertificate=false |
| БД | GmcSmetaPilot_Test_Agreement_Demo_991f4dfd4362 |
| GUID БД | 3d90ffc7-06c3-4bde-8788-bc590838e4be |
| Схема / manifest / compatibility | 32 / AGR10-expand-1 / 170 |
| Deployment | 33aa1ad259074ee888d77df0f2ec9108 |
| Epoch, формат аргумента N | 8f780a2075764396a067f327ca9fbc1e |
| Реальная Windows-учётка / SQL user | WIN-PJILKU9M5U1\GmcSmetaS01 / GmcSmetaS01 |
| Защита | Snapshot ON; CT ON, 7 DAYS/AUTO_CLEANUP; журнал с CT; 50 guards; 54 адаптера |

`Demo` в историческом имени БД не выбирает режим приложения. Использован только `--s01-runtime`, обычный профиль, без Demo/Pilot/strict и без диагностической сборки приложения.

## Выполненная подготовка

- У default instance не было привязанного TLS-сертификата. Установлен локальный сертификат с SAN localhost/WIN-PJILKU9M5U1, неэкспортируемым закрытым ключом, чтением ключа только службой SQL и локальным доверием публичному сертификату. Thumbprint `99BAD2EFAE8A93C6C03315255A57948C19D914F5`. Служба MSSQLSERVER кратко перезапущена; отдельный GMCF61 instance не менялся. Проверка сертификата не отключалась.
- Исходная F61_Home фактически имеет схему 28, GUID `111a73cd-f426-4d35-be1f-fe43f4c9addc`; никакой миграции или установки в неё не выполнялось.
- Перед DDL выбранной БД выполнены COPY_ONLY/CHECKSUM backup и RESTORE VERIFYONLY. Успешная установка: `C:\Program Files\Microsoft SQL Server\MSSQL17.MSSQLSERVER\MSSQL\Backup\GmcSmetaPilot_Test_Agreement_Demo_991f4dfd4362_before_s01_33aa1ad259074ee888d77df0f2ec9108.bak`.
- Отдельный `SqlRuntimeInstaller` привязывает административную операцию к точным endpoint/server/catalog/GUID и новому Windows principal. Fixture/LocalDB/review-copy installers и их проверки не расширялись. Snapshot/DB CT включаются отдельно после backup; протокол, guards, SQL login/user/role устанавливаются одной caller-owned транзакцией с существующим Exclusive protocol lock и блокировкой исходных таблиц на время DDL.
- `SqlRuntimeSchemaPreparation` приводит два BIGINT order к INT только после проверки полного диапазона; пять datetime2(6) расширяются до (7). Сохраняются исходные имена и определения DEFAULT. Никаких пересчётов, перенумерации, backfill соглашений или изменений бизнес-значений. После DDL фактический каталог повторно проходит прежнюю строгую проверку схемы.
- Перед COMMIT существующий MigrationFingerprint подтвердил все исходные значения 49 таблиц / 2909 строк. Только семь заранее определённых физических представлений канонизируются при сравнении: integer value и datetime2(7), без округления или пропуска колонок. Допускаются ровно шесть новых protocol/runtime tables. Квитанции не создавались.
- Две предварительные попытки откатились до COMMIT: зависимые DEFAULT и ошибочная трактовка SUSER_SID Windows-учётки как существующего SQL login. Откат подтверждён метаданными, исходные DEFAULT/types и отсутствие protocol/login сохранены; журналы попыток и backup не удалялись. Третья попытка завершилась COMMIT. Автоматического retry и неизвестного COMMIT не было.

## Реальная проверка входа

Под отдельным реальным Windows-процессом GmcSmetaS01: Windows Administrator=false, SQL sysadmin=0, db_owner=0; ORIGINAL_LOGIN равен текущему login, без EXECUTE AS. Все identity/active deployment/effective DB/server privileges/permissions/runtime admission predicates дали 1. В исходном R62 исправлен конкретный дефект: неподдерживаемый database permission `IMPERSONATE ANY USER` возвращает NULL. Вместо него обязательна проверка эффективного IMPERSONATE для каждого другого пользователя БД; NULL по реальным проверкам по-прежнему означает отказ. См. [HAS_PERMS_BY_NAME](https://learn.microsoft.com/en-us/sql/t-sql/functions/has-perms-by-name-transact-sql).

Обычный WPF EXE дошёл до `app_main_content_rendered`, `main_workspace_data_ready`, `main_workspace_ready_rendering` и dispatcher idle. SQL подтвердил тот же host process ID, реальный Windows login/original login и encrypt_option TRUE по TCP. Журнал gmc_write_operations пуст. Это приёмка штатного входа, не функциональности документов.

Локальные доказательства без строк смет/паролей: `C:\Users\user\AppData\Local\GmcSmetaS01Setup\installation-3\installation-status.json`, `C:\ProgramData\GmcSmetaS01Home\state\runtime-sql-check.txt`, `runtime-identity.json`, `application-process.json`, `state\startup\`.

## Сборка и запуск

Обычная команда сборки: `dotnet publish src/GmcSmeta.App/GmcSmeta.App.csproj -c Release -r win-x64 --self-contained false -p:S01StrictTest=false`. Обычный apphost GMC-Smeta-Next.exe скопирован также как GmcSmeta.App.exe; это тот же бинарный файл и та же DLL, не отдельная сборка.

Программа: `C:\ProgramData\GmcSmetaS01Home\app\GmcSmeta.App.exe`.

Точные аргументы:

```text
--s01-runtime 33aa1ad259074ee888d77df0f2ec9108 8f780a2075764396a067f327ca9fbc1e
```

Строка подключения без паролей:

```text
Server=tcp:localhost,1433;Database=GmcSmetaPilot_Test_Agreement_Demo_991f4dfd4362;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;MultipleActiveResultSets=false;Enlist=false;Pooling=false;ConnectRetryCount=0
```

Готовый ярлык рабочего стола: **ГМЦ-Смета S01**. Его launcher запускает настоящий Windows logon GmcSmetaS01, загружает/удерживает профиль до закрытия приложения и передаёт `GMC_SMETA_SQL_CONNECTION` только этому процессу. Случайный Windows-пароль хранится локально под DPAPI владельца и ограниченным ACL, не входит в команду, исходники или отчёт. Запуск EXE из обычной административной сессии вместо ярлыка не эквивалентен проверенному входу.

## Код и проверки

`tools/runtime-setup/GmcSmeta.RuntimeSetup` предоставляет `--inspect`, `--install`, `--status <approved target json>`. Конфигурация содержит ConnectionString без секретов, Server, Database, DatabaseGuid, EvidenceDirectory и явный PrepareLegacyStorage. Нужна заранее созданная отдельная Windows-учётка GmcSmetaS01. Inspect read-only, status экспортирует read-only predicate query для проверки реальной identity; install требует sysadmin, pristine footprint, отсутствие других клиентов и новый durable attempt file. Существующая попытка/роль/частичная установка не ремонтируется. Не применять к рабочей БД.

127/127 адресных xUnit, без исключений и пропусков: SqlRuntimeInstallerTests, SqlRuntimeAdmissionTests, SqlWriteSchemaReviewTests, SqlEmptyKpRegistrationTests. Новые отсутствующие маршруты и unsupported permission сначала дали RED, затем GREEN. Core/admin CLI и обычный Windows App Release собраны без ошибок, с существующими предупреждениями. Полный suite не запускался.

**«Новое КП» зарегистрировано и enabled=1, generated identity slot установлен; создание не проверялось.** КП, Материалы, Сводная, Итоги, КС, Undo/Redo, raw DML/bulk/TRUNCATE, два клиента, reconnect/faults и нагрузка не прогонялись. №657–659 и общая функциональная приёмка остаются открытыми; установка и успешный вход не объявляют S-01 полностью принятым или готовым к рабочему внедрению.

## Подключение «Новый договор» в уже настроенной домашней S-01

Эта кнопка создаёт карточку объекта, не КП и не юридическое соглашение. До установки новой возможности прежний манифест остаётся допустимым, остальные операции не меняются. Пересборка EXE не изменяет SQL и не включает новую команду.

Для уже установленной домашней базы: сначала собрать свежую обычную программу и закрыть старые клиенты. Отдельно уполномоченный администратор на домашнем ПК собирает CLI из того же коммита, проверяет сервер, имя и GUID из ранее одобренной конфигурации установки и существующие deployment/epoch через `--status`. Затем явная команда:

```text
GmcSmeta.RuntimeSetup.exe --enable-object-create <approved target json> <точный deployment> <точный epoch в формате N>
```

Команда делает проверяемую резервную копию, обращается только к уже установленной локальной `GmcSmetaPilot_*`, требует остановки остальных клиентов и точной существующей защиты, затем добавляет только `fixture32_object_create`. Не меняет права, epoch, схему или данные объектов и не переустанавливает протокол. Явно выключенную запись не включает. Старый EXE не рассчитан на новый манифест: запускать нужно только пересобранную версию. В рабочей базе эту команду не запускать.

Затем запустить обычный ярлык, создать тестовую карточку, закрыть и повторно открыть её. Дополнительно сверить, что отменённая форма не создала запись, а потерянный ответ проверяется через журнал без второго INSERT. Этот живой прогон ещё не выполнялся.

## Дополнительные операции с документами

Имеются отдельно проверяемые опции `--enable-empty-dop <approved target json> <точный deployment> <точный epoch в формате N>` и `--enable-kp-application <approved target json> <точный deployment> <точный epoch в формате N>`. Порядок тот же: сначала пересобрать обычную программу с поддержкой манифеста, закрыть старые клиенты, использовать только одобренную домашнюю тестовую БД. Администратор включает по одной фиксированной операции. Утилита проверяет именованные ведущие индексы, SQL-защиту и резервную копию; сама не создаёт недостающие индексы, не изменяет SQL-права и не включает ранее отключённый адаптер.

- «Оформить как приложение к существующему договору» — обычное неподписанное КП и действующая уже существующая карточка того же объекта; исходный ID сохраняется. Создание первой карточки в этом же действии и смена формы не входят.
- «Создать допсоглашение» — первое пустое ДС к обычному приложению с существующей юридической привязкой, без актов, этапов или блокировки. Второе ДС и прочие варианты ещё не подтверждены.
- Успешная команда администратора не доказывает сохранение: проверить перекладку того же документа, связь/суммы при повторном входе и отсутствие дублей в Windows на той же домашней тестовой базе. Живой прогон пока не выполнен.

## Ручная пересборка из main для того же ярлыка

По дополнительному запросу владельца: рабочий стол **«Обновить ГМЦ-Смета S01.cmd»** → `%LOCALAPPDATA%\GmcSmetaS01Setup\Update-S01.ps1`. Настройки updater.json указывают на существующий checkout CsharpGMC-S01-readiness и отдельный InstallRoot. Секреты и параметры SQL не входят в конфигурацию сборки.

Батник делает fetch origin/main и фиксирует точный SHA, затем git archive во временный каталог. Рабочее дерево другого агента, незакоммиченные правки и его checkout не сбрасываются. Поэтому исправления другого агента должны быть отправлены в main. Собирается только обычный Windows App Release, S01StrictTest=false; Version берётся из RELEASE_VERSION (исправляет прежнюю локальную метку v1.0.0). Установщик БД, тесты, публикация релиза и старый Pilot не запускаются.

`S01UpdatePaths.ps1` проверяет complete publish output, три critical binary hashes, ordinary manifest и границы путей. Только после успешной сборки current-app.json атомарно переключается на отдельный каталог versions. Открытая программа не перезаписывается и принудительно не закрывается. При ошибке сборки текущий pointer сохраняется. Launch-S01Application по-прежнему запускается под настоящим ограниченным Windows account и берёт неизменные deployment/epoch/SQL параметры из runtime-launch.json.

По уточнению владельца SSD не используется как архив: закрытые старые версии удаляются после публикации, а исходный zip, snapshot, bin/obj временной сборки удаляются в finally. Сохраняется только последний build.log. Активные версии защищены per-process marker и проверкой занятости бинарников; старое открытое окно можно закрыть после сборки. Его каталог удалит следующий запуск ярлыка или updater. Рекурсивное удаление ограничено проверенными абсолютными direct-child paths versions/builds и прежним каталогом app; reparse points не обходятся. Runtime launcher и publisher кратко синхронизируются на publish.lock, чтобы очистка не пересеклась с запуском. Рабочая БД, пользовательский профиль, credentials и SQL конфигурация не входят в очистку.

Проверки: 9/9 filesystem updater checks на Windows PowerShell 5.1 (потоковый хеш без module autoload, повреждённая сборка, работающий старый файл, previous pointer, чужой путь, non-ordinary manifest, удаление закрытой версии, граница recursive delete, active pin и последующая очистка); 16/16 OwnedWorkspaceStartupProbeSourceTests, включая RED→GREEN для runtime caption. В MainWindow изменена только подпись: обычный runtime не называется «изолированным стендом». Баннер и ограничения операций КС из исходного main не снимались и не добавлялись; новый установщик включил все 54 зарегистрированных адаптера, но это не доказывает поддержку любого конкретного КС-графа.

После сборки закрыть прежнее окно и открыть **«ГМЦ-Смета S01»**. Точный установленный SHA и версия доступны в current-app.json и gmc-s01-build.json соответствующего каталога. Наличие батника не является функциональной приёмкой и не повышает №657–659.

Размер MainWindow.xaml.cs: 2009→2011 строк; добавлено только ветвление существующей startup-подписи по runtime/fixture, без новой ответственности или изменения допуска. Независимые build/cleanup функции вынесены в отдельные scripts, а не в WPF-класс. Точный commit установленной сборки фиксируется локальным manifest, поэтому для последующих пересборок не нужно вручную менять этот документ.
