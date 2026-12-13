# S-1.33/.40 — одно чтение структуры позиций при копировании договора

13.12.2026 · PARTIAL · base7d247826 + patch. Продолжение [общего copier](S1_SHARED_POSITION_COPY_20261213.md). Global legacy revision/Serializable и права/архив/source-target guards сохранены.

`SqlPositionCopy.CopyContract` получает полный mapping уже созданных систем и одним query читает ID/parent/system/outside/нужный extra_json всех позиций исходного договора. Прежний цикл CopyPositions+SELECT на каждую систему удалён. Сохраняются порядок систем, root/kit INSERT order, существующая JSON remap policy и общий bounded128 INSERT+OUTPUT engine. Пакет может пересечь границу двух систем; каждая строка имеет собственные typed source/target system parameters.

Принадлежность проверяется до DML и повторно при INSERT. Parent должен быть именно root **той же исходной системы**; наличие родительского ID в полном mapping другой системы не разрешает такой перенос. Missing/foreign parent откатывает всю copy transaction. Mapping берётся из фактических inserted IDs, не из порядка identity.

## Проверки

- **17/17 retained legacy SQL PASS**: новый case расширен до259 позиций в двух источниках (129 roots+129 children+one independent row), две направленные cross-system m² references переназначены в копию. Outside closure по-прежнему исключена. Прежний corrupt-child case и новый foreign-system-root parent дают полный отказ без нового договора/audit/rev; header-only copy поддержан.
- **184/184 targeted Core unit/source-policy PASS**, тот же профиль workspace/system-copy/area/integer/SheetImport. Existing assertions на per-system вызов заменены на shared contract projection.
- Provider trace CopyContract259: **18 commands +1 COMMIT**,3 position INSERT batches. Предыдущий259 случай отдельно не измерялся; прошлый258 case был19/1. Точное устранение N чтений видно по source; это не процент ускорения p95/UI.
- Thread allocated bytes за CopyContract вместе с provider trace: **2,076,224** (~2.1 MB), один synthetic sample. Нормальная/ограниченная память, GC pauses,10000/25000 и сравнение baseline не измерялись. Перечень ID/m² extra_json и mapping пока materialized для всего договора; ограничены SQL batch rows/parameter count, **не весь heap**. Это явный остаток .40/.48, не утверждение constant-memory copy.
- Inventory перегенерирован:704 owners/180 files,287 W/22 WR/395 U; неизвестных assignments нет. SQL/U evidence по-прежнему не равны полному runtime coverage.

Артефакты: `artifacts/sql-concurrency/baseline-20261213T132546Z/report.json`, contract-copy-provider.json, instance.json; общий `contract-wide-copy-sql.log`, unit `contract-wide-copy-unit.log`. LocalDB `GmcSqlConcur_c02fcd08`, БД `GmcSmetaPilot_E2E_106325db16c5`; retained/stopped=true, deleted/hosts=false. First run этой версии17/17,184/184 PASS.

Procurement95 и protocol194 не повторялись: их handlers и strict flag path не менялись. Full suite/WPF/release и пользовательские БД не запускались. Физические строки Workspace1037→1030, SqlPositionCopy118→134.41 PARTIAL/13 NOT STARTED; system header INSERT всё ещё per system, lifecycle own receipt/Undo, activation и large resource budget открыты.
