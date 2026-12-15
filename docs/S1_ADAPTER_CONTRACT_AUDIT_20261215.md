# S-01 R52.01–.03 — сверка единого контракта адаптеров

15.12.2026. Срез [9ecef95e](https://github.com/xBonkx/CsharpGMC/commit/9ecef95e8a817d160c8d470729b2b4a5baa7f85b), резервирование R52.01–.03 до чтения адаптеров. Дополнение к [R51 targets/readback](S1_TARGET_READBACK_CHECK_MATRIX_20261215.md), [R51 dependencies](S1_DEPENDENCY_RIGHTS_MATRIX_20261215.md), [schema review](S1_SCHEMA32_REVIEW_20261214.md); не отдельный TODO. Сверка существующих реализаций, а не утверждение об их полном переносе/разрешении всех сценариев.

## 1. Общий контракт

- `SqlWriteExecutor.cs` (ISqlWriteAdapter, Prepare, ExecutePrepared, Run): Kind + epoch; точный type/nonce из `SqlWriteProtocolAdmission.Fixture32`; неизменяемый intent; PrepareScope без reserved Operation/Protocol; бюджет domain scopes; Operation X и Protocol S; Validate/Apply/Record внутри той же транзакции; COMMIT подтверждает результат, а не сам receipt. Unknown требует reconcile/fence исходной операции, не новую запись. Доменный Validate может проверять только fingerprint, если бизнес-CAS в Apply под общим fence: это допустимо; не считать пустой Validate доказательством отсутствия CAS.
- `SqlWriteIntent.cs`, `SqlWriteValue.cs`, `SqlWriteBinaryCodec.cs`, `SqlWriteReceipt.cs`: canonical entity/id/field, expected + desired и зависимости, operation/session/group/epoch, ordinal/native types, побитовый FLOAT/REAL, NULL отличается от empty. Payload v1, 16 MiB, 100000 items, 1000000 text length; меньшие domain limits остаются. Receipt обязан иметь точный состав, Before/After и совпадающую identity. Синтетический marker создания/удаления не является физическим ID; отдельный authoritative readback должен доказать actual ID/membership. `SqlWriteReceiptStore`: journal lookup под operation lock, проверка identity/hash/version/payload/notification, без автоматического replay.
- `SqlWriteProtocolFixtureInstaller.cs:73,110` использует тот же Fixture32Kinds и exact disabled manifest. `SqlWriteProtocolAdmission` требует точные schema_version=32 и AGR10-expand-1, nonce/type, enabled kind, active tracking и exact guard coverage; mixed проверяет enabled constituents. Обычная schema28 и owned synthetic schema32 не взаимозаменяемы.
- Важно: это source-level audit. `SqlWriteSchemaReview` только read-only metadata (columns types/capacities/nullability, FK, index, triggers, rights); реальная восстановленная schema32 и role не предоставлены. SQL Server версия должна быть проверена: SESSION_CONTEXT требует SQL Server 2016+, compatibility >=130 согласно существующему review. Windows Server 2012 не доказывает версию SQL.

## 2. Сверенные классы

Пути: src/GmcSmeta.Core/Db/<class>.cs (для вложенных классов — partial file). В каждой строке проверены 7 признаков: literal kind, exact type в Fixture32, public Kind, PrepareScope, Validate, Apply с SqlWriteReceipt, RequestFingerprint. 25/25 классов, 175/175 статических проверок присутствия; это не xUnit, не компиляция и не доказательство всех SQL веток. Ручная сверка ниже отличает receipt native evidence, aggregate и lifecycle marker, не уравнивает их.

| R-ID / kind (fixture32_ prefix) | Adapter | Особенность контракта и граница |
|---|---|---|
| R52.01 position_note | SqlSchema32NoteCommand | Обёртка SqlNoteWriteBatchAdapter, exact text/null и confirmed inverse; прямой group не равен произвольному mixed graph. R21/R22/R24/R26. |
| position_numeric | SqlPurchasePriceKeyCommand | Native numeric/formula keys, original и advance по own receipt; legacy kind/history отдельно. R21–28. |
| mixed_existing_cells | SqlMixedCellWriteCommand | Union частей с common atomicGroup/epoch; Validate всех частей, Apply внутри общей tx, сверка fingerprint подreceipt и точных значений; RequireKinds только note/numeric/procurement. Нет частичного COMMIT или обхода disabled constituent. R22/R32/R60. |
| totals_articles | SqlTotalsArticleCommand | Exact contract articles + dependent legal/stage evidence, pre/post proof для суммы и note; history через общий SqlWriteUndoStep. R09/R18. |
| smr_mode_safe | SqlSmrModeCommand | Узкий безопасный переход режима; no-op не создаёт историю, inverse из receipt. R10. |
| smr_system_transfer | SqlSystemSmrTransferCommand | Атомарные system amounts + contract mode; полный набор до/после. R10. |
| contract_discount | SqlContractDiscountCommand | Read exact contract + Acts, ApplyContractDiscount, ReadRates/RequirePersistedRates, actual rate receipt; подписанные/override не переписываются по чужому baseline. Не переносить на произвольную manual total. R11. |
| R52.02 act_charge | SqlActChargeCommand | Native bounded fields и legal/header dependencies; ApplySelected и собственный inverse. R06/R07. |
| act_quantity | SqlActQuantityCommand | Exact line/source/other act graph, quantity + formula + historical price и связанные начисления; one group/own inverse. R03–07. |
| act_extra | SqlActExtraCommand | Exact extras/closure, physical row evidence, creation/clone markers и own ID readback; поддерживаемый inverse не даёт разрешения на произвольный каскад. R03–05. |
| act_signature | SqlActSignatureCommand | Exact signed + snapshot; переход статуса не обычный cell inverse. Штатный UI sign/un-sign R08.05/.06/.13 ведёт другой агент. |
| act_lifecycle | SqlActLifecycleCommand | Create marker с проверкой ReadCreatedId, даты/периода/начислений/скидки; delete — проверка отсутствия acts/lines, extrasAfter и actual group meta. R08. |
| ks_group | SqlKsGroupCommand | Agreement group storage + snapshot; после записи actual meta; изменение состава не свободный обычный Undo. R08. |
| act_properties | SqlActPropertiesCommand | Exact native header readback; структурная ветка проверяет group composition, inverse с fingerprint обратного намерения. R08. |
| act_adjustment | SqlActAdjustmentCommand | Exact discount/section JSON и aggregate readback, отдельные группы; не смешивать с прямым charge. R06/R07. |
| stage_rename | SqlStageRenameCommand | Native name readback, exact parent/stage owner, own inverse. R17. |
| stage_target | SqlStageTargetCommand | Stage/parent money and systems proof, ReadNative after DML; подтверждённая атомарная группа. R18. |
| stage_create | SqlStageCreationCommand | Current exact membership, creation marker, generated ID / VerifyCreatedStage, проверка stage number/name/rest/lock. R17. |
| stage_allocation | SqlStageAllocationCommand | Exact source/stage quantities/formulas/copies/derived parent money; own history для поддержанного shape. R15/R16/R18. |
| stage_delete | SqlStageDeleteCommand | Full owner/membership, trash and native post-delete target proof; lifecycle, не обычный scalar inverse. R20/R48. |
| stage_restore | SqlStageRestoreCommand | Exact trash/live owner, generated restored ID и native parent money. R48. |
| R52.03 procurement_fields | SqlProcurementFieldCommand | Existing row identity + supplier choice + companion fields; exact inverse/readback. R25/R30/R32. |
| procurement_extra_create | SqlServerProcurement.OwnedExtraCreate | Source section/member proof, operation marker/own generated IDs, не обычная клеточная правка. R31. |
| procurement_extra_delete | SqlServerProcurement.OwnedExtraDelete | Exact closure/order/removal proof, lifecycle marker, не произвольное удаление. R31. |
| procurement_excel_invoice | SqlServerProcurement.OwnedSheetInvoiceWrite | Wrapper над field writer: exact mapped invoice targets + source provenance; Validate, inner Apply, actual native values и protectedBefore сравниваются до внешнего receipt; ConfirmInner переводит только exact own confirmed receipt, затем inverse внутреннего writer. Не разрешает произвольный round-trip. R46. |

В R52.01 — 7 классов (49/49), R52.02 — 14 (98/98), R52.03 — 4 (28/28). Межсемейный mixed проверен один раз в R52.01, procurement constituent в R52.03.

## 3. Явные исключения и блокеры

- `SqlServerShipments.cs`: Create, SetQty, AddRowsBatch, RemoveRowsBatch, Fix, Unfix, DeleteList, SaveHeader/SaveDetails используют legacy revision route (LockRevision/BumpPositionRevision). `SqlServerProcurement.Movements.cs`: AddMovements, EditMovement, IssueViaListBatch — также legacy. Ни shipment/movement owned kind, ни отдельного SqlWriteEntity.Shipment/Movement в текущем registry/intent нет. Owned read/projection не доказательство write admission. R33/R34/R63.04 открыты; добавить адаптеры и повторить R52 contract check по ним до cutover. Не расширять existing Procurement field writer на эти действия.
- Scope key budget, actual physical locks, full dependency closure и runtime correctness остаются в R54/R60/R64/R67–74. Все формы и lifecycle ветки — профильные R09–49; source existence не равно runtime admission.
- Фактический schema report не получен. Не удалять legacy и не менять wire codec/receipt format при отсутствии доказанной эквивалентности. R52.04/.05 и родитель R52 открыты; после появления новых kinds или изменения contract rerun сверки. Никаких изменений product code, DDL, рабочей БД, release и admission. Сборка, xUnit, SQL/WPF, замеры не выполнялись.

