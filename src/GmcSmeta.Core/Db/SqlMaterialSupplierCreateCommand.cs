using System.Data;
using Microsoft.Data.SqlClient;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

// Creation owns one new procurement. Reassignment owns only the supplier
// fields of explicit existing roots; neither inverse deletes a shared supplier.
internal sealed partial class SqlMaterialSupplierCreateCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_material_supplier_create";
    public string Kind => FixtureKind;
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    private readonly SqlMaterialSupplierAbsence original;
    private readonly SqlServerSuppliers.Identity? selected;
    private readonly string? requestedName;
    private readonly SqlWriteGeneratedIds.RequestIdentity? previous;
    private readonly bool delete, summaryLeaves;
    private readonly bool procurementAssignment;
    private readonly SqlServerSuppliers.Identity? procurementSupplier;
    private readonly string? summaryFirstName;
    private readonly bool exactFirstName;
    private readonly long? summaryCatalogId;
    private readonly IReadOnlyDictionary<long, long?>? summaryBatchCatalogIds;
    private readonly SqlCostGroupOriginal? materialGroup;
    private readonly SqlProcurementFieldOriginal[] rows;
    private readonly SqlMaterialSupplierAbsence[] createTargets;
    private readonly SqlProcurementFieldCommand.SummaryFactWitness[]? summaryFacts;
    private readonly SqlSummaryWorkbookRetainedProcurement? retainedWorkbookCurrent;
    private readonly bool retainedClear;
    private SqlProcurementFieldOriginal? reassignment => rows.FirstOrDefault();
    private const int TouchNameLimit = 64;
    internal const int NativeTouchBytes = sizeof(long) + sizeof(int) + TouchNameLimit * sizeof(ushort);
    private static readonly int GeneratedIdBytes = SqlWriteGeneratedIds.PayloadBytes(1);
    private static readonly int ProtectedBytes = GeneratedIdBytes + NativeTouchBytes;
    private int SupplierProofBytes => requestedName is null ? 0 : sizeof(long) + sizeof(int) + SqlServerSuppliers.NameLimit * sizeof(ushort);
    private int ProofBytes => ProtectedBytes + SupplierProofBytes;
    internal sealed record CreatedProof(long Id, DateTime UpdatedAt, string UpdatedBy, SqlServerSuppliers.Identity Supplier);

    internal static SqlMaterialSupplierCreateCommand Create(string nonce, SqlMaterialSupplierAbsence original,
        SqlSupplierChoice choice, Guid operation, Guid session)
    {
        RequireOriginal(nonce, original, companyBatch: true, allowWork: true);
        if (choice.ProtocolEpoch != original.ProtocolEpoch)
            throw new SqlWriteDependencyException("Изменился справочник поставщиков.");
        return new(nonce, original, new SqlServerSuppliers.Identity(choice.Id, choice.Name), null, operation, session, null, false);
    }

    internal static SqlMaterialSupplierCreateCommand CreateComponent(string nonce, SqlMaterialSupplierAbsence original,
        SqlSupplierChoice choice, Guid operation, Guid session)
    {
        RequireOriginal(nonce, original, component: true);
        if (choice.ProtocolEpoch != original.ProtocolEpoch)
            throw new SqlWriteDependencyException("Изменился справочник поставщиков.");
        return new(nonce, original, new SqlServerSuppliers.Identity(choice.Id, choice.Name), null, operation, session, null, false);
    }

    internal static SqlMaterialSupplierCreateCommand CreateComponentByName(string nonce, SqlMaterialSupplierAbsence original,
        string name, Guid operation, Guid session)
    {
        RequireOriginal(nonce, original, component: true);
        return new(nonce, original, null, RequireName(name), operation, session, null, false);
    }

    internal static SqlMaterialSupplierCreateCommand CreateBatch(string nonce, SqlMaterialSupplierAbsence[] selection,
        SqlSupplierChoice choice, Guid operation, Guid session, (string Name, string Unit)? groupKey = null,
        IReadOnlyList<(string Name, string Unit)>? sameGroups = null)
    {
        if (sameGroups is not null && (choice is null || groupKey.HasValue || sameGroups.Count < 2))
            throw new SqlWriteDependencyException("Для нескольких групп выберите поставщика из справочника.");
        return CreateBatchCore(nonce, selection, choice, null, operation, session, groupKey: groupKey, sameGroups: sameGroups);
    }

    internal static SqlMaterialSupplierCreateCommand CreateBatchByName(string nonce, SqlMaterialSupplierAbsence[] selection,
        string name, Guid operation, Guid session, (string Name, string Unit)? groupKey = null,
        IReadOnlyList<(string Name, string Unit)>? sameGroups = null) =>
        CreateBatchCore(nonce, selection, null, RequireName(name), operation, session, groupKey: groupKey, sameGroups: sameGroups);

    internal static SqlMaterialSupplierCreateCommand CreateSummaryBatch(string nonce,
        (SqlMaterialSupplierAbsence Original, long? CatalogId)[] selection, SqlSupplierChoice? choice,
        string proposedName, Guid operation, Guid session, bool exactFirstName = false, (string Name, string Unit)? sameGroup = null,
        IReadOnlyList<(string Name, string Unit)>? sameGroups = null)
    {
        proposedName = RequireName(proposedName);
        if (!FitsSummaryCreation(selection.Length) ||
            sameGroup is not null && sameGroups is not null ||
            (sameGroup is not null || sameGroups is not null) &&
                (choice is null) != exactFirstName ||
            selection.Length > SqlProcurementFieldCommand.MaxPositions && choice is null && !exactFirstName ||
            selection.Any(row => row.CatalogId is <= 0) ||
            selection.Select(row => row.Original.PositionId).Distinct().Count() != selection.Length ||
            choice is not null && (exactFirstName || !string.Equals(choice.Name, proposedName, StringComparison.Ordinal)))
            throw new SqlWriteDependencyException("Изменился исходный снимок закупок Сводной.");
        return CreateBatchCore(nonce, selection.Select(row => row.Original).ToArray(), choice,
            choice is null ? proposedName : null, operation, session, proposedName,
            selection.ToDictionary(row => row.Original.PositionId, row => row.CatalogId), groupKey: sameGroup, exactFirstName: exactFirstName, sameGroups:sameGroups);
    }

    // A folded Summary row is a selector rather than an arbitrary list of IDs.
    // The identical name/unit range is checked again inside Apply, after the journal,
    // during readback and by the existing inverse; a prior Snapshot cannot authorize DML.
    internal void RequireFirstSummaryGroup(SqlConnection conn, SqlTransaction tx)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        if (!summaryLeaves || materialGroup is null || selected is null && !exactFirstName || previous is not null ||
            createTargets.Length < 2) throw new SqlWriteDependencyException("Нет полного исходного состава группы.");
        materialGroup.RequireCurrent(conn, tx);
    }

    // Keep every original per-row lock. Reserve five shared owner/directory keys;
    // a created root needs up to four keys, a reassigned root up to seven.
    internal static bool FitsCreationScope(int existing, int missing,bool exactFacts=false, bool companyOwner=false) =>
        existing >= 0 && missing > 0 &&
        (exactFacts?8L:7L) * existing + 4L * missing + 5 + (companyOwner ? 1 : 0) <= SqlWriteScopeLocks.MaxDomainRequests;

    internal static bool FitsFactReassignmentScope(int existing) =>
        existing>0 && 8L*existing+5<=SqlWriteScopeLocks.MaxDomainRequests;

    // A displayed explicit selection needs both a complete Snapshot preflight and all
    // per-position locks in a single transaction. No splitting into independent writes.
    internal static bool FitsSummaryCreation(int count) =>
        count is >= 2 and <= SqlNoteWriteBaseline.MaxRefreshPositions && FitsCreationScope(0,count);

    private static SqlMaterialSupplierCreateCommand CreateBatchCore(string nonce, SqlMaterialSupplierAbsence[] selection,
        SqlSupplierChoice? choice, string? name, Guid operation, Guid session, string? summaryName = null,
        IReadOnlyDictionary<long, long?>? summaryCatalogs = null, (string Name, string Unit)? groupKey = null, bool exactFirstName = false,
        IReadOnlyList<(string Name, string Unit)>? sameGroups = null)
    {
        if (selection.Length < 2 || !FitsCreationScope(0, selection.Length) || groupKey.HasValue && sameGroups is not null)
            throw new SqlWriteDependencyException("Недопустимый размер группы первого назначения.");
        var targets = selection.OrderBy(row => row.PositionId).ToArray();
        var first = targets[0];
        // A company Materials creation owns independent roots; the existing
        // same-group selector additionally proves its complete membership.
        var companyBatch = first.MaterialCompanyId is > 0 && (choice is not null) != (name is not null) &&
            summaryName is null && summaryCatalogs is null;
        if (companyBatch && !FitsCreationScope(0, targets.Length, companyOwner: true))
            throw new SqlWriteDependencyException("Недоступен полный состав закупок выделенных строк.");
        if (targets.Select(row => row.PositionId).Distinct().Count() != targets.Length ||
            targets.Any(row => row.ContractId != first.ContractId || row.ObjectId != first.ObjectId ||
                row.ProtocolEpoch != first.ProtocolEpoch || choice is not null && choice.ProtocolEpoch != first.ProtocolEpoch ||
                row.OrdinaryRootForm != first.OrdinaryRootForm || row.Locked ||
                row.MaterialCompanyId != first.MaterialCompanyId || companyBatch && row.LockedBy != first.LockedBy))
            throw new SqlWriteDependencyException("Не подтверждён общий владелец, снимок или поставщик.");
        foreach (var target in targets) RequireOriginal(nonce, target, companyBatch: companyBatch,
            allowWork: summaryName is null);
        var group = sameGroups is not null ? SqlCostGroupOriginal.FromOwnedMaterialSupplierGroups(targets, sameGroups) :
            groupKey is { } displayedGroup ? SqlCostGroupOriginal.FromOwnedMaterialSupplierRoots(targets, displayedGroup) : null;
        return new(nonce, first, choice is null ? null : new SqlServerSuppliers.Identity(choice.Id, choice.Name), name,
            operation, session, null, false, creation: targets, summaryLeaves: summaryName is not null,
            summaryFirstName: summaryName, summaryCatalogId: summaryCatalogs?.GetValueOrDefault(first.PositionId),
            summaryBatchCatalogIds: summaryCatalogs, materialGroup: group, exactFirstName: exactFirstName);
    }

    internal static SqlMaterialSupplierCreateCommand CreateByName(string nonce, SqlMaterialSupplierAbsence original,
        string name, Guid operation, Guid session)
    {
        RequireOriginal(nonce, original, companyBatch: true, allowWork: true);
        return new(nonce, original, null, RequireName(name), operation, session, null, false);
    }

    internal static SqlMaterialSupplierCreateCommand CreateSummary(string nonce, SqlMaterialSupplierAbsence original,
        long? catalogId, SqlSupplierChoice? choice, string proposedName, Guid operation, Guid session, bool exactFirstName = false)
    {
        RequireOriginal(nonce, original);
        proposedName = RequireName(proposedName.Trim());
        if (original.Locked || catalogId is <= 0 || exactFirstName && choice is not null ||
            choice is not null && (choice.ProtocolEpoch != original.ProtocolEpoch ||
                !string.Equals(choice.Name, proposedName, StringComparison.Ordinal)))
            throw new SqlWriteDependencyException("Изменился исходный снимок закупки Сводной.");
        return new(nonce, original, choice is null ? null : new SqlServerSuppliers.Identity(choice.Id, choice.Name),
            choice is null ? proposedName : null, operation, session, null, false,
            summaryLeaves: true, summaryFirstName: proposedName, summaryCatalogId: catalogId, exactFirstName: exactFirstName);
    }

    private static string RequireName(string name)
    {
        if (name.Length > SqlServerSuppliers.NameLimit || (name = name.Trim()).Length == 0)
            throw new ArgumentException("Введите наименование поставщика длиной до 255 символов.");
        return name;
    }

    // A wide, explicit Materials selection keeps all seven possible per-row
    // locks and reserves the same five shared keys as first assignment.
    internal const int MaxMaterialsReassignmentPositions = (SqlWriteScopeLocks.MaxDomainRequests - 5) / 7;

    internal static bool CanReassign(SqlProcurementFieldOriginal[] rows, bool wideMaterials = false, bool allowLegal = false,
        bool allowWork = false) =>
        rows.Length > 0 && rows.Length <= (wideMaterials ? MaxMaterialsReassignmentPositions : SqlProcurementFieldCommand.MaxPositions) &&
        rows.Select(r => r.PositionId).Distinct().Count() == rows.Length &&
        rows.Select(r => r.ProcurementId).Distinct().Count() == rows.Length &&
        rows.All(r => r.ContractId == rows[0].ContractId && r.ProtocolEpoch == rows[0].ProtocolEpoch &&
            r.Identity.ObjectId == rows[0].Identity.ObjectId && r.Identity.Form.Equals(rows[0].Identity.Form) &&
            r.MaterialCompanyId == rows[0].MaterialCompanyId && r.LegalOwner == rows[0].LegalOwner && Equals(r.LegalBase, rows[0].LegalBase) &&
            Eligible(r, allowLegal, allowWork));

    private static bool Eligible(SqlProcurementFieldOriginal row, bool allowLegal, bool allowWork) =>
        row.Field == SqlProcurementField.Supplier && row.Identity.Schema32Fixture &&
        row.PositionId > 0 && row.Identity.SystemId > 0 && (allowWork || !EstimateStatistics.IsWorkName((string)row.Identity.Name.Value!)) &&
        row.Identity.StageSourceId is null && row.NativeParentId is null && !row.DocumentLocked &&
        (row.LegalOwner is null && row.Identity.Form.Value is ("" or "kp") ||
            allowLegal && SqlProcurementFieldCommand.IsLegalSupplierRoot(row)) &&
        (row.Value.Value is null ? row.SupplierName is null :
            row.Value.Value is long id && id > 0 && !string.IsNullOrEmpty(row.SupplierName));

    internal static bool CanReassignComponent(SqlProcurementFieldOriginal row) =>
        row.Field == SqlProcurementField.Supplier && row.Identity.Schema32Fixture && row.PositionId > 0 &&
        row.NativeParentId is > 0 && row.NativeParentId != row.PositionId && row.LegalOwner is null &&
        row.LegalOutOfKp != true && row.Identity.StageSourceId is null && !row.DocumentLocked &&
        row.Identity.SystemId > 0 && !EstimateStatistics.IsWorkName((string)row.Identity.Name.Value!) &&
        row.Identity.Form.Value is "" or "kp" &&
        (row.Value.Value is null ? row.SupplierName is null :
            row.Value.Value is long id && id > 0 && !string.IsNullOrEmpty(row.SupplierName));

    internal static SqlMaterialSupplierCreateCommand ReassignByName(string nonce, SqlProcurementFieldOriginal[] selection,
        string name, Guid operation, Guid session, (string Name, string Unit)? groupKey = null,
        IReadOnlyList<(string Name, string Unit)>? sameGroups = null,
        IReadOnlyList<SqlProcurementFieldCommand.SummaryFactWitness>? exactFacts = null) =>
        ReassignByNameCore(nonce, selection, name, operation, session, summaryLeaves: false, groupKey: groupKey,
            sameGroups: sameGroups, exactFacts: exactFacts);

    internal static SqlMaterialSupplierCreateCommand ReassignComponentByName(string nonce, SqlProcurementFieldOriginal original,
        string name, Guid operation, Guid session) =>
        ReassignByNameCore(nonce, [original], name, operation, session, summaryLeaves: false, component: true);

    internal static SqlMaterialSupplierCreateCommand ReassignSummaryByName(string nonce, SqlProcurementFieldOriginal original,
        string name, Guid operation, Guid session,IReadOnlyList<SqlProcurementFieldCommand.SummaryFactWitness>? exactFacts=null) =>
        ReassignByNameCore(nonce, [original], name, operation, session, summaryLeaves: true,exactFacts:exactFacts);

    internal static SqlMaterialSupplierCreateCommand ReassignSummaryBatchByName(string nonce,
        SqlProcurementFieldOriginal[] selection, string name, Guid operation, Guid session,
        IReadOnlyList<(string Name, string Unit)>? sameGroups = null,
        IReadOnlyList<SqlProcurementFieldCommand.SummaryFactWitness>? exactFacts=null)
    {
        if (selection.Length < 2)
            throw new SqlWriteDependencyException("Требуются несколько отдельных строк Сводной.");
        return ReassignByNameCore(nonce, selection, name, operation, session, summaryLeaves: true, sameGroups: sameGroups,exactFacts:exactFacts);
    }

    private static SqlMaterialSupplierCreateCommand ReassignByNameCore(string nonce, SqlProcurementFieldOriginal[] selection,
        string name, Guid operation, Guid session, bool summaryLeaves, bool component = false,
        (string Name, string Unit)? groupKey = null, IReadOnlyList<(string Name, string Unit)>? sameGroups = null,
        IReadOnlyList<SqlProcurementFieldCommand.SummaryFactWitness>? exactFacts=null)
    {
        if (groupKey.HasValue && sameGroups is not null) throw new SqlWriteDependencyException("Повторный выбор группы.");
        if (component ? selection.Length != 1 || !CanReassignComponent(selection[0]) :
                !CanReassign(selection, wideMaterials: true, allowLegal: !summaryLeaves, allowWork: !summaryLeaves) || (summaryLeaves && selection.Any(row => row.Companion?.Value is not string ||
                    row.Identity.ParentId is not null || row.LegalBase is not null || row.LegalOutOfKp == true)))
            throw new SqlWriteDependencyException("Нет подтверждённой закупки для назначения поставщика.");
        var rows = selection.OrderBy(r => r.PositionId).ToArray();
        if (exactFacts is not null && (component || !FitsFactReassignmentScope(rows.Length)))
            throw new SqlWriteDependencyException("Недоступен полный исходный состав фактических закупок.");
        var facts=SqlProcurementFieldCommand.ExactSummaryFacts(rows,exactFacts, allowLegal: !summaryLeaves);
        var row = rows[0];
        var identity = row.Identity;
        var owner = new SqlMaterialSupplierAbsence(row.ContractId, row.PositionId, row.ProtocolEpoch,
            identity.SystemId, identity.ObjectId, row.NativeParentId, (string)identity.Name.Value!,
            (string)identity.Unit.Value!, row.DocumentLocked, row.DocumentLockedBy, row.DocumentLockedAt)
            { OrdinaryRootForm = (string)identity.Form.Value! };
        RequireOriginal(nonce, owner, component, legalReassignment: row.LegalOwner is not null,
            allowWork: !summaryLeaves && !component);
        var group = sameGroups is not null ? SqlCostGroupOriginal.FromOwnedMaterialSuppliers(rows, sameGroups) :
            groupKey is { } displayedGroup ? SqlCostGroupOriginal.FromOwnedMaterialSuppliers(rows, [displayedGroup]) : null;
        if (group is not null && rows.Any(target => !group.Matches(target.Identity.SystemId,
            target.Identity.Name.Value as string, target.Identity.Unit.Value as string, null)))
            throw new SqlWriteDependencyException("Выбраны строки за пределами отображаемой группы.");
        return new(nonce, owner, null, RequireName(name), operation, session, null, false, rows,
            summaryLeaves: summaryLeaves, materialGroup: group,summaryFacts:facts);
    }

    private static void RequireOriginal(string nonce, SqlMaterialSupplierAbsence original, bool component = false,
        bool legalReassignment = false, bool companyBatch = false, bool allowWork = false)
    {
        var shapeMatches = component
            ? original.ParentId is > 0 && original.ParentId != original.PositionId && !original.Locked
            : original.ParentId is null;
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) ||
            original.MaterialCompanyId is not null && (!companyBatch || original.MaterialCompanyId <= 0 ||
                original.ParentId is not null || original.Locked || !string.IsNullOrEmpty(original.LockedBy) || original.LockedAt is not null) ||
            !legalReassignment && original.OrdinaryRootForm is not ("" or "kp") || !shapeMatches ||
            original.ContractId <= 0 || original.ObjectId <= 0 || original.SystemId <= 0 || original.PositionId <= 0 ||
            !allowWork && EstimateStatistics.IsWorkName(original.Name))
            throw new SqlWriteDependencyException("Нет подтверждённого снимка позиции и поставщика.");
    }

    private SqlMaterialSupplierCreateCommand(string nonce, SqlMaterialSupplierAbsence original, SqlServerSuppliers.Identity? selected,
        string? requestedName, Guid operation, Guid session, SqlWriteGeneratedIds.RequestIdentity? previous, bool delete,
        SqlProcurementFieldOriginal[]? targets = null, SqlMaterialSupplierAbsence[]? creation = null,
        bool summaryLeaves = false, string? summaryFirstName = null, long? summaryCatalogId = null,
        bool procurementAssignment = false, SqlServerSuppliers.Identity? procurementSupplier = null,
        IReadOnlyDictionary<long, long?>? summaryBatchCatalogIds = null, SqlCostGroupOriginal? materialGroup = null, bool exactFirstName = false,
        SqlProcurementFieldCommand.SummaryFactWitness[]? summaryFacts=null,
        SqlSummaryWorkbookRetainedProcurement? retainedWorkbookCurrent=null,bool retainedClear=false)
    {
        FixtureNonce = nonce;
        this.original = original;
        this.selected = selected;
        this.requestedName = requestedName;
        this.previous = previous;
        this.delete = delete;
        this.summaryLeaves = summaryLeaves;
        this.summaryFirstName = summaryFirstName;
        this.exactFirstName = exactFirstName;
        this.summaryCatalogId = summaryCatalogId;
        this.summaryBatchCatalogIds = summaryBatchCatalogIds;
        this.materialGroup = materialGroup;
        rows = targets ?? [];
        createTargets = creation ?? [];
        this.summaryFacts=summaryFacts?.ToArray();
        this.retainedWorkbookCurrent=retainedWorkbookCurrent;
        this.retainedClear=retainedClear;
        if(retainedClear && (retainedWorkbookCurrent is null || selected is null || requestedName is not null ||
            !summaryLeaves || rows.Length!=1 || createTargets.Length!=0 || selected!=OldSupplier(rows[0])))throw InvalidLink();
        this.procurementAssignment = procurementAssignment;
        this.procurementSupplier = procurementSupplier;
        if (procurementAssignment)
        {
            Intent = BuildProcurementIntent(operation, session);
            return;
        }
        SqlWriteTarget Position(string field) => new(SqlWriteEntity.Position, original.PositionId, field);
        var evidence = new List<SqlWriteExpectation>
        {
            new(Position("system_id"), SqlWriteValue.From(original.SystemId)),
            new(Position("name"), SqlWriteValue.From(original.Name)),
            new(Position("unit"), SqlWriteValue.From(original.Unit)),
            new(new(SqlWriteEntity.System, original.SystemId, "contract_id"), SqlWriteValue.From(original.ContractId)),
            new(new(SqlWriteEntity.Contract, original.ContractId, "object_id"), SqlWriteValue.From(original.ObjectId)),
            new(new(SqlWriteEntity.Contract, original.ContractId, "form"), SqlWriteValue.From(original.OrdinaryRootForm)),
        };
        if ((original.MaterialCompanyId ?? rows.FirstOrDefault()?.MaterialCompanyId) is long company)
            evidence.Add(new(new(SqlWriteEntity.Contract, original.ContractId, "company_id"), SqlWriteValue.From(company)));
        if (original.MaterialCompanyId is not null)
        {
            evidence.Add(new(new(SqlWriteEntity.Contract, original.ContractId, "locked"), SqlWriteValue.From(original.Locked)));
            evidence.Add(new(new(SqlWriteEntity.Contract, original.ContractId, "locked_by"), SqlWriteValue.From(original.LockedBy)));
            evidence.Add(new(new(SqlWriteEntity.Contract, original.ContractId, "locked_at"), SqlWriteValue.From(original.LockedAt)));
        }
        if (rows.FirstOrDefault()?.LegalOwner is not null)
            evidence.AddRange(rows.SelectMany(r => r.Dependencies()));
        if (materialGroup is not null) evidence.Add(materialGroup.Evidence);
        if(retainedWorkbookCurrent is {} retained)
            evidence.Add(new(Position("summary_retained_procurement"),SqlWriteValue.From(RetainedWitnessDigest(retained))));
        if(this.summaryFacts is not null)
            foreach(var fact in this.summaryFacts)
                evidence.Add(new(new(SqlWriteEntity.Procurement,fact.ProcurementId,"cost_price"),SqlWriteValue.From(fact.Value)));
        if (original.ParentId is long parent)
            evidence.Add(new(Position("parent_id"), SqlWriteValue.From(parent)));
        if (selected is { } supplier)
            evidence.Add(new(new(SqlWriteEntity.Supplier, supplier.Id, "name"), SqlWriteValue.From(supplier.Name)));
        if (summaryFirstName is not null)
        {
            evidence.Add(new(Position("summary_first_supplier_name"), SqlWriteValue.From(summaryFirstName)));
            if (exactFirstName) evidence.Add(new(Position("exact_supplier_spelling"), SqlWriteValue.From(true)));
            if (!IsSummaryMixed)
                evidence.Add(new(Position("catalog_id"), SqlWriteValue.From(summaryCatalogId)));
        }
        if (previous is { } history)
        {
            evidence.Add(new(Position("supplier_history_operation"), SqlWriteValue.From(history.OperationId.ToString("N"))));
            evidence.Add(new(Position("supplier_history_fingerprint"), SqlWriteValue.From(history.RequestFingerprint)));
        }
        // Clear binds the old directory identity as a durable proof anchor,
        // never as the desired assignment. Its actual logical result is NULL.
        var assignment = retainedClear ? SqlWriteValue.From(null) :
            selected is { } exact ? SqlWriteValue.From(exact.Id) : SqlWriteValue.From(requestedName);
        var old = SqlWriteValue.From(null);
        if (reassignment is { } row)
        {
            evidence.Add(new(new(SqlWriteEntity.Procurement, row.ProcurementId, "supplier_id"),
                retainedWorkbookCurrent is null ? row.Value : SqlWriteValue.From(retainedWorkbookCurrent.Supplier?.Id)));
            if(retainedWorkbookCurrent is not null)
                evidence.Add(new(Position("summary_retained_original_supplier"),row.Value));
            evidence.Add(new(Position("catalog_id"), row.Identity.CatalogId));
            if (summaryLeaves)
            {
                evidence.Add(new(Position("summary_supplier_leaf"), SqlWriteValue.From(true)));
                evidence.Add(new(Position("summary_supplier_source"), row.Companion!));
            }
            foreach (var directoryEntry in rows.Select(OldSupplier).OfType<SqlServerSuppliers.Identity>().Distinct())
                evidence.Add(new(new(SqlWriteEntity.Supplier, directoryEntry.Id, "name"), SqlWriteValue.From(directoryEntry.Name)));
        }
        var changes = new List<SqlWriteChange>();
        if (rows.Length == 0)
            changes.Add(new(Position("material_supplier_creation"), delete ? assignment : old, delete ? old : assignment));
        foreach (var target in rows)
        {
            SqlWriteTarget Field(string key) => new(SqlWriteEntity.Position, target.PositionId, key);
            var priorSupplier = SqlWriteValue.From(target.SupplierName);
            changes.Add(new(Field("material_supplier_reassignment"), delete ? assignment : priorSupplier,
                delete ? priorSupplier : assignment));
            // The protected header already binds the canonical request. Preserve
            // the one-row fingerprint; bind each pairing for a batch, not two sets.
            if (rows.Length > 1 || IsSummaryMixed)
                evidence.Add(new(Field("material_procurement_id"), SqlWriteValue.From(target.ProcurementId)));
            if (target == reassignment) continue;
            if (summaryLeaves)
            {
                evidence.Add(new(Field("summary_supplier_leaf"), SqlWriteValue.From(true)));
                evidence.Add(new(Field("summary_supplier_source"), target.Companion!));
            }
            var id = target.Identity;
            evidence.Add(new(Field("system_id"), SqlWriteValue.From(id.SystemId)));
            evidence.Add(new(Field("name"), id.Name));
            evidence.Add(new(Field("unit"), id.Unit));
            evidence.Add(new(Field("catalog_id"), id.CatalogId));
            evidence.Add(new(new(SqlWriteEntity.System, id.SystemId, "contract_id"), SqlWriteValue.From(target.ContractId)));
            evidence.Add(new(new(SqlWriteEntity.Procurement, target.ProcurementId, "supplier_id"), target.Value));
        }
        foreach (var target in createTargets.Skip(IsSummaryMixed ? 0 : 1))
        {
            SqlWriteTarget Field(string key) => new(SqlWriteEntity.Position, target.PositionId, key);
            changes.Add(new(Field("material_supplier_creation"), delete ? assignment : old, delete ? old : assignment));
            evidence.Add(new(Field("system_id"), SqlWriteValue.From(target.SystemId)));
            evidence.Add(new(Field("name"), SqlWriteValue.From(target.Name)));
            evidence.Add(new(Field("unit"), SqlWriteValue.From(target.Unit)));
            if (summaryBatchCatalogIds is not null)
                evidence.Add(new(Field("catalog_id"), SqlWriteValue.From(summaryBatchCatalogIds[target.PositionId])));
            evidence.Add(new(new(SqlWriteEntity.System, target.SystemId, "contract_id"), SqlWriteValue.From(target.ContractId)));
        }
        Intent = new(operation, session, FixtureKind, changes, evidence, protocolEpoch: original.ProtocolEpoch);
    }

    internal SqlMaterialSupplierCreateCommand CreateInverse(Guid session, SqlWriteExecutionResult result, Guid operation)
    {
        var receipt = SqlWriteReceipt.RequireConfirmed(session, Intent, result);
        var supplier = procurementAssignment
            ? DecodeProof(receipt.GeneratedIdentity ?? throw new InvalidDataException("Нет ID поставщика."), new(Intent)).Supplier
            : (SqlServerSuppliers.Identity?)null;
        return new(FixtureNonce, original, selected, requestedName, operation, session, new(Intent), !delete, rows, createTargets,
            summaryLeaves, summaryFirstName, summaryCatalogId, procurementAssignment, supplier, summaryBatchCatalogIds, materialGroup, exactFirstName,summaryFacts);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new SqlWriteDependencyException("Требуется исходное намерение назначения поставщика.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if (procurementAssignment) return ProcurementScope();
        SqlWriteScopeRequest Scope(SqlWriteEntity entity, long id, SqlWriteScopeRole role,
            SqlWriteLockMode mode = SqlWriteLockMode.Shared) => new(new(entity, id, role), mode);
        var scopes = new List<SqlWriteScopeRequest>
        {
            Scope(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.State),
            Scope(SqlWriteEntity.Contract, original.ContractId, SqlWriteScopeRole.State),
            Scope(SqlWriteEntity.Contract, original.ContractId, SqlWriteScopeRole.Structure),
            Scope(SqlWriteEntity.Contract, original.ContractId, SqlWriteScopeRole.Membership,
                reassignment is null && !summaryLeaves && materialGroup is null ? SqlWriteLockMode.Shared : SqlWriteLockMode.Exclusive),
            Scope(SqlWriteEntity.System, original.SystemId, SqlWriteScopeRole.Structure),
            Scope(SqlWriteEntity.Position, original.PositionId, SqlWriteScopeRole.Structure),
            Scope(SqlWriteEntity.Position, original.PositionId, SqlWriteScopeRole.Identity),
            Scope(SqlWriteEntity.Position, original.PositionId, SqlWriteScopeRole.Membership, SqlWriteLockMode.Exclusive),
        };
        if (original.MaterialCompanyId is not null || rows.FirstOrDefault()?.MaterialCompanyId is not null)
            scopes.Add(SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Contract, original.ContractId, "company_id"), SqlWriteLockMode.Shared));
        if (rows.FirstOrDefault()?.LegalOwner is { } legal)
        {
            scopes.AddRange(legal.IdentityScopes(exclusiveContract: false));
            scopes.Add(Scope(SqlWriteEntity.Contract, original.ContractId, SqlWriteScopeRole.Identity));
            scopes.AddRange(rows.SelectMany(r => r.Dependencies())
                .Select(d => SqlPlainPositionRead.FieldScope(d.Target, SqlWriteLockMode.Shared)));
        }
        if (original.ParentId is long parent)
        {
            scopes.Add(Scope(SqlWriteEntity.Position, parent, SqlWriteScopeRole.Structure));
            scopes.Add(Scope(SqlWriteEntity.Position, parent, SqlWriteScopeRole.Membership));
        }
        // Free text has no ID at prepare time. SQL protects the exact name
        // range and subsequent native supplier row in the same transaction.
        if (selected is { } supplier) scopes.Add(Scope(SqlWriteEntity.Supplier, supplier.Id, SqlWriteScopeRole.Identity));
        if (reassignment is { } row)
        {
            scopes.Add(Scope(SqlWriteEntity.Procurement, row.ProcurementId, SqlWriteScopeRole.Membership));
            scopes.Add(SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Procurement, row.ProcurementId, "supplier_id"),
                SqlWriteLockMode.Exclusive));
            foreach (var old in rows.Select(OldSupplier).OfType<SqlServerSuppliers.Identity>().Distinct())
                scopes.Add(Scope(SqlWriteEntity.Supplier, old.Id, SqlWriteScopeRole.Identity));
        }
        foreach (var target in rows.Skip(1))
        {
            scopes.Add(Scope(SqlWriteEntity.System, target.Identity.SystemId, SqlWriteScopeRole.Structure));
            scopes.Add(Scope(SqlWriteEntity.Position, target.PositionId, SqlWriteScopeRole.Structure));
            scopes.Add(Scope(SqlWriteEntity.Position, target.PositionId, SqlWriteScopeRole.Identity));
            scopes.Add(Scope(SqlWriteEntity.Position, target.PositionId, SqlWriteScopeRole.Membership, SqlWriteLockMode.Exclusive));
            scopes.Add(Scope(SqlWriteEntity.Procurement, target.ProcurementId, SqlWriteScopeRole.Membership));
            scopes.Add(SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Procurement, target.ProcurementId, "supplier_id"),
                SqlWriteLockMode.Exclusive));
        }
        foreach (var target in createTargets.Skip(IsSummaryMixed ? 0 : 1))
        {
            scopes.Add(Scope(SqlWriteEntity.System, target.SystemId, SqlWriteScopeRole.Structure));
            scopes.Add(Scope(SqlWriteEntity.Position, target.PositionId, SqlWriteScopeRole.Structure));
            scopes.Add(Scope(SqlWriteEntity.Position, target.PositionId, SqlWriteScopeRole.Identity));
            scopes.Add(Scope(SqlWriteEntity.Position, target.PositionId, SqlWriteScopeRole.Membership, SqlWriteLockMode.Exclusive));
        }
        if(summaryFacts is not null)
            foreach(var fact in summaryFacts)
                scopes.Add(SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Procurement,fact.ProcurementId,"cost_price"),SqlWriteLockMode.Shared));
        return new(scopes);
    }

    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        throw new InvalidOperationException("Supplier creation requires in-transaction journal proof.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if(retainedWorkbookCurrent is not null)throw InvalidLink();
        if (tx.IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("Expected scoped writer transaction.");
        if (procurementAssignment) return ApplyProcurementAssignment(conn, tx, intent);
        var prepared = PrepareSupplier(conn, tx, intent, workbook: false, priorArtifact: null);
        var staged = prepared.Take(this, conn, tx);
        var receipt = staged.Receipt;
        SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        staged.VerifyTerminal(conn, tx);
        return receipt;
    }

    private CreatedProof[]? PrepareSupplierHistory(SqlConnection conn, SqlTransaction tx, bool workbook, byte[]? priorArtifact)
    {
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("Expected scoped writer transaction.");
        // A standalone operation has a protected child journal to read. A
        // workbook child never does: its exact bytes came from the verified
        // outer journal. Neither mode may silently fall back to the other.
        if (workbook ? previous.HasValue != (priorArtifact is not null) : priorArtifact is not null)
            throw new InvalidDataException("Supplier history was not supplied by its owning journal.");
        return previous is { } history
            ? workbook ? DecodeWorkbookArtifact(priorArtifact!, history)
              : UsesBatchProof ? ReadBatchProof(conn, tx, history, default) : [ReadProtectedProof(conn, tx, history, default)]
            : null;
    }

    private SupplierPrepared PrepareSupplier(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent,
        bool workbook, byte[]? priorArtifact)
    {
        var priorProofs = PrepareSupplierHistory(conn, tx, workbook, priorArtifact);
        if (IsSummaryMixed) return PrepareSummaryMixed(conn, tx, intent, workbook, priorProofs);
        if (reassignment is { } row) return PrepareReassignment(conn, tx, intent, row, workbook, priorProofs?.Single());
        if (createTargets.Length > 1) return PrepareCreateBatch(conn, tx, intent, workbook, priorProofs);
        var single = PrepareSingleSupplier(conn, tx, intent, workbook, priorProofs?.Single());
        return new SupplierPrepared(this, conn, tx, earlier =>
        {
            if (workbook) single.RequireOriginalState(null);
            var (receipt, proof) = single.Write(earlier);
            return SupplierTerminal(conn, tx, receipt, () =>
            {
                if (!ReadNative(conn, tx, delete ? null : proof, default, proof.Supplier) ||
                    !workbook && ReadProtectedProof(conn, tx, new(intent), default) != proof)
                    throw new SqlWriteDependencyException("После журнала строка закупки или её точное подтверждение изменились.");
            });
        });
    }

    private sealed record NativeSupplierRoot(SqlMaterialSupplierAbsence Absence,long? CatalogId);
    private sealed record SingleSupplierStage(Action<NativeSupplierRoot?> RequireOriginalState,
        Func<SqlSummaryWorkbookSupplierDirectoryProof?,(SqlWriteReceipt Receipt,CreatedProof Proof)> Write);

    private SingleSupplierStage PrepareSingleSupplier(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent,
        bool workbook, CreatedProof? prior)
    {
        if (delete && prior is null)
            throw new InvalidDataException("Отсутствует квитанция созданной закупки.");
        var known = prior?.Supplier ?? selected;
        void RequireOriginalState(NativeSupplierRoot? native)
        {
            var exact = native is null
                ? ReadNative(conn, tx, delete ? prior : null, default, known, requireKeyShape: true)
                : ReadNative(conn, tx, delete ? prior : null, default, known, requireKeyShape: true, root: native);
            if (!exact)
                throw new SqlWriteDependencyException("Позиция, поставщик или закупка изменились.");
        }
        RequireOriginalState(null);
        var resolveSupplier = PrepareSupplierChoice(conn, tx, workbook, known);
        return new SingleSupplierStage(RequireOriginalState, earlier =>
        {
            var supplier = CheckFirstSpelling(resolveSupplier(earlier));
            using var write = new SqlCommand(delete
                ? ExactOwnProcurementDeleteSql
                : "DECLARE @created TABLE(id bigint NOT NULL PRIMARY KEY,updated_at datetime2(7) NOT NULL,updated_by nvarchar(64) NOT NULL); " +
                  SqlServerCostOperations.MaterialSupplierInsertSql("@position",
                      "OUTPUT inserted.id,inserted.updated_at,inserted.updated_by INTO @created ") +
                  " SELECT id,updated_at,updated_by FROM @created;", conn, tx);
            BindIdentity(write, supplier);
            write.Parameters.Add("@user", SqlDbType.NVarChar, TouchNameLimit).Value =
                summaryFirstName is not null ? ChangeLog.CurrentUser : Environment.UserName;
            write.Parameters.Add("@procurement", SqlDbType.BigInt).Value = (object?)prior?.Id ?? DBNull.Value;
            CreatedProof proof;
            if (delete)
            {
                write.ExecuteNonQuery();
                proof = prior!;
            }
            else
            {
                using var reader = write.ExecuteReader();
                if (reader.FieldCount != 3 || reader.GetName(0) != "id" || reader.GetName(1) != "updated_at" ||
                    reader.GetName(2) != "updated_by" || reader.GetFieldType(0) != typeof(long) ||
                    !reader.Read() || reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2))
                    throw new InvalidDataException("Нет точного ID и отметки изменения закупки.");
                proof = new(reader.GetInt64(0), reader.GetDateTime(1), reader.GetString(2), supplier);
                if (proof.Id <= 0 || reader.Read() || reader.NextResult())
                    throw new InvalidDataException("Нет единственного ID изменённой закупки.");
            }
            if (summaryFirstName is not null)
                SqlServerCostSummary.LogSupplierAssignment(conn, tx, original.PositionId, delete ? "" : summaryFirstName);
            else
                SqlServerCostOperations.LogMaterialSupplierChange(conn, tx, original.ContractId, supplier.Name, delete);
            var change = intent.Changes.Single();
            var receipt = new SqlWriteReceipt(intent, [new(change.Target, change.Expected, change.Desired)])
            { GeneratedIdentity = EncodeProof(intent, proof) };
            return (receipt, proof);
        });
    }

    internal const string ExactOwnProcurementDeleteSql = """
        DELETE dbo.procurement WHERE id=@procurement AND position_id=@position;
        IF @@ROWCOUNT<>1 THROW 51006,'Exact own procurement row required',1;
        """;

    private SupplierPrepared PrepareCreateBatch(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent,
        bool workbook, CreatedProof[]? prior)
    {
        var known = prior?[0].Supplier ?? selected;
        void RequireOriginalState()
        {
            materialGroup?.RequireCurrent(conn, tx);
            if (delete && prior is null || !ReadNativeBatch(conn, tx, delete ? prior : null, default, known, requireKeyShape: true))
                throw new SqlWriteDependencyException("Изменились позиция, поставщик или назначение закупок.");
        }
        RequireOriginalState();
        var resolveSupplier = PrepareSupplierChoice(conn, tx, workbook, known);
        return new SupplierPrepared(this, conn, tx, earlier =>
        {
            // Own preceding effects can fire SQL triggers even under held locks.
            if (workbook) RequireOriginalState();
            var supplier = CheckFirstSpelling(resolveSupplier(earlier));
            var proofs = WriteCreatedBatch(conn, tx, supplier, prior);
            if (summaryFirstName is not null)
                foreach (var part in createTargets.Select(row => row.PositionId).Chunk(SqlProcurementFieldCommand.MaxPositions))
                    SqlServerCostSummary.LogSupplierAssignments(conn, tx, part, delete ? "" : summaryFirstName);
            else if (delete)
                SqlServerCostOperations.LogMaterialSupplierChange(conn, tx, original.ContractId, supplier.Name, true);
            else
                SqlServerCostOperations.LogMaterialSupplierAssignment(conn, tx, original.ContractId, supplier.Name, proofs.Length);
            var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)))
            { GeneratedIdentity = EncodeBatchProof(proofs) };
            return SupplierTerminal(conn, tx, receipt, () =>
            {
                materialGroup?.RequireCurrent(conn, tx);
                if (!ReadNativeBatch(conn, tx, delete ? null : proofs, default, supplier) ||
                    !workbook && !proofs.SequenceEqual(ReadBatchProof(conn, tx, new(intent), default)))
                    throw new SqlWriteDependencyException("После журнала изменились закупки или подтверждение назначения.");
            });
        });
    }

    private CreatedProof[] WriteCreatedBatch(SqlConnection conn, SqlTransaction tx,
        SqlServerSuppliers.Identity supplier, CreatedProof[]? prior)
    {
        using var write = new SqlCommand("", conn, tx);
        var positions = string.Join(",", Enumerable.Range(0, createTargets.Length).Select(i => $"@position{i}"));
        BindCreateBatch(write, supplier);
        write.Parameters.Add("@count", SqlDbType.Int).Value = createTargets.Length;
        write.Parameters.Add("@user", SqlDbType.NVarChar, TouchNameLimit).Value =
            summaryFirstName is not null ? ChangeLog.CurrentUser : Environment.UserName;
        CreatedProof[] proofs;
        if (delete)
        {
            for (var i = 0; i < prior!.Length; i++)
                write.Parameters.Add($"@procurement{i}", SqlDbType.BigInt).Value = prior[i].Id;
            write.CommandText = $"DELETE pr FROM dbo.procurement pr WHERE {ExactPairs(prior.Length)}; " +
                "IF @@ROWCOUNT<>@count THROW 51006,'Exact own procurement rows required',1;";
            write.ExecuteNonQuery();
            proofs = prior;
        }
        else
        {
            write.CommandText = "DECLARE @created TABLE(position_id bigint NOT NULL PRIMARY KEY,id bigint NOT NULL," +
                "updated_at datetime2(7) NOT NULL,updated_by nvarchar(64) NOT NULL); " +
                SqlServerCostOperations.MaterialSupplierInsertSql(positions,
                    "OUTPUT inserted.position_id,inserted.id,inserted.updated_at,inserted.updated_by INTO @created ") +
                " SELECT position_id,id,updated_at,updated_by FROM @created ORDER BY position_id;";
            proofs = new CreatedProof[createTargets.Length];
            using (var reader = write.ExecuteReader())
            {
                for (var i = 0; i < proofs.Length; i++)
                {
                    if (reader.FieldCount != 4 || !reader.Read() || reader.GetInt64(0) != createTargets[i].PositionId)
                        throw new InvalidDataException("Нет полного соответствия позиции и созданной закупки.");
                    proofs[i] = new(reader.GetInt64(1), reader.GetDateTime(2), reader.GetString(3), supplier);
                }
                if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Есть лишние созданные закупки.");
            }
        }
        return proofs;
    }

    private void BindCreateBatch(SqlCommand cmd, SqlServerSuppliers.Identity? supplier, int offset = 0, int? count = null)
    {
        cmd.Parameters.Add("@cid", SqlDbType.BigInt).Value = original.ContractId;
        if (original.MaterialCompanyId is long company)
            cmd.Parameters.Add("@company", SqlDbType.BigInt).Value = company;
        cmd.Parameters.Add("@supplier", SqlDbType.BigInt).Value = (object?)supplier?.Id ?? DBNull.Value;
        for (var i = 0; i < (count ?? createTargets.Length); i++)
            cmd.Parameters.Add($"@position{i}", SqlDbType.BigInt).Value = createTargets[offset + i].PositionId;
    }

    private const int TouchBytes = sizeof(long) + sizeof(int) + TouchNameLimit * sizeof(ushort);
    private int BatchIdBytes => SqlWriteGeneratedIds.PayloadBytes(createTargets.Length);
    private int BatchTouchEnd => BatchIdBytes + createTargets.Length * TouchBytes;
    private int BatchProofBytes => BatchTouchEnd + SupplierProofBytes;

    internal byte[] EncodeBatchProof(CreatedProof[] proofs)
    {
        if (proofs.Length < (IsSummaryMixed ? 1 : 2) || proofs.Length != createTargets.Length)
            throw new InvalidDataException("Нет полного подтверждения закупок.");
        var payload = new byte[BatchProofBytes];
        SqlWriteGeneratedIds.Encode(Intent, FixtureNonce, proofs.Select(p => p.Id).ToArray()).CopyTo(payload, 0);
        using var stream = new MemoryStream(payload, writable: true);
        using var writer = new BinaryWriter(stream);
        for (var i = 0; i < proofs.Length; i++)
        {
            if (proofs[i].Supplier != (selected ?? proofs[0].Supplier))
                throw new InvalidDataException("Изменился поставщик в подтверждении.");
            stream.Position = BatchIdBytes + i * TouchBytes;
            WriteTouch(writer, proofs[i]);
        }
        WriteSupplierProof(writer, BatchTouchEnd, proofs[0].Supplier);
        return payload;
    }

    internal CreatedProof[] DecodeBatchProof(byte[] payload, SqlWriteGeneratedIds.RequestIdentity identity)
    {
        if (payload.Length != BatchProofBytes)
            throw new InvalidDataException("Неверный размер подтверждения закупок.");
        var ids = SqlWriteGeneratedIds.Decode(payload[..BatchIdBytes], identity, FixtureNonce, createTargets.Length);
        using var stream = new MemoryStream(payload, writable: false) { Position = BatchIdBytes };
        using var reader = new BinaryReader(stream);
        stream.Position = BatchTouchEnd;
        var supplier = ReadSupplierProof(reader);
        stream.Position = BatchIdBytes;
        return ids.Select(id =>
        {
            var (at, by) = ReadTouch(reader);
            return new CreatedProof(id, at, by, supplier);
        }).ToArray();
    }

    private CreatedProof[] ReadBatchProof(SqlConnection conn, SqlTransaction tx,
        SqlWriteGeneratedIds.RequestIdentity identity, CancellationToken token) =>
        DecodeBatchProof(ReadProofPayload(conn, tx, identity, token, BatchProofBytes), identity);

    private SupplierPrepared PrepareReassignment(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent,
        SqlProcurementFieldOriginal row, bool workbook, CreatedProof? prior)
    {
        var stage=PrepareReassignmentEffects(conn,tx,row,workbook,prior);
        var native=ReadReassignmentNative(conn,tx);
        return new SupplierPrepared(this, conn, tx, earlier =>
        {
            if(workbook)stage.RequireOriginalState(null);
            var (supplier,to)=stage.Write(earlier);
            var proof = new CreatedProof(row.ProcurementId, default, "", supplier);
            var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)))
                { GeneratedIdentity = EncodeProof(intent, proof) };
            return SupplierTerminal(conn, tx, receipt, () =>
            {
                RequireSummaryLeaf(conn, tx, default);
                materialGroup?.RequireCurrent(conn, tx);
                RequireDirectory(conn, tx, rows.Select(OldSupplier).ToArray(), supplier);
                if (!native.SequenceEqual(ReadReassignmentNative(conn, tx)) ||
                    !MatchesReassignment(conn, tx, to) || !workbook && ReadProtectedProof(conn, tx, new(intent), default) != proof)
                    throw new SqlWriteDependencyException("После журнала назначение поставщика изменилось.");
            });
        });
    }

    private sealed record ReassignmentStage(Action<SqlProcurementFieldOriginal[]?> RequireOriginalState,
        Func<SqlSummaryWorkbookSupplierDirectoryProof?,(SqlServerSuppliers.Identity Supplier,SqlServerSuppliers.Identity?[] To)> Write);

    private ReassignmentStage PrepareReassignmentEffects(SqlConnection conn,SqlTransaction tx,SqlProcurementFieldOriginal row,
        bool workbook,CreatedProof? prior)
    {
        if (prior is not null && prior.Id != row.ProcurementId)
            throw new SqlWriteDependencyException("Квитанция относится к другой закупке.");
        var old = rows.Select(OldSupplier).ToArray();
        var from = delete ? AssignedToAll(prior!.Supplier) : old;
        if(retainedClear && delete)from=AssignedToAll(null);
        void RequireOriginalState(SqlProcurementFieldOriginal[]? rebased)
        {
            RequireSummaryLeaf(conn, tx, default);
            materialGroup?.RequireCurrent(conn, tx);
            if (workbook) RequireDirectory(conn, tx, old, prior?.Supplier ?? selected);
            if (!MatchesReassignment(conn, tx, from,out _,rebased))
                throw new SqlWriteDependencyException("Назначение или принадлежность закупки изменились.");
        }
        RequireOriginalState(null);
        var resolveSupplier = PrepareSupplierChoice(conn, tx, workbook, prior?.Supplier ?? selected);
        return new ReassignmentStage(RequireOriginalState,earlier=>
        {
            var supplier = resolveSupplier(earlier);
            var to = delete ? old : AssignedToAll(supplier);
            if(retainedClear && !delete)to=AssignedToAll(null);
            RequireDirectory(conn, tx, old, supplier);
            var changed = from.Zip(to).Count(pair => pair.First != pair.Second);
            if(retainedWorkbookCurrent is not null && changed!=1)throw InvalidLink();
            if (changed != 0)
            {
                WriteReassignedBatch(conn, tx, from, to, changed);
                if (summaryLeaves && rows.Length == 1)
                    SqlServerCostSummary.LogSupplierAssignment(conn, tx, row.PositionId, delete ? old[0]?.Name ?? "" : retainedClear ? "" : requestedName ?? supplier.Name);
                else if (summaryLeaves)
                    foreach (var part in Enumerable.Range(0, rows.Length).Where(i => from[i] != to[i])
                        .Select(i => (rows[i].PositionId, delete ? old[i]?.Name ?? "" : requestedName ?? supplier.Name))
                        .Chunk(SqlProcurementFieldCommand.MaxPositions))
                        SqlServerCostSummary.LogSupplierAssignmentChanges(conn, tx, part);
                else if (delete && old.Distinct().Count() > 1)
                    SqlServerCostOperations.LogMaterialSupplierMixedUndo(conn, tx, row.ContractId, changed);
                else
                    SqlServerCostOperations.LogMaterialSupplierAssignment(conn, tx, row.ContractId,
                        delete ? old[0]?.Name ?? "" : requestedName ?? supplier.Name, changed);
            }

            return (supplier,to);
        });
    }

    private void WriteReassignedBatch(SqlConnection conn, SqlTransaction tx,
        SqlServerSuppliers.Identity?[] from, SqlServerSuppliers.Identity?[] to, int changed)
    {
        using var cmd = new SqlCommand(ReassignmentSql(rows.Length), conn, tx);
        BindPairs(cmd);
        cmd.Parameters.Add("@count", SqlDbType.Int).Value = changed;
        cmd.Parameters.Add("@cid", SqlDbType.BigInt).Value = original.ContractId;
        for (var i = 0; i < rows.Length; i++)
        {
            cmd.Parameters.Add($"@before{i}", SqlDbType.BigInt).Value = (object?)from[i]?.Id ?? DBNull.Value;
            cmd.Parameters.Add($"@after{i}", SqlDbType.BigInt).Value = (object?)to[i]?.Id ?? DBNull.Value;
        }
        cmd.Parameters.Add("@user", SqlDbType.NVarChar, TouchNameLimit).Value = summaryLeaves ? ChangeLog.CurrentUser : Environment.UserName;
        cmd.ExecuteNonQuery();
    }

    private void RequireSummaryLeaf(SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        if (!summaryLeaves && (rows.Length == 0 || original.ParentId is not null)) return;
        SqlProcurementFieldCommand.RequireSummaryLeafSelection(conn, tx, rows.Select(row => row.PositionId).ToArray(), token, summaryLeaves,summaryFacts);
    }

    private SqlServerSuppliers.Identity?[] AssignedToAll(SqlServerSuppliers.Identity? supplier) =>
        Enumerable.Repeat<SqlServerSuppliers.Identity?>(supplier, rows.Length).ToArray();

    private static SqlServerSuppliers.Identity? OldSupplier(SqlProcurementFieldOriginal row) =>
        row.Value.Value is long id ? new(id, row.SupplierName!) : null;

    internal static string ExactPairs(int count) => string.Join(" OR ", Enumerable.Range(0, count)
        .Select(i => $"(pr.id=@procurement{i} AND pr.position_id=@position{i})"));

    internal static string ReassignmentSql(int count)
    {
        if (count is < 1 or > MaxMaterialsReassignmentPositions)
            throw new ArgumentOutOfRangeException(nameof(count));
        var positions = string.Join(",", Enumerable.Range(0, count).Select(i => $"@position{i}"));
        return SqlServerCostOperations.MaterialSupplierUpdateSql(positions, "", exactAssignmentRows: count) +
            "IF @@ROWCOUNT<>@count THROW 51006,'Exact supplier assignment changed',1;";
    }

    private void BindPairs(SqlCommand cmd)=>BindPairs(cmd,rows);

    private static void BindPairs(SqlCommand cmd,IReadOnlyList<SqlProcurementFieldOriginal> rows)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            cmd.Parameters.Add($"@procurement{i}", SqlDbType.BigInt).Value = rows[i].ProcurementId;
            cmd.Parameters.Add($"@position{i}", SqlDbType.BigInt).Value = rows[i].PositionId;
        }
    }

    private object?[] ReadReassignmentNative(SqlConnection conn, SqlTransaction tx)=>ReadRetainedSupplierNative(conn,tx,rows);

    // Both existing-ID and free-name fact reassignment retain the exact
    // native procurement history. No separate partial history decoder.
    internal static object?[] ReadRetainedSupplierNative(SqlConnection conn,SqlTransaction tx,IReadOnlyList<SqlProcurementFieldOriginal> rows)
    {
        if (!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel!=IsolationLevel.ReadCommitted ||
            rows.Count is <1 or >MaxMaterialsReassignmentPositions ||
            rows.Select(r=>r.PositionId).Distinct().Count()!=rows.Count || rows.Select(r=>r.ProcurementId).Distinct().Count()!=rows.Count)
            throw new SqlWriteDependencyException("Требуется полный нативный состав закупок.");

        // One payload budget across the selected rows, excluding only the
        // assigned supplier and the touch columns updated by the legacy DML.
        using var cmd = new SqlCommand(RetainedNativeQuery(ExactPairs(rows.Count),writing:true,workbook:false),conn,tx);
        BindPairs(cmd,rows);
        cmd.Parameters.Add("@maxBytes", SqlDbType.Int).Value = SqlWriteBinaryCodec.MaxPayloadBytes;
        using var reader = cmd.ExecuteReader();
        return DecodeRetainedSupplierNative(reader,rows.Count);
    }

    internal static object?[] DecodeRetainedSupplierNative(System.Data.Common.DbDataReader reader,int count)
    {
        if (count is <1 or >MaxMaterialsReassignmentPositions) throw new ArgumentOutOfRangeException(nameof(count));
        var proof = new object?[RetainedNativeColumns.Length * count];
        for (var offset = 0; offset < proof.Length; offset += RetainedNativeColumns.Length)
        {
            if (reader.FieldCount != RetainedNativeColumns.Length || !reader.Read())
                throw new SqlWriteDependencyException("Изменилась строка закупки или превышен лимит точной сверки.");
            DecodeRetainedFields(reader,proof.AsSpan(offset,RetainedNativeColumns.Length));
        }
        if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Закупка не однозначна.");
        return proof;
    }


    private static readonly string[] RetainedNativeColumns =
        ["source","stage","order_ref","invoice_ref","paid_date","due_date","cost_price","responsible",
            "replacement","direct_to_site","note","buy_name"];

    private static string RetainedNativeQuery(string selected,bool writing,bool workbook)
    {
        var hint=writing?" WITH(UPDLOCK,HOLDLOCK)":"";
        var fields=string.Join(",",RetainedNativeColumns.Select(column=>workbook && column is ("replacement" or "note" or "buy_name")
            ? $"CASE WHEN q.payload_bytes<=@maxBytes THEN q.{column} END AS {column}"
            : "q."+column));
        var metadata=workbook
            ? ",q.position_id,q.id,q.supplier_id,s.name,q.updated_at,q.updated_by,q.payload_bytes," +
                "CONVERT(bit,CASE WHEN "+SqlServerExcelExistingUpdate.ProtectedProcurement+" THEN 1 ELSE 0 END)"
            : "";
        // A workbook read never filters an oversized or protected physical
        // row out of existence. We keep metadata and reject it in the decoder.
        var directory=workbook?" LEFT JOIN dbo.suppliers s"+(writing?" WITH(HOLDLOCK)":"")+" ON s.id=q.supplier_id":"";
        return $"""
            SELECT {fields}{metadata}
              FROM (SELECT pr.*,SUM(CONVERT(bigint,COALESCE(DATALENGTH(replacement),0))+
                         COALESCE(DATALENGTH(note),0)+COALESCE(DATALENGTH(buy_name),0)) OVER () AS payload_bytes
                      FROM dbo.procurement pr{hint}
                     WHERE {selected}) AS q{directory}
            """+(workbook?" ORDER BY q.id;":" WHERE q.payload_bytes<=@maxBytes ORDER BY q.id;");
    }

    private static void DecodeRetainedFields(System.Data.Common.DbDataReader reader,Span<object?> fields)
    {
        for(var i=0;i<RetainedNativeColumns.Length;i++)
            fields[i]=reader.IsDBNull(i)?null:i==6
                ? BitConverter.DoubleToInt64Bits(reader.GetDouble(i)):reader.GetValue(i);
    }

    // Shared typed native witness for the identity-only and supplier-linked
    // workbook paths. This read does not infer a supplier or accept a stale
    // row: caller separately validates its exact ordinary native owner.
    internal static SqlSummaryWorkbookRetainedProcurement? ReadWorkbookRetainedProcurement(SqlConnection conn,SqlTransaction tx,
        long position,CancellationToken token)
    {
        if(position<=0 || !ReferenceEquals(tx.Connection,conn) ||
            tx.IsolationLevel is not (IsolationLevel.ReadCommitted or IsolationLevel.Snapshot))
            throw new SqlWriteDependencyException("Exact workbook procurement snapshot required.");
        using var cmd=new SqlCommand(RetainedNativeQuery("pr.position_id=@position",
            tx.IsolationLevel==IsolationLevel.ReadCommitted,workbook:true),conn,tx);
        cmd.Parameters.Add("@position",SqlDbType.BigInt).Value=position;
        cmd.Parameters.Add("@maxBytes",SqlDbType.Int).Value=SqlWriteBinaryCodec.MaxPayloadBytes;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        return DecodeWorkbookRetainedProcurement(reader,position);
    }

    internal static SqlSummaryWorkbookRetainedProcurement? DecodeWorkbookRetainedProcurement(
        System.Data.Common.DbDataReader reader,long position)
    {
        if(position<=0 || reader.FieldCount!=RetainedNativeColumns.Length+8)
            throw new InvalidDataException("Invalid workbook procurement projection.");
        if(!reader.Read())
        {
            if(reader.NextResult())throw new InvalidDataException("Unexpected workbook procurement result.");
            return null;
        }
        var offset=RetainedNativeColumns.Length;
        var id=SqlInteger.ReadInt64(reader,offset+1);
        if(SqlInteger.ReadInt64(reader,offset)!=position || id<=0 ||
            SqlInteger.ReadInt64(reader,offset+6)>SqlWriteBinaryCodec.MaxPayloadBytes || SqlFlag.Read(reader,offset+7))
            throw new SqlWriteDependencyException("Protected procurement or native payload changed.");
        var fields=new object?[RetainedNativeColumns.Length];
        DecodeRetainedFields(reader,fields);
        // Keep exact raw source semantics; do not convert a retained shop or
        // a native NULL/ambiguous stage into a new buy plan.
        if(fields[0] is not "buy" || fields[1] is not ("" or "none" or "plan") ||
            fields[2] is not "" || fields[3] is not "" || fields[4] is not null || fields[5] is not null ||
            fields[6] is not null || fields[8] is not "" || fields[9] is null || SqlFlag.Require(fields[9]))
            throw new SqlWriteDependencyException("Only untouched planned buy procurement may be retained.");
        SqlServerSuppliers.Identity? supplier=null;
        if(!reader.IsDBNull(offset+2))
        {
            var supplierId=SqlInteger.ReadInt64(reader,offset+2);
            if(supplierId<=0 || reader.IsDBNull(offset+3))
                throw new SqlWriteDependencyException("Retained procurement supplier identity changed.");
            supplier=new(supplierId,reader.GetString(offset+3));
            if(string.IsNullOrEmpty(supplier.Value.Name))throw new SqlWriteDependencyException("Missing supplier name.");
        }
        else if(!reader.IsDBNull(offset+3))throw new InvalidDataException("Unexpected retained supplier name.");
        var at=reader.IsDBNull(offset+4)?(DateTime?)null:reader.GetDateTime(offset+4);
        var by=reader.IsDBNull(offset+5)?null:reader.GetString(offset+5);
        var digest=SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            SqlWriteBinaryCodec.Text(writer,"summary-retained-procurement-v1");
            foreach(var field in fields)SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(field));
        });
        if(reader.Read() || reader.NextResult())throw new SqlWriteDependencyException("Retained procurement is not unique.");
        return new(position,id,supplier,at,by,digest);
    }

    private static void RequireDirectory(SqlConnection conn, SqlTransaction tx,
        SqlServerSuppliers.Identity?[] old, SqlServerSuppliers.Identity? assigned)
    {
        var lockHint = tx.IsolationLevel == IsolationLevel.ReadCommitted ? " WITH(HOLDLOCK)" : "";
        var choices = old.Append(assigned).OfType<SqlServerSuppliers.Identity>().Distinct().OrderBy(s => s.Id).ToArray();
        if (choices.Length == 0) return;
        using var cmd = new SqlCommand("SELECT id,name FROM dbo.suppliers" + lockHint +
            " WHERE id IN (" + string.Join(",", Enumerable.Range(0, choices.Length).Select(i => $"@supplier{i}")) +
            ") ORDER BY id;", conn, tx);
        for (var i = 0; i < choices.Length; i++)
            cmd.Parameters.Add($"@supplier{i}", SqlDbType.BigInt).Value = choices[i].Id;
        using var reader = cmd.ExecuteReader();
        foreach (var choice in choices)
            if (!reader.Read() || SqlInteger.ReadInt64(reader, 0) != choice.Id || reader.IsDBNull(1) ||
                !string.Equals(reader.GetString(1), choice.Name, StringComparison.Ordinal))
                throw new SqlWriteDependencyException("Изменилось точное имя поставщика.");
        if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Поставщик не однозначен.");
    }

    private bool MatchesReassignment(SqlConnection conn, SqlTransaction tx, SqlServerSuppliers.Identity?[] expected) =>
        MatchesReassignment(conn,tx,expected,out _);

    private bool MatchesReassignment(SqlConnection conn, SqlTransaction tx, SqlServerSuppliers.Identity?[] expected,
        out SqlProcurementFieldOriginal[] current, SqlProcurementFieldOriginal[]? rebased=null)
    {
        current = SqlProcurementFieldOriginal.ReadCurrent(conn, tx,
            rows.Select(r => (r.ContractId, r.PositionId)).ToArray(),
            SqlProcurementField.Supplier, schema32Fixture: true, materialSupplier: true).OrderBy(r=>r.PositionId).ToArray();
        return MatchesReassignment(current,expected,rebased);
    }

    private bool MatchesReassignment(IReadOnlyList<SqlProcurementFieldOriginal> current, SqlServerSuppliers.Identity?[] expected,
        SqlProcurementFieldOriginal[]? rebased=null)
    {
        var rows=rebased??this.rows;
        return current.Count == rows.Length && rows.Zip(current, expected).All(pair =>
            pair.First.SameOwnership(pair.Second) &&
            (!summaryLeaves || Equals(pair.First.Companion, pair.Second.Companion)) &&
            pair.Second.Value.Equals(SqlWriteValue.From(pair.Third?.Id)) &&
            string.Equals(pair.Second.SupplierName, pair.Third?.Name, StringComparison.Ordinal));
    }

    // Directory-backed reassignment of existing procurement. The Materials
    // addressed ACK uses this already admitted physical pairing or exact
    // same-name/unit membership; mixed creation and supplier transitions
    // still require their own separately protected terminal witnesses.
    internal bool IsOwnedSummaryReassignment => summaryLeaves && !procurementAssignment && rows.Length!=0 &&
        createTargets.Length==0 && (requestedName is not null || retainedWorkbookCurrent is not null);
    internal bool IsOwnedMaterialReassignment => !summaryLeaves && !procurementAssignment &&
        rows.Length is >=1 and <=MaxMaterialsReassignmentPositions && createTargets.Length==0 &&
        requestedName is not null && summaryFacts is null && rows[0].LegalOwner is null &&
        (materialGroup is null || materialGroup is {IsOwnedMaterials:true,Mode:SqlCostGroupMode.Same} &&
            rows.All(row=>row.NativeParentId is null));
    internal bool MayCreateMaterialReassignmentSupplier => IsOwnedMaterialReassignment && previous is null && !delete;
    internal IEnumerable<long> SummaryReassignmentPositionIds => rows.Select(r=>r.PositionId);
    internal bool IsOwnedSummaryCreation => summaryLeaves && !procurementAssignment && (rows.Length==0 || IsSummaryMixed) && summaryFirstName is not null;
    internal bool IsOwnedMaterialCreation => !summaryLeaves && !procurementAssignment && rows.Length==0 && summaryFirstName is null;
    internal sealed record CreationReadback(bool Delete,
        IReadOnlyList<(SqlMaterialSupplierAbsence Absence,long? CatalogId,CreatedProof Proof)> Created,
        IReadOnlyList<(SqlProcurementFieldOriginal Before,SqlProcurementFieldOriginal After)> Existing,
        IReadOnlyList<SqlProcurementFieldCommand.SummaryFactWitness>? ExistingFacts)
    {
        internal SqlWriteReceipt? VerifiedReceipt { get; init; }
    }

    // Only the same persisted generated payload and exact terminal native read can
    // expose this transition. No name-to-ID guess, receipt replay or second SELECT.
    internal CreationReadback? ConfirmedCreation(SqlWriteReceipt receipt,byte[] payload,
        IReadOnlyList<SqlProcurementFieldOriginal>? existing=null)
    {
        if(!IsOwnedSummaryCreation && !IsOwnedMaterialCreation || receipt.OperationId!=Intent.OperationId ||
            receipt.ClientSessionId!=Intent.ClientSessionId || receipt.RequestFingerprint!=Intent.RequestFingerprint ||
            receipt.GeneratedIdentity is not {} generated || !generated.AsSpan().SequenceEqual(payload) ||
            !receipt.Changes.SequenceEqual(Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))))return null;
        var targets=createTargets.Length==0?new[]{original}:createTargets;
        var proofs=createTargets.Length==0?new[]{DecodeProof(payload,new(Intent))}:DecodeBatchProof(payload,new(Intent));
        if(proofs.Length!=targets.Length || proofs.Any(p=>p.Id<=0 || p.Supplier.Id<=0 || p.Supplier!=proofs[0].Supplier) ||
            proofs.Select(p=>p.Id).Distinct().Count()!=proofs.Length ||
            proofs.Any(p=>rows.Any(r=>r.ProcurementId==p.Id)))return null;
        existing??=[];
        if(existing.Count!=rows.Length || !MatchesReassignment(existing,delete?rows.Select(OldSupplier).ToArray():AssignedToAll(proofs[0].Supplier)))return null;
        var changed=rows.Zip(existing,(before,after)=>(Before:delete?before.WithConfirmed(SqlWriteValue.From(proofs[0].Supplier.Id),before.Companion,proofs[0].Supplier.Name):before,
            After:after)).ToArray();
        var created=targets.Select((absence,i)=>(Absence:absence,CatalogId:summaryBatchCatalogIds is null?summaryCatalogId:summaryBatchCatalogIds[absence.PositionId],Proof:proofs[i])).ToArray();
        return new(delete,created,changed,summaryFacts) {VerifiedReceipt=receipt};
    }

    // Called with the protected payload and current native rows already read in this Snapshot.
    // Inverse's true before is the previously assigned generated native ID, not its name.
    internal IReadOnlyList<(SqlProcurementFieldOriginal Before,SqlProcurementFieldOriginal After)>? ConfirmedSummaryReassignment(
        SqlWriteReceipt receipt, byte[] payload, IReadOnlyList<SqlProcurementFieldOriginal> current)
    {
        return IsOwnedSummaryReassignment ? ConfirmedReassignment(receipt,payload,current) : null;
    }

    internal IReadOnlyList<(SqlProcurementFieldOriginal Before,SqlProcurementFieldOriginal After)>? ConfirmedMaterialReassignment(
        SqlWriteReceipt receipt, byte[] payload, IReadOnlyList<SqlProcurementFieldOriginal> current) =>
        IsOwnedMaterialReassignment ? ConfirmedReassignment(receipt,payload,current) : null;

    private IReadOnlyList<(SqlProcurementFieldOriginal Before,SqlProcurementFieldOriginal After)>? ConfirmedReassignment(
        SqlWriteReceipt receipt, byte[] payload, IReadOnlyList<SqlProcurementFieldOriginal> current)
    {
        if(receipt.OperationId!=Intent.OperationId || receipt.ClientSessionId!=Intent.ClientSessionId ||
            receipt.RequestFingerprint!=Intent.RequestFingerprint || receipt.GeneratedIdentity is not {} generated ||
            !generated.AsSpan().SequenceEqual(payload) ||
            !receipt.Changes.SequenceEqual(Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))))return null;
        var proof=DecodeProof(payload,new(Intent));
        if(proof.Id!=rows[0].ProcurementId || !MatchesReassignment(current,delete?rows.Select(OldSupplier).ToArray():AssignedToAll(proof.Supplier)) ||
            !summaryLeaves && current.Zip(rows).Any(pair=>!Equals(pair.First.Companion,pair.Second.Companion)))return null;
        return rows.Zip(current,(before,after)=>(Before:delete?before.WithConfirmed(SqlWriteValue.From(proof.Supplier.Id),before.Companion,proof.Supplier.Name):before,
            After:after)).ToArray();
    }

    // Two explicit, unrelated empty KP roots may share the FIFO, never an intent or Undo.
    // Reassignment/by-name/group/inverse commands retain their existing single-owner route.
    private bool IsKnownFirstRoot => previous is null && !delete && !procurementAssignment &&
        selected is { Id: > 0 } && requestedName is null && summaryCatalogId is null &&
        materialGroup is null && rows.Length == 0 && createTargets.Length == 0 &&
        original is { ParentId:null, Locked:false, OrdinaryRootForm:"" or "kp", MaterialCompanyId:null } &&
        Intent.Changes is [{ Target.Field: "material_supplier_creation" }];

    internal bool IsKnownFirstSummaryRoot => summaryLeaves && IsKnownFirstRoot &&
        selected is {} supplier && summaryFirstName==supplier.Name;
    internal bool IsKnownFirstMaterialRoot => !summaryLeaves && IsKnownFirstRoot && summaryFirstName is null;

    // Readback-only witness for an actual single company creation. The plain
    // independent FIFO marker stays NULL-company, and no new write is granted.
    internal SqlMaterialSupplierAbsence? KnownFirstCompanyMaterialAbsence(SqlSectionIdentity owner) =>
        IsOwnedMaterialCreation && previous is null && !delete && selected is {Id:>0} && requestedName is null &&
        materialGroup is null && createTargets.Length==0 && Intent.AtomicGroupId is null &&
        owner is {Kind:"kp",Schema32Fixture:true,Locked:false,CompanyId:>0,StageOf:null,
            AgreementId:null,BaseContractId:null,AnnexNumber:"",Form:"" or "kp"} &&
        original is {ParentId:null,Locked:false,LockedAt:null,OrdinaryRootForm:"" or "kp",
            MaterialCompanyId:>0,CompanyCatalog:{Value:null or long}} && string.IsNullOrEmpty(original.LockedBy) &&
        original.MaterialCompanyId==owner.CompanyId && original.ContractId==owner.ContractId &&
        original.ObjectId==owner.ObjectId && original.ProtocolEpoch==owner.ProtocolEpoch &&
        original.OrdinaryRootForm==owner.Form && Intent.ProtocolEpoch==owner.ProtocolEpoch &&
        Intent.Changes is [var change] && change.Target==new SqlWriteTarget(SqlWriteEntity.Position,original.PositionId,"material_supplier_creation") &&
        change.Expected.Value is null ? original:null;

    // A company Materials first assignment is one actual supplier slot in
    // the existing financial FIFO, NOT a note or a financial scalar. Its
    // private opening seals keep the generated procurement out of the editor
    // basis until the native receipt has been read in the terminal Snapshot.
    internal sealed class CompanyFirstMaterial
    {
        internal SqlWritePreparedCommand Prepared {get;}
        internal SqlMaterialSupplierAbsence Absence {get;}
        private readonly SqlMaterialSupplierCreateCommand command;
        private readonly SqlEstimateIdentityOriginal source;
        private readonly SqlFinancialGraphOriginal opening;
        private readonly SqlFinancialGraphCommand.FinancialRootSeries series;
        private readonly SqlMaterialMarkupOriginal before;

        private CompanyFirstMaterial(SqlWritePreparedCommand prepared,SqlMaterialSupplierCreateCommand command,
            SqlMaterialSupplierAbsence absence,SqlEstimateIdentityOriginal source,SqlFinancialGraphOriginal opening,
            SqlFinancialGraphCommand.FinancialRootSeries series,SqlMaterialMarkupOriginal before)
        {
            Prepared=prepared;this.command=command;Absence=absence;this.source=source;
            this.opening=opening;this.series=series;this.before=before;
        }

        internal static CompanyFirstMaterial? Capture(SqlWritePreparedCommand prepared,SqlMaterialSupplierAbsence frozen,
            SqlEstimateIdentityOriginal source,SqlFinancialGraphOriginal opening,SqlFinancialGraphCommand.FinancialRootSeries series)
        {
            if(prepared.Adapter is not SqlMaterialSupplierCreateCommand command || !ReferenceEquals(command.Intent,prepared.Intent) ||
                prepared.FixtureNonce!=source.Nonce || command.FixtureNonce!=source.Nonce || source.Nonce!=opening.FixtureNonce ||
                !source.EstimateCells || opening.EstimateCells || opening.SummaryLink is not null || source.Owner!=opening.Identity ||
                command.KnownFirstCompanyMaterialAbsence(opening.Identity)!=frozen ||
                opening.IndependentCompanyQuantities?.Contains(frozen.PositionId)!=true ||
                !series.CanReserve(opening,frozen.PositionId,"price") ||
                !series.Operands.TryGetValue(frozen.PositionId,out var before) || before is not {ProcurementId:null,Fact.Value:null} ||
                !source.Rows.TryGetValue(frozen.PositionId,out var root) || source.HasChildren(root.Id) || SqlEstimateIdentityOriginal.Summary(root) ||
                root is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false} || root.System!=frozen.SystemId ||
                !root.Name.MatchesNative(frozen.Name) || !root.Unit.MatchesNative(frozen.Unit) || !root.Catalog.Equals(frozen.CompanyCatalog) ||
                before.Sale.Identity.SystemId!=root.System || !before.Sale.Identity.Name.Equals(root.Name) ||
                !before.Sale.Identity.Unit.Equals(root.Unit) || !before.Sale.Identity.CatalogId.Equals(root.Catalog) ||
                !before.Plan.Formulas.Equals(root.Formulas) || before.Quantity?.Equals(root.Quantity)!=true ||
                !prepared.DomainScope.Requests.SequenceEqual(command.PrepareScope(command.Intent).Requests))return null;
            return new(prepared,command,frozen,source,opening,series,before);
        }

        internal bool CanFollow(SqlFinancialGraphCommand.FinancialRootSeries.Reservation number) =>
            number.Position!=Absence.PositionId && number.Previous is null && number.Label is null &&
            number.Field is ("price" or "purchase_price") && series.ReservationScope(opening,number) is {} scope &&
            !Prepared.DomainScope.ConflictsWith(scope);

        // Only shape/ownership evidence for a real own completion. This does
        // not assert COMMIT: the caller still needs the actual queue ACK.
        internal CreatedProof? ReceiptProof(SqlWriteReceipt receipt,Guid session)
        {
            if(session==Guid.Empty || command.Intent.ClientSessionId!=session || receipt.ClientSessionId!=session ||
                receipt.OperationId!=command.Intent.OperationId || receipt.RequestFingerprint!=command.Intent.RequestFingerprint ||
                receipt.GeneratedIdentity is not {} generated || command.Intent.Changes is not [var requested] ||
                receipt.Changes is not [var actual] || actual.Target!=requested.Target ||
                !actual.Before.Equals(requested.Expected) || !actual.After.Equals(requested.Desired) ||
                actual.Before.Value is not null || command.selected is not {} chosen || !actual.After.MatchesNative(chosen.Id))return null;
            try
            {
                var proof=command.DecodeProof(generated,new(command.Intent));
                return proof.Id>0 && proof.Supplier==chosen?proof:null;
            }
            catch(Exception ex) when(ex is InvalidDataException or EndOfStreamException or ArgumentException or OverflowException){return null;}
        }

        // The first bounded pair has exactly one independent, sealed ordinary
        // numeric reservation AFTER the supplier slot. Keep its actual writer
        // and scope, and never accept a generated artifact as a rate receipt.
        internal bool MatchesPair(SqlFinancialGraphCommand.FinancialRootSeries.Reservation number,SqlFinancialGraphCommand next,
            IReadOnlyList<SqlWriteReceipt> receipts) => receipts is [var first,var second] &&
            ReceiptProof(first,command.Intent.ClientSessionId) is not null && CanFollow(number) &&
            first.OperationId!=second.OperationId && next.Intent.ProtocolEpoch==opening.Identity.ProtocolEpoch &&
            ReferenceEquals(next.Original.Graph,opening.Graph) && series.OwnsCommand(next,opening,number.Position,number.Field,number) &&
            series.OwnsReceipt(next,second,command.Intent.ClientSessionId) &&
            series.ReservationScope(opening,number) is {} scope && scope.Requests.SequenceEqual(next.PrepareScope(next.Intent).Requests);

        // The real generated payload and exact terminal native A are read
        // once. The caller verifies B separately with the existing financial
        // readback in this very Snapshot and publishes its complete result.
        internal CreationReadback? ReadCurrent(SqlConnection conn,SqlTransaction tx,SqlWriteReceipt receipt,Guid session,
            SqlFinancialGraphOriginal terminal,SqlEstimateIdentityOriginal currentSource,SqlMaterialMarkupOriginal actual,CancellationToken token)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            if(ReceiptProof(receipt,session) is not {} proof || terminal.Identity!=opening.Identity || terminal.FixtureNonce!=opening.FixtureNonce ||
                terminal.SummaryLink is not null || terminal.Graph.HasOtherContract || currentSource.Nonce!=source.Nonce ||
                !currentSource.EstimateCells || currentSource.Owner!=source.Owner ||
                !currentSource.Rows.TryGetValue(Absence.PositionId,out var row) || row!=source.Rows[Absence.PositionId] || currentSource.HasChildren(row.Id) ||
                opening.IndependentCompanyQuantities is not {} prior || terminal.IndependentCompanyQuantities is not {} fresh ||
                fresh.Contains(row.Id) || fresh.Count!=prior.Count-1 || !fresh.All(prior.Contains) ||
                !SqlFinancialGraphCommand.SameFinancialRootOperands(before with{ProcurementId=proof.Id},actual,
                    allowAdditionalQuantity:true,allowAdditionalWork:true,requireWorkPrice:before.WorkPrice is not null))return null;
            if(command.ReadReceiptValues(conn,tx,Absence.ContractId,token,receipt,out _,out var creation) is not {} native ||
                creation is not {Delete:false,Created:[var created],Existing.Count:0} || !ReferenceEquals(creation.VerifiedReceipt,receipt) ||
                created.Absence!=Absence || created.CatalogId is not null || created.Proof!=proof ||
                !receipt.Changes.All(c=>native.TryGetValue(c.Target,out var value) && value.Equals(c.After)) ||
                !SqlFinancialGraphCommand.IndependentCompanyRowsCurrent(conn,tx,terminal.Identity,[row.Id],token,
                    confirmedSupplierRoots:new Dictionary<long,long>{{row.Id,proof.Id}}))return null;
            return creation;
        }
    }

    internal static bool MatchesIndependentFirstMaterial(SqlEstimateIdentityOriginal source,SqlMaterialSupplierAbsence absence)
    {
        var owner=source.Owner;
        return source.EstimateCells && owner is {Schema32Fixture:true,Kind:"kp",Locked:false,CompanyId:null,
            AgreementId:null,BaseContractId:null,StageOf:null,AnnexNumber:""} &&
            absence is {ParentId:null,Locked:false,LockedBy:null,LockedAt:null,OrdinaryRootForm:"" or "kp"} &&
            owner.ContractId==absence.ContractId && owner.ObjectId==absence.ObjectId && owner.ProtocolEpoch==absence.ProtocolEpoch &&
            owner.Form==absence.OrdinaryRootForm && source.Rows.TryGetValue(absence.PositionId,out var row) &&
            row is {Parent:null,StageSource:null,SourceOwner:null,Outside:not true} && row.Catalog.Value is null &&
            !source.HasChildren(row.Id) && row.System==absence.SystemId && row.Name.MatchesNative(absence.Name) &&
            row.Unit.MatchesNative(absence.Unit) && SqlEstimateIdentityCommand.SupportsCostTabRootText(source,row.Id,"name");
    }

    internal bool MatchesFrozenIndependentFirstMaterial(SqlEstimateIdentityOriginal source,SqlMaterialSupplierAbsence frozen) =>
        IsKnownFirstMaterialRoot && original==frozen && FixtureNonce==source.Nonce &&
        MatchesIndependentFirstMaterial(source,original);

    // Only the already admitted first-creation command on explicit ordinary
    // roots. The published parent owns the exact catalog/native identity;
    // the Summary selection and this immutable command own the exact absence.
    internal bool IsIndependentFirstSummaryCreation => IsOwnedSummaryCreation &&
        previous is null && !delete && rows.Length == 0 && materialGroup is null &&
        (selected is {Id:>0} || exactFirstName && requestedName is {Length:>0}) &&
        (createTargets.Length==0?summaryCatalogId is null:summaryBatchCatalogIds is not null &&
            summaryBatchCatalogIds.Count==createTargets.Length && summaryBatchCatalogIds.Values.All(id=>id is null)) &&
        Intent.Changes.All(c=>c.Target is {Entity:SqlWriteEntity.Position,Field:"material_supplier_creation"} && c.Expected.Value is null);

    internal bool MatchesIndependentFirstSummary(SqlEstimateIdentityOriginal source,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> frozen,long priorPosition) =>
        IsIndependentFirstSummaryCreation && FixtureNonce==source.Nonce && Intent.ProtocolEpoch==source.Owner.ProtocolEpoch &&
        frozen.Count==Intent.Changes.Count && !frozen.ContainsKey(priorPosition) &&
        (createTargets.Length==0?new[]{original}:createTargets).All(absence=>
            frozen.TryGetValue(absence.PositionId,out var w) && w is
                {ProcurementId:0,SupplierId:null,SupplierName:null,NativeInvoiceFact:null,CatalogId:null,Source.Length:0} &&
            w.MatchesAbsence(absence,source.Owner.ProtocolEpoch,source.Owner.ContractId,absence.PositionId) &&
            MatchesIndependentFirstMaterial(source,absence));

    internal bool IndependentFirstSummaryRoot(SqlMaterialSupplierCreateCommand next) =>
        IsKnownFirstSummaryRoot && next.IsKnownFirstSummaryRoot && selected == next.selected &&
        FixtureNonce == next.FixtureNonce && original.ContractId == next.original.ContractId &&
        original.ObjectId == next.original.ObjectId && original.OrdinaryRootForm == next.original.OrdinaryRootForm &&
        Intent.ProtocolEpoch == next.Intent.ProtocolEpoch && Intent.ClientSessionId == next.Intent.ClientSessionId &&
        Intent.OperationId != next.Intent.OperationId && original.PositionId != next.original.PositionId;

    internal static IReadOnlySet<Guid> VerifyKnownFirstSummaryReceipts(SqlConnection conn, SqlTransaction tx,
        long contract, string nonce, Guid epoch, Guid session,
        (SqlMaterialSupplierCreateCommand Command, SqlWriteReceipt Receipt)[] writes, CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        var verified = new HashSet<Guid>();
        if (writes.Length is < 1 or > 2 || writes.Length == 2 && !writes[0].Command.IndependentFirstSummaryRoot(writes[1].Command))
            return verified;
        foreach (var (command, receipt) in writes)
        {
            token.ThrowIfCancellationRequested();
            if(writes.Length==1 && command.IsIndependentFirstSummaryCreation && !command.IsKnownFirstSummaryRoot)
            {
                if(command.FixtureNonce!=nonce || command.original.ContractId!=contract || command.Intent.ProtocolEpoch!=epoch ||
                    command.Intent.ClientSessionId!=session || command.ReadReceiptValues(conn,tx,contract,token,receipt,out _,out var creation) is not {} nativeCreation ||
                    creation is not {Delete:false,Existing.Count:0} || creation.Created.Count!=command.Intent.Changes.Count ||
                    receipt.Changes.Any(d=>!nativeCreation.TryGetValue(d.Target,out var value) || !value.Equals(d.After)))return new HashSet<Guid>();
                verified.Add(receipt.OperationId);
                continue;
            }
            if (!(command.IsKnownFirstSummaryRoot || writes.Length==1 && command.IsKnownFirstMaterialRoot) ||
                command.FixtureNonce != nonce || command.original.ContractId != contract ||
                command.Intent.ProtocolEpoch != epoch || command.Intent.ClientSessionId != session ||
                receipt.ClientSessionId != session || receipt.OperationId != command.Intent.OperationId ||
                receipt.RequestFingerprint != command.Intent.RequestFingerprint ||
                receipt.Changes is not [var delta] || receipt.GeneratedIdentity is not {} generated ||
                command.ReadReceiptValues(conn, tx, contract, token, generated) is not { } native ||
                !native.TryGetValue(delta.Target, out var value) || !value.Equals(delta.After)) return new HashSet<Guid>();
            verified.Add(receipt.OperationId);
        }
        return verified;
    }

    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>? ReadReceiptValues(
        SqlConnection conn, SqlTransaction tx, long contract, CancellationToken token, byte[]? expectedFirstProof = null) =>
        ReadReceiptValues(conn,tx,contract,token,expectedFirstProof,null,out _,out _);

    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>? ReadReceiptValues(
        SqlConnection conn,SqlTransaction tx,long contract,CancellationToken token,SqlWriteReceipt? ownedReceipt,
        out IReadOnlyList<(SqlProcurementFieldOriginal Before,SqlProcurementFieldOriginal After)>? summaryNative) =>
        ReadReceiptValues(conn,tx,contract,token,null,ownedReceipt,out summaryNative,out _);

    internal IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? ReadReceiptValues(
        SqlConnection conn,SqlTransaction tx,long contract,CancellationToken token,SqlWriteReceipt? ownedReceipt,
        out IReadOnlyList<(SqlProcurementFieldOriginal Before,SqlProcurementFieldOriginal After)>? summaryNative,
        out CreationReadback? creation) => ReadReceiptValues(conn,tx,contract,token,null,ownedReceipt,out summaryNative,out creation);

    private IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>? ReadReceiptValues(
        SqlConnection conn,SqlTransaction tx,long contract,CancellationToken token,byte[]? expectedFirstProof,SqlWriteReceipt? ownedReceipt,
        out IReadOnlyList<(SqlProcurementFieldOriginal Before,SqlProcurementFieldOriginal After)>? summaryNative,out CreationReadback? creation,
        byte[]? workbookProof = null)
    {
        summaryNative=null;creation=null;
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        if (contract != original.ContractId || expectedFirstProof is not null &&
            !(IsKnownFirstSummaryRoot || IsKnownFirstMaterialRoot)) return null;
        if (IsSummaryMixed)
        {
            var mixedPayload=workbookProof ?? ReadProofPayload(conn,tx,new(Intent),token,BatchProofBytes);
            var mixed=DecodeBatchProof(mixedPayload,new(Intent));
            if(!MatchesSummaryMixedResult(conn,tx,mixed,token,out var current))return null;
            if(ownedReceipt is not null)creation=ConfirmedCreation(ownedReceipt,mixedPayload,current);
            return Intent.Changes.ToDictionary(c=>c.Target,c=>c.Desired);
        }
        if (createTargets.Length > 1)
        {
            var batchPayload=workbookProof ?? ReadProofPayload(conn,tx,new(Intent),token,BatchProofBytes);
            var proofs=DecodeBatchProof(batchPayload,new(Intent));
            materialGroup?.RequireCurrent(conn, tx);
            if(!ReadNativeBatch(conn, tx, delete ? null : proofs, token, proofs[0].Supplier))return null;
            if(ownedReceipt is not null)creation=ConfirmedCreation(ownedReceipt,batchPayload);
            return Intent.Changes.ToDictionary(c=>c.Target,c=>c.Desired);
        }
        var request = new SqlWriteGeneratedIds.RequestIdentity(Intent);
        var payload = workbookProof ?? ReadProofPayload(conn, tx, request, token, ProofBytes);
        if (expectedFirstProof is not null && !expectedFirstProof.AsSpan().SequenceEqual(payload)) return null;
        var proof = DecodeProof(payload, request);
        if (reassignment is { } row)
        {
            RequireSummaryLeaf(conn, tx, token);
            materialGroup?.RequireCurrent(conn, tx);
            var old = rows.Select(OldSupplier).ToArray();
            RequireDirectory(conn, tx, old, proof.Supplier);
            if (proof.Id != row.ProcurementId || !MatchesReassignment(conn, tx, delete ? old : AssignedToAll(proof.Supplier),out var current))
                return null;
            if(ownedReceipt is not null)
                summaryNative=ConfirmedSummaryReassignment(ownedReceipt,payload,current) ??
                    ConfirmedMaterialReassignment(ownedReceipt,payload,current);
        }
        else
        {
            if(!ReadNative(conn,tx,delete?null:proof,token,proof.Supplier))return null;
            if(ownedReceipt is not null)creation=ConfirmedCreation(ownedReceipt,payload);
        }
        return Intent.Changes.ToDictionary(c=>c.Target,c=>c.Desired);
    }

    // Reuse the protected generated-ID header (intent+epoch+nonce), with an exact fixed native touch tail.
    internal byte[] EncodeProof(SqlWriteIntent intent, CreatedProof proof)
    {
        if(retainedClear && proof.Supplier!=selected)throw new InvalidDataException("Invalid retained clear proof anchor.");
        var payload = new byte[ProofBytes];
        SqlWriteGeneratedIds.Encode(intent, FixtureNonce, [proof.Id]).CopyTo(payload, 0);
        using var stream = new MemoryStream(payload, writable: true) { Position = GeneratedIdBytes };
        using var writer = new BinaryWriter(stream);
        WriteTouch(writer, proof);
        WriteSupplierProof(writer, ProtectedBytes, proof.Supplier);
        return payload;
    }

    private void WriteSupplierProof(BinaryWriter writer, int offset, SqlServerSuppliers.Identity supplier)
    {
        if (requestedName is null) return;
        if (supplier.Id <= 0 || supplier.Name is not { Length: >= 1 and <= SqlServerSuppliers.NameLimit })
            throw new InvalidDataException("Нет защищённого поставщика.");
        writer.BaseStream.Position = offset;
        writer.Write(supplier.Id);
        writer.Write(supplier.Name.Length);
        foreach (var ch in supplier.Name) writer.Write((ushort)ch);
    }

    private CreatedProof ReadProtectedProof(SqlConnection conn, SqlTransaction tx,
        SqlWriteGeneratedIds.RequestIdentity identity, CancellationToken token) =>
        DecodeProof(ReadProofPayload(conn, tx, identity, token, ProofBytes), identity);

    private static byte[] ReadProofPayload(SqlConnection conn, SqlTransaction tx,
        SqlWriteGeneratedIds.RequestIdentity identity, CancellationToken token, int size)
    {
        return SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, identity, size, token)
            ?? throw new InvalidDataException("Отсутствует защищённый ID закупки.");
    }

    internal CreatedProof DecodeProof(byte[] payload, SqlWriteGeneratedIds.RequestIdentity identity)
    {
        if (payload.Length != ProofBytes) throw new InvalidDataException("Неверный размер подтверждения поставщика.");
        var id = SqlWriteGeneratedIds.Decode(payload[..GeneratedIdBytes], identity, FixtureNonce, 1).Single();
        using var stream = new MemoryStream(payload, writable: false) { Position = GeneratedIdBytes };
        using var proof = new BinaryReader(stream);
        var (at, by) = ReadTouch(proof);
        return new(id, at, by, ReadSupplierProof(proof));
    }

    // A native name key can equate different Unicode spellings. Only this narrow
    // command promises an ordinal group label. Check the locked result before any
    // procurement DML and the protected identity again on readback/Undo/Redo.
    private SqlServerSuppliers.Identity CheckFirstSpelling(SqlServerSuppliers.Identity actual) =>
        !exactFirstName || actual.Id > 0 && string.Equals(actual.Name, requestedName, StringComparison.Ordinal)
            ? actual : throw new SqlWriteDependencyException("Имя в справочнике отличается. Выберите его точное написание.");

    internal string? PreviewFirstSpelling(long contract, long position, SqlServerCostSummary.SummarySupplierWitness witness) =>
        exactFirstName && previous is null && createTargets.Length == 0 && witness.CatalogId == summaryCatalogId &&
        witness.MatchesAbsence(original, original.ProtocolEpoch, contract, position) ? requestedName : null;

    // A displayed selection is not the supplier group's membership. The preview must
    // cover every forward target; a typed name is available only when SQL will enforce the spelling.
    internal string? PreviewFirstSummaryBatch(long contract, IReadOnlyDictionary<long, SqlServerCostSummary.SummarySupplierWitness> witnesses) =>
        previous is null && summaryFirstName is { Length: > 0 } name &&
        (selected is { } exact ? exact.Name == name : exactFirstName && requestedName == name) && rows.Length == 0 &&
        summaryBatchCatalogIds is not null && createTargets.Length >= 2 && createTargets.Length == witnesses.Count &&
        createTargets.All(t => witnesses.TryGetValue(t.PositionId, out var w) && w is
            { ProcurementId: 0, SupplierId: null, SupplierName: null, NativeInvoiceFact: null, Source.Length: 0 } &&
            summaryBatchCatalogIds.TryGetValue(t.PositionId, out var catalog) && w.CatalogId == catalog &&
            w.MatchesAbsence(t, original.ProtocolEpoch, contract, t.PositionId)) ? name : null;

    private SqlServerSuppliers.Identity ReadSupplierProof(BinaryReader proof)
    {
        if (selected is { } known) return known;

        var supplierId = proof.ReadInt64();
        var supplierLength = proof.ReadInt32();
        if (supplierId <= 0 || supplierLength is < 1 or > SqlServerSuppliers.NameLimit)
            throw new InvalidDataException("Нет защищённого поставщика.");
        Span<char> nativeName = stackalloc char[supplierLength];
        for (var i = 0; i < supplierLength; i++) nativeName[i] = (char)proof.ReadUInt16();
        for (var i = supplierLength; i < SqlServerSuppliers.NameLimit; i++)
            if (proof.ReadUInt16() != 0) throw new InvalidDataException("Неверное имя поставщика.");
        return CheckFirstSpelling(new(supplierId, new string(nativeName)));
    }

    private static void WriteTouch(BinaryWriter writer, CreatedProof proof) => WriteTouch(writer,proof.UpdatedAt,proof.UpdatedBy);

    internal static void WriteTouch(BinaryWriter writer,DateTime at,string by)
    {
        if (by.Length > TouchNameLimit) throw new InvalidDataException("Недопустимая отметка изменения закупки.");
        writer.Write(at.Ticks);
        writer.Write(by.Length);
        foreach (var ch in by) writer.Write((ushort)ch);
    }

    internal static (DateTime At, string By) ReadTouch(BinaryReader proof)
    {
        var ticks = proof.ReadInt64();
        var length = proof.ReadInt32();
        if (ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks || length is < 0 or > TouchNameLimit)
            throw new InvalidDataException("Недопустимая отметка изменения закупки.");
        Span<char> name = stackalloc char[length];
        for (var i = 0; i < length; i++) name[i] = (char)proof.ReadUInt16();
        for (var i = length; i < TouchNameLimit; i++)
            if (proof.ReadUInt16() != 0) throw new InvalidDataException("Недопустимая отметка изменения закупки.");
        return (new DateTime(ticks), new string(name));
    }

    private void BindIdentity(SqlCommand cmd, SqlServerSuppliers.Identity? supplier)
    {
        cmd.Parameters.Add("@position", SqlDbType.BigInt).Value = original.PositionId;
        cmd.Parameters.Add("@cid", SqlDbType.BigInt).Value = original.ContractId;
        cmd.Parameters.Add("@supplier", SqlDbType.BigInt).Value = (object?)supplier?.Id ?? DBNull.Value;
    }

    private const string UniquePositionKeySql = SqlWriteGeneratedIds.RequireFixtureColumnSql + """
        IF NOT EXISTS(SELECT 1 FROM sys.indexes i
            JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=1
            JOIN sys.columns col ON col.object_id=ic.object_id AND col.column_id=ic.column_id
            WHERE i.object_id=OBJECT_ID(N'dbo.procurement',N'U') AND i.type IN (1,2)
              AND i.is_unique=1 AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0
              AND col.name=N'position_id'
              AND NOT EXISTS(SELECT 1 FROM sys.index_columns tail WHERE tail.object_id=i.object_id
                  AND tail.index_id=i.index_id AND tail.key_ordinal>1))
          THROW 51006,'Native unique procurement position key is required',1;
        """;

    private bool ReadNative(SqlConnection conn, SqlTransaction tx, CreatedProof? proof, CancellationToken token,
        SqlServerSuppliers.Identity? supplier, bool requireKeyShape = false, NativeSupplierRoot? root = null)
    {
        var expected = root?.Absence ?? original;
        // Only a sealed workbook link may supply a changed name/unit/catalog.
        // Every owner, document, physical position and root shape stays frozen.
        if (root is not null && (summaryFirstName is null || root.CatalogId is <= 0 ||
            (expected with {Name=original.Name,Unit=original.Unit}) != original))
            throw new SqlWriteDependencyException("Supplier native root does not match the admitted owner.");
        var unresolvedCompanyPreflight = UnresolvedCompanyForward && supplier is null && proof is null && requireKeyShape;
        using var cmd = new SqlCommand((requireKeyShape ? UniquePositionKeySql : "") +
            NativeSql(tx.IsolationLevel == IsolationLevel.ReadCommitted, supplier is not null,
                summaryFirstName is not null, component: original.ParentId.HasValue,
                company: original.MaterialCompanyId is not null, unresolvedCompanyPreflight: unresolvedCompanyPreflight), conn, tx);
        BindIdentity(cmd, supplier);
        if (original.MaterialCompanyId is long company)
            cmd.Parameters.Add("@company", SqlDbType.BigInt).Value = company;
        if (original.ParentId is long parent)
            cmd.Parameters.Add("@componentParent", SqlDbType.BigInt).Value = parent;
        if (summaryFirstName is not null)
            cmd.Parameters.Add("@catalog", SqlDbType.BigInt).Value = (object?)(root is null ? summaryCatalogId : root.CatalogId) ?? DBNull.Value;
        cmd.Parameters.Add("@bytes", SqlDbType.BigInt).Value = 2L * expected.Name.Length;
        cmd.Parameters.Add("@metaBytes", SqlDbType.BigInt).Value = 2L * SqlWriteBinaryCodec.MaxTextLength;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        return ReadNativeResults(reader, expected, proof, supplier) && !reader.NextResult();
    }

    // Only the first forward typed-name company creation may read its absence
    // before acquiring a physical directory identity. All history requests
    // and all terminal reads must use the exact supplier from the journal.
    private bool UnresolvedCompanyForward => original.MaterialCompanyId is > 0 &&
        previous is null && !delete && selected is null && requestedName is { Length: > 0 } &&
        (materialGroup is null or { IsOwnedMaterials: true, Mode: SqlCostGroupMode.Same }) && !procurementAssignment &&
        (!summaryLeaves && rows.Length == 0 || IsCompanyMaterialMixed);

    internal bool UnresolvedCompanyBatchForward => UnresolvedCompanyForward && createTargets.Length > 1;

    private bool ReadNativeBatch(SqlConnection conn, SqlTransaction tx, CreatedProof[]? proofs, CancellationToken token,
        SqlServerSuppliers.Identity? supplier, bool requireKeyShape = false)
    {
        var unresolvedCompanyPreflight = (UnresolvedCompanyBatchForward || IsCompanyMaterialMixed && UnresolvedCompanyForward) &&
            supplier is null && proofs is null && requireKeyShape;
        var template = NativeSql(tx.IsolationLevel == IsolationLevel.ReadCommitted, supplier is not null,
            summaryFirst: summaryBatchCatalogIds is not null, company: original.MaterialCompanyId is not null,
            unresolvedCompanyPreflight: unresolvedCompanyPreflight, companyMixed: IsCompanyMaterialMixed);
        // Bound each SQL batch (two native result sets per row); all chunks stay
        // inside the same transaction before and after the single journal receipt.
        for (var start = 0; start < createTargets.Length; start += SqlProcurementFieldCommand.MaxPositions)
        {
            var count = Math.Min(SqlProcurementFieldCommand.MaxPositions, createTargets.Length - start);
            if (!ReadNativeChunk(conn, tx, proofs, token, supplier, requireKeyShape && start == 0, template, start, count))
                return false;
        }
        return true;
    }

    private bool ReadNativeChunk(SqlConnection conn, SqlTransaction tx, CreatedProof[]? proofs, CancellationToken token,
        SqlServerSuppliers.Identity? supplier, bool requireKeyShape, string template, int start, int count)
    {
        var sql = string.Concat(Enumerable.Range(0, count).Select(i => template
            .Replace("@position", $"@position{i}", StringComparison.Ordinal)
            .Replace("@bytes", $"@bytes{i}", StringComparison.Ordinal)
            .Replace("@catalog", $"@catalog{i}", StringComparison.Ordinal)));
        using var cmd = new SqlCommand((requireKeyShape ? UniquePositionKeySql : "") + sql, conn, tx);
        BindCreateBatch(cmd, supplier, start, count);
        cmd.Parameters.Add("@metaBytes", SqlDbType.BigInt).Value = 2L * SqlWriteBinaryCodec.MaxTextLength;
        for (var i = 0; i < count; i++)
        {
            cmd.Parameters.Add($"@bytes{i}", SqlDbType.BigInt).Value = 2L * createTargets[start + i].Name.Length;
            if (summaryBatchCatalogIds is not null)
                cmd.Parameters.Add($"@catalog{i}", SqlDbType.BigInt).Value =
                    (object?)summaryBatchCatalogIds[createTargets[start + i].PositionId] ?? DBNull.Value;
        }
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        for (var i = 0; i < count; i++)
        {
            if (!ReadNativeResults(reader, createTargets[start + i], proofs?[start + i], supplier) ||
                reader.NextResult() != (i < count - 1)) return false;
        }
        return true;
    }

    internal static string NativeSql(bool writing, bool supplierKnown, bool summaryFirst = false, bool component = false,
        bool company = false, bool unresolvedCompanyPreflight = false, bool companyMixed = false)
    {
        if (companyMixed && (!company || !summaryFirst || component) ||
            unresolvedCompanyPreflight && (!company || !writing || supplierKnown || summaryFirst && !companyMixed || component) ||
            company && (summaryFirst && !companyMixed || component || !supplierKnown && !unresolvedCompanyPreflight))
            throw new SqlWriteDependencyException("Exact company root assignment requires a known supplier outside its first forward preflight.");
        var ownerLock = writing ? " WITH (HOLDLOCK)" : "";
        var rowLock = writing ? " WITH (UPDLOCK,HOLDLOCK,FORCESEEK)" : "";
        var eligibility = component
            ? "AND p.parent_id=@componentParent " + (writing
                ? SqlPlainPositionRead.MaterialSupplierCreateOwnerWithComponents.Replace("dbo.positions cp",
                    "dbo.positions cp WITH (HOLDLOCK,FORCESEEK)", StringComparison.Ordinal)
                : SqlPlainPositionRead.MaterialSupplierCreateOwnerWithComponents)
            : company ? SqlPlainPositionRead.MaterialSupplierCompanyCreateOwner + " AND c.company_id=@company"
                : SqlPlainPositionRead.MaterialSupplierCreateOwner;
        return
            " SELECT p.system_id,c.object_id,p.name,p.unit,c.form,s.name,DATALENGTH(p.extra_json)," +
            "CASE WHEN DATALENGTH(p.extra_json)<=@metaBytes THEN p.extra_json END" +
            (company ? ",c.company_id,c.locked_by" : "") + " FROM dbo.positions p" + ownerLock +
            " JOIN dbo.systems sy" + ownerLock + " ON sy.id=p.system_id JOIN dbo.contracts c" + ownerLock +
            " ON c.id=sy.contract_id JOIN dbo.objects o" + ownerLock + " ON o.id=c.object_id" +
            (!supplierKnown ? " LEFT JOIN dbo.suppliers s" : " JOIN dbo.suppliers s") + ownerLock + " ON s.id=@supplier" +
            " WHERE p.id=@position AND c.id=@cid " + eligibility +
            (summaryFirst ? " AND (p.catalog_item_id=@catalog OR (p.catalog_item_id IS NULL AND @catalog IS NULL))" : "") + ";" +
            // Only read bounded text for this exact native row. Any changed
            // value (including NULL vs empty) makes the inverse ineligible.
            " SELECT id,supplier_id,source,stage,DATALENGTH(order_ref),DATALENGTH(invoice_ref),paid_date,due_date,cost_price," +
            "DATALENGTH(responsible),DATALENGTH(replacement),direct_to_site,DATALENGTH(note)," +
            "CASE WHEN DATALENGTH(buy_name)=@bytes THEN buy_name END,updated_at,updated_by FROM dbo.procurement" + rowLock +
            " WHERE position_id=@position;";
    }

    internal static bool ReadNativeResults(System.Data.Common.DbDataReader reader, SqlMaterialSupplierAbsence original,
        CreatedProof? proof, SqlServerSuppliers.Identity? supplier)
    {
        bool Exact(int i, string? expected) => !reader.IsDBNull(i) && string.Equals(reader.GetString(i), expected, StringComparison.Ordinal);
        if (proof is not null && supplier is null) return false;
        if (!reader.Read() || SqlInteger.ReadInt64(reader, 0) != original.SystemId ||
            SqlInteger.ReadInt64(reader, 1) != original.ObjectId ||
            !Exact(2, original.Name) || !Exact(3, original.Unit) || !Exact(4, original.OrdinaryRootForm) ||
            (supplier is { } exactSupplier && !Exact(5, exactSupplier.Name)) ||
            original.MaterialCompanyId is long company && (reader.FieldCount != 10 || reader.IsDBNull(8) ||
                supplier is null && !reader.IsDBNull(5) || SqlInteger.ReadInt64(reader, 8) != company ||
                (reader.IsDBNull(9) ? null : reader.GetString(9)) != original.LockedBy) || !reader.IsDBNull(6) &&
                (reader.IsDBNull(7) || Area.IsSummary(reader.GetString(7))) || reader.Read() || !reader.NextResult())
            return false;
        if (proof is null) return !reader.Read();
        bool Empty(int i) => !reader.IsDBNull(i) && SqlInteger.ReadInt64(reader, i) == 0;
        return reader.Read() && SqlInteger.ReadInt64(reader, 0) == proof.Id && !reader.IsDBNull(1) &&
            SqlInteger.ReadInt64(reader, 1) == supplier!.Value.Id && Exact(2, "buy") && Exact(3, "plan") &&
            Empty(4) && Empty(5) && reader.IsDBNull(6) && reader.IsDBNull(7) && reader.IsDBNull(8) &&
            Empty(9) && Empty(10) && !SqlFlag.Read(reader, 11) && Empty(12) && Exact(13, original.Name) &&
            !reader.IsDBNull(14) && reader.GetDateTime(14) == proof.UpdatedAt && Exact(15, proof.UpdatedBy) &&
            !reader.Read();
    }
}
