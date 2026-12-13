# Воспроизведение диагностики первого открытия

Исходники приложения менять не нужно: готовые Builds/Probe-GlmStep4/app и Builds/Probe-GlmStep6b/app сохранены. Сначала MODEL.md и RESULT.md. Это один WPF-клиент в каждом отдельном процессе, не конкурентная запись двух клиентов.

Текущий Probe поддерживает --first-materials-probe. Запуск из корня лаборатории:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./Test-GlmClean.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./Run-GlmUndoProbe.ps1 -App Builds/Probe-GlmStep4/app -Check FirstMaterials -Step Step7
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./Run-GlmUndoProbe.ps1 -App Builds/Probe-GlmStep6b/app -Check FirstMaterials -Step Step7
python -I GlmTools/analyze_first_materials.py Results/GLM/Step7 Results/GLM/Step7/abba-started.txt
```

Последняя команда воспроизводит сводку сохранённого блока; если добавлялись новые прогоны, старый since-файл включит и их. Для нового сравнения использовать новый отдельный Step-каталог и новый UTC since-файл, не перезаписывать текущие сводки. Текущий код сохраняет детальную JSON-копию в startup-profiles внутри Step7; полный путь печатается в FIRST_MATERIALS_DETAIL, разбор читает его из raw log.

Запускатели ожидают PSScriptRoot=корень лаборатории: вложенные копии из reproduction-tools напрямую не запускать, для восстановления копировать с сохранением относительных путей. Пробник собирается отдельно `dotnet build Probe/Probe.csproj -c Release --no-restore`; сборку не совмещать с измерениями. Общий продуктовый harness не пересобирать и runtime между вариантами не менять.

SQL-снимки сравниваются без первой строки capturedUtc, остальные строки совпадают. Provider event завершения ExecuteReader не равен завершению чтения всех результатов; пауза pulse может пересекать границу стадии. Не превращать поля MaterialsReadBindMs/LayoutTailMs в точное разделение SQL/layout без дополнительных маркеров/профиля.

Владелец разрешил тесты под нагрузкой SQL-ПК. Фактическое покрытие и уровень требуют CSV с ПК, их всё ещё нет. Последующие сравнения отмечать как эту группу условий, не как обычный ненагруженный режим. Только собственные fixture, strict TLS и14333, без KILL/непроверенного DROP, Git/релиза/замены установленной программы. Полный прогон — при отдельно разрешённом релизе.
