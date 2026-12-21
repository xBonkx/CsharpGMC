# Аудит кода: лишнее, устаревшее, быстродействие — 20.12.2026

Статус: независимый статический аудит по ревизии `main` `9f616b7e4` (20.12.2026). Код не менялся. Выполнено: сборка решения (`dotnet build GmcSmeta.slnx` — 0 ошибок), разбор исходников скриптами (поиск ссылок, дубликатов, размеров), чтение горячих путей. Полный прогон тестов, SQL- и WPF-замеры не выполнялись — по действующему правилу полный прогон только при релизе. Все числа ниже — строки и файлы, это **не** метрика покрытия и не доказательство быстродействия.

Задание владельца: «200k+ строк, кажется, там очень много лишнего» — проверить, где именно лишнее и где тормозит.

## TODO владельца от 21.12 · КП на 2 500 позиций

Поверх main d523ca37f. Приоритет у пяти пунктов ниже. Результаты по коду и изолированным тестам. Фактическое число команд и задержки не измерялись. 60 команд из первоначального разбора относятся к двум участкам полного чтения и зависят от состава строк. Оценку Ш-7 нельзя автоматически прибавлять к ним. Например, проверки двух составных адаптеров КС выполняются условно, они не относятся к каждой цене КП.

| Пункт | Реализовано | Осталось проверить или доработать |
|---|---|---|
| П-1 / Ш-1 | Смета S-01 читает затронутые позиции и исходные ячейки для подтверждённых цены, количества, закупочной цены, цены работы и примечания. Подходят также подтверждённые числовые группы и вставка при наличии исходных ячеек. Суммы разделов пересобирает штатный алгоритм. При другой записи, новом значении формулы, потере истории или расхождении исходных данных остаётся полное чтение. | Проверить двумя клиентами, включая запись из Материалов и Сводной и отказ повторного редактирования при конфликте. Для отдельных финансовых команд и компонентов без обычных исходных ячеек остаётся полная сверка. Totals.ReadOneWithRules читает числовые данные всех верхних позиций. Отдельно оценить переход к расчёту только зависимых итогов с сохранением скидок, округления и НДС. |
| Ш-7 | В рабочем режиме S-01 проверка идентичности подключения включена в начало SQL-пакета подготовки перед блокировками и журналом. Убран отдельный вызов ExecuteScalar. Испытательный маршрут сохраняет собственную проверку. | На изолированном стенде проверить отказ при смене подключения и восстановление прежней квитанции. Проверки триггеров, прав и очистка соединения сохранены. Дальнейшее объединение рассматривать только с доказательством неизменности защиты. |
| П-8 | При включённых этапах неизменённые строки переиспользуются. Для небольших изменений доступна замена строк без сброса всей таблицы. | В WPF проверить выделение, прокрутку и фильтр после смены распределения. Структурные изменения и несовместимый порядок сохраняют полную публикацию. |
| П-3 | При Esc обычная ячейка восстанавливается из опубликованной строки и редактор заново получает её значение. | В WPF проверить Esc и потерю фокуса. При неподтверждённой записи, временной строке или неизвестном владельце сохраняется сверка. |
| П-9 | Подготовка групповых цен и числовой вставки перенесена в фон. Перед очередью повторно проверяются документ и состав группы либо диапазон. | Проверить переключение КП во время большой вставки и отмену пакета после сохранения. |

Проверено 21.12. Release App без ошибок, 109 предупреждений. 91 адресная проверка xUnit прошла с учётом исправления тестовых данных и проверок исходников. Два отдельных теста моделей строк App.Checks без окон прошли. На 2 500 позициях SQLite результат двух изменённых строк совпал с полной загрузкой, 2 498 остальных сохранили свои экземпляры. В тесте этапов проверены сброс ввода и смена версии представления. Это не приёмка SQL Server и WPF. Полный прогон отложен до релиза.

## 21.12 · Перепроверка быстродействия

Ниже текущее состояние пунктов; исходный срез от 20.12 оставлен без изменений. «Готово по коду» относится только к указанному сценарию, не к живой приёмке или замеру времени.

| Пункт | Статус | Что сделано / что осталось |
|---|---|---|
| П-2 | Готово по коду в обычном КП | Повторный ввод того же числа в другом формате не вызывает SQL. Формулы, NULL и составные сценарии не менялись. |
| П-5 | Готово по коду | Убран повторный скрытый прогрев Материалов после каждой правки; при открытии проверяется свежесть. |
| П-10 | Частично готово | В меню цвета сметы один обход вместо трёх; остальной ПКМ не менялся. |
| П-1 | Частично реализовано | Адресное чтение в S-01 и границы применения описаны в TODO выше. |
| П-3 | Реализовано для обычных ячеек | Проверка поведения редактора в WPF остаётся. |
| У-2 | Частично готово в S‑01 | Книга заявки уже создавалась в фоне. Теперь на потоке окна не ждут запуска Excel и очистки временного файла. Финальная публикация и передача отметки остались вместе; старый режим не менялся. |
| У-3 | Готово по коду для неизменного снимка S‑01 | «Сводка по объектам» при возврате не очищает и не перепривязывает данные, если фоновая сверка подтвердила тот же снимок. Новый снимок и ошибка по прежним правилам. |
| У-4 | Частично готово | При закрытии окна неизменная геометрия не перезаписывает настройки на диске. Настоящие изменения и восстановление повреждённого файла сохраняются. Навигация и журнал ошибок не менялись. |
| У-5 | Готово по коду | Поиск в КС‑2 объединяет серию символов штатным фильтром с отложенным применением. Очистка без блокеров остаётся сразу; скрытая таблица и активный редактор не перефильтровываются. |

Пакет [74958af](https://github.com/xBonkx/CsharpGMC/commit/74958af33bb4bcabbebabed3fd078a5b7a70d269): 73 адресных проверки, сборка под Windows без ошибок. Живая скорость не замерялась.

- **П-2 — узкий сценарий обычного КП.** Простое открытие и уход из неизменённой ячейки уже обходили запись до этой правки. Теперь повторный ввод того же числа в другом формате (например, `12,340` вместо `12.34`) тоже завершается до очереди и SQL. Это касается отдельной числовой ячейки без формулы и связей; NULL, ноль, новое число, формулы, группы и этапы не уравниваются.
- **П-5 — скрытое повторное чтение Материалов.** В открытой смете верхняя граница — одна фоновая попытка на эпоху протокола. Временная занятость до старта не расходует попытку. Если начатое чтение отменено или после правки снимок устарел, следующий вход в Материалы проверяет свежесть по прежнему маршруту; скрытые повторы не запускаются.
- **П-10 — цветовое меню, не весь ПКМ.** Для открытия меню цели цвета разрешаются один раз вместо трёх; при клике и отправке полная сверка остаётся. На изолированном наборе из 2500 позиций и заголовка — 2 501 вместо 7 503 посещений строк только на этом участке. Это не время открытия в WPF.
- **П-1 и П-3.** Прежняя оценка полного чтения относится к состоянию до внедрения адресной сверки. См. TODO выше. Для отдельной диагностики доступны метки estimate_scoped_cells_sparse, estimate_sql_batch, estimate_worker_dto_projection и estimate_ui_publish. Они не считают команды SQL.

## 1. Итог для владельца

1. **Скопированного и брошенного кода в программе мало.** Точные повторы блоков — 0,2% строк, повторы с переименованными переменными — 0,3%. Закомментированного кода — около 190 строк на 228 тысяч. Ни на что не ссылающихся членов — 13 (~265 строк). Из 567 ресурсов XAML не используются 15. Пустых `catch` — 3. Здесь чисто.
2. **Лишний вес сидит в трёх других местах.**
   - **Тесты, которые проверяют текст исходников, а не поведение:** 460 файлов, 71 тысяча строк — 37% всех тестов. Они не ловят реальные ошибки, ломаются от любого переименования и удерживают мёртвый код.
   - **Подсистемы, недостижимые из программы, но удерживаемые тестами:** около 5,5 тысячи строк, 2,4% продукта (`CostSummaryPane`/`CostSummaryWindow` ~2,4 тыс., `StagesDialog` ~1,05 тыс., `Ks3ReportWindow`, `ActsWindow`, 12 типов в Core и App).
   - **Двойные маршруты записи S-01:** старый `SqlServer*` — 157 файлов / 50,4 тыс. строк, новый `Sql*` — 177 файлов / 45,9 тыс. строк. Это ожидаемо до переключения, но объём известен, и старый маршрут местами ещё работает на UI-потоке.
3. **Главный резерв скорости — запись ячейки.** После каждой подтверждённой правки программа перечитывает весь документ и все «оригиналы» (по оценке — 80–110 запросов, не замерялось). Выход Tab из **неизменённой** числовой ячейки даёт SQL-запись. Esc в ячейке даёт полную перезагрузку.
4. **Остальное по скорости:** синхронный SQL на UI-потоке в старом маршруте главного окна, синхронный Excel-экспорт, семь опрашивателей раз в 10 секунд, циклы ожидания на `Task.Delay`.
5. **SQL-слой.** Чтение сметы упаковано хорошо. Тормозит старый маршрут записи: массовые операции идут построчно (на 2800 строк — до ~17 тыс. запросов в одной транзакции), некоторые режимы «только посмотреть» держат глобальный замок на одну строку `meta.rev`, Undo одной ячейки делает два полных снимка договора. В новом маршруте на каждую запись выполняется тяжёлый допуск протокола (оценка 18–20 запросов на запись).
6. **Инфраструктура:** сборка и тесты в CI запускаются только вручную (при ~850 коммитов в сутки в `main`); в истории репозитория лежит 60 МБ доказательств (zip 53,5 МБ + JSON 7 МБ).

## 2. Измеренная база

| Область | Файлов | Строк |
|---|---|---|
| `src/GmcSmeta.App` (WPF), `.cs` | 414 | 104 237 |
| `src/GmcSmeta.Core/Db` (SQL), `.cs` | 380 | 103 224 |
| `src/GmcSmeta.Core/Domain`, `.cs` | 178 | 17 943 |
| `src/GmcSmeta.Core` прочее + `GmcSmeta.Cli` | 21 | 3 104 |
| **Весь продукт `src/`, `.cs`** | **993** | **228 508** |
| `src/`, `.xaml` (все в App) | 55 | 11 595 |
| `tests/`, `.cs` (Core.Tests 811/114 646, App.Checks 117/29 601, Pilot.E2E 113/41 539, остальные) | 1 065 | 193 092 |
| `docs/` | 461 (378 `.md`, 37 590 строк, 72,5 МБ) | — |

Тестовых методов: 4 007 `[Fact]`, 911 `[Theory]`, 4 510 `[InlineData]`. Сборка: 0 ошибок, 73 уникальных предупреждения (App 48, Core 8, Cli 2, tests 15).

Крупнейшие семейства: `EstimateView*` — 104 файла / 33,0 тыс. строк, `MainWindow*` — 41 / 9,7 тыс., `ActsEditorView*` — 17 / 6,5 тыс., `ProcurementPane*` — 15 / 6,2 тыс.

## 3. Лишний и устаревший код

### 3.1. Проверено и чисто

| Проверка | Результат |
|---|---|
| Точные повторы блоков ≥10 строк (после нормализации пробелов) | 360 строк из 151 698 (0,2%) |
| Структурные повторы ≥12 строк (идентификаторы и литералы заменены) | 346 строк из 111 934 (0,3%) |
| Закомментированный код | 186 строк (App 68, Core/Db 98, Domain 17, прочее 3) |
| Закрытые члены без ссылок | 13 подтверждены вручную, ~265 строк (Приложение А); ещё ~20 кандидатов (~210 строк) требуют точечной проверки |
| Пустые `catch` | 3 (`PtoWindow.xaml.cs:304`, `SqlStrictMetaRevGuard.cs:85`, `SqlWriteExecutor.cs:415`) |
| SQLite в продукте | 0 файлов (30 файлов в tests — тестовый харнесс) |
| TODO/FIXME/HACK | 0 |

### 3.2. Подсистемы, недостижимые из программы

Проверено поиском по всему `src/`, `tests/`, `tools/`: в продукте эти типы никто не создаёт и не вызывает, ссылаются только тесты.

| Подсистема | Объём | Доказательство | Держат |
|---|---|---|---|
| `CostSummaryPane` + `CostSummaryWindow` (вторая реализация «Сводной») | 11 файлов, ~2 376 строк (`CostSummaryPane.xaml.cs` 781, `.Smr.cs` 331, `.Materials.cs` 317, `.xaml` 314, `CostSummaryWindow.Totals.cs` 208, `.Materials.Actions.cs` 166, `.ViewState.cs` 135, `.SummaryRoundTrip.cs` 88, `MainWorkspaceSearchUi.cs` 12, `CostSummaryWindow.xaml(.cs)` 24) | `new CostSummaryWindow` в `src` — 0; `new CostSummaryPane` — 1 и только внутри `CostSummaryWindow.xaml.cs:11`; комментарий `EstimateView.xaml.cs:600` — «CostSummaryPane (contract) replaced by the same panels as KP» | 24 тестовых файла (в т. ч. `*SourceTests`) |
| `StagesDialog` («Этапы») | 3 файла, ~1 054 строки (`StagesDialog.xaml.cs` 967, `.xaml` 73, `EstimateDialogSearchUi.cs` 14) | `new StagesDialog` в `src` — 0; единственное упоминание вне своих файлов — `EstimateDialogSearchUi.cs:5` (его же partial) | 16 тестовых файлов |
| `Ks3ReportWindow` | 2 файла, 264 строки | `new Ks3ReportWindow` — 0 в `src`, tests и tools; держат только тесты, читающие исходники | 8 тестовых файлов |
| `ActsWindow` (отдельное окно КС) | 2 файла, 24 строки | `new ActsWindow` в `src` — 0 (КС возвращены во вкладку) | 3 тестовых файла |
| `MetalLegacyImportPreviewWindow` | 171 строка | ссылок нет нигде | — (модуль металла отключён) |
| `SqlServerDatabase.SetWorkPrice` (построчная запись «цена работы», 5 команд на строку) | `src/GmcSmeta.Core/Db/SqlServerDatabase.cs:685-790`, ~105 строк | вызовов в `src` — 0; единственный вызов — `tests/GmcSmeta.Pilot.E2E/PilotBatchWriteEvidence.cs:51` | 1 тестовый файл |
| `SqlServerActs.CreateSchema31Test`, `ToggleSignedSchema31Test` | `src/GmcSmeta.Core/Db/SqlServerActs.cs:227,1171` | в `src` только определения | по 1 тестовому файлу |

Отдельно: `GrandSmetaXmlParser` (`src/GmcSmeta.Core/Domain/GrandSmetaXmlParser.cs`, 346 строк) — из продукта не вызывается, один тест; по `docs/README.md` это GRAND-KS-01 «в работе», то есть не подключён, а не забыт.

Вывод по `CostSummaryPane`: это не дубль, который надо объединять, а недостижимая ветка. Решение о выводе в архив — за владельцем (у правила «не удалять исходники отключённых модулей» оно не указано, вкладка «Сводная» работает через панели КП).

### 3.3. Код продукта, который используется только тестами

Эти типы лежат в продуктовых сборках Core/App, но в продукте не вызываются. Кандидаты на перенос в тестовую сборку.

| Тип | Файл | Строк | Тестовых файлов |
|---|---|---|---|
| `BackupPilotPackage` | `src/GmcSmeta.Core/Db/BackupPilotPackage.cs` | 281 | 2 |
| `RemoteSqlProfileStore`, `RemoteSqlProbe` (второй — 0 ссылок вообще) | `src/GmcSmeta.Core/Db/RemoteSqlProfiles.cs` | 204 | 1 |
| `CostSummaryPresentation` | `src/GmcSmeta.Core/Db/CostSummaryPresentation.cs` | 172 | 4 |
| `SqlWriteProtocolFixtureInstaller` | `src/GmcSmeta.Core/Db/SqlWriteProtocolFixtureInstaller.cs` | 169 | 9 |
| `SqlRuntimeOptionalAdapterStatus` | `src/GmcSmeta.Core/Db/SqlRuntimeOptionalAdapterStatus.cs` | 148 | 2 |
| `AppConfig` | `src/GmcSmeta.Core/AppConfig.cs` | 127 | 5 |
| `DocxTemplateParity` | `src/GmcSmeta.App/DocxTemplateParity.cs` | 113 | 2 |
| `SqlWriteProtocolFreeze` | `src/GmcSmeta.Core/Db/SqlWriteProtocolFreeze.cs` | 74 | 7 |
| `SqlWriteFeedCheckpointCodec` | `src/GmcSmeta.Core/Db/SqlWriteFeedCheckpointCodec.cs` | 70 | 2 |
| `GridSelectionDelta`, `GridProjectionSlotExtensions` | `src/GmcSmeta.App/` | 50 | 1 + 1 |
| `MigrationValueHash`, `SmrModeSwitchPolicy`, `PeopleAccessWindows` | Core/Domain, App | 91 | 1–2 |

Итого около 1,5 тыс. строк. `SqlWriteProtocolFixtureInstaller` — это установщик тестовых фикстур внутри продуктовой сборки; он попадает в выпуск только ради `InternalsVisibleTo`.

Ещё около 20 закрытых членов «объявлены, но в своём файле не используются» (~210 строк) требуют ручной проверки: часть подключается из XAML или через `+=`. Подтверждённые перечислены в Приложении А.

### 3.4. Мелочи

- Неиспользуемые ресурсы XAML (15 из 567 ключей): `KsTileTemplate` (`ActsEditorView.xaml:76`), `LayoutToolbarGlyphSize`, `LayoutMenuGlyphSize`, `LayoutHelpDocumentPadding`, `LayoutHelpParagraphGap` (`Theme/LayoutMetrics.xaml`), `MenuSeparator` (`Theme/MenuStyles.xaml:162`), `AccentHover`, `AccentSoft`, `CardSurface`, `TableSystemSurface`, `TableSubSystemSurface` (`Theme/PaletteAndScrollStyles.xaml`), `ShipmentQuantityCell` (`Theme/ReportTableStyles.xaml:211`), `IconLabelClip`, `IconLabelWrench` (`Theme/ToolbarIcons.xaml`), `UiHelpBodySize` (`Theme/TypographyMetrics.xaml`).
- 35 из 987 `x:Name` не читаются ни одним `.cs` (в App-окнах и словарях) — не ошибка, но лишние поля и лишние имена.
- Поля, в которые только пишут (47 кандидатов; подтверждены вручную не все): `ActsEditorView.xaml.cs:49 _numManual`, `StagesDialog.xaml.cs:23 _fullTitle`, `MainWindow.xaml.cs:678 SaveObjectProperties` (не вызывается).

### 3.5. Логические дубли: не строки, а механизмы

Повторов текста почти нет, но одни и те же механизмы написаны несколько раз с небольшими расхождениями. Именно здесь правка в одной копии не попадает в другие.

| Механизм | Копий | Где |
|---|---|---|
| Опрос журнала изменений каждые 10 с | 7 таймеров, 9 реализаций | `ActsEditorView.ScopedFeed.cs:23-31`, `AllContractActsWindow.ScopedFeed.cs:61-70`, `ContractActsWorkspace.OwnedKs2.cs:40-54`, `DirectorView.xaml.cs:92-99`, `ProcurementPane.Loading.cs:35-44`, `ShipmentsPane.Loading.cs:48-55`, `EstimateView.ScopedFeed.cs:27-31` (один таймер обслуживает оценку, `EstimateView.ScopedSummaryFeed.cs:404-457`, `EstimateView.ScopedMaterialsFeed.cs:305-365`, `EstimateView.CostTotals.cs:393`) |
| Конвейер экспорта «имя → диалог → подготовка → подтверждение → публикация → открыть» | 5 (+1 синхронный) | `ContractDocumentSave.cs:74-125`, `ActsEditorView.Export.cs:183-330`, `ContractActsWorkspace.Export.cs:101-160`, `KsGroupReportWindow.xaml.cs:491-553`, `ProcurementPane.Exports.cs:215-240`, `XlsxExport.cs` |
| Очистка имени файла | 5 | `XlsxExport.cs:86-92`, `ContractDocumentSave.cs:63-64`, `ActsEditorView.Export.cs:97-102`, `ContractActsWorkspace.Export.cs:104,107`, `KsGroupReportWindow.xaml.cs:503,509` |
| «Ревизионный забор» (revision до/после чтения) | ≥11 | `ActsEditorView.Loading.cs:146-189`, `ShipmentsPane.Loading.cs:170-209`, `ProcurementPane.Loading.cs:623-641`, `MainWindow.Navigation.cs:432-441,579-584`, `WorkspaceReferenceWindows.cs:248-266,677-695` и др. |
| Очередь записи вкладки (lock → compare-and-save → undo → readback → проекция) | 2 | `EstimateView.CostTabQueue.cs:98-381` ↔ `EstimateView.CostSummary.Queue.cs:104-315` |
| Одиночная legacy-мутация (счётчик, guard, lock, запись, конфликт, таймер) | 6 | `EstimateView.MutationQueue.cs:14-89`, `Header.cs:201-263,688-748`, `Cells.cs:393-427,494-539`, `Groups.cs:178-238`; с расхождением: после успеха `SaveHeaderMutationAsync` ставит `_serverConflict = true`, остальные — нет |
| Предикат «шаг истории всё ещё наш» | ~13 | `EstimateView.ScopedDiscount.cs:572-693`, `ScopedCells.cs:725-748`, `Materials.Undo.cs:78`, `ScopedRateTransfer.cs:82`, `SpecificationUpdate.cs:252` и др. |
| Диалог «неподтверждённый ввод» + цикл слива очереди | 2 | `ActsEditorView.QuantityQueue.cs:16-31,250-372`, `ProcurementPane.CellQueue.cs:12,133-368` |
| `ServerRevision()` с разным поведением | 4 | `ActsEditorView.xaml.cs:364`, `CostSummaryPane.xaml.cs:258`, `ShipmentsPane.xaml.cs:215`, `StagesDialog.xaml.cs:962` |

Строчные повторы внутри файлов: `SqlWriteProtocolAdmission.cs:169-201` (повторяющиеся проверки допуска), `SqlServerExcelExistingUpdate.Undo.cs:215` ↔ `SqlServerExcelExistingUpdate.cs:610` (26 строк), `SqlServerKsExplicitGroups.cs:151-190`, `SqlServerPaste.cs:65,339,708`, `SqlServerShipments.cs:823-825,961-963,1072-1074`.

### 3.6. Двойные маршруты S-01 (ожидаемо)

| Семейство | Файлов | Строк |
|---|---|---|
| Старый маршрут `SqlServer*.cs` (глобальный `meta.rev`) | 157 | 50 388 |
| Новый scoped-маршрут `Sql*.cs` | 177 | 45 922 |
| Прочее в `Core/Db` | 46 | 6 914 |

Упоминаний `meta.rev`: App — 162, Core — 132. В App: `EstimateView*` — 104 файла, из них «Scoped» 20 (6,0 тыс. строк); `ActsEditorView*` — 17 / 2 (1,5 тыс.); `ProcurementPane*` — 15 / 1 (1,0 тыс.); `MainWindow*` — 41 / 1.

Это не «лишний код», а цена перехода; старый маршрут правилами предписано сохранять до безопасного переключения. Аудит фиксирует объём и два места, где старый маршрут ещё вредит: синхронный SQL на UI-потоке (п. 5.2) и двойное чтение документа при сверке (п. 5.1).

### 3.7. Отключённые модули (решение владельца 01.12.2026)

Исходники сохраняются; объём приведён для понимания доли «спящего» кода: ПТО — App 3 070 + Core 1 243; паспорта вентиляции — App 1 377 + Core 648; склад металла — App 2 406 + Core 1 813. Итого ~10,6 тыс. строк (4,6% продукта), плюс ~690 строк их тестов.

### 3.8. Устаревшее

Предупреждения сборки в `src/` — 58:

| Что | Где | Сколько |
|---|---|---|
| Устаревшие неявные преобразования PDFsharp 6 `XUnit` (CS0618) | `KpPdfForms.cs:296-297`, `KsPdfForms.cs:297-298`, `LettersPdf.cs:145-148`, `ProcurementPdfExport.cs:162-164`, `ShipmentPdfForms.cs:33-34` | 12 |
| Вызов без `await` (CS4014) | `LetterEditorWindow.xaml.cs:572`, `MainWindow.xaml.cs:243`, `PassportsWindow.Operations.cs:238` | 3 |
| Возможное `NullReferenceException` (CS8601/8602/8603/8604) | App (в основном `EstimateView.Materials.cs`, `ActsEditorView.ScopedWrites.cs`), Core, Cli | 35 |
| Прочие допуски NULL в сигнатурах (CS8622/8620/8629) | `EstimateView.CostTotals.cs:89`, `EstimateView.MaterialsPanel.cs:44`, `GridSelectionScope.cs:221`, Core | 4 |
| Непреднамеренное сравнение ссылок (CS0252) | `EstimateView.Header.cs:578-579` | 2 |
| Неиспользуемая локальная функция `Scale` (CS8321) | `SqlServerEditorOps.cs:61` | 1 |
| Метод скрывает член базового класса (CS0108) | `PeopleWindow.xaml.cs:584` | 1 |
| Лишняя ссылка на пакет (NU1510) | `src/GmcSmeta.Core/GmcSmeta.Core.csproj` — `System.Text.Encoding.CodePages` | 4 |

Прочее устаревшее:

- **SQL прямо в UI-слое** — 14 конструкций `new SqlCommand(` в 8 файлах App: `ActsEditorView.ExtraMenu.cs:24`, `ActsEditorView.Loading.cs:309`, `ActsEditorView.MoreCommands.cs:59`, `LetterEditorWindow.xaml.cs:229,260`, `MainWindow.ContractExport.cs:46,71`, `MainWindow.ExcelImport.cs:171`, `PtoSqlSource.cs` (5), `RateTransferDialog.xaml.cs:111`.
- `async void` — 293 в `src`, из них 43 не являются обработчиками событий (`MainWindow.Deletion.cs:63,123`, `MainWindow.Navigation.cs:282,382,604`, `MainWindow.ObjectCards.cs:88`, `MainWindow.SqlServer.cs:252,481,643`, `AttachmentWindow.cs:620,911`, `StagesDialog.xaml.cs:625-822` и др.): исключение после `await` нельзя поймать вызывающему.
- `_ = Что-тоAsync(` — 91 место; у части нет `catch` (например, `EstimateView.ScopedCells.cs:149`).
- Сообщение «…пока редактируются только в GmcSmetaPilot_*» и разбор строки подключения при каждом входе в ячейку — `EstimateView.Cells.cs:122-128` (правило пилота уже зашито в `RequirePilotDatabase`).
- Статический тестовый хук в основном пути перезагрузки — `EstimateView.DelayedReadCheck.cs:10`, `EstimateView.xaml.cs:1424-1426`.
- Комментарии, которые больше не соответствуют коду: `XlsxExport.cs:9-10` («Все выгрузки окна идут через него» — ложно, см. 3.5), `MainWindow.SqlServer.cs:12,34-35` («Until the SQL Server integration suite is ready…», «пока только команды, перенесённые на SQL Server»).
- Два механизма диалогов в одном методе: `StyledMessageBox` применён дважды на приложение (`ActsEditorView.xaml.cs:1619`, `ActsEditorView.CreateAct.cs:154`) при 44 «сырых» `MessageBox.Show(…YesNo…)` рядом.
- `[Obsolete]` — 4 в `Core/Db`.

### 3.9. Размеры файлов (правило владельца 26.11.2026)

| Диапазон, строк | `.cs` файлов | Доля строк | По правилу |
|---|---|---|---|
| до 500 | 894 | 62% | цель |
| 501–1000 | 74 | 22% | допустимо |
| 1001–1500 | 17 | 9% | проверить ответственность |
| 1501–2000 | 3 | 2% | кандидат на выделение |
| 2001–4000 | 5 | 5% | приоритетный рефакторинг |
| >4000 | 0 | — | — |

Приоритетные пять: `EstimateView.Materials.cs` 2 789, `EstimateView.CostSummary.cs` 2 431, `ActsEditorView.xaml.cs` 2 230, `MainWindow.xaml.cs` 2 180, `EstimateView.xaml.cs` 2 042. Правило в целом выполняется: 93% продукта — файлы до 1500 строк. XAML — все 55 файлов до 1000 строк.

## 4. Тесты: 37% проверяют текст исходников

| Показатель | 09.12.2026 ([TEST_SUITE_AUDIT_20261209](TEST_SUITE_AUDIT_20261209.md)) | 20.12.2026 |
|---|---|---|
| Файлы `*SourceTests.cs` | 159 | **264** (32 662 строки, 1 203 тестовых метода) |
| Файлы, читающие файлы `src/` как текст | — | 385 |
| Сумма (пересечение учтено) | — | **460 файлов (43%), 71 351 строка (37% тестов)** |

Такой тест ищет подстроку в `.cs`/`.xaml` (например, `File.ReadAllText(... "src", project, file)` в `CostSummaryCommandScopeSourceTests.cs`). Следствия:

1. Реальную поломку логики он не видит; переименование переменной — «ломает».
2. Любое удаление мёртвого кода требует правки десятков тестов: `CostSummaryPane` держат 24 тестовых файла, `StagesDialog` — 16, `Ks3ReportWindow` — 8.
3. За 11 дней число таких файлов выросло на 66% — быстрее, чем продукт.

Часть файлов смешанные (поведенческие тесты + проверки текста в одном классе), поэтому 71 тысяча — объём файлов, а не только текстовых проверок. Предложенные пакеты TEST-AUDIT-01…06 остаются актуальными; этот аудит добавляет к ним актуальные числа и связь с п. 3.2: **сначала классификация тестов, потом удаление недостижимых подсистем.**

## 5. Быстродействие

Оценки числа запросов и времени — по чтению кода, не замеры; помечены «оценка».

### 5.1. Запись ячейки и сверка — главный резерв

| # | Приоритет | Что происходит | Где | Что делать |
|---|---|---|---|---|
| П-1 | P1 | После **каждой** подтверждённой записи — полный readback: весь документ, все Originals и scoped-ячейки по всем позициям. Чанк проекции — 51 строка, для ~2800 строк — ~55 запросов + группы чанков; всего оценка 80–110 round trip. Разреженный путь отключается явно (`InvalidateSparseReadback()`). Правка в «Материалах»/«Сводной» делает то же для скрытой сметы. | `EstimateView.ScopedDiscount.cs:124-145,215-225,1050`; `EstimateView.ScopedCells.cs:148,389-452`; `Core/Db/SqlPositionFeedBootstrap.cs:11-12` | Сверять только `(id, field)` из receipt; остальное наследовать по `IsCompletedContinuationOf(cursor)` |
| П-2 | P1 | Выход Tab/Enter из **неизменённой** числовой ячейки (цена, кол-во, закуп, работа) — SQL-транзакция, receipt и полный readback (П-1). Для текстовых полей ранний выход есть (`PreserveUntouched`), для чисел — нет. | `EstimateView.Cells.cs:257-337` (текст — `:276-281`) | Ранний выход при совпадении ввода с показанным значением |
| П-3 | P1 | Esc в ячейке — в S-01 немедленный полный readback; в legacy — сброс ревизии и полное чтение при возврате на вкладку. | `EstimateView.Cells.cs:141-143,175-179`; `EstimateView.xaml.cs:1226-1228,1476-1484` | Откатывать временное значение биндинга локально, без SQL |
| П-4 | P1 | Каждый legacy-readback читает документ дважды: `LoadSqlAsync`/`ReadSparseSqlAsync` и безусловно `ReadCellWriteBaseline` — полный Undo-снимок с 13 JSON-подзапросами. | `EstimateView.xaml.cs:1287-1319`; `EstimateView.CostTabQueue.cs:210-228`; `Core/Db/SqlServerDatabase.CellConcurrency.cs:15-54` | Лёгкий контекстный базлайн вместо снимка всех таблиц |
| П-5 | P1 | После каждой публикации в простое заново читается полный снимок «Материалов» и панель уходит в скрытую вёрстку (`Visibility = Hidden`): после любой записи `_materialsRevision != _serverRevision`. Введено MAT-READ-20261220 (20.12). | `EstimateView.Materials.Prewarm.cs:9,14-37,47-51`; `EstimateView.xaml.cs:1644` | Прогрев один раз на поколение курсора либо после простоя; замерить |
| П-6 | P2 | Чужая запись между `before`/`after` даёт паузу 100/250 мс и повтор полного (двойного) чтения до трёх раз; отказ публикации ретраится раз в секунду целиком. | `EstimateView.xaml.cs:1264-1347`; `EstimateRefreshScheduler.cs:48` | Перечитывать ревизию и повторять лишь при стабильной |
| П-7 | P2 | Каждый readback выбрасывает индекс поиска; `Match` по всем строкам идёт синхронно на UI, минуя фоновый путь PERF-040. При временном сорте — ещё сортировка с культурным сравнением. | `EstimateView.xaml.cs:311,1050-1052`; `EstimateView.SearchIndex.cs:44-48`; `EstimateViewProjection.cs:162,233-270` | Готовить матч и сортировку на worker |
| П-8 | P2 | С включёнными «Этапами» каждый readback создаёт ~2800 новых `EditableEstimateRow`; индексы и `ItemsSource` пересобираются Reset-ом. Без «Этапов» — замена до 32 строк без Reset (хорошо). | `EstimateView.xaml.cs:323-329`; `EstimateRowViewIndex.cs:256-275`; хорошо: `EstimateGridRowUpdates.cs:54-95` | Переиспользовать строки и в этом режиме |
| П-9 | P2 | `SqlWriteExecutor.Prepare` для групповой цены (до 10 001 позиции) и вставки до 5000 чисел — на UI-потоке; соседние пакеты уже унесены в `Task.Run`. Оценка. | `EstimateView.ScopedCells.cs:836-853`; `EstimateView.Work.cs:168-175` | Пакеты больше одной позиции — в `Task.Run` |
| П-10 | P3 | Контекстное меню до ~25 раз за открытие строит словарь всех позиций; `_rows.Contains` даёт O(m·n). | `EstimateView.TemporaryView.cs:88,92-93,481,506,525`; `ScopedCells.cs:672` | Считать один раз, хэш-сет |

### 5.2. UI-поток

| # | Приоритет | Что происходит | Где | Что делать |
|---|---|---|---|---|
| У-1 | P1 | Старый маршрут главного окна: `CaptureObjectMutation` синхронно читает **всю** таблицу объектов ради одной строки и две ревизии; вызывается из 12 мест, каждое добавляет ещё 2–3 `Revision(...)`. «Свойства документа» — оценка ~13 запросов до диалога; «Новый документ» — ~10, затем синхронный `CopyContract` (копия всей сметы на UI-потоке). Записи `UpdateObject`, `UpdateContract`, `SetObjectArchived` тоже синхронны. | `MainWindow.xaml.cs:757-776` (вызовы `:796,835,900,1286`), `MainWindow.SqlServer.cs:122,176,224,247,844,913,966`, `MainWindow.Deletion.cs:66,134` | В scoped-режиме (`ScopedShellNonce`) уже уходит в `RunOwned…Async`; для legacy — читать один объект и готовить диалог одним фоновым снимком. Уходит вместе с выводом legacy |
| У-2 | P1 | Синхронный Excel-экспорт целиком на UI-потоке: книга, `AdjustToContents`, запись файла. Живые вызовы: legacy-ветка экспорта сметы (в scoped-ветке экспорт уже идёт через асинхронный `ContractDocumentSave.XlsxAsync`) и `ProcurementRequestDialog`; ещё три вызова — в недостижимом `CostSummaryPane`. Смета в 3–5 тыс. строк — секунды замороженного окна. | `XlsxExport.cs:15-84`; вызовы `MainWindow.SqlServer.cs:335-341` (sync) рядом с `:307-331` (async), `ProcurementRequestDialog.cs:334`; готовое `ContractDocumentSave.XlsxAsync` — `ContractDocumentSave.cs:21-42` | Перевести `XlsxExport.Save/SaveWorkbook/SaveCreatedWorkbook` на `XlsxAsync` |
| У-3 | P2 | «Сводка по объектам»: каждый возврат на главную очищает грид и плитки, делает SQL и привязывает заново, даже когда `ReadIfChanged` вернул кэш; прокрутка теряется. | `DirectorView.xaml.cs:87-89,226-231,300,391-395` | Показывать кэш сразу, проверять в фоне (как `MainWindow.OpenEstimate`) |
| У-4 | P3 | `LogError` синхронно пишет стек на Dispatcher в каждом `catch`; каждое `_navigationSettings.Load()` перечитывает файл, `RememberNavigationMode` делает `WriteThrough` + `Flush(true)` + `File.Replace`. | `MainWindow.xaml.cs:2164-2177,316-327`; `Core/SettingsStore.cs:125-153` | Кэш настроек, лог через фоновую очередь |
| У-5 | P3 | Фильтр на каждый символ в КС (`HashSet` по всем строкам + `CollectionView.Filter`), хотя `GridSearchDebounce` используется в 10 местах. | `ActsEditorView.xaml.cs:677-683,637-656` | Подключить дебаунс |
| У-6 | P3 | Sync-over-async на воркере (UI не блокирует, но держит поток пула): `SqlServerDatabase.OpenAsync(...).GetAwaiter().GetResult()` внутри `Task.Run`. | `ActsEditorView.Loading.cs:153,314`, `ActsEditorView.xaml.cs:317`, `AllContractActsWindow.xaml.cs:289`, `CostSummaryPane.xaml.cs:365-366`, `ProcurementPane.Loading.cs:626`, `MainWindow.xaml.cs:155`, `EstimateView.ScopedDiscount.cs:144-145` | Синхронный ридер либо async-лямбда |

Проверено и чисто: SQL и файлы в `EstimateView*` — внутри `Task.Run`/async; шторма перезагрузок нет (поколение `_reloadGate` + отмена + коалесценция — `EstimateView.xaml.cs:1174-1205`); таймеры останавливаются на `Unloaded`; `ShowObject` — с поколением, отменой и кэшем; дерево навигации переиспользует узлы; LRU-кэш смет ограничен; запуск — sync-over-async только до `Application.Run`, раннее чтение идёт на воркере; глобальный обработчик ошибок есть (`ApplicationErrorJournal.cs:19-21`).

### 5.3. Опрос, задержки, fire-and-forget

| # | Приоритет | Что происходит | Где | Что делать |
|---|---|---|---|---|
| О-1 | P2 | Семь `DispatcherTimer` с `Interval = 10 с` (по одному в КС, общей КС, рабочей области КС, «Сводке по объектам», смете, закупках, отгрузках); в `EstimateView` один таймер обслуживает три вкладки. Каждый tick видимой вкладки открывает Snapshot-транзакцию (оценка ~6 round trip без данных). Опрос guard'ится (активное окно, видимая вкладка, нет редактора — `EstimateView.ScopedFeed.cs:124-140`), но реализаций девять и интервал фиксированный. | см. 3.5, строка «Опрос» | Один `ScopedFeedPoller` (таймер, условия, отмена, один checkpoint на nonce) с рассылкой «изменилось»; backoff при простое |
| О-2 | P2 | Цикл слива очереди: пока открыт редактор ячейки, просыпается каждые 180 мс неопределённо долго; сверка задерживается и после закрытия. Ожидание планирования — `Task.Delay(60)`. Строка `:305` недостижима. | `ActsEditorView.QuantityQueue.cs:177,257,262,305,309`; `ProcurementPane.CellQueue.cs:234,242` | `TaskCompletionSource` от `CellEditEnding/CommitEdit/CancelEdit`; `Dispatcher.Yield(ApplicationIdle)` |
| О-3 | P3 | Проверка кэша смет опрашивает флаги каждые 50 мс до 15 с. | `MainWindow.xaml.cs:1852-1873` | Ждать Task «записи завершены» с `WaitAsync` |
| О-4 | P3 | `await Task.Delay(150, token)` при загрузке закупок; `Thread.Sleep(Random)` в `SqlServerPto.cs:327` — тестовая симуляция в продуктовом коде отключённого модуля. | `ProcurementPane.Loading.cs:607`; `Core/Db/SqlServerPto.cs:327` | Проверить причину; симуляцию — в тесты |
| О-5 | P2 | 43 `async void`, не являющихся обработчиками; код после `await` вне `try` (например, `MainWindow.ObjectCards.cs:222-285`, `MainWindow.Navigation.cs:321-377`): исключение диспетчера только журналируется и завершает процесс; `ReloadNavigationAfterWriteAsync` пишет ошибку только в лог — список после записи молча остаётся старым. Оценка. | см. 3.8 | `async Task` + один `GuardAsync` (лог и статус) |
| О-6 | P2 | `_ = CollectScopedCellReceiptsAsync(burst, queue)` без `catch` (только `try/finally`): исключение вне внутренних `try` потеряется, оставшиеся элементы burst без outcome. Риск низкий (сейчас `Completion` не fault-ится). | `EstimateView.ScopedCells.cs:149,157-237` | Добавить `catch` |

По правилам владельца («никаких фиксированных пауз», «никаких лишних poll», «без fire-and-forget без наблюдения») кандидаты: О-1, О-2, О-5, О-6.

### 5.4. SQL-слой (Core/Db)

Измерено по `src/GmcSmeta.Core`: конструкций `new SqlCommand(` — 1 285 (больше всего в `SqlServerShipments.cs` 51, `SqlServerActs.cs` 47, `SqlServerStages.cs` 44, `SqlServerWorkspace.cs` 35); `IsolationLevel.Serializable` — 184; хинтов `UPDLOCK/HOLDLOCK/TABLOCK` — 597 (лидеры `SqlServerExcelExistingUpdate.cs` 24, `SqlServerProcurement.Movements.cs` 18, `SqlServerWorkspace.cs` 17, `SqlServerActs.cs` 16); `SELECT *` — 15, из них 12 в `SqlServerUndo.cs`; `LIKE '%…%'` — 12.

| # | Приоритет | Что происходит | Где | Что делать |
|---|---|---|---|---|
| Ш-1 | P1 | Проекция «ленты» позиций читается пакетами по `256 / число видов полей` строк — одна SQL-команда на пакет: при 5 видах это 51 строка, для ~2800 позиций — ~55 последовательных команд, плюс столько же в закупочной ленте. Так устроен каждый полный readback (П-1). | `SqlPositionFeedBootstrap.cs:9-19,263-275` (`MaxRefreshPositions = 256` — `SqlNoteWriteBaseline.cs:13`); `SqlProcurementFeedBootstrap.cs:38` | Пакет по бюджету байт, а не по числу строк; один набор `NextResult()` или табличный параметр |
| Ш-2 | P1 | Глобальный замок в режимах «только посмотреть». `LockRevision` — это `SELECT [value] FROM dbo.meta WITH (UPDLOCK,HOLDLOCK) WHERE [key]=N'rev'`: одна строка на всю базу, 102 вызова. Read-only предпросмотры берут его в SERIALIZABLE-транзакции на всё время чтения позиций и расчёта плана — все записи всех сотрудников ждут. Когда новый протокол включён (`footprint ≠ 0`), замок обходится, поэтому проблема — legacy-режим. | `SqlWriteClientAdmission.cs:45-48`; `SqlServerSpecUpdate.cs:39-46`; `SqlServerWorkspace.ContractTransfer.cs:132-142`; `SqlServerSmrMode.cs:29-35` (достижимо только через недостижимый `CostSummaryPane`) | Предпросмотрам — чтение ревизии «до/после» (как `SqlServerStages.cs:903-917`) либо SNAPSHOT через уже существующий `TryBeginSnapshotReadAsync` (`SqlServerDatabase.SnapshotRead.cs:11-22`) |
| Ш-3 | P1 | Построчные массовые операции старого маршрута — в одной SERIALIZABLE-транзакции под тем же замком: «Очистить этап», «Весь остаток → этап» — оценка ~6 round trip на строку этапа (2800 строк ≈ 17 000); перенос расценок — 2–3 на строку плюс два полных Undo-снимка; восстановление из корзины и Undo — INSERT на строку. Оценки по коду. | `SqlServerStages.cs:956-962,1169-1220,1317-1365`; `SqlServerRateTransfer.cs:161-230`; `SqlServerUndo.cs:290,403,569-589`; `SqlServerTrashRestore.cs:469,923-947` | TVP/#temp + set-based UPDATE/INSERT/DELETE, один guard-запрос; образцы уже есть — `SqlServerPositions.cs:90-130`, `SqlServerStages.cs:1280-1315` |
| Ш-4 | P1 | Undo одной ячейки (`ApplyLocal`) делает два полных снимка по 10 таблиц; строки 506–510 читают все черновые ведомости базы (`SELECT id FROM dbo.shipments WHERE fixed=0`) и ищут через `List.Contains`. | `SqlServerUndo.cs:290,403,506-510` | Multi-row VALUES/TVP; для выборочного Undo — только изменённые строки (`ReadIsolatedCellReceiptRow` уже есть); ведомости фильтровать по id снимка |
| Ш-5 | P2 | В актах и этапах при наличии baseline документ читается дважды на запись (нет ярлыка `FreshImage`); в этапах то же через `DocumentWriteReceipt`. | `SqlServerActs.cs:894,904` (сравнить `SqlServerDatabase.cs:281`); `SqlServerStages.cs:203,936,965` | `FreshImage` в акты и этапы, projection-receipt для этапов |
| Ш-6 | P2 | Правка одной ячейки этапа перечитывает всё распределение и пересинхронизирует поля всех строк остатка. | `SqlServerStages.cs:290,382-428,1156-1218` | Синхронизировать только пару «источник → остаток» изменённой строки |
| Ш-7 | P2 | Одна запись scoped-маршрута — оценка 18–20 round trip: после каждого COMMIT лишний `Clear(conn)`; на каждую запись выполняется допуск протокола — `HASHBYTES` по определениям триггеров всех бизнес-таблиц, три скана `sys.*`, манифест 58 адаптеров; два отдельных `COUNT(*)` по `gmc_write_adapters`. | `SqlWriteExecutor.cs:382-383`; `SqlWriteProtocolAdmission.cs:142-143,267-338,403-443`; `SqlActQuantityCommand.cs:1355-1381` | Манифест проверять раз на запуск/соединение с привязкой к epoch (оценка, требует проверки); kinds передавать в preparation batch |
| Ш-8 | P2 | Построчный DML в остальных массовых операциях старого маршрута: свёртка м², замена строк (4–10 round trip на строку при лимите 5000), себестоимость; window-функция ранжирует весь `dbo.positions` всех договоров ради каталога одного. | `SqlServerDatabase.AreaCollapse.cs:123-143`; `SqlServerPaste.cs:261-264,375-380,438-558`; `SqlServerCostOperations.cs:198-243,281-293,386-395`; `SqlServerCostOperations.Batch.cs:149-231`; `SqlServerCostSummary.cs:299-317`; `SqlServerEditorOps.cs:156-218`; `SqlServerActs.cs:806-812` | Единый помощник «TVP/#temp → set-based DML» |
| Ш-9 | P2 | `CommandTimeout` задан в 82 из 1 285 команд; у `LockRevision` нет ни `LOCK_TIMEOUT`, ни отмены — при чужой долгой транзакции правка висит до 30 с (в scoped — 30 с плюс applock 15 с). | `SqlWriteClientAdmission.cs:73-80`; `SqlWriteScopeLocks.cs:55` | Явный таймаут и токен на всех пользовательских записях |
| Ш-10 | P2 | Повторные служебные чтения: `SqlServerAgreements.Enabled` — 31 вызов, по несколько раз за операцию; `SqlServerDatabase.Open` — 257 вызовов, каждый с проверкой схемы; вся таблица `dbo.suppliers WITH (UPDLOCK,HOLDLOCK)` ради регистронезависимого совпадения имени. | `SqlServerAgreements.cs:21-28`; `SqlServerDatabase.cs:75-87`; `SqlServerProcurement.cs:1067-1070` | Кэш флагов схемы на соединение/запуск; сравнение в SQL с CI-коллацией |
| Ш-11 | P2 | Механика записи размножена. Bump ревизии — 4 реализации с тремя форматами значения (следствие: `SqlServerExcelExistingUpdate.cs:499,512-515` перечитывает `meta.rev`, чтобы узнать применённую ревизию). 102 рукописных `INSERT dbo.change_log` (71 `Environment.UserName` против 62 `ChangeLog.CurrentUser`; 209 «голых» `ExecuteNonQuery()` против 154 `SqlDmlCount.Execute`). Допуск адаптера — около 16 копий с разным текстом. Три копии одной бизнес-проверки в `SqlServerKsExplicitGroups.cs`. В `CellWriteBaseline.cs` тройная проверка «name+unit+catalog_item_id» скопирована 7 раз, на правку закупа строятся 4 полных словаря. Два параллельных bulk-insert в `SqlServerPaste.cs`. | `SqlServerPositions.cs:168-178`; `SqlServerWorkspace.cs:1396-1404`; `SqlServerPeopleAccess.cs:79-86`; `SqlServerDatabase.cs:297-305,835-843`; `SqlServerKsExplicitGroups.cs:33-56,145-198`; `CellWriteBaseline.cs:82-83,352-469`; `SqlServerPaste.cs:98-189` ↔ `:748-809` | Один `BumpRevision`, один `SqlAudit.Append`, `AppendAdapterAdmission(cmd, kind)`, один bulk-insert |
| Ш-12 | P2 | Переусложнение. Новый вид команды требует правок во многих местах (`SqlWriteExecutor.cs:65-91,118-283` — около 70 веток `if (adapter is …)`; `SqlWriteProtocolAdmission.cs:159-225,302-323`; `ContractCellSaveQueue.cs:145-147`; `SqlWriteBurstPolicy.cs:100`). SQL собирается `.Replace`-ом по тексту (`SqlPlainPositionRead.cs` — более 60 вызовов, буквальные копии предикатов; при расхождении замена молча ничего не меняет). Комбинаторика флагов: метод на 430 строк с 8 режимными флагами (`SqlPurchasePriceWriteSql.cs:35-39`), 15 параметров и 8 флагов (`SqlActQuantityCommand.cs:608-612`). | как в колонке | Адаптер сам объявляет kind/nonce и применяет себя через интерфейс; именные фрагменты SQL с контролем «замена выполнена»; объект-команда на маршрут |

Проверено и чисто (SQL): чтение сметы `EstimateReader.LoadSqlAsync` идёт одним батчем с явными колонками, `ReadSparseSqlAsync` читает только изменённые строки; в новом маршруте пакетирование есть (не более 768 параметров, чанки 200/512/256/64); импорт Excel — `SqlBulkCopy` и set-based DML; курсоров в SQL нет; файлового I/O внутри транзакций нет; `OrderedWriteGate.Ticket` и `ContractCellSaveQueue` — корректные машины состояний. Между старым и новым маршрутом скопированного бизнес-алгоритма не найдено: `SqlAct*Command` переиспользует `SqlServerActs.*Core`.

## 6. Инфраструктура и репозиторий

| Что | Факт | Почему важно |
|---|---|---|
| CI на push | `.github/workflows/csharp-build.yml` — только `workflow_dispatch`; `csharp-release.yml` — push по изменению `RELEASE_VERSION`; `s01-strict-test.yml` — вручную | При 5 939 коммитах за последние 7 дней (~850 в сутки, все сразу в `main`) сборка и тесты никак не проверяются автоматически; сломанная сборка обнаруживается только следующим агентом |
| Доказательства в git | `docs/evidence` — 127 файлов, 60,5 МБ: `BUG-F61-lab-results.zip` 53,5 МБ, `manifest.json` 7,0 МБ | Каждый клон тянет 60 МБ; удалить из истории можно только переписыванием — отдельное решение |
| Документация | 461 файл, 72,5 МБ; крупнейшие `S1_REMAINING_STEPS_20261214.md` 2 967 строк (2,5 МБ), `MASTER_TODO.md` 2 185 (685 КБ), `SQL_CONCURRENCY_TODO_20261213.md` 1 372 (719 КБ) | Три «рабочих» файла по 0,7–2,5 МБ читаются агентами регулярно — прямой расход токенов |
| Инструменты | `tools/` 233 файла; `local-qa` 82 файла / 10,6 тыс. строк, `f61-lab` 60 / 4,1 тыс., `launcher` 26 / 3,4 тыс. | Не аудировались по содержанию; по объёму — второй после тестов резерв |
| Конфигурация сборки | Нет `Directory.Build.props`/`Directory.Packages.props`/`.editorconfig`; `ImplicitUsings`/`Nullable` повторены в каждом csproj; `TreatWarningsAsErrors` не включён нигде в продукте | 73 предупреждения живут годами; общие настройки — кандидат на один файл |

## 7. Порядок работ (предложение, не поручение)

Каждый пункт — после решения владельца; удаления — только после проверки ссылок и с правкой удерживающих тестов.

| # | Приоритет | Работа | Эффект | Риск / проверка |
|---|---|---|---|---|
| 1 | P1 | Решить судьбу недостижимых подсистем (3.2): `CostSummaryPane`/`CostSummaryWindow`, `Ks3ReportWindow`, `ActsWindow`; по `StagesDialog` — отдельно (это функция «Этапы») | −3,7 тыс. строк продукта, −50 тестовых файлов | Ссылки уже проверены (0 в `src`); сборка + поиск по `tests` |
| 2 | P1 | Перенести «тестовые» типы из Core/App в тестовую сборку (3.3) | −1,5 тыс. строк из выпуска | `InternalsVisibleTo` сохраняется |
| 3 | P1 | Адресный readback по receipt вместо полного (П-1), ранний выход для неизменённых чисел (П-2), Esc без SQL (П-3) | Оценка −80…−110 запросов на правку; это самый частый сценарий | Замер по [S1_SPEED_BUDGETS](S1_SPEED_BUDGETS_20261213.md), два клиента |
| 4 | P1 | Синхронный Excel-экспорт → `XlsxAsync` (У-2) | Окно не замораживается на больших сметах | Адресная проверка экспорта |
| 5 | P2 | Допуск протокола — не на каждую запись (Ш-7); пакет «ленты» по бюджету байт, а не по 51 строке (Ш-1) | Оценка −15 round trip на запись и −40–50 на полный readback | Требует проверки гарантий допуска; замер по бюджетам S-1 |
| 6 | P2 | TEST-AUDIT-01: машинная классификация тестов (Behavior / Architecture / SourceText), замена текстовых проверок поведенческими там, где есть API | Разблокирует пп. 1–2 и любые будущие удаления; замедляет рост `tests/` | Не ослаблять архитектурные запреты (см. TEST_SUITE_AUDIT) |
| 7 | P2 | Один опрашиватель (О-1), один конвейер экспорта и один санитайзер, один `WriteQueueDrainer` (3.5) | Правка общего механизма распространяется на все вкладки (контракт унификации) | Регрессия общего контракта по всем потребителям |
| 8 | P2 | Убрать `async void` вне обработчиков и добавить `catch` в fire-and-forget (О-5, О-6) | Меньше падений процесса, ошибки видны в статусе | Адресные проверки |
| 9 | P2 | Явные таймауты и отмена на пользовательских записях (Ш-9); `FreshImage` в акты и этапы (Ш-5) | Правка не висит 30 с при чужой транзакции; минус одно чтение документа на запись | Pilot-проверка двух клиентов |
| 10 | P3 | Предупреждения: PDFsharp `XUnit` → `XUnitPt`/`FromPoint`, CS4014, CS8321, CS0108, CS0252; неиспользуемые XAML-ресурсы и `x:Name` | 0 «устаревших» предупреждений; чистый лог сборки | Сборка |
| 11 | P3 | Решить по CI на push (хотя бы build + Core.Tests) и по 60 МБ доказательств (LFS/внешнее хранилище) | Сломанная сборка видна сразу; клон легче | Изменение workflows — по правилам только с согласования |

Построчные массовые операции старого маршрута (Ш-3, Ш-8) и глобальный замок в предпросмотрах (Ш-2) в план не включены: это legacy-код, который по правилам выводится после переключения S-01. Стоит делать, только если старый маршрут остаётся в работе надолго.

Не входит в этот план (идёт своей работой): вывод legacy-маршрута `SqlServer*` после переключения S-01, рефакторинг пяти файлов 2000+ строк по [ARCHITECTURE_SIZE_TODO](ARCHITECTURE_SIZE_TODO_20261126.md), отключённые модули.

## 8. Методика и ограничения

- Ревизия `9f616b7e4`, отдельный worktree; репозиторий не менялся. Скрипты разбора (поиск ссылок, клоны, размеры, статистика предупреждений) выполнялись вне репозитория.
- «Не используется» = одно вхождение идентификатора по всем `.cs` и `.xaml` в `src/`, `tests/`, `tools/`; для типов дополнительно проверен `git grep` по всем файлам. Рефлексия по имени строки не проверялась, кроме XAML-ключей (учтены `StaticResource`/`DynamicResource`/`FindResource` как токен).
- Клоны: скользящее окно 10/12 строк после нормализации; блоки, встречающиеся более 40 раз, отброшены как идиомы. Метод не видит дублей, где те же действия записаны разным кодом, — они найдены чтением (3.5).
- Не выполнялись: полный прогон тестов (правило «только при релизе»), покрытие, SQL- и WPF-замеры, живая проверка двух клиентов. Оценки числа запросов помечены.
- Покрытие чтением: `EstimateView*` — горячие пути полностью; `MainWindow*`, `ActsEditorView*`, `ProcurementPane*`, `ShipmentsPane*`, `CostSummaryPane*`, `DirectorView`, `StagesDialog`, `AttachmentWindow` — полностью или по горячим путям; `AllContractActsWindow*`, `ContractActsWorkspace*`, `KsGroupReportWindow`, `WorkspaceQueryWindows` — частично (около 45% зоны). SQL-слой: полностью — `ContractCellSaveQueue`, `OrderedWriteGate`, `SqlWriteExecutor`, `SqlWriteProtocolAdmission`, `SqlServerDatabase(.CellConcurrency)`, `SqlServerUndo`, `CellWriteBaseline`, `EstimateReader`, `SqlPlainPositionRead`, `SqlServerEditorOps`, `SqlServerCostOperations`, `SqlServerPaste`, `SqlServerStages.cs`; частично — `SqlActQuantityCommand`, `SqlServerActs`, `SqlServerRateTransfer`, `SqlServerShipments`, `SqlServerExcelExistingUpdate` и др.; `SqlScopedNoteOwner`, `SqlStageAllocationCommand`, `SqlActExtra/ChargeCommand`, `SqlTotalsArticleCommand` — только поиском, утверждений по ним нет. `tools/` и содержание 461 документа — по объёму, не по смыслу.

## Приложение А. Закрытые члены без ссылок

**Подтверждено вручную** (единственное вхождение имени во всём `src/` — объявление; ни XAML, ни `+=`):

| Член | Где | Строк |
|---|---|---|
| `UpdateExistingEstimateFromExcelAsync` | `MainWindow.ExcelExistingUpdate.cs:13` | 74 |
| `TransferRates` | `MainWindow.SqlServer.cs:837` | 59 |
| `SmrMode_Click` | `EstimateView.Work.cs:256` | 57 |
| `ExportGroup_Click` | `ActsEditorView.Export.cs:326` | 18 |
| `ShowPeople_Click`, `ShowOrders_Click` | `EstimateView.Header.cs:365,371` | по 5 |
| `RefreshNow_Click` | `EstimateView.xaml.cs:1736` | 5 |
| `CopyRows_Click` | `EstimateView.Clipboard.cs:139` | 2 |
| `InvokeInlineMenuAction` (internal) | `StagesDialog.xaml.cs:884` | 24 |
| `SaveObjectProperties` (internal) | `MainWindow.xaml.cs:678` | 7 |
| `ScopedDiscountRate` (internal), `ScopedHasPending` (internal) | `EstimateView.ScopedDiscount.cs:77`, `PeopleWindow.Scoped.cs:37` | 5 |
| `InstallOwnedSchema32ExcelCreateFixture` (internal) | `SqlWriteProtocolFixtureInstaller.cs:34` | 4 |

Итого около 265 строк. Остальные ~20 кандидатов скрипта (~210 строк) не подтверждены: обработчики `Clear…Search_Click` в `*SearchUi.cs`, `TotalsGrid_*` в `CostSummaryWindow.Totals.cs` и подобные подключаются из XAML или кода другой группы файлов — удалять только после точечной проверки.
