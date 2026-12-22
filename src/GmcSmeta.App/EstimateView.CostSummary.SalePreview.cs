using System.Runtime.CompilerServices;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record SummarySalePreviewOwner(SummaryRow Row);
    private SummarySalePreviewOwner? _summarySalePreviewOwner;

    private Action<PendingCellOutcome>? BeginScopedSummarySalePreview(ScopedSummaryInlineEdit edit, string input)
    {
        var row = edit.Row;
        if (!IsScopedSummaryRate(edit.Field) || row.Kind is not ("pos" or "system") || row.IsTransport ||
            edit.MemberIds.Length == 0 ||
            row.Kind == "pos" && edit.Mode == "kp" && (edit.MemberIds is not [var id] || id <= 0 || id != row.PositionId) ||
            !ScopedSummaryInlineAdmissionCurrent(edit) ||
            SqlServerDatabase.ValidateCellInput(ScopedSummaryNumericField(edit.Field)!, input, out _, out _, out var value) is not null)
            return null;

        return BeginSummaryDisplay(edit, edit.Field, value is decimal rate ? Money.Format(rate) : "");
    }

    private Action<PendingCellOutcome>? BeginSummaryTransportDisplay(ScopedSummaryInlineEdit edit,
        SqlWritePreparedCommand prepared)
    {
        if (!edit.Row.IsTransport || edit.TransportFilterVersion is null || edit.Articles is not { } articles ||
            ScopedSummaryTransportArticle(edit.Field) is not { } article ||
            prepared.Intent.Changes.FirstOrDefault(c => c.Target == articles.Target(article)) is not { } change)
            return null;
        // The extra row only publishes the two total columns, including for edits through their aliases.
        if (change.Desired.Value is not (null or double)) return null;
        try
        {
            var amount = change.Desired.Value is double native ? Money.FromDouble(native) : 0m;
            return BeginSummaryDisplay(edit, article == SqlTotalsArticle.TransportCost ? "t_cost" : "t_sell", SumText(amount));
        }
        catch (OverflowException) { return null; } // A display conversion cannot veto the prepared writer.
    }

    private Action<PendingCellOutcome>? BeginSummaryDisplay(ScopedSummaryInlineEdit edit, string field, string text)
    {
        var row = edit.Row;
        if (!ScopedSummaryInlineAdmissionCurrent(edit)) return null;
        var visit = _summaryFeedVisit;
        var source = SummaryGrid.ItemsSource;
        ClearSummarySalePreview(_summarySalePreviewOwner);
        if (!ScopedSummaryInlineAdmissionCurrent(edit) || !ReferenceEquals(source, SummaryGrid.ItemsSource))
            return null;
        var token = _summarySalePreviewOwner = new(row);
        var complete = row.BeginSalePricePreview(text, field);
        return outcome =>
        {
            if (ReferenceEquals(_summarySalePreviewOwner, token) && visit == _summaryFeedVisit &&
                ReferenceEquals(source, SummaryGrid.ItemsSource) && SummaryGrid.Items.Contains(row))
                complete(outcome);
        };
    }

    private void ClearSummarySalePreview(SummarySalePreviewOwner? pending)
    {
        if (pending is null || !ReferenceEquals(pending, _summarySalePreviewOwner)) return;
        _summarySalePreviewOwner = null;
        pending.Row.ClearSalePricePreview();
    }

    public sealed partial record SummaryRow
    {
        // Keep transient labels out of record equality, the clipboard, and
        // raw editor bindings. A display row is not a monetary data source.
        private static readonly ConditionalWeakTable<SummaryRow, PendingCellDisplay> SalePreviews = new();
        private static readonly ConditionalWeakTable<SummaryRow, PreviewField> PreviewFields = new();
        private sealed class PreviewField { internal string Key = "m_uprice"; }
        private string PreviewText(string field, string fallback) =>
            PreviewFields.TryGetValue(this, out var key) && key.Key == field && SalePreviews.TryGetValue(this, out var slot)
                ? slot.Text ?? fallback : fallback;
        public string PreviewSupplierText => PreviewText("supplier", SupplierText);
        public string PreviewTotalCostText => PreviewText("t_cost", TotalCostText);
        public string PreviewTotalSellText => PreviewText("t_sell", TotalSellText);
        public string PreviewCostText => PreviewText("m_ucost", CostUnitText);
        public string PreviewWorkCostText => PreviewText("w_ucost", WorkCostText);
        public string PreviewWorkSellText => PreviewText("w_usell", WorkSellText);
        public string PreviewSalePriceText => PreviewText("m_uprice", PriceUnitText);

        internal Action<PendingCellOutcome> BeginSalePricePreview(string text, string field = "m_uprice")
        {
            var slot = SalePreviews.GetValue(this, static _ => new PendingCellDisplay());
            PreviewFields.GetValue(this, static _ => new()).Key = field;
            var edit = slot.Begin(text);
            NotifySalePricePreview();
            return outcome =>
            {
                if (slot.Complete(edit, outcome)) NotifySalePricePreview();
            };
        }

        internal void ClearSalePricePreview()
        {
            if (SalePreviews.TryGetValue(this, out var slot) && slot.Clear()) NotifySalePricePreview();
        }

        private void NotifySalePricePreview()
        {
            try
            {
                Notify(nameof(PreviewSupplierText));
                Notify(nameof(PreviewTotalCostText));
                Notify(nameof(PreviewTotalSellText));
                Notify(nameof(PreviewSalePriceText));
                Notify(nameof(PreviewCostText));
                Notify(nameof(PreviewWorkCostText));
                Notify(nameof(PreviewWorkSellText));
            }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        }
    }
}
