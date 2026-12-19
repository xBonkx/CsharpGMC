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
        if (edit.Field != "m_uprice" || edit.Mode != "kp" || row.Kind != "pos" ||
            row.IsTransport || row.SupplierGroupKey is not null || edit.MemberIds is not [var id] ||
            id <= 0 || id != row.PositionId || !ScopedSummaryInlineAdmissionCurrent(edit) ||
            SqlServerDatabase.ValidateCellInput("price", input, out _, out _, out var value) is not null)
            return null;

        var visit = _summaryFeedVisit;
        var source = SummaryGrid.ItemsSource;
        ClearSummarySalePreview(_summarySalePreviewOwner);
        if (!ScopedSummaryInlineAdmissionCurrent(edit) || !ReferenceEquals(source, SummaryGrid.ItemsSource))
            return null;
        var token = _summarySalePreviewOwner = new(row);
        var complete = row.BeginSalePricePreview(value is > 0m ? Money.Format(value.Value) : "—");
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
        public string PreviewSalePriceText => SalePreviews.TryGetValue(this, out var slot) ? slot.Text ?? PriceUnitText : PriceUnitText;
        public string PreviewSalePriceStatus => SalePreviews.TryGetValue(this, out var slot) ? slot.Status : "";

        internal Action<PendingCellOutcome> BeginSalePricePreview(string text)
        {
            var slot = SalePreviews.GetValue(this, static _ => new PendingCellDisplay());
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
                Notify(nameof(PreviewSalePriceText));
                Notify(nameof(PreviewSalePriceStatus));
            }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        }
    }
}
