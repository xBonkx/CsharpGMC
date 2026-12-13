# S-1.29/.30/.33/.38 — единое пакетное копирование позиций

13.12.2026 · PARTIAL · base322b45ed + patch. .33 начата для существующего CopyContract; остальные карточки/справочники не подключены. Это оптимизация двух действующих legacy paths, их revision/admission/transaction/финансовые правила не заменены scoped протоколом.

## Изменение

`SqlPositionCopy` — одна внутренняя реализация чтения структуры, фильтрации, bounded INSERT и проверки exact OUTPUT source→new ID. Её используют `SqlServerSystemCopy` и `SqlServerWorkspace.CopyContract`; дублирующий physical copier и полная C# materialization всех position fields удалены из Workspace.

- До128 позиций за provider command. INSERT statements остаются отдельными; не используются MERGE, last identity, MAX(id), предположение о порядке выдачи ID или непривязанный identity range.
- OUTPUT каждой вставки записывает **явный исходный ID** и actual inserted.id в table variable. Родитель ребёнка берётся из уже подтверждённого mapping прежнего пакета либо из проверенного exact mapping earlier INSERT того же пакета; missing mapping отвергается, ребёнок не отделяется в root.
- Все source rows должны принадлежать выбранной системе, иметь ожидаемого parent и быть в КП; число affected rows1 на каждую вставку. Дети внешних roots и строки outside исключаются. Grandchild/orphan/foreign parent отвергают всю операцию до бизнес-успеха.
- Сохранён порядок INSERT каждого caller: copy section — roots then children; CopyContract — root/его children по прежнему порядку. Это два domain-параметра одной реализации, не независимые алгоритмы.
- Для copy contract сначала создаются и отображаются **все** системы, затем прежний общий AreaCollapsePlan.RemapOriginalLocation переназначает extra_json.m2_sys (включая ссылки на другой раздел). Copy section сохраняет прежний raw extra_json без этого преобразования.
- Остальные поля копируются SQL-native INSERT SELECT, включая float bits/NULL/whitespace; qty/price/work/formulas/catalog/source_row/order сохраняются, out_of_kp=0 как ранее. Stage/acts/procurement/issuance не начинают копироваться.

Новая реализация не владеет очередью, соединением, транзакцией или COMMIT; caller сохраняет Serializable/meta.rev/scope/archive/signature/source+target guards. Собственный scoped receipt с mapping созданных IDs и безопасный lifecycle Undo ещё открыты; внутренний mapping сам по себе не является durable receipt.

## Проверки

- **17/17 retained legacy SQL PASS**: прежние16 + новый ContractCopy258 case.129 roots+129 children, две системы, raw prices/qty/formulas/notes/source/order/work fields, два purchase-only rows исключены. Exact new-parent mapping проверен; cross-system m² location у всех129 roots переназначен, custom/m2_order сохранены. Повреждённая иерархия откатывает новый договор/системы/audit/revision; header-only copy не читает повреждённые позиции.
- Существующий129-root+129-child section copy прошёл через тот же shared component. Остальные legacy stage/linked prices/KS/SMR/structural cases также PASS.
- Provider trace CopyContract258: **19 commands +1 COMMIT**, position INSERT —3 bounded commands вместо258 отдельных ExecuteScalar по прежнему source. Старый тот же случай отдельно не измерялся; statement count не сокращён до3 INSERT, это provider batching, не p95/UI/network SLA. Trace использует существующий F61NetworkSqlTrace, command budget<40 защищает от возврата N calls.
- **184/184 targeted Core unit/source-policy PASS**: workspace/entry/source-copy/SQL integer and scalar/area plan/SheetImport. Assertions переведены на общий component; добавлен integer reader policy для него. Широкая policy поймала оставшийся Convert.ToBoolean(flag) в SheetSnapshot после предыдущего удаления supplier scalar helper — заменён общим strict SqlFlag.Require.
- **95/95 procurement SQL PASS** повторно для затронутого strict flag path; Sheet257 provider budget10/1, raw float/required-fields checks сохранены.
- **12/12 coverage tool tests PASS**, новый shared helper назначен .29 с cross .30/.33. Inventory704 candidates/180 files (810 C#),287 W/22 WR/395 U; removed owners — прежние duplicated loaders/copiers, не потерянные операции.

## Артефакты и пределы

Legacy: `baseline-20261213T131652Z/report.json`17 PASS и contract-copy-provider.json; LocalDB `GmcSqlConcur_723a3128`, БД `GmcSmetaPilot_E2E_ab0514b41395`. Общий лог `shared-position-copy-sql-final.log`.
Procurement: `baseline-20261213T131752Z/procurement.json`95 PASS; LocalDB `GmcSqlConcur_c79f06f1`, БД `GmcSmetaPilot_ProcurementCI_c7ef3833ee`, лог `shared-position-copy-procurement.log`. Unit `shared-position-copy-unit-final.log`. Все пути внутри artifacts/sql-concurrency; fixtures retained/stopped, database/registrations/hosts не удалялись.

Первый новый legacy run131559:16 PASS/1 fail; копирование и closure прошли, ошибка возникла в новом readback JSON_VALUE — SQL optimizer вычислял его и для чужих fixture rows с не-JSON extra_json. Test query защищён ISJSON внутри выражения. Первый unit167/169 поймал obsolete inline-copy assertion и strict scalar policy для SheetSnapshot; исправлены assertions и scalar flag, не ослаблена policy. Промежуточный fixture сохранён/остановлен. Protocol194 не повторялся: его handlers не изменены.

Физические строки: SqlServerWorkspace1135→1037, SqlServerSystemCopy288→216, новый SqlPositionCopy118. Крупный Workspace уменьшается; сложность parent mapping находится в одном компоненте. Full suite/WPF/release не выполнялись, пользовательские БД не подключались.41 PARTIAL/13 NOT STARTED; global lock, own structural lifecycle receipts, general schema31/32 и cutover остаются открытыми.
