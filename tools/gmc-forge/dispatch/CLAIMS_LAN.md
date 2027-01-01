# Forge: один реестр claims для двух ПК в LAN

`gmc claims` — резервирование задачи, не запуск агента, не приёмка и не SQL ГМЦ-Сметы. Два координатора могут строить планы параллельно, но начинать изменение исходников только после `ACQUIRED` от одного сервера. `PROPOSALS_ONLY` от dispatch-plan недостаточно.

## 1. Один выделенный host (Windows)

- Выберите один ПК, доступный обоим координаторам. На нём отдельный checkout `xBonkx/CsharpGMC` в точном согласованном SHA и существующий проверенный Roslyn index этого checkout. У каждого ПК свой checkout того же SHA. Не менять HEAD серверного checkout, пока реестр активен.
- `https://192.168.1.50:8765` ниже — условный адрес: подставьте IP выбранного ПК (или доверенное DNS-имя). Для LAN нужен HTTPS с сертификатом, в SAN которого указан этот IP/имя, и доверенный CA на обоих ПК. Не отключать проверку сертификата. Закрытый ключ только на host; CA-сертификат можно передать второму ПК. Привязка по умолчанию `127.0.0.1`; внешний bind только с TLS.
- SQLite храните на локальном фиксированном диске host, вне checkout, не SMB/сетевой шаре. Каталог DB, credentials и TLS ключа должен быть закрыт ACL для посторонних. Не храните/не пересылайте секреты через Git, чат, логи или параметры команд. Разрешите входящий порт только для адресов своих двух ПК/частной сети в Windows Firewall; не делайте интернет port-forward. Эти настройки администратор делает осознанно; Forge их не меняет.

PowerShell на host (подставьте пути к checkout и существующему индексу):

```powershell
$repo = 'C:\work\GMCForgeHost'
$index = 'C:\ForgeCache\host\index.json'
$sha = (git -C $repo rev-parse HEAD).Trim()
$claimsHome = Join-Path $env:LOCALAPPDATA 'GMCForgeClaims'
# Создайте закрытый локальный каталог заранее, с ACL только для владельца host.
$forge = Join-Path $repo 'tools\gmc-forge\gmc.py'
$db = Join-Path $claimsHome 'claims.sqlite'
$grants = Join-Path $claimsHome 'grants.json'
```

Сгенерируйте отдельные owner-credentials на host **один раз**, без вывода токенов. Пример двух координаторов (берутся только согласованные domains из `functional`, `legacy`, `optimization`, `forge`, `acceptance`; можно разделить их иначе):

```powershell
@'
import json,secrets,sys
from pathlib import Path
home=Path(sys.argv[1])
owners={"pc1":["functional","legacy","optimization","forge","acceptance"],
        "pc2":["functional","legacy","optimization","forge","acceptance"]}
rows={k:{"token":secrets.token_urlsafe(32),"domains":v} for k,v in owners.items()}
with (home/"grants.json").open("x",encoding="utf-8") as f:
    json.dump({"owners":rows},f)
for k,v in rows.items():
    with (home/f"{k}-auth.json").open("x",encoding="utf-8") as f:
        json.dump({"owner":k,"token":v["token"]},f)
'@ | python -B - $claimsHome
```

Передайте каждому координатору **только его** `pcN-auth.json` защищённым способом и закройте ACL на его ПК. `grants.json` (все токены) не передавать. Если файлы уже созданы, не запускать генерацию повторно и не перезаписывать их.

```powershell
python -B $forge claims init --repo $repo --sha $sha --db $db --index $index --grants $grants
# Только после подготовки TLS, ACL и ограниченного firewall:
python -B $forge claims serve --repo $repo --sha $sha --db $db --index $index --grants $grants --bind 192.168.1.50 --port 8765 --cert "$claimsHome\server-cert.pem" --key "$claimsHome\server-key.pem"
```

Для локального испытания вместо LAN bind/сертификатов используйте только `--bind 127.0.0.1 --port 8765`; endpoint тогда `http://127.0.0.1:8765`. Не запускайте второй сервер с отдельной копией реестра. Долгоживущий процесс — явное внешнее развёртывание (например, администратор запускает службой); CLI не ставит службу сам.

## 2. Оба координатора (каждый на своём ПК)

SHA **точно** SHA host, origin идентифицирует `xBonkx/CsharpGMC`. Сначала check/status/list (одна операция, не меняет claims):

```powershell
$repo = 'C:\work\CsharpGMC-PC2'
$sha = 'FULL_SHA_FROM_HOST'
$forge = Join-Path $repo 'tools\gmc-forge\gmc.py'
$endpoint = 'https://192.168.1.50:8765'
$auth = Join-Path $env:LOCALAPPDATA 'GMCForgeClaims\pc2-auth.json'
$ca = Join-Path $env:LOCALAPPDATA 'GMCForgeClaims\ca.pem'
$common = @('--repo',$repo,'--sha',$sha,'--endpoint',$endpoint,'--auth-file',$auth,'--ca',$ca)
python -B $forge claims check @common
```

Нужен ответ `CLAIMS_COMPLETE`, `claimsComplete=true`, правильные `repository` и `repoSha`. Для локального HTTP без TLS уберите `--ca` и используйте только loopback endpoint. `list` — авторитетный текущий набор; его `claims` можно использовать в существующем `dispatch-plan` snapshot с `source`, `createdAt/expiresAt` (UTC, до 30 минут), `claimsComplete=true` и корректным `optimizationState`. Не подменять отсутствие сервера пустым списком. `dispatch-plan` не закрепляет задачу.

До начала работы: найдите TODO и его точные критерий/файлы/символы, идентифицируйте всех известных прямых потребителей; подготовьте одну полную candidate-карточку **из исходного scope к предложению**, не обрезанный `proposed` ответ. `owner` = владелец auth-file, `authorization=confirmed` только в пределах согласованной работы. Пример формы (ID/файлы/символы иллюстративные, действительные должен доказать Forge):

```json
{"candidate":{"id":"BUG-123","domain":"functional","owner":"pc2","scopeConfirmed":true,
"priority":"P1","authorization":"confirmed","continuationConfirmed":false,"dependencies":[],
"writePaths":["src/Example.cs"],"readPaths":["src/Consumer.cs"],"writeMechanisms":["example"],"readMechanisms":[],
"writeSymbols":["App:M:Example.Run"],"readSymbols":[]}}
```

```powershell
Get-Content 'C:\private\claim.json' -Raw | python -B $forge claims acquire @common
```

Только `ACQUIRED` с точным `claimId`,`id`,`owner`,`repoSha` даёт резервирование. Сервер повторно сверяет Git-карточку и собственный подтверждённый индекс (exact definitions/direct consumers), затем атомарно recheck в `BEGIN IMMEDIATE` на едином реестре. Одинаковый ID, parent/child ID, write↔write/read по файлам (регистр не важен), общим механизмам/символам дают HOLD, read/read не конфликтует. Непересекающиеся работы могут идти вместе. Указывайте полный scope: индекс не доказывает все возможные runtime-зависимости. Пока claim активен, не расширяйте scope без нового согласованного claim. Все координаторы должны работать через этот сервер; сторонние незарегистрированные изменения он не может остановить.

После проверки и интеграции своей работы (или осознанной отмены) освобождайте **только свой точный** claim; release не закрывает TODO:

```powershell
'{"id":"BUG-123","claimId":"EXACT_32_HEX_FROM_ACQUIRED"}' | python -B $forge claims release @common
python -B $forge claims status @common
```

Перед формированием scope можно вызвать локальный read-only MCP `scope_draft`: точный `repo_sha`, ID задачи, priority/domain/owner (явная метка координатора), `writePaths/readPaths`, `writeMechanisms/readMechanisms`, `dependencies`, `writeSelectors/readSelectors` вида `{"path":"src/…/File.cs","name":"Method"}` или `{"path":"src/…/File.cs","symbol":"точный Roslyn ID"}`. При перегрузках выбирайте точный ID из ограниченного списка; неполный direct impact/неизвестный статус/устаревший индекс дают HOLD. `DRAFT_ONLY` сохраняет явные пути и предлагает недостающие известные direct-read файлы (`suggestedReadPaths`); это не полная runtime зависимость. `candidate` намеренно `scopeConfirmed:false, authorization:"required", continuationConfirmed:false`: проверьте весь scope, внешних владельцев, отдельную live координацию и только затем явно подтвердите и используйте `claims_plan`/`claims_acquire`. Draft не обращается к LAN, не резервирует работу и не принимает scope автоматически. Обычный scope: до 12 write-файлов/6 write-символов. Для действительно единой большой задачи (13–32 точных write-файла, до 32 write-символов) явно запросите `largeWriteScopeRequested:true` в draft: он вернёт `largeWriteScopeConfirmed:false`. Только после отдельной сверки полного scope координатор устанавливает `largeWriteScopeConfirmed:true` вместе с обычным подтверждением; для ≤12 поля-флага нет. Каждый существующий `src/*.cs` write-файл должен иметь точный write-symbol anchor, новые файлы перечислены как prospective, все тесты/Program.cs также резервируются без исключений. Полные direct-impact строки каждого символа (не более 50) обязательны. Совокупный read scope по умолчанию до 50. При `largeWriteScopeRequested:true` можно отдельно запросить `largeReadScopeRequested:true`: полный distinct R 51-96, без обрезания; draft возвращает `largeReadScopeConfirmed:false` и точный requiredReadPathCount при превышении cap. Только после проверки всех R координатор подтверждает `largeReadScopeConfirmed:true` вместе с широким W; для R до 50 флаг запрещен; omission/over-bound → HOLD, не дробить один ID и не скрывать файлы. Большую заявку проверяйте отдельно при ограничении размера ответа; старые клиенты на прежнем pin HOLD до согласованного обновления и rebind. При HOLD от пересечения `claims_plan` показывает `conflictsWithId` и `conflictEvidence`: один детерминированный ключ файла/механизма/символа с направлениями read/write (или связь parent-child), источник snapshot/proposed и число остальных совпадений первого типа причины. Это объяснение, не разрешение удалять необходимые зависимости; частичный witness не является полным списком пересечений.

Никаких авто-истечений, steal, force release. Исключение — явная команда владельца проекта инвалидировать все точно перечисленные брони одного owner: host-local claims host-release-approved --repo ROOT --sha CURRENT --db PRIVATE/claims.sqlite --index VERIFIED --grants PRIVATE/grants.json --approval-file PRIVATE/approval.json (не MCP/HTTP, без чужого bearer). Приватная запись в том же каталоге: schemaVersion=1, authorizationId=Sentinel_…, authorizationKind=owner_authorized_invalidation, approvedRepoSha, repoSha, sourceOwner, sourceOwnerFreezeVerified=false, allOwnerClaims=true, expectedOwnerRowsSha256, expectedRegistryRowsSha256, claims=[{id,claimId}]. Оба digest — SHA256 точных упорядоченных SQLite (claim_id,payload) строк; текущий pin/граф и весь набор проверяются атомарно. Только metadata-бронь, не остановка удалённого процесса, не закрытие TODO/удаление данных, не отзыв credential; старые claim IDs недействительны. Одноразовая immutable receipt в той же транзакции; при неизвестном исходе сначала сверка durable receipt и списка, без повторного запуска. При `HOLD` (нет сервера, неверный SHA/identity, stale semantic index, статус задачи неизвестен, конфликт, превышен лимит, ошибочная авторизация) — не начинать работу и не использовать локальный реестр. Если запрос прерван/таймаут, исход неизвестен: после восстановления сервиса `list` и сверка точного claim+owner+scope перед повтором; не отправлять acquire повторно вслепую. Если потерян auth-file, владельцу нужно восстановить доступ на host, не сбрасывать DB.

Для смены SHA подготовьте **отдельный чистый host checkout нового опубликованного SHA**, пока старый сервер работает. Не переписывайте checkout/конфиг действующего listener. `index ensure` строит детерминированный кэш по README; не копируйте длинный путь вручную. Сначала выполните read-only `preflight` на том же durable claims.sqlite:

```powershell
$oldSha = $sha # действовавший pin, не HEAD нового checkout
$newRepo = 'C:\work\GMCForgeHost-next'
$newSha = (git -C $newRepo rev-parse HEAD).Trim()
$newForge = Join-Path $newRepo 'tools\gmc-forge\gmc.py'
# $cacheHome — тот же согласованный локальный каталог кэша, не путь index.json.
python -B $newForge index ensure --repo $newRepo --cache-home $cacheHome
$ready = python -B $newForge claims preflight --repo $newRepo --old-sha $oldSha --sha $newSha --db $db --cache-home $cacheHome --grants $grants | ConvertFrom-Json
if ($ready.status -ne 'PREFLIGHT_READY' -or $ready.repoSha -ne $newSha -or $ready.previousRepoSha -ne $oldSha -or $ready.claimCount -ne 0) { throw 'HOLD: keep old server' }
```

`PREFLIGHT_READY` — только снимок: точный новый HEAD/движок/manifest/proof, существующий старый pin, zero-active. Индекс не строится при preflight; неизвестный/отсутствующий/устаревший proof даёт HOLD. Сразу перед остановкой проверьте `CLAIMS_COMPLETE` с пустым массивом под обоими владельцами на старом сервере, остановите только его точный процесс. Не менять endpoint, ключи, DB или старый конфиг. Повторите **атомарный rollover той же SQLite**, снова резолвя кэш, а не перепечатывая `$ready.index`:

```powershell
$rolled = python -B $newForge claims rollover --repo $newRepo --old-sha $oldSha --sha $newSha --db $db --cache-home $cacheHome --grants $grants | ConvertFrom-Json
```

Только `ROLLED_OVER` с точными old/new SHA позволяет записать новый host-конфиг (используйте `$rolled.index`, полученный от проверенного менеджера) и запустить `serve` на новом SHA. Rollover повторяет проверку старого pin/zero-active под транзакцией: появившийся после preflight claim блокирует переход. На явный HOLD оставьте старый конфиг и восстановите прежний сервер; если исход неизвестен (процесс прерван), не повторяйте мутацию вслепую: сначала установите фактический pin durable SQLite и доступный сервер. Не создавать новую DB, не освобождать чужие claims, не сбрасывать реестр. Старые клиенты после успешного перехода HOLD до явного rebind.

### 2.1. Автоматический совместимый fast-forward (opt-in host watch)

Обычный `preflight`/`rollover` выше остаётся **empty-only**. Новый явно включённый
watcher внутри одного существующего TLS listener проверяет опубликованный
`refs/heads/main` через ограниченный read-only `git ls-remote` (15 с, без fetch,
push и prompt). Локальные неподтверждённые или неопубликованные коммиты не
становятся координационным pin. Запускать только на host; не передавать эти
параметры клиентам и не запускать второй listener.

Существующий процесс подготовки checkout/`index ensure` после успешной
публикации создаёт **отдельный чистый detached** checkout в согласованной
физической директории, строго `GMCForgeClaimsHost-<полная SHA>`, с доступным
старым ancestor и точным детерминированным cache proof. Указать исходный
доверенный checkout, корень staging и тот же cache-home один раз при запуске
`serve` (остальные прежние host-only параметры DB/grants/TLS неизменны):

```powershell
python -B $forge claims serve --repo $repo --sha $sha --db $db --index $index --grants $grants --bind $bind --port $port --cert $cert --key $key --enrollment-ca $ca --watch-source $publishedRepo --watch-targets $stagingHome --watch-cache-home $cacheHome --watch-seconds 60
```

### DEV-DISPATCH-15 · Автоматическое обновление

На PC1 добавьте `--auto-update` к команде serve выше. Проверенный установленный
Forge получает опубликованный main, создаёт отдельный detached worktree,
проверяет код координации и готовит точный индекс установленным движком.
Смена pin проходит через compatible_rollover. Изменение кода координации
требует проверки и перезапуска из проверенной версии. Брони не сбрасываются.

На PC2 из чистого main с проверенной версией Forge, установленным Release
движком индекса и действующим подключением запустите панель один раз
(укажите свой каталог подключения и существующий каталог кэша).

```powershell
$homeForge = Join-Path $env:LOCALAPPDATA 'GMCForgeClaims'
python -B tools/gmc-forge/gmc.py claims dashboard --repo (git rev-parse --show-toplevel) --sha (git rev-parse HEAD) --claims-config "$homeForge/client-pin.json" --cache-home "$homeForge/cache" --auto-update --open
```

Пока панель работает, она проверяет готовность сервера, обновляет чистую
ветку main только вперёд, проверяет индекс, выполняет rebind и снова запрашивает
CLAIMS_COMPLETE. При сбое после перехода Git повторяет проверку с прежним
клиентским pin. При изменении tools требуется ручная проверка новой версии.
Для Python-файлов Forge используется forge_git_paths с точными Git-объектами.
Черновик не разрешает работу. Для активного ID требуется подтверждение продолжения.

Без `--auto-update` действует прежний режим. Интервал 15–300 с. Watcher **не строит индекс, не скачивает и не создаёт checkout,
не изменяет рабочие ветки и не удаляет старые ресурсы**. Если свежий published
SHA ещё не подготовлен, выводится HOLD и старый listener остаётся действующим;
как только точный checkout/cache готовы, следующий опрос сам выполнит переход.
Старый pin/checkout надо сохранять до подтверждённого восстановления нового.
Это автоматическое переключение готовых проверенных pin, не произвольное
автообновление программного кода или автозапуск Windows.

Совместимый переход допускается только при fast-forward, том же durable DB и
тех же owner grants, неизменных Git blob/mode всех W/R файлов (включая отсутствие
prospective файла), полном совпадении точных карточек задач, полных committed
строк/заголовков/секций и criterion block hash (допускается только физический
сдвиг строк), точном новом semantic graph и повторной проверке каждого scope и
прямых consumers. Не использовать обрезанный summary как доказательство.
Host watch включает no-replace только в своём процессе; refs/replace, grafts и
Git environment overrides отклоняются. Установленный reviewed runtime и staged
target должны иметь одинаковые coordination-critical Python/engine blobs;
смена policy требует проверенного обновления кода и перезапуска, не перехода
под прежним gate. Оба host checkout — exact clean detached; не использовать
активную рабочую ветку как host stage.

Тяжёлые Git/TODO/graph/remote проверки выполняются **до** SQLite write lock.
Под коротким `BEGIN IMMEDIATE` (busy timeout 250 мс, общий final CAS ≤4 с)
повторно сверяются durable pin, все сырые строки claims, exact checkout/clean
без rewrites, Git index и graph/proof bytes. Remote и engine внутри CAS не
запускаются; при изменённой брони, proof или превышении лимита — HOLD до нового
опроса, не ждать долгой блокировки и не повторять старое решение. Даже один
несовместимый claim блокирует переход; **ни один claim не освобождается, не
передаётся и не создаётся заново**. SQLite FULL synchronous transaction меняет
только `registry.sha`, сохраняя исходные payload и UUID байт-в-байт. Любое
исключение до commit откатывается. После commit listener переключается в памяти
на новый проверенный pin с прежними TLS/grants/endpoint. Старые запросы — HOLD.

`COMPATIBLE_ROLLED_OVER` сообщает old/new SHA, число сохранённых claims и digest
точных строк, не секреты. При неизвестном исходе не повторять мутацию и не
восстанавливать старую DB поверх новой: при перезапуске с теми же watch options
служба сначала читает durable `registry.sha`, даже если прежние `--repo` и
`--index` уже удалены, и восстанавливает только точный подготовленный detached
checkout/cache этого pin с проверенной ancestry, policy и действующими scope.
Если он недоступен — HOLD, не выдавать старую картину за действующую. Первый
перезапуск под актуальным проверенным host tooling должен пройти до удаления
старой копии; не удалять checkout установленного кода, из которого ещё работает
listener. Не хранить лишние программные копии только ради старых параметров.
Подключённые клиенты после перехода используют прежний explicit `rebind`:
старый enrollment pin не меняется автоматически. Dashboard остаётся снимком
координационного pin, не доказательством неопубликованного прогресса.

## 3. Визуальный список задач (read-only)

После подключения клиента тем же endpoint/auth/CA откройте локальный браузерный вид одной командой:

```powershell
python -B $forge claims dashboard @common --open --refresh 15
```

Сервер отдаёт авторизованному владельцу compact snapshot того же pinned generated inventory + актуальных claims (одна read-only операция). Не открывается второй HTTP-порт; клиент атомарно обновляет `forge-dashboard.html` в **том же ACL-private каталоге, что auth-file** и открывает локальный файл в браузере. Токен не попадает в HTML/URL/argv/логи; TLS проверяется клиентом через `--ca`, без глобального импорта CA или обхода TLS. Фильтры по состоянию/приоритету и поиск работают локально, без CDN. Остановить обновление — Ctrl+C; `--once` делает одноразовый снимок без автоматического обновления, `--output ABS` только в том же private каталоге. При недоступности сервера HTML обновляется на HOLD; устаревший файл скрывает таблицу. Не пересылать HTML посторонним: в нём метаданные scope/owner.

Читать `REVIEW_REQUIRED` буквально. `ID свободен; scope не проверен` — нет совпадающей брони по ID/parent-child, но это **не разрешение начать**; потенциальные пересечения по файлам/методам требуют полного scope и `ACQUIRED`. Agent status не телеметрия: показываются только реальные держатели claims и их scope. Отдельные родительские, дочерние и acceptance ID не суммируются. Прямой LAN browser GET по-прежнему не UI (405), private CA warning не обходить.

## 4. Одноразовое подключение второго ПК (без копирования папки)

Если оба ПК уже связаны доверенной идентификацией, используйте существующий авторизованный канал для выдачи отдельного owner-auth. Не выдавать доступ только по локальному IP. При отсутствии предварительного доверия нужен **один** короткоживущий pairing string, переданный напрямую между пользователем/координаторами доверенным способом; никакого TOFU, паролей/ключей в URL, чатах или журналах.

Опциональный режим `--enrollment-ca` включается только при **согласованном** развёртывании TLS-сервера (существующий host до rollout не принимает enrollment): тот же `claims serve` и дополнительно `--enrollment-ca "$claimsHome\ca.pem"`. Собственный публичный одиночный CA + server cert/key остаются отдельно, private key не передаётся. Код создаётся только для заранее настроенного owner (например `pc2`), без расширения domains и только когда у этого owner нет активных claims. Выдача кода и потребление проверяют тот же durable DB pin. Host-local консоль, без pipe/transcript/redirect; CLI отказывается печатать код в неинтерактивное окружение:

```powershell
python -B $forge claims pair-code --repo $repo --sha $sha --db $db --index $index --grants $grants --owner pc2 --endpoint https://192.168.1.50:8765 --cert "$claimsHome\server-cert.pem" --enrollment-ca "$claimsHome\ca.pem" --ttl 180
```

Проверить состояние последнего кода точного owner и текущего pin можно только на host, не читая и не печатая сам код:

```powershell
python -B $forge claims pair-status --repo $repo --sha $sha --db $db --index $index --grants $grants --owner pc2
```

Read-only снимок `NOT_ISSUED` / `READY` (остаток секунд и Unix expiry) / `EXPIRED` / `USED`; не выдаёт ID, секрет, hash или auth. `USED` означает только потребление на сервере, не подтверждение сохранения конфигурации/доступа на втором ПК. HOLD при неизвестном owner, stale pin, повреждённых данных, изменённом grant, превышении попыток или активной owner-броне для ещё не использованного кода. Никакой автоматической повторной выдачи. Нет удалённого API этой команды.

Передайте только выданную pairing строку (`GMCFORGE1.…`) напрямую. Она содержит endpoint, публичный fingerprint точного leaf, pin, owner и одноразовый секрет; expiry 60–600 секунд, один активный код на owner, код хранится в DB только в виде hash. После использования строку больше не применять. На другом ПК checkout должен быть точного SHA. В его локальной консоли:

```powershell
$repo = 'C:\work\CsharpGMC-PC2'
$sha = (git -C $repo rev-parse HEAD).Trim()
$forge = Join-Path $repo 'tools\gmc-forge\gmc.py'
$clientDir = Join-Path $env:LOCALAPPDATA 'GMCForgeClient'
python -B $forge claims enroll --repo $repo --sha $sha --enroll-dir $clientDir
```

Вставьте pairing string в приглашение без эха, не в аргументы/историю команд. Клиент до отправки секрета проверяет точный заранее переданный TLS leaf pin; после ответа повторно проверяет обычную CA/SAN TLS и тот же pin авторизованным `list`. Только затем создаёт `auth.json`, `ca.pem`, `client-pin.json` в **новом** локальном ACL-private каталоге (Windows native protected DACL только user+SYSTEM; никакой перезаписи или linked/foreign output). CA не импортируется глобально. Для обычных команд из раздела 2 используйте `$auth=Join-Path $clientDir 'auth.json'`, `$ca=Join-Path $clientDir 'ca.pem'`; endpoint/pin сохранены в `client-pin.json`, секрет только в `auth.json`. Визуальный список — та же команда `claims dashboard @common --open`.

Неверный pin/CA, stale SHA, незнакомый owner, активная owner-бронь, просроченный/replay код, превышение 5 попыток и bounded per-source/global rate → HOLD. При прерванном ответе код мог быть потреблён; не повторять его вслепую, host проверит и создаст новый только в безопасном состоянии. Повторная выдача кода не ротирует ранее выданный owner-token и не отбирает его у уже доверенного устройства: замена/отзыв credential требует отдельного согласованного обновления grants. Enrollment никогда не создаёт/освобождает task claims. Изолированные localhost TLS проверки не являются доказательством реального второго ПК; rollout только после release всех claims и проверки нового pin.

## Проверки и остаток

Протокол/CLI проверяется локально синтетическими HTTP-race тестами: обе заявки доходят до одного atomic recheck конкурентно; конфликтующая пара — 1 ACQUIRED + 1 HOLD, независимая — 2 ACQUIRED; exact release, persist/reopen, stale/foreign/unauthorized, no service. Отдельно два CLI-процесса из двух разных checkout конкурируют за одну заявку на том же сервере. TLS loopback проверен с одноразовым сертификатом; чужой CA/неверное имя дают HOLD. Semantic proof в гонках тестовый, отдельно проверяется fail-closed реальный canonical gate. 31.12 один выделенный Windows host на 1607daa развёрнут: собственный CA/IP SAN, exact host index proof, живой HTTPS по адресу Ethernet с того же ПК, оба owner-ключа → CLAIMS_COMPLETE/0, неверный token HOLD, browser GET 405; процесс оставлен запущенным. Адрес/секреты/локальные пути не фиксировать в Git, второй физический ПК ещё не испытан. При выключенном Private Firewall новый узкий rule не установлен (OS Access Denied); настройки не менять, при включении понадобится согласованное узкое правило. Реальный scope и MCP-клиент остаются отдельными шагами. Dashboard до согласованного rollout проверяется отдельно на synthetic localhost и generated inventory; direct browser GET не UI. Браузер без доверенного CA не предназначен для работы, не обходить проверку сертификата. Не объявлять весь DEV-DISPATCH-15 закрытым.

### MCP: общий реестр по умолчанию (без ключей в аргументах)

К существующей локальной конфигурации `server.py --repo ROOT --index INDEX ... stdio`
добавьте **startup-only** аргумент `--claims-config <private-folder>/client-pin.json`
перед `stdio`. Это файл, созданный `gmc claims enroll`: `endpoint`, `repoSha`, `owner`,
`leafSha256`, `authFile=auth.json`, `caFile=ca.pem`. Для локального хоста допустим
также ровно `<owner>-auth.json` (например, `pc1-auth.json` при owner `pc1`), чтобы
не дублировать уже выданный owner-token. Любое другое имя запрещено; owner в файле
должен совпадать с конфигурацией. Все три файла в одном локальном
ACL-private каталоге, не в Git, не на общем диске, без ссылок; Windows: только текущий
локальный SID и SYSTEM, Linux/macOS: текущий UID и без доступа group/other. Нельзя
передавать endpoint/CA/token/auth-file в MCP tool arguments: вне стартовой конфигурации
они не принимаются. TLS проверяет CA, имя хоста и точный leaf fingerprint до отправки
учётных данных. При неверном pin/config/ACL/недоступности всегда HOLD, без local fallback.

1. `claims_status(workspace, repo_sha)` — текущий полный реестр exact pin и configuredOwner.
2. После `todo_card`/semantic scope и явной авторизации координатора:
   `claims_acquire(workspace, repo_sha, candidate, confirmed=true)` — тот же точный
   candidate-объект, что в CLI `claims acquire` (без внешней оболочки `candidate`);
   `scopeConfirmed=true`, `authorization=confirmed`, `owner` равен configuredOwner.
   Только `ACQUIRED` с `claimId` разрешает работу. MCP требует verified local semantic
   index и использует тот же атомарный server gate; no auto-acquire. `readPaths` до 50 по умолчанию;
   51-96 только с отдельным `largeReadScopeConfirmed:true` и подтвержденным широким W; все direct files должны быть в scope.
   Обрезанный/неполный/oversized proof или слишком большой полный ответ — HOLD,
   не частичный scope и не частичный список claims.
   Если `claims_status` не помещается в 32 KiB, он возвращает HOLD с
   `claimsComplete=false`, `snapshotVerified=true`, count/digest (только если весь
   snapshot проверен). Для планирования используйте **`claims_plan(workspace,
   repo_sha,candidates=[...])`** (1–6 точных candidate, тот же owner): инструмент
   сам проверяет полный authenticated snapshot (1 claim/page, до 24, один SHA/owner,
   unique canonical scope/digest, повторная сверка до/после plan), передаёт все rows
   существующему planner. Никаких частичных claims, `dispatchCount=0`, output budget
   без усечения; при изменении/потере страницы HOLD. Не подставлять compact count/digest
   вместо `claimsComplete=true`. Только отдельный `claims_acquire` и server recheck
   дают право работать. Для optimization default — HOLD `EXTERNAL_OPTIMIZATION_OWNERSHIP_UNCONFIRMED`,
   включая пустой реестр: LAN не доказывает отсутствие внешних незарегистрированных
   работ. Только после фактической сверки относящихся внешних optimizer scopes
   (зарегистрированы, освобождены или не пересекаются) координатор передаёт
   `optimization_coordination_confirmed=true` в **`claims_plan`**. Тогда зарегистрированные
   scopes проверяются точными ID/file/mechanism/symbol конфликтами и graph proof;
   отсутствующая mechanism, неполный snapshot или изменённый digest — HOLD. Это
   явный факт координации, не новая бронь; legacy CLI/raw `source` не дают opt-in.
3. После собственной проверенной работы: `claims_release(workspace, repo_sha, id,
   claim_id, confirmed=true)`. Только точный owner+ID+claimId. При timeout/disconnect,
   отменённом запросе или потерянном ответе **сначала claims_status** (операция могла
   быть записана); не повторять mutation вслепую. Инструменты не входят в query_batch.

После согласованного empty-only host rollover **старый enrolled repoSha намеренно HOLD**.
Не принимать новый remote pin автоматически. Координатор сверяет новую опубликованную
точную SHA и обновлённый локальный checkout. Затем одна явная команда:

```powershell
python -B tools/gmc-forge/gmc.py claims rebind --repo ROOT --old-sha OLD_SHA --sha NEW_SHA --claims-config PRIVATE/client-pin.json
```

`REBOUND` только после authenticated `CLAIMS_COMPLETE` от точного NEW_SHA с уже
доверенными endpoint/CA/leaf/owner; локальный HEAD и старые байты config повторно
проверены, под exclusive local lock атомарно заменяется только `repoSha` в том же
ACL-private каталоге. Endpoint, owner, CA, leaf и auth не меняются, новый токен не
нужен. Затем обычный `claims_status` на новом SHA. Любой race/lock/HOLD — не
запускать работу; проверить текущий config/registry (не удалять чужой или stale lock
автоматически). Если сертификат/owner изменены, нужно отдельное доверенное
провижинирование; не `rebind`. Второй физический ПК всё ещё требует реальной приёмки.
