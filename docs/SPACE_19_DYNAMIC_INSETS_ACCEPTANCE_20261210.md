# SPACE-19 — DONE, 10.12.2026

Проверено на C# main `6784918` с правками этого блока. Рабочая БД не открывалась, SQL не
выполнялся; версия и релиз не менялись.

## Исходный критерий

**SPACE-19:** Динамические `new Thickness(...)` и изменения `Margin`. Пройти все файлы
динамического UI (например `MainWindow.xaml.cs:831–844`, `PtoEditorWindow.xaml.cs:45–55`,
`WorkspaceReferenceWindows.cs:40–88`, диалоги закупок); присвоения используют общие метрики.

## Что было не закрыто

Основная часть динамического UI уже использовала `LayoutSpacing.Get(...)`. Оставался
задокументированный хвост: четыре code-created диалога и условный `KsToolbarLayout` держали
числовые `Margin`/`Padding` и были перечислены в allowlist теста
`DynamicUiUsesSemanticInsetsInsteadOfLiteralThickness`. Из-за allowlist регрессия в этих
диалогах не ловилась.

## Изменения

- `src/GmcSmeta.App/Theme/LayoutMetrics.xaml`
  - добавлены шесть ролей с прежними точными значениями:
    `LayoutDialogNumberGap` (0,6,0,12), `LayoutDialogFieldGap` (0,4,0,10),
    `LayoutCompactDialogActionPadding` (12,4,12,4), `LayoutCompactButtonPadding` (10,5,10,5),
    `LayoutWrappedToolbarGap` (0,3,0,0), `LayoutToolbarGroupGap` (8,0,0,0).
- `src/GmcSmeta.App/KsSelectedGroupDialog.cs`
  - панель → `LayoutComfortableDialogInset`;
  - список выбранных КС-2 → `LayoutPreviewNoticeInset`;
  - поле номера → `LayoutDialogNumberGap`;
  - кнопки → `LayoutCompactDialogActionPadding` + `LayoutDialogTrailingActionGap`.
- `src/GmcSmeta.App/AllContractActsWindow.Groups.cs`
  - поля номера/даты → `LayoutDialogActionRowGap`;
  - панель → `LayoutComfortableDialogInset`.
- `src/GmcSmeta.App/AllContractActsWindow.InitialCosts.cs`
  - денежные поля и пояснение → `LayoutDialogFieldGap`;
  - панель → `LayoutComfortableDialogInset`;
  - заголовок → `LayoutCompactSectionGap`, вводный текст → `LayoutDialogIntroGap`;
  - кнопки «Сбросить»/«Отмена» → `LayoutDialogActionGap`.
- `src/GmcSmeta.App/EstimateView.CellRecovery.cs`
  - панель → `LayoutPreviewInset`;
  - вводный текст → `LayoutFormGroupSeparatorGap`;
  - ряд кнопок → `LayoutFormFooterGap`;
  - кнопки → `LayoutCompactButtonPadding` + `LayoutDialogTrailingActionGap`.
- `src/GmcSmeta.App/KsToolbarLayout.cs`
  - перенос правой группы → `LayoutWrappedToolbarGap` / `LayoutToolbarGroupGap`.
- `tests/GmcSmeta.Core.Tests/DesignClosureSourceTests.cs`
  - allowlist `DynamicUiUsesSemanticInsetsInsteadOfLiteralThickness` сокращён с шести файлов
    до двух обоснованных: `ObjectTotalsLayout.cs` (computed-плитки из общего gap) и
    `LettersPdf.cs` (независимый печатный layout). Все остальные динамические `Margin`/`Padding`
    обязаны ссылаться на роль.

Все числовые значения перенесены 1:1; визуальная геометрия не менялась.

## Инвентарь после правки

В `src/GmcSmeta.App` не осталось ни одного литерального `Margin`/`Padding = new Thickness(...)`
вне двух обоснованных файлов. Оставшиеся `new Thickness(...)` — это `BorderThickness`
(волосяные рамки 1 DIP), вычисляемые отступы (`EstimateTotalsPanel`, `ObjectTotalsLayout`,
`LevelIndentConverter`) и печать (`LettersPdf`). Они не являются layout-метриками и не входят
в критерий SPACE-19.

## Проверки

| Проверка | Результат |
|---|---|
| `dotnet build src/GmcSmeta.App/GmcSmeta.App.csproj -c Release` | **0 ошибок** |
| `dotnet build tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release` | **0 ошибок** |
| `DesignClosureSourceTests` + `ApplicationResourcesSourceTests` + `KsToolbarLayoutSourceTests` | **17/17 PASS** |
| `--offline-check` (Debug, без SQL) | **PASS** |
| `--toolbar-gap-check` | **PASS** |
| `--visual-audit` | **exit 0**, Windows DPI 96, 66 артефактов |

Команды:

```powershell
dotnet build src/GmcSmeta.App/GmcSmeta.App.csproj -c Release
dotnet build tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release
dotnet test tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj `
  --filter "FullyQualifiedName~DesignClosureSourceTests|FullyQualifiedName~ApplicationResourcesSourceTests|FullyQualifiedName~KsToolbarLayoutSourceTests"
dotnet run --project tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release --no-build -- --offline-check
dotnet run --project tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release --no-build -- --toolbar-gap-check
dotnet run --project tests/GmcSmeta.App.Checks/GmcSmeta.App.Checks.csproj -c Release --no-build -- --visual-audit <temp>
```

## Остаток

- Физические 125/150 % Windows DPI и парная Qt/Python-визуальная приёмка не выполнялись:
  среда даёт только фактический 96 DPI, а матрица аудита — масштабирование растра, а не смену
  системного DPI.
- Полный xUnit/WPF-прогон отложен до отдельно разрешённого релиза.
- Computed-плитки и печатный layout намеренно оставлены без ролей: их значения зависят от
  рантайм-геометрии или формата печати, а не от дизайн-метрики.
