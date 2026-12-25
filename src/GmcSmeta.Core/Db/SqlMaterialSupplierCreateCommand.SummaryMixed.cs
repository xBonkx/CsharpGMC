using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlMaterialSupplierCreateCommand
{
    private bool IsSummaryMixed => summaryLeaves && rows.Length != 0 && createTargets.Length != 0;

    internal static SqlMaterialSupplierCreateCommand AssignSummaryMixed(string nonce,
        SqlProcurementFieldOriginal[] current, (SqlMaterialSupplierAbsence Original, long? CatalogId)[] absent,
        SqlSupplierChoice? choice, string proposedName, Guid operation, Guid session, bool wideMaterials = false, (string Name, string Unit)? groupKey = null,
        IReadOnlyList<(string Name, string Unit)>? sameGroups = null,
        IReadOnlyList<SqlProcurementFieldCommand.SummaryFactWitness>? exactFacts=null)
    {
        proposedName = RequireName(proposedName);
        if (current.Length < 1 || groupKey.HasValue && (!wideMaterials || sameGroups is not null) || !FitsCreationScope(current.Length, absent.Length,exactFacts is not null) ||
            !CanReassign(current, wideMaterials) || current.Any(row => row.Identity.ParentId is not null ||
                row.LegalBase is not null || row.LegalOutOfKp == true || row.Companion?.Value is not string) ||
            current.Select(row => row.PositionId).Concat(absent.Select(row => row.Original.PositionId)).Distinct().Count()
                != current.Length + absent.Length)
            throw new SqlWriteDependencyException("Недоступен полный состав закупок выделенных строк.");
        var existing = current.OrderBy(row => row.PositionId).ToArray();
        // Only a mixed assignment has both a new row and an existing fact.
        // Every existing physical procurement (including NULL and real zero)
        // must be named by the same frozen published Summary witness.
        var facts=exactFacts?.OrderBy(f=>f.PositionId).ToArray();
        if(facts is not null && (facts.Length!=existing.Length || !facts.Any(f=>f.Value.HasValue) ||
            facts.Where((f,i)=>f.PositionId!=existing[i].PositionId || f.ProcurementId!=existing[i].ProcurementId ||
                f.Value is double value && !double.IsFinite(value)).Any()))
            throw new SqlWriteDependencyException("Не подтверждён точный исходный факт всех существующих закупок.");
        var first = existing[0];
        var identity = first.Identity;
        var owner = new SqlMaterialSupplierAbsence(first.ContractId, first.PositionId, first.ProtocolEpoch,
            identity.SystemId, identity.ObjectId, null, (string)identity.Name.Value!, (string)identity.Unit.Value!,
            first.DocumentLocked, first.DocumentLockedBy, first.DocumentLockedAt) { OrdinaryRootForm = (string)identity.Form.Value! };
        RequireOriginal(nonce, owner);
        if (choice is not null && (choice.ProtocolEpoch != owner.ProtocolEpoch ||
                !string.Equals(choice.Name, proposedName, StringComparison.Ordinal)) ||
            absent.Any(row => row.CatalogId is <= 0 ||
                row.Original.ContractId != owner.ContractId || row.Original.ObjectId != owner.ObjectId ||
                row.Original.ProtocolEpoch != owner.ProtocolEpoch || row.Original.Locked ||
                row.Original.OrdinaryRootForm != owner.OrdinaryRootForm))
            throw new SqlWriteDependencyException("Поставщик или владелец закупок изменились.");
        var missing = absent.Select(row => row.Original).OrderBy(row => row.PositionId).ToArray();
        foreach (var target in missing) RequireOriginal(nonce, target);
        var group = sameGroups is not null ? SqlCostGroupOriginal.FromOwnedMaterialSupplierGroups(missing, sameGroups, existing) :
            groupKey is { } displayedGroup ? SqlCostGroupOriginal.FromOwnedMaterialSupplierRoots(missing, displayedGroup, existing) : null;

        return new(nonce, owner, choice is null ? null : new SqlServerSuppliers.Identity(choice.Id, choice.Name),
            choice is null ? proposedName : null, operation, session, null, false,
            targets: existing, creation: missing, summaryLeaves: true, summaryFirstName: proposedName,
            summaryBatchCatalogIds: absent.ToDictionary(row => row.Original.PositionId, row => row.CatalogId), materialGroup: group,summaryFacts:facts);
    }

    internal void RequireMixedSummaryFactSnapshot(SqlConnection conn,SqlTransaction tx,CancellationToken token)
    {
        if(summaryFacts is null) return;
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        materialGroup?.RequireCurrent(conn,tx);
        RequireSummaryLeaf(conn,tx,token);
    }

    private SqlWriteReceipt ApplySummaryMixed(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        materialGroup?.RequireCurrent(conn, tx);
        var prior = previous is { } history ? ReadBatchProof(conn, tx, history, default) : null;
        var known = prior?[0].Supplier ?? selected;
        var old = rows.Select(OldSupplier).ToArray();
        RequireSummaryLeaf(conn, tx, default);
        if (delete && prior is null || !ReadNativeBatch(conn, tx, delete ? prior : null, default, known, requireKeyShape: true))
            throw new SqlWriteDependencyException("Позиции или наличие закупок изменились.");
        var from = delete ? AssignedToAll(prior![0].Supplier) : old;
        if (!MatchesReassignment(conn, tx, from))
            throw new SqlWriteDependencyException("Принадлежность закупки или поставщик изменились.");
        var untouched = ReadReassignmentNative(conn, tx);
        var supplier = known ?? SqlServerSuppliers.ReuseOrCreateScoped(conn, tx, requestedName!);
        RequireDirectory(conn, tx, old, supplier);
        var to = delete ? old : AssignedToAll(supplier);
        var changed = Enumerable.Range(0, rows.Length).Where(i => from[i] != to[i]).ToArray();
        if (changed.Length > 0) WriteReassignedBatch(conn, tx, from, to, changed.Length);
        var proofs = WriteCreatedBatch(conn, tx, supplier, prior);

        foreach (var part in changed.Select(i => (rows[i].PositionId, delete ? old[i]?.Name ?? "" : summaryFirstName!))
            .Concat(createTargets.Select(row => (row.PositionId, delete ? "" : summaryFirstName!)))
            .Chunk(SqlProcurementFieldCommand.MaxPositions))
            SqlServerCostSummary.LogSupplierAssignmentChanges(conn, tx, part);
        var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)))
        { GeneratedIdentity = EncodeBatchProof(proofs) };
        SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        if (!untouched.SequenceEqual(ReadReassignmentNative(conn, tx)) ||
            !MatchesSummaryMixedResult(conn, tx, proofs, default) ||
            !proofs.SequenceEqual(ReadBatchProof(conn, tx, new(intent), default)))
            throw new SqlWriteDependencyException("После журнала изменились строки закупок или подтверждение назначения.");
        return receipt;
    }

    private bool MatchesSummaryMixedResult(SqlConnection conn, SqlTransaction tx, CreatedProof[] proofs, CancellationToken token)
    {
        materialGroup?.RequireCurrent(conn, tx);
        RequireSummaryLeaf(conn, tx, token);
        var supplier = proofs[0].Supplier;
        var old = rows.Select(OldSupplier).ToArray();
        RequireDirectory(conn, tx, old, supplier);
        return MatchesReassignment(conn, tx, delete ? old : AssignedToAll(supplier)) &&
            ReadNativeBatch(conn, tx, delete ? null : proofs, token, supplier);
    }
}
