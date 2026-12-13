# S-1.34 — точная цена и соответствие обязательным полям при импорте

13.12.2026 · PARTIAL. Base7678bb30 + patch. Продолжение [пакетного импорта](S1_SHEET_BATCH_20261213.md), без переключения global meta.rev.

## Исправления

- `SheetSnapshot` проецирует денежную цену в decimal для проверки/отображения. Ранее ApplySheet использовал её для повторной записи cost_price при заполнении другого поля: SQL float мог округлиться при Convert.ToDecimal → double. UPDATE теперь оставляет существующий SQL-native cost_price через COALESCE; если закупочная цена отсутствует, берётся точный SQL-native positions.purchase_price и только затем явно введённая цена. INSERT использует тот же порядок. Декодированная display-цена больше не отправляется обратно в SQL.
- Новый procurement INSERT явно задаёт responsible пустой строкой и buy_name исходным SQL name позиции, как текущий SetProc. Эти NOT NULL поля не имеют дефолтов в эталонной схеме; более широкий Pilot раньше скрывал пропуск.
- PlanSheet и SQL-параметры order_ref/invoice_ref используют128 символов, как schema_reference, текущие InlineChange/scoped policy/Undo storage и PilotSchema.129 блокируется до DML; unit boundary128/129 проверяет оба поля.

## Проверки

**95/95 retained procurement SQL PASS**, включая прежние91. Перед новым Sheet257 test удаляются только default constraints responsible/buy_name в свежем nonce-owned fixture; все создаваемые строки теперь проходят настоящие обязательные столбцы. Поздний rollback test использует test-only CHECK на последней строке (547), так как прежний сверхдлинный invoice теперь правильно блокируется предпросмотром. Полный откат предыдущих четырёх пакетов/supplier/audit/rev сохраняется.

Три дополнительные строки: existing raw procurement price123.45678901234567, null procurement price с raw fallback0.12345678901234567 и отсутствующая procurement row с raw fallback123.45678901234567. Импорт заполняет только note; binary(8) сравнение подтверждает точные SQL float bits после UPDATE/INSERT. Для нового procurement проверены responsible/buy_name.129-char import не меняет ни audit, ни revision.

**33/33 targeted unit PASS** (прежние31 +2 boundary cases). Сборка Procurement harness PASS. Provider trace Sheet257 по-прежнему10 commands+1 COMMIT; не UI/network/SLA. Legacy16 и protocol194 не повторялись: их runtime пути этим patch не менялись.

Артефакты: `artifacts/sql-concurrency/baseline-20261213T130205Z/procurement.json`, `sheet-provider.json`, `instance.json`; лог `sheet-raw-price-sql.log`, unit `sheet-raw-price-unit.log`. LocalDB `GmcSqlConcur_a17ecea5`, БД `GmcSmetaPilot_ProcurementCI_2e857170d1`; retained/stopped=true, deleted/hosts=false. Неподтверждённый новый прогон отсутствует.

Core SheetImport311→312 физических строк. Full suite, WPF, релиз и пользовательские БД не запускались/не подключались.39 PARTIAL/15 NOT STARTED; scoped import/own Undo/общая schema31/32 support остаются открытыми.
