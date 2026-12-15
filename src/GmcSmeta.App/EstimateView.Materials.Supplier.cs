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
        IReadOnlyList<SqlSupplierChoice>? Directory);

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
        if (ids.Length is < 1 or > SqlFeedSnapshot.MaxLargeRows ||
            !SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, SqlPositionFeedFields.Supplier, token)) return null;
        try
        {
            var budget = new SqlFeedProjectionBudget();
            var originals = new Dictionary<long, SqlProcurementFieldOriginal>();
            foreach (var batch in ids.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
                foreach (var original in SqlProcurementFeedProjection.CaptureEligibleOwned(
                    conn, tx, contract, batch, token, budget, SqlPositionFeedFields.Supplier, materialSupplier: true))
                {
                    if (original.ProtocolEpoch != cursor.ProtocolEpoch || original.ContractId != contract ||
                        !originals.TryAdd(original.PositionId, original))
                        throw new SqlWriteDependencyException("Изменился исходный состав поставщиков.");
                }
            return originals.Count == 0 ? null : new(cursor, originals,
                SqlSupplierChoice.ReadDirectory(conn, tx, cursor.ProtocolEpoch, token));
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

        // A same-name/unit group is invariant under supplier assignment.
        // Supplier-dependent or system headers require a different proof of
        // pre/post membership; never write just their visible subset.
        if (_materialsMode != "same" || row.MemberIds.Length is < 2 or > SqlPurchasePriceWriteCommand.MaxPositions ||
            !row.MemberIds.All(id => Eligible(id) && _materialsById[id].ParentId is null)) return null;
        var key = MaterialsMerge.IdentityKey(row.Name, row.Unit);
        var ids = row.MemberIds.Order().ToArray();
        if (!_materialsTop.Where(p => MaterialsMerge.IdentityKey(p.Name, p.Unit) == key)
            .Select(p => p.Id).Order().SequenceEqual(ids)) return null;
        var suppliers = ids.Select(id => _materialsById[id].Supplier).Distinct(StringComparer.Ordinal).ToArray();
        return string.Equals(row.Supplier, suppliers.Length == 1 ? suppliers[0] : "разные", StringComparison.Ordinal)
            ? ids : null;
    }

    private SqlWritePreparedCommand PrepareScopedMaterialSupplier(string nonce, long[] ids, string input,
        IEnumerable<(string Name, string Unit)> groups)
    {
        if (_scopedMaterialsSupplier is not { } basis || !ReferenceEquals(basis.Cursor, _scopedMaterialsCursor))
            throw new SqlWriteDependencyException("Недоступны исходные значения поставщика.");
        if (!SqlSupplierChoice.TryResolveDirectoryName(basis.Directory, input, out var choice))
            throw new InvalidOperationException("Поставщик отсутствует или имя неоднозначно. Обновите справочник.");
        var command = SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,
            ids.Select(id => basis.Originals[id]), Guid.NewGuid(), _scopedSession, choice, Guid.NewGuid(), groups);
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

    private async Task AssignScopedMaterialsSupplierAsync()
    {
        var ids = MaterialsSelectedIds().Order().ToArray();
        if (_scopedMaterialsSupplier is not { } basis || _scopedReadNonce is null ||
            ScopedMaterialsSelection("supplier", ids) is not { } selection || MaterialsGrid is null)
        {
            SetStatus("Выбор или исходные значения поставщика S-01 недоступны.", true);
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
            if (!contextCurrent() || !MaterialsSelectedIds().Order().SequenceEqual(ids) ||
                ScopedMaterialsSelection("supplier", ids) is not { } current ||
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
