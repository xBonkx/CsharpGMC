# Шаг 4a: воспроизведение и продолжение

12.12.2026. Частичный результат сохранён. Лаборатория READY, активных проверок нет; перед новой нагрузкой обязательно повторить Test-GlmClean.ps1.

## Что использовать

- Готовый вариант: Benchmarks/GlmStep4. Продуктовые DLL собраны из Source/GLM, harness и runtime общие с контролем.
- Только добавка 4a к шагу 3: step4.patch и files; SHA256 — manifest.json.
- Полный результат 1+3+4a от исходной 1.35.30: Cumulative/step1-plus-step3-plus-step4.patch либо 13 файлов Cumulative/files, хеши — Cumulative/manifest.json.
- Исходная версия: Source/Baseline, commit 5a8be93e0a5ac8df807ec6b96cb0946cb9e21d56. Не изменять. Текущая рабочая копия Source/GLM соответствует экспортированному результату.
- Логи сборки и 246 адресных тестов: build.log, targeted-tests.log. Пара обеих вкладок: pair. Измерения: measurements.csv, block-q3-analysis.txt, сырьё ../runs/*-q3.

App SHA256: 436207D6BAF612BAA3C6A73B9B651AF17C6D89B88ABA73C7B9D784ECEF32718A.
Core SHA256: 6FA11B0283AEA122C320017190D35229AB8812A59E0353C9D837CEF87CD45915.

## Правила

Все команды из корня GMC-F61-Lab. Одна нагрузка одновременно, без сборок/профилирования во время серии. Не пересобирать пакеты GlmControl/GlmStep1/GlmStep3 поверх существующих доказательств. Для следующего изменения — новый вариант и новый тег блока.

Сначала читать MODEL.md и REVIEW.md: точный SQL-образ и исходник сравнения очереди — разные сущности. При смене ревизии обязательно старое чтение под блокировкой. Не выносить сравнение, права, квитанцию или COMMIT из транзакции. Не начинать новый протокол meta.rev: разрешена только карта/проектирование.

## Уже выполненные команды (без необходимости не повторять)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./Test-GlmTargeted.ps1 -Source GLM
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./Build-GlmVariant.ps1 -Variant GlmStep4 -Source GLM -Note "step 1 + 3 + 4a; SQL-readback provenance guard"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./Run-GlmReadbackPair.ps1 -App Builds/Probe-GlmStep4/app -Tab Summary -Step Step4
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./Run-GlmReadbackPair.ps1 -App Builds/Probe-GlmStep4/app -Tab Materials -Step Step4
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./Run-GlmBlock.ps1 -Sequence "GlmControl,GlmStep3,GlmStep4,GlmStep3,GlmStep4,GlmControl,GlmStep4,GlmControl,GlmStep3" -Block q3 -Repeats 3
python -I GlmTools/analyze_block.py . q3 GlmControl GlmStep3 GlmStep4
python -I GlmTools/run_metrics_csv.py . q3 GlmControl GlmStep3 GlmStep4
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./Test-GlmClean.ps1
```

Если нужен повтор, q3 не переиспользовать: выбрать новый свободный тег. Пароль — только Private/runner-password.txt, в память и окружение дочерних процессов; не argv и не отчёты. Строгий TLS, имя WIN-PJILKU9M5U1, порт 14333. Только собственные синтетические базы с проверкой владения. При неподтверждённой очистке остановиться; без KILL и удаления неизвестных баз.

## Следующий полезный блок

Открытие до 511 мс и рабочее зависание 5+ секунд остаются открыты. План рабочего замера — ../WORK_PC_FREEZE_PLAN.md. Возможный следующий путь очереди — объединение обращений SQL: сначала модель зависимостей и транзакционных гарантий, затем отдельный вариант/замер, не менять вместе с новой схемой блокировок. Сохранить исходные шаги и отрицательные результаты. Git, релиз и замена установленной программы не разрешены; полный прогон отложен до отдельно разрешённого релиза.
