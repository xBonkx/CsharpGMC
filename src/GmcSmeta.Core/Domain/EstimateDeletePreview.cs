namespace GmcSmeta.Core.Domain;

/// <summary>A display-only projection from one confirmed snapshot. Never a SQL receipt.</summary>
public static class EstimateDeletePreview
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
        originalIds.ExceptWith(hidden.PositionsInOrder.Select(row => row.Id));
        return (originalIds.Count, originalIds.Count(currentIds.Contains));
    }

    // The edit/delete planners have already partitioned and checked these exact rows.
    // Flat sections only add zero to their own subtotal; no parent header needs deriving.
    // Nested headers retain the full calculation (including checked decimal overflow).
    internal static bool MatchesMoneyBasis(EstimateDocument source, IReadOnlyList<EstimateRow> positions,
        IReadOnlyList<EstimateRow> systems, bool roundRows, CancellationToken token)
    {
        foreach (var section in systems)
        {
            token.ThrowIfCancellationRequested();
            if (section.ParentSystemId is null) continue;
            var full = Calculate(source, source.Rows, roundRows, token);
            return full.Totals == source.Totals && full.Statistics == source.Statistics;
        }
        var (_, totals, statistics) = FoldMoney(source, positions, roundRows, token);
        return totals == source.Totals && statistics == source.Statistics;
    }

    private static (Dictionary<int,decimal> Sections, ContractTotals Totals, EstimateStatistics Statistics) FoldMoney(
        EstimateDocument source, IReadOnlyList<EstimateRow> positions, bool roundRows, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var sums = new Dictionary<int, decimal>();
        decimal workPrice = 0m, workRows = 0m;
        foreach (var row in positions)
        {
            token.ThrowIfCancellationRequested();
            if (row.ParentPositionId is not null || row.OutOfKp) continue;
            var amount = row.Qty * row.Price;
            sums[row.SystemId] = sums.GetValueOrDefault(row.SystemId) + (roundRows ? Money.Round2(amount) : amount);
            workPrice += row.Qty * (row.WorkPrice ?? 0m);
            if (EstimateStatistics.IsWorkName(row.Name)) workRows += amount;
        }
        var totals = Totals.FinishEstimateDeletePreview(source, sums.Values.Sum(), workPrice, positions.Count);
        var work = decimal.Round(workRows, 2, MidpointRounding.ToEven);
        var statistics = new EstimateStatistics(decimal.Round(totals.Materials - work, 2, MidpointRounding.ToEven),
            decimal.Round(totals.Smr + work, 2, MidpointRounding.ToEven), work);
        return (sums, totals, statistics);
    }

    internal static EstimateDocument Calculate(EstimateDocument source, IReadOnlyList<EstimateRow> rows, bool roundRows,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var positions = rows.Where(r =>
        {
            token.ThrowIfCancellationRequested();
            return !r.IsSystem;
        }).ToArray();
        var (sums, totals, statistics) = FoldMoney(source, positions, roundRows, token);
        var childSums = new Dictionary<int, decimal>();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.IsSystem && row.ParentSystemId is int parent)
                childSums[parent] = childSums.GetValueOrDefault(parent) + sums.GetValueOrDefault(row.SystemId);
        }
        var display = rows.Select(row =>
        {
            token.ThrowIfCancellationRequested();
            if (!row.IsSystem) return row;
            var amount = sums.GetValueOrDefault(row.SystemId) + childSums.GetValueOrDefault(row.SystemId);
            return amount == row.Amount ? row : row with { Amount = amount };
        }).ToArray();
        // Keep stable numbering/sort keys until the authoritative SQL readback.
        return source with { Rows = display, PositionsInOrder = positions, Positions = positions.Length,
            Totals = totals, Statistics = statistics };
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
