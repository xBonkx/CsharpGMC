# 29.11.2026 — окна, локальные стили и динамические отступы

База bb041b6; параллельные функциональные изменения не перезаписывались. Канонический дизайн: 246 → 248 CODE READY, 3 PARTIAL, 2 BLOCKED; DONE не объявляется.

## SPACE-15 — CODE READY (реализация)

- Предыдущий D-проход 0174fa25 классифицировал все 46 XAML: минимумы для читаемости, размер иконок, ширины таблиц и естественная геометрия оставлены обоснованными.
- WindowWorkArea: одна opt-in политика для окон на ближайшем фактическом мониторе; DIP через DynamicFormLayout.WorkAreaFor (MonitorFromWindow/GetMonitorInfoW/effective DPI). Не ограничивать окно до появления HWND; SourceInitialized/Loaded/LocationChanged/StateChanged и отложенный DPI refresh. Сохраняет локальные MaxWidth/MaxHeight и MinWidth/MinHeight; нативная максимизация без искусственного ограничения, минимизация не пересчитывает cap. Attach идемпотентен, detach/Closed снимают обработчики.
- 28 прежних XAML primary-work-area bindings заменены, ObjectDialog также подключён: всего 29 вспомогательных XAML Window. MainWindow намеренно исключён. Shared workspace/procurement/dynamic chrome и общий Loaded fallback покрывают code-created окна; окно добавления человека/автомобиля и копирования системы теперь ресайзятся, имеют scroll-body и закреплённый wrapping footer. Callback, данные и проверки сохранены.
- Статический compare к bb041b6 подтвердил все 29 XAML root opt-ins. Тесты исходников обновлены вместо ожидания старого MaxHeight, новый полный root audit и WPF cap fixture написаны.
- Важное ограничение: намеренные MinWidth/MinHeight остаются сильнее monitor cap, поэтому очень маленький экран ниже минимального размера может требовать перемещения/прокрутки. Поведение фактического окна на нескольких мониторах, DPI 100/125/150%, длинный текст и footer проверяются в SPACE-15.03; не пройдено в этой сессии.

## SPACE-18 — CODE READY (реализация)

- Предыдущий D-проход [DESIGN_PASS_20261129_SEMANTICS_CLOSURE](DESIGN_PASS_20261129_SEMANTICS_CLOSURE.md): полный инвентарь локальных стилей, не обнаружены перекрывающие App.xaml style keys; удалены три неиспользуемых стиля с тройной проверкой ссылок. Сохранены используемые модульные роли, а не механически заменены на один стиль.
- Добавлена автоматическая source regression для коллизий keyed Style между App.xaml + Theme/*.xaml и всеми модульными XAML. Намеренные локальные Thickness-override в standalone host не считаются style collision. Код реализации завершён; физическая приёмка остаётся.

## SPACE-19 — PARTIAL

- 88 замен (включая setter и WorkspaceWindowUi.Pad) в восьми файлах: ExcelExistingUpdatePreviewWindow 17, ExcelImportPreviewWindow 13, PeopleImportPreviewWindow 11, PtoCertificatesWindow 15, PtoEditorWindow.xaml.cs 10, WorkspaceQueryWindows 10, HelpDialog 8, EstimateView.Sections 4. Все прежние числовые значения DIP сохранены. 30 дополнительных смысловых ролей, существующие ресурсы переиспользованы; LayoutSpacing.Get читает общий LayoutMetrics.xaml. 38 уникальных использованных ключей, статический compare: отсутствующих ключей нет.
- People editor и system-copy также используют общие field/footer/spacing roles без числовых локальных отступов в новом layout. Не считать 88 замен отдельными каноническими задачами.
- Остались другие code-created формы/локальные значения, нужен контекстный аудит. Не менять автоматически вычисляемую вложенность, динамическое распределение карточек, толщину рамок и печатные документы. Не переносить все специализированные величины в общий ресурс ради счётчика.

## Проверки и решения

- Source regression: DesignClosureSourceTests.cs, DynamicFormLayoutSourceTests.cs, CompactDialogLayoutSourceTests.cs, SharedTextRoleCoverageTests.cs; WPF fixture VisualAuditChecks.cs. Static compare/readback, все 29 root opt-ins и все использованные ключи проверены. Отчёт предыдущего D-прохода фиксирует build 0 ошибок/256 предупреждений именно на 0174fa25, не на нынешних изменениях.
- Текущие .NET build/xUnit/App.Checks, Windows GUI/DPI и SQL Pilot не запускались. Не выдавать исходниковые проверки за выполненные тесты. Несколько atomic GraphQL commit запросов завершились ошибкой; оставшиеся XAML сохранены отдельными SHA-guarded update_file, readback подтвердил все 29.
- GRID-28 и HOME-03 не повышены: нужны безопасный выбор ячеек в структурных таблицах и решение Qt tracking. QA-09/19 остаются BLOCKED на реальных скриншотах. Не менялись SQL/схема/финансы/данные/релиз этим проходом.
