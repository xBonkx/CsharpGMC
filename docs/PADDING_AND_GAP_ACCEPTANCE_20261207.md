# SPACE-06/07 — DONE, 07.12.2026

Проверено на C# main `b057281a` с правками этого блока. Рабочая БД не открывалась, SQL-запросы не выполнялись; версия `v1.35.1` и `RELEASE_VERSION` не менялись.

## Исходные критерии

- **SPACE-06:** проверить `Margin`/`Padding` всех `ControlTemplate` (кнопки, вкладки, `TextBox`, `ComboBox`, `DataGridCell`, меню, checkbox/radio): `TemplateBinding Padding` либо осознанный локальный `Border.Padding`.
- **SPACE-07:** проверить внутренние отступы `ContentPresenter`: `Horizontal/VerticalContentAlignment`, `Margin` и presenter; текст занимает доступную область и не получает второй внутренний padding.

## Результат

- **SPACE-06:** обойдены 79 шаблонов с `ContentPresenter` во всех 55 XAML. Найдены три chrome-рамки с числовым `Padding` вместо отступа контрола; значения перенесены в `Setter Padding` того же стиля, рамка использует `{TemplateBinding Padding}`, визуальные значения не менялись:
  - `BaseControlStyles.xaml`, `ComboBoxItem` — `10,5`;
  - `AllContractActsWindow.xaml`, `TreeViewItem` — `1,0`;
  - `ShipmentsPane.xaml`, карточка `ListBoxItem` — `10,7,8,7`.
- **SPACE-07:** `ContentPresenter` с `Margin` всего три: `ComboBox` получает `{TemplateBinding Padding}` (у рамки padding нет), карточка `NewContractCardButton` — семантический `LayoutCardPadding`, `TreeViewItem` — документированный сдвиг иконки Qt на `7,0,0,0`. Ни в одном шаблоне нет одновременно `Border.Padding` и добавочного `Margin` presenter, то есть второй inset не появляется.
- **Runtime-замер:** собранный `ComboBoxItem` с контролом `Padding=10,5` даёт `ItemChrome.Padding=10,5`; желаемый размер больше нулевого варианта ровно на 20×10 DIP, `ContentPresenter.Margin=0`. Это доказывает, что отступ применяется один раз и приходит от контрола.

## Проверки

| Проверка | Результат |
|---|---|
| Release build `GmcSmeta.slnx` | 0 ошибок |
| `DesignClosureSourceTests` | 9/9 PASS, включая новые `ControlTemplatesTakeChromePaddingFromTheControl` и `ContentPresentersDoNotAddASecondInset` |
| `--layout-toggle-check` | PASS: SPACE-06/07 `ComboBoxItem` 10,5 → 20×10 DIP, presenter без второго inset; SPACE-14/20/21 без регрессии |

Команды проверки:

```powershell
dotnet test tests\GmcSmeta.Core.Tests\GmcSmeta.Core.Tests.csproj -c Release --no-build --nologo --filter "FullyQualifiedName~DesignClosureSourceTests"
.\tools\local-qa\Invoke-IsolatedWpf.ps1 -Mode '--layout-toggle-check' -Log 'b10-padding.log' -TimeoutSeconds 300
```

## Остаток

- Физические 125 %/150 % Windows DPI и парная Python-визуальная приёмка на этой машине недоступны; в отчёте они не заявлены как выполненные.
- Страницы документов, требующие SQL, не открывались.
- SPACE-12 уже закрыт отдельным коммитом `b28b1719` и в этот блок не входит.
- Полный прогон xUnit/WPF не повторялся: по правилу владельца он отложен до отдельно разрешённого релиза.
