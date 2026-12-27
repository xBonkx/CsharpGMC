using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlMaterialSupplierCreateCommand
{
    internal bool IsSummaryMixed => summaryLeaves && rows.Length != 0 && createTargets.Length != 0;
    private bool IsCompanyMaterialMixed => IsSummaryMixed && original.MaterialCompanyId is > 0 &&
        (materialGroup is null or { IsOwnedMaterials: true, Mode: SqlCostGroupMode.Same });

    // The existing mixed command changes supplier/procurement rows only.
    // Reuse its VERIFIED generated payload/native transition from this same
    // Snapshot, not a second decode of a receipt or a directory-name guess.
    // The financial graph has no procurement cells; check every selected
    // physical position and all non-position terms by the common native reader.
    internal SqlFinancialGraphOriginal? AdvanceOwnMixedSupplierPublication(string nonce,SqlFinancialGraphOriginal displayed,
        SqlSectionIdentity current,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteReceipt own,Guid session,
        CreationReadback creation,Func<SqlLinkedFinancialGraph.Snapshot,IReadOnlySet<long>,bool> terminalCurrent)
    {
        var owner=displayed.Identity;var graph=displayed.Graph;
        if(!IsSummaryMixed || !ReferenceEquals(creation.VerifiedReceipt,own) || creation.Delete!=delete ||
            creation.Existing.Count!=rows.Length || creation.Created.Count!=createTargets.Length ||
            !displayed.EstimateCells || current!=owner || owner is not {Schema32Fixture:true,Kind:"kp",StageOf:null,
                Locked:false,CompanyId:null,AgreementId:null,BaseContractId:null,AnnexNumber:""} ||
            owner.ContractId!=original.ContractId || owner.ObjectId!=original.ObjectId || owner.Form!=original.OrdinaryRootForm ||
            displayed.FixtureNonce!=nonce || FixtureNonce!=nonce || displayed.SummaryLink is not null ||
            displayed.HistoricalSale is not null || displayed.ClientStageMoney is not null ||
            displayed.IndependentCompanyQuantities is not null || displayed.AddressedPurchases is not null ||
            graph.OwnerId!=owner.ContractId || graph.HasOtherContract || !SqlLinkedFinancialGraph.HasOwnLeafTermsBasis(graph,owner) ||
            floor.IsPartial || page.MoreInWindow || page.HasSilentJournalEntries || !page.HasValidContinuationFrom(floor) ||
            owner.ProtocolEpoch!=floor.ProtocolEpoch || Intent.ProtocolEpoch!=floor.ProtocolEpoch ||
            session==Guid.Empty || Intent.ClientSessionId!=session || own.ClientSessionId!=session ||
            own.OperationId!=Intent.OperationId || own.RequestFingerprint!=Intent.RequestFingerprint || own.GeneratedIdentity is null ||
            !own.Changes.SequenceEqual(Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))) ||
            page.Notifications is not [var notification] || !page.ContainsNotificationAfter(floor,notification) ||
            notification.OperationId!=own.OperationId || notification.ClientSessionId!=session ||
            notification.RequestFingerprint!=own.RequestFingerprint ||
            !own.Changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target).SequenceEqual(notification.Targets))return null;

        var ids=creation.Existing.Select(p=>p.After.PositionId).Concat(creation.Created.Select(p=>p.Absence.PositionId)).ToHashSet();
        if(ids.Count!=rows.Length+createTargets.Length || ids.Count>SqlLinkedFinancialGraph.MaxLinkedTerminalPositions ||
            !ids.SetEquals(rows.Select(r=>r.PositionId).Concat(createTargets.Select(r=>r.PositionId))) ||
            !rows.All(r=>MatchesRoot(r.PositionId,r.Identity.SystemId,r.Identity.Name.Value,r.Identity.Unit.Value)) ||
            !createTargets.All(r=>MatchesRoot(r.PositionId,r.SystemId,r.Name,r.Unit)))return null;

        // Only this graph survived. The parent wrapper creates a new cursor
        // basis without carrying earlier SQL/procurement/display capabilities.
        return terminalCurrent(graph,ids)?displayed:null;

        bool MatchesRoot(long id,long system,object? name,object? unit)
        {
            bool V(SqlWriteEntity entity,long key,string field,object? value)=>graph.Cells.TryGetValue(new(entity,key,field),out var old) &&
                old.MatchesNative(value);
            return V(SqlWriteEntity.Position,id,"system_id",system) && V(SqlWriteEntity.Position,id,"name",name) &&
                V(SqlWriteEntity.Position,id,"unit",unit) && V(SqlWriteEntity.Position,id,"parent_id",null) &&
                V(SqlWriteEntity.Position,id,"stage_src",null) && V(SqlWriteEntity.Position,id,"out_of_kp",false) &&
                V(SqlWriteEntity.System,system,"contract_id",owner.ContractId);
        }
    }

    internal static SqlMaterialSupplierCreateCommand AssignSummaryMixed(string nonce,
        SqlProcurementFieldOriginal[] current, (SqlMaterialSupplierAbsence Original, long? CatalogId)[] absent,
        SqlSupplierChoice? choice, string proposedName, Guid operation, Guid session, bool wideMaterials = false, (string Name, string Unit)? groupKey = null,
        IReadOnlyList<(string Name, string Unit)>? sameGroups = null,
        IReadOnlyList<SqlProcurementFieldCommand.SummaryFactWitness>? exactFacts=null)
    {
        proposedName = RequireName(proposedName);
        var company = current.FirstOrDefault()?.MaterialCompanyId;
        // Company Materials roots can use the existing complete same-group
        // selector; the original Summary/workbook admission is unchanged.
        var companyMaterials = wideMaterials && company is > 0;
        if (current.Length < 1 || company is not null && !companyMaterials ||
            groupKey.HasValue && (!wideMaterials || sameGroups is not null) ||
            !FitsCreationScope(current.Length, absent.Length, exactFacts is not null, companyMaterials) ||
            !CanReassign(current, wideMaterials, allowWork: wideMaterials) || current.Any(row => row.Identity.ParentId is not null ||
                row.MaterialCompanyId != company || row.LegalBase is not null || row.LegalOutOfKp == true || row.Companion?.Value is not string ||
                companyMaterials && (row.LegalOwner is not null || row.DocumentLockedBy != current[0].DocumentLockedBy ||
                    row.DocumentLockedAt != current[0].DocumentLockedAt)) ||
            current.Select(row => row.PositionId).Concat(absent.Select(row => row.Original.PositionId)).Distinct().Count()
                != current.Length + absent.Length)
            throw new SqlWriteDependencyException("Недоступен полный состав закупок выделенных строк.");
        var existing = current.OrderBy(row => row.PositionId).ToArray();
        var facts=SqlProcurementFieldCommand.ExactSummaryFacts(existing,exactFacts);
        var first = existing[0];
        var identity = first.Identity;
        var owner = new SqlMaterialSupplierAbsence(first.ContractId, first.PositionId, first.ProtocolEpoch,
            identity.SystemId, identity.ObjectId, null, (string)identity.Name.Value!, (string)identity.Unit.Value!,
            first.DocumentLocked, first.DocumentLockedBy, first.DocumentLockedAt)
            { OrdinaryRootForm = (string)identity.Form.Value!, MaterialCompanyId = company };
        RequireOriginal(nonce, owner, companyBatch: companyMaterials, allowWork: wideMaterials);
        if (choice is not null && (choice.ProtocolEpoch != owner.ProtocolEpoch ||
                !string.Equals(choice.Name, proposedName, StringComparison.Ordinal)) ||
            absent.Any(row => row.CatalogId is <= 0 ||
                row.Original.ContractId != owner.ContractId || row.Original.ObjectId != owner.ObjectId ||
                row.Original.ProtocolEpoch != owner.ProtocolEpoch || row.Original.Locked ||
                row.Original.OrdinaryRootForm != owner.OrdinaryRootForm || row.Original.MaterialCompanyId != company ||
                companyMaterials && (row.Original.LockedBy != owner.LockedBy || row.Original.LockedAt != owner.LockedAt ||
                    row.Original.CompanyCatalog is not { } catalog || !catalog.MatchesNative(row.CatalogId))))
            throw new SqlWriteDependencyException("Поставщик или владелец закупок изменились.");
        var missing = absent.Select(row => row.Original).OrderBy(row => row.PositionId).ToArray();
        foreach (var target in missing) RequireOriginal(nonce, target, companyBatch: companyMaterials, allowWork: wideMaterials);
        var group = sameGroups is not null ? SqlCostGroupOriginal.FromOwnedMaterialSupplierGroups(missing, sameGroups, existing) :
            groupKey is { } displayedGroup ? SqlCostGroupOriginal.FromOwnedMaterialSupplierRoots(missing, displayedGroup, existing) : null;

        return new(nonce, owner, choice is null ? null : new SqlServerSuppliers.Identity(choice.Id, choice.Name),
            choice is null ? proposedName : null, operation, session, null, false,
            targets: existing, creation: missing, summaryLeaves: true, summaryFirstName: proposedName,
            summaryBatchCatalogIds: absent.ToDictionary(row => row.Original.PositionId, row => row.CatalogId), materialGroup: group,summaryFacts:facts);
    }

    // Display only: the native writer still owns selection, fact, membership,
    // generated procurement IDs, receipt and inverse. An unknown directory
    // spelling cannot supply a canonical grouped label before confirmation.
    internal IReadOnlyDictionary<long,CostSummaryRow>? PreviewMixedSummaryRows(CostSummaryData data,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> witnesses,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(!IsSummaryMixed || previous is not null || delete || selected is not {} choice ||
            choice.Name!=summaryFirstName || data.Origin?.ContractId!=original.ContractId ||
            witnesses.Count!=rows.Length+createTargets.Length || summaryBatchCatalogIds is null)return null;
        var facts=summaryFacts?.ToDictionary(f=>f.PositionId);
        foreach(var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if(!witnesses.TryGetValue(row.PositionId,out var w) ||
                !w.Matches(row,original.ProtocolEpoch,original.ContractId,row.PositionId) ||
                (facts is null?w.NativeInvoiceFact is not null:!facts.TryGetValue(row.PositionId,out var fact) ||
                    fact.ProcurementId!=w.ProcurementId || !SqlWriteValue.From(w.NativeInvoiceFact).MatchesNative(fact.Value)))return null;
        }
        foreach(var target in createTargets)
        {
            token.ThrowIfCancellationRequested();
            if(!witnesses.TryGetValue(target.PositionId,out var w) || w is not
                {ProcurementId:0,SupplierId:null,SupplierName:null,NativeInvoiceFact:null,Source.Length:0} ||
                !summaryBatchCatalogIds.TryGetValue(target.PositionId,out var catalog) || w.CatalogId!=catalog ||
                !w.MatchesAbsence(target,original.ProtocolEpoch,original.ContractId,target.PositionId))return null;
        }
        return SqlServerCostSummary.SelectSummaryPreviewRows(data,witnesses,(row,w)=>
            w.MatchesPublishedRow(row) ? row with {Supplier=choice.Name,ProcurementIdentityKnown=!w.IsProcurementAbsent}:null,token);
    }

    internal void RequireMixedSummaryFactSnapshot(SqlConnection conn,SqlTransaction tx,CancellationToken token)
    {
        if(summaryFacts is null) return;
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        materialGroup?.RequireCurrent(conn,tx);
        RequireSummaryLeaf(conn,tx,token);
    }

    private SupplierPrepared PrepareSummaryMixed(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent,
        bool workbook, CreatedProof[]? prior)
    {
        var known = prior?[0].Supplier ?? selected;
        var old = rows.Select(OldSupplier).ToArray();
        var from = delete ? AssignedToAll(prior?[0].Supplier ?? throw new InvalidDataException("Missing supplier history.")) : old;
        void RequireOriginalState()
        {
            materialGroup?.RequireCurrent(conn, tx);
            if (workbook) RequireDirectory(conn, tx, old, known);
            RequireSummaryLeaf(conn, tx, default);
            if (delete && prior is null || !ReadNativeBatch(conn, tx, delete ? prior : null, default, known, requireKeyShape: true))
                throw new SqlWriteDependencyException("Позиции или наличие закупок изменились.");
            if (!MatchesReassignment(conn, tx, from))
                throw new SqlWriteDependencyException("Принадлежность закупки или поставщик изменились.");
        }
        RequireOriginalState();
        var untouched = ReadReassignmentNative(conn, tx);
        var resolveSupplier = PrepareSupplierChoice(conn, tx, workbook, known);
        return new SupplierPrepared(this, conn, tx, earlier =>
        {
            // Own preceding effects can fire SQL triggers even under held locks.
            if (workbook) RequireOriginalState();
            var supplier = resolveSupplier(earlier);
            RequireDirectory(conn, tx, old, supplier);
            var to = delete ? old : AssignedToAll(supplier);
            var changed = Enumerable.Range(0, rows.Length).Where(i => from[i] != to[i]).ToArray();
            if (changed.Length > 0) WriteReassignedBatch(conn, tx, from, to, changed.Length);
            // Deleting an originally created row is safe only while its full
            // untouched native postimage remains true, even after triggers
            // from this command's reassignment of other existing rows.
            if (delete && changed.Length != 0 && !ReadNativeBatch(conn, tx, prior, default, supplier))
                throw new SqlWriteDependencyException("Created procurement changed during supplier reassignment.");
            var proofs = WriteCreatedBatch(conn, tx, supplier, prior);

            foreach (var part in changed.Select(i => (rows[i].PositionId, delete ? old[i]?.Name ?? "" : summaryFirstName!))
                .Concat(createTargets.Select(row => (row.PositionId, delete ? "" : summaryFirstName!)))
                .Chunk(SqlProcurementFieldCommand.MaxPositions))
                SqlServerCostSummary.LogSupplierAssignmentChanges(conn, tx, part);
            var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)))
            { GeneratedIdentity = EncodeBatchProof(proofs) };
            return SupplierTerminal(conn, tx, receipt, () =>
            {
                if (!untouched.SequenceEqual(ReadReassignmentNative(conn, tx)) ||
                    !MatchesSummaryMixedResult(conn, tx, proofs, default) ||
                    !workbook && !proofs.SequenceEqual(ReadBatchProof(conn, tx, new(intent), default)))
                    throw new SqlWriteDependencyException("После журнала изменились строки закупок или подтверждение назначения.");
            });
        });
    }

    private bool MatchesSummaryMixedResult(SqlConnection conn, SqlTransaction tx, CreatedProof[] proofs, CancellationToken token) =>
        MatchesSummaryMixedResult(conn,tx,proofs,token,out _);

    private bool MatchesSummaryMixedResult(SqlConnection conn, SqlTransaction tx, CreatedProof[] proofs,CancellationToken token,
        out SqlProcurementFieldOriginal[] current)
    {
        materialGroup?.RequireCurrent(conn, tx);
        RequireSummaryLeaf(conn, tx, token);
        var supplier = proofs[0].Supplier;
        var old = rows.Select(OldSupplier).ToArray();
        RequireDirectory(conn, tx, old, supplier);
        return MatchesReassignment(conn, tx, delete ? old : AssignedToAll(supplier),out current) &&
            ReadNativeBatch(conn, tx, delete ? null : proofs, token, supplier);
    }
}
