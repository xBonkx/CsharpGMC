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
        CostSummaryAmounts amounts, CostSummaryData next, CancellationToken token = default) =>
        TryReuseUnchanged(previous, amounts, next, out _, token);

    private static CostSummaryAmounts? TryReuseUnchanged(CostSummaryData previous,
        CostSummaryAmounts amounts, CostSummaryData next, out int missingCostDelta, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        missingCostDelta = 0;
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
            missingCostDelta += (after.NoCost ? 1 : 0) - (before.NoCost ? 1 : 0);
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
        internal int NoCost { get; }

        internal Snapshot(CostSummaryData data, CostSummaryAmounts amounts, bool exact, int noCost)
        {
            Data = data;
            Amounts = amounts;
            Exact = exact;
            NoCost = noCost;
        }
    }

    internal static bool Fits(CostSummaryRow row) =>
        ExactDecimalSum.Fits(row.MCost) && ExactDecimalSum.Fits(row.MSell) &&
        ExactDecimalSum.Fits(row.WCost) && ExactDecimalSum.Fits(row.WSell);

    public static Snapshot PrepareSnapshot(CostSummaryData data, CancellationToken token = default)
    {
        var amounts = CalculateCore(data, token, prove: true, out var exact, out var noCost);
        return new(data, amounts, exact, noCost);
    }

    // Reuse the one completed amount fold with a private immutable row index.
    // Native opening rows retain their actual DTO owner. The indexed image
    // is a display/verified delta source only; every row is the same reference
    // and no second arithmetic traversal is required.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Snapshot,Snapshot> indexedSnapshots=new();
    // Dispatcher-side consumers may borrow a completed index, never build it.
    // Key by this exact immutable fold, not equivalent values or row count.
    internal static Snapshot? PreparedIndex(Snapshot source) => !source.Exact ? null :
        CostRowPreview.HasMatchingIndex(source.Data.Rows,SqlServerCostSummary.PreviewRowId) ? source :
        indexedSnapshots.TryGetValue(source,out var cached) ? cached : null;

    internal static Snapshot? TryPrepareIndexedSnapshot(Snapshot source,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(PreparedIndex(source) is {} cached)return cached;
        var data=source.Data;
        if(!source.Exact || data.Rows is not SqlServerCostSummary.OpeningRows rows || !rows.IsOwner(data))return null;
        var indexed=data with {Rows=SqlServerCostSummary.OwnFinancialRows(data.Rows,token)};
        var prepared=new Snapshot(indexed,source.Amounts,source.Exact,source.NoCost);
        return indexedSnapshots.GetValue(source,_=>prepared);
    }

    // Only a proven direct predecessor can avoid the ordered full row sum.
    // Small non-position article lists can also be updated exactly; the
    // authoritative document totals are scalar inputs, not recalculated here.
    private const int MaxDeltaExtras = 64;

    public static Snapshot? TryUpdateSnapshot(Snapshot previous, CostSummaryData next,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var before = previous.Data;
        if (ReferenceEquals(before, next)) return previous;
        if (before.Rows.Count != next.Rows.Count) return null;
        var extrasChanged = !ReferenceEquals(before.Extra, next.Extra);
        var documentChanged = before.DocumentTotals?.Materials != next.DocumentTotals?.Materials ||
            (before.DocumentTotals?.Smr ?? before.SmrContract) != (next.DocumentTotals?.Smr ?? next.SmrContract);
        var changed = CostRowPreview.TryGetChangedIndices(before.Rows, next.Rows);
        if (changed is null)
        {
            // An unproven successor can reuse unchanged sums, but may not
            // inherit a proof for future deltas on a different row collection.
            if (extrasChanged || documentChanged) return null;
            var unchanged = TryReuseUnchanged(before, previous.Amounts, next, out var missingCostDelta, token);
            return unchanged is null ? null : new(next, unchanged, false, previous.NoCost + missingCostDelta);
        }

        var amounts = previous.Amounts;
        var (mc, ms, wc, ws, oc, os) = (amounts.MaterialCost, amounts.MaterialSell,
            amounts.WorkCost, amounts.WorkSell, amounts.OtherCost, amounts.OtherSell);
        var moneyChanged = false;
        var noCost = previous.NoCost;
        foreach (var i in changed)
        {
            token.ThrowIfCancellationRequested();
            var old = before.Rows[i];
            var row = next.Rows[i];
            noCost += (row.NoCost ? 1 : 0) - (old.NoCost ? 1 : 0);
            if (old.MCost == row.MCost && old.MSell == row.MSell &&
                old.WCost == row.WCost && old.WSell == row.WSell) continue;
            if (!previous.Exact || !Fits(old) || !Fits(row)) return null;
            moneyChanged = true;
            mc -= old.MCost; mc += row.MCost;
            ms -= old.MSell; ms += row.MSell;
            wc -= old.WCost; wc += row.WCost;
            ws -= old.WSell; ws += row.WSell;
        }
        if (extrasChanged)
        {
            // Subtract the entire old list before adding any new contribution.
            // Every intermediate remains inside the existing exact-sum proof.
            if (!previous.Exact || before.Extra.Count > MaxDeltaExtras || next.Extra.Count > MaxDeltaExtras ||
                (long)next.Rows.Count + next.Extra.Count > ExactDecimalSum.MaxContributions)
                return null;
            foreach (var extra in before.Extra)
            {
                token.ThrowIfCancellationRequested();
                if (!ExactDecimalSum.Fits(extra.Cost) || !ExactDecimalSum.Fits(extra.Sell)) return null;
                AddExtra(extra.Kind, -extra.Cost, -extra.Sell, ref mc, ref ms, ref wc, ref ws, ref oc, ref os);
            }
            foreach (var extra in next.Extra)
            {
                token.ThrowIfCancellationRequested();
                if (!ExactDecimalSum.Fits(extra.Cost) || !ExactDecimalSum.Fits(extra.Sell)) return null;
                AddExtra(extra.Kind, extra.Cost, extra.Sell, ref mc, ref ms, ref wc, ref ws, ref oc, ref os);
            }
            moneyChanged = true;
        }
        if (!moneyChanged && !documentChanged) return new(next, amounts, previous.Exact, noCost);
        var updated = new CostSummaryAmounts(mc, ms, wc, ws, oc, os,
            next.DocumentTotals?.Materials ?? ms, next.DocumentTotals?.Smr ?? next.SmrContract);
        return new(next, updated == amounts ? amounts : updated, previous.Exact, noCost);
    }

    private static void AddExtra(string kind, decimal cost, decimal sell,
        ref decimal mc, ref decimal ms, ref decimal wc, ref decimal ws, ref decimal oc, ref decimal os)
    {
        if (kind == "mat") { mc += cost; ms += sell; }
        else if (kind == "works") { wc += cost; ws += sell; }
        else { oc += cost; os += sell; }
    }

    public static CostSummaryAmounts Calculate(CostSummaryData data) =>
        CalculateCore(data, CancellationToken.None, prove: false, out _, out _);

    internal static CostSummaryAmounts CalculateForTotals(CostSummaryData data, CancellationToken token, out int noCost) =>
        CalculateCore(data, token, prove: false, out _, out noCost);

    private static CostSummaryAmounts CalculateCore(CostSummaryData data, CancellationToken token,
        bool prove, out bool exact, out int noCost)
    {
        token.ThrowIfCancellationRequested();
        exact = prove && (long)data.Rows.Count + data.Extra.Count <= ExactDecimalSum.MaxContributions;
        noCost = 0;
        decimal materialCost = 0m, materialSell = 0m, workCost = 0m, workSell = 0m;
        foreach (var row in data.Rows)
        {
            token.ThrowIfCancellationRequested();
            if (exact) exact = Fits(row);
            if (row.NoCost) noCost++;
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
            AddExtra(extra.Kind, extra.Cost, extra.Sell, ref materialCost, ref materialSell,
                ref workCost, ref workSell, ref otherCost, ref otherSell);
        }
        return new(materialCost, materialSell, workCost, workSell, otherCost, otherSell,
            data.DocumentTotals?.Materials ?? materialSell,
            data.DocumentTotals?.Smr ?? data.SmrContract);
    }
}
