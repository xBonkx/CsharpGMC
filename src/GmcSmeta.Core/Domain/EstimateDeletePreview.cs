namespace GmcSmeta.Core.Domain;

/// <summary>A display-only projection from one confirmed snapshot. Never a SQL receipt.</summary>
public static partial class EstimateDeletePreview
{
    public static EstimateDocument? TryCreate(EstimateDocument source, IReadOnlyCollection<long> selectedIds)
    {
        if (source.RoundRows is not bool roundRows || source.MoneyFromStages ||
            selectedIds.Count == 0 || selectedIds.Count > 10_000 ||
            selectedIds.Any(id => id is < 1 or > int.MaxValue)) return null;

        var positions = source.Rows.Where(r => !r.IsSystem).ToArray();
        var systems = source.Rows.Where(r => r.IsSystem).ToArray();
        // An incomplete tree is not a reliable basis for a financial prediction.
        if (positions.Length != source.Totals.Positions || positions.Length != source.Positions ||
            systems.Length != source.Systems || positions.Select(r => r.Id).Distinct().Count() != positions.Length ||
            systems.Select(r => r.SystemId).Distinct().Count() != systems.Length) return null;
        var hidden = TryHideRows(source, selectedIds);
        if (hidden is null) return null;
        var systemIds = systems.Select(r => r.SystemId).ToHashSet();
        if (positions.Any(r => !systemIds.Contains(r.SystemId))) return null;

        try
        {
            // Validate that the exact source totals are reproducible before showing any estimate.
            if (!MatchesMoneyBasis(source, positions, systems, roundRows, default)) return null;
            return Calculate(source, hidden.Rows, roundRows);
        }
        catch (OverflowException) { return null; }
    }

    /// <summary>Exact structural preview when dependent money cannot yet be predicted.
    /// Totals and system amounts remain the last confirmed values; callers MUST
    /// label or hide those amounts until an authoritative readback.</summary>
    public static EstimateDocument? TryHideRows(EstimateDocument source, IReadOnlyCollection<long> selectedIds)
    {
        if (selectedIds.Count == 0 || selectedIds.Count > 10_000 ||
            selectedIds.Any(id => id is < 1 or > int.MaxValue)) return null;
        var positions = source.Rows.Where(row => !row.IsSystem).ToArray();
        var ids = positions.Select(row => (long)row.Id).ToHashSet();
        var selected = selectedIds.ToHashSet();
        if (ids.Count != positions.Length || !selected.IsSubsetOf(ids)) return null;
        // Match SqlServerDatabase.DeletePositions: explicit IDs and their direct
        // components, never other rows in the same section or matching names.
        var rows = source.Rows.Where(row => row.IsSystem ||
            (!selected.Contains(row.Id) && !(row.ParentPositionId is int parent && selected.Contains(parent))))
            .ToArray();
        var remaining = rows.Where(row => !row.IsSystem).ToArray();
        return source with { Rows = rows, PositionsInOrder = remaining, Positions = remaining.Length };
    }

    /// <summary>Compare exact IDs after an uncertain SQL result. This describes
    /// the observed server state, not which client committed the deletion.</summary>
    public static (int Expected, int Remaining)? CompareReadback(EstimateDocument before,
        EstimateDocument current, IReadOnlyCollection<long> selectedIds)
    {
        if (before.ContractId != current.ContractId) return null;
        var hidden = TryHideRows(before, selectedIds);
        if (hidden is null) return null;
        var originalIds = before.Rows.Where(row => !row.IsSystem).Select(row => row.Id).ToHashSet();
        var currentIds = current.Rows.Where(row => !row.IsSystem).Select(row => row.Id).ToHashSet();
        // An incomplete tree cannot prove absence from SQL.
        if (originalIds.Count != before.Totals.Positions || originalIds.Count != before.Positions ||
            currentIds.Count != current.Totals.Positions || currentIds.Count != current.Positions ||
            current.Rows.Count(row => !row.IsSystem) != currentIds.Count) return null;
        // A count-compatible but contradictory reader partition cannot establish
        // which IDs remain. Do not report a deletion as observed from one list
        // when the other no longer contains the exact authoritative row slots.
        if (before.PositionsInOrder.Count != before.Positions ||
            current.PositionsInOrder.Count != current.Positions ||
            before.Rows.Where(row => !row.IsSystem)
                .Where((row,index) => !MatchesPositionSlot(before,row,index)).Any() ||
            current.Rows.Where(row => !row.IsSystem)
                .Where((row,index) => !MatchesPositionSlot(current,row,index)).Any()) return null;
        originalIds.ExceptWith(hidden.PositionsInOrder.Select(row => row.Id));
        return (originalIds.Count, originalIds.Count(currentIds.Contains));
    }

    // A visible/selected subset is not a full financial basis. Both the
    // ordinary and incremental planners require the same actual source
    // position slots, not a second equal-money list.
    internal static bool MatchesPositionSlot(EstimateDocument source,EstimateRow row,int index) =>
        source.PositionsInOrder.Count==source.Positions && index>=0 && index<source.Positions &&
        ReferenceEquals(row,source.PositionsInOrder[index]);

    internal static bool HasKnownSectionParent(EstimateRow section,Func<int,bool> contains) =>
        section.ParentSystemId is not int parent || (parent!=section.SystemId && contains(parent));

    // The planners already own these two ordered partitions of the exact source rows.
    // Calculate can replace only section amounts; its non-section rows are the original
    // references. For discount proof, checking every section amount is therefore the
    // same test as rebuilding the display and comparing its entire row sequence.
    internal static bool MatchesMoneyBasis(EstimateDocument source, IReadOnlyList<EstimateRow> positions,
        IReadOnlyList<EstimateRow> systems, bool roundRows, CancellationToken token, bool smrDiscount = false)
    {
        var fold = FoldMoney(source, positions, roundRows, token);
        var sums=fold.Sections;
        var children = ChildSums(systems, sums, token);
        if (children is not null || smrDiscount)
            foreach (var section in systems)
            {
                token.ThrowIfCancellationRequested();
                // Even where the displayed old header is not a guard, preserve overflow
                // refusal for the combination of own and child amounts.
                var expected = SectionAmount(section.SystemId, sums, children);
                if (smrDiscount && section.Amount != expected) return false;
            }
        return fold.Totals == source.Totals && (smrDiscount ? EstimateReader.Statistics(fold.Totals) : fold.Statistics) == source.Statistics;
    }

    private readonly record struct RowContribution(decimal Material, decimal Work, decimal WorkRows)
    {
        internal bool CanSumExactly => ExactDecimalSum.Fits(Material) && ExactDecimalSum.Fits(Work) && ExactDecimalSum.Fits(WorkRows);
    }

    private static RowContribution Contribution(EstimateRow row,bool roundRows)
    {
        var amount=row.Qty*row.Price;
        return new(roundRows?Money.Round2(amount):amount,row.Qty*(row.WorkPrice??0m),
            EstimateStatistics.IsWorkName(row.Name)?amount:0m);
    }

    private static EstimateStatistics Statistics(ContractTotals totals,decimal workRows)
    {
        var work=decimal.Round(workRows,2,MidpointRounding.ToEven);
        // With no named-work reclassification, the canonical reader keeps the
        // fixed SMR article verbatim (a stored sum can have fractional kopecks).
        // Do not round it again merely to validate or paint a partial edit.
        if(work==0m)return EstimateReader.Statistics(totals);
        return new(decimal.Round(totals.Materials-work,2,MidpointRounding.ToEven),
            decimal.Round(totals.Smr+work,2,MidpointRounding.ToEven),work);
    }

    private readonly record struct MoneyFold(Dictionary<int,decimal> Sections,ContractTotals Totals,EstimateStatistics Statistics,
        decimal MaterialRaw,decimal WorkRaw,decimal WorkRowsRaw,bool Exact);

    private static MoneyFold FoldMoney(EstimateDocument source,IReadOnlyList<EstimateRow> positions,
        bool roundRows,CancellationToken token,bool certifyExact=false)
    {
        token.ThrowIfCancellationRequested();
        var sums=new Dictionary<int,decimal>();
        decimal workPrice=0m,workRows=0m;
        bool exact=certifyExact&&positions.Count<=ExactDecimalSum.MaxContributions;
        foreach(var row in positions)
        {
            token.ThrowIfCancellationRequested();
            if(row.ParentPositionId is not null||row.OutOfKp)continue;
            var value=Contribution(row,roundRows);
            if(exact&&!value.CanSumExactly)exact=false;
            sums[row.SystemId]=sums.GetValueOrDefault(row.SystemId)+value.Material;
            workPrice+=value.Work;
            workRows+=value.WorkRows;
        }
        decimal material=sums.Values.Sum();
        var totals=Totals.FinishEstimateDeletePreview(source,material,workPrice,positions.Count);
        return new(sums,totals,Statistics(totals,workRows),material,workPrice,workRows,exact);
    }

    private static Dictionary<int,decimal>? ChildSums(IReadOnlyList<EstimateRow> rows,
        Dictionary<int,decimal> sums, CancellationToken token)
    {
        Dictionary<int,decimal>? children = null;
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (!row.IsSystem || row.ParentSystemId is not int parent) continue;
            children ??= new();
            children[parent] = children.GetValueOrDefault(parent) + sums.GetValueOrDefault(row.SystemId);
        }
        return children;
    }

    private static decimal SectionAmount(int id, Dictionary<int,decimal> sums, Dictionary<int,decimal>? children) =>
        sums.GetValueOrDefault(id) + (children?.GetValueOrDefault(id) ?? 0m);

    internal static EstimateDocument Calculate(EstimateDocument source, IReadOnlyList<EstimateRow> rows, bool roundRows,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var positions = rows.Where(r =>
        {
            token.ThrowIfCancellationRequested();
            return !r.IsSystem;
        }).ToArray();
        var fold=FoldMoney(source,positions,roundRows,token);
        var sums=fold.Sections;
        var childSums = ChildSums(rows, sums, token);
        var display = rows.Select(row =>
        {
            token.ThrowIfCancellationRequested();
            if (!row.IsSystem) return row;
            var amount = SectionAmount(row.SystemId, sums, childSums);
            return amount == row.Amount ? row : row with { Amount = amount };
        }).ToArray();
        // Keep stable numbering/sort keys until the authoritative SQL readback.
        return source with { Rows = display, PositionsInOrder = positions, Positions = positions.Length,
            Totals = fold.Totals, Statistics = fold.Statistics };
    }
}

public static partial class Totals
{
    internal static ContractTotals FinishEstimateDeletePreview(EstimateDocument source,
        decimal materials, decimal workPrice, int count) =>
        FinishContract(new ContractRow
        {
            Id = source.Totals.Id, Kind = source.Totals.Kind, Form = source.Form,
            VatRate = source.VatRate, SmrMode = source.SmrMode,
            SmrAmount = source.Totals.Smr, SmrPercent = source.SmrPercent,
            Transport = source.Totals.Transport, Pnr = source.Totals.Pnr,
            DiscountPercent = source.Totals.DiscountPercent
        }, source.VatTop, materials, workPrice,
        // Systems themselves are unchanged by position deletion; their rounded SMR stays fixed.
        source.Totals.Smr, count);
}
