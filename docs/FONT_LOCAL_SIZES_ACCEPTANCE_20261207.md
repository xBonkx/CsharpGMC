# FONT-12 — DONE, 07.12.2026

Проверено на C# main `e3ffe77` с правками этого блока. Рабочая БД не открывалась, SQL-запросы не выполнялись; `RELEASE_VERSION` (`v1.35.1`) не менялся.

## Исходный критерий

- **FONT-12:** пройти code-behind и окна, где встречались локальные размеры шрифта (Attachment 18, ProcurementRequest 21, WorkspaceQuery 22, PeopleImport 20 и др.), и привести их к смысловым `UiH*`/`Ui*` ролям либо обосновать исключение.

## Результат

- Инвентарь исходников: 55 XAML и 316 C# файлов приложения (без `obj`/`bin`). Числовых `FontSize` в C# UI нет: прежний guard `CodeCreatedUiFontSizesUseNamedRolesOrMeasuredScale` уже покрывал прямые присваивания и `FontSizeProperty`; размеры шрифтов книг/экспорта (`.Font.FontSize`) намеренно исключены.
- В XAML оставались два числовых литерала:
  - `DeletePositionsDialog.xaml` — декоративный `!` в предупреждающем бейдже 42 DIP (`26`);
  - `LetterEditorWindow.xaml` — тело письма `Times New Roman` (`16`, соответствует 12 pt из `LettersPdf`).
- Оба значения переведены в именованные роли `Theme/TypographyMetrics.xaml`: `UiWarningGlyphSize` (26) и `UiLetterBodySize` (16, документное тело отдельно от UI-хрома). Визуальные значения не менялись.
- Добавлен source-guard `XamlFontSizesUseNamedRoles`: запрещает числовые `FontSize="…"` и числовые `<Setter Property="FontSize" Value="…">` во всех XAML приложения. Тест обходит дерево исходников, поэтому регрессия в любом окне или шаблоне будет замечена.

## Проверки

| Проверка | Результат |
|---|---|
| Build `src/GmcSmeta.App/GmcSmeta.App.csproj` (Debug) | 0 ошибок, 2 предупреждения NU1510 (существующие, вне блока) |
| `DynamicTypographySourceTests` | 8/8 PASS, включая новый `XamlFontSizesUseNamedRoles` |
| Повторный поиск числовых `FontSize` в XAML | 0 совпадений (атрибуты и Setter) |

Команда проверки:

```powershell
dotnet test tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj --filter "FullyQualifiedName~DynamicTypographySourceTests"
```

## Остаток

- Физическая парная Qt/WPF-приёмка и 100/125/150 % DPI на этой машине не выполнялись; в отчёте они не заявлены.
- Полный прогон xUnit/WPF не повторялся: по правилу владельца он отложен до отдельно разрешённого релиза.
