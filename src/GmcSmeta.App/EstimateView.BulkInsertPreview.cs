using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Display-only batch, distinct from editable single-row drafts. The SQL
    // receipt/readback, not a local ID or name match, owns its lifetime.
    private sealed record BulkInsertPreview(int SystemId, int? AfterRootId,
        IReadOnlyList<EditableEstimateRow> Rows);
    private BulkInsertPreview? _bulkInsertPreview;

    internal static List<EditableEstimateRow>? BuildBulkInsertRows(
        EditableEstimateRow section, IReadOnlyList<CopiedRow> rows, ref int nextId)
    {
        if (!section.IsSystem || section.Source.SystemId <= 0 ||
            SqlServerDatabase.ValidateCopiedRows(rows) is not null)
            return null;
        var drafts = new List<EditableEstimateRow>();
        var id = nextId;
        foreach (var row in rows)
        {
            var rootId = checked(id--);
            drafts.Add(new EditableEstimateRow(new EstimateRow(
                RowKind.Position, section.Level + 1, section.SortKey, rootId,
                false, "", row.Name, row.Unit, row.Qty, row.Price, 0m,
                row.PurchasePrice, false, row.Note)
            {
                SystemId = section.Source.SystemId,
                ParentSystemId = section.Source.ParentSystemId,
                Formulas = row.Formulas,
                WorkPrice = row.WorkPrice
            }) { IsPendingInsert = true, IsAmountPending = true, DisplayNum = "…" });
            foreach (var child in row.Children ?? Array.Empty<CopiedChild>())
                drafts.Add(new EditableEstimateRow(new EstimateRow(
                    RowKind.Position, section.Level + 2, section.SortKey, checked(id--),
                    true, "", child.Name, child.Unit, child.Qty, 0m, 0m, null, false, child.Note)
                {
                    SystemId = section.Source.SystemId,
                    ParentSystemId = section.Source.ParentSystemId,
                    ParentPositionId = rootId
                }) { IsPendingInsert = true, IsAmountPending = true, DisplayNum = "…" });
        }
        nextId = id;
        return drafts;
    }

    private void TryPublishBulkInsertPreview(int systemId, long? afterId, IReadOnlyList<CopiedRow> rows)
    {
        // Start with the unfiltered ordinary grid. Stage/group/fold money and
        // nested editors require their own preview policy; retain safe SQL fallback.
        if (_bulkInsertPreview is not null || _pendingEstimateInserts.Count != 0 ||
            _visibleEstimateMode != "estimate" || _inlineStagesOn || _doc.IsStage ||
            HasNestedCacheActivity || !CanShowPendingInsert || _ordinaryComponentsCollapsed ||
            !IsDragPilot() || Volatile.Read(ref _pendingWrites) != 1)
            return;
        var section = RowViewIndex.FindSection(systemId);
        if (section is null || section.IsCollapsed ||
            EstimateGrid.ItemsSource is not IEnumerable<EditableEstimateRow> visible)
            return;
        var rootId = afterId is long anchor ? checked((int)anchor) : (int?)null;
        if (PendingInsertIndex(visible, systemId, rootId) < 0 ||
            !visible.Any(row => ReferenceEquals(row, section)))
            return;
        var drafts = BuildBulkInsertRows(section, rows, ref _nextPendingInsertId);
        if (drafts is null) return;
        _bulkInsertPreview = new BulkInsertPreview(systemId, rootId, drafts);
        ApplyFilter();
        // New rows and section totals are provisional. Do not invent a
        // financial calculation for formulas, SMR, discounts or stages.
        MaterialsText.Text = TotalText.Text = VatText.Text = "…";
        SmrEdit.Text = TransportEdit.Text = PnrEdit.Text = "…";
        TotalCaption.Text = "ИТОГО · СВЕРКА";
        DiscountTotalText.Visibility = SourceCheckChip.Visibility = System.Windows.Visibility.Collapsed;
        TotalsSummary.Text = "Новые позиции показаны. Итоги уточняются в SQL Server…";
        UpdateUndoButtons();
    }

    private void IncludeBulkInsertPreview(List<EditableEstimateRow> visible)
    {
        if (_bulkInsertPreview is not { } batch) return;
        if (CanShowPendingInsert && !_inlineStagesOn && !_ordinaryComponentsCollapsed &&
            !_collapsedSectionIds.Contains(batch.SystemId) &&
            visible.Any(row => row.IsSystem && row.Source.SystemId == batch.SystemId))
        {
            var at = PendingInsertIndex(visible, batch.SystemId, batch.AfterRootId);
            // A single list insertion; ApplyFilter publishes at most one Reset on
            // the original observable collection, not 5000 individual Add events.
            if (at >= 0) visible.InsertRange(at, batch.Rows);
        }
        // Even when the user filters away the draft rows, the affected
        // confirmed section totals are still awaiting readback.
        for (var i = 0; i < visible.Count; i++)
        {
            var row = visible[i];
            if (row.IsSystem)
                visible[i] = new EditableEstimateRow(row.Source)
                {
                    IsCollapsed = _collapsedSectionIds.Contains(row.Source.SystemId), IsAmountPending = true,
                    DisplayNum = row.DisplayNum, DisplayIndentLevel = row.DisplayIndentLevel
                };
        }
    }

    private void RestoreRejectedBulkInsert()
    {
        if (_bulkInsertPreview is not { } batch) return;
        _bulkInsertPreview = null;
        try
        {
            ApplyFilter(bulkReadback: true);
            if (_estimate is { } snapshot) PublishEstimateMoney(snapshot);
        }
        catch (Exception ex)
        {
            // A failed local repaint must not suppress the original write
            // refusal or skip the authoritative reload scheduled by the caller.
            _bulkInsertPreview = batch;
            System.Diagnostics.Trace.TraceError("Bulk insert rollback repaint: " + ex.Message);
        }
    }
}
