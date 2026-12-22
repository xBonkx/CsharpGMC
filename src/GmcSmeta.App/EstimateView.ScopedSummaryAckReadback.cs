using System.ComponentModel;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // WPF's row transaction can outlive CellEditEnding. Remember only the row
    // whose exact positions were submitted; an idle retry must not commit a
    // row belonging to a later editor, visit, or selected document.
    private Action? CaptureScopedSummaryAckIdleRow(EstimateDocument document,
        SqlWriteFeedCursor cursor, IReadOnlyList<long>? positions)
    {
        if (_visibleEstimateMode != "summary" || positions is not { Count: > 0 } ||
            SummaryGrid is not { IsLoaded: true, IsVisible: true } grid ||
            grid.Items is not IEditableCollectionView
                { IsEditingItem: true, IsAddingNew: false, CurrentEditItem: SummaryRow row } ||
            !positions.SequenceEqual(row.MemberIds) ||
            _scopedSummaryCursor is not { IsPartial: false } summary ||
            _costSummaryData is not { } data)
            return null;

        var visit = _summaryFeedVisit;
        var load = _summaryLoadVersion;
        var session = _scopedSession;
        var nonce = _scopedReadNonce;
        var connection = _sqlConnectionString;
        return CaptureCostGridIdleRow(grid, row, () => !_detached && IsLoaded && _visibleEstimateMode == "summary" &&
            grid.IsLoaded && grid.IsVisible && ReferenceEquals(grid, SummaryGrid) &&
            session == _scopedSession && nonce == _scopedReadNonce && connection == _sqlConnectionString &&
            visit == _summaryFeedVisit && load == _summaryLoadVersion &&
            ReferenceEquals(document, _estimate) && ReferenceEquals(cursor, _scopedCursor) &&
            ReferenceEquals(summary, _scopedSummaryCursor) && ReferenceEquals(data, _costSummaryData));
    }

    private Action? CaptureCostGridIdleRow(DataGrid grid, object row, Func<bool> ownerCurrent)
    {
        if (grid.Items is not IEditableCollectionView { IsEditingItem: true, IsAddingNew: false } items ||
            !ReferenceEquals(items.CurrentEditItem, row)) return null;
        var source = grid.ItemsSource; var cell = grid.CurrentCell;
        bool SameOwner() => ownerCurrent() && ReferenceEquals(grid.ItemsSource, source) && ReferenceEquals(grid.Items, items) &&
            grid.CurrentCell.Equals(cell) && _saveAwaitingReadback && !_serverConflict &&
            _saveError is null && _scopedUnresolved is null && !_scopedWritePending &&
            Volatile.Read(ref _pendingWrites) == 0 && ScopedQueuePending == 0 &&
            !_refreshing && _reloadCancellation is null;
        return () =>
        {
            bool OwnsIdleRow() => SameOwner() &&
                (!items.IsEditingItem || ReferenceEquals(items.CurrentEditItem, row)) &&
                GridEditInteraction.EditingCellContent(grid) is null;
            // Another Loaded callback may already have completed this row.
            if (!items.IsEditingItem || !OwnsIdleRow()) return;
            try { GridEditInteraction.FinishIdleRowEdit(grid, OwnsIdleRow); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        };
    }
}
