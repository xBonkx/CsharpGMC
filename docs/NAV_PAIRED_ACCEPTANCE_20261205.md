# Восемь задач навигации: парная приёмка Qt/WPF — 05.12.2026

NAV-06, NAV-07, NAV-08, NAV-12, NAV-14, NAV-16, NAV-17 и NAV-20 приняты в исходниках на базе C# main `5b091a9261cd8377f9f502051ac0b8c7716b06ca`. Python-эталон: `4879a30cdf026561be89a81ea2be57c939e1a3f9` (`xBonkx/gmcsmeta`). Не опубликовано/не установлено, v1.35.1 и RELEASE_VERSION сохранены, рабочая БД не открывалась.

Приёмка выполнена не по чтению исходников, а по числам и пикселям двух настоящих приложений на одинаковых демо-данных: C# запускался в штатном `--demo` на `GmcSmetaPilot_Test_Agreement_Demo_991f4dfd4362` (схема 32), Python — на `GmcSmetaPilot_Demo_Python_991f4dfd4362` (схема 31), по 2500 строк. Снято 12 реальных состояний боковой панели и 39 состояний общей синтетической матрицы (три режима × ширины 270/300/420 DIP × normal/selected/selected-object/selected-deep/expanded/collapsed). Сверка `compare_navigation.py`: **157/157 проверок PASS**.

## Что исправлено

1. **Строка дерева 33 DIP (NAV-14/16/20).** В Python элемент — это 19-пиксельная строка плюс padding 7 сверху и снизу. В C# строка состояла из 17-DIP текста с padding 7, а кнопка раскрытия 16×18 добавляла высоту. Теперь `NavigationRowPadding` даёт 8 DIP сверху и снизу, `HeaderBorder.MinHeight=33`, раскрыватель 16×17 и не влияет на высоту. Вместо контурного шеврона — залитый треугольник Qt: 8×5 в раскрытом состоянии и 5×9 в закрытом, цвет `#676C79`, по центру 16-DIP колонки ветви.
2. **Выделение на всю строку (NAV-12).** Фон `#E8F0FE` и рамка клавиатуры занимают всю строку, а синяя полоска 3 DIP начинается на границе элемента после 16-DIP колонки ветви своего уровня, а не у края панели. Полоска — `Path` с обоими концами, срезанными радиусом 6; высота равна строке. Снят прежний полужирный вес выбранного текста: Python меняет только цвет на `#1E40AF`, вес документа остаётся 400, года/объекта — 600.
3. **Пропорции действий (NAV-07).** Вместо долей `* / 6 / Auto` добавлен `StretchPairPanel`: ширина делится поровну, но не меньше ширины содержимого (правило QBoxLayout со stretch 1 + 1). Зазор 6 DIP, внутренний padding кнопок `14,6`, минимальная высота сохранена. При ширине панели 300 DIP Qt даёт 141/125, C# — 151/115 при содержимом [151,101]; подписи не обрезаются.
4. **Обводка «Из Excel» (NAV-08).** Проверены normal/hover/pressed/disabled/focus: рамка 1 DIP, цвета рамки и фона совпадают с Qt в пределах 10/255 на канал, размер (115,32) не меняется от состояния.
5. **Фокус логотипа (NAV-06).** При старте вокруг бренда нет тёмной рамки ни в Qt, ни в C#; клавиатурный фокус C# рисует ровно одну рамку 222 px, Tab-остановка бренда сохранена. Рамка живёт в adorner-слое окна.
6. **Иконка приложения (NAV-17).** `WM_GETICON` обоих живых окон отдаёт 16×16 (small и small2) и 32×32 (big). Средняя разница Qt↔WPF — 0,04/0,03 из 255 (лимит 3), с исходным `app.ico` — 0,04/0,03. Файл `app.ico` побайтно равен Python-оригиналу по SHA-256 и содержит все 7 кадров.
7. **Хром панели (NAV-14).** Бренд 174×32 с зазором логотип/название 4 DIP; меню и сворачивание 39×33; поиск высотой 33 с 16-DIP лупой в 7 DIP от края и текстом в 37 DIP; сегменты 32 DIP с весами `14*/9*/10*` (110/70/80 при 272). Название документа начинается через 5 DIP после иконки, бейдж этапа отстоит на 10 DIP; без бейджа резервируется 10 DIP до даты.
8. **Общий зазор иконка/подпись (NAV-07, затрагивает HDR-вкладки).** У QPushButton Python между 16/18-DIP иконкой и текстом 4 DIP, а не 6. Значение исправлено в общих шаблонах `ToolbarIcons.xaml` и проверках шапки; отдельный маршрут HDR-10/11/12 после изменения — PASS.

## Доказательство по каждому ID

| ID | Фактический результат пары Qt/WPF |
|---|---|
| NAV-06 | `startup-sidebar`: ни одного тёмного пикселя кольца вокруг бренда на обеих сторонах; C# `focusable=true`, `tab_stop=true`; клавиатурная рамка ровно одна (222 px), Qt клавиатурный фокус рамки не рисует. |
| NAV-07 | Qt 141/125 (содержимое [141,100]), WPF 151/115 (содержимое [151,101]), зазор 6, зазор иконка/текст 4; обе кнопки не уже своего содержимого; ширина текста «Из Excel» совпадает в пределах 2,5 DIP. |
| NAV-08 | Пять состояний: рамка и фон в пределах 10/255, рамка ровно 1 px, размер (115,32) одинаков во всех состояниях. |
| NAV-12 | 12 реальных + 39 матричных состояний: фон на всю строку, полоска 3 DIP на границе элемента, высота полоски равна строке; без выбора полоски нет. |
| NAV-14/16 | 51 состояние: строки совпадают по порядку и глубине, высота 33 DIP, иконка 17 DIP в 7 DIP от начала элемента, текст через 5/3 DIP, вес и цвет совпадают, дата прижата к правому краю, длинное имя обрезается по тому же пределу, что в Qt. |
| NAV-17 | `WM_GETICON` small/small2/big = 16/16/32 на обеих сторонах; средняя разница 0,04/0,03; `app.ico` SHA-256 равен Python-оригиналу, 7 кадров. |
| NAV-20 | Общая матрица покрывает год, объект, папку, договор, КП, ДС, родителя с этапами, вложенный этап, остаток и архив; normal/selected/expanded/collapsed; 270/300/420 DIP. Структура строк и все типы совпали. |

## Оснастка и границы

- `tools/local-qa/Invoke-PairedSurfaces.ps1` запускает оба настоящих приложения на отдельном невидимом рабочем столе: C# — `GmcSmeta.App.Checks --demo <db>` (штатная demo-защита привязывает процесс к этой командной строке), Python — `paired_qt_reference.py` с импортом настоящего `main.py` и `_set_app_icon`, на его демо-БД. Фокус и окна владельца не переключались.
- `tests/GmcSmeta.App.Checks/PairedSurfaceDump.cs` — реальное окно C#: 51 состояние панели, все вкладки документа, снимки и `WM_GETICON`; `PairedDumpWriter.cs` — единая схема строк, иконок, текста, шрифтов и выбора. `tools/local-qa/paired_qt_reference.py` снимает ту же схему с Qt.
- `tools/local-qa/navigation_matrix.json` — общие синтетические строки для обеих сторон: все типы дерева, три уровня, два этапа и остаток.
- `tools/local-qa/compare_navigation.py` сверяет геометрию, цвета, шрифты, иконки и пиксельные прогоны; `Invoke-IsolatedWpf.ps1` получил передачу дочерних переменных и настраиваемый таймаут для длинного парного прогона.
- Для `--navigation-surface-check` нужен `qt-reference.json` из `navigation_surface_reference.py`. Запуск в пустой каталог без этого файла падает на входе оснастки, а не на продукте; итоговый прогон выполнен в `outputs/nav-surface` с готовым эталоном.

## Выполненные проверки

- Release build `GmcSmeta.slnx`: **0 ошибок / 1 предупреждение NU1510** (лишняя явная ссылка `System.Text.CodePages`).
- Точечный xUnit по затронутым и смежным исходникам (SidebarAgreement, HeaderAndSidebarCompletion, EstimateTypographyAndTools, SharedGlyphCatalog, ButtonFocusVisual, HeaderAndCompactFieldsDesign, NavigationAndCardsDto, NavigationReusePolicy, WorkspaceNavigationPolicy, WorkspaceNavigation, SparseAndNavigation): **92/92 PASS**.
- `--navigation-surface-check`: **PASS** (строки 33 DIP, доли действий, поиск 33/37, сегменты, полоска на элементе, полный фон строки, сворачивание/раскрытие).
- `--document-header-glyph-check`: **PASS** (7 вкладок, 126 сочетаний; общий зазор 4 DIP не сломал HDR-10/11/12).
- Полный offline WPF без SQL: **PASS** на итоговом дереве.
- Парная сверка Qt/WPF: **157/157 PASS**.
- Физический Windows DPI — 96; растровые 96/120/144 DIP относятся к контурам значков. Глобальная физическая multi-monitor/DPI-приёмка QA-14 остаётся открытой.

Полный релизный прогон не запускался: по прямому правилу владельца он отложен до отдельно разрешённого выпуска. SQL, рабочая БД и установка не затрагивались.

## Файлы и объём

База — `5b091a9261cd8377f9f502051ac0b8c7716b06ca`. Итоговый SHA этого блока указан в `CURRENT_TASK`/`MASTER_TODO` после commit.

- Приложение: 3 изменённых файла `+142/−103` (`MainWindow.xaml` 752→789, `MainWindow.xaml.cs`, `ToolbarIcons.xaml`) и новый `StretchPairPanel.cs` — 75 строк.
- Тесты: 8 изменённых файлов `+195/−41` (`NavigationSurfaceChecks` +91/−21, `Program.cs` 983→1004, `VisualAuditChecks`, `DocumentHeaderGlyphChecks` и 4 исходных xUnit-файла); новые `PairedDumpWriter.cs` — 285 и `PairedSurfaceDump.cs` — 376 строк.
- Оснастка: `Invoke-IsolatedWpf.ps1` +5/−3; новые `Invoke-PairedSurfaces.ps1` — 33, `compare_navigation.py` — 440, `navigation_matrix.json` — 17, `paired_qt_reference.py` — 517 строк.
- Документы: этот отчёт, `ACCEPTANCE_TODO`, `MASTER_TODO`, `EXECUTION_TODO`, `CURRENT_TASK`, `CHANGELOG`.
- Крупных файлов сверх прежних порогов не добавлено; `MainWindow.xaml` остаётся ниже 1000 строк, новая независимая логика вынесена в `StretchPairPanel` и отдельные файлы оснастки.

## Воспроизведение

```powershell
pwsh -NoProfile -File tools/local-qa/Invoke-PairedSurfaces.ps1 `
  -CSharpDatabase GmcSmetaPilot_Test_Agreement_Demo_991f4dfd4362 `
  -PythonDatabase GmcSmetaPilot_Demo_Python_991f4dfd4362 `
  -Reference C:/path/to/gmcsmeta -Out outputs/paired

python tools/local-qa/compare_navigation.py --qt outputs/paired/qt --wpf outputs/paired/wpf `
  --icon src/GmcSmeta.App/Assets/app.ico --reference-icon C:/path/to/gmcsmeta/smeta/assets/app.ico

python tools/local-qa/navigation_surface_reference.py --reference C:/path/to/gmcsmeta --out outputs/nav-surface
pwsh -NoProfile -File tools/local-qa/Invoke-IsolatedWpf.ps1 `
  -Mode '--navigation-surface-check outputs/nav-surface' -Log nav-surface-final.log
```

Артефакты: `outputs/paired/wpf`, `outputs/paired/qt` (JSON + PNG на каждое состояние), `outputs/nav-surface/qt-reference.json` и матрица WPF, логи `outputs/paired-wpf.log`, `paired-qt.log`, `nav-surface-final.log`, `header-glyph-final.log`, `nav-offline-final.log`. Каталог `outputs/` — локальные артефакты приёмки, в репозиторий не входит.
