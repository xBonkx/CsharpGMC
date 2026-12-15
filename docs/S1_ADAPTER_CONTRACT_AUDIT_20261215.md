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


## 4. R52.04 — структура и служебные операции, 15.12.2026

Сверены оставшиеся 15 зарегистрированных классов (40/40 registry keys без повторов вместе с разделом 2). Проверены 7 исходных признаков для каждого: literal kind, exact manifest type/nonce, Kind, PrepareScope, Validate, Apply/receipt, RequestFingerprint. 105/105 признаков; это проверка исходников, не xUnit и не проверка SQL-транзакций. Область и свидетельства:

| Adapter | Таблицы/граница и exact evidence |
|---|---|
| SqlSectionRenameCommand | systems, acts/act_lines, positions, change_log; native name after audit, inverse |
| SqlSectionOrderCommand | systems, contracts, agreements, meta, acts/positions; полный sibling order и native readback |
| SqlPositionOrderCommand | positions, systems; полный состав, точный порядок, own inverse |
| SqlPositionTransferCommand | positions, systems, change_log; native membership/order readback до receipt |
| SqlPositionIndentCommand | делегирует структурный DML в существующий core; inverse по own receipt |
| SqlRootPositionInsertCommand | positions/systems, references act_lines/procurement/movements/shipment_lines; новый ID и closure, не общий scalar inverse |
| SqlExcelAppendCommand | общий ExcelPositionBatch Verify, identity/membership, operation marker; bounded append, не любая форма импорта |
| SqlTrashForgetCommand | trash, change_log; snapshot и отсутствие записи, audit marker |
| SqlStandaloneTrashRestoreCommand | trash, objects/contracts, change_log; exact own restored ID readback; только reviewed restore shapes |
| SqlAttachmentRegisterCommand | attachments + owner/folder, exact native name/path/size/role/primary/note, generated IDs |
| SqlAttachmentMetadataCommand | общий attachments core; Proof(actualBefore/After), сохранение файлов отдельно |
| SqlAgreementPdfRegisterCommand | agreement_files + owner; Proof(actual), hash и точная регистрация, файловая целостность отдельна |
| SqlTagUpdateCommand | общий tags core; exact key/rules/reference evidence и проверенные outcomes |
| SqlOwnedEmptyAgreementCreate | objects/contracts/agreements, VerifyCreated + own ID; не разрешает произвольное копирование |
| SqlServerWorkspace.SqlObjectHeaderCommand | objects/tags, exact six field native values and tag proof; own inverse |

**Выявленный и исправленный пробел:** SqlWriteSchemaReview.Required32 ранее не требовал основные поля trash, attachments, agreement_files, change_log и часть tags/objects, хотя writers уже присутствовали. Расширен существующий read-only metadata review (без нового механизма или SQL round trip): 43 недостающих типа, 42 точных длины/nullability (включая ранее проверяемые по типу tag key/rules и agreement_id), primary identities для пяти таблиц, unfiltered unique tag key через тот же predicate, что и procurement position; trusted single-column file ownership FKs для attachments/contracts и agreement_files/agreements. Проверены 43/43 типа, 42/42 длины/nullability на исходнике PilotSchema.Ddl, точные file columns также сопоставлены с proposal expand_v32.sql. [Код b956ae57](https://github.com/xBonkx/CsharpGMC/commit/b956ae5775a5896ee4d991b3c1104d7117565179), [FK 44840237](https://github.com/xBonkx/CsharpGMC/commit/4484023721252928d196089ad2b2246709e8a6c1). Расширен существующий unit schema shape test: malformed/truncated text, SHA-256, missing audit field/PK, filtered key, untrusted/missing FK; также исправлена исходная synthetic shape paid_date. [Unit eb5da995](https://github.com/xBonkx/CsharpGMC/commit/eb5da99596b87b7207f21dfe25fd32dba0e927a5), [FK test 77fd8bbd](https://github.com/xBonkx/CsharpGMC/commit/77fd8bbdb21770e1bf315d3f8c1ac09882bc7b60). Не добавлялись новые unit cases.

Context7 /microsoftdocs/sql-docs: sys.columns.max_length — байты, -1 для nvarchar(max); sys.indexes/sys.index_columns описывают уникальность/фильтр/порядок, FK trust/disabled проверяются по существующим метаданным. Документация общая, не сертификат конкретного сервера. Формат журнала/квитанций не менялся; R52.05 передан параллельному агенту (отметка в CURRENT_TASK). Важное отличие DDL: synthetic agreement_files FK ON DELETE CASCADE, proposal — NO_ACTION; доказана только обязательная принадлежность, действие каскада необходимо сверить по реальной копии и lifecycle writers. Не считать synthetic DDL настоящей схемой.

**Остаток R52.04:** реальный restored read-only schema32 report, actual FK actions/columns/permissions, сборка и адресные xUnit/SQL/WPF проверки не выполнены (нет SDK/SQL Server в среде); schema review остаётся диагностикой, а не разрешением записи. R52.04 и родитель R52 не закрываются до выполнения реального критерия. Ни DDL, ни рабочая БД, ни release, ни переключение не изменены.


## 5. R52.05 — сверка форматов и общее JSON evidence, 15.12.2026

Срез 51f66d68, расширение собственной брони 159bdfce до правки hash helpers. Сопоставлены исходники 6dcb88d2, на которых ранее зарегистрирован 18/18 xUnit receipt/notification PASS, с main: SqlWriteBinaryCodec, Receipt, Notification, FeedCheckpointCodec, Intent, Value, Fingerprint и соответствующие четыре набора codec tests совпадали до настоящего изменения. Не считать прежний результат новым запуском.

| Формат | Решение |
|---|---|
| Request fingerprint v1/v2 | Byte version, optional epoch/group, ordered exact native target/expected/desired/dependencies; общий SqlWriteBinaryCodec. Не превращать в receipt header. |
| Receipt v1 | Int32 version, operation/session/hash, count, actual before/after; общий WriteJournalIdentity/MatchesJournalIdentity, native scalar and target codec. |
| Notification v1 | Тот же identity layout с обязательным epoch, только изменённые адреса; один Write для stored bytes и recovery hash. Не смешивать с фактическим receipt. |
| Feed checkpoint v1 | 73-byte cursor body + 32-byte checksum; содержит tracking start/table/window/continuation, не operation/request receipt. Сохранить отдельным. |
| Native domain evidence | SMR root proof, act-extra-retained-links-v1, extra-deletion-v1 и ExtraOrderProof используют существующий bounded ComputeEvidence и native scalar codec; различаются набором и порядком полей. Не объединять domain tags/graphs. |
| JSON domain evidence | Общая default UTF-8 сериализация и SHA-256 у SqlActSignatureCommand.Digest и SupplierCostsFingerprint; прежний потоковый helper вынесен в SqlWriteFingerprint.ComputeJsonEvidence, обе точки делегируют ему. |
| Остальные SHA-256 | Excel plan/file integrity, trash confirmation token, PDF/file hashes, release integrity и legacy/deferred payloads имеют разные preimage/owners; не заменять binary/JSON протоколом по одному имени hash. |

[4bf50670](https://github.com/xBonkx/CsharpGMC/commit/4bf5067079f95be76ec4f032d95e2ca8f1d3c7b6): прежнее тело JSON Digest перенесено без изменения SHA256/Create, CryptoStream(Stream.Null), default JsonSerializer.Serialize и FlushFinalBlock. SupplierCostsFingerprint сохраняет generic IReadOnlyList<SupplierCost>, порядок, default options и uppercase hex; вместо полной UTF8 byte[] теперь streaming. Binary fingerprint до/после совпадает побайтно при удалении добавленного независимого JSON helper/import; versions, budgets, scalar tags, receipt and notification не изменялись. 12/12 статических сверок, четыре blob SHA сверены после публикации. В существующем SqlWriteFingerprintTests добавлена проверка с прежним SerializeToUtf8Bytes: пустая коллекция, Unicode/quotes/CRLF, decimal scale, 2500 suppliers, null/empty, order sensitivity и обе точки вызова. Новый тест не запускался (SDK отсутствует), поэтому R52.05 не повышается до полного DONE до выполнения regression. Context7 /dotnet/docs — UTF-16 code units, default typed JSON serialization; реальные SQL/schema/WPF проверки остаются R52.04/R65–76. DML, working DB, release, admission не менялись.

### R52.05 — единый bounded binary hash pipeline, 15.12.2026

Резерв [da015deb](https://github.com/xBonkx/CsharpGMC/commit/da015deb5f7098cabb29ff8c58791c5e7b9baef7). [05d93aae](https://github.com/xBonkx/CsharpGMC/commit/05d93aae604796f6551778e397a230c7b17cfab2), [9f460c66](https://github.com/xBonkx/CsharpGMC/commit/9f460c66249b59d4b47550d23418bd697c64ac8a): request fingerprint и native evidence теперь используют один private bounded streaming SHA-256 pipeline; static callbacks передают исходное состояние без capture запроса. Удалён второй путь создания BoundedHashStream/BinaryWriter и отдельный Finish; код полей v1/v2, scalar tags, порядок, лимит 16 MiB, length-before-finalization, disposal и JSON evidence неизменны. Форматы request, receipt, notification и checkpoint остаются различными по назначению. Context7 /dotnet/docs — BinaryWriter primitive serialization, lifetime и SHA256; документация общая, версия 10.0 отдельно не индексирована. [6075220b](https://github.com/xBonkx/CsharpGMC/commit/6075220b272c675b8b278b1c0c77a87a22c81ab9) расширяет прежний golden test (без нового Fact): независимый Python little-endian/UTF-16LE/GUID/SHA256 воспроизвёл прежний v1 135 bytes и v2 216 bytes с epoch/group/дополнительной dependency; оба digest закреплены в тесте. 11/11 адресных статических сверок опубликованных blobs, 2/2 независимых binary vectors; это не выполнение C#-тестов. SDK отсутствует, xUnit, включая JSON regression, и SQL/WPF не выполнены. R52.05 и родитель R52 остаются открыты; новых DML, DDL, запуска CI, рабочей БД, релиза или переключения нет.


### R52.05 — общий размер заголовка и bounded journal count, 15.12.2026

Резерв [d35bfdb0](https://github.com/xBonkx/CsharpGMC/commit/d35bfdb0bf3f0e1580ed5a63d56a240a658166d6), реализация [ba774599](https://github.com/xBonkx/CsharpGMC/commit/ba7745998def7d3eb30f131304da5765ddb1a03d). SqlWriteBinaryCodec.JournalHeaderSize считает тот же v1 layout (72 bytes receipt, 88 bytes notification включая epoch), обе меры используют его вместо отдельных констант. ReadJournalCount проверяет общий maxItems100000, exact submitted count для receipt и minimum bytes before allocating: 18 bytes на target (int32 entity + int64 ID + int32 length + минимум один UTF-16 code unit), плюс два scalar tags для receipt. Receipt intent всегда имеет >=1 target; notification допускает ноль. Проверка длины не заменяет exact identity, canonical scalar/target decode, duplicate/trailing checks; прежние EndOfStreamException для усечения и InvalidDataException для невозможного count сохранены, порядок ошибок для одновременно повреждённых полей может измениться. No-op notification и порядок байтов не изменены. 12/12 статических сверок кода/арифметики; существующий IdentityEpochTruncationUnknownVersionAndTrailingDataFailClosed дополнен forged count 100000 при коротком payload (EndOfStreamException) и 100001 (InvalidDataException). Context7 /dotnet/docs — BinaryReader primitive IO, MemoryStream length/position; точная версия 10.0 не индексирована. SDK отсутствует, C# golden/xUnit, SQL/WPF не выполнены, поэтому полный R52.05 и R52 открыты; claim освобождён. Рабочая БД, DDL, версия, release и admission не менялись.

### R52.05 — shared GUID wire primitives and fixed checkpoint buffer (15.12.2026, PARTIAL)

[Claim 80dbe0cc](https://github.com/xBonkx/CsharpGMC/commit/80dbe0cc8d33074d36d9c9896db0ea4b3498ee28), [code and existing regressions 15c3ba01](https://github.com/xBonkx/CsharpGMC/commit/15c3ba01725a4fed6caa21a7a6587dccd8dee4c5). Shared SqlWriteBinaryCodec.WriteGuid/ReadGuid now use 16-byte stack spans with the same default mixed-endian GUID layout as ToByteArray/new Guid(byte[]). Request v1/v2, journal identity, scalar tag 12 and checkpoint v1 use these same primitives. The reader uses ReadExactly (only binary primitives, no character decoder buffering in these call sites). Request field order, scalar tags, journal identity, payload limits and hashes are unchanged. Checkpoint keeps 73-byte body and 32-byte SHA256 trailer, writes directly into one fixed 105-byte payload and checks position before hashing; decode computes checksum into stack span, keeps fixed-time comparison and every version/continuation/cursor guard. No new SQL, queue or persisted format. Existing checkpoint and receipt tests expanded with mixed-endian GUIDs, independent legacy BinaryWriter body/hash comparison for complete/partial cursors, scalar byte order and truncation. 15/15 static source checks, 5/5 published blobs, 2/2 independent Python byte-layout models (not .NET execution): complete SHA256 d1ffa8146906fbd614f833b9e3aa61a844c9bfe81314dbdc86c5817c586387dc; partial 0ffe55612938b49445ff6534bfc6e98f762bf2e75fa0e5ddd743c26d63c7a34a. Context7 /dotnet/docs current docs: explicit binary representation, SHA256 static HashData and malformed text decoding limitations; target 10.0 not indexed. SDK absent in environment; xUnit (including prior JSON regression), SQL/WPF and actual allocation measurements not run. R52.05 remains open pending full equivalence verification; working DB/version/release unchanged.
