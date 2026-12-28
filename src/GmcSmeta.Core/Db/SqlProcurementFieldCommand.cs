using System.Data;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One field of an existing procurement row, or an explicitly atomic
/// group within the admitted route and the common transaction scope budget.
/// Order edits own the derived stage transition as well.
/// Same executor, FIFO, journal, exact receipt and local history as numeric edits.</summary>
public sealed class SqlProcurementFieldCommand : ISqlWriteAdapter
{
    public const int MaxPositions = SqlNoteWriteBatchAdapter.MaxPositions;
    // Owned procurement has a separate transport bound; the exact shared
    // scope budget still governs each complete command before dispatch.
    internal const int MaxOwnedPositions = SqlFeedSnapshot.MaxLargeRows;
    internal static int PositionLimit(bool owned) => owned ? MaxOwnedPositions : MaxPositions;
    internal const string FixtureKind = "fixture32_procurement_fields";
    internal string? FixtureNonce { get; }
    public SqlWriteIntent Intent { get; }
    public string Kind => Intent.Kind;
    public SqlProcurementField Field { get; }
    internal long ContractId => originals[0].ContractId;
    private readonly SqlProcurementFieldOriginal[] originals;
    private readonly SqlWriteScopePlan scope;
    private readonly SqlSupplierChoice[] supplierChoices;
    private readonly SqlSupplierRequestProof[] requestProof;
    private readonly bool materialSupplier;
    private readonly bool summaryLeaves;
    private readonly SummaryFactWitness[]? summaryFacts;
    private readonly bool materialInvoiceFact;
    private readonly SqlCostGroupOriginal? materialGroup;
    private readonly SqlCostGroupOriginal.SupplierTransition? supplierTransition;
    // The existing v2 expectation and request fingerprint bind this stricter
    // admission to the exact own receipt. SqlWriteUndoStep retains it on every inverse.
    private const string ComponentBatchEvidenceField = "material_supplier_component_batch";
    internal bool IsOrdinaryComponentSupplierBatch { get; }

    private SqlProcurementFieldCommand(SqlProcurementFieldOriginal[] originals, SqlWriteIntent intent,
        SqlSupplierChoice[]? choices = null, string? fixtureNonce = null,
        SqlSupplierRequestProof[]? requestProof = null, bool materialSupplier = false,
        SqlCostGroupOriginal? materialGroup = null, SqlCostGroupOriginal.SupplierTransition? supplierTransition = null,
        bool materialInvoiceFact = false, bool summaryLeaves = false,SummaryFactWitness[]? summaryFacts=null)
    {
        FixtureNonce = fixtureNonce;
        this.materialSupplier = materialSupplier;
        this.summaryLeaves = summaryLeaves;
        this.summaryFacts=summaryFacts;
        this.materialInvoiceFact = materialInvoiceFact;
        this.materialGroup = materialGroup;
        this.supplierTransition = supplierTransition;
        this.originals = originals; Intent = intent; Field = originals[0].Field;
        IsOrdinaryComponentSupplierBatch = intent.Expectations.Any(e => e.Target ==
            new SqlWriteTarget(SqlWriteEntity.Contract,originals[0].ContractId,ComponentBatchEvidenceField) &&
            Equals(e.Expected.Value,true));
        if (IsOrdinaryComponentSupplierBatch && (!materialSupplier || Field != SqlProcurementField.Supplier ||
            summaryLeaves || materialGroup is not null || supplierTransition is not null || summaryFacts is not null ||
            fixtureNonce is null || intent.AtomicGroupId is null || !OrdinaryComponentBatchShape(originals)))
            throw new SqlWriteDependencyException("Exact independent component supplier batch required.");
        supplierChoices = choices ?? [];
        this.requestProof = requestProof ?? [];
        var expanded = fixtureNonce is not null && materialSupplier && originals.Length > SqlPurchasePriceWriteCommand.MaxPositions;
        scope = new(originals.SelectMany(o => SqlPlainPositionRead.IdentityScopes(o.Identity))
            .Concat(originals.Where(o => o.LegalOwner is not null)
                .SelectMany(o => o.LegalOwner!.IdentityScopes(exclusiveContract: false)))
            .Concat(originals.Where(o => o.LegalOwner is not null).Select(o => new SqlWriteScopeRequest(
                new(SqlWriteEntity.Contract, o.ContractId, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared)))
            .Concat(originals.Select(o => o.NativeParentId).OfType<long>().Distinct().SelectMany(parent =>
                new[] { SqlWriteScopeRole.Structure, SqlWriteScopeRole.Membership, SqlWriteScopeRole.Identity }
                    .Select(role => new SqlWriteScopeRequest(new(SqlWriteEntity.Position, parent, role), SqlWriteLockMode.Shared))))
            .Concat(originals.Select(o => new SqlWriteScopeRequest(
                new(SqlWriteEntity.Procurement, o.ProcurementId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared)))
            .Concat(Field == SqlProcurementField.Supplier ? originals.Select(o => new SqlWriteScopeRequest(
                new(SqlWriteEntity.Contract, o.ContractId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive)) : [])
            .Concat(supplierChoices.Select(o => new SqlWriteScopeRequest(
                new(SqlWriteEntity.Supplier, o.Id, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared)))
            .Concat(intent.Expectations.Select(e => SqlPlainPositionRead.FieldScope(e.Target, SqlWriteLockMode.Shared)))
            .Concat(intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))),
            estimateColorSelection: false, financialSelection: expanded);
        SqlWriteScopeLocks.RequireDomainBudget(scope, financialSelection: expanded);
    }

    public static SqlProcurementFieldCommand Create(SqlProcurementFieldOriginal original,
        Guid operationId, Guid clientSessionId, string input, DateTime inputDay)
    {
        ArgumentNullException.ThrowIfNull(original);
        return CreateCore([original], operationId, clientSessionId,
            new Dictionary<long, string> { [original.PositionId] = input }, inputDay, null);
    }

    public static SqlProcurementFieldCommand CreateGroup(IEnumerable<SqlProcurementFieldOriginal> originals,
        Guid operationId, Guid clientSessionId, IReadOnlyDictionary<long, string> inputs, DateTime inputDay, Guid atomicGroupId)
    {
        ArgumentNullException.ThrowIfNull(originals);
        if (atomicGroupId == Guid.Empty) throw new ArgumentException("Explicit group identity required.", nameof(atomicGroupId));
        return CreateCore(originals.Take(MaxPositions + 1).ToArray(), operationId, clientSessionId, inputs, inputDay, atomicGroupId);
    }

    /// <summary>Assign a captured existing supplier (or clear with null).
    /// Creation of directory entries is intentionally not implicit.</summary>
    public static SqlProcurementFieldCommand AssignSupplier(IEnumerable<SqlProcurementFieldOriginal> originals,
        Guid operationId, Guid clientSessionId, SqlSupplierChoice? desired, Guid atomicGroupId)
    {
        ArgumentNullException.ThrowIfNull(originals);
        if (atomicGroupId == Guid.Empty) throw new ArgumentException("Explicit group identity required.", nameof(atomicGroupId));
        var rows = originals.Take(MaxPositions + 1).ToArray();
        if (rows.Any(o => o is null || o.Field != SqlProcurementField.Supplier))
            throw new ArgumentException("Exact supplier originals required.");
        return CreateCore(rows, operationId, clientSessionId, rows.ToDictionary(o => o.PositionId, _ => ""),
            default, atomicGroupId, supplierAssignment: true, desiredSupplier: desired);
    }

    internal static SqlProcurementFieldCommand CreateOwnedSchema32(string nonce, SqlProcurementFieldOriginal original,
        Guid operation, Guid session, string input, DateTime inputDay)
    {
        ArgumentNullException.ThrowIfNull(original);
        RequireNonce(nonce);
        return CreateCore([original], operation, session, new Dictionary<long, string> { [original.PositionId] = input },
            inputDay, null, fixtureNonce: nonce);
    }

    internal static bool IsMaterialInvoiceFactOriginal(SqlProcurementFieldOriginal original) =>
        original.Field == SqlProcurementField.FactCost && original.Identity.Schema32Fixture &&
        original.Identity.ParentId is null && original.NativeParentId is null &&
        original.LegalOwner is null && original.LegalBase is null && original.Companion is null;
    internal static bool IsMaterialComponentInvoiceFactOriginal(SqlProcurementFieldOriginal original) =>
        original.Field == SqlProcurementField.FactCost && original.Identity.Schema32Fixture &&
        original.Identity.ParentId is null && original.NativeParentId is > 0 &&
        original.LegalOwner is null && original.LegalBase is null && original.Companion is null;

    internal static SqlProcurementFieldCommand CreateOwnedMaterialInvoiceFactGroup(string nonce,
        SqlProcurementFieldOriginal[] rows, Guid operation, Guid session, string input,
        (string Name, string Unit) groupKey, Guid atomicGroupId)
    {
        RequireNonce(nonce);
        if (atomicGroupId == Guid.Empty)
            throw new ArgumentException("Exact invoice-fact group ID required.", nameof(atomicGroupId));
        var proof = SqlCostGroupOriginal.FromOwnedMaterialInvoiceFacts(rows, groupKey);
        return CreateCore(rows.ToArray(), operation, session, rows.ToDictionary(o => o.PositionId, _ => input),
            default, atomicGroupId, fixtureNonce: nonce, materialGroup: proof, materialInvoiceFact: true);
    }

    internal static SqlProcurementFieldCommand ClearOwnedSelectedMaterialFacts(string nonce,
        SqlProcurementFieldOriginal[] rows, Guid operation, Guid session)
    {
        RequireNonce(nonce);
        if (rows.Length is < 2 or > MaxPositions || rows.Any(row => row.DocumentLocked || row.LegalOutOfKp == true) ||
            !rows.All(IsMaterialInvoiceFactOriginal) && !rows.All(IsMaterialComponentInvoiceFactOriginal))
            throw new SqlWriteDependencyException("Выберите либо отдельные позиции, либо комплектующие неподписанного КП с существующей закупкой.");
        return CreateCore(rows.ToArray(), operation, session, rows.ToDictionary(o => o.PositionId, _ => ""),
            default, Guid.NewGuid(), fixtureNonce: nonce, materialInvoiceFact: true);
    }

    internal static SqlProcurementFieldCommand CreateOwnedMaterialInvoiceFact(string nonce,
        SqlProcurementFieldOriginal original, Guid operation, Guid session, string input)
    {
        ArgumentNullException.ThrowIfNull(original);
        RequireNonce(nonce);
        if (!IsMaterialInvoiceFactOriginal(original) && !IsMaterialComponentInvoiceFactOriginal(original))
            throw new SqlWriteDependencyException("Требуется исходный факт одиночной позиции или комплектующей независимого КП.");
        return CreateCore([original], operation, session, new Dictionary<long, string> { [original.PositionId] = input },
            default, null, fixtureNonce: nonce, materialInvoiceFact: true);
    }

    internal static SqlProcurementFieldCommand CreateOwnedSchema32Group(string nonce,
        IEnumerable<SqlProcurementFieldOriginal> originals, Guid operation, Guid session,
        IReadOnlyDictionary<long, string> inputs, DateTime inputDay, Guid atomicGroupId,
        bool preserveSheetOrderStage = false)
    {
        RequireNonce(nonce);
        ArgumentNullException.ThrowIfNull(originals);
        if (atomicGroupId == Guid.Empty) throw new ArgumentException("Explicit group identity required.", nameof(atomicGroupId));
        var rows = originals.Take(MaxOwnedPositions + 1).ToArray();
        if (preserveSheetOrderStage && rows.Any(r => r.Field != SqlProcurementField.OrderRef))
            throw new ArgumentException("Only a sheet order reference preserves its exact stage.");
        return CreateCore(rows, operation, session, inputs, inputDay, atomicGroupId, fixtureNonce: nonce,
            explicitValues: preserveSheetOrderStage ? row =>
                (SqlProcurementFieldPolicy.Prepare(row.Field, inputs[row.PositionId], inputDay), row.Companion!) : null);
    }

    internal static SqlProcurementFieldCommand AssignOwnedSchema32Supplier(string nonce,
        IEnumerable<SqlProcurementFieldOriginal> originals, Guid operation, Guid session,
        SqlSupplierChoice? desired, Guid atomicGroupId, string? sourceName = null)
    {
        RequireNonce(nonce);
        ArgumentNullException.ThrowIfNull(originals);
        if (atomicGroupId == Guid.Empty) throw new ArgumentException("Explicit group identity required.", nameof(atomicGroupId));
        var rows = originals.Take(MaxOwnedPositions + 1).ToArray();
        if (rows.Length is < 1 or > MaxOwnedPositions || rows.Any(o => o is null || o.Field != SqlProcurementField.Supplier))
            throw new ArgumentException("Exact bounded supplier originals required.");
        return CreateCore(rows, operation, session, rows.ToDictionary(o => o.PositionId, _ => ""),
            default, atomicGroupId, supplierAssignment: true, desiredSupplier: desired, fixtureNonce: nonce,
            explicitValues: sourceName is null ? null : row => (SqlWriteValue.From(desired?.Id),
                SqlProcurementFieldPolicy.DesiredCompanion(SqlProcurementField.Supplier, row.Companion!,
                    SqlWriteValue.From(desired?.Id), sourceName)));
    }

    // Materials' legacy SetSupplierBatch/ClearMaterialCells preserve source
    // on existing procurement rows. Do not apply the Buy pane's source rule.
    // Assign an existing supplier to a standalone independent KP component.
    // Explicit ordinary component-only batches require their own strict native
    // owner witness; the singleton and broader clear paths remain unchanged.
    internal static SqlProcurementFieldCommand AssignOwnedMaterialSupplier(string nonce,
        IEnumerable<SqlProcurementFieldOriginal> originals, Guid operation, Guid session,
        SqlSupplierChoice? desired, Guid atomicGroupId, IEnumerable<(string Name, string Unit)> groups,
        SqlCostGroupOriginal.SupplierTransition? supplierTransition = null, bool summarySingleton = false,
        IReadOnlyList<SummaryFactWitness>? exactFacts=null,bool ordinaryComponentBatch=false)
    {
        RequireNonce(nonce);
        ArgumentNullException.ThrowIfNull(originals);
        ArgumentNullException.ThrowIfNull(groups);
        if (atomicGroupId == Guid.Empty) throw new ArgumentException("Explicit group identity required.");
        var rows = originals.Take(MaxOwnedPositions + 1).ToArray();
        if (rows.Length is < 1 or > MaxOwnedPositions || rows.Any(o => o is null ||
            o.Field != SqlProcurementField.Supplier || o.Identity.ParentId is not null ||
            o.LegalOutOfKp == true))
            throw new SqlWriteDependencyException("Exact existing material supplier originals required.");
        var keys = groups.Take(rows.Length + 1).ToArray();
        if (ordinaryComponentBatch && (desired is null || keys.Length != 0 || supplierTransition is not null ||
            summarySingleton || exactFacts is not null || !OrdinaryComponentBatchShape(rows)))
            throw new SqlWriteDependencyException("Exact independent component supplier batch required.");
        if (!ordinaryComponentBatch && desired is not null && rows.Any(o => o.NativeParentId is not null) &&
            (rows.Length != 1 || rows[0].LegalOwner is not null || keys.Length != 0 || supplierTransition is not null))
            throw new SqlWriteDependencyException("Назначение поставщика доступно только отдельной комплектующей независимого КП.");
        if (summarySingleton && (rows.Length != 1 || rows[0].LegalOwner is not null ||
                rows[0].NativeParentId is not null || keys.Length != 0 || supplierTransition is not null))
            throw new SqlWriteDependencyException("Сводная допускает только одну независимую строку КП.");
        var proof = keys.Length == 0 ? null : SqlCostGroupOriginal.FromOwnedMaterialSuppliers(rows, keys);
        if (proof is not null && supplierTransition is not null)
            throw new SqlWriteDependencyException("Требуется одна исходная группа поставщиков.");
        supplierTransition?.RequireTargets(rows, desired);
        return CreateCore(rows, operation, session, rows.ToDictionary(o => o.PositionId, _ => ""),
            default, atomicGroupId, supplierAssignment: true, desiredSupplier: desired, fixtureNonce: nonce,
            explicitValues: row => (SqlWriteValue.From(desired?.Id), row.Companion!),
            materialSupplier: true, materialGroup: proof, supplierTransition: supplierTransition, summaryLeaves: summarySingleton,
            exactFacts:exactFacts, ordinaryComponentBatch:ordinaryComponentBatch);
    }

    // Explicit, ungrouped Summary rows only. Group headings, components and
    // absent procurement need different evidence, not a series of single writes.
    internal static SqlProcurementFieldCommand AssignOwnedSummarySupplierSelection(string nonce,
        IEnumerable<SqlProcurementFieldOriginal> originals, Guid operation, Guid session,
        SqlSupplierChoice? desired, Guid atomicGroupId,
        IReadOnlyList<(string Name, string Unit)>? sameGroups = null,IReadOnlyList<SummaryFactWitness>? exactFacts=null)
    {
        RequireNonce(nonce);
        ArgumentNullException.ThrowIfNull(originals);
        var rows = originals.Take(MaxOwnedPositions + 1).ToArray();
        if (rows.Length > MaxOwnedPositions)
            throw new SqlWriteDependencyException($"Поставщика можно назначить не более чем {MaxOwnedPositions} позициям за одну операцию.");
        if (atomicGroupId == Guid.Empty || rows.Length < 2 ||
            rows.Any(row => row is null || row.Field != SqlProcurementField.Supplier ||
                row.Identity.ParentId is not null || row.NativeParentId is not null || row.LegalOutOfKp == true ||
                row.LegalOwner is not null || row.LegalBase is not null || row.DocumentLocked ||
                row.Identity.Form.Value is not ("" or "kp")))
            throw new SqlWriteDependencyException("Требуются отдельные строки независимого КП с существующей закупкой.");
        return CreateCore(rows, operation, session, rows.Select(row => row.PositionId).Distinct().ToDictionary(id => id, _ => ""),
            default, atomicGroupId, supplierAssignment: true, desiredSupplier: desired, fixtureNonce: nonce,
            explicitValues: row => (SqlWriteValue.From(desired?.Id), row.Companion!),
            materialSupplier: true, summaryLeaves: true,
            materialGroup: sameGroups is null ? null : SqlCostGroupOriginal.FromOwnedMaterialSuppliers(rows, sameGroups),exactFacts:exactFacts);
    }

    // The order dialog specifies stage and source explicitly, unlike inline
    // order/supplier editing. Keep the same native companion CAS and DML.
    internal static SqlProcurementFieldCommand CreateOwnedOrderPart(string nonce,
        SqlProcurementFieldOriginal[] originals, Guid operation, Guid session, Guid group,
        SqlProcurementField field, string? orderRef, string? stage,
        bool setSupplier, SqlSupplierChoice? supplier, string? source)
    {
        RequireNonce(nonce);
        if (group == Guid.Empty || originals.Length is < 1 or > MaxOwnedPositions ||
            originals.Any(o => o is null || o.Field != field) ||
            field is not (SqlProcurementField.OrderRef or SqlProcurementField.Supplier) ||
            source is not (null or "shop" or "buy"))
            throw new ArgumentException("Exact order dialog originals required.");
        var assign = field == SqlProcurementField.Supplier;
        return CreateCore(originals.ToArray(), operation, session,
            originals.ToDictionary(o => o.PositionId, _ => ""), default, group,
            supplierAssignment: assign, desiredSupplier: assign && setSupplier ? supplier : null,
            fixtureNonce: nonce, explicitValues: row =>
            {
                if (!assign)
                    return (orderRef is null ? row.Value :
                        SqlProcurementFieldPolicy.Prepare(SqlProcurementField.OrderRef, orderRef, default),
                        stage is null ? row.Companion! :
                        SqlProcurementFieldPolicy.Prepare(SqlProcurementField.Stage, stage, default));
                var desired = setSupplier ? SqlWriteValue.From(supplier?.Id) : row.Value;
                var companion = source is not null ? SqlWriteValue.From(source) :
                    stage is "shop_queued" or "shop_work" ? SqlWriteValue.From("shop") :
                    setSupplier && supplier is not null ?
                        SqlProcurementFieldPolicy.DesiredCompanion(field, row.Companion!, desired, supplier.Name) :
                        row.Companion!;
                return (desired, companion);
            });
    }

    // Supplier request uses the existing OrderRef+stage mutation and its
    // normal inverse; source evidence is immutable and part of the journal key.
    internal static SqlProcurementFieldCommand CreateOwnedSupplierRequest(string nonce,
        SqlServerProcurement.ScopedBuySnapshot basis, IReadOnlyList<SqlServerProcurement.BuyRow> rows,
        Guid operation, Guid session, Guid group, string requestNumber)
    {
        // An oversized document may still carry a bounded, reviewed native
        // subset. Never mark only the matching prefix of a supplier request.
        if (!basis.WriteScope || rows.Count is < 1 or > MaxOwnedPositions ||
            (!basis.ProjectionAdmitted && basis.ReviewedRows is null) ||
            basis.ReviewedRows is { } reviewed && rows.Any(row =>
                row.ProcurementId is not long id || !reviewed.Includes(row.PositionId, id)))
            throw new SqlWriteDependencyException("Для отметки всей заявки подготовьте к редактированию все её позиции.");
        return CreateOwnedSupplierRequest(nonce, new ProcurementRequestPlanner.OwnedRequestOriginals(
            basis.ContractId, basis.Cursor, basis.Originals), rows, operation, session, group, requestNumber);
    }

    internal static SqlProcurementFieldCommand CreateOwnedSupplierRequest(string nonce,
        ProcurementRequestPlanner.OwnedRequestOriginals basis, IReadOnlyList<SqlServerProcurement.BuyRow> rows,
        Guid operation, Guid session, Guid group, string requestNumber)
    {
        RequireNonce(nonce);
        if(group==Guid.Empty || rows.Count is <1 or >MaxOwnedPositions ||
            rows.Select(r=>r.PositionId).Distinct().Count()!=rows.Count || basis.Cursor.IsPartial)
            throw new SqlWriteDependencyException("Заявка требует точного допустимого пакета закупок.");
        var proof=rows.Select(SqlSupplierRequestProof.Capture).ToArray();
        if(proof.Select(p=>p.Native.SupplierId).Distinct().Count()!=1 ||
            proof.Select(p=>p.Supplier).Distinct(StringComparer.Ordinal).Count()!=1)
            throw new SqlWriteDependencyException("Заявка должна относиться к одному поставщику.");
        var originals=new SqlProcurementFieldOriginal[rows.Count];
        for(var i=0;i<rows.Count;i++)
        {
            var row=rows[i];
            var p=proof[i];
            if(!basis.Originals.TryGetValue((row.PositionId,SqlProcurementField.OrderRef),out var order) ||
                !basis.Originals.TryGetValue((row.PositionId,SqlProcurementField.Supplier),out var supplier) ||
                order.ProcurementId!=p.ProcurementId || supplier.ProcurementId!=p.ProcurementId ||
                order.ContractId!=basis.ContractId || supplier.ContractId!=basis.ContractId ||
                order.ProtocolEpoch!=basis.Cursor.ProtocolEpoch || supplier.ProtocolEpoch!=basis.Cursor.ProtocolEpoch ||
                !order.Value.Equals(SqlWriteValue.From(row.OrderRef)) || !Equals(order.Stage,SqlWriteValue.From(row.Stage)) ||
                !supplier.Value.Equals(SqlWriteValue.From(p.Native.SupplierId)) ||
                !Equals(supplier.Companion,SqlWriteValue.From(p.Source)) || supplier.SupplierName!=p.Supplier ||
                order.Identity.SystemId!=p.SystemId ||
                !order.Identity.Name.Equals(SqlWriteValue.From(p.Name)) ||
                !order.Identity.Unit.Equals(SqlWriteValue.From(p.Unit)))
                throw new SqlWriteDependencyException("Исходные строки заявки отличаются от показанных закупок.");
            originals[i]=order;
        }
        var reference=SqlProcurementFieldPolicy.Prepare(SqlProcurementField.OrderRef,
            "Заявка №"+(string.IsNullOrWhiteSpace(requestNumber)?"б/н":requestNumber.Trim()),default);
        var stage=SqlWriteValue.From("ordered");
        return CreateCore(originals,operation,session,originals.ToDictionary(o=>o.PositionId,_=>""),default,group,
            fixtureNonce:nonce,explicitValues:_=>(reference,stage),requestProof:proof);
    }

    private static void RequireNonce(string nonce)
    {
        if (!Guid.TryParseExact(nonce, "N", out _))
            throw new InvalidOperationException("Exact owned fixture nonce required.");
    }

    private static SqlProcurementFieldCommand CreateCore(SqlProcurementFieldOriginal[] rows,
        Guid operationId, Guid clientSessionId, IReadOnlyDictionary<long, string> inputs, DateTime day, Guid? group,
        bool supplierAssignment = false, SqlSupplierChoice? desiredSupplier = null, string? fixtureNonce = null,
        Func<SqlProcurementFieldOriginal, (SqlWriteValue Value, SqlWriteValue Companion)>? explicitValues = null,
        SqlSupplierRequestProof[]? requestProof = null, bool materialSupplier = false,
        SqlCostGroupOriginal? materialGroup = null, SqlCostGroupOriginal.SupplierTransition? supplierTransition = null,
        bool materialInvoiceFact = false, bool summaryLeaves = false,IReadOnlyList<SummaryFactWitness>? exactFacts=null,
        bool ordinaryComponentBatch=false)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (rows.Length < 1 || rows.Length > PositionLimit(fixtureNonce is not null) ||
            rows.Any(o => o is null || o.Identity.Schema32Fixture != (fixtureNonce is not null)) ||
            rows.Select(o => o.PositionId).Distinct().Count() != rows.Length ||
            rows.Select(o => o.ProcurementId).Distinct().Count() != rows.Length ||
            rows.Select(o => o.ProtocolEpoch).Distinct().Count() != 1 ||
            rows.Select(o => o.ContractId).Distinct().Count() != 1 ||
            rows.Select(o => o.Field).Distinct().Count() != 1 ||
            inputs.Count != rows.Length || rows.Any(o => !inputs.ContainsKey(o.PositionId)))
            throw new ArgumentException("Exact bounded group of existing procurement originals required.");
        Array.Sort(rows, (a, b) => a.ProcurementId.CompareTo(b.ProcurementId));
        var field = rows[0].Field;
        if (exactFacts is not null && (!materialSupplier ||
            (!summaryLeaves && materialGroup is null && supplierTransition is null) ||
            !SqlMaterialSupplierCreateCommand.FitsFactReassignmentScope(rows.Length)))
            throw new SqlWriteDependencyException("Недоступен полный исходный состав фактических закупок.");
        var facts=ExactSummaryFacts(rows,exactFacts, allowLegal: !summaryLeaves);
        if (SqlProcurementFieldPolicy.IsScreenDetail(field) && fixtureNonce is null)
            throw new InvalidOperationException("Details require owned procurement admission.");
        if (supplierAssignment != (field == SqlProcurementField.Supplier) ||
            desiredSupplier is not null && desiredSupplier.ProtocolEpoch != rows[0].ProtocolEpoch)
            throw new ArgumentException("Supplier choice does not match the captured protocol.");
        if (materialSupplier && desiredSupplier is not null && rows.Any(o => o.DocumentLocked))
            throw new SqlWriteDependencyException("Подписанный документ: назначение поставщика недоступно, только очистка.");
        var choices = new Dictionary<long, SqlSupplierChoice>();
        void AddChoice(SqlSupplierChoice choice)
        {
            if (choices.TryGetValue(choice.Id, out var before) && before.Name != choice.Name)
                throw new ArgumentException("Conflicting supplier originals.");
            choices[choice.Id] = choice;
        }
        if (desiredSupplier is not null) AddChoice(desiredSupplier);
        foreach(var p in requestProof ?? []) AddChoice(new(p.Native.SupplierId!.Value,p.Supplier,rows[0].ProtocolEpoch));
        var hasStage = SqlProcurementFieldPolicy.HasCompanion(field);
        // SqlWriteIntent enumerates changes before supplier dependencies.
        // Prepare each row once, charging its payload before moving onward.
        IEnumerable<SqlWriteChange> PreparedChanges()
        {
            foreach (var row in rows)
            {
                if (supplierAssignment && row.Value.Value is long oldId)
                    AddChoice(new(oldId, row.SupplierName!, row.ProtocolEpoch));
                var explicitValue = explicitValues?.Invoke(row);
                var desired = explicitValue?.Value ?? (supplierAssignment ? SqlWriteValue.From(desiredSupplier?.Id) :
                    SqlProcurementFieldPolicy.Prepare(field, inputs[row.PositionId], day));
                yield return new(row.Target(SqlProcurementFieldPolicy.Column(field)), row.Value, desired);
                if (hasStage)
                    yield return new(row.Target(SqlProcurementFieldPolicy.CompanionColumn(field)!), row.Companion!,
                        explicitValue?.Companion ?? SqlProcurementFieldPolicy.DesiredCompanion(field, row.Companion!, desired, desiredSupplier?.Name));
            }
        }
        var intent = new SqlWriteIntent(operationId, clientSessionId,
            fixtureNonce is not null ? FixtureKind : SqlProcurementFieldPolicy.Kind(field), PreparedChanges(),
            rows.SelectMany(o => o.Dependencies()).Concat(choices.Values.Select(c =>
                new SqlWriteExpectation(new(SqlWriteEntity.Supplier, c.Id, "name"), SqlWriteValue.From(c.Name))))
                .Concat((requestProof ?? []).SelectMany(p=>p.Dependencies()))
                .Concat((materialGroup?.Evidence ?? supplierTransition?.Evidence) is { } groupEvidence ? [groupEvidence] : [])
                .Concat(materialSupplier ? new[] { new SqlWriteExpectation(new(SqlWriteEntity.Contract,
                    rows[0].ContractId, "material_supplier"), SqlWriteValue.From(true)) } : [])
                .Concat(ordinaryComponentBatch ? new[] {new SqlWriteExpectation(new(SqlWriteEntity.Contract,
                    rows[0].ContractId,ComponentBatchEvidenceField),SqlWriteValue.From(true))} : [])
                .Concat(summaryLeaves ? rows.Select(row => new SqlWriteExpectation(new(SqlWriteEntity.Position,
                    row.PositionId, "summary_supplier_leaf"), SqlWriteValue.From(true))) : [])
                .Concat(facts is null ? [] : facts.Select(f=>new SqlWriteExpectation(
                    new(SqlWriteEntity.Procurement,f.ProcurementId,"cost_price"),SqlWriteValue.From(f.Value)))),
            group, rows[0].ProtocolEpoch);
        return new(rows, intent, choices.Values.OrderBy(c => c.Id).ToArray(), fixtureNonce, requestProof, materialSupplier, materialGroup, supplierTransition, materialInvoiceFact, summaryLeaves,facts);
    }

    internal static (SqlWriteChange Value, SqlWriteChange? Stage) Changes(SqlWriteIntent intent,
        SqlProcurementFieldOriginal original, int index)
    {
        var hasStage = SqlProcurementFieldPolicy.HasCompanion(original.Field);
        var first = SqlProcurementFieldPolicy.CompanionFirst(original.Field);
        var value = intent.Changes[index * (hasStage ? 2 : 1) + (first ? 1 : 0)];
        var stage = hasStage ? intent.Changes[index * 2 + (first ? 0 : 1)] : null;
        if (value.Target != original.Target(SqlProcurementFieldPolicy.Column(original.Field)) ||
            stage is not null && stage.Target != original.Target(SqlProcurementFieldPolicy.CompanionColumn(original.Field)!))
            throw new InvalidOperationException("Procurement target order mismatch.");
        return (value, stage);
    }

    public SqlProcurementFieldCommand CreateInverse(Guid ownerSession, SqlWriteExecutionResult result, Guid operationId)
        => CreateInverse(ownerSession, result, operationId, allowUnchanged: false);

    internal SqlProcurementFieldCommand CreateInverse(Guid ownerSession, SqlWriteExecutionResult result, Guid operationId, bool allowUnchanged)
    {
        var step = SqlWriteUndoStep.FromConfirmed(ownerSession, Intent, result, allowUnchanged);
        var advanced = AdvanceConfirmed(ownerSession, result);
        var inverse = step.CreateInverse(operationId,
            FixtureNonce is not null ? FixtureKind : SqlProcurementFieldPolicy.Kind(Field, history: true));
        var reverse = supplierTransition?.Reverse();
        if (reverse is not null)
            inverse = new SqlWriteIntent(inverse.OperationId, inverse.ClientSessionId, inverse.Kind, inverse.Changes,
                inverse.Expectations.Where(e => e.Target != reverse.Evidence.Target).Append(reverse.Evidence),
                inverse.AtomicGroupId, inverse.ProtocolEpoch);
        return new(advanced, inverse, supplierChoices, FixtureNonce, requestProof, materialSupplier, materialGroup, reverse, materialInvoiceFact, summaryLeaves,summaryFacts);
    }

    // One exact receipt advancement for display, history and grouped inputs.
    // No fresh SQL read, even for an unchanged companion or NULL value.
    internal SqlProcurementFieldOriginal[] AdvanceConfirmed(Guid ownerSession, SqlWriteExecutionResult result)
    {
        var receipt = SqlWriteReceipt.RequireConfirmed(ownerSession, Intent, result);
        var advanced = new SqlProcurementFieldOriginal[originals.Length];
        var hasStage = SqlProcurementFieldPolicy.HasCompanion(Field);
        var first = SqlProcurementFieldPolicy.CompanionFirst(Field);
        for (var i = 0; i < advanced.Length; i++)
        {
            var (value, stage) = Changes(Intent, originals[i], i);
            var actual = receipt.Changes[i * (hasStage ? 2 : 1) + (first ? 1 : 0)];
            var actualStage = hasStage ? receipt.Changes[i * 2 + (first ? 0 : 1)] : null;
            if (actual.Target != value.Target || !actual.Before.Equals(value.Expected) || !actual.After.Equals(value.Desired) ||
                stage is not null && (actualStage!.Target != stage.Target ||
                    !actualStage.Before.Equals(stage.Expected) || !actualStage.After.Equals(stage.Desired)))
                throw new InvalidOperationException("Procurement receipt original mismatch.");
            advanced[i] = originals[i].WithConfirmed(actual.After, actualStage?.After,
                Field == SqlProcurementField.Supplier && actual.After.Value is long id ? supplierChoices.Single(c => c.Id == id).Name : null);
        }
        return advanced;
    }

    internal IEnumerable<long> PositionIds => originals.Select(o => o.PositionId);
    // Explicit native existing-procurement Summary assignment only. A Materials
    // group transition, first INSERT, directory creation or invoice has a different proof.
    internal bool IsOwnedSummarySupplier => FixtureNonce is not null && materialSupplier && summaryLeaves &&
        supplierTransition is null && Field==SqlProcurementField.Supplier;
    internal bool IsSingleOrdinaryMaterialInput => (materialInvoiceFact || materialSupplier) &&
        FixtureNonce is not null && !summaryLeaves && materialGroup is null && supplierTransition is null &&
        originals is [{LegalOwner:null,LegalBase:null,NativeParentId:null,MaterialCompanyId:null,DocumentLocked:false,
            Identity:{Schema32Fixture:true,ParentId:null,StageSourceId:null,Form.Value:"" or "kp"}}];
    // Only the procurement fields that this request/material command wrote
    // are read for the estimate owner's ACK. Native ownership remains exact.
    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadRequestReceiptValues(
        SqlConnection connection, SqlTransaction transaction, long contractId, CancellationToken token) =>
        ReadRequestReceiptValues(connection,transaction,contractId,token,out _);

    private IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> ReadRequestReceiptValues(
        SqlConnection connection,SqlTransaction transaction,long contractId,CancellationToken token,
        out IReadOnlyList<SqlProcurementFieldOriginal>? native,Action<SqlProcurementFieldOriginal>? capturePeer=null)
    {
        native=null;
        if (!(requestProof.Length != 0 && Field == SqlProcurementField.OrderRef ||
                materialSupplier && Field == SqlProcurementField.Supplier || materialInvoiceFact) ||
            ContractId != contractId || FixtureNonce is null)
            throw new SqlWriteDependencyException("Требуется исходная операция заявки, поставщика материалов или факта по счёту.");
        token.ThrowIfCancellationRequested();
        IReadOnlyList<SqlProcurementFieldOriginal>? current=null;
        bool soleDirectoryChoiceRead=false;
        if(capturePeer is not null && IsSingleOrdinaryMaterialInput && transaction.IsolationLevel==IsolationLevel.Snapshot)
        {
            // Same single physical row and the same two typed decoders as opening.
            // The invoice mask can omit a fact even when the supplier is writable.
            try
            {
                var roles=SqlProcurementFeedProjection.CaptureEligibleOwned(connection,transaction,contractId,
                    [originals[0].PositionId],token,new(),SqlPositionFeedFields.Supplier|SqlPositionFeedFields.FactCost,materialSupplier:true);
                if(roles.SingleOrDefault(r=>r.Field==Field) is {} selected)
                {
                    current=[selected];
                    if(roles.SingleOrDefault(r=>r.Field!=Field) is {} peer)
                    {
                        capturePeer(peer);
                        // The supplier operand already selected dbo.suppliers.name by this
                        // physical ID. A cleared/previous or second choice still needs SQL.
                        soleDirectoryChoiceRead=materialSupplier && supplierChoices is [var choice] &&
                            selected.Value.Value is long id && selected.ProtocolEpoch==choice.ProtocolEpoch &&
                            choice.MatchesNative(id,selected.SupplierName);
                    }
                }
            }
            catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException or ArgumentException or OverflowException)
            { /* An optional peer cannot invalidate the native receipt for the actual field. */ }
        }
        current ??= SqlProcurementFieldOriginal.ReadCurrent(connection, transaction,
            originals.Select(o => (o.ContractId, o.PositionId)).ToArray(), Field, schema32Fixture: true,
            materialSupplier: materialSupplier || materialInvoiceFact, materialInvoiceFact: materialInvoiceFact);
        RequireSummaryLeaves(connection, transaction, token);
        RequireOrdinaryComponentBatch(connection,transaction,token);
        if (materialSupplier)
        {
            if(!soleDirectoryChoiceRead)SqlSupplierChoice.RequireCurrent(connection, transaction, supplierChoices);
            if (materialGroup is not null) materialGroup.RequireCurrent(connection, transaction);
            supplierTransition?.RequireCurrent(connection, transaction, after: true, token);
        }
        else if (materialInvoiceFact) materialGroup?.RequireCurrent(connection, transaction);
        var actual = new Dictionary<SqlWriteTarget, SqlWriteValue>();
        for (var i = 0; i < originals.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var before = originals[i];
            var now = current[i];
            if (!before.SameOwnership(now) || materialInvoiceFact &&
                !IsMaterialInvoiceFactOriginal(now) && !IsMaterialComponentInvoiceFactOriginal(now))
                throw new SqlWriteDependencyException(materialInvoiceFact ? "Изменилась принадлежность факта по счёту." : materialSupplier ?
                    "Изменилась принадлежность поставщика материалов." : "Изменился исходный состав заявки.");
            actual.Add(now.Target(SqlProcurementFieldPolicy.Column(Field)), now.Value);
            if (SqlProcurementFieldPolicy.CompanionColumn(Field) is { } companion)
                actual.Add(now.Target(companion), now.Companion ??
                    throw new SqlWriteDependencyException("Не подтверждён связанный реквизит закупки."));
        }
        native=current;
        return actual;
    }

    // The standalone and mixed Materials ACK use the same bounded native reader.
    // The caller has already confirmed COMMIT; a receipt alone cannot establish
    // the current procurement owner, membership or terminal NULL/zero value.
    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>? ReadOwnedMaterialReceiptValues(
        SqlConnection connection, SqlTransaction transaction, long contractId, string nonce, Guid epoch,
        Guid session, SqlWriteReceipt receipt, CancellationToken token) =>
        ReadOwnedMaterialReceiptValues(connection,transaction,contractId,nonce,epoch,session,receipt,token,out _);

    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>? ReadOwnedMaterialReceiptValues(
        SqlConnection connection,SqlTransaction transaction,long contractId,string nonce,Guid epoch,Guid session,
        SqlWriteReceipt receipt,CancellationToken token,
        out IReadOnlyList<(SqlProcurementFieldOriginal Before,SqlProcurementFieldOriginal After)>? summaryNative,
        Action<SqlProcurementFieldOriginal>? capturePeer=null) =>
        ReadOwnedMaterialReceiptValuesCore(connection,transaction,contractId,nonce,epoch,session,receipt,token,out summaryNative,transition:false,capturePeer:capturePeer);

    // A material supplier regroup still requires its complete retained
    // publication proof; expose only the same exact native terminal reader.
    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>? ReadOwnedMaterialTransitionReceiptValues(
        SqlConnection connection,SqlTransaction transaction,long contractId,string nonce,Guid epoch,Guid session,
        SqlWriteReceipt receipt,CancellationToken token,
        out IReadOnlyList<(SqlProcurementFieldOriginal Before,SqlProcurementFieldOriginal After)>? native) =>
        ReadOwnedMaterialReceiptValuesCore(connection,transaction,contractId,nonce,epoch,session,receipt,token,out native,transition:true);

    private IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>? ReadOwnedMaterialReceiptValuesCore(
        SqlConnection connection,SqlTransaction transaction,long contractId,string nonce,Guid epoch,Guid session,
        SqlWriteReceipt receipt,CancellationToken token,
        out IReadOnlyList<(SqlProcurementFieldOriginal Before,SqlProcurementFieldOriginal After)>? summaryNative,bool transition,
        Action<SqlProcurementFieldOriginal>? capturePeer=null)
    {
        summaryNative=null;
        if(transition ? !materialSupplier || supplierTransition is null : supplierTransition is not null)return null;
        try
        {
            IReadOnlyList<SqlProcurementFieldOriginal>? actual=null;
            var verified=MatchOwnedMaterialReceiptCore(contractId,nonce,epoch,session,receipt,
                ()=>ReadRequestReceiptValues(connection,transaction,contractId,token,out actual,capturePeer));
            if(verified is not null && actual is not null && actual.Count==originals.Length)
                summaryNative=originals.Zip(actual,(before,after)=>(Before:before,After:after)).ToArray();
            return verified;
        }
        catch (SqlWriteDependencyException) { return null; }
    }

    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>? MatchOwnedMaterialReceipt(
        long contractId, string nonce, Guid epoch, Guid session, SqlWriteReceipt receipt,
        Func<IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>> readCurrent)
    {
        // The general receipt consumer cannot admit a supplier transition.
        if (supplierTransition is not null) return null;
        return MatchOwnedMaterialReceiptCore(contractId,nonce,epoch,session,receipt,readCurrent);
    }

    private IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>? MatchOwnedMaterialReceiptCore(
        long contractId,string nonce,Guid epoch,Guid session,SqlWriteReceipt receipt,
        Func<IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>> readCurrent)
    {
        if ((!materialInvoiceFact && !materialSupplier) || ContractId != contractId || FixtureNonce != nonce ||
            Intent.ProtocolEpoch != epoch || Intent.ClientSessionId != session || receipt.ClientSessionId != session ||
            Intent.OperationId != receipt.OperationId || Intent.RequestFingerprint != receipt.RequestFingerprint ||
            !receipt.Changes.SequenceEqual(Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))) return null;
        var current = readCurrent();
        return current.Count == receipt.Changes.Count && receipt.Changes.All(change =>
            current.TryGetValue(change.Target, out var value) && change.After.Equals(value)) ? current : null;
    }

    internal SqlCostGroupOriginal.SupplierTransition? MaterialSupplierTransition => supplierTransition;
    internal bool IsOwnedLargeMaterialSupplier => FixtureNonce is not null && materialSupplier &&
        originals.Length > SqlPurchasePriceWriteCommand.MaxPositions;

    internal bool MatchesMaterialSupplierPublication(CostMaterialsData data,
        IReadOnlyDictionary<long, SqlProcurementFieldOriginal> current,
        IReadOnlyDictionary<long, SqlMaterialSupplierAbsence> absent, Guid epoch, SqlWriteReceipt receipt, CancellationToken token)
    {
        if (supplierTransition is null || receipt.OperationId != Intent.OperationId ||
            receipt.RequestFingerprint != Intent.RequestFingerprint ||
            !supplierTransition.MatchesPublished(data, current, absent, epoch, token)) return false;
        foreach (var before in originals)
        {
            token.ThrowIfCancellationRequested();
            if (!current.TryGetValue(before.PositionId, out var now) || !before.SameOwnership(now)) return false;
            var supplier = SqlWriteReceipt.FindTarget(Intent, now.Target(SqlProcurementFieldPolicy.Column(Field)));
            var companion = SqlWriteReceipt.FindTarget(Intent, now.Target(SqlProcurementFieldPolicy.CompanionColumn(Field)!));
            if (supplier < 0 || companion < 0 || !receipt.Changes[supplier].After.Equals(now.Value) ||
                !receipt.Changes[companion].After.Equals(now.Companion)) return false;
        }
        return true;
    }

    internal (long ProcurementId, long PositionId)[] ReadbackKeys() =>
        originals.Select(o => (o.ProcurementId, o.PositionId)).ToArray();

    internal string DesiredInput(long positionId)
    {
        var index = Array.FindIndex(originals, o => o.PositionId == positionId);
        if (index < 0) throw new ArgumentOutOfRangeException(nameof(positionId));
        var (change, _) = Changes(Intent, originals[index], index);
        var supplier = Field == SqlProcurementField.Supplier && change.Desired.Value is long id
            ? supplierChoices.Single(c => c.Id == id).Name : null;
        return SqlProcurementFieldOriginal.FormatInput(Field, change.Desired, supplier);
    }

    private void RequireSummaryLeaves(SqlConnection connection, SqlTransaction transaction, CancellationToken token)
    {
        if (summaryFacts is null && !summaryLeaves && !(materialSupplier && (materialGroup is not null || supplierTransition is not null) &&
            originals.All(row => row.LegalOwner is null && row.NativeParentId is null && !row.DocumentLocked))) return;
        RequireSummaryLeafSelection(connection, transaction, originals.Select(row => row.PositionId).ToArray(), token, summaryLeaves,summaryFacts);
    }

    internal readonly record struct SummaryFactWitness(long PositionId,long ProcurementId,double? Value);

    // Bind every selected, existing physical procurement (including NULL
    // and real zero) to the same frozen published fact. A new-name operation
    // and the existing-ID/clear operation use exactly this proof.
    internal static bool IsLegalSupplierRoot(SqlProcurementFieldOriginal row) =>
        row.LegalOwner is { Schema32Fixture: true, Kind: "main" or "dop", Locked: false,
            StageOf: null, AgreementId: > 0, AgreementVersion.Length: > 0 } owner &&
        owner.Form == row.Identity.Form.Value as string && row.NativeParentId is null &&
        !row.DocumentLocked && row.LegalOutOfKp != true && row.Identity.StageSourceId is null;

    internal static SummaryFactWitness[]? ExactSummaryFacts(IReadOnlyCollection<SqlProcurementFieldOriginal> rows,
        IReadOnlyList<SummaryFactWitness>? exactFacts, bool allowLegal = false)
    {
        if (exactFacts is null) return null;
        var ordered=rows.OrderBy(r=>r.PositionId).ToArray();
        var facts=exactFacts.OrderBy(f=>f.PositionId).ToArray();
        if (facts.Length!=ordered.Length || !facts.Any(f=>f.Value.HasValue) ||
            facts.Where((f,i)=>f.PositionId!=ordered[i].PositionId || f.ProcurementId!=ordered[i].ProcurementId ||
                f.Value is double value && !double.IsFinite(value)).Any() ||
            ordered.Any(r=>r is not {Field:SqlProcurementField.Supplier,Identity.Schema32Fixture:true,Identity.ParentId:null,
                Identity.StageSourceId:null,NativeParentId:null,DocumentLocked:false} ||
                r.LegalOutOfKp==true || !(r.LegalOwner is null && r.LegalBase is null && r.Identity.Form.Value is ("" or "kp") ||
                    allowLegal && IsLegalSupplierRoot(r))))
            throw new SqlWriteDependencyException("Не подтверждён точный исходный факт всех существующих закупок.");
        return facts;
    }

    internal void RequireSummaryFactSnapshot(SqlConnection connection,SqlTransaction transaction,CancellationToken token)
    {
        if (summaryFacts is null) return;
        SqlFeedSnapshot.RequireSnapshot(connection,transaction);
        materialGroup?.RequireCurrent(connection,transaction);
        RequireSummaryLeaves(connection,transaction,token);
    }

    internal static void RequireSummaryLeafSelection(SqlConnection connection, SqlTransaction transaction,
        IReadOnlyList<long> positions, CancellationToken token, bool requireLeaves = true,
        IReadOnlyList<SummaryFactWitness>? exactFacts=null)
    {
        if(exactFacts is not null && (exactFacts.Count!=positions.Count ||
            !exactFacts.Select(f=>f.PositionId).Order().SequenceEqual(positions.Order()) ||
            exactFacts.Any(f=>f.ProcurementId<=0 || f.Value is double value && !double.IsFinite(value)) ||
            exactFacts.Select(f=>f.ProcurementId).Distinct().Count()!=exactFacts.Count))
            throw new SqlWriteDependencyException("Не подтверждены исходные строки факта по счёту.");
        using var command = new SqlCommand { Connection = connection, Transaction = transaction };
        BindSummaryLeafProbe(command, positions, requireLeaves,readExactFacts:exactFacts is not null);
        using var cancellation = SqlReadCancellation.Register(command, token);
        using var reader = SqlReadCancellation.ExecuteReader(command, token);
        if(exactFacts is not null)
        {
            RequireSummaryLeafFactRows(reader,exactFacts,token);
            return;
        }
        if (reader.Read())
            throw new SqlWriteDependencyException(requireLeaves
                ? "Назначение отменено. У позиции есть комплектующие, связанный этап или фактическая цена."
                : "Назначение отменено. У позиции есть связанный этап или фактическая цена.");
    }

    internal static void RequireSummaryLeafFactRows(System.Data.Common.DbDataReader reader,
        IReadOnlyList<SummaryFactWitness> exactFacts,CancellationToken token)
    {
        if(reader.FieldCount!=4) throw new InvalidDataException("Нет точного исходного состава фактических закупок.");
        foreach(var fact in exactFacts.OrderBy(f=>f.PositionId))
        {
            token.ThrowIfCancellationRequested();
            if(!reader.Read() || SqlInteger.ReadInt64(reader,0)!=fact.PositionId || reader.IsDBNull(1) ||
                SqlInteger.ReadInt64(reader,1)!=fact.ProcurementId ||
                !SqlWriteValue.From(fact.Value).MatchesNative(reader.IsDBNull(2)?null:reader.GetDouble(2)) || SqlFlag.Read(reader,3))
                throw new SqlWriteDependencyException("Закупка, факт по счёту или связи позиции изменились.");
        }
        if(reader.Read() || reader.NextResult()) throw new SqlWriteDependencyException("Закупка позиции неоднозначна.");
    }

    internal static void BindSummaryLeafProbe(SqlCommand command, IReadOnlyList<long> positions, bool requireLeaves = true,
        bool readExactFacts=false)
    {
        if (positions.Count is < 1 or > MaxOwnedPositions ||
            positions.Any(id => id <= 0) || positions.Distinct().Count() != positions.Count)
            throw new ArgumentException("Exact distinct Summary leaves required.", nameof(positions));
        // Typed input: one SQL parameter, even when the complete selection exceeds 2100.
        // A Materials root may have children. Summary and mixed creation require leaves.
        // Snapshot ACK must read the same version as the other witnesses.
        var hint = command.Transaction?.IsolationLevel == IsolationLevel.Snapshot ? "" : " WITH (HOLDLOCK)";
        var children = requireLeaves ? $"""
            EXISTS (SELECT 1 FROM dbo.positions AS child{hint}
                WHERE child.parent_id=selected.n.value('(@id)[1]','bigint')) OR
            """ : "";
        var links=$"""
            {children} EXISTS (SELECT 1 FROM dbo.positions AS linked{hint}
                WHERE linked.stage_src=selected.n.value('(@id)[1]','bigint')
                AND NOT EXISTS (SELECT 1 FROM dbo.positions p{hint}
                    JOIN dbo.systems sy{hint} ON sy.id=p.system_id
                    JOIN dbo.contracts c{hint} ON c.id=sy.contract_id
                    WHERE p.id=linked.stage_src {SqlPlainPositionRead.GenuineLinkedStageCopiesSql}))
            """;
        command.CommandText = readExactFacts ? $"""
            SELECT selected.n.value('(@id)[1]','bigint') AS position_id,pr.id,pr.cost_price,
                CONVERT(bit,CASE WHEN {links} THEN 1 ELSE 0 END)
            FROM @positions.nodes('/ids/i') AS selected(n)
            LEFT JOIN dbo.procurement AS pr{hint} ON pr.position_id=selected.n.value('(@id)[1]','bigint')
            ORDER BY position_id,pr.id;
            """ : $"""
            SELECT TOP (1) 1
            FROM @positions.nodes('/ids/i') AS selected(n)
            WHERE {links}
               OR EXISTS (SELECT 1 FROM dbo.procurement AS pr{hint}
                WHERE pr.position_id=selected.n.value('(@id)[1]','bigint') AND pr.cost_price IS NOT NULL);
            """;
        command.Parameters.Add("@positions", SqlDbType.Xml).Value = new XElement("ids",
            positions.Select(id => new XElement("i", new XAttribute("id", id)))).ToString(SaveOptions.DisableFormatting);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (!ReferenceEquals(Intent, intent) && intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact prepared procurement intent required.", nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var current = SqlProcurementFieldOriginal.ReadCurrent(connection, transaction,
            originals.Select(o => (o.ContractId, o.PositionId)).ToArray(), Field, FixtureNonce is not null,
            materialSupplier || materialInvoiceFact, materialInvoiceFact);
        RequireSummaryLeaves(connection, transaction, default);
        RequireOrdinaryComponentBatch(connection,transaction,default);
        SqlSupplierChoice.RequireCurrent(connection, transaction, supplierChoices);
        if (materialGroup is not null) materialGroup.RequireCurrent(connection, transaction);
        supplierTransition?.RequireCurrent(connection, transaction, after: false, default);
        if(requestProof.Length!=0) SqlSupplierRequestProof.RequireCurrent(connection,transaction,checked((int)ContractId),requestProof);
        // All dependencies must be proved before any isolated scalar conflict.
        for (var i = 0; i < originals.Length; i++)
        {
            var before = originals[i];
            var now = current[i];
            if (!before.SameOwnership(now))
                throw new SqlWriteDependencyException("Procurement identity or ownership changed.");
            if (before.Companion is not null && !before.Companion.Equals(now.Companion))
                throw new SqlWriteDependencyException("Procurement dependent stage/source changed after display.");
        }
        SqlWriteConflict? first = null;
        var conflicts = 0;
        for (var i = 0; i < originals.Length; i++)
        {
            if (originals[i].Value.Equals(current[i].Value)) continue;
            var (change, _) = Changes(Intent, originals[i], i);
            first ??= new(change.Target, change.Expected, current[i].Value, change.Desired, Isolated: false);
            conflicts++;
        }
        if (first is not null) throw new SqlWriteConflictException(first with { Isolated = conflicts == 1 });
    }

    internal static bool RequiresOwnedSupplierReadback(SqlProcurementField field, string? fixtureNonce,
        SqlWriteReceipt receipt, int capturedChoiceCount) =>
        field == SqlProcurementField.Supplier && fixtureNonce is not null && capturedChoiceCount > 0 &&
        receipt.Changes.Any(change => !change.Before.Equals(change.After));

    private static bool OrdinaryComponentOriginal(SqlProcurementFieldOriginal r) =>
        SqlMaterialSupplierCreateCommand.CanReassignComponent(r) && r.Identity.ParentId is null &&
        r.MaterialCompanyId is null && r.LegalOwner is null && r.LegalBase is null &&
        string.IsNullOrEmpty(r.DocumentLockedBy) && r.DocumentLockedAt is null;

    private static bool OrdinaryComponentBatchShape(IReadOnlyList<SqlProcurementFieldOriginal> rows,
        int maximum=SqlMaterialSupplierCreateCommand.MaxMaterialsReassignmentPositions) =>
        rows.Count>=2 && rows.Count<=maximum && rows.Select(r=>r.PositionId).Distinct().Count()==rows.Count &&
        rows.Select(r=>r.ProcurementId).Distinct().Count()==rows.Count &&
        rows.All(r=>OrdinaryComponentOriginal(r) && r.ContractId==rows[0].ContractId && r.ProtocolEpoch==rows[0].ProtocolEpoch &&
            r.Identity.ObjectId==rows[0].Identity.ObjectId && r.Identity.Form.Equals(rows[0].Identity.Form));

    internal static bool CanAssignOrdinaryExistingComponentBatch(IReadOnlyList<SqlProcurementFieldOriginal> rows) =>
        OrdinaryComponentBatchShape(rows);

    // Called inside the same published Materials Snapshot, only for the existing
    // component candidates. Absence from the returned set is a refusal, never
    // permission to drop that row when the user explicitly selects it.
    internal static IReadOnlySet<long> ReadOrdinaryComponentSupplierEligibility(SqlConnection connection,SqlTransaction transaction,
        IEnumerable<SqlProcurementFieldOriginal> originals,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(connection,transaction);
        var candidates=originals.Where(OrdinaryComponentOriginal).Take(MaxOwnedPositions+1).ToArray();
        if(!OrdinaryComponentBatchShape(candidates,MaxOwnedPositions))return new HashSet<long>();
        using var command=new SqlCommand {Connection=connection,Transaction=transaction};
        BindOrdinaryComponentBatchProbe(command,candidates,writing:false,projection:true);
        return ReadOrdinaryComponentMatches(command,candidates,token);
    }

    // Existing supplier ReadCurrent may admit genuine stage copies on source
    // rows. Never borrow that broader evidence for this new multi-component
    // capability. Reuse the independent first-supplier component owner
    // predicate, which does not include a procurement-absence requirement.
    internal static void BindOrdinaryComponentBatchProbe(SqlCommand command,
        IReadOnlyList<SqlProcurementFieldOriginal> rows,bool writing,bool projection=false)
    {
        if (projection && writing || !OrdinaryComponentBatchShape(rows,projection?MaxOwnedPositions:SqlMaterialSupplierCreateCommand.MaxMaterialsReassignmentPositions))
            throw new SqlWriteDependencyException("Exact independent component supplier batch required.");
        var hint=writing?" WITH (HOLDLOCK)":"";
        var predicate=SqlPlainPositionRead.MaterialSupplierCreateOwnerWithComponents;
        if (writing)
        {
            // Fence precisely the same relationship/history predicates, not an
            // unrelated revision or metadata range. The existing state scope
            // owns the active archive marker, like the other material writers.
            foreach(var alias in new[]{"dbo.positions cp","dbo.positions linked","dbo.contracts d","dbo.positions ch",
                "dbo.act_lines al","dbo.shipment_lines sl","dbo.movements m","dbo.agreement_migration_links ml"})
                predicate=predicate.Replace(alias,alias+hint,StringComparison.Ordinal);
        }
        command.CommandText=$"""
            SELECT p.id FROM @componentPairs.nodes('/pairs/p') AS selected(n)
            JOIN dbo.positions p{hint} ON p.id=selected.n.value('(@id)[1]','bigint')
                AND p.parent_id=selected.n.value('(@parent)[1]','bigint')
            JOIN dbo.systems sy{hint} ON sy.id=p.system_id
            JOIN dbo.contracts c{hint} ON c.id=sy.contract_id
            JOIN dbo.objects o{hint} ON o.id=c.object_id
            JOIN dbo.procurement pr{hint} ON pr.position_id=p.id AND pr.id=selected.n.value('(@procurement)[1]','bigint')
            WHERE c.id=@componentContract AND c.object_id=@componentObject AND p.parent_id IS NOT NULL
                AND (c.locked_by IS NULL OR DATALENGTH(c.locked_by)=0) AND c.locked_at IS NULL
                AND sy.stage_sys_src IS NULL
                AND NOT EXISTS(SELECT 1 FROM dbo.systems linkedSystem{hint} WHERE linkedSystem.stage_sys_src=sy.id)
                {predicate}
            OPTION (FORCE ORDER, LOOP JOIN, MAXDOP 1);
            """;
        command.Parameters.Add("@componentContract",SqlDbType.BigInt).Value=rows[0].ContractId;
        command.Parameters.Add("@componentObject",SqlDbType.BigInt).Value=rows[0].Identity.ObjectId;
        command.Parameters.Add("@componentPairs",SqlDbType.Xml).Value=new XElement("pairs",rows.Select(r=>
            new XElement("p",new XAttribute("id",r.PositionId),new XAttribute("parent",r.NativeParentId!.Value),
                new XAttribute("procurement",r.ProcurementId)))).ToString(SaveOptions.DisableFormatting);
    }

    private void RequireOrdinaryComponentBatch(SqlConnection connection,SqlTransaction transaction,CancellationToken token)
    {
        if (!IsOrdinaryComponentSupplierBatch)return;
        if (!ReferenceEquals(transaction.Connection,connection) ||
            transaction.IsolationLevel is not (IsolationLevel.ReadCommitted or IsolationLevel.Snapshot))
            throw new InvalidOperationException("Exact component supplier owner transaction required.");
        using var command=new SqlCommand {Connection=connection,Transaction=transaction};
        BindOrdinaryComponentBatchProbe(command,originals,transaction.IsolationLevel==IsolationLevel.ReadCommitted);
        if (ReadOrdinaryComponentMatches(command,originals,token).Count!=originals.Length)
            throw new SqlWriteDependencyException("Component procurement, parent, independent owner or history changed.");
    }

    private static HashSet<long> ReadOrdinaryComponentMatches(SqlCommand command,
        IReadOnlyList<SqlProcurementFieldOriginal> originals,CancellationToken token)
    {
        using var cancellation=SqlReadCancellation.Register(command,token);
        using var reader=SqlReadCancellation.ExecuteReader(command,token);
        return DecodeOrdinaryComponentMatches(reader,originals,token);
    }

    internal static HashSet<long> DecodeOrdinaryComponentMatches(System.Data.Common.DbDataReader reader,
        IReadOnlyList<SqlProcurementFieldOriginal> originals,CancellationToken token)
    {
        if(reader.FieldCount!=1)throw new InvalidDataException("Unexpected independent component batch result shape.");
        var selected=originals.Select(o=>o.PositionId).ToHashSet();var matched=new HashSet<long>();
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var id=SqlInteger.ReadInt64(reader,0);
            if(!selected.Contains(id)||!matched.Add(id))throw new SqlWriteDependencyException("Ambiguous independent component batch proof.");
        }
        if(reader.NextResult())throw new InvalidDataException("Unexpected independent component batch result.");
        return matched;
    }

    internal bool IsMaterialInvoiceFact => materialInvoiceFact;
    internal bool IsMaterialSupplier => materialSupplier;

    public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        if (materialInvoiceFact) throw new InvalidOperationException("Material invoice fact requires terminal journal proof.");
        return ApplyCore(connection, transaction, intent);
    }

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        if (materialSupplier)
            return ApplyCore(connection, transaction, intent, recordMaterialSupplier: true);
        if (!materialInvoiceFact) throw new InvalidOperationException("Expected an owned material invoice fact or supplier.");
        var receipt = ApplyCore(connection, transaction, intent);
        SqlWriteReceiptStore.Record(connection, transaction, intent, receipt);

        // The DML after-image cannot prove eligibility or value after journal triggers.
        var current = ReadRequestReceiptValues(connection, transaction, ContractId, default);
        if (receipt.Changes.Any(change => !current.TryGetValue(change.Target, out var value) ||
                !change.After.Equals(value)))
            throw new SqlWriteDependencyException("Не подтверждён итоговый факт по счёту.");
        return receipt;
    }

    // The provisional operation journal is the final write. Reuse the
    // bounded authoritative reader for every submitted row (also no-ops)
    // before COMMIT, without recapturing an intent or replaying DML.
    internal void VerifyTerminalOwnedFields(SqlConnection connection, SqlTransaction transaction)
    {
        if (FixtureNonce is null || materialSupplier || materialInvoiceFact) return;
        var current = SqlProcurementFieldOriginal.ReadCurrent(connection, transaction,
            originals.Select(o => (o.ContractId, o.PositionId)).ToArray(), Field, schema32Fixture: true);
        if (current.Count != originals.Length)
            throw new SqlWriteDependencyException("Procurement terminal native evidence changed.");
        for (var i = 0; i < originals.Length; i++)
        {
            var before = originals[i];
            var now = current[i];
            var (change, companion) = Changes(Intent, before, i);
            if (!before.SameOwnership(now) || !change.Desired.Equals(now.Value) ||
                companion is not null && !companion.Desired.Equals(now.Companion))
                throw new SqlWriteDependencyException("Procurement terminal native evidence changed.");
        }
        SqlSupplierChoice.RequireCurrent(connection, transaction, supplierChoices);
        if (requestProof.Length != 0)
            SqlSupplierRequestProof.RequireCurrent(connection,transaction,checked((int)ContractId),requestProof);
    }

    private SqlWriteReceipt ApplyCore(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent,
        bool recordMaterialSupplier = false)
    {
        RequireIntent(intent);
        var retained=summaryFacts is null && !IsOrdinaryComponentSupplierBatch ? null :
            SqlMaterialSupplierCreateCommand.ReadRetainedSupplierNative(connection,transaction,originals);
        var receipt=SqlProcurementFieldSql.Apply(connection, transaction, intent, originals);
        if(requestProof.Length!=0) SqlSupplierRequestProof.RequireCurrent(connection,transaction,checked((int)ContractId),requestProof);
        // The supplier ID can survive an audit trigger while its selected or
        // restorative name changes. Validate the same captured directory
        // evidence for ordinary owned assignments and inverses as for Materials.
        if (materialSupplier)
        {
            // Reuse the authoritative receipt reader inside this transaction:
            // a trigger must not detach the target or change its native parent,
            // source, supplier identity or complete root group before COMMIT.
            // For the standalone executor, make the journal provisional and
            // perform the same proof after its INSERT, including own inverses
            // and no-ops. Direct rollback-only Apply still proves the DML.
            if (recordMaterialSupplier) SqlWriteReceiptStore.Record(connection, transaction, intent, receipt);
            var current = ReadRequestReceiptValues(connection, transaction, ContractId, default);
            if (receipt.Changes.Any(change => !current.TryGetValue(change.Target, out var value) ||
                    !change.After.Equals(value)) || retained is not null &&
                    !retained.SequenceEqual(SqlMaterialSupplierCreateCommand.ReadRetainedSupplierNative(connection,transaction,originals)))
                throw new SqlWriteDependencyException("Material supplier final native evidence changed.");
        }
        else if (RequiresOwnedSupplierReadback(Field, FixtureNonce, receipt, supplierChoices.Length))
            SqlSupplierChoice.RequireCurrent(connection, transaction, supplierChoices);
        return receipt;
    }
}
