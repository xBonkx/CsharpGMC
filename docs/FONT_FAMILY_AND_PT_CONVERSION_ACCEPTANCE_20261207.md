# FONT-01 / FONT-02 — семейство шрифта и преобразование pt → DIP

Дата: 07.12.2026. База: `main` `941d90a5`. Проверка выполнена на Windows 10 (10.0.19045), DPI 96, без SQL, без рабочей БД и без изменения версии/релиза.

## FONT-01 — семейство шрифта Qt/WPF

Критерий: сверить `UiFontFamily` (`Segoe UI Variable Text` / `Segoe UI`) с фактическим Python Qt-шрифтом на том же Windows; fallback не меняет вид неожиданно.

**Python-эталон.** Использована установленная локально сборка «GMC-Smeta Python TEST» (`GMC-Smeta-Demo/builds/20261128-133920-.../Python/dist/GMC-Smeta/GMC-Smeta.exe`). Модуль `smeta.ui.theme` извлечён из PyInstaller `PYZ` и разобран:

```
_pick_font():
    fams = set(QFontDatabase.families())
    for f in ('Segoe UI Variable Text', 'Segoe UI Variable', 'Segoe UI'):
        if f in fams: FONT_FAMILY = f; return
# комментарий в источнике: "Segoe UI Variable (Windows 11) is crisper; fall back to Segoe UI."
# QSS: * { font-family: "<FONT_FAMILY>"; font-size: 10pt; ... }
```

Порядок предпочтений Python совпадает с C# посимвольно: `Theme/BaseControlStyles.xaml` → `<FontFamily x:Key="UiFontFamily">Segoe UI Variable Text, Segoe UI Variable, Segoe UI</FontFamily>`.

**Фактическое разрешение на этой машине.** Windows 10 не содержит «Segoe UI Variable Text» и «Segoe UI Variable», поэтому цепочка обязана дать Segoe UI — то же, что выберет Qt. `--visual-audit` печатает:

```
Resolved UI font: Segoe UI
Font preference: Segoe UI Variable Text (missing), Segoe UI Variable (missing), Segoe UI (installed)
```

**Fallback не меняет вид.** В `VisualAuditChecks.RunSharedTypographyChecks` добавлено измерение реального `TextBlock` при `UiBodySize`: ширина/высота текста с цепочкой `UiFontFamily` сравнивается с первым установленным семейством из списка. Расхождение ≥ 0.01 DIP считается ошибкой. На этой машине метрики совпадают (exit 0), т.е. недоступные первые два семейства не подменяют шрифт неожиданно.

**Инвентарь семейств.** `FontFamily="` в XAML приложения задаётся только через `{StaticResource UiFontFamily}`, кроме одного намеренного исключения — `LetterEditorWindow` (тело письма `Times New Roman`, документ, а не chrome). В C#-коде строковых `FontFamily` нет.

## FONT-02 — преобразование Qt pt в WPF DIP

Критерий: 10pt → 13.33 DIP, 8.5pt → 11.33, 18pt → 24; не смешивать physical pixel и DIP; не применять 4/3 к уже заданным px.

| Роль | Python | DIP в C# | Проверка |
|---|---|---|---|
| `UiBodySize` | 10 pt (QSS `font-size: 10pt`) | 13.333333333333334 | runtime `10*96/72`, расхождение < .001 |
| `UiCaptionSize` | 8.5 pt (`#AppSub`, `#TileLabel`, чипы) | 11.333333333333334 | runtime `8.5*96/72` |
| `UiH1Size` | 18 pt (текущий эталон C#) | 24 | runtime `18*96/72` |
| `UiH2Size` | 12 pt (`#H2`) | 16 | xUnit `QtPointRolesConvertOnce` |
| `UiAppTitleSize` | 13 pt (`#AppTitle`) | 17.333333333333332 | xUnit |
| `UiValueSize` | 15 pt (`#Big`) | 20 | xUnit |
| `UiSummaryTitle/Value/Caption` | explicit px 19/22/11 | 19/22/11 | runtime: px-роли не масштабируются повторно |
| `UiMoneyInputSize` | explicit px 16 | 16 | xUnit |

Единственное место пересчёта — комментарий и значения в `Theme/BaseControlStyles.xaml`; в C# и в потребителях повторного умножения на 4/3 нет (`grep "13.33|40.0 / 3"` в `src` пуст). Числовых `FontSize` в приложении нет — это держит guard FONT-12.

## Выполненные проверки

- `dotnet test tests/GmcSmeta.Core.Tests --filter "FullyQualifiedName~SharedTypographyMetricsTests|FullyQualifiedName~EstimateTypographyAndToolsSourceTests"` — 39/39 PASS.
- `dotnet run --project tests/GmcSmeta.App.Checks -c Debug -- --visual-audit <dir>` — exit 0; проверены порядок семейства, фактическое разрешение шрифта, равенство метрик fallback и DIP-конверсии.
- Инвентарь `FontFamily` по XAML/C# приложения (см. выше).

## Ограничения

- Физические 125 % и 150 % DPI не проверялись: на этой машине масштаб дисплея не менялся.
- Пиксельного снимка нативного Qt-окна нет (окно не открывалось); паритет семейства подтверждён кодом Python `_pick_font` и разрешением шрифта в реальном WPF.
- Замечено отдельно, без изменений (относится к FONT-04, не к FONT-01/02): в локальной Python-сборке `QLabel#H1` = 16 pt, а C# `UiH1Size` = 24 DIP (18 pt). Расхождение роли H1 требует отдельной сверки с актуальным Python main.
- Полный прогон тестов отложен до релиза по действующему указанию владельца.

## Изменённые файлы

- `tests/GmcSmeta.App.Checks/VisualAuditChecks.cs` — проверка равенства метрик фактического fallback шрифта.
- `docs/FONT_FAMILY_AND_PT_CONVERSION_ACCEPTANCE_20261207.md` — этот отчёт.
- `docs/MASTER_TODO.md`, `docs/UI_VISUAL_TODO_20261124.md`, `docs/EXECUTION_TODO_20261128.md`, `CURRENT_TASK.md` — статусы.

## Итог

FONT-01 → DONE, FONT-02 → DONE.
