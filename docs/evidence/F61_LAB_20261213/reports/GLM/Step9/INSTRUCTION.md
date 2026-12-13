# Продолжение после Step9

Работать только в C:\Users\user\Documents\GMC-F61-Lab. Читать HANDOFF_FOR_CODEX.md, HANDOFF_STATE.json, LAB_CONSTRAINTS.json и Step9/RESULT.md. Текущие Source/GLM и эталон — **Step4+Step8**. Не путать с отдельным сохранённым кандидатом Step9. Новых Git/релиза/установки не было.

База GmcSmetaPilot_E2E_2b7822cc95f6 намеренно сохранена; Manual/retained-fixture.json не удалять. Hosts не менять, базы не удалять. Старые Test-GlmClean/сетевые серии/Manual Cleanup не запускать, их guard не обходить. TLS строгий, .13:14333, проверяемое имя WIN-PJILKU9M5U1, TrustServerCertificate=False. Пароль только Private, не печатать.

## Повторить конкретные проверки при необходимости

Канонический реальный WPF-клиент, read-only:

```powershell
.\Run-RetainedF61.ps1 -App Builds/Probe-GlmStep8/app -Check FirstMaterials
```

Кандидат — та же команда с GlmStep9. Для диагностики добавить -ProfilePhases и при необходимости -ProfileThreads: результаты будут в run/phase-trace и run/threads.*. Профилирование меняет время, не смешивать его с обычным сравнением. Анализатор analyze_retained_materials.py теперь отвергает профилированные результаты в обычной таблице.

Проверка JSON готового бинарника без SQL/WPF-окон:

```powershell
$env:GMC_F61_PROBE_APP='Builds/Probe-GlmStep9/app'
.\Probe\bin\Release\net10.0-windows\F61.Probe.exe --settings-json-probe
```

Она сохраняет файлы под Step9/settings-probes, не меняет пользовательский профиль. При смене App на GlmStep8 тот же набор проверяет прежний сериализатор. Сборку/проверки одновременно с обычными измерениями не запускать. Готовые варианты и старые отчёты не перезаписывать.

Новые поля Observation в profile/first-materials.json снимаются после idle/остановки timer: realized rows, viewport, allocated bytes, cumulative GC pause/collections клиента. Они не требуют GC.Collect/UpdateLayout. Это не память сервера и не длительность одной GC-паузы.

Следующий шаг — диагностический, без общего рефакторинга: связать client GC events и UI pulse по времени, отделить первое создание BAML/шаблонов от повторного открытия. Сохранить read-only snapshot fence, никаких урезаний Undo/CAS. После измерений принимать только доказанное; локальный выигрыш настроек14мс уже сохранён и не потеряется при новых опытах.
