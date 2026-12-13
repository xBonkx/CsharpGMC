# Продолжение после шага 6

Сначала RESULT.md, MODEL.md, HANDOFF_STATE.json. Работа только в лаборатории; полный прогон и релиз отдельно, новый протокол meta.rev не начинать.

Source/GLM снова Step4. Полезный эксперимент B сохранён: Baseline + Cumulative/step1-plus-step3-plus-step4-plus-step6b.patch (либо 19 файлов из Cumulative/files). Добавка к Step4 — AttemptB/step6b.patch, шесть файлов; сверить SHA256 по manifest.json. Не пересобирать прежние пакеты поверх их доказательств: для новой правки новый вариант.

Следующий проверяемый блок — время до готовности первого документа/Материалов целиком. В новом пробнике измерить интервал от создания окна до готовности вкладки, отделить первое layout/render от SQL и публикации. Сравнить готовые Step4 и Step6b при тех же условиях, не теряя уже доказанные −28% workspace-ready. Если нужно профилирование UI, запускать отдельно, не смешивать DetailedTrace/EventPipe с обычными цифрами. Не добавлять искусственный sleep ради порога.

Владелец явно разрешил продолжать тесты под нагрузкой SQL-ПК. Это отдельная группа условий, уровень пока со слов владельца; server CSV по-прежнему нужен. Не требовать снятия нагрузки как разрешения на каждый следующий тест; сравнивать оба варианта при одинаковом режиме и отмечать изменения нагрузки. Старый опыт 14/16 и окна новых прогонов не считать подтверждёнными телеметрией без CSV.

Инструменты находятся в reproduction-tools с исходными относительными путями. Их запускатели ожидают корень лаборатории, запускать вложенную копию напрямую неправильно. Для реконструированного B использовать сохранённый Test-GlmTargeted.ps1 с фильтром 310 проверок; корневой фильтр сейчас возвращён к Step4.

```powershell
# Только если проверяемая копия содержит B, без одновременных нагрузок/сборок:
Copy-Item Results/GLM/Step6/reproduction-tools/Test-GlmTargeted.ps1 ./Test-Step6Targeted.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./Test-Step6Targeted.ps1 -Source GLM
# Готовые бинарники; каждый вызов создаёт и очищает свой fixture:
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./Run-GlmUndoProbe.ps1 -App Builds/Probe-GlmStep4/app -Check Startup -Step Step6
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./Run-GlmUndoProbe.ps1 -App Builds/Probe-GlmStep6b/app -Check Startup -Step Step6
python -I GlmTools/analyze_startup.py Results/GLM/Step6 Results/GLM/Step6/startup-abba-started.txt
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./Test-GlmClean.ps1
```

Выполненные проверки без изменения/нового конкретного риска не повторять. Для нового startup-блока создавать свой since-файл и отдельный выходной каталог сводок: не смешивать его с сохранёнными 8 замерами. При неочищенной базе остановиться, без KILL/непроверенного DROP. Пароль только в памяти/окружении, строгий TLS и порт 14333.
