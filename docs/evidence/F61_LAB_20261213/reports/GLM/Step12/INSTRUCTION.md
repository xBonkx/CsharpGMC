# Продолжение после Step12

Сначала WORK_LOG.md, HANDOFF_STATE.json, LAB_CONSTRAINTS.json и RESULT.md. Source/GLM — текущий лабораторный кандидат Step4+6b+8+12; Step11 непосредственный контроль, Step8 более ранний контроль. Не повторять законченные проверки без изменения кода, ошибки или нового вопроса.

Проверка текущих Итогов:

```powershell
.\Run-RetainedF61.ps1 -App Builds/Probe-GlmStep12/app -Check FirstTotals -SqlPooling Enabled
```

Контроль — то же с GlmStep11. Диагностический fallback — добавить -TotalsUnpublishedParent: пробник сбрасывает только UI-метку опубликованной ревизии до выбора Итогов, требуется BaselineReused=false и совпадение canonical/context; данные не редактируются. Edge-case не включать в обычное сравнение.

Результат Results/RetainedTests/<run>/profile/first-totals.json содержит Metrics и Evidence. totals-data.json — все публичные поля финансовой проекции. Evidence вычисляется после остановки таймера и не входит в measured stage. BaselineReused нового обычного пути true, старого/edge-case false. SnapshotUnchanged=true, DatabaseRetained=true, DatabaseDeleted=false, HostsTouched=false обязательны.

Для нового ABBA-блока нужна новая папка/UTC-маркер,4 свежих процесса каждого варианта с одинаковым явным Pooling, затем:

```powershell
python -I GlmTools/analyze_first_totals.py . <новая-папка> <файл-UTC-маркера>
```

Анализатор ожидает ровно8 обычных процессов, одну базу и одинаковые финансовые/display/baseline hashes. Старые файлы не перезаписывать, сборки и тяжёлые проверки одновременно с замерами не запускать. Default driver исторический — всегда передавать App/Check/SqlPooling явно.

95 содержательных targeted checks выполнены;2 legacy parity теста без fixtures были no-op, Python parity не заявлять. Исправление source-text маски не меняло production код;95 старых тестов после него не повторять. Totals lifecycle/cancel/tab-switch runtime и двухклиентная регрессия всего кандидата ещё отдельно. Прежний startup lifecycle не заменяет эти проверки.

Ограничения: только лаборатория, без Git/релиза/замены установленного клиента. Hosts не менять, базы не удалять. Fixture GmcSmetaPilot_E2E_2b7822cc95f6 и Manual/retained-fixture.json сохранять. Только TCP .13:14333, строгий TLS/имя WIN-PJILKU9M5U1, не TrustServerCertificate=True. Старые Test-GlmClean/Manual Cleanup/auto-delete runner не запускать и не обходить guard. Пароль только Private, не в отчёты/argv/архивы.
