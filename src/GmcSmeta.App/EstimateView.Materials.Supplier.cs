using System.Windows;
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
        IReadOnlyList<SqlSupplierChoice>? Directory, ScopedMaterialsInvoiceFactBasis? InvoiceFact);

    private static ScopedMaterialsSupplierBasis? ReadScopedMaterialsSuppliers(
        SqlConnection conn, SqlTransaction tx, int contract, CostMaterialsData data,
        SqlWriteFeedCursor cursor, IReadOnlySet<string> enabledKinds, CancellationToken token)
    {
        if (data.Locked || !enabledKinds.Contains(SqlProcurementFieldCommand.FixtureKind)) return null;
        var eligible = data.Positions.Where(p => p.NativeProcurementId is > 0 && !p.Work && !p.IsAreaSummary);
        var ids = eligible.Select(p => p.Id).Take(SqlFeedSnapshot.MaxLargeRows + 1).ToArray();
        // Keep the existing root route usable if the component-inclusive
        // projection exceeds its budget. An omitted component is never writable.
        if (ids.Length > SqlFeedSnapshot.MaxLargeRows)
            ids = eligible.Where(p => p.ParentId is null).Select(p => p.Id).Take(SqlFeedSnapshot.MaxLargeRows + 1).ToArray();
        const SqlPositionFeedFields fields = SqlPositionFeedFields.Supplier | SqlPositionFeedFields.FactCost;
        if (ids.Length is < 1 or > SqlFeedSnapshot.MaxLargeRows ||
            !SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, fields, token)) return null;
        try
        {
            var budget = new SqlFeedProjectionBudget();
            var originals = new Dictionary<long, SqlProcurementFieldOriginal>();
            var invoiceFacts = new Dictionary<long, SqlProcurementFieldOriginal>();
            (Dictionary<long, SqlScopedNumericCell> Sales, SqlFeedProjectionBudget Budget)? markup =
                !cursor.IsPartial && enabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
                eligible.Any(row => row.ParentId is null && row.Fact is decimal fact && fact != 0m)
                    ? (new(), new()) : null;
            foreach (var batch in ids.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
                foreach (var original in SqlProcurementFeedProjection.CaptureEligibleOwned(
                    conn, tx, contract, batch, token, budget, fields, materialSupplier: true, materialMarkup: markup))
                {
                    if (original.ProtocolEpoch != cursor.ProtocolEpoch || original.ContractId != contract)
                        throw new SqlWriteDependencyException("Изменился исходный состав закупок.");
                    if (original.Field == SqlProcurementField.Supplier)
                    {
                        if (!originals.TryAdd(original.PositionId, original))
                            throw new SqlWriteDependencyException("Изменился исходный состав поставщиков.");
                    }
                    else if (!SqlProcurementFieldCommand.IsMaterialInvoiceFactOriginal(original) ||
                        !invoiceFacts.TryAdd(original.PositionId, original))
                        throw new SqlWriteDependencyException("Изменился исходный состав факта по счёту.");
                }
            return originals.Count == 0 ? null : new(cursor, originals,
                SqlSupplierChoice.ReadDirectory(conn, tx, cursor.ProtocolEpoch, token),
                invoiceFacts.Count == 0 ? null : new(cursor, invoiceFacts) { MarkupSales = markup?.Sales });
        }
        catch (SqlWriteDependencyException) { return null; }
    }

    private long[]? ScopedMaterialsSupplierTargets(MaterialsRow row, SqlWriteFeedCursor cursor)
    {
        if (_scopedMaterialsSupplier is not { } basis || !ReferenceEquals(basis.Cursor, cursor))
            return null;

        bool Eligible(long id) =>
            _materialsById.TryGetValue(id, out var source) &&
            (source.ParentId is null || _materialsById.TryGetValue(source.ParentId.Value, out var root) &&
                root.ParentId is null && root.SystemId == source.SystemId) &&
            !source.Work && !source.IsAreaSummary && basis.Originals.TryGetValue(id, out var original) &&
            original.ContractId == _contractId && original.ProtocolEpoch == cursor.ProtocolEpoch &&
            original.PositionId == id && original.ProcurementId == source.NativeProcurementId &&
            original.Identity.SystemId == source.SystemId &&
            original.Identity.ParentId is null && original.NativeParentId == source.ParentId && original.LegalOutOfKp != true &&
            string.Equals(original.Identity.Name.Value as string ?? "", source.Name, StringComparison.Ordinal) &&
            string.Equals(original.Identity.Unit.Value as string ?? "", source.Unit, StringComparison.Ordinal) &&
            string.Equals(original.SupplierName ?? "", source.Supplier, StringComparison.Ordinal);

        if (!row.IsGroup)
            return Eligible(row.PositionId) && Equals(row.Source, _materialsById[row.PositionId]) &&
                row.IsSub == (_materialsById[row.PositionId].ParentId is not null) &&
                string.Equals(row.Supplier, _materialsById[row.PositionId].Supplier, StringComparison.Ordinal)
                ? new[] { row.PositionId } : null;

        // A supplier-keyed merged row may move, but its entire shown group
        // must agree with the unfiltered snapshot. Supplier/system headers
        // remain non-editable; they never become implicit write targets.
        var dependent = _materialsMode == "sup_same";
        if (_materialsMode != "same" && !dependent || row.IsSystemHeader ||
            row.MemberIds.Length is < 2 or > SqlPurchasePriceWriteCommand.MaxPositions ||
            !row.MemberIds.All(id => Eligible(id) && _materialsById[id].ParentId is null)) return null;
        var key = MaterialsMerge.IdentityKey(row.Name, row.Unit);
        var ids = row.MemberIds.Order().ToArray();
        if (!_materialsTop.Where(p => MaterialsMerge.IdentityKey(p.Name, p.Unit) == key &&
                (!dependent || string.Equals(p.Supplier, row.Supplier, StringComparison.Ordinal)))
            .Select(p => p.Id).Order().SequenceEqual(ids)) return null;
        var suppliers = ids.Select(id => _materialsById[id].Supplier).Distinct(StringComparer.Ordinal).ToArray();
        return string.Equals(row.Supplier, suppliers.Length == 1 ? suppliers[0] : "разные", StringComparison.Ordinal)
            ? ids : null;
    }

    private SqlWritePreparedCommand PrepareScopedMaterialSupplier(string nonce, long[] ids, string input,
        IReadOnlyList<MaterialsRow> groups)
    {
        if (_scopedMaterialsSupplier is not { } basis || !ReferenceEquals(basis.Cursor, _scopedMaterialsCursor))
            throw new SqlWriteDependencyException("Недоступны исходные значения поставщика.");
        if (!SqlSupplierChoice.TryResolveDirectoryName(basis.Directory, input, out var choice))
            throw new InvalidOperationException("Поставщик отсутствует или имя неоднозначно. Обновите справочник.");
        SqlCostGroupOriginal.SupplierTransition? transition = null;
        var explicitRoot = _materialsMode == "sup_same" && groups.Count == 0 && ids.Length > 0 &&
            ids.All(id => basis.Originals[id] is { NativeParentId: null, LegalOwner: null })
                ? _materialsById[ids[0]] : null;
        if (explicitRoot is { } first)
        {
            var explicitKey = MaterialsMerge.IdentityKey(first.Name, first.Unit);
            // Expanded rows can select a subset of one source group. A
            // different key or supplier is not the same two-group transition.
            if (ids.Any(id => MaterialsMerge.IdentityKey(_materialsById[id].Name, _materialsById[id].Unit) != explicitKey ||
                !string.Equals(_materialsById[id].Supplier, first.Supplier, StringComparison.Ordinal)))
                explicitRoot = null;
        }
        if (_materialsMode == "sup_same" && (groups.Count != 0 || explicitRoot is not null))
        {
            if (_materialsSupplierPublication is not null)
                throw new SqlWriteDependencyException("Дождитесь сверки предыдущей смены группы.");
            // A merged selection still requires the entire group. Explicit
            // roots from one source group may move without moving its peers.
            if (explicitRoot is null && (groups.Count != 1 ||
                ScopedMaterialsSupplierTargets(groups[0], basis.Cursor) is not { } selected ||
                !selected.SequenceEqual(ids)))
                throw new SqlWriteDependencyException("Требуется одна полная группа поставщика.");
            var source = explicitRoot?.Supplier ?? groups[0].Supplier;
            if (source.Length != 0 && (!SqlSupplierChoice.TryResolveDirectoryName(basis.Directory, source, out var from) ||
                from is null || !string.Equals(from.Name, source, StringComparison.Ordinal) ||
                ids.Any(id => !Equals(basis.Originals[id].Value.Value, from.Id))))
                throw new SqlWriteDependencyException("Не подтверждён исходный поставщик группы.");
            var key = explicitRoot is null ? MaterialsMerge.IdentityKey(groups[0].Name, groups[0].Unit) :
                MaterialsMerge.IdentityKey(explicitRoot.Name, explicitRoot.Unit);
            var target = choice?.Name ?? "";
            var peers = _materialsTop.Where(p => MaterialsMerge.IdentityKey(p.Name, p.Unit) == key &&
                (string.Equals(p.Supplier, source, StringComparison.Ordinal) ||
                 string.Equals(p.Supplier, target, StringComparison.Ordinal)))
                .Take(SqlPurchasePriceWriteCommand.MaxPositions + 1).Select(p =>
                {
                    if (p.NativeProcurementId is not > 0 || p.Work || p.IsAreaSummary || p.ParentId is not null ||
                        !basis.Originals.TryGetValue(p.Id, out var original) || original.ProcurementId != p.NativeProcurementId ||
                        original.Identity.SystemId != p.SystemId || original.Identity.Name.Value is not string name ||
                        original.Identity.Unit.Value is not string unit || name != p.Name || unit != p.Unit ||
                        !string.Equals(original.SupplierName ?? "", p.Supplier, StringComparison.Ordinal))
                        throw new SqlWriteDependencyException("Не подтверждены точные исходные строки обеих групп.");
                    return original;
                }).ToArray();
            transition = SqlCostGroupOriginal.SupplierTransition.Create(peers, ids.ToHashSet(), source, choice,
                allowPartialSource: explicitRoot is not null);
        }
        IEnumerable<(string Name, string Unit)> keys = transition is null ? groups.Select(group => (group.Name, group.Unit)) : [];
        var command = SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,
            ids.Select(id => basis.Originals[id]), Guid.NewGuid(), _scopedSession, choice, Guid.NewGuid(), keys, transition);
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

    private MaterialsRow[]? ScopedMaterialsSupplierActionSelection(long[] ids)
    {
        if (ScopedMaterialsSelection("supplier", ids) is not { } rows) return null;
        // Keep batches containing components on the existing column clear.
        // Supplier-dependent merged groups need one exact transition proof.
        if (rows.Length != 1 && (rows.Any(row => row.IsSub) ||
            _materialsMode == "sup_same" && rows.Any(row => row.IsGroup)))
            return null;
        return rows;
    }

    private static bool ScopedMaterialsSupplierClearOnly(ScopedMaterialsSupplierBasis basis, long[] ids) =>
        ids.Length == 1 && basis.Originals[ids[0]] is { NativeParentId: not null, LegalOwner: not null };

    private async Task AssignScopedMaterialsSupplierAsync()
    {
        var ids = ScopedMaterialsSupplierSelectedIds();
        if (_scopedMaterialsSupplier is not { } basis || _scopedReadNonce is null ||
            ScopedMaterialsSupplierActionSelection(ids) is not { } selection || MaterialsGrid is null)
        {
            SetStatus("Выбор или исходные значения поставщика S-01 недоступны.", true);
            return;
        }
        // An admitted legal component only supports clearing. Use the
        // existing default-No confirmation, not an assignment prompt.
        if (ScopedMaterialsSupplierClearOnly(basis, ids))
        {
            await ClearMaterialsAsync("supplier", "поставщика", ids, _materialsRevision, null);
            return;
        }
        var contextCurrent = CaptureScopedMaterialsSupplierContext();
        var initial = ids.Select(id => basis.Originals[id].SupplierName ?? "").Distinct(StringComparer.Ordinal).ToArray();
        var dialog = new PromptDialog("Поставщик",
            $"Существующий поставщик для {ids.Length} строк (пусто — очистить):",
            initial.Length == 1 ? initial[0] : "") { Owner = Window.GetWindow(this) };
        dialog.EnableSupplierCompletion(basis.Directory?.Select(s => s.Name) ?? Enumerable.Empty<string>());
        _materialsBusy = true;
        try
        {
            if (dialog.ShowDialog() != true) return;
            _materialsBusy = false;
            if (!contextCurrent() || !ScopedMaterialsSupplierSelectedIds().SequenceEqual(ids) ||
                ScopedMaterialsSupplierActionSelection(ids) is not { } current ||
                !current.SequenceEqual(selection, ReferenceEqualityComparer.Instance))
                throw new SqlWriteDependencyException("Выбор или данные изменились. Повторите действие.");
            await SubmitScopedMaterialsSelectionAsync("supplier", ids, dialog.Value, current, "Поставщик материалов");
        }
        catch (Exception ex) { SetStatus("Поставщик не сохранён: " + ex.Message, true); }
        finally
        {
            _materialsBusy = false;
            UpdateUndoButtons();
        }
    }
}
