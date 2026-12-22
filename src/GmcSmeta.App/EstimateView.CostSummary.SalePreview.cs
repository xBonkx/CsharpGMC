using System.Runtime.CompilerServices;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record SummarySalePreviewOwner(List<Action<PendingCellOutcome>> Cells);
    private SummarySalePreviewOwner? _summarySalePreviewOwner;

    private Action<PendingCellOutcome>? BeginScopedSummarySalePreview(ScopedSummaryInlineEdit edit, string input,
        IReadOnlyDictionary<long, CostSummaryRow>? money = null)
    {
        var row = edit.Row;
        if (!IsScopedSummaryRate(edit.Field) || row.Kind is not ("pos" or "system") || row.IsTransport ||
            edit.MemberIds.Length == 0 ||
            row.Kind == "pos" && edit.Mode == "kp" && (edit.MemberIds is not [var id] || id <= 0 || id != row.PositionId) ||
            !ScopedSummaryInlineAdmissionCurrent(edit) ||
            SqlServerDatabase.ValidateCellInput(ScopedSummaryNumericField(edit.Field)!, input, out _, out _, out var value) is not null)
            return null;

        return BeginSummaryDisplay(edit, edit.Field, value is decimal rate ? Money.Format(rate) : "", money);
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

    private Action<PendingCellOutcome>? BeginSummaryDisplay(ScopedSummaryInlineEdit edit, string field, string text,
        IReadOnlyDictionary<long, CostSummaryRow>? money = null) =>
        BeginSummaryDisplay([edit.Row], row => row.BeginSalePricePreview(text, field,
            money: SummaryMoneyForDisplay(row, money)), () => ScopedSummaryInlineAdmissionCurrent(edit));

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

    // A group in a missing-price filter can change membership after this edit.
    // Do not display a recalculated header for a set that may no longer be the group.
    private Lazy<SummaryRow?>? SummaryMoneyForDisplay(SummaryRow row, IReadOnlyDictionary<long, CostSummaryRow>? rows) =>
        rows is null || rows.Count == 0 || _summaryMissingOn && (row.Kind == "system" || row.MemberIds.Length != 1) ? null :
            new(() => PreparedSummaryMoneyLabel(row, rows));

    internal static SummaryRow? PreparedSummaryMoneyLabel(SummaryRow row, IReadOnlyDictionary<long, CostSummaryRow> images)
    {
        if (row.Kind is not ("pos" or "system") || row.IsTransport || row.MemberIds.Length == 0 ||
            row.Kind == "pos" && row.MemberIds is [var id] && row.PositionId != id) return null;
        try
        {
            decimal mCost = 0, mSell = 0, wCost = 0, wSell = 0;
            foreach (var member in row.MemberIds)
            {
                if (!images.TryGetValue(member, out var next)) return null;
                mCost += next.MCost; mSell += next.MSell; wCost += next.WCost; wSell += next.WSell;
            }
            return SetSummaryAmounts(new(), mCost, mSell, wCost, wSell);
        }
        catch (OverflowException) { return null; }
    }

    // One binding source for the financial columns; no mutable Pending values on the row.
    // The small non-record wrapper also avoids recursive record equality / ToString on its owner.
    private static readonly ConditionalWeakTable<PendingCellDisplay.Edit, Lazy<SummaryRow?>> SummaryQuantityMoney = new();
    public readonly struct SummaryMoneySource(SummaryRow value) { public SummaryRow Value { get; } = value; }

    public sealed partial record SummaryRow
    {
        // Keep transient labels out of record equality, the clipboard, and
        // raw editor bindings. A display row is not a monetary data source.
        private static readonly ConditionalWeakTable<SummaryRow, PendingCellDisplay> SalePreviews = new();
        private static readonly ConditionalWeakTable<SummaryRow, PreviewField> PreviewFields = new();
        private sealed class PreviewField { internal string Key = "m_uprice"; internal string? Markup; internal bool? Marked; internal Lazy<SummaryRow?>? Money; }
        private string PreviewText(string field, string fallback) =>
            PreviewFields.TryGetValue(this, out var key) && key.Key == field && SalePreviews.TryGetValue(this, out var slot)
                ? slot.Text ?? fallback : fallback;
        internal decimal? MarkupUnitCost { get; init; }
        public string PreviewMarkupText => PreviewFields.TryGetValue(this, out var key) && key.Markup is { } markup &&
            SalePreviews.TryGetValue(this, out var slot) && slot.Text is not null ? markup : MarkupText;
        public string PreviewSupplierText => PreviewText("supplier", SupplierText);
        public SummaryMoneySource ShownMoney => new(SummaryAggregateLabels.TryGetValue(this, out var group) ? group :
            QuantityPreviews.TryGetValue(this, out var qty) && qty.Current is { } edit &&
            SummaryQuantityMoney.TryGetValue(edit, out var amounts) ? amounts.Value ?? this :
            PreviewFields.TryGetValue(this, out var key) && SalePreviews.TryGetValue(this, out var slot) && slot.Text is not null
                ? key.Money?.Value ?? this : this);
        public string PreviewTotalCostText => PreviewText("t_cost", ShownMoney.Value.TotalCostText);
        public string PreviewTotalSellText => PreviewText("t_sell", ShownMoney.Value.TotalSellText);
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

        internal Action<PendingCellOutcome> BeginSalePricePreview(string text, string field = "m_uprice", string? markup = null, bool? marked = null,
            Lazy<SummaryRow?>? money = null)
        {
            var slot = SalePreviews.GetValue(this, static _ => new PendingCellDisplay());
            var key = PreviewFields.GetValue(this, static _ => new());
            var previous = slot.Text is not null ? key.Key : null;
            var moneyChanged = money is not null || key.Money is not null;
            key.Money = money;
            key.Key = field;
            key.Markup = markup;
            key.Marked = marked;
            var edit = slot.Begin(text);
            if (previous is not null && previous != field) NotifySalePricePreview(previous);
            NotifySalePricePreview(field);
            if (moneyChanged) NotifyMoneyPreview();
            return outcome =>
            {
                if (!slot.Complete(edit, outcome) || outcome != PendingCellOutcome.Rejected) return;
                var hadMoney = key.Money is not null;
                key.Money = null;
                NotifySalePricePreview(field);
                if (hadMoney) NotifyMoneyPreview();
            };
        }

        internal void ClearSalePricePreview()
        {
            if (SalePreviews.TryGetValue(this, out var slot) && slot.Clear() && PreviewFields.TryGetValue(this, out var key))
            {
                var hadMoney = key.Money is not null;
                key.Money = null;
                NotifySalePricePreview(key.Key);
                if (hadMoney) NotifyMoneyPreview();
            }
        }

        private void NotifyMoneyPreview()
        {
            try { Notify(nameof(ShownMoney)); Notify(nameof(PreviewTotalCostText)); Notify(nameof(PreviewTotalSellText)); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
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
