# Шаг 2 — старт/первое открытие: разбор по UI-потоку (анализ, без изменения кода)

Статус: **анализ выполнен; продуктовая правка не сделана — профиль не даёт ни одного продуктового горячего участка, который можно было бы безопасно убрать минимальным изменением.** Открытие остаётся открытым пунктом F61.

## Чем разбирал

`GlmTools\TraceSlices\` — небольшая консоль на `Microsoft.Diagnostics.Tracing.TraceEvent` 4.0.2 (пакет скачан в `.packages`). Читает готовые `.nettrace`, преобразует копию в `Results\GLM\_trace\*.glm.etlx` (рядом с оригиналами ничего не перезаписывается) и показывает выборки CPU **одного потока в одном временном окне**: `list`, `timeline`, `slice`, `callers`, `seq`. Готовый `dotnet-trace report topN` так не умеет — он смешивает все потоки и ожидания.

Исходные данные: `Results\Optimization\CpuProfile-20261212T014736Z` — контрольная 1.35.30, DetailedTrace + EventPipe, интервал выборки 1 мс. Окна фаз взяты из `Benchmarks\CpuProfile\outputs\f61-network-bb51fe2004e8\trace-*\startup-*.csv` (метки времени совпадают с осью трассы).

## Что увидел

### Старт: `MainWindow.InitializeComponent`

Окно 876–1709 мс после старта процесса (клиент a, 833 мс; клиент b — 858–1690 мс, 832 мс). Все 310 выборок UI-потока лежат в `Application.LoadComponent → WpfXamlLoader.LoadBaml`. Один непрерывный блок и мелочь:

| Доля выборок UI-потока | Что это |
|---:|---|
| **33% (103 подряд, ~275 мс)** | `MediaContext..ctor → CreateChannels → MediaSystem.ConnectChannels → CompleteRender → DUCE.Channel.SyncFlush` — разовый старт медиасистемы WPF при создании первого Visual. У клиента b — 102 подряд (33%). |
| ~7% | первичная инициализация изображения/фабрики/HWND до старта медиасистемы (`BitmapDecoder…`, `FactoryMaker..ctor`, `HwndWrapper..ctor`) |
| ~11% | `Monitor.Enter_Slowpath` россыпью по 1–4 выборки — вместе с `Thread.PollGC` это сигнатура GC/переключений GC-режима; другой управляемый поток в это время не работает (пул, таймер и gate-потоки ждут), то есть реальной конкуренции за блокировки XAML-контекста нет |
| ~56% | разбор BAML и **первичная инициализация подсистем WPF** при первом обращении: стили и шаблоны (`StyleHelper`, `FrameworkElementFactory`), DPI и тема (`UxThemeWrapper`, `SystemParameters`), привязки (`DataBindEngine`), текстовый редактор (`TextSchema..cctor`, `TextEditor`, `InputProcessorProfiles`, `TextServicesLoader` — около 95 мс), UIAutomation, `Validation`, `CollectionView`, reflection-поиск типов, ленивые загрузки сборок |

В топе exclusive нет ни одного метода `GmcSmeta.*`. Самая крупная «продуктовая» группа — инфраструктура TextBox (~11% окна) — и то это инициализация WPF, а не код приложения.

**Вывод:** стартовый gap ≈ 430 мс в обычной серии — это в основном холодный старт WPF: половина (оценка) — разовый старт медиасистемы, половина — первичная инициализация разных подсистем WPF, распределённая мелкими кусками. Убрать это минимальной правкой исходников нельзя. Прошлый эксперимент с ленивой карточкой объекта (`DeferredShell`) это подтверждает: перенос разметки ухудшил открытие (782 против 510 мс).

**Оговорка:** доля старта медиасистемы может отличаться на обычном рабочем столе — стенд работает на скрытом отдельном рабочем столе, где композиция DWM может быть недоступна.

### Первое открытие «Материалов» (2245 мс в профиле)

По меткам DetailedTrace: `estimate_shell_initialize` 197 мс (BAML `EstimateView`), `estimate_ui_publish` 101 мс, после привязки «Материалов» ~540 мс — 86% выборок UI-потока в `ContextLayoutManager.UpdateLayoutCallback → MediaContext.RenderMessageHandler`, то есть **первая раскладка и отрисовка DataGrid после привязки**. `DocumentColumnFit.ReadWidths` — 2,6% выборок: подтверждает прошлый вывод, что измерение ширин не является главным ограничителем.

## Побочная находка: DetailedTrace сам искажает замеры UI-потока

`StartupTrace` (включён только при `GMC_SMETA_STARTUP_TRACE_DIR`) на каждой измеряемой фазе вызывает `Process.GetCurrentProcess()` и читает `PrivateMemorySize64` / `WorkingSet64` в потоке вызывающего. Это `NtProcessInfoHelper.GetProcessInfos` — перечисление **всех** процессов системы. В профиле видно напрямую: 24% выборок UI-потока в окне `estimate_ui_publish` и 20% в окне перед `estimate_shell_initialize` — в `GetProcessInfos`. То есть часть «миллисекунд фаз» в DetailedTrace-прогонах — цена самой трассировки, а не продукта. На обычную серию (трассировка выключена) это не влияет. Правка не делалась: это диагностический код в `GmcSmeta.Core`, и менять его — отдельное решение владельца (он сделает будущие DetailedTrace-замеры точнее, но переставит их относительно старых).

## Что можно проверить следующим шагом (каждое — отдельный эксперимент)

1. Замерить старт `InitializeComponent` на обычном интерактивном рабочем столе: проверить долю старта медиасистемы вне скрытого desktop.
2. Запуск чтения рабочего пространства SQL **до** построения окна, чтобы ~250–370 мс SQL (в трассе) шли параллельно с `InitializeComponent`. Сокращает время до готовности, но не gap UI-потока и меняет порядок запуска — не минимальный шаг.
3. Отложенное создание поискового TextBox: минус ~95 мс (в профиле) холодной инициализации текстового стека, но высокий риск повторить результат `DeferredShell`.
4. Память/GC: за четыре открытия накоплено ~700 мс пауз GC (memory-трасса); на каждое открытие читается полный снимок Undo (~3 МБ) и проекция «Материалов» (~6 МБ).

## Файлы

- `client-a-initialize-component-slice.txt`, `client-a-syncflush-callers.txt`, `client-a-ui-sequence.txt`
- `client-b-list.txt`, `client-b-ui-sequence.txt`
- Инструмент: `GlmTools\TraceSlices\` (исходник; сборка `dotnet build -c Release`), журнал сборки `Results\GLM\traceslices-build.log`.

Воспроизведение:

```powershell
dotnet build .\GlmTools\TraceSlices\TraceSlices.csproj -c Release
$t = '.\Results\Optimization\CpuProfile-20261212T014736Z\cpu-952015e1f5f64bd5875c0056219ef67b.nettrace'
dotnet .\GlmTools\TraceSlices\bin\Release\net10.0\TraceSlices.dll $t slice 30956 34412 876 1709 30
dotnet .\GlmTools\TraceSlices\bin\Release\net10.0\TraceSlices.dll $t callers 30956 34412 876 1709 "DUCE+Channel.SyncFlush" 14
```

Первый запуск преобразует `.nettrace` в `Results\GLM\_trace\*.glm.etlx` (около минуты на файл).
