using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private EditableEstimateRow? _scopedGroupPricePreview;

    private static bool IsScopedGroupPreviewPrice(string field) => field is "price" or "purchase_price" or "work_price";

    private Action<PendingCellOutcome>? BeginScopedPricePreview(EditableEstimateRow row, string field, string input)
    {
        bool RowCurrent() => row.IsGroup ? EstimateGrid.Items.Contains(row) : _rows.Contains(row);
        if (field is not ("price" or "purchase_price" or "work_price" or "qty") ||
            row.IsVirtual && !row.IsGroup || row.IsGroup && !IsScopedGroupPreviewPrice(field) || row.IsSystem || row.IsSub ||
            _detached || !EstimateTablePanel.IsVisible || !RowCurrent() ||
            SqlServerDatabase.ValidateCellInput(field, input, out _, out _, out var value) is not null)
            return null;

        var visit = _scopedEstimateVisit;
        var document = _estimate;
        if (row.IsGroup) _scopedGroupPricePreview = row;
        var complete = row.BeginNumericPreview(field, field == "qty"
            ? EstimateVisualPolicy.Quantity(value ?? 0m)
            : value is > 0m ? EstimateVisualPolicy.Money(value) : "—");
        return outcome =>
        {
            if (visit == _scopedEstimateVisit && ReferenceEquals(document, _estimate) && RowCurrent())
                complete(outcome);
        };
    }

    private Task SubmitScopedGroupedPriceAsync(SqlWritePreparedCommand prepared, EditableEstimateRow row,
        IReadOnlyList<long> ids, string field, string input, Func<bool>? ownerBeforeAdmission)
    {
        var document = _estimate;
        var metadata = _doc;
        var cursor = _scopedCursor;
        var nonce = _scopedReadNonce;
        var connection = _sqlConnectionString;
        var session = _scopedSession;
        var visit = _scopedEstimateVisit;
        var key = row.GroupKey;
        bool OwnerCurrent() => !_detached && IsLoaded && IsVisible && IsEnabled && EstimateTablePanel.IsVisible &&
            _visibleEstimateMode == "estimate" && visit == _scopedEstimateVisit && session == _scopedSession &&
            nonce == _scopedReadNonce && connection == _sqlConnectionString && ReferenceEquals(cursor, _scopedCursor) &&
            ReferenceEquals(document, _estimate) && ReferenceEquals(metadata, _doc) &&
            EstimateGrid.Items.Contains(row) && row.GroupKey == key && row.GroupMemberIds.SequenceEqual(ids);
        Action<PendingCellOutcome>? preview = null;
        return SubmitScopedCellAsync(prepared, ids, row.Source.Name, field, input,
            ownerBeforeAdmission: () => (ownerBeforeAdmission?.Invoke() ?? true) && OwnerCurrent() && ScopedIdentityHandoffReady(),
            cellOutcome: outcome => NotifyPendingCellOutcome(preview, outcome),
            displayAccepted: () =>
            {
                if (OwnerCurrent()) preview = BeginScopedPricePreview(row, field, input);
            });
    }

    private void ClearScopedEstimatePricePreviews()
    {
        var group = _scopedGroupPricePreview;
        _scopedGroupPricePreview = null;
        group?.ClearPricePreview();
        foreach (var row in _rows) row.ClearPricePreview();
    }

    // Status publication cannot turn a successfully committed operation into a rejected write.
    private static void NotifyPendingCellOutcome(Action<PendingCellOutcome>? callback, PendingCellOutcome outcome)
    {
        try { callback?.Invoke(outcome); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
    }
}
