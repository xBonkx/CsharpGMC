# Продолжение Step8

Сначала читать `HANDOFF_FOR_CODEX.md`, `HANDOFF_STATE.json`, `LAB_CONSTRAINTS.json` и этот `RESULT.md`. Работать только в `C:\Users\user\Documents\GMC-F61-Lab`. Git потом; установленную программу не заменять. Source/GLM сейчас Step4+Step8, кандидаты Step5/6 отдельно сохранены.

## Разрешённый живой запуск

Из PowerShell в корне лаборатории:

```powershell
.\Run-RetainedF61.ps1 -App Builds/Probe-GlmStep8/app -Check MaterialsCache
.\Run-RetainedF61.ps1 -App Builds/Probe-GlmStep8/app -Check FirstMaterials
```

По одной команде за раз. Контроль — тот же запуск с `Builds/Probe-GlmStep4/app`. Driver требует HANDOFF READY и отсутствие другого теста, проверяет сервер/экземпляр/TCP/TLS/права/владение fixture, сравнивает read-only снимки и сохраняет результаты. Новый результат в `Results/RetainedTests/`. Пароль берётся из Private в память дочернего процесса; в argv/отчёт не печатается.

Используется уже существующая база `GmcSmetaPilot_E2E_2b7822cc95f6`; файл владения `Manual/retained-fixture.json` сохранять. Ни при успехе, ни при сбое базу не удалять. Не редактировать hosts, не запускать Test-GlmClean, Manual Setup/Cleanup, старые сетевые серии и прочие автоочистители, не обходить их блокировку. Старые инструкции с требованием Cleaned=true исторические. Сейчас результат должен содержать DatabaseRetained=true, DatabaseDeleted=false, HostsTouched=false, SnapshotUnchanged=true.

Driver подключается строго к IPv4 .13:14333 и проверяет сертификат для WIN-PJILKU9M5U1. Другие экземпляры, рабочие базы и порт1433 не использовать. Никаких TrustServerCertificate=True, KILL, force disconnect или ручной очистки.

Адресные offline-тесты: `Test-GlmTargeted.ps1 -Source GLM`; пройденные тесты без изменений повторять не нужно. После изменения исходников собирать новый именованный вариант через Build-GlmVariant, не перезаписывать эталон/старые измеренные пакеты.

Для нового сбалансированного блока сохранить UTC-маркер, выполнить FirstMaterials в порядке Step4/Step8/Step8/Step4 дважды, затем:

```powershell
python -I GlmTools/analyze_retained_materials.py . <новая-папка-результатов> <файл-UTC-маркера>
```

Не перезаписывать результаты Step8. Анализатор ожидает ровно8 успешных процессов после маркера и один fixture. Во время замеров не запускать сборки/тяжёлые проверки. Режим памяти отметить как неподтверждённый, пока нет телеметрии SQL-ПК. Этот сценарий только читает, прежние конфликт/Undo проверки не заменяет.
