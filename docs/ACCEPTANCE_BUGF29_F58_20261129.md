# Приёмка BUG-F29…F58 — 29.11.2026 (zcode-cee2)

Бронь: f98450fa (19 ID BUG-F29…F58, снята этим же циклом). Линия приёмки: 83a2e230 → текущий head.
Машина: Windows, SQL Server default instance (MSSQLSERVER), dotnet 10, Excel 16.0.

## Итоги по ID

Десять завершённых ID перечислены в сводке ниже. [Исходные доказательства по строкам](https://github.com/xBonkx/CsharpGMC/blob/37be08b96c4fe87891df0c852e642022a9f9803d/docs/ACCEPTANCE_BUGF29_F58_20261129.md#L10-L20) · [Реестр](https://github.com/xBonkx/CsharpGMC/blob/5df964aeb0aa045f586e4d0d287548ac9fd4cb7c/docs/MASTER_DONE.md) · [Приёмка](https://github.com/xBonkx/CsharpGMC/blob/5df964aeb0aa045f586e4d0d287548ac9fd4cb7c/docs/ACCEPTANCE_DONE.md).

| ID | Статус | Доказательство |
|---|---|---|
| BUG-F37…F45 | CODE READY (возврат на prior) | Офлайн-контракты 47/47 (PtoArchive 5, PtoEditor 6, PassportWindow 6, LettersWindow 6, OrderIssue 3, PeopleMutation 8, TrashRead 2, AuxiliaryWriteReceiptGuard 3, PtoBackupScope 8); живые SQL-прогоны штатными консолями: Pto.SqlChecks 37/37, Letters.SqlChecks 11/11, Passports.SqlChecks 23/23 (одноразовые базы GmcSmetaPilot_*CI_*, созданы и удалены стендом). Чего не хватает для DONE: живая инъекция потери подтверждения COMMIT на файловых операциях. Шва в прод-коде нет (CommitPreservingFiles — try/catch вокруг tx.Commit, хук/делегат не предусмотрен), существующие механизмы сбоя (THROW-триггер внутри транзакции, PilotFaultWriteEvidence.UnknownCommit) не попадают в окно ack COMMIT; нового инжектора по правилам приёмки не пишем. Требуется согласованное решение владельца (добавить тестовый шов или принять триггер-эвиденс как достаточный). |

Сводка брони: 19 ID → 10 DONE (F29, F30, F46, F51, F52, F53, F55, F56, F57, F58), 9 CODE READY (F37–F45, см. выше недостающий элемент).

## Попутно найдено и исправлено в этом же цикле (отдельные коммиты)

1. **Регрессия навигации против эталона (продукт):** AGR-03.01 (92546792) добавил в `Navigation.Documents` условие `parent.StageOf is null`, и этап-в-этап перестал вкладываться: подэтап («Глубокая вложенность», StageOf=5) уезжал на уровень объекта. Эталон python (`ui/main_window.py:612`, `items[c.stage_of] if c.stage_of in items else oi`, `full_of` нерекурсивен) вкладывает подэтапы глубоко; offline-чек 228f1a99 это пинил. Исправлено: `AgreementPresentation.NestsUnder` (StageOf-связь + guard юркарты из AGR-03.01 сохранён, корневость родителя больше не требуется) + xUnit `Stages_NestUnderStagesByReferenceEtalon`. Parity-тест LegalNavigationIdentityTests не пострадал (чужая юркарта по-прежнему не вкладывается).
2. **Офлайн-стенд App.Checks не запускался на актуальном рантайме** (падал до SQL-фазы): GridSelectionScopeChecks (поячеечное выделение требует приборенного грида — хост в окне, как у соседних чеков), VisualAuditChecks (генерация контейнеров детей TreeViewItem — UpdateLayout перед чтением Items), MenuBehaviorChecks (DataGridCellInfo.Equals учитывает владельца на этом рантайме — семантическое сравнение item+column), CheckEstimateUiSettingsRecovery/ColumnMenuChecks/LiveWorkbookSnapshotChecks (в demo-режиме `--demo` пути настроек/выгрузок redirect-ятся в профиль — фикстуры перенесены в temp профиля). Стенд снова зелёный end-to-end, включая SQL-фазу (см. выше).
3. **E2E-проект не собирался** (не входит в GmcSmeta.slnx): в PilotActSheetMovementCases отсутствовал `using GmcSmeta.Core;` — добавлен, стенд 48/48.

## Стенды и артефакты

- Одноразовая копия для цикла: GmcSmetaPilot_Test_Agreement_accept_zcode_20261129 (BACKUP/RESTORE демо-базы, оставлена на сервере). Промежуточная GmcSmetaPilot_accept_zcode_main_20261129 удалена (имя не проходило guard схемы 32 — копия Agreement требует префикса GmcSmetaPilot_Test_Agreement_).
- Golden VOR: C:\Users\user\Desktop\gmc_golden_vor_20261129 (23 файла), PDF/скриншоты: gmc_f56_pdfs, gmc_delegate_shots (26 PNG), логи: Desktop\gmc_accept_scripts_20261129 и %TEMP%\gmc_accept_scripts.
- Backup-файл копии: MSSQL\DATA\gmc_accept_zcode_main_20261129.bak (можно удалить).
- Рабочие БД, Cutover, python/, прод-данные — не тронуты; записи в БД только в одноразовые копии и строго разрешённый demo-режим демо-базы (F58-записи истории, инициализация ПТО/паспортов/металла штатными путьями App.Checks).

## Прогон

- Полный Release: **4039/4039 PASS** (12 с; +1 новый тест вложенности).
- App.Checks офлайн: «Offline WPF checks passed (no SQL)»; SQL-фаза: F52/F53/F58 PASS, F54-маршруты и отказ-сценарии — PASS, EXIT=0.
- Pilot E2E: 48/48 PASS, skip=6 (вне скоопа), база стенда удалена.
- KsGoldenChecks: 36/36 PASS, skip=1 (Python-оракул вне скоопа).
