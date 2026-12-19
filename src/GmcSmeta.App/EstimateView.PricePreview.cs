using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private Action<PendingCellOutcome>? BeginScopedPricePreview(EditableEstimateRow row, string field, string input)
    {
        if (field is not ("price" or "purchase_price" or "work_price" or "qty") || row.IsVirtual || row.IsSystem || row.IsSub ||
            _detached || !EstimateTablePanel.IsVisible || !_rows.Contains(row) ||
            SqlServerDatabase.ValidateCellInput(field, input, out _, out _, out var value) is not null)
            return null;

        var visit = _scopedEstimateVisit;
        var document = _estimate;
        var complete = row.BeginNumericPreview(field, field == "qty"
            ? EstimateVisualPolicy.Quantity(value ?? 0m)
            : value is > 0m ? EstimateVisualPolicy.Money(value) : "—");
        return outcome =>
        {
            if (visit == _scopedEstimateVisit && ReferenceEquals(document, _estimate) && _rows.Contains(row))
                complete(outcome);
        };
    }

    private void ClearScopedEstimatePricePreviews()
    {
        foreach (var row in _rows) row.ClearPricePreview();
    }

    // Status publication cannot turn a successfully committed operation into a rejected write.
    private static void NotifyPendingCellOutcome(Action<PendingCellOutcome>? callback, PendingCellOutcome outcome)
    {
        try { callback?.Invoke(outcome); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
    }
}
