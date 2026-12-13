# ПЕРЕДАЧА В CODEX — лаборатория BUG-F61, состояние на 12.12.2026 ≈ 15:41 (местное)

Читать в порядке: **этот файл** → `GLM_TASK.md`, `GLM_PROMPT.txt` (действующие ограничения) → `HANDOFF_STATE.json` → `GLM_RESULT.md` → `Results\GLM\Step3\EVIDENCE.md`, `Results\GLM\Step4\MODEL.md`, `Results\GLM\MetaRevMap\META_REV_MAP.md`.

Git, релиз, установленная программа, серверные настройки и рабочие базы не тронуты. Всё — внутри `C:\Users\user\Documents\GMC-F61-Lab`.

## 0. СРОЧНО: в лаборатории ещё идёт фоновый прогон

Когда писался этот файл, в фоне работали **два чередующихся блока по 9 серий** настоящих двух WPF-клиентов (`q1`, затем `q2`; варианты GlmControl / GlmStep1 / GlmStep3). Старт 05:25:30 UTC (15:25 местное), ожидаемое окончание **≈ 15:58 местное**.

- **Ничего не запускать, пока `HANDOFF_STATE.json` не станет `READY` с пустым `ActiveChecks` и не исчезнут процессы `GmcSmeta.App.Checks`.** Проверять не раньше 15:59: `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Test-GlmClean.ps1` — должно быть: баз `GmcSmetaPilot_*` нет, сессий `gmc_f61_runner` нет, процессов нет, `Manual fixture cleaned: True`, `Hosts restored byte-for-byte: True`.
- Прогресс: `Results\GLM\Step3\block-start-end.txt`, `block-q1.log`, `block-q2.log`; готовые серии — `Results\GLM\runs\*-q1`, `*-q2`. Блок `q1` завершился в 05:41:40 UTC с кодом 0 (9 из 9 серий), в 05:41:40 стартовал `q2` (9 серий, обратный порядок вариантов).
- **Состояние на 15:43:** смотрите `block-start-end.txt`. Если там есть строка `block q2 end` — прогон закончен, серии можно разбирать (п. 4.2) и состояние READY восстановлено автором передачи; если её нет после 16:05 — см. следующий пункт.
- Если после 16:05 HANDOFF всё ещё `RUNNING` (прогон прерван): не создавать новые базы. Найти причину по логам `Results\GLM\runs\_logs\q1|q2\`, проверить остаток баз через `Test-GlmClean.ps1`, разобраться с очисткой по правилам стенда (владелец/nonce/сервер, без KILL), и только потом вернуть HANDOFF в READY вручную.

## 1. Указания владельца (в силе)

1. Работать только в лаборатории, фоново, без перехвата мыши/клавиатуры; без Git, релиза, замены установленной программы; без ослабления SQL/TLS/конфликтов/Undo; полный прогон тестов — только при отдельно разрешённом релизе (здесь — адресные классы).
2. **С 15:20: «минимальные правки не обязательны, главное — максимальная оптимизация мс».** Это снимает только требование минимальности диффа.
3. **Не снято (явное указание ранее):** по `meta.rev` — только карта writers/зависимостей/порядка блокировок; **реализацию нового протокола блокировок не начинать**. Шаг 4 ниже протокол не меняет.
4. Сначала описывать доказательства, потом правка, потом двухклиентские проверки (независимые, зависимые, настоящий конфликт). Численные прогнозы помечать гипотезами. Каждый доказанный частичный выигрыш сохранять отдельно.
5. Пороги не поднимать: приём ввода ≤ 100 мс, пауза UI ≤ 250 мс, очередь двух правок ≤ 1000 мс. Стенд, pooling, TLS, размер fixture, число клиентов — одинаковы для всех вариантов.
6. Пароль `Private\runner-password.txt` — только в память и в окружение дочерних процессов; не печатать, не класть в argv/патчи/отчёты. `Source\Baseline` и контрольные DLL неизменяемы.

## 2. Что сделано и сохранено

| Шаг | Что | Состояние | Где |
|---|---|---|---|
| 1 | Обязательная сверка после отклонённого пакета без debounce 650 мс | измерен, принят как лабораторный результат | `Results\GLM\Step1\` (`RESULT.md`, `INSTRUCTION.md`, `step1.patch`, `measurements.csv`, 18 прогонов) |
| 2 | Старт/открытие | только анализ: холодный старт WPF, продуктового горячего участка нет | `Results\GLM\Step2-StartupAnalysis\RESULT.md` |
| 3 | Сверка после подтверждённой записи при независимой правке коллеги: снимок принимается, история Undo сохраняется | код, тесты 231/231, детерминированная пара на обеих вкладках — **готово**; A/B-серии — **идут (п. 0), не разобраны** | `Results\GLM\Step3\` |
| 4a | Не читать весь документ под глобальной блокировкой, если образ клиента подтверждён той же ревизией | **код написан, НЕ СОБРАН, НЕ ПРОТЕСТЕН, НЕ ИЗМЕРЕН** | `Results\GLM\Step4\MODEL.md`, `step4a-UNVERIFIED-unbuilt.patch` (SHA256 `2B9C5934…`) |
| Карта `meta.rev` | 102 метода с блокировкой, порядок, обычные/общие/старые клиенты | анализ готов, реализации нет | `Results\GLM\MetaRevMap\META_REV_MAP.md` |

### Шаг 3 — суть и доказательства

Модель: `Results\GLM\Step3\EVIDENCE.md` (E1–E6). Правка: `CellWriteBaseline.AcceptsIndependentReadback` (public, E3+E4) + обе очереди сверяют Undo через `undo.ReconcilePublishedDocument` только для принятого независимого снимка. От `Source\Baseline`: `step1-plus-step3.patch`; от шага 1: `step3.patch` (SHA256 `8F7254A0…`), `manifest.json`, `files\`.

Результаты детерминированной пары (`Results\GLM\Step3\pair\`, 6 папок; «Сводная»: по 2 прогона контроль/кандидат, «Материалы»: по 1; все PASS, очистка подтверждена; подробная таблица — `Results\GLM\Step3\RESULT.md`):

| Сценарий | Контроль 1.35.30 | Кандидат GlmStep3 |
|---|---|---|
| независимая правка, другая строка (обе вкладки) | отказ «Запись подтверждена SQL, но не удалось сверить», ввод закрыт, Undo сброшен | **принято без ошибки**, на экране оба значения, Undo возвращает только свою ячейку |
| независимая правка, та же строка, другое поле | то же | то же |
| зависимая (коллега переименовал нашу строку) | путь отказа | путь отказа (обе записи в SQL) |
| перезапись нашей ячейки после нашего COMMIT | путь отказа | путь отказа (в SQL значение коллеги) |
| настоящий конфликт (коллега записал нашу ячейку первым) | сравнение отклоняет, ввод в журнале восстановления | то же |

Время «очередь → простой» в паре: контроль 1850–2469 мс, кандидат 743–1156 мс (синтетика, не SLA).

### Шаг 4a — что именно написано (проверить компилятором!)

Модель и критерий отката: `Results\GLM\Step4\MODEL.md`. Файлы (дифф относительно шага 3: +222/−15):

- `src/GmcSmeta.Core/Db/SqlServerDatabase.CellConcurrency.cs`: `FreshImage(image, imageRevision, contractId, lockedRevision)`; необязательный `current` в `RequireDocumentBaseline` и `CheckCellBaseline`.
- `src/GmcSmeta.Core/Db/SqlServerCostSummary.cs`: `SaveSummaryCells(..., currentDocument, currentDocumentRevision)`; `fenced = FreshImage(...)` только если передан исходник сравнения; закуп: `before ??= fenced ?? ReadCellWriteBaseline(...)`.
- `src/GmcSmeta.App/EstimateView.CostTabQueue.cs`: поля `_knownDocument`/`_knownDocumentRevision`, обе очереди передают образ перед записью и очищают в `finally`.
- `src/GmcSmeta.App/EstimateView.CostSummary.Queue.cs`, `EstimateView.CostSummary.cs` (`WriteSummaryCellSqlAsync`), `EstimateView.Materials.Queue.cs`.
- Тесты: `tests/GmcSmeta.Core.Tests/KnownDocumentImageTests.cs`, `KnownDocumentImageSourceTests.cs`.

**Важно:** `Source\GLM` сейчас = Baseline + шаг 1 + шаг 3 + правки 4a. Пакет `Benchmarks\GlmStep3` собран **без** 4a. «Только шаг 3» = `Source\Baseline` + `Results\GLM\Step3\files`.

## 3. Главные находки (на чём строить дальнейшую оптимизацию)

1. **Одна правка ячейки держит глобальную блокировку `meta.rev` 125–165 мс** (обычные прогоны, замер парой: коллега ждёт 123–337 мс). В трассировочном прогоне (`Benchmarks\CpuProfile\outputs\f61-network-bb51fe2004e8`, `GlmTools\revision_trace_summary.py`): удержание 260 мс медианы, из них **чтение всего документа и контекста + сравнение 123 мс**, запись ячеек 42, чтение квитанции 14, построение квитанции 23, связанные цены + ревизия 12,5, COMMIT 12,6; ожидание блокировки вторым клиентом 127 мс. То есть ожидание почти целиком = чужое удержание, а половина удержания = чтение, которое клиент уже делал.
2. **Одно обращение к SQL ≈ 7–11 мс.** Очередь двух правок = 25 обращений ≈ 290 мс + клиентские промежутки ≈ 253 мс (пример: `Summary/different_documents`, 543 мс).
3. **Открытие соединения ≈ 7 мс** — проверка схемы на каждом соединении (`SqlServerDatabase.Open`, комментарий «never cache a read-only check»). Это политика-ограда; не трогал.
4. После шага 1 сигнатура таймера 650 мс — 0 из 216; остаток худших очередей (до 1550 мс) — SQL и глобальная блокировка.
5. Существующий в 1.35.30 прецедент: сверка после записи уже берёт образ транзакции без чтения, когда ревизия та же (`CanReuseCommittedBaseline`). Шаг 4a распространяет тот же приём на саму запись.
6. Стенд: ноутбук засыпает при простое (запускатели удерживают систему на время серии); `DetailedTrace` завышает время UI-потока — скорость мерить только обычными сериями, пропорции под блокировкой — трассой.

## 4. Порядок действий для Codex

1. Дождаться конца фонового прогона (п. 0), убедиться `Test-GlmClean.ps1` чист.
2. Разобрать серии шага 3:
   `python -I GlmTools\analyze_block.py . q1,q2 GlmControl GlmStep1 GlmStep3` и `python -I GlmTools\run_metrics_csv.py . q1,q2 GlmControl GlmStep1 GlmStep3 > Results\GLM\Step3\measurements.csv`.
   Ожидание (гипотеза): `Summary/different_rows|fields` у GlmStep3 заметно быстрее GlmStep1, данных PASS 18/18, «Independent edit rejected» нигде. Потом дописать `Results\GLM\Step3\RESULT.md` и обновить `GLM_RESULT.md`.
3. Шаг 4a: добавить `'KnownDocumentImage'` в список классов `Test-GlmTargeted.ps1`; `Test-GlmTargeted.ps1 -Source GLM` (сначала возможны ошибки компиляции — код не собирался ни разу); `Build-GlmVariant.ps1 -Variant GlmStep4 -Source GLM -Note "step 1 + 3 + 4a"`; собрать `Builds\Probe-GlmStep4\app` (копия `Manual\app-1.35.30` + две DLL из `Builds\GlmStep4`).
4. Пара на кандидате, обе вкладки: `Run-GlmReadbackPair.ps1 -App Builds/Probe-GlmStep4/app -Tab Summary` и `-Tab Materials` (ожидание то же, что в таблице выше; в `sync\b-result-*.json` поле `BlockedMs` = удержание блокировки — гипотеза: 123–165 → 60–90 мс).
5. Серии A/B: `Run-GlmBlock.ps1 -Sequence "GlmControl,GlmStep3,GlmStep4,GlmControl,GlmStep3,GlmStep4,GlmControl,GlmStep3,GlmStep4" -Block q3 -Repeats 3`, разбор `analyze_block.py . q3 GlmControl GlmStep3 GlmStep4`. Во время серий не собирать и не профилировать.
6. Если 4a доказан — сохранить: `python -I GlmTools\pack_step.py Results\GLM\Step4 step4 Source/Baseline Results/GLM/Step3/files Source/GLM <8 файлов>` и написать `Results\GLM\Step4\RESULT.md`. Если данные не PASS или пары не проходят — откатить 8 файлов из `Results\GLM\Step3\files`.
7. Далее (не реализовано, только замысел; каждый пункт — гипотеза ≈ −15 мс на правку/запись):
   - блокировка ревизии + проверка доступности одним пакетом из двух последовательных операторов (порядок блокировок сохраняется);
   - смена ревизии + чтение строк квитанции одним пакетом (проверить число строк через `@@ROWCOUNT`);
   - сверка после записи: ревизия → «Сводная» → ревизия одним пакетом вместо трёх обращений;
   - после 4a под блокировкой остаются ≈ 6–8 обращений по 7–11 мс на правку.
8. Обновлять при завершении: `GLM_RESULT.md`, `GLM_PLAN.md`, `README.md`, `HANDOFF_STATE.json` (READY/ActiveChecks/LastFixtureCleaned/HostsRestored), финальный `Test-GlmClean.ps1`.

## 5. Инструменты и как ими пользоваться

| Что | Назначение |
|---|---|
| `Build-GlmVariant.ps1 -Variant X -Source GLM -Note "…"` | сборка DLL рабочей копии и упаковка варианта из Baseline-пакета (тот же harness, runtime, ограды) |
| `Test-GlmTargeted.ps1 -Source GLM` | адресные xUnit-классы (не полный прогон); лог `Results\GLM\GLM-targeted-tests.log` (UTF-16) |
| `Run-GlmPerformance.ps1 -Variant X -Repeats 3 -Tag qN` | одна серия; закрывает HANDOFF на время серии |
| `Run-GlmBlock.ps1 -Sequence "A,B,…" -Block qN -Repeats 3` | поочерёдной блок, стоп на первой нечистой серии; ≈ 16 минут на 9 серий |
| `Run-GlmReadbackPair.ps1 -App control\|Builds\Probe-X/app [-Tab Summary\|Materials]` | детерминированная пара: процесс A — настоящий WPF-клиент, процесс B — «коллега», который берёт `meta.rev` сразу за COMMIT клиента тем же протоколом; доказательства в `Results\GLM\Step3\pair\*\` (`pair-a.log`, `pair-b.log`, `sync\b-result-*.json`, `snapshot-after.txt`, `tested-binary.json`) |
| `Run-GlmUndoProbe.ps1 -App … -Check SummaryUndo` | прежний Undo-пробник |
| `Test-GlmClean.ps1` | итоговая проверка чистоты |
| `GlmTools\analyze_block.py`, `run_metrics_csv.py`, `pack_step.py`, `metarev_inventory.py`, `revision_trace_summary.py`, `TraceSlices\` | разбор серий, экспорт шага, инвентарь писателей, разбор трассы |

Пробник: `Probe\Program.cs`, режим `--readback-pair-probe` (сборка `dotnet build Probe\Probe.csproj -c Release --no-restore`). Состояние `Probe\Program.cs` до шага 3: `Results\GLM\Step3\probe-backup\Program.cs.before`.

Пакеты: `Benchmarks\GlmControl` (Baseline тем же SDK), `Benchmarks\GlmStep1`, `Benchmarks\GlmStep3` (App DLL SHA `D7505EBE…`, Core `F8C777DD…`); harness везде `355B9C27…`. Контрольные DLL `Manual\app-1.35.30`: `BDBAA248…` / `FA6E031E…`.

## 6. Подводные камни

- Запуск PowerShell-скриптов из Git Bash: только `MSYS_NO_PATHCONV=1 powershell.exe -NoProfile -ExecutionPolicy Bypass -File "<абсолютный путь>"`.
- Скрипты — ASCII-only (кириллица в `.ps1` ломается в PS 5.1 без BOM); исходники не редактировать через `Set-Content`/`Get-Content`.
- Логи PowerShell `*>` — UTF-16; обычное перенаправление bash — cp866/UTF-8. В `Test-GlmTargeted.ps1` уже стоит обход: предупреждения компилятора в stderr иначе обрывают прогон (172 предупреждения — норма, 0 ошибок).
- Одна серия ≈ 77 с, блок из 9 ≈ 16 минут; во время серий ничего тяжёлого (сборка, профилирование, другие прогоны) не запускать.
- Внутренние члены `GmcSmeta.Core` видны только `GmcSmeta.Core.Tests` и `GmcSmeta.AgreementMigration`: метод для приложения должен быть `public` (поэтому `AcceptsIndependentReadback` — public).
- Текстовые тесты хранят точные строки исходников: после правок в очередях проверять `EmbeddedCostReadbackProjectionSourceTests`, `SummaryViewSourceTests`, `MaterialsWriteLifecycleTests`, `EstimateReloadSchedulingSourceTests`.

## 7. Что НЕ сделано

- A/B шага 3 не разобран (прогоны идут, п. 0); `Results\GLM\Step3\RESULT.md` и `INSTRUCTION.md` не написаны; `GLM_RESULT.md`, `GLM_PLAN.md`, `README.md` описывают состояние **до** шага 3 и карту.
- Шаг 4a не собран и не измерен; его эффект — гипотеза.
- Шаги 4b/4c (объединение обращений) не начаты.
- Протокол блокировок `meta.rev` не менялся — только карта. В карте не вычитан дословно каждый из 102 методов; для решения о протоколе нужна вычитка общих операций (справочник, ведомости, перенос договора).
