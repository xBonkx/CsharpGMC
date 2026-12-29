using System.Windows;
using System.Collections.ObjectModel;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Supplier evidence belongs to the published Materials Snapshot, not to
    // the dialog's current name lookup or another ProcurementPane owner.
    private sealed record ScopedMaterialsSupplierBasis(SqlWriteFeedCursor Cursor,
        IReadOnlyDictionary<long, SqlProcurementFieldOriginal> Originals,
        IReadOnlyDictionary<long, SqlMaterialSupplierAbsence> Absent,
        IReadOnlyList<SqlSupplierChoice>? Directory, ScopedMaterialsInvoiceFactBasis? InvoiceFact, bool Locked)
    {
        internal bool CanCreateSupplierRow { get; init; }
        internal bool CanReassignByName { get; init; }
        // Positive exact component evidence belongs only to this owned Snapshot.
        internal IReadOnlySet<long> OrdinaryComponentSupplierEligibility { get; init; } = new HashSet<long>();
    }

    private static ScopedMaterialsSupplierBasis? ReadScopedMaterialsSuppliers(
        SqlConnection conn, SqlTransaction tx, int contract, CostMaterialsData data,
        SqlWriteFeedCursor cursor, IReadOnlySet<string> enabledKinds, CancellationToken token, bool companyFirstHint = false,
        SqlPlainPositionRead.CompanyRootExclusion? companyRootExclusion=null)
    {
        if (!enabledKinds.Contains(SqlProcurementFieldCommand.FixtureKind)) return null;
        var eligible = data.Positions.Where(p => p.NativeProcurementId is > 0 && !p.Work && !p.IsAreaSummary);
        var ids = eligible.Select(p => p.Id).Take(SqlFeedSnapshot.MaxLargeRows + 1).ToArray();
        // Keep the existing root route usable if the component-inclusive
        // projection exceeds its budget. An omitted component is never writable.
        if (ids.Length > SqlFeedSnapshot.MaxLargeRows)
            ids = eligible.Where(p => p.ParentId is null).Select(p => p.Id).Take(SqlFeedSnapshot.MaxLargeRows + 1).ToArray();
        var existingIds = ids.Length is >= 1 and <= SqlFeedSnapshot.MaxLargeRows ? ids : [];
        // Work roots have the same supplier metadata, but never borrow the
        // material invoice/markup admission from the combined projection.
        var existingWork = !data.Locked && !cursor.IsPartial
            ? data.Positions.Where(p => p is { ParentId: null, NativeProcurementId: > 0, Work: true, IsAreaSummary: false })
                .Select(p => p.Id).Take(SqlFeedSnapshot.MaxLargeRows + 1).ToArray() : [];
        if (existingWork.Length + existingIds.Length > SqlFeedSnapshot.MaxLargeRows) existingWork = [];
        var byId = data.Positions.ToDictionary(p => p.Id);
        bool OrdinaryRootOrComponent(CostMaterialsPosition p) =>
            p.ParentId is null || byId.TryGetValue(p.ParentId.Value, out var root) &&
                root.ParentId is null && root.SystemId == p.SystemId;
        var absentEligible = data.Positions.Where(p => p.NativeProcurementId is null &&
            p.Supplier.Length == 0 && !p.Work && !p.IsAreaSummary && OrdinaryRootOrComponent(p));
        var absentIds = absentEligible.Select(p => p.Id).Take(SqlFeedSnapshot.MaxLargeRows + 1).ToArray();
        if (absentIds.Length > SqlFeedSnapshot.MaxLargeRows)
            absentIds = absentEligible.Where(p => p.ParentId is null).Select(p => p.Id)
                .Take(SqlFeedSnapshot.MaxLargeRows + 1).ToArray();
        var absentCandidates = absentIds.Length is >= 1 and <= SqlFeedSnapshot.MaxLargeRows ? absentIds : [];
        var absentWork = !data.Locked && !cursor.IsPartial
            ? data.Positions.Where(p => p is { ParentId: null, NativeProcurementId: null, Supplier.Length: 0,
                    Work: true, IsAreaSummary: false })
                .Select(p => p.Id).Take(SqlFeedSnapshot.MaxLargeRows + 1).ToArray() : [];
        if (absentWork.Length + absentCandidates.Length > SqlFeedSnapshot.MaxLargeRows) absentWork = [];
        var fields = data.Locked ? SqlPositionFeedFields.Supplier : SqlPositionFeedFields.Supplier | SqlPositionFeedFields.FactCost;
        if (existingIds.Length == 0 && absentCandidates.Length == 0 && existingWork.Length == 0 && absentWork.Length == 0 ||
            !SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx,
                existingIds.Length == 0 && absentCandidates.Length == 0 ? SqlPositionFeedFields.Supplier : fields, token)) return null;
        try
        {
            var budget = new SqlFeedProjectionBudget();
            var originals = new Dictionary<long, SqlProcurementFieldOriginal>();
            var invoiceFacts = new Dictionary<long, SqlProcurementFieldOriginal>();
            var absent = new Dictionary<long, SqlMaterialSupplierAbsence>();
            (Dictionary<long, SqlScopedNumericCell> Sales, SqlFeedProjectionBudget Budget,
                Dictionary<long, SqlScopedNumericCell>? Plans, SqlFeedProjectionBudget? PlanBudget, SqlFeedProjectionBudget DirectBudget, HashSet<long> DirectRoots)? markup = null;
            if (!data.Locked && !cursor.IsPartial && enabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind))
            {
                var capturePlan = eligible.Any(row => row.ParentId is null && row.Fact is null);
                if (capturePlan || eligible.Any(row => row.ParentId is null && row.Fact.HasValue))
                    markup = (new(), new(), capturePlan ? new() : null, capturePlan ? new() : null, new(), new());
            }
            // Only the exact company Materials opening may use the full
            // supplier/fact packet. Keep the same decoder, budgets and role
            // checks; work and absence have their own routes below.
            var companyOpening=existingIds.Length>SqlNoteWriteBaseline.MaxRefreshPositions &&
                !data.Locked && !cursor.IsPartial && companyFirstHint && companyRootExclusion is {} company &&
                company.ExcludesMaterials(conn,tx,cursor.ProtocolEpoch,existingIds.Select(id=>((long)contract,id)).ToArray());
            var materialOriginals=companyOpening
                ? SqlProcurementFeedProjection.CaptureCompanyMaterialsOpening(conn,tx,contract,existingIds,token,budget,fields,
                    companyRootExclusion!,cursor.ProtocolEpoch,materialMarkup:markup)
                : existingIds.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions).SelectMany(batch=>
                    SqlProcurementFeedProjection.CaptureEligibleOwned(
                        conn, tx, contract, batch, token, budget, fields, materialSupplier: true, materialMarkup: markup));
            foreach(var original in materialOriginals)
            {
                if (original.ProtocolEpoch != cursor.ProtocolEpoch || original.ContractId != contract)
                    throw new SqlWriteDependencyException("Изменился исходный состав закупок.");
                if (original.Field == SqlProcurementField.Supplier)
                {
                    if (!originals.TryAdd(original.PositionId, original))
                        throw new SqlWriteDependencyException("Изменился исходный состав поставщиков.");
                }
                else if (!(SqlProcurementFieldCommand.IsMaterialInvoiceFactOriginal(original) ||
                        SqlProcurementFieldCommand.IsMaterialComponentInvoiceFactOriginal(original)) ||
                    !invoiceFacts.TryAdd(original.PositionId, original))
                    throw new SqlWriteDependencyException("Изменился исходный состав факта по счёту.");
            }
            var projectFirstAssignment = !cursor.IsPartial &&
                enabledKinds.Contains(SqlMaterialSupplierCreateCommand.FixtureKind);
            void ReadAbsence(IEnumerable<long> targets, SqlFeedProjectionBudget readBudget)
            {
                var complete=targets.ToArray();
                var narrowed=SqlPlainPositionRead.CompanyMaterialSupplierAbsenceRootTargets(conn,tx,contract,cursor.ProtocolEpoch,
                    complete,byId,companyRootExclusion,projectFirstAssignment,projectFirstAssignment&&companyFirstHint);
                if(narrowed.Count!=complete.Length)
                {
                    StartupTrace.Sample("materials_company_supplier_absence_components_skipped",complete.Length-narrowed.Count,narrowed.Count);
                    complete=narrowed.ToArray();
                }
                var items=complete.Length>SqlNoteWriteBaseline.MaxRefreshPositions && projectFirstAssignment &&
                    companyFirstHint && companyRootExclusion is not null
                    ? SqlProcurementFieldOriginal.ReadMaterialSupplierAbsenceOpening(conn,tx,contract,complete,token,readBudget,
                        projectFirstAssignment,projectFirstComponentAssignment:projectFirstAssignment,projectFirstCompanyAssignment:true,
                        company:companyRootExclusion,expectedEpoch:cursor.ProtocolEpoch)
                    : complete.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions).SelectMany(batch=>
                        SqlProcurementFieldOriginal.ReadMaterialSupplierAbsence(conn,tx,contract,batch,token,readBudget,projectFirstAssignment,
                            projectFirstComponentAssignment:projectFirstAssignment,projectFirstCompanyAssignment: projectFirstAssignment && companyFirstHint));
                foreach(var item in items)
                {
                    if (item.ProtocolEpoch != cursor.ProtocolEpoch || item.ContractId != contract ||
                        !absent.TryAdd(item.PositionId, item))
                        throw new SqlWriteDependencyException("Изменился исходный состав поставщиков.");
                }
            }
            if (absentWork.Length == 0) ReadAbsence(absentCandidates, budget);
            else
            {
                var combinedBudget = budget.Fork();
                try { ReadAbsence(absentCandidates.Concat(absentWork), combinedBudget); budget = combinedBudget; }
                catch (SqlWriteDependencyException)
                {
                    absent.Clear();
                    ReadAbsence(absentCandidates, budget);
                }
            }
            if (existingWork.Length != 0)
            {
                try
                {
                    var workBudget = budget.Fork();
                    var work = existingWork.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions)
                        .SelectMany(batch => SqlProcurementFeedProjection.CaptureEligibleOwned(
                            conn, tx, contract, batch, token, workBudget, SqlPositionFeedFields.Supplier, materialSupplier: true))
                        .ToArray();
                    if (work.Any(row => row.ProtocolEpoch != cursor.ProtocolEpoch || row.ContractId != contract ||
                            row.Field != SqlProcurementField.Supplier || row.NativeParentId is not null || originals.ContainsKey(row.PositionId)) ||
                        work.Select(row => row.PositionId).Distinct().Count() != work.Length)
                        throw new SqlWriteDependencyException("Изменился исходный состав поставщиков работ.");
                    foreach (var row in work) originals.Add(row.PositionId, row);
                }
                catch (SqlWriteDependencyException) { /* optional work role; preserve existing material originals */ }
            }
            if (originals.Count == 0 && absent.Count == 0) return null;
            var canCreate = projectFirstAssignment &&
                absent.Values.Any(item => item.OrdinaryRootForm is not null);
            IReadOnlySet<long> ordinaryComponents = new HashSet<long>();
            if (!data.Locked && !cursor.IsPartial &&
                originals.Values.Count(row => row.NativeParentId is not null) > 1)
            {
                try { ordinaryComponents = SqlProcurementFieldCommand.ReadOrdinaryComponentSupplierEligibility(
                    conn, tx, originals.Values, token); }
                catch (SqlWriteDependencyException) { } // optional proof only; previous clear/single routes stay available
            }
            return new(cursor, originals, absent,
                originals.Count == 0 && !canCreate ? null : SqlSupplierChoice.ReadDirectory(conn, tx, cursor.ProtocolEpoch, token),
                invoiceFacts.Count == 0 ? null : new(cursor, invoiceFacts) { MarkupSales = markup?.Sales, MarkupPlans = markup?.Plans, DirectRoots = markup?.DirectRoots }, data.Locked)
                { CanCreateSupplierRow = canCreate, CanReassignByName = projectFirstAssignment, OrdinaryComponentSupplierEligibility = ordinaryComponents };
        }
        catch (SqlWriteDependencyException) { return null; }
    }

    // One lazy membership lookup for a large synchronous selection proof.
    // _materialsTop can be refreshed in place; never retain it across phases or a dialog.
    private Func<(string Name, string Unit), string?, IEnumerable<long>>? ScopedMaterialsSupplierGroupMembership(IReadOnlyCollection<MaterialsRow> rows)
    {
        var dependent = _materialsMode is "sup" or "sup_same";
        if (_materialsMode != "same" && !dependent || rows.Count < 8 ||
            !rows.Where(row => row.IsGroup && !row.IsSystemHeader && !row.IsSub).Skip(7).Any()) return null;
        ILookup<((string Name, string Unit), string?), long>? lookup = null;
        return (key, supplier) => (lookup ??= _materialsTop.ToLookup(
            p => (MaterialsMerge.IdentityKey(p.Name, p.Unit), dependent ? p.Supplier : null),
            p => p.Id))[(key, dependent ? supplier : null)];
    }

    private long[]? ScopedMaterialsSupplierTargets(MaterialsRow row, SqlWriteFeedCursor cursor, bool firstGroup = false, bool companyBatch = false,
        Func<(string Name, string Unit), string?, IEnumerable<long>>? groupMembership = null)
    {
        if (_scopedMaterialsSupplier is not { } basis || !ReferenceEquals(basis.Cursor, cursor))
            return null;

        bool Ordinary(CostMaterialsPosition source) =>
            (source.ParentId is null || _materialsById.TryGetValue(source.ParentId.Value, out var root) &&
                root.ParentId is null && root.SystemId == source.SystemId) &&
            (!source.Work || source.ParentId is null) && !source.IsAreaSummary;
        bool Eligible(long id) =>
            _materialsById.TryGetValue(id, out var source) && Ordinary(source) &&
            basis.Originals.TryGetValue(id, out var original) &&
            original.ContractId == _contractId && original.ProtocolEpoch == cursor.ProtocolEpoch &&
            original.PositionId == id && original.ProcurementId == source.NativeProcurementId &&
            original.Identity.SystemId == source.SystemId &&
            original.Identity.ParentId is null && original.NativeParentId == source.ParentId && original.LegalOutOfKp != true &&
            string.Equals(original.Identity.Name.Value as string ?? "", source.Name, StringComparison.Ordinal) &&
            string.Equals(original.Identity.Unit.Value as string ?? "", source.Unit, StringComparison.Ordinal) &&
            string.Equals(original.SupplierName ?? "", source.Supplier, StringComparison.Ordinal);
        bool AbsentEligible(long id) =>
            _materialsById.TryGetValue(id, out var source) && Ordinary(source) &&
            source.NativeProcurementId is null && source.Supplier.Length == 0 &&
            basis.Absent.TryGetValue(id, out var absent) &&
            (absent.MaterialCompanyId is null || companyBatch && _doc?.CompanyId == absent.MaterialCompanyId) &&
            absent.ContractId == _contractId && absent.ProtocolEpoch == cursor.ProtocolEpoch &&
            absent.PositionId == id && absent.SystemId == source.SystemId && absent.ParentId == source.ParentId &&
            string.Equals(absent.Name, source.Name, StringComparison.Ordinal) &&
            string.Equals(absent.Unit, source.Unit, StringComparison.Ordinal);

        if (row.IsSystemHeader)
        {
            // Supplier headers in the supplier views and system headers in the
            // KP view stand for an explicit, bounded set of top rows. Prove the
            // exact unfiltered membership before allowing the selection.
            if (row.IsGroup)
            {
                if (_materialsMode is not ("sup" or "sup_same") ||
                    row.MemberIds.Length is < 1 or > SqlProcurementFieldCommand.MaxOwnedPositions ||
                    row.MemberIds.Any(id => !_materialsById.ContainsKey(id))) return null;
                var supplier = _materialsById[row.MemberIds[0]].Supplier;
                var headerIds = _materialsTop.Where(p => string.Equals(p.Supplier, supplier, StringComparison.Ordinal))
                    .Select(p => p.Id).Order().ToArray();
                return row.MemberIds.Order().SequenceEqual(headerIds) &&
                    headerIds.Length is >= 1 and <= SqlProcurementFieldCommand.MaxOwnedPositions &&
                    headerIds.All(id => Eligible(id) || AbsentEligible(id)) ? headerIds : null;
            }
            if (_materialsMode is not ("sup" or "sup_same") && row.SystemId > 0 ||
                _materialsMode is "sup" or "sup_same" && row.SystemId <= 0 ||
                !_materialsLabels.TryGetValue(row.SystemId, out var label) ||
                !string.Equals(row.Name, label, StringComparison.Ordinal)) return null;
            var systemIds = _materialsTop.Where(p => p.SystemId == row.SystemId)
                .Select(p => p.Id).Order().ToArray();
            return systemIds.Length is >= 1 and <= SqlProcurementFieldCommand.MaxOwnedPositions &&
                systemIds.All(id => Eligible(id) || AbsentEligible(id)) ? systemIds : null;
        }
        if (!row.IsGroup)
        {
            if (!_materialsById.ContainsKey(row.PositionId) ||
                !Eligible(row.PositionId) && !AbsentEligible(row.PositionId)) return null;
            return Equals(row.Source, _materialsById[row.PositionId]) &&
                row.IsSub == (_materialsById[row.PositionId].ParentId is not null) &&
                string.Equals(row.Supplier, _materialsById[row.PositionId].Supplier, StringComparison.Ordinal)
                ? new[] { row.PositionId } : null;
        }

        // A supplier-keyed merged row may move, but its entire shown group
        // must agree with the unfiltered snapshot. Headers are handled above
        // and never become implicit write targets.
        var dependent = _materialsMode is "sup" or "sup_same";
        if (_materialsMode != "same" && !dependent ||
            row.MemberIds.Length is < 2 or > SqlProcurementFieldCommand.MaxOwnedPositions) return null;
        var completeWithAbsence = firstGroup && _materialsMode == "same" && SqlMaterialSupplierCreateCommand.FitsCreationScope(0, row.MemberIds.Length) &&
            basis is { Locked: false, CanCreateSupplierRow: true, Directory: not null } && row.MemberIds.Any(basis.Absent.ContainsKey) &&
            row.MemberIds.All(id => (Eligible(id) || AbsentEligible(id) && basis.Absent[id].OrdinaryRootForm is not null) &&
                _materialsById[id].ParentId is null);
        if (!completeWithAbsence && !row.MemberIds.All(id => Eligible(id) && _materialsById[id].ParentId is null)) return null;
        var key = MaterialsMerge.IdentityKey(row.Name, row.Unit);
        var ids = row.MemberIds.Order().ToArray();
        var peers = groupMembership?.Invoke(key, row.Supplier) ?? _materialsTop.Where(p => MaterialsMerge.IdentityKey(p.Name, p.Unit) == key &&
                (!dependent || string.Equals(p.Supplier, row.Supplier, StringComparison.Ordinal)))
            .Select(p => p.Id);
        if (!peers.Order().SequenceEqual(ids)) return null;
        var suppliers = ids.Select(id => _materialsById[id].Supplier).Distinct(StringComparer.Ordinal).ToArray();
        return string.Equals(row.Supplier, suppliers.Length == 1 ? suppliers[0] : "разные", StringComparison.Ordinal)
            ? ids : null;
    }

    // Keep SQL FLOAT/NULL for every existing member, including NULL peers.
    // The projected decimal is only a display check, never the write basis.
    private SqlProcurementFieldCommand.SummaryFactWitness[]? MaterialSupplierFacts(
        ScopedMaterialsSupplierBasis basis, IReadOnlyList<SqlProcurementFieldOriginal> rows)
    {
        if (!rows.Any(r => _materialsById.TryGetValue(r.PositionId, out var source) && source.Fact.HasValue))
            return null;
        if (!ReferenceEquals(basis.Cursor, _scopedMaterialsCursor))
            throw new SqlWriteDependencyException("Обновите материалы для проверки цен по счёту.");
        return rows.Select(row =>
        {
            if (!_materialsById.TryGetValue(row.PositionId, out var source) ||
                source.NativeProcurementId != row.ProcurementId || source.ParentId is not null ||
                source.NativeCostValues is not { SupplierKnown: true } costs ||
                !row.Value.MatchesNative(costs.SupplierId))
                throw new SqlWriteDependencyException("Изменился состав закупок. Обновите материалы.");
            // The invoice editor can be unavailable on rows with movements.
            // Use the reader-owned raw value, without granting invoice edit rights.
            double? native = source.Fact.HasValue ? BitConverter.Int64BitsToDouble(costs.Fact) : null;
            if (native is double value && (!double.IsFinite(value) || Money.FromDouble(value) != source.Fact) ||
                !costs.MatchesBefore("cost_price", SqlWriteValue.From(native)))
                throw new SqlWriteDependencyException("Изменилась цена по счёту. Обновите материалы.");
            return new SqlProcurementFieldCommand.SummaryFactWitness(row.PositionId, row.ProcurementId, native);
        }).ToArray();
    }

    private SqlWritePreparedCommand PrepareScopedMaterialSupplier(string nonce, long[] ids, string input,
        IReadOnlyList<MaterialsRow> groups, MaterialsRow? inlineRow)
    {
        if (_scopedMaterialsSupplier is not { } basis || !ReferenceEquals(basis.Cursor, _scopedMaterialsCursor))
            throw new SqlWriteDependencyException("Недоступны исходные значения поставщика.");
        if (basis.Locked && input.Trim().Length != 0)
            throw new InvalidOperationException("Подписанный документ: назначение поставщика недоступно, только очистка.");
        if (inlineRow is not null && !string.IsNullOrWhiteSpace(input) &&
            PrepareSupplierNameOffer(nonce, basis, [inlineRow], ids, MaterialsSupplierNameOffer(basis, [inlineRow], ids), input) is {} typed)
            return typed;
        if (ids.Any(id => !basis.Originals.ContainsKey(id)))
            throw new SqlWriteDependencyException(ids.Any(basis.Absent.ContainsKey)
                ? "Назначение поставщика строке без закупки недоступно. Используйте очистку."
                : "Недоступны исходные значения поставщика.");
        if (!SqlSupplierChoice.TryResolveDirectoryName(basis.Directory, input, out var choice))
            throw new InvalidOperationException("Поставщик отсутствует или имя неоднозначно. Обновите справочник.");
        var selectedRows = ids.Select(id => _materialsById[id]).ToArray();
        var componentIds = selectedRows.Where(row => row.ParentId is not null).Select(row => row.Id).ToArray();
        var explicitRootIds = ids.Where(id => basis.Originals.TryGetValue(id, out var original) &&
            original is { NativeParentId: null, LegalOutOfKp: not true }).ToArray();
        var mixedComponentClear = componentIds.Length != 0 && choice is null && _materialsMode == "sup_same" &&
            (groups.Count != 0 || explicitRootIds.Length != 0) &&
            componentIds.All(id => ScopedMaterialsClearableComponent(basis, id) &&
                basis.Originals[id].NativeParentId == _materialsById[id].ParentId);
        var explicitComponentClear = choice is null && groups.Count == 0 &&
            ScopedMaterialsIndependentComponentSelection(basis, ids);
        if (ids.Length > 1 && componentIds.Length != 0 && _materialsMode == "sup_same" &&
            !mixedComponentClear && !explicitComponentClear)
            throw new SqlWriteDependencyException(choice is not null
                ? "Назначение поставщика смешанной выборке с комплектующей недоступно."
                : "Смешанная очистка требует полную группу поставщика.");
        SqlCostGroupOriginal.SupplierTransition? transition = null;
        // In both supplier views an explicit root moves to a different
        // supplier parent. The existing transition proves the affected native
        // cohorts without making the whole header a write target.
        var supplierGroupedRoots = _materialsMode == "sup_same" || _materialsMode == "kp" || _materialsMode == "sup" && !basis.Locked;
        var explicitRoots = supplierGroupedRoots && groups.Count == 0 && ids.Length > 0 &&
            explicitRootIds.Length > 0 &&
            ids.All(id => explicitRootIds.Contains(id) ||
                (mixedComponentClear && ScopedMaterialsClearableComponent(basis, id)));
        if (explicitRoots || (_materialsMode is "sup" or "sup_same" && groups.Count != 0))
        {
            if (_materialsSupplierPublication is not null)
                throw new SqlWriteDependencyException("Дождитесь сверки предыдущей смены группы.");
            var targets = ids.ToHashSet();
            var groupIds = new HashSet<long>();
            // Every selected merged row still requires its complete displayed
            // group. Explicit independent roots may be a subset of any group.
            var groupMembership = ScopedMaterialsSupplierGroupMembership(groups);
            foreach (var group in groups)
            {
                if (ScopedMaterialsSupplierTargets(group, basis.Cursor, groupMembership: groupMembership) is not { } selected ||
                    !selected.All(targets.Contains))
                    throw new SqlWriteDependencyException("Не подтверждён полный состав выбранной группы поставщика.");
                groupIds.UnionWith(selected);
            }
            if (ids.Any(id => !groupIds.Contains(id) &&
                basis.Originals[id] is not { NativeParentId: null, LegalOutOfKp: not true } &&
                !ScopedMaterialsClearableComponent(basis, id)))
                throw new SqlWriteDependencyException("Не подтверждён владелец выбранных отдельных строк.");
            var rootTargets = targets.Where(id => _materialsById[id].ParentId is null).ToHashSet();
            foreach (var sourceGroup in selectedRows.GroupBy(row => row.Supplier, StringComparer.Ordinal))
            {
                var source = sourceGroup.Key;
                if (source.Length != 0 && (!SqlSupplierChoice.TryResolveDirectoryName(basis.Directory, source, out var from) ||
                    from is null || !string.Equals(from.Name, source, StringComparison.Ordinal) ||
                    sourceGroup.Any(row => !Equals(basis.Originals[row.Id].Value.Value, from.Id))))
                    throw new SqlWriteDependencyException("Не подтверждён исходный поставщик группы.");
            }
            var target = choice?.Name ?? "";
            // Components stay outside the root supplier-group proof. Only root
            // rows define the affected source and destination groups.
            var affected = selectedRows.Where(row => row.ParentId is null)
                .GroupBy(row => MaterialsMerge.IdentityKey(row.Name, row.Unit))
                .ToDictionary(g => g.Key, g => g.Select(row => row.Supplier).Append(target).ToHashSet(StringComparer.Ordinal));
            // One pass over the unfiltered snapshot, including untouched peers
            // in every affected source and destination group.
            var absentPeers = new List<SqlMaterialSupplierAbsence>();
            var peers = _materialsTop.Where(p => affected.TryGetValue(MaterialsMerge.IdentityKey(p.Name, p.Unit), out var suppliers) &&
                suppliers.Contains(p.Supplier))
                .Take(SqlProcurementFieldCommand.MaxOwnedPositions + 1).Select(p =>
                {
                    if (!basis.Locked && !targets.Contains(p.Id) && p.NativeProcurementId is null &&
                        p.Supplier.Length == 0 && !p.IsAreaSummary && p.ParentId is null &&
                        basis.Absent.TryGetValue(p.Id, out var absent) &&
                        absent.PositionId == p.Id && absent.SystemId == p.SystemId &&
                        absent.Name == p.Name && absent.Unit == p.Unit)
                    {
                        // This root participates in membership only. A NULL
                        // supplier on an existing row is different evidence.
                        absentPeers.Add(absent);
                        return null;
                    }
                    if (p.NativeProcurementId is not > 0 || p.IsAreaSummary || p.ParentId is not null ||
                        !basis.Originals.TryGetValue(p.Id, out var original) || original.ProcurementId != p.NativeProcurementId ||
                        original.Identity.SystemId != p.SystemId || original.Identity.Name.Value is not string name ||
                        original.Identity.Unit.Value is not string unit || name != p.Name || unit != p.Unit ||
                        !string.Equals(original.SupplierName ?? "", p.Supplier, StringComparison.Ordinal))
                        throw new SqlWriteDependencyException("Не подтверждены точные исходные строки затронутых групп.");
                    return original;
                }).OfType<SqlProcurementFieldOriginal>().ToArray();
            transition = SqlCostGroupOriginal.SupplierTransition.CreateMultiple(peers, rootTargets, choice, absentPeers);
        }
        IEnumerable<(string Name, string Unit)> keys = transition is null ? groups.Select(group => (group.Name, group.Unit)) : [];
        var selectedOriginals = ids.Select(id => basis.Originals[id]).ToArray();
        var facts = (transition is not null || groups.Count != 0) &&
            selectedOriginals.All(r => r.NativeParentId is null && !r.DocumentLocked &&
                (r.LegalOwner is null || SqlProcurementFieldCommand.IsLegalSupplierRoot(r)))
            ? MaterialSupplierFacts(basis, selectedOriginals) : null;
        var command = SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,
            selectedOriginals, Guid.NewGuid(), _scopedSession, choice, Guid.NewGuid(), keys, transition, exactFacts: facts);
        return SqlWriteExecutor.Prepare(command.Intent, command);
    }

    // Both supplier dialogs may pump Dispatcher messages. Retain the
    // displayed owner/visit even when a cached page is reattached unchanged.
    private Func<bool> CaptureScopedMaterialsSupplierContext()
    {
        var basis = _scopedMaterialsSupplier;
        var nonce = _scopedReadNonce;
        var grid = MaterialsGrid;
        var owner = Window.GetWindow(this);
        var revision = _materialsRevision;
        var data = _materialsData;
        var visible = _materialsVisibleRows;
        var mode = _materialsMode;
        var order = _materialsOrderVersion;
        var visit = _materialsFeedVisit;
        var generation = _materialsLoadVersion;
        var contract = _contractId;
        var connection = _sqlConnectionString;
        return () => basis is not null && nonce is not null && owner is { IsLoaded: true } &&
            ReferenceEquals(owner, Window.GetWindow(this)) &&
            ReferenceEquals(basis, _scopedMaterialsSupplier) && ReferenceEquals(data, _materialsData) &&
            ReferenceEquals(visible, _materialsVisibleRows) && ReferenceEquals(grid, MaterialsGrid) &&
            nonce == _scopedReadNonce && revision == _materialsRevision && mode == _materialsMode &&
            order == _materialsOrderVersion && visit == _materialsFeedVisit && generation == _materialsLoadVersion &&
            contract == _contractId && connection == _sqlConnectionString;
    }

    // The scoped dialog and Delete operate on explicit rows, including
    // existing components. System/supplier headers remain inadmissible.
    private long[] ScopedMaterialsSupplierSelectedIds() => MaterialsClearIds("supplier", null);

    // Explicit roots and complete same-name/unit groups retain the same native
    // supplier roles. Supplier-dependent groups need a different transition
    // proof, so their first/mixed creation remains outside this selector.
    private bool ScopedMaterialsCompanyFirstBatch(ScopedMaterialsSupplierBasis basis, MaterialsRow[] rows, long[] ids)
    {
        if (_materialsMode is not ("kp" or "same" or "sup" or "sup_same") ||
            _doc is not { Kind: "kp", CompanyId: > 0, Locked: false, IsStage: false, StageRest: false, BaseContractId: null } ||
            basis is not { Locked: false, CanCreateSupplierRow: true, Directory: not null } ||
            rows.Length == 0 || !ids.Any(basis.Absent.ContainsKey)) return false;
        var company = _doc.CompanyId;
        var mixed = ids.Any(basis.Originals.ContainsKey);
        bool Eligible(CostMaterialsPosition source) => source is { ParentId: null, IsAreaSummary: false } &&
            (source is { NativeProcurementId: null, Supplier.Length: 0, Fact: null } &&
                basis.Absent.TryGetValue(source.Id, out var absent) &&
                absent is { ParentId: null, Locked: false, OrdinaryRootForm: "" or "kp" } && absent.MaterialCompanyId == company ||
             mixed && source.NativeProcurementId is > 0 &&
                basis.Originals.TryGetValue(source.Id, out var existing) && existing.ProcurementId == source.NativeProcurementId &&
                existing is { NativeParentId: null, LegalOwner: null, LegalBase: null, LegalOutOfKp: not true, DocumentLocked: false,
                    Identity.StageSourceId: null, Identity.Form.Value: "" or "kp" } && existing.MaterialCompanyId == company);

        if (_materialsMode == "same" && rows.All(row => row is { IsGroup: true, IsSub: false, IsSystemHeader: false }))
        {
            // The common group target proof below checks unfiltered membership;
            // this pass only verifies the native role of every actual member.
            var members = rows.SelectMany(row => row.MemberIds).ToArray();
            var selected = ids.ToHashSet();
            return members.Length == ids.Length && selected.SetEquals(members) &&
                SqlMaterialSupplierCreateCommand.FitsCreationScope(0, ids.Length, companyOwner: true) &&
                !_materialsById.Values.Any(p => p.ParentId is long parent && selected.Contains(parent)) &&
                members.All(id => _materialsById.TryGetValue(id, out var source) && Eligible(source));
        }
        if (mixed && _materialsMode != "kp") return false;
        return rows.Length == ids.Length && rows.All(row => row is { IsGroup: false, IsSub: false,
            IsSystemHeader: false, HasChildren: false, Source: { } source } &&
            row.PositionId == source.Id && Eligible(source));
    }

    private static bool ScopedMaterialsIndependentComponent(ScopedMaterialsSupplierBasis basis, long id) =>
        basis.Originals.TryGetValue(id, out var original) &&
        original is { NativeParentId: not null, LegalOwner: null, LegalOutOfKp: not true };

    private bool ScopedMaterialsIndependentComponentSelection(ScopedMaterialsSupplierBasis basis, long[] ids) =>
        !basis.Locked && ids.Length > 1 && ids.All(id =>
            ScopedMaterialsIndependentComponent(basis, id) &&
            _materialsById.TryGetValue(id, out var source) && source.ParentId is long parent &&
            basis.Originals[id].NativeParentId == parent);

    private bool ScopedMaterialsOrdinaryComponentBatch(ScopedMaterialsSupplierBasis basis, long[] ids,
        IReadOnlyList<MaterialsRow> selection) =>
        _materialsMode is "kp" or "same" && _doc is { Kind: "kp", CompanyId: null, Locked: false,
            IsStage: false, StageRest: false, BaseContractId: null } &&
        _estimate is { Locked: false, MoneyFromStages: false } &&
        ReferenceEquals(basis.Cursor, _scopedMaterialsCursor) && !basis.Cursor.IsPartial &&
        basis is { Locked: false, Directory.Count: > 0 } &&
        selection.Count == ids.Length && selection.All(row => row is { IsSub: true, IsGroup: false,
            IsSystemHeader: false, IsWork: false }) &&
        ScopedMaterialsIndependentComponentSelection(basis, ids) &&
        ids.All(basis.OrdinaryComponentSupplierEligibility.Contains) &&
        SqlProcurementFieldCommand.CanAssignOrdinaryExistingComponentBatch(ids.Select(id => basis.Originals[id]).ToArray());

    // Components are always outside the root supplier-group proof: they keep
    // only their exact native original CAS. Legal components are clear-only;
    // assignment remains refused above.
    private static bool ScopedMaterialsClearableComponent(ScopedMaterialsSupplierBasis basis, long id) =>
        basis.Originals.TryGetValue(id, out var original) &&
        original is { NativeParentId: not null, LegalOutOfKp: not true };

    private bool MultipleMaterialsSupplierGroups(MaterialsRow[] rows, long[] ids) =>
        rows.Length > 1 && _materialsMode == "same" &&
        rows.All(r => r.IsGroup && !r.IsSub && !r.IsSystemHeader) &&
        rows.Sum(r => r.MemberIds.Length) == ids.Length;

    // Only the existing ordinary FIFO, exact published absence and complete
    // cached supplier directory may expose a pending first assignment. It is
    // never a new directory creation, group, component or cross-tab writer.
    private (ScopedCellBurst Burst,SqlEstimateIdentityCommand.IndependentRootInput Prior,SqlMaterialSupplierAbsence Absence)?
        PendingFirstMaterialSupplier(MaterialsRow row)
    {
        if (_scopedCellBurst is not {Accepted:[var prior],SupersededOwnRead:null} burst ||
            !ScopedCellBurstCurrent(burst,"materials") || !DirectInput(prior.Command) ||
            prior.Field is not ("cost_note" or "qty" or "price" or "purchase_price") || prior.Id==row.PositionId ||
            IndependentRootPrefix(burst,"materials") is not [var proof] || _scopedEstimateIdentity is not {} identity ||
            _scopedMaterialsSupplier is not {Locked:false,CanCreateSupplierRow:true,Directory:not null} basis ||
            !ReferenceEquals(basis.Cursor,_scopedMaterialsCursor) || basis.Cursor.IsPartial ||
            basis.Cursor.Version!=burst.Cursor.Version || !basis.Cursor.IsCompletedContinuationOf(burst.Cursor) ||
            _materialsFeedObserved is not {} observed || observed.Version!=basis.Cursor.Version ||
            !observed.IsCompletedContinuationOf(basis.Cursor) ||
            _materialsFeedKinds?.Contains(SqlMaterialSupplierCreateCommand.FixtureKind)!=true ||
            _materialsFeedKinds.Contains(SqlProcurementFieldCommand.FixtureKind)!=true ||
            _scopedFeedKinds?.Contains(SqlMaterialSupplierCreateCommand.FixtureKind)!=true ||
            _scopedFeedKinds.Contains(SqlProcurementFieldCommand.FixtureKind)!=true ||
            row.IsGroup || row.IsSub || row.IsSystemHeader || row.HasChildren || row.HasFact ||
            row.Source is not {ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false,Supplier.Length:0} source ||
            row.PositionId!=source.Id || !_materialsById.TryGetValue(source.Id,out var displayed) || !ReferenceEquals(source,displayed) ||
            ScopedMaterialsSupplierFirstAssignment(basis,[source.Id]) is not {} absent ||
            !SqlMaterialSupplierCreateCommand.MatchesIndependentFirstMaterial(identity,absent)) return null;
        return (burst,proof,absent);
    }

    private MaterialsRow[]? ScopedMaterialsSupplierActionSelection(long[] ids)
    {
        if (ids is [var pendingId] && !HasGridEdit(MaterialsGrid) &&
            GridSelectionScope.Rows(MaterialsGrid).OfType<MaterialsRow>().ToArray() is [var pendingRow] &&
            pendingRow.PositionId==pendingId && PendingFirstMaterialSupplier(pendingRow) is not null &&
            ScopedMaterialsTargets(pendingRow,"supplier",pendingKnownFirstSupplier:true) is [var target] && target==pendingId)
            return [pendingRow];
        if (ScopedMaterialsSelection("supplier", ids, supplierGroupCreation: true) is not { } rows) return null;
        if (_scopedMaterialsSupplier is { } groupBasis && ids.Any(groupBasis.Absent.ContainsKey))
        {
            var missing = ids.Count(groupBasis.Absent.ContainsKey);
            if (!SqlMaterialSupplierCreateCommand.FitsCreationScope(ids.Length - missing, missing)) return null;
            if (missing != ids.Length && (!groupBasis.Locked || rows.Any(r => r.IsGroup) || _materialsMode == "sup") &&
                CaptureMixedMaterialsSupplier(groupBasis, ids, rows,
                    ScopedMaterialsReassignmentGroup(groupBasis, rows, ids, firstGroup: true)) is null) return null;
        }
        // Locked documents keep the legacy mixed clear. In the ordinary
        // unsigned supplier-group screen, one complete root supplier group can
        // be cleared together with independent components. The existing root
        // transition still proves only the roots.
        if (rows.Length != 1 && rows.Any(row => row.IsSub))
        {
            var mixedClear = _scopedMaterialsSupplier is { Locked: false } basis &&
                _materialsMode == "sup_same" && rows.Any(row => row.IsGroup || !row.IsSub) &&
                rows.Where(row => row.IsSub).All(row =>
                    _materialsById.TryGetValue(row.PositionId, out var source) &&
                    source.ParentId is not null &&
                    ScopedMaterialsClearableComponent(basis, row.PositionId) &&
                    basis.Originals[row.PositionId].NativeParentId == source.ParentId);
            // Component-only selections never enter the root supplier
            // grouping proof. Each existing purchase keeps its exact parent.
            var componentClear = _scopedMaterialsSupplier is { } componentBasis &&
                rows.All(row => row is { IsSub: true, IsGroup: false, IsSystemHeader: false }) &&
                ScopedMaterialsIndependentComponentSelection(componentBasis, ids);
            if (_scopedMaterialsSupplier?.Locked != true && !mixedClear && !componentClear) return null;
        }
        return rows;
    }

    private static SqlMaterialSupplierAbsence? ScopedMaterialsSupplierFirstAssignment(ScopedMaterialsSupplierBasis basis, long[] ids) =>
        basis.CanCreateSupplierRow && basis.Directory is not null && ids.Length == 1 &&
        basis.Absent.TryGetValue(ids[0], out var absent) && absent is { Locked: false, OrdinaryRootForm: not null } &&
        (absent.MaterialCompanyId is null || absent is { MaterialCompanyId: > 0, ParentId: null, OrdinaryRootForm: "" or "kp" })
            ? absent : null;

    private static bool ScopedMaterialsSupplierClearOnly(ScopedMaterialsSupplierBasis basis, long[] ids) =>
        basis.Locked || ids.Length == 1 && (basis.Absent.ContainsKey(ids[0]) && ScopedMaterialsSupplierFirstAssignment(basis, ids) is null ||
            basis.Originals.TryGetValue(ids[0], out var original) &&
            original is { NativeParentId: not null, LegalOwner: not null }) ||
        ids.Length > 1 && ids.Any(id => basis.Originals.TryGetValue(id, out var component) &&
            component.NativeParentId is not null);

    private bool ScopedMaterialsSupplierAlreadyAbsent(ScopedMaterialsSupplierBasis basis, long id)
    {
        if (!_materialsById.TryGetValue(id, out var source) || source.Supplier.Length != 0) return false;
        if (source.NativeProcurementId is null)
            return basis.Absent.TryGetValue(id, out var absent) && absent.MaterialCompanyId is null &&
                absent.ContractId == _contractId && absent.ProtocolEpoch == basis.Cursor.ProtocolEpoch &&
                absent.PositionId == id && absent.SystemId == source.SystemId && absent.ParentId == source.ParentId &&
                string.Equals(absent.Name, source.Name, StringComparison.Ordinal) &&
                string.Equals(absent.Unit, source.Unit, StringComparison.Ordinal);
        return basis.Originals.TryGetValue(id, out var original) &&
            original.ContractId == _contractId && original.ProtocolEpoch == basis.Cursor.ProtocolEpoch &&
            original.PositionId == id && original.ProcurementId == source.NativeProcurementId &&
            original.Value.Value is null && original.Identity.SystemId == source.SystemId &&
            original.Identity.ParentId is null && original.NativeParentId == source.ParentId &&
            original.LegalOutOfKp != true &&
            string.Equals(original.SupplierName ?? "", source.Supplier, StringComparison.Ordinal) &&
            string.Equals(original.Identity.Name.Value as string ?? "", source.Name, StringComparison.Ordinal) &&
            string.Equals(original.Identity.Unit.Value as string ?? "", source.Unit, StringComparison.Ordinal);
    }

    private async Task SubmitScopedMaterialSupplierAbsentClearAsync(ScopedMaterialsSupplierBasis basis, long[] ids)
    {
        if (_scopedReadNonce is not { } nonce || !ReferenceEquals(basis, _scopedMaterialsSupplier) ||
            !ReferenceEquals(basis.Cursor, _scopedMaterialsCursor))
        {
            SetStatus("Недоступны исходные значения поставщика S-01.", true);
            return;
        }
        var contextCurrent = CaptureScopedMaterialsSupplierContext();
        if (!contextCurrent())
        {
            SetStatus("Выбор или данные изменились. Повторите действие.", true);
            return;
        }
        var originals = ids.Where(id => basis.Originals.ContainsKey(id))
            .Select(id => basis.Originals[id]).ToArray();
        var absent = ids.Where(id => basis.Absent.ContainsKey(id))
            .Select(id => basis.Absent[id]).ToArray();
        var connection = _sqlConnectionString;
        var contract = _contractId;
        _materialsBusy = true;
        try
        {
            await SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
            {
                SqlProcurementFieldOriginal.RequireUnchangedAbsentMaterialSupplier(
                    conn, tx, contract, originals, absent, ct);
                return true;
            }, CancellationToken.None);
            if (!contextCurrent()) return;
            SetStatus("Поставщик уже отсутствует.", false);
        }
        finally
        {
            _materialsBusy = false;
            UpdateUndoButtons();
        }
    }

    private (SqlProcurementFieldOriginal[] Existing, (SqlMaterialSupplierAbsence Original, long? CatalogId)[] Missing,
        ScopedMaterialsMarkupBasis? Markup, SqlProcurementFieldCommand.SummaryFactWitness[]? Facts)? CaptureMixedMaterialsSupplier(
        ScopedMaterialsSupplierBasis basis, long[] ids, MaterialsRow[] selection, (string Name, string Unit)? groupKey)
    {
        var grouped = groupKey.HasValue || MultipleMaterialsSupplierGroups(selection, ids);
        var company = _doc?.CompanyId;
        var companyMixed = company is > 0 && (grouped || _materialsMode == "kp") &&
            ScopedMaterialsCompanyFirstBatch(basis, selection, ids);
        var markup = companyMixed ? null : _scopedMaterialsMarkup;
        if ((!grouped && (_materialsMode is not ("kp" or "sup" or "same") || selection.Length != ids.Length)) ||
            basis is not { Locked: false, CanCreateSupplierRow: true, Directory: not null } ||
            _doc is not { Kind: "kp", IsStage: false, StageRest: false } || company is not null && !companyMixed ||
            _estimate is not { Locked: false, MoneyFromStages: false } ||
            ids.Length < 2 || !SqlMaterialSupplierCreateCommand.FitsCreationScope(0, ids.Length) ||
            !ids.Any(basis.Originals.ContainsKey) || !ids.Any(basis.Absent.ContainsKey) ||
            !companyMixed && (markup is null || !ReferenceEquals(markup.Cursor, basis.Cursor)))
            return null;

        var existing = new List<SqlProcurementFieldOriginal>();
        var missing = new List<(SqlMaterialSupplierAbsence Original, long? CatalogId)>();
        var remaining = ids.ToHashSet();
        if (grouped && _materialsById.Values.Any(p => p.ParentId is long parent && remaining.Contains(parent)))
            return null;
        var sources = grouped ? ids.Select(id => _materialsById.GetValueOrDefault(id)) : selection.Select(row =>
            row is { IsGroup: false, IsSub: false, IsSystemHeader: false, HasChildren: false, Source: { } source } &&
            row.PositionId == source.Id ? source : null);
        foreach (var source in sources)
        {
            if (source is not { ParentId: null, IsAreaSummary: false } || !remaining.Remove(source.Id)) return null;
            if (basis.Originals.TryGetValue(source.Id, out var original) && original.MaterialCompanyId == company)
                existing.Add(original);
            else if (basis.Absent.TryGetValue(source.Id, out var absent) &&
                absent is { Locked: false, ParentId: null, OrdinaryRootForm: not null } && absent.MaterialCompanyId == company)
            {
                // A supplier assignment does not depend on the displayed price
                // or markup. The company absence reader owns the native catalog.
                if (companyMixed && absent.CompanyCatalog is { Value: null or long } catalog)
                    missing.Add((absent, (long?)catalog.Value));
                else if (markup is not null && markup.Originals.TryGetValue(source.Id, out var native) &&
                    MatchesScopedMaterialsMarkup(source.Id, markup))
                    missing.Add((absent, (long?)native.Sale.Identity.CatalogId.Value));
                else return null;
            }
            else return null;
        }
        var previous = existing.ToArray();
        if (remaining.Count != 0 || !SqlMaterialSupplierCreateCommand.CanReassign(previous, wideMaterials: true, allowWork: true)) return null;
        SqlProcurementFieldCommand.SummaryFactWitness[]? facts = null;
        if (companyMixed)
        {
            try { facts = MaterialSupplierFacts(basis, previous); }
            catch (SqlWriteDependencyException) { return null; }
        }
        return SqlMaterialSupplierCreateCommand.FitsCreationScope(previous.Length, missing.Count, facts is not null, companyMixed)
            ? (previous, missing.ToArray(), markup, facts) : null;
    }

    private (string Name, string Unit)? ScopedMaterialsReassignmentGroup(ScopedMaterialsSupplierBasis basis,
        MaterialsRow[] selection, long[] ids, bool firstGroup = false) => _materialsMode == "same" &&
        selection is [{ IsGroup: true, IsSystemHeader: false, IsSub: false } group] &&
        ScopedMaterialsSupplierTargets(group, basis.Cursor, firstGroup,
            companyBatch: firstGroup && ScopedMaterialsCompanyFirstBatch(basis, selection, ids)) is { } complete && complete.SequenceEqual(ids)
        ? (group.Name, group.Unit) : null;

    // This temporary ItemsSource has NO MaterialsRow items. Even a re-entrant command
    // cannot mistake its visual identities or uncommitted group membership for SQL evidence.
    internal sealed class SupplierDisplayRow(MaterialsRow row, Func<MaterialsRow,MaterialsRow?>? painted=null) : System.Dynamic.DynamicObject
    {
        internal MaterialsRow Display { get; } = row;
        private static readonly Dictionary<string, System.Reflection.PropertyInfo> Fields =
            typeof(MaterialsRow).GetProperties().ToDictionary(p => p.Name, StringComparer.Ordinal);
        public override bool TryGetMember(System.Dynamic.GetMemberBinder binder, out object? result)
        {
            if (Fields.TryGetValue(binder.Name, out var property))
            {
                var overlay=binder.Name is nameof(MaterialsRow.PendingNoteText) or nameof(MaterialsRow.PreviewIdentityUnit)
                    or nameof(MaterialsRow.PreviewIdentityName) or nameof(MaterialsRow.NameTooltip)
                    ? painted?.Invoke(Display):null;
                result=property.GetValue(overlay??Display);return true;
            }
            result = null; return false;
        }
    }

    private sealed class SupplierDisplayTree(IEnumerable<MaterialsRow> rows, Func<bool> sameVisit, Func<System.Collections.IEnumerable> refilter,
        Func<MaterialsRow,MaterialsRow?>? painted=null)
        : List<SupplierDisplayRow>(rows.Select(r => new SupplierDisplayRow(r,painted)))
    {
        internal Func<bool> SameVisit { get; } = sameVisit;
        internal Func<System.Collections.IEnumerable> Refilter { get; } = refilter;
    }

    private static (bool Header, string Supplier, string Name, string Unit) SupplierFoldKey(MaterialsRow row)
    {
        var key = MaterialsMerge.IdentityKey(row.Name, row.Unit);
        return (row.IsSystemHeader, row.SupplierBranch ?? row.Parent?.SupplierBranch ?? "",
            row.IsSystemHeader ? "" : key.Name, row.IsSystemHeader ? "" : key.Unit);
    }

    internal static (List<MaterialsRow> Rows, MaterialsVisibleRows Index) BuildSupplierDisplayTree(CostMaterialsData snapshot, IReadOnlySet<long> ids,
        string name, int contract, string mode, string sort, MaterialsOrder order)
    {
        var top = snapshot.Positions.Where(p => p.ParentId is null)
            .Select(p => ids.Contains(p.Id) ? p with { Supplier = name } : p).ToList();
        var rows = MaterialsBuildOrderedRows(order.Order(contract, mode, sort, top, MatRowColors),
            MaterialsProjection.SystemLabels(snapshot.Systems), mode, default);
        return (rows, new MaterialsVisibleRows(rows));
    }

    private static HashSet<MaterialsRow> ApplySupplierFolds(List<MaterialsRow> rows,
        IReadOnlyDictionary<(bool, string, string, string), bool> expansion, IReadOnlySet<(bool, string, string, string)> searchFolds)
    {
        var folded = new HashSet<MaterialsRow>();
        foreach (var row in rows.Where(row => row.HasChildren))
        {
            var key = SupplierFoldKey(row);
            if (expansion.TryGetValue(key, out var open)) row.IsExpanded = open;
            if (searchFolds.Contains(key)) folded.Add(row);
        }
        return folded;
    }

    internal sealed record SupplierSelection((string Id, DataGridColumn Column)[] Cells,
        (string Id, DataGridColumn Column)? Current, GridViewportOffsets? Scroll)
    {
        internal static string Key(object item)
        {
            var r = item is SupplierDisplayRow shadow ? shadow.Display : (MaterialsRow)item;
            if (r.IsSystemHeader && r.SupplierBranch is null) return "system:" + r.SystemId;
            return !r.IsGroup ? "p" + r.PositionId : (r.IsSystemHeader ? "s:" + r.SupplierBranch : "g") +
                ":" + string.Join(",", r.MemberIds.Order());
        }

        internal static SupplierSelection Capture(DataGrid grid)
        {
            var active = grid.CurrentCell;
            return new(GridSelectionScope.CaptureVisibleCells<object>(grid).Select(c => (Key(c.Item), c.Column)).ToArray(),
                GridSelectionScope.IsCurrentVisibleCell(grid, active) ? (Key(active.Item), active.Column) : null,
                GridViewportOffsets.Capture(grid));
        }

        internal SupplierSelection AfterRefusal(SupplierSelection? painted, SupplierSelection live) =>
            painted is not null && live.Current == painted.Current && live.Cells.SequenceEqual(painted.Cells)
                ? this with { Scroll = live.Scroll } : live;

        internal void Swap(DataGrid grid, System.Collections.IEnumerable next, Func<bool> current)
        {
            if (!current() || HasGridEdit(grid)) return;
            grid.ItemsSource = next;
            bool Owns() => current() && ReferenceEquals(grid.ItemsSource, next) && !HasGridEdit(grid);
            GridSelectionScope.RestoreKeyedCellsAndCurrent(grid, next.Cast<object>(), Cells, Key, Current, isCurrent: Owns);
            if (Owns()) Scroll?.RestoreDeferred(grid, Owns);
        }
    }

    // First purchase only changes the supplier column in the Materials projection. The new
    // procurement ID is generated by SQL; neither invent it nor attach an editable row to the preview.
    internal static string? KnownFirstSupplierTreeName(SqlWritePreparedCommand prepared,
        IReadOnlySet<long> targets, Func<long, bool> vacantRoot)
    {
        if (prepared.Adapter is not SqlMaterialSupplierCreateCommand || targets.Count == 0) return null;
        var changes = prepared.Intent.Changes;
        if (changes.Count != targets.Count || changes[0].Desired.Value is not long id ||
            changes.Any(c => c.Target is not { Entity: SqlWriteEntity.Position, Field: "material_supplier_creation" } ||
                c.Expected.Value is not null || !c.Desired.Equals(changes[0].Desired) || !vacantRoot(c.Target.Id)) ||
            !targets.SetEquals(changes.Select(c => c.Target.Id))) return null;
        return PreparedSupplierName(prepared, id);
    }

    private Action<PendingCellOutcome>? BeginMaterialSupplierTree(SqlWritePreparedCommand prepared, long[] ids)
    {
        var grid = MaterialsGrid;
        var mode = _materialsMode; var sort = _materialsSort;
        if (mode is not ("sup" or "sup_same") || grid?.ItemsSource is not ObservableCollection<MaterialsRow> before ||
            _materialsData is not { } snapshot || _scopedMaterialsSupplier is not { } basis ||
            !ReferenceEquals(basis.Cursor, _scopedMaterialsCursor)) return null;
        var targets = ids.ToHashSet();
        if (targets.Count != ids.Length || targets.Count == 0) return null;
        string? name;
        if (prepared.Adapter is SqlMaterialSupplierCreateCommand)
        {
            name = KnownFirstSupplierTreeName(prepared, targets, id => !basis.Locked &&
                basis.Absent.TryGetValue(id, out var a) && a is { ParentId: null, Locked: false, OrdinaryRootForm: not null } &&
                a.ContractId == _contractId && a.ProtocolEpoch == basis.Cursor.ProtocolEpoch &&
                _materialsById.TryGetValue(id, out var p) && p is { ParentId: null, NativeProcurementId: null, Fact: null, Supplier.Length: 0 } &&
                p.SystemId == a.SystemId && p.Name == a.Name && p.Unit == a.Unit);
        }
        else if (prepared.Adapter is SqlProcurementFieldCommand { IsMaterialSupplier: true, Field: SqlProcurementField.Supplier } command)
        {
            var keys = command.ReadbackKeys();
            if (keys.Length != targets.Count || !targets.SetEquals(keys.Select(k => k.PositionId)) ||
                keys.Any(k => !basis.Originals.TryGetValue(k.PositionId, out var orig) || orig.ProcurementId != k.ProcurementId ||
                    !_materialsById.TryGetValue(k.PositionId, out var p) || p.NativeProcurementId != k.ProcurementId ||
                    p.Supplier != (orig.SupplierName ?? ""))) return null;
            var requested = prepared.Intent.Changes.Where(c => c.Target.Entity == SqlWriteEntity.Procurement &&
                c.Target.Field == "supplier_id").ToArray();
            if (requested.Length != keys.Length || !keys.Select(k => k.ProcurementId).ToHashSet()
                .SetEquals(requested.Select(c => c.Target.Id)) || requested.Any(c => !c.Desired.Equals(requested[0].Desired))) return null;
            // Under a locked document the normal «По поставщику» explicit-root clear needs
            // no transition writer: regroup only this complete snapshot and only on screen.
            if (command.MaterialSupplierTransition is null && !(mode == "sup" && snapshot.Locked && basis.Locked &&
                requested[0].Desired.Value is null && keys.All(k => basis.Originals[k.PositionId] is { DocumentLocked: true, NativeParentId: null } &&
                    _materialsById[k.PositionId].ParentId is null))) return null;
            name = PreparedSupplierName(prepared, requested[0].Desired.Value);
        }
        else return null;
        if (name is null) return null;
        var owner = new MaterialPaintOwner(_materialsFeedVisit, _contractId, _scopedReadNonce, snapshot);
        var filter = ExportFilter(); var order = _materialsOrder.Fork(); var orderVersion = _materialsOrderVersion;
        var expansion = _materialsBuilt.Where(r => r.HasChildren).ToDictionary(SupplierFoldKey, r => r.IsExpanded);
        var folds = _materialsSearchDisclosure.SearchCollapsed.Select(SupplierFoldKey).ToHashSet();
        bool SameVisit() => owner.SameVisit(this) && !_detached && mode == _materialsMode && sort == _materialsSort &&
            _visibleEstimateMode == "materials" && ReferenceEquals(grid, MaterialsGrid);
        Func<bool> sameOwner = SameVisit;
        SupplierSelection? originalSelection = null, paintedSelection = null;
        var rejected = false;
        _ = PaintAsync();
        return outcome =>
        {
            if (outcome != PendingCellOutcome.Rejected) return;
            rejected = true;
            if (SameVisit() && grid.ItemsSource is SupplierDisplayTree current && ReferenceEquals(current.SameVisit, sameOwner))
                originalSelection?.AfterRefusal(paintedSelection, SupplierSelection.Capture(grid)).Swap(grid, current.Refilter(), sameOwner);
        };
        async Task PaintAsync()
        {
            try
            {
                var (projection, shown) = await Task.Run(() =>
                {
                    var detached = BuildSupplierDisplayTree(snapshot, targets, name, owner.Contract, mode, sort, order);
                    var f = ApplySupplierFolds(detached.Rows, expansion, folds);
                    detached.Index.UpdateDisplayedExpansion(filter.Query, f);
                    return (detached, detached.Index.FilterCurrent(filter.Query, filter.NoCost, filter.NoPrice, filter.SystemId, f));
                });
                if (rejected || !owner.Current(this) || !SameVisit() || !ReferenceEquals(grid.ItemsSource, before) ||
                    orderVersion != _materialsOrderVersion || filter != ExportFilter() || HasGridEdit(grid) ||
                    !_materialsBuilt.Where(r => r.HasChildren).All(r => expansion.TryGetValue(SupplierFoldKey(r), out var open) && open == r.IsExpanded) ||
                    !folds.SetEquals(_materialsSearchDisclosure.SearchCollapsed.Select(SupplierFoldKey))) return;
                originalSelection = SupplierSelection.Capture(grid);
                originalSelection.Swap(grid, new SupplierDisplayTree(shown, sameOwner, Refilter), () => SameVisit() && !rejected);
                paintedSelection = SupplierSelection.Capture(grid);
                System.Collections.IEnumerable Refilter()
                {
                    var f = ExportFilter();
                    if (ReferenceEquals(snapshot, _materialsData) && !rejected)
                    {
                        expansion = _materialsBuilt.Where(r => r.HasChildren).ToDictionary(SupplierFoldKey, r => r.IsExpanded);
                        folds = _materialsSearchDisclosure.SearchCollapsed.Select(SupplierFoldKey).ToHashSet();
                        filter = f;
                        var folded = ApplySupplierFolds(projection.Rows, expansion, folds);
                        projection.Index.UpdateDisplayedExpansion(f.Query, folded);
                        return new SupplierDisplayTree(projection.Index.FilterCurrent(f.Query, f.NoCost, f.NoPrice, f.SystemId, folded), sameOwner, Refilter);
                    }
                    // Restore surviving semantic folds, not row references which may have changed.
                    var nativeFolds = ApplySupplierFolds(_materialsBuilt, expansion, folds);
                    if (GridSearchQuery.EquivalentQueries(filter.Query, f.Query))
                    {
                        _materialsSearchDisclosure.ExpandSearchSections();
                        foreach (var header in nativeFolds) _materialsSearchDisclosure.TryToggleSearch(header);
                    }
                    var active = _materialsSearchDisclosure.SearchCollapsed;
                    _materialsVisibleRows.UpdateDisplayedExpansion(f.Query, active);
                    return new ObservableCollection<MaterialsRow>(_materialsVisibleRows.FilterCurrent(
                        f.Query, f.NoCost, f.NoPrice, f.SystemId, active));
                }
            }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); } // a view failure cannot affect the reserved SQL command
        }
    }

    // One existing directory supplier on an ordinary vacant root can lead
    // the same FIFO as unrelated prices. Do not start a new-name/company/
    // group assignment here; and require the isolated addressed read owner.
    private bool TryStartKnownFirstMaterialsSupplier(SqlWritePreparedCommand prepared,MaterialsRow row,
        ScopedMaterialsSupplierBasis basis,SqlMaterialSupplierAbsence absence,SqlSupplierChoice choice,Func<bool> selectionCurrent,
        ScopedMaterialsEditor? inlineEditor=null,Action? onReserved=null)
    {
        if(_scopedCellBurst is not null || _materialsMode!="kp" || !OrdinaryEstimateMoneyOwner ||
            _estimate is not {Locked:false} document || !ScopedEstimateReady(document) || _scopedCursor is not {IsPartial:false} floor ||
            _scopedReadNonce is not {} nonce || _scopedEstimateIdentity is not {} identity ||
            !ReferenceEquals(_scopedIdentityCursor,floor) || _scopedCells is null ||
            _scopedEstimateFinancial is not {} parent || !FinancialBasisCurrent(parent,floor) ||
            _scopedMaterialsFinancial is not {} financial || !FinancialBasisCurrent(financial,_scopedMaterialsCursor) ||
            parent.Original.Identity!=identity.Owner || financial.Original.Identity!=identity.Owner ||
            _materialsData is not {Locked:false} data || MaterialsGrid is not {} grid ||
            !selectionCurrent() || (inlineEditor is null ? HasGridEdit(grid) : _doc.CompanyId is not (null or >0) ||
                !ReferenceEquals(inlineEditor,_scopedMaterialsEditor) || !ReferenceEquals(inlineEditor.Row,row) || inlineEditor.Field!="supplier" ||
                inlineEditor.Ids is not [var typed] || typed!=row.PositionId || !ReferenceEquals(inlineEditor.SupplierBasis,basis) ||
                !ReferenceEquals(inlineEditor.Cursor,basis.Cursor) || !ReferenceEquals(inlineEditor.Snapshot,data)) ||
            row is not {IsGroup:false,IsSub:false,HasChildren:false,
                Source:{ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false,Supplier.Length:0} native} ||
            row.PositionId!=absence.PositionId || !_materialsById.TryGetValue(row.PositionId,out var displayed) || !ReferenceEquals(native,displayed) ||
            prepared.Adapter is not SqlMaterialSupplierCreateCommand {IsOwnedMaterialCreation:true} creation ||
            choice.ProtocolEpoch!=floor.ProtocolEpoch || basis.Directory?.Any(item=>ReferenceEquals(item,choice))!=true ||
            prepared.Intent.Changes is not [var supplierChange] || !supplierChange.Desired.MatchesNative(choice.Id) ||
            !ScopedQueueIntentCurrent(prepared,_sqlConnectionString,nonce,floor.ProtocolEpoch))return false;
        // Never reinterpret the NULL-company ordinary marker. A company first
        // supplier owns the exact separate native absence and financial series.
        SqlMaterialSupplierCreateCommand.CompanyFirstMaterial? companyFirst=null;
        if(_doc.CompanyId is >0)
        {
            if(!FinancialRootBasisCurrent(financial,"materials") || financial.FinancialRoots is not {} roots ||
                (companyFirst=SqlMaterialSupplierCreateCommand.CompanyFirstMaterial.Capture(prepared,absence,identity,financial.Original,roots)) is null)return false;
        }
        else if(_doc.CompanyId is not null || !creation.IsKnownFirstMaterialRoot || !creation.MatchesFrozenIndependentFirstMaterial(identity,absence))return false;
        var source=grid.ItemsSource;var order=_materialsOrderVersion;var load=_materialsLoadVersion;
        var paint=new MaterialPaintOwner(_materialsFeedVisit,_contractId,nonce,data);
        var session=_scopedSession;var connection=_sqlConnectionString;var id=row.PositionId;
        bool Owner()=>paint.Current(this) && OrdinaryEstimateMoneyOwner && _materialsMode=="kp" &&
            session==_scopedSession && connection==_sqlConnectionString && ReferenceEquals(floor,_scopedCursor) &&
            ReferenceEquals(parent,_scopedEstimateFinancial) && ReferenceEquals(financial,_scopedMaterialsFinancial) &&
            ReferenceEquals(basis,_scopedMaterialsSupplier) && ReferenceEquals(basis.Cursor,_scopedMaterialsCursor) &&
            ReferenceEquals(basis.Cursor,_materialsFeedBasis) && basis.Cursor.IsSameCompletedCheckpoint(floor) &&
            _materialsFeedObserved?.IsSameCompletedCheckpoint(basis.Cursor)==true &&
            basis.Absent.TryGetValue(id,out var held) && held==absence && ReferenceEquals(identity,_scopedEstimateIdentity) &&
            _materialsRevision==_serverRevision && !_materialsLoading && !_materialsBusy && !_materialsSearchDirty && !_materialsFilterDeferred &&
            !_materialsProjection.IsPending && !_materialsViewProjection.IsPending && !_materialsSearchProjection.IsPending &&
            _scopedFeedKinds is {} kinds && _materialsFeedKinds?.SetEquals(kinds)==true &&
            kinds.Contains(SqlMaterialSupplierCreateCommand.FixtureKind) && kinds.Contains(SqlProcurementFieldCommand.FixtureKind) &&
            order==_materialsOrderVersion && load==_materialsLoadVersion && ReferenceEquals(grid,MaterialsGrid) &&
            ReferenceEquals(source,grid.ItemsSource) && ReferenceEquals(native,row.Source) && GridSelectionScope.IsCurrentRow(grid,row);
        if(!Owner() || !selectionCurrent())return false;
        var burst=new ScopedCellBurst(document,floor,nonce,connection,null)
        {
            CostTabOwner=Owner,CanProjectEstimateMoney=false,CompanyFirstMaterial=companyFirst,
            FinancialRootBasis=companyFirst is null?null:financial,
            CompanyRows=companyFirst is null?null:new(){id},FinancialReservations=companyFirst is null?null:new(),
            LastFinancialReservation=companyFirst is null?null:new(),FinancialTextReservations=companyFirst is null?null:new()
        };
        var recovery=_cellRecovery.Begin([id],"supplier",choice.Name,row.Name);
        if(!EnqueueScopedBurstInput(burst,id,"supplier",choice.Name,row.Name,prepared,()=>
        {
            if(!Owner())return null;
            var settle=PaintMaterialsCell(row,choice.Name,MaterialDisplayCell.Supplier,paint);
            return settle is null?null:outcome=>settle(outcome==PendingCellOutcome.Uncertain?PendingCellOutcome.Rejected:outcome);
        },CaptureCostGridIdleRow(grid,row,Owner),preparedRecovery:recovery,onAccepted:onReserved))
        {
            const string reason="Поставщик не отправлен; исходные данные изменились.";
            _cellRecovery.RecordFailure(recovery,false,reason);
            SetStatus(reason,true);ScheduleCellRecoveryReport();
        }
        return true; // once attempted, never send a second command via the standalone route
    }

    // Keep the accepted supplier's actual FIFO and receipt while its lone
    // addressed read is running. The read uses the existing single-command
    // native adapter without retiring that exact owner before another editor.
    private ScopedCellInput? ExactSoleKnownFirstSupplier(ScopedCellBurst burst,string mode)
    {
        if(burst.CompanyFirstMaterial is {} company)
            return mode is ("materials" or "summary") && _visibleEstimateMode==mode && ReferenceEquals(burst,_scopedCellBurst) &&
                _saveAwaitingReadback && !_scopedWritePending && System.Threading.Volatile.Read(ref _pendingWrites)==0 && ScopedQueuePending==0 &&
                _scopedConfirmedReadback is null && _scopedStageReadbacks.Count==0 && (mode!="materials" || _materialsSupplierPublication is null) &&
                burst is {Running:false,Accepted:[var only],Next:1,Arrival:null,GroupLane:null,ReadbackFailure:null} &&
                burst.Pending.Count==0 && FinancialRootSlotCount(burst)==1 && ExactFinancialRootPrefix(burst) &&
                only.Field=="supplier" && ReferenceEquals(only.Command,company.Prepared) && only.Id==company.Absence.PositionId &&
                only.ConfirmedReceipt is {} own && company.ReceiptProof(own,_scopedSession) is not null ? only:null;
        if(mode is not ("materials" or "summary") || !_saveAwaitingReadback || _scopedWritePending || System.Threading.Volatile.Read(ref _pendingWrites)!=0 || ScopedQueuePending!=0 ||
            _scopedConfirmedReadback is not null || _scopedStageReadbacks.Count!=0 || mode=="materials" && _materialsSupplierPublication is not null ||
            burst is not {Running:false,Accepted:[var first],Next:1,Arrival:null,GroupLane:null,ReadbackFailure:null} || burst.Pending.Count!=0 ||
            burst.SupersededOwnRead is not null && !OwnFirstSupplierReadPrefix(burst,mode) ||
            !burst.Preparation.IsCompletedSuccessfully || _scopedEstimateIdentity is not {} identity ||
            !OrdinaryMixedRootLane(burst,identity,mode) || !ScopedCellBurstCurrent(burst,mode,readingOwn:true) ||
            first.Field!="supplier" || first.Command.Adapter is not SqlMaterialSupplierCreateCommand creation || !ReferenceEquals(creation.Intent,first.Command.Intent) ||
            _scopedCellReadbacks.Count!=1 || _scopedCellReadbackEpoch!=burst.Cursor.ProtocolEpoch ||
            !OwnCellReceipt(burst,first) || first.ConfirmedReceipt is not {GeneratedIdentity:{},Changes:[var delta]} ||
            delta.Target.Id!=first.Id || delta.Target.Field!="material_supplier_creation" ||
            _acceptedCellTab is not {Navigated:false} tab || tab.Mode!=mode || !ReferenceEquals(tab.Burst,burst))return null;
        if(mode=="materials")
        {
            if(!creation.IsKnownFirstMaterialRoot || !creation.IsOwnedMaterialCreation ||
                _scopedMaterialsSupplier?.Absent.TryGetValue(first.Id,out var absence)!=true ||
                !creation.MatchesFrozenIndependentFirstMaterial(identity,absence))return null;
        }
        else if(KnownFirstSummarySupplierWitness(burst,first,identity,0) is null)return null;
        return first;
    }

    private (SqlWritePreparedCommand Command,SqlWriteReceipt Receipt,bool HistoryOwnerCurrent)? CaptureSoleKnownFirstSupplierReadback() =>
        _inputReadback is null && _visibleEstimateMode is ("materials" or "summary") &&
        !HasGridEdit(_visibleEstimateMode=="materials"?MaterialsGrid:SummaryGrid) && _scopedCellBurst is {} burst &&
        ExactSoleKnownFirstSupplier(burst,_visibleEstimateMode) is {} first ? (first.Command,first.ConfirmedReceipt!,true):null;

    // Only the canceled actual own lease and its unchanged generated receipt
    // may precede unrelated ordinary prices on this same FIFO. The target
    // proof remains KnownFirstSupplierPriceLane. An escaped editor can re-read A.
    private bool OwnFirstSupplierReadPrefix(ScopedCellBurst burst,string mode) =>
        mode is ("materials" or "summary") && burst.SupersededOwnRead is {Count:1} lease && lease.Mode==mode && InputVisitCurrent(lease) &&
        ReferenceEquals(lease.Burst,burst) && lease.Read.IsCancellationRequested &&
        burst.Accepted.FirstOrDefault() is {Field:"supplier",Command.Adapter:SqlMaterialSupplierCreateCommand creation} first &&
        (mode=="materials"?creation.IsKnownFirstMaterialRoot:creation.IsKnownFirstSummaryRoot) &&
        first.ConfirmedReceipt?.GeneratedIdentity is not null && OwnCellReceipt(burst,first);

    private sealed record SupplierNameOffer(SqlMaterialSupplierAbsence? First, (string Name, string Unit)? GroupKey,
        (SqlProcurementFieldOriginal[] Existing, (SqlMaterialSupplierAbsence Original, long? CatalogId)[] Missing,
            ScopedMaterialsMarkupBasis? Markup, SqlProcurementFieldCommand.SummaryFactWitness[]? Facts)? Mixed,
        (string Name, string Unit)[]? GroupKeys, SqlMaterialSupplierAbsence[]? FirstBatch,
        SqlProcurementFieldOriginal[]? Existing, SqlProcurementFieldOriginal? ExistingComponent);

    private SupplierNameOffer MaterialsSupplierNameOffer(ScopedMaterialsSupplierBasis basis, MaterialsRow[] selection, long[] ids)
    {
        // An explicitly selected ordinary component uses the singleton path,
        // never the root batch or an aggregate's selection.
        var first = selection is [{ IsGroup: false }]
            ? ScopedMaterialsSupplierFirstAssignment(basis, ids) : null;
        var groupKey = ScopedMaterialsReassignmentGroup(basis, selection, ids, firstGroup: true);
        var mixed = CaptureMixedMaterialsSupplier(basis, ids, selection, groupKey);
        // ScopedMaterialsSelection already checked each displayed group against all roots.
        var groupKeys = MultipleMaterialsSupplierGroups(selection, ids)
            ? selection.Select(row => (row.Name, row.Unit)).ToArray() : null;
        var firstBatch = basis.CanCreateSupplierRow && !basis.Locked && basis.Directory is not null &&
            ids.Length > 1 && SqlMaterialSupplierCreateCommand.FitsCreationScope(0, ids.Length) &&
            (groupKeys is not null || groupKey.HasValue || selection.All(row => !row.IsGroup && !row.IsSub)) &&
            ids.All(id => basis.Absent.TryGetValue(id, out var item) &&
                item is { ParentId: null, OrdinaryRootForm: not null })
            ? ids.Select(id => basis.Absent[id]).ToArray() : null;
        var companyFirst = firstBatch?.Any(absence => absence.MaterialCompanyId is not null) == true;
        if (companyFirst && !ScopedMaterialsCompanyFirstBatch(basis, selection, ids)) firstBatch = null;
        // One complete group in «Одинаковые» is invariant when only its supplier changes.
        // Supplier-dependent views still require their own transition.
        var existing = basis.CanReassignByName && !basis.Locked && basis.Directory is not null &&
            (groupKeys is not null || groupKey.HasValue || (_materialsMode is "kp" or "same" or "sup" && selection.All(r => !r.IsGroup && !r.IsSub))) &&
            ids.Length is > 0 and <= SqlMaterialSupplierCreateCommand.MaxMaterialsReassignmentPositions &&
            ids.All(basis.Originals.ContainsKey)
            ? ids.Select(id => basis.Originals[id]).ToArray() : null;
        if (existing is not null && !SqlMaterialSupplierCreateCommand.CanReassign(existing, wideMaterials: true, allowLegal: true, allowWork: true)) existing = null;
        var existingComponent = basis.CanReassignByName && !basis.Locked && basis.Directory is not null &&
            _materialsMode is "kp" or "same" && selection is [{ IsGroup: false, IsSub: true }] &&
            ids.Length == 1 && ids[0] == selection[0].PositionId && basis.Originals.ContainsKey(ids[0]) &&
            ScopedMaterialsIndependentComponent(basis, ids[0]) &&
            SqlMaterialSupplierCreateCommand.CanReassignComponent(basis.Originals[ids[0]])
            ? basis.Originals[ids[0]] : null;
        return new(first, groupKey, mixed, groupKeys, firstBatch, existing, existingComponent);
    }

    // Both the in-cell text editor and the menu must produce the same native operation.
    // Unknown text is resolved by the existing writer in its transaction, not by inserting from the UI.
    private SqlWritePreparedCommand? PrepareSupplierNameOffer(string nonce, ScopedMaterialsSupplierBasis basis,
        MaterialsRow[] selection, long[] ids, SupplierNameOffer offer, string input)
    {
        if (basis.Locked || string.IsNullOrWhiteSpace(input) || basis.Directory is not {} directory) return null;
        input = input.Trim();
        var resolved = SqlSupplierChoice.TryResolveDirectoryName(directory, input, out var choice);
        if (!resolved && directory.Any(s => string.Equals(s.Name.Trim(), input, StringComparison.OrdinalIgnoreCase)))
            throw new SqlWriteDependencyException("Имя поставщика неоднозначно. Проверьте справочник.");
        var operation = Guid.NewGuid();
        var (first, group, mixed, groups, batch, existing, component) = offer;
        SqlMaterialSupplierCreateCommand? command = null;
        if (mixed is {} m)
            command = SqlMaterialSupplierCreateCommand.AssignSummaryMixed(nonce, m.Existing, m.Missing, choice, choice?.Name ?? input,
                operation, _scopedSession, wideMaterials: true, groupKey: group, sameGroups: groups,
                exactFacts: m.Markup is null ? m.Facts : MaterialSupplierFacts(basis, m.Existing));
        else if (first is not null)
        {
            if (first.MaterialCompanyId is not null && !ScopedMaterialsCompanyFirstBatch(basis, selection, ids))
                throw new SqlWriteDependencyException("Изменился исходный владелец закупки.");
            command = first.ParentId.HasValue
                ? choice is null ? SqlMaterialSupplierCreateCommand.CreateComponentByName(nonce, first, input, operation, _scopedSession)
                    : SqlMaterialSupplierCreateCommand.CreateComponent(nonce, first, choice, operation, _scopedSession)
                : choice is null ? SqlMaterialSupplierCreateCommand.CreateByName(nonce, first, input, operation, _scopedSession)
                    : SqlMaterialSupplierCreateCommand.Create(nonce, first, choice, operation, _scopedSession);
        }
        else if (batch is not null)
            command = choice is null ? SqlMaterialSupplierCreateCommand.CreateBatchByName(nonce, batch, input, operation, _scopedSession, group, groups)
                : SqlMaterialSupplierCreateCommand.CreateBatch(nonce, batch, choice, operation, _scopedSession, group, groups);
        else if (!resolved && component is not null)
            command = SqlMaterialSupplierCreateCommand.ReassignComponentByName(nonce, component, input, operation, _scopedSession);
        else if (!resolved && existing is not null)
            command = SqlMaterialSupplierCreateCommand.ReassignByName(nonce, existing, input, operation, _scopedSession,
                group, groups, MaterialSupplierFacts(basis, existing));
        return command is null ? null : SqlWriteExecutor.Prepare(command.Intent, command);
    }

    private long[]? ScopedInlineMaterialSupplierTargets(MaterialsRow row, SqlWriteFeedCursor cursor)
    {
        var ids = row.IsGroup ? row.MemberIds : [row.PositionId];
        var company = _scopedMaterialsSupplier is {} basis && ScopedMaterialsCompanyFirstBatch(basis, [row], ids);
        return ScopedMaterialsSupplierTargets(row, cursor, firstGroup: true, companyBatch: company);
    }

    private async Task AssignScopedMaterialsSupplierAsync()
    {
        var ids = ScopedMaterialsSupplierSelectedIds();
        if (_scopedMaterialsSupplier is not { } basis || _scopedReadNonce is null ||
            ScopedMaterialsSupplierActionSelection(ids) is not { } selection || MaterialsGrid is null)
        {
            SetStatus("Выбор или исходные значения поставщика S-01 недоступны.", true);
            return;
        }
        // Keep the entire raw selection as a separate modal/owner fence. The
        // validated command targets may omit decorative system headings.
        var menuSelection = GridSelectionScope.Rows(MaterialsGrid).OfType<MaterialsRow>().ToArray();
        bool MenuSelectionCurrent() => GridSelectionScope.MatchesRows(MaterialsGrid, menuSelection);
        var offer = MaterialsSupplierNameOffer(basis, selection, ids);
        var (first, groupKey, mixed, groupKeys, firstBatch, existing, existingComponent) = offer;
        var pendingFirst=selection is [var pendingRow] ? PendingFirstMaterialSupplier(pendingRow) : null;
        var ordinaryComponentBatch = ScopedMaterialsOrdinaryComponentBatch(basis, ids, selection);
        // All other admitted multi-component selections still only support clearing.
        if (ScopedMaterialsSupplierClearOnly(basis, ids) && !ordinaryComponentBatch)
        {
            await ClearMaterialsAsync("supplier", "поставщика", ids, _materialsRevision, null);
            return;
        }
        var contextCurrent = CaptureScopedMaterialsSupplierContext();
        var initial = first is null && firstBatch is null && existingComponent is null
            ? ids.Select(id => basis.Originals.GetValueOrDefault(id)?.SupplierName ?? "").Distinct(StringComparer.Ordinal).ToArray()
            : Array.Empty<string>();
        var dialog = new PromptDialog("Поставщик",
            ordinaryComponentBatch ? "Выберите существующего поставщика из справочника (пусто — очистить):" :
            mixed is { } batch ? $"Поставщик для {ids.Length} строк (можно ввести нового). Будет создано закупок: {batch.Missing.Length}." :
            groupKeys is not null && (firstBatch is not null || existing is not null) ? $"Поставщик для {groupKeys.Length} групп ({ids.Length} позиций). Можно ввести новое имя." :
            firstBatch is not null && groupKey.HasValue ? $"Поставщик для всей группы (можно ввести нового). Будет создано закупок: {ids.Length}." :
            existing is not null && groupKey.HasValue ? $"Поставщик для всей группы ({ids.Length} поз.). Можно ввести нового:" :
            first is not null || firstBatch is not null || existing is not null || existingComponent is not null
                ? "Поставщик (можно ввести нового):" :
                $"Существующий поставщик для {ids.Length} строк (пусто — очистить):",
            initial.Length == 1 ? initial[0] : "", affectedRows: ids.Length) { Owner = Window.GetWindow(this) };
        var supplierNames = basis.Directory?.Select(s => s.Name).ToArray() ?? [];
        dialog.EnableSupplierCompletion(supplierNames, initialRows: 32);
        _materialsBusy = true;
        try
        {
            if (dialog.ShowDialog() != true) return;
            _materialsBusy = false;
            if (pendingFirst is {} held)
            {
                var input=dialog.Value.Trim();
                if(input.Length==0)return;
                var row=selection[0];
                bool OwnedSelection()=>contextCurrent() && _visibleEstimateMode=="materials" &&
                    ScopedMaterialsSupplierSelectedIds().SequenceEqual(ids) &&
                    MenuSelectionCurrent();
                void Unsent(string reason)
                {
                    if(ReferenceEquals(held.Burst.Document,_estimate) && held.Burst.Nonce==_scopedReadNonce)
                    {
                        _cellRecovery.RecordFailure(_cellRecovery.Begin(ids,"supplier",input,row.Name),false,reason);
                        ScheduleCellRecoveryReport();
                    }
                    SetStatus(reason,true);
                }
                if (!OwnedSelection() || ScopedMaterialsSupplierActionSelection(ids) is not [var currentRow] ||
                    !ReferenceEquals(currentRow,row) || PendingFirstMaterialSupplier(row) is not {} candidate ||
                    !ReferenceEquals(held.Burst,candidate.Burst) || held.Absence!=candidate.Absence)
                { Unsent("Выбор или запись изменились; поставщик не отправлен."); return; }
                if (!SqlSupplierChoice.TryResolveDirectoryName(basis.Directory,input,out var known) || known is null)
                { Unsent("До сверки доступен только однозначный существующий поставщик."); return; }
                var burst=candidate.Burst;
                var command=SqlMaterialSupplierCreateCommand.Create(burst.Nonce,candidate.Absence,known,Guid.NewGuid(),_scopedSession);
                var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
                if(!candidate.Prior.CanPrecedeFirstMaterialSupplier(prepared,candidate.Absence) ||
                    !ScopedQueueIntentCurrent(prepared,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) || !OwnedSelection())
                { Unsent("Исходный состав закупки изменился; поставщик не отправлен."); return; }
                var paint=new MaterialPaintOwner(_materialsFeedVisit,_contractId,_scopedReadNonce,_materialsData);
                if(!EnqueueScopedBurstInput(burst,row.PositionId,"supplier",known.Name,row.Name,prepared,()=>
                {
                    if(!OwnedSelection() || !paint.Current(this))return null;
                    var settle=PaintMaterialsCell(row,known.Name,MaterialDisplayCell.Supplier,paint);
                    return settle is null?null:outcome=>settle(outcome==PendingCellOutcome.Uncertain?PendingCellOutcome.Rejected:outcome);
                },burst.FinishCostRow))Unsent("Поставщик не отправлен; дождитесь сверки.");
                return;
            }
            if (!contextCurrent() || !MenuSelectionCurrent() || !ScopedMaterialsSupplierSelectedIds().SequenceEqual(ids) ||
                ScopedMaterialsSupplierActionSelection(ids) is not { } current ||
                !current.SequenceEqual(selection, ReferenceEqualityComparer.Instance))
                throw new SqlWriteDependencyException("Выбор или данные изменились. Повторите действие.");
            bool GroupsCurrent()
            {
                if (groupKeys is null) return true;
                var companyGroup = ScopedMaterialsCompanyFirstBatch(basis, selection, ids);
                if (!MultipleMaterialsSupplierGroups(selection, ids) || !ScopedMaterialsSupplierSelectedIds().SequenceEqual(ids) ||
                    !selection.Select(row => (row.Name, row.Unit)).SequenceEqual(groupKeys)) return false;
                var groupMembership = ScopedMaterialsSupplierGroupMembership(selection);
                return selection.All(row => ScopedMaterialsSupplierTargets(row, basis.Cursor, firstGroup: true,
                    groupMembership: groupMembership, companyBatch: companyGroup) is not null);
            }
            if (ordinaryComponentBatch)
            {
                if (!ScopedMaterialsOrdinaryComponentBatch(basis, ids, current))
                    throw new SqlWriteDependencyException("Изменился исходный состав комплектующих. Повторите действие.");
                if (string.IsNullOrWhiteSpace(dialog.Value))
                {
                    await ClearMaterialsAsync("supplier", "поставщика", ids, _materialsRevision, null, MenuSelectionCurrent);
                    return;
                }
                if (_scopedReadNonce is not { } nonce ||
                    !SqlSupplierChoice.TryResolveDirectoryName(basis.Directory, dialog.Value, out var known) || known is null)
                    throw new SqlWriteDependencyException("Выберите однозначного существующего поставщика из справочника.");
                var command = SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,
                    ids.Select(id => basis.Originals[id]), Guid.NewGuid(), _scopedSession,
                    known, Guid.NewGuid(), [], ordinaryComponentBatch: true);
                await SubmitMaterialsMenuEditAsync(SqlWriteExecutor.Prepare(command.Intent, command), ids,
                    "Поставщик материалов", "supplier", known.Name,
                    ownerBeforeAdmission: () => contextCurrent() && MenuSelectionCurrent() &&
                        ScopedMaterialsOrdinaryComponentBatch(basis, ids, selection));
                return;
            }
            if ((firstBatch is not null || first?.MaterialCompanyId is > 0) && string.IsNullOrWhiteSpace(dialog.Value)) return;
            if (mixed is not null && string.IsNullOrWhiteSpace(dialog.Value)) return;
            if (_scopedReadNonce is not {} writeNonce)
                throw new SqlWriteDependencyException("Изменился режим записи. Повторите действие.");
            if (PrepareSupplierNameOffer(writeNonce, basis, selection, ids, offer, dialog.Value) is {} preparedName)
            {
                var owner = _scopedCursor;
                bool OwnerCurrent() => contextCurrent() && _visibleEstimateMode=="materials" && MenuSelectionCurrent() &&
                    GroupsCurrent() && (!groupKey.HasValue ||
                        ScopedMaterialsReassignmentGroup(basis, selection, ids, firstGroup: firstBatch is not null || mixed is not null) == groupKey) &&
                    (mixed is not {} m || _materialsRevision==_serverRevision && ReferenceEquals(owner,_scopedCursor) &&
                        ReferenceEquals(basis.Cursor,_scopedMaterialsCursor) && (m.Markup is null ?
                            ScopedMaterialsCompanyFirstBatch(basis,selection,ids) : ReferenceEquals(m.Markup,_scopedMaterialsMarkup)));
                if (first is not null && selection is [var firstRow] &&
                    SqlSupplierChoice.TryResolveDirectoryName(basis.Directory,dialog.Value,out var knownChoice) && knownChoice is not null &&
                    TryStartKnownFirstMaterialsSupplier(preparedName,firstRow,basis,first,knownChoice,OwnerCurrent)) return;
                await SubmitMaterialsMenuEditAsync(preparedName, ids, "Поставщик материалов", "supplier", dialog.Value.Trim(), OwnerCurrent);
            }
            else await SubmitScopedMaterialsSelectionAsync("supplier", ids, dialog.Value, current, "Поставщик материалов",
                ownerBeforeAdmission: () => contextCurrent() && MenuSelectionCurrent());
        }
        catch (Exception ex) { SetStatus("Поставщик не сохранён: " + ex.Message, true); }
        finally
        {
            _materialsBusy = false;
            UpdateUndoButtons();
        }
    }
}
