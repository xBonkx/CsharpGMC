# Step13 — Материалы/Сводная: ввод и навигация во время сохранения

13.12.2026, Asia/Vladivostok. Текущий лабораторный кандидат **GlmStep13c**, Source/GLM = Step4+6b+8+12+13c. Установленный клиент не заменяли, Git/релиза не было. Hosts не меняли, базы не удаляли. Все результаты, включая неудачный первый двухклиентный прогон и восстановление, сохранены.

## Исходный сценарий и диагноз

Владелец уточнил: на Материалах/Сводной прокрутка работает, но следующая ячейка не редактируется до окончания сохранения; переходы должны работать без предупреждения о незавершённой операции, защита закрытия приложения остаётся. Screenshot97ab6690 показывает конкретное «В смете есть введённые, но неподтверждённые правки… Закрыть без копирования списка?».

Сначала проверили Step12 реальным DataGrid.BeginEdit/CellEditEnding, не вызовом Queue* напрямую. При удержанном application gate следующий редактор **уже открывался**: Материалы5,9мс, Сводная5,2мс. Это simulated queue wait, не SQL lock; тестовая правка осознанно отклонялась до отправки SQL, recovery сохранялся, снимок базы не менялся. Значит обычный FIFO ввод не требовал переписывания.

Оставшиеся проблемы: ApplyEstimateMode откладывал переключение вкладки; writer проверял видимую/активную страницу и мог превратить уход из сметы в ошибку принятой очереди. Window-close guard сохранённой страницы оставался прикреплённым и позже реагировал на устаревшую ревизию, хотя неподтверждённого ввода уже не было. В Материалах, в отличие от Сводной, idle row transaction WPF не завершалась общим helper после CellEditEnding.

Сам текст screenshot уже был только в SaveHost_Closing, подписанном на Window.Closing; ShowPage его напрямую не вызывал. Диалог не удаляли вслепую: исправили lifecycle принятой записи и ненужного обработчика закрытия.

## Что изменили

- Новые правки принимаются только на активной странице с прежними readiness/revision/lock/error guards. Для **уже принятых** Materials/Summary queue entries контекст сохраняет точную view в cache, договор/object, исходную connection string, Undo manager и допустимое состояние документа. Он больше не требует, чтобы эта view оставалась на экране. Pending/recovery views удерживает существующая cache policy.
- Materials/Summary вкладки переключаются сразу. Очередь продолжается под тем же per-document gate, прежними SQL writers/CAS/правами/архивом/зависимостями/receipt/Undo; нового параллельного writer нет. При завершении видимая вкладка получает обычное revision-fenced чтение. Отложенное поведение Totals не перепроектировали.
- Только после успешного drain, отсутствия unsettled writes/recovery и активного редактора снимается ненужный window-close guard. Pending/неизвестный COMMIT/ошибки/неподтверждённые значения сохраняют защиту. Закрытие программы во время записи не превращается в молчаливую потерю данных.
- Материалы завершают только **idle** row transaction WPF в Background dispatcher, тем же GridEditInteraction.FinishIdleRowEdit, что Сводная. Helper не закрывает следующий активный editor. Финальный тест не подменяет это ручным CommitEdit(Row).

Фактический новый diff: production7файлов +89/−15 строк, test1файл +92/−0. Большие файлы: EstimateView.xaml.cs1563→1562, Materials.cs1548→1554; это интеграция и общий idle-row callback, новая lifecycle-ответственность вынесена в отдельные47/12-строчные partial-компоненты.

Финансовые вычисления и Core DLL не менялись относительно Step12. Изменения ответственности вынесены в EstimateView.AcceptedCostWrite.cs и MainWindow.AcceptedCostWrite.cs; существующие queue/selection/UI файлы только интегрируют механизмы.

## Проверки

Точечные xUnit:202/202 для начального navigation candidate,41/41 после исправления lifecycle close guard,65/65 на итоговом13c (admission/ownership/receipt/close/recovery/idle row). Наборы пересекаются, **не суммировать** их как уникальные тесты. Полный прогон отложен до релиза.

Одиночные реальные WPF + SQL-lock сценарии на13: Материалы second input15,5мс, Сводная68,8мс;2 cell writes, переход вкладки/сметы до release, подтверждение данных после ухода,2 Undo, exact snapshot restored. Это промежуточные артефакты, не final13c benchmark.

### Итоговые два независимых клиента

В каждом раунде два отдельных WPF-процесса на ноутбуке, отдельные desktops и UI-профили. A редактирует документ1, B документ2. Coordinator держит реальный SQL UPDLOCK/HOLDLOCK на meta.rev выделенной базы до того, как **оба** клиента приняли по2 cell edits и ушли со страницы. Затем lock освобождается, каждый существующий writer подтверждает свои значения в SQL; локальные Undo выполняются последовательно для однозначной проверки восстановления.

| Раунд13c | Клиент | Смета | Приём второй ячейки, мс |
|---|---|---:|---:|
| Материалы | A |1|8,1|
| Материалы | B |2|7,8|
| Сводная | A |1|10,1|
| Сводная | B |2|8,5|

Это4 фактических действия, **не статистическое распределение или гарантия100мс на всех ПК**. В каждом: second input принят до release, вкладка переключилась сразу, уход в другую смету разрешён, исходная view pinned в cache, оба SQL значения подтверждены после ухода, Undo вернул значения и полный snapshot, при pending app-close блокировался, после подтверждения ложного closing warning нет. После успешного drain guard старой view снят, даже если её read revision позднее стал stale от независимого документа; это видно в close-state.json.

Оба документа до/после раунда побайтно одинаковы. Базы сохраняются, audit/meta revision естественно продвигаются от реальных записей/Undo и не откатываются вручную. SQL login non-sysadmin, TCP .13:14333, strict TLS/HostNameInCertificate остаются прежними. Это два клиента ноутбука к домашнему SQL, не распределённый сценарий ноутбук+ПК.

Канонические финальные результаты:

- Results/RetainedTests/20261212T235302Z-Builds-Probe-GlmStep13c-app-TwoClientMaterials
- Results/RetainedTests/20261212T235317Z-Builds-Probe-GlmStep13c-app-TwoClientSummary

В каждом result.json, two-client-result.json, coordinator/actor logs, profile/background-cost-write.json и close-state.json каждого actor, snapshots документов1/2. Сводка здесь: two-client-summary.json, two-client-measurements.csv.

### Неудачная попытка и сохранность тестовых данных

Первый TwoClientMaterials на13 остановился на closing guard A после его точного Undo. B ждал сигнал restored и завершился по timeout до своего Undo. Это также показало ошибку порядка barriers самого теста: restored стоял после close-check. Исправили порядок, добавили close-state evidence и проверку до потенциально модального вызова. Исторический прогон остался BLOCKED, не переименован в PASS.

До повторения теста явно восстановили известные synthetic purchase_price значения B=510/511 в сохранённые10/10 через существующий SaveSummaryCells CAS. Проверены ownership/result DB scope, current revision и diff всего документа: разрешались только эти2 поля с известными test inputs, прочие различия запрещали восстановление. Оба полных snapshot совпали с original; журнал explicit-recovery.json в неудачном run, лог explicit-recovery.log здесь. Не применяли DROP/KILL SQL/force disconnect или замену всего документа. Этот bounded recovery tool не вызывается автоматически при тестовом сбое.

Промежуточный13b также прошёл TwoClientMaterials, но final13c усиливает проверку: только CommitEdit(Cell), без принудительного завершения row в тесте. Материалы и Сводная пройдены именно на13c.

## Артефакты и границы

Source/GLM текущий13c, именованные Builds/GlmStep13c, Benchmarks/GlmStep13c, Builds/Probe-GlmStep13c/app.13/13b и Step12 сохранены отдельно. files/ + step13.patch/manifest — новый diff относительно Step12; Cumulative — полная композиция относительно Baseline. Source-integration check подтверждает точный состав, reproduction-tools содержит скрипты/Probe без Private/пароля. WORK_LOG.md обновлён, стенд READY.

Read-only fixture: GmcSmetaPilot_E2E_2b7822cc95f6. Отдельный retained write fixture: GmcSmetaPilot_E2E_f94a34f71c97, Manual/retained-write-fixture.json, **Dirty=false, DataRestored=true**. Dirty=true блокирует новые setup/прогоны до разбора. Ownership-файлы не удалять. Hosts и базы не чистить.

F61 в целом остаётся PARTIAL. Здесь проверены обычные cell edits/очереди и навигация Materials/Summary, не все массовые операции/импорт/drag/supplier dialogs. SQL конфликт той же ячейки/неизвестный COMMIT не инъецировались заново в реальном двухклиентном прогоне; их протокол Core не менялся, целевые regression/recovery tests прошли. Программа на рабочем ПК не обновлялась — это проверенный лабораторный кандидат для последующей интеграции, не установленный релиз. Текущий memory pressure сервера неизвестен и причиной результата не объявляется.
