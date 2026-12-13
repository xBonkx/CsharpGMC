# Продолжение после Step11

Сначала WORK_LOG.md, HANDOFF_STATE.json, LAB_CONSTRAINTS.json, затем этот RESULT.md. Source/GLM = текущий лабораторный кандидат Step4+6b+8; контроль Step8 сохранён отдельно, кандидат не релиз. Source/GLM bin/obj соответствуют последней сборке, для замеров всегда именованный пакет. Git позже, работу вести только в лаборатории.

Разрешённый read-only запуск текущего кандидата:

```powershell
.\Run-RetainedF61.ps1 -App Builds/Probe-GlmStep11/app -Check FirstMaterials -SqlPooling Enabled
```

Контроль — то же с GlmStep8. MaterialsCache сверяет DTO с прежним SQL reader; Startup проверяет lifecycle lease. Пройденное без изменений не повторять. Все новые сравнения с одинаковым явным SqlPooling, не смешивать Enabled с историческим Disabled. Default драйвера исторический — не полагаться на него при сравнении.

Для отдельного нового ABBA-блока: создать новую папку и UTC-маркер, по4 FirstMaterials Step8/11 в порядке ABBA–ABBA, затем analyze_retained_materials.py с root/out/start. В Step10 режим pooling группирует один бинарник по ClientSqlPooling; в обычном сравнении нужен тот же pooling обоим. ProfilePhases/ProfileThreads только отдельно, анализатор отвергает профилированные результаты в обычной таблице.

База GmcSmetaPilot_E2E_2b7822cc95f6 остаётся, ownership в Manual/retained-fixture.json. Не трогать hosts, не удалять базы; старые Test-GlmClean/Manual Cleanup/auto-cleanup harness не запускать и не обходить guard. TLS .13:14333, проверка имени WIN-PJILKU9M5U1, TrustServerCertificate=False. Пароль не печатать/не архивировать. При ошибке сохранить базу/логи и разобрать причину.

Обычная двухклиентная write-регрессия Step11 ещё не выполнена: старые runner для неё удаляли базы. Не пытаться пройти их обходом запрета. Следующий небольшой блок можно направить на Сводную/Итоги и повторную обработку данных; не сводить всю оптимизацию к охоте за одним максимальным UI-gap.
