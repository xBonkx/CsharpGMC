# Step12 — Итоги: повторное чтение baseline устранено

13.12.2026, Asia/Vladivostok. Текущий лабораторный кандидат Source/GLM = Step4+6b+8+12. Step11 сохранён как непосредственный контроль, Step8 тоже сохранён. Hosts не менялись, базы не удалялись; Git, установленный клиент и серверная конфигурация не менялись.

## Изменение

В LoadCostTotalsAsync захватываем опубликованный родительский CellWriteBaseline через существующий CapturePublishedCostBaseline до выставления loading. В worker используем его либо прежний ReadCellWriteBaseline. У Материалов/Сводной такой capture уже был; Итоги всегда делали повторное полное чтение.

Меняется только выбор baseline для сравнений/последующих правок. Финансовая проекция CostFinancialSnapshot/SQL Summary/Totals не менялась. Сохранены full published estimate, same contract/revision, no unsettled writes/read/nested/edit, detached/conflict guards, оба финансовых revision fences, заключительное SQL revision подтверждение и token/version/Close/ConfirmCostTabRevision публикации. Нет нового writer, обхода FIFO/COMMIT, ослабления конфликта или изменения Undo/meta.rev.

## Правильность

Core/App/Probe собраны. В первом targeted запуске96/97 PASS, один новый source-text тест ошибочно искал fence без существующего ConfigureAwait(false). Production fence не менялся. Маску исправили, повторили только новый класс:2/2 PASS. Исходная ошибка и оба лога сохранены (`targeted-attempt1.log`, `targeted-fixed-tests.log`).95 старых случаев не гоняли заново без изменения их кода.

Из97 уникальных зелёных xUnit случаев **95 содержат фактически выполненные проверки**, включая2 новых integration guards и существующие revision policy/financial origin/scope/cancellation/mutation guards. Два legacy TotalsParityTests возвращают успех при отсутствии db/base.db и totals_python.json; эти файлы отсутствуют на всех путях их поиска (`legacy-parity-fixture-check.json`). Поэтому эти два статуса не считаем Python financial parity. Полный комплект отложен до релиза.

Новый read-only FirstTotals probe проверен сначала на готовом Step11, затем на Step12. После измеряемого интервала сохраняет хеши всех публичных полей CostTotalsData, отображаемых строк, canonical и context baseline. Предварительные запуски не входят в ABBA-таблицу.

Отдельный реальный WPF fallback PASS: `Results/RetainedTests/20261212T143311Z-Builds-Probe-GlmStep12-app-FirstTotals`. Только в пробнике сброшена UI-метка опубликованной ревизии до выбора вкладки; SQL/документ не менялись. Кандидат прочитал baseline заново,9 команд и BaselineReused=false, canonical/context и финансовые поля совпали с обычным путём. Это проверка именно missing-publication fallback; pending/edit/stale отказы покрыты общими policy/source tests, отдельный WPF-сценарий каждой гонки не заявляем.

## Измерения

ABBA–ABBA по4 свежих WPF-процесса на вариант, Pooling=Enabled обоим, один retained fixture, строгий TLS/IP и свежие UI-профили. Сборки/тесты завершены до замеров; профилирование выключено. measurements.csv, summary.json и comparison-started-utc.txt; исходные результаты Results/RetainedTests по Run из CSV.

| Показатель, мс | Step11 | Step12 |
|---|---:|---:|
| Итоги read/bind, медиана |595,2|469,1|
| Итоги read/bind, максимум |669,2|536,8|
| Полный путь до Totals idle, медиана |3641,0|3179,7|
| Полный путь, максимум |4133,5|3613,3|
| Workspace ready, медиана |1291,1|1232,5|
| Максимальный UI-gap за запуск, медиана |1007,3|889,4|
| UI-gap, максимум блока |1221,2|1063,3|
| Команды этапа Итогов в каждом запуске |9|8|

Этап Итогов по медиане быстрее на**21,2% (~126мс)**, по максимуму на19,8%. Удаление одной команды и повторного materialization baseline подтверждено во всех процессах. Полный путь в этом блоке быстрее на12,7%, но разница461мс больше126мс самого этапа; часть относится к вариативности startup/estimate. Не приписывать весь full-path/GC/UI-gap выигрыш двум строкам оптимизации. Четыре процесса на вариант — ограниченный блок, не универсальная гарантия.

Во всех8: PASS,8 отображаемых строк/5колонок, SQL-событий на UI0, отслеженных commit0, снимки документа до/после побайтно одинаковы. Все FinancialHash/DisplayedRowsHash/BaselineHash/BaselineContextHash/Revision совпали между обоими вариантами. Step11 всегда BaselineReused=false, Step12 всегда true. Анализатор отказывается объединять профилированные/edge-case/разные финансовые результаты или неполный8-процессный блок.

Fixture синтетический с2501 позицией; это не сверка всех рабочих данных/налоговых режимов и не новая двухклиентная write-регрессия. Проверка реальных отмены/Close/смены вкладки во время именно этого Totals read отдельно не выполнена; guards сохранены и проверены source/policy tests. Lifecycle Step11 относился к startup, не выдаём его за Totals lifecycle. Финансовый код не менялся.

## Сохранение и остаток

Фактический новый diff: production1файл +2/−1 строки (355→356), tests1файл +47/−0. Большие файлы не расширялись, отдельного нового production-компонента не требуется: это интеграция существующего общего механизма.

files/ + step12.patch + manifest.json — только2 затронутых source/test файла относительно Step11; Cumulative — полная композиция относительно Baseline, SHA256/line counts/diff без Git. Сборки Builds/GlmStep12, Benchmarks/GlmStep12, Builds/Probe-GlmStep12/app. Probe/driver/analyzer/test filter в reproduction-tools без пароля. source-integration-check.json проверяет неизменность всех23 source-файлов Step11 и точный состав нового кандидата. WORK_LOG.md обновлён, стенд READY.

База GmcSmetaPilot_E2E_2b7822cc95f6 сохранена намеренно. Старые cleanup harness не запускать; ownership-файл Manual/retained-fixture.json хранить. Hosts не менять, базы не удалять. Физический кадр монитора не измерялся; data-ready может включать layout; время provider events не включает всё чтение reader. Текущий уровень памяти SQL-ПК неизвестен, нового memory pressure не создавали.

F61 остаётся PARTIAL. Далее: Summary←Totals financial reuse сейчас проверяет TotalsSnapshotReady, который требует visible totals, хотя загрузка Summary уже идёт в visible summary. Это отдельная записанная возможность; не меняли здесь. Сначала подтвердить фактическое лишнее чтение при переключении и спроектировать reuse для скрытого, но актуального опубликованного снимка без ослабления edit/write/revision guards. Конкурентную write-регрессию Step11/12 и полный релизный прогон не объявлять выполненными.
