# Продолжение после Step14

Сначала корневой AGENTS.md, WORK_LOG.md, HANDOFF_STATE.json, LAB_CONSTRAINTS.json и RESULT.md. Постоянное правило владельца: основные рабочие сценарии **2 независимых WPF-клиента одновременно**, каждому отдельный process/desktop/profile/журнал, результат каждого и реальное пересечение сценариев. Тестовые2 окна одного процесса не эквивалентны. Startup loading сейчас вторичен, приоритет текущий ввод/навигация/сохранность/Undo.

Текущий Source/GLM кандидат Step4+6b+8+12+13c+14. Установленную программу/Git/релиз не менять. Сборки и контроль13c сохранены отдельно. Пройденное без изменения/ошибки/нового вопроса не повторять.

Стандартный небольшой2-client workflow — Run-RetainedF61.ps1 без параметров (GlmStep14, TwoClientMaterials, Pooling=Enabled). Для непрерывной работы, уже пройдено:

```powershell
.\Run-RetainedF61.ps1 -App Builds/Probe-GlmStep14/app -Check TwoClientBurstMaterials -SqlPooling Enabled
.\Run-RetainedF61.ps1 -App Builds/Probe-GlmStep14/app -Check TwoClientBurstSummary -SqlPooling Enabled
```

Чтобы часть вводов пришлась на реальные подтверждения SQL, добавить **-LiveBurstDrain**. По одной серии за раз. Каждый actor вводит30 значений, возвращается к своей owning editing tab до release, затем проверяет SQL и30 Undo. Нормальный success требует PendingReturnEnabled=true,30 accepted edits, restored snapshots обоих документов; LiveBurstDrain дополнительно InputsAfterOwnReceiptObserved>0.

-BurstBaselineDiagnostic — только сравнительная диагностика13c: он принимал29 и не позволял30-й input до release. Её PASS означает, что измерение/восстановление завершены, не успешную UX приёмку. Не объединять со стандартными результатами. Старые method-only timings не сравнивать напрямую с финальным dispatcher post→end.

Новые результаты Results/RetainedTests/<run>. Role JSON содержит InputMs/Execution/Wait, UI input pulse, return timing, SQL/data/Undo/close evidence. Это реальные DataGrid events через test API на скрытых desktop, не физическое время экрана. Financial fields не публиковались из непроверенного общего кэша; fast resume ограничен своей здоровой accepted queue, ошибки/черновики/иная metadata идут обычным validation path.

Read/write fixtures раздельны, оба сохраняются. Write metadata Manual/retained-write-fixture.json, Dirty=false/DataRestored=true после финальных раундов. Dirty=true — не повторять и не сбрасывать marker вручную, сначала сохранить логи/сравнить snapshots. Explicit restore-diagnostic — bounded восстановление только известных synthetic inputs через существующий CAS, не автоматический обход и не инструмент для рабочих данных.

Hosts не менять, базы не удалять; не запускать Test-GlmClean/Manual Cleanup/auto-delete runner. Только14333, strict TLS/HostNameInCertificate, не TrustServerCertificate=True. Пароль только Private/env, не argv/отчёт/архив. Полный прогон только при отдельно разрешённом релизе.

Итоговые114 targeted tests и4 двухклиентных burst раунда пройдены, все240 inputs≤100мс, оба snapshots каждый раз восстановлены. Следующую задачу брать из остатка, не переисследовать этот baseline return bug как новую гипотезу. Прочие поля/длинные реальные строки/массовые операции и новые conflict scenarios ещё могут требовать отдельных2-client workflow.
