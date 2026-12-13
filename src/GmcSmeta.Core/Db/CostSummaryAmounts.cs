using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

/// <summary>One financial breakdown for both cost tabs. Names never move money
/// between columns; non-position articles have their own subtotal.</summary>
public sealed record CostSummaryAmounts(decimal MaterialCost, decimal MaterialSell,
    decimal WorkCost, decimal WorkSell, decimal OtherCost, decimal OtherSell,
    decimal DocumentMaterialSell, decimal DocumentWorkSell)
{
    public decimal TotalCost => MaterialCost + WorkCost + OtherCost;
    public decimal PositionSell => MaterialSell + WorkSell + OtherSell;
    public decimal DocumentSell => DocumentMaterialSell + DocumentWorkSell + OtherSell;
    public decimal MaterialMargin => DocumentMaterialSell - MaterialCost;
    public decimal WorkMargin => DocumentWorkSell - WorkCost;
    public decimal Margin => DocumentSell - TotalCost;

    /// <summary>Reuse an already calculated breakdown only when the ordered
    /// financial inputs are unchanged. Metadata/text can differ, but a change
    /// of any contribution, extras or document totals falls back to Calculate.</summary>
    public static CostSummaryAmounts? TryReuseUnchanged(CostSummaryData previous,
        CostSummaryAmounts amounts, CostSummaryData next, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(previous.Extra, next.Extra) ||
            previous.DocumentTotals?.Materials != next.DocumentTotals?.Materials ||
            (previous.DocumentTotals?.Smr ?? previous.SmrContract) !=
                (next.DocumentTotals?.Smr ?? next.SmrContract) ||
            previous.Rows.Count != next.Rows.Count) return null;
        if (ReferenceEquals(previous.Rows, next.Rows)) return amounts;
        foreach (var i in CostRowPreview.ChangedIndicesOrAll(previous.Rows, next.Rows))
        {
            token.ThrowIfCancellationRequested();
            var before = previous.Rows[i];
            var after = next.Rows[i];
            if (ReferenceEquals(before, after)) continue;
            if (before.MCost != after.MCost || before.MSell != after.MSell ||
                before.WCost != after.WCost || before.WSell != after.WSell) return null;
        }
        return amounts;
    }

    // Keep proof beside its exact source, not on the public value record.
    // Existing financial equality and callers of Calculate remain unchanged.
    public sealed class Snapshot
    {
        public CostSummaryData Data { get; }
        public CostSummaryAmounts Amounts { get; }
        internal bool Exact { get; }

        internal Snapshot(CostSummaryData data, CostSummaryAmounts amounts, bool exact)
        {
            Data = data;
            Amounts = amounts;
            Exact = exact;
        }
    }

    private static bool Fits(CostSummaryRow row) =>
        ExactDecimalSum.Fits(row.MCost) && ExactDecimalSum.Fits(row.MSell) &&
        ExactDecimalSum.Fits(row.WCost) && ExactDecimalSum.Fits(row.WSell);

    public static Snapshot PrepareSnapshot(CostSummaryData data, CancellationToken token = default)
    {
        var amounts = CalculateCore(data, token, prove: true, out var exact);
        return new(data, amounts, exact);
    }

    // Only the exact immutable predecessor can avoid the ordered full
    // calculation when money changed. Extras retain their original semantics;
    // a new extras collection or changed document totals uses full preparation.
    public static Snapshot? TryUpdateSnapshot(Snapshot previous, CostSummaryData next,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var before = previous.Data;
        if (ReferenceEquals(before, next)) return previous;
        if (!ReferenceEquals(before.Extra, next.Extra) ||
            before.DocumentTotals?.Materials != next.DocumentTotals?.Materials ||
            (before.DocumentTotals?.Smr ?? before.SmrContract) !=
                (next.DocumentTotals?.Smr ?? next.SmrContract) ||
            before.Rows.Count != next.Rows.Count) return null;
        var changed = CostRowPreview.TryGetChangedIndices(before.Rows, next.Rows);
        if (changed is null)
        {
            // An unproven successor can reuse unchanged sums, but may not
            // inherit a proof for future deltas on a different row collection.
            var unchanged = TryReuseUnchanged(before, previous.Amounts, next, token);
            return unchanged is null ? null : new(next, unchanged, false);
        }

        var amounts = previous.Amounts;
        var (mc, ms, wc, ws) = (amounts.MaterialCost, amounts.MaterialSell, amounts.WorkCost, amounts.WorkSell);
        var moneyChanged = false;
        foreach (var i in changed)
        {
            token.ThrowIfCancellationRequested();
            var old = before.Rows[i];
            var row = next.Rows[i];
            if (old.MCost == row.MCost && old.MSell == row.MSell &&
                old.WCost == row.WCost && old.WSell == row.WSell) continue;
            if (!previous.Exact || !Fits(old) || !Fits(row)) return null;
            moneyChanged = true;
            mc -= old.MCost; mc += row.MCost;
            ms -= old.MSell; ms += row.MSell;
            wc -= old.WCost; wc += row.WCost;
            ws -= old.WSell; ws += row.WSell;
        }
        if (!moneyChanged) return new(next, amounts, previous.Exact);
        return new(next, new CostSummaryAmounts(mc, ms, wc, ws, amounts.OtherCost, amounts.OtherSell,
            next.DocumentTotals?.Materials ?? ms, next.DocumentTotals?.Smr ?? next.SmrContract), true);
    }

    public static CostSummaryAmounts Calculate(CostSummaryData data) =>
        CalculateCore(data, CancellationToken.None, prove: false, out _);

    private static CostSummaryAmounts CalculateCore(CostSummaryData data, CancellationToken token,
        bool prove, out bool exact)
    {
        token.ThrowIfCancellationRequested();
        exact = prove && (long)data.Rows.Count + data.Extra.Count <= ExactDecimalSum.MaxContributions;
        decimal materialCost = 0m, materialSell = 0m, workCost = 0m, workSell = 0m;
        foreach (var row in data.Rows)
        {
            token.ThrowIfCancellationRequested();
            if (exact) exact = Fits(row);
            materialCost += row.MCost;
            materialSell += row.MSell;
            workCost += row.WCost;
            workSell += row.WSell;
        }
        decimal otherCost = 0m, otherSell = 0m;
        foreach (var extra in data.Extra)
        {
            token.ThrowIfCancellationRequested();
            if (exact) exact = ExactDecimalSum.Fits(extra.Cost) && ExactDecimalSum.Fits(extra.Sell);
            if (extra.Kind == "mat") { materialCost += extra.Cost; materialSell += extra.Sell; }
            else if (extra.Kind == "works") { workCost += extra.Cost; workSell += extra.Sell; }
            else { otherCost += extra.Cost; otherSell += extra.Sell; }
        }
        return new(materialCost, materialSell, workCost, workSell, otherCost, otherSell,
            data.DocumentTotals?.Materials ?? materialSell,
            data.DocumentTotals?.Smr ?? data.SmrContract);
    }
}
