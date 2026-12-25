using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

public static class MaterialsTileTotals
{
    /// <summary>Σ плиток (cost_view._money): rev — верхние не-работы; cost — все строки с закупом
    /// (включая комплектующие); cov — верхние с закупом и ценой; пропуски для фильтров.</summary>
    public static (decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice) Count(IEnumerable<CostMaterialsPosition> positions)
    {
        var total = new Accumulator();
        foreach (var p in positions)
            total.Add(Contribution(p));
        return total.Values;
    }

    // The ordered material views only need the overall totals, not a second
    // dictionary of system amounts. Keep the same decimal proof and source
    // identity as GroupedCounts, including components hidden by the view.
    public sealed record TotalCounts
    {
        public (decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice) Total { get; }
        internal IReadOnlyList<CostMaterialsPosition> Source { get; }
        internal bool ExactDeltaSafe { get; }

        internal TotalCounts((decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice) total,
            IReadOnlyList<CostMaterialsPosition> source, bool exact)
        {
            Total = total;
            Source = source;
            ExactDeltaSafe = exact;
        }
    }

    // Only the identical immutable position list proves reuse across views.
    // Grouped totals were accumulated in the same original row order, so
    // conversion retains the total and decimal proof without another scan.
    public static TotalCounts? TryReuseTotal(IReadOnlyList<CostMaterialsPosition> positions,
        TotalCounts? previous, GroupedCounts? grouped, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (previous is not null && ReferenceEquals(previous.Source, positions)) return previous;
        return grouped is not null && ReferenceEquals(grouped.Source, positions)
            ? new TotalCounts(grouped.Total, positions, grouped.ExactDeltaSafe) : null;
    }

    public static GroupedCounts? TryReuseGrouped(IReadOnlyList<CostMaterialsPosition> positions,
        GroupedCounts? previous, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        return previous is not null && ReferenceEquals(previous.Source, positions) ? previous : null;
    }

    public static TotalCounts CountSnapshot(IReadOnlyList<CostMaterialsPosition> positions,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var total = new Accumulator();
        var exact = positions.Count <= ExactDecimalSum.MaxContributions;
        foreach (var p in positions)
        {
            token.ThrowIfCancellationRequested();
            var contribution = Contribution(p);
            if (exact) exact = contribution.CanSumExactly;
            total.Add(contribution);
        }
        return new(total.Values, positions, exact);
    }

    /// <summary>Same bounded, exact decimal proof as the system delta below.
    /// No system dictionaries or full financial pass on an ordinary edit.</summary>
    public static TotalCounts? TryApplyExactTotalDelta(TotalCounts previous, MaterialsKpPatchPlan plan)
    {
        if (plan.PreviousPositions is null || plan.NextPositions is null ||
            !ReferenceEquals(previous.Source, plan.PreviousPositions)) return null;
        if (plan.FinancialChanges.Count == 0)
            return ReferenceEquals(previous.Source, plan.NextPositions) ? previous :
                new(previous.Total, plan.NextPositions, previous.ExactDeltaSafe);
        if (!previous.ExactDeltaSafe) return null;
        var total = Accumulator.FromValues(previous.Total);
        foreach (var (before, after) in plan.FinancialChanges)
        {
            var old = Contribution(before);
            var next = Contribution(after);
            if (!old.CanSumExactly || !next.CanSumExactly) return null;
            total.Subtract(old);
            total.Add(next);
        }
        return new(total.Values, plan.NextPositions, true);
    }

    public sealed record GroupedCounts(
        (decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice) Total,
        IReadOnlyDictionary<long, (decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice)> BySystem)
    {
        internal IEnumerable<CostMaterialsPosition>? Source { get; init; }
        internal bool ExactDeltaSafe { get; init; }
    }

    /// <summary>Calculate the overall and system-specific totals together, preserving
    /// row order, exact decimal contributions and the existing component/work rules.</summary>
    public static GroupedCounts CountBySystem(IEnumerable<CostMaterialsPosition> positions) =>
        CountBySystem(positions, CancellationToken.None);

    public static GroupedCounts CountBySystem(IEnumerable<CostMaterialsPosition> positions, CancellationToken token,
        TotalCounts? retainedTotal = null)
    {
        token.ThrowIfCancellationRequested();
        // Ordered and KP views share this exact original contribution order.
        // On the same source only the previously missing section sums are needed.
        var retained = ReferenceEquals(retainedTotal?.Source, positions) ? retainedTotal : null;
        var total = new Accumulator();
        var systems = new Dictionary<long, Accumulator>();
        var exact = retained?.ExactDeltaSafe ?? true;
        var count = 0;
        foreach (var p in positions)
        {
            token.ThrowIfCancellationRequested();
            var contribution = Contribution(p);
            if (retained is null)
            {
                if (exact) exact = ++count <= ExactDecimalSum.MaxContributions && contribution.CanSumExactly;
                total.Add(contribution);
            }
            systems.TryGetValue(p.SystemId, out var group);
            group.Add(contribution);
            systems[p.SystemId] = group;
        }
        return new(retained?.Total ?? total.Values, systems.ToDictionary(pair => pair.Key, pair => pair.Value.Values))
        {
            Source = positions,
            ExactDeltaSafe = exact,
        };
    }

    /// <summary>Apply a verified snapshot patch without recalculating other rows.
    /// Each contributing amount must fit 8 fractional digits and +/- 10^12.
    /// With at most 100,000 rows, even the sum of absolute contributions is
    /// at most 10^17 (26 digits including scale), below decimal's 96-bit limit.
    /// Subtracting the old contribution before adding the new one preserves
    /// that bound at every step. Outside this conservative proof, return null
    /// and let the caller retain the original ordered full summation.</summary>
    public static GroupedCounts? TryApplyExactDelta(GroupedCounts previous, MaterialsKpPatchPlan plan)
    {
        if (plan.PreviousPositions is null || plan.NextPositions is null ||
            !ReferenceEquals(previous.Source, plan.PreviousPositions)) return null;
        if (plan.FinancialChanges.Count == 0)
            return ReferenceEquals(previous.Source, plan.NextPositions) ? previous :
                previous with { Source = plan.NextPositions };
        if (!previous.ExactDeltaSafe) return null;

        var total = Accumulator.FromValues(previous.Total);
        var systems = previous.BySystem.ToDictionary(pair => pair.Key, pair => pair.Value);
        foreach (var (before, after) in plan.FinancialChanges)
        {
            var old = Contribution(before);
            var next = Contribution(after);
            if (!old.CanSumExactly || !next.CanSumExactly ||
                !systems.TryGetValue(after.SystemId, out var values)) return null;
            var group = Accumulator.FromValues(values);
            total.Subtract(old);
            total.Add(next);
            group.Subtract(old);
            group.Add(next);
            systems[after.SystemId] = group.Values;
        }
        return new(total.Values, systems) { Source = plan.NextPositions, ExactDeltaSafe = true };
    }

    private struct Accumulator
    {
        public decimal Rev, Cost, Cov;
        public int Missing, NoPrice;
        public readonly (decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice) Values =>
            (Rev, Cost, Cov, Missing, NoPrice);

        public readonly bool CanSumExactly => ExactDecimalSum.Fits(Rev) &&
            ExactDecimalSum.Fits(Cost) && ExactDecimalSum.Fits(Cov);

        public static Accumulator FromValues((decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice) value) =>
            new() { Rev = value.Rev, Cost = value.Cost, Cov = value.Cov, Missing = value.Missing, NoPrice = value.NoPrice };

        public void Subtract(Accumulator value)
        {
            Rev -= value.Rev;
            Cost -= value.Cost;
            Cov -= value.Cov;
            Missing -= value.Missing;
            NoPrice -= value.NoPrice;
        }

        public void Add(Accumulator value)
        {
            Rev += value.Rev;
            Cost += value.Cost;
            Cov += value.Cov;
            Missing += value.Missing;
            NoPrice += value.NoPrice;
        }
    }

    private static Accumulator Contribution(CostMaterialsPosition p)
    {
        var sub = p.ParentId is not null;
        var cu = p.UnitCost;
        var revenue = !sub && !p.Work;
        var covered = !sub && cu is not null && p.Price != 0m;
        var sell = revenue || covered ? p.Qty * p.Price : 0m;
        var flags = MaterialsProjection.MissingFlags(p, cu);
        return new Accumulator
        {
            Rev = revenue ? sell : 0m,
            Cost = cu is decimal unit ? unit * p.Qty : 0m,
            Cov = covered ? sell : 0m,
            Missing = flags.NoCost ? 1 : 0,
            NoPrice = flags.NoPrice ? 1 : 0,
        };
    }

    public static (decimal Rev, decimal Cost, decimal Cov) IncludeTransport(
        (decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice) counts,
        decimal tAmount, decimal? tCost)
    {
        var rev = counts.Rev;
        var cost = counts.Cost;
        var cov = counts.Cov;
        if (tAmount != 0m)
        {
            rev += tAmount;
            if (tCost is decimal tc)
            {
                cost += tc;
                cov += tAmount;
            }
        }
        return (rev, cost, cov);
    }
}
