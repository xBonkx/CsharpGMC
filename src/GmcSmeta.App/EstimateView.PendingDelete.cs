using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Do not publish this snapshot to _estimate, revision caches, Undo or export.
    // The existing pending-write/readback fence owns the lifetime of the preview.
    private EstimateDocument? _deletePreview;
    private EstimateRowViewIndex? _deletePreviewIndex;

    private void ShowDeletePreview(EstimateDocument snapshot, IReadOnlyCollection<long> positionIds)
    {
        // Stage allocation and dependent money have their own authoritative projections.
        // Leave those paths unchanged until parity has been verified.
        if (_inlineStagesOn || _doc.IsStage || snapshot.MoneyFromStages ||
            _visibleEstimateMode != "estimate" || HasNestedCacheActivity) return;
        var preview = EstimateDeletePreview.TryCreate(snapshot, positionIds);
        if (preview is null) return;
        var original = RowViewIndex.BySortKey;
        var rows = preview.Rows.Select(row =>
        {
            var existing = original[row.SortKey];
            if (existing.Source == row) return existing;
            return new EditableEstimateRow(row) { IsCollapsed = existing.IsCollapsed };
        }).ToList();
        _deletePreviewIndex = new EstimateRowViewIndex(rows);
        _deletePreview = preview;
        ApplyFilter();
        PublishEstimateMoney(preview);
    }

    private void RestoreRejectedDelete(EstimateDocument snapshot, IReadOnlyList<EditableEstimateRow> selection)
    {
        if (_deletePreview is null) return;
        _deletePreview = null;
        _deletePreviewIndex = null;
        ApplyFilter(deleteReadback: true);
        PublishEstimateMoney(snapshot);
        // Keep the original selection on a definite refusal, unless the page has been closed.
        if (_detached || !EstimateGrid.IsVisible) return;
        foreach (var row in selection.Take(32))
            if (EstimateGrid.Items.Contains(row) && !EstimateGrid.SelectedItems.Contains(row))
                EstimateGrid.SelectedItems.Add(row);
    }
}
