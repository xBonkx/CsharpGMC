# STATUS-02 — DONE, 07.12.2026

Проверено на C# main `f1caf095` с правками этого блока. Рабочая БД не открывалась, SQL-запросы не выполнялись; версия `v1.35.1` и `RELEASE_VERSION` не менялись.

## Исходный критерий

Строку `tcp:localhost` и `GmcSmetaPilot_*` перенести в сведения о подключении/диагностический экран, сохранить возможность диагностики без раскрытия рабочей строки всем.

## Что сделано

- `src/GmcSmeta.App/MainWindow.Navigation.cs`: пункт меню «Сведения о подключении SQL Server» теперь показывает `ConnectionDetailsText()`:
  - подпись текущего подключения;
  - отдельные строки «Сервер: …» и «База: …» из строки подключения;
  - явное указание, что логин и пароль не отображаются;
  - явное указание, что окно только диагностическое и база не изменяется.
- `MainWindow.xaml`: `StatusText` и `DatabaseLabel` остаются в `Collapsed`-хосте, поэтому техническая строка не занимает рабочую область и не видна всем пользователям.
- `tests/GmcSmeta.App.Checks/StatusAreaChecks.cs` + режим `--status-area-check`: SQL-free проверка реального `MainWindow` без показа окна.

## Фактические проверки

| Проверка | Результат |
|---|---|
| Release build `GmcSmeta.slnx` | 0 ошибок |
| `--status-area-check` | PASS: хост статуса `Collapsed`, `ActualHeight=0`, `DesiredSize.Height=0`; в диагностике есть `Сервер: tcp:localhost` и `База: GmcSmetaPilot_Test_123`; `secret_user`/`secret_password`/`Password=`/`User ID=` отсутствуют |
| `MainWindowStatusStripTests` | 1/1 PASS |
| `MainMenuPopupIconParitySourceTests` | 3/3 PASS |
| `--offline-check` (WPF, без SQL) | PASS |

Команда проверки:

```powershell
.\tools\local-qa\Invoke-IsolatedWpf.ps1 -Mode '--status-area-check' -Log 'b6-status02.log' -TimeoutSeconds 300
```

## Остаток

- Физические 125% и 150% Windows DPI и парная Python-визуальная приёмка на этой машине недоступны; в отчёте они не заявлены как выполненные.
- Полный прогон xUnit/WPF не повторялся: по правилу владельца он отложен до отдельно разрешённого релиза.
- `STATUS-01` (необходимость постоянной строки состояния) закрыт отдельной приёмкой [STATUS_BAR_ACCEPTANCE_20261207.md](STATUS_BAR_ACCEPTANCE_20261207.md).
