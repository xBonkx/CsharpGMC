using System.Windows;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Do not publish this snapshot to _estimate, revision caches, Undo or export.
    // The existing pending-write/readback fence owns the lifetime of the preview.
    private EstimateDocument? _deletePreview;
    private EstimateRowViewIndex? _deletePreviewIndex;
    private bool _deleteMoneyPending;

    private void ShowDeletePreview(EstimateDocument snapshot, IReadOnlyCollection<long> positionIds)
    {
        if (_visibleEstimateMode != "estimate" || HasNestedCacheActivity) return;
        PublishDeletePreview(snapshot, positionIds);
    }

    private bool PublishDeletePreview(EstimateDocument snapshot, IReadOnlyCollection<long> positionIds)
    {
        // Stage documents can have dependent server amounts. Hide the exact rows
        // immediately, but do not guess those amounts or substitute zeroes.
        var priced = _doc.IsStage ? null : EstimateDeletePreview.TryCreate(snapshot, positionIds);
        var preview = priced ?? EstimateDeletePreview.TryHideRows(snapshot, positionIds);
        if (preview is null) return false;
        return PublishPreparedDeletePreview(preview, priced is null);
    }

    private bool PublishPreparedDeletePreview(EstimateDocument preview, bool moneyPending, Func<bool>? owner = null)
    {
        var original = RowViewIndex.BySortKey;
        var rows = preview.Rows.Select(row =>
        {
            var existing = original[row.SortKey];
            var amountPending = moneyPending && row.IsSystem;
            if (_deletePreviewIndex?.BySortKey.GetValueOrDefault(row.SortKey) is { } previous &&
                previous.Source == row && previous.IsAmountPending == amountPending) return previous;
            if (existing.Source == row && !amountPending) return existing;
            return new EditableEstimateRow(row)
                { IsCollapsed = existing.IsCollapsed, IsAmountPending = amountPending };
        }).ToList();
        _deletePreviewIndex = new EstimateRowViewIndex(rows);
        _deletePreview = preview;
        _deleteMoneyPending = moneyPending;
        var published = ApplyFilter();
        if (owner is not null && (!published || !ReferenceEquals(preview,_deletePreview) || !owner())) return false;
        if (moneyPending)
        {
            // These are display controls only. All header writes remain fenced
            // by the pending mutation and the confirmed document revision.
            MaterialsText.Text = TotalText.Text = VatText.Text = "…";
            SmrEdit.Text = TransportEdit.Text = PnrEdit.Text = "…";
            TotalCaption.Text = "ИТОГО · СВЕРКА";
            DiscountTotalText.Visibility = SourceCheckChip.Visibility = Visibility.Collapsed;
            TotalsSummary.Text = "Позиции скрыты. Итоги уточняются в SQL Server…";
        }
        else
        {
            PublishEstimateMoney(preview);
            TotalCaption.Text += " (предварительно)";
            TotalsSummary.Text += " · Сверка с SQL Server…";
        }
        if (_inlineStagesOn)
        {
            // Retain the last confirmed allocation/filter for surviving rows,
            // but visibly label dependent stage amounts and disable their cards.
            InlineStagesCards.IsEnabled = false;
            InlineStagesSummary.Text = "Распределение до удаления · ожидается сверка с SQL Server…";
            RefreshInlineStagesSelectionButtons();
        }
        return true;
    }

    private (int Expected, int Remaining)? ConfirmDeleteReadback(EstimateDocument before,
        IReadOnlyCollection<long> positionIds)
    {
        if (_estimate is not { } current || ReferenceEquals(before, current) ||
            HasUnsettledCacheWrites || _serverConflict || string.IsNullOrWhiteSpace(_publishedEstimateRevision) ||
            _publishedEstimateRevision != _serverRevision) return null;
        return EstimateDeletePreview.CompareReadback(before, current, positionIds);
    }

    private void RestoreRejectedDelete(EstimateDocument snapshot, IReadOnlyList<EditableEstimateRow>? selection,
        Func<bool>? owner = null)
    {
        if (_deletePreview is null) return;
        _deletePreview = null;
        _deletePreviewIndex = null;
        _deleteMoneyPending = false;
        ApplyFilter(deleteReadback: true);
        bool SameView()=>ReferenceEquals(snapshot,_estimate) && _deletePreview is null && owner?.Invoke()!=false;
        if (!SameView()) return; // collection notifications may have replaced this projection
        PublishEstimateMoney(snapshot);
        if (_inlineStagesOn && _inlineStagesData is { } data && data.Revision == _serverRevision)
            DrawInlineStageCards();
        // A caller can retain a newer user selection instead of restoring the
        // one that started the command. Do not truncate a large original set.
        bool Current()=>!_detached && EstimateGrid.IsVisible && SameView();
        if (selection is null || !Current()) return;
        EstimateGrid.SelectedItems.Clear();
        GridSelectionScope.RestoreResolvedRows(EstimateGrid,selection,null,null,null,Current);
    }
}
