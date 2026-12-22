using System.Runtime.CompilerServices;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record SummarySalePreviewOwner(List<Action<PendingCellOutcome>> Cells);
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
        if (edit.TransportFilterVersion != _summaryTransportFilterVersion || edit.Articles is not { } articles ||
            articles.ContractId != edit.Contract || edit.Data is not { } data ||
            ScopedSummaryTransportArticle(edit.Field) is not { } article ||
            prepared.Intent.Changes.FirstOrDefault(c => c.Target == articles.Target(article)) is not { } change ||
            !change.Expected.Equals(articles.Value(article))) return null;
        var cost = article == SqlTotalsArticle.TransportCost;
        if (PreparedSummaryTransportText(edit.Row, data.Extra, cost, change) is not { } text) return null;
        return BeginSummaryDisplay(edit, cost ? "t_cost" : "t_sell", text);
    }

    internal static string? PreparedSummaryTransportText(SummaryRow row,
        IReadOnlyList<(string Name, decimal Cost, decimal Sell, string Kind)> extras, bool cost, SqlWriteChange change)
    {
        if (row is not { Kind: "extra", IsTransport: true } ||
            change.Expected.Value is not (null or double) || change.Desired.Value is not (null or double) ||
            extras.Where(e => e.Kind == "trans").Take(2).ToArray() is not [var visible] ||
            visible.Name != row.Name) return null;
        try
        {
            var before = change.Expected.Value is double old ? Money.FromDouble(old) : 0m;
            if ((cost ? visible.Cost : visible.Sell) != before ||
                (cost ? row.TotalCostText : row.TotalSellText) != SumText(before)) return null;
            return SumText(change.Desired.Value is double next ? Money.FromDouble(next) : 0m);
        }
        catch (OverflowException) { return null; } // Display conversion never vetoes the writer.
    }

    private Action<PendingCellOutcome>? BeginSummaryDisplay(ScopedSummaryInlineEdit edit, string field, string text) =>
        BeginSummaryDisplay([edit.Row], field, text, () => ScopedSummaryInlineAdmissionCurrent(edit));

    private Action<PendingCellOutcome>? BeginSummaryDisplay(SummaryRow[] rows, string field, string text, Func<bool> current) =>
        BeginSummaryDisplay(rows, row => row.BeginSalePricePreview(text, field), current);

    private Action<PendingCellOutcome>? BeginSummaryDisplay(SummaryRow[] rows,
        Func<SummaryRow, Action<PendingCellOutcome>> begin, Func<bool> current)
    {
        if (rows.Length == 0 || !current()) return null;
        var visit = _summaryFeedVisit;
        var source = SummaryGrid.ItemsSource;
        if (_summarySalePreviewOwner is { } previous)
        {
            ClearSummarySalePreview(previous);
            if (_summarySalePreviewOwner is not null || !current() || !ReferenceEquals(source, SummaryGrid.ItemsSource)) return null;
        }
        var token = _summarySalePreviewOwner = new(new(rows.Length));
        bool Owns() => ReferenceEquals(_summarySalePreviewOwner, token) && visit == _summaryFeedVisit &&
            ReferenceEquals(source, SummaryGrid.ItemsSource);
        foreach (var row in rows)
        {
            var complete = begin(row);
            if (!Owns()) // A synchronous binding callback may have replaced this publication.
            {
                complete(PendingCellOutcome.Rejected);
                ClearSummarySalePreview(token);
                return null;
            }
            token.Cells.Add(complete);
        }
        return outcome =>
        {
            if (outcome == PendingCellOutcome.Rejected) ClearSummarySalePreview(token);
            else if (Owns()) foreach (var complete in token.Cells) complete(outcome);
        };
    }

    private void ClearSummarySalePreview(SummarySalePreviewOwner? pending)
    {
        if (pending is null || !ReferenceEquals(pending, _summarySalePreviewOwner)) return;
        _summarySalePreviewOwner = null;
        foreach (var complete in pending.Cells) complete(PendingCellOutcome.Rejected);
    }

    public sealed partial record SummaryRow
    {
        // Keep transient labels out of record equality, the clipboard, and
        // raw editor bindings. A display row is not a monetary data source.
        private static readonly ConditionalWeakTable<SummaryRow, PendingCellDisplay> SalePreviews = new();
        private static readonly ConditionalWeakTable<SummaryRow, PreviewField> PreviewFields = new();
        private sealed class PreviewField { internal string Key = "m_uprice"; internal string? Markup; internal bool? Marked; }
        private string PreviewText(string field, string fallback) =>
            PreviewFields.TryGetValue(this, out var key) && key.Key == field && SalePreviews.TryGetValue(this, out var slot)
                ? slot.Text ?? fallback : fallback;
        internal decimal? MarkupUnitCost { get; init; }
        public string PreviewMarkupText => PreviewFields.TryGetValue(this, out var key) && key.Markup is { } markup &&
            SalePreviews.TryGetValue(this, out var slot) && slot.Text is not null ? markup : MarkupText;
        public string PreviewSupplierText => PreviewText("supplier", SupplierText);
        public string PreviewTotalCostText => PreviewText("t_cost", TotalCostText);
        public string PreviewTotalSellText => PreviewText("t_sell", TotalSellText);
        private bool PreviewUnitMark(string field, bool fallback) =>
            PreviewFields.TryGetValue(this, out var key) && key.Key == field && key.Marked is bool mark &&
            SalePreviews.TryGetValue(this, out var slot) && slot.Text is not null ? mark : fallback;
        public bool PreviewCostMark => PreviewUnitMark("m_ucost", CostMark);
        public bool PreviewPriceMark => PreviewUnitMark("m_uprice", PriceMark);
        public bool PreviewWorkCostMark => PreviewUnitMark("w_ucost", WorkCostMark);
        public bool PreviewWorkSellMark => PreviewUnitMark("w_usell", WorkSellMark);
        public string PreviewCostText => PreviewText("m_ucost", CostUnitText);
        public string PreviewWorkCostText => PreviewText("w_ucost", WorkCostText);
        public string PreviewWorkSellText => PreviewText("w_usell", WorkSellText);
        public string PreviewSalePriceText => PreviewText("m_uprice", PriceUnitText);

        internal Action<PendingCellOutcome> BeginSalePricePreview(string text, string field = "m_uprice", string? markup = null, bool? marked = null)
        {
            var slot = SalePreviews.GetValue(this, static _ => new PendingCellDisplay());
            var key = PreviewFields.GetValue(this, static _ => new());
            var previous = slot.Text is not null ? key.Key : null;
            key.Key = field;
            key.Markup = markup;
            key.Marked = marked;
            var edit = slot.Begin(text);
            if (previous is not null && previous != field) NotifySalePricePreview(previous);
            NotifySalePricePreview(field);
            return outcome =>
            {
                if (slot.Complete(edit, outcome) && outcome == PendingCellOutcome.Rejected) NotifySalePricePreview(field);
            };
        }

        internal void ClearSalePricePreview()
        {
            if (SalePreviews.TryGetValue(this, out var slot) && slot.Clear() && PreviewFields.TryGetValue(this, out var key))
                NotifySalePricePreview(key.Key);
        }

        private void NotifySalePricePreview(string field)
        {
            try
            {
                if (field == "m_ucost") Notify(nameof(PreviewCostMark));
                if (field == "m_uprice") Notify(nameof(PreviewPriceMark));
                if (field == "w_ucost") Notify(nameof(PreviewWorkCostMark));
                if (field == "w_usell") Notify(nameof(PreviewWorkSellMark));
                if (field is "w_usell" or "w_ucost") Notify(nameof(PreviewMarkupText));
                Notify(field switch
                {
                    "supplier" => nameof(PreviewSupplierText), "t_cost" => nameof(PreviewTotalCostText),
                    "t_sell" => nameof(PreviewTotalSellText), "m_ucost" => nameof(PreviewCostText),
                    "w_ucost" => nameof(PreviewWorkCostText), "w_usell" => nameof(PreviewWorkSellText),
                    _ => nameof(PreviewSalePriceText)
                });
            }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        }
    }
}
