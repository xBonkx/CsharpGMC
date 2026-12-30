using System.Globalization;

namespace GmcSmeta.Core.Domain;

/// <summary>
/// Presentation-only rules from Python ui/stage_mode.py for inline stage
/// columns. No provider, SQL mutation, or change to the full estimate.
/// </summary>
public static class StageAllocationPresentation
{
    public const decimal Epsilon = 0.000001m;
    public const string All = "all";
    public const string Undistributed = "undistributed";
    public const string Assigned = "assigned";
    public const string Overrun = "overrun";

    public static decimal Remaining(decimal full, IEnumerable<decimal> stages) =>
        full - stages.Sum();

    public static bool Matches(decimal remaining, IReadOnlyList<decimal> stages, string filter) =>
        filter switch
        {
            All => true,
            Undistributed => Math.Abs(remaining) > Epsilon,
            Assigned => stages.Any(x => x > Epsilon),
            Overrun => remaining < -Epsilon,
            _ => throw new ArgumentOutOfRangeException(nameof(filter))
        };

    public static string Qty(decimal value) =>
        Math.Abs(value) <= Epsilon ? "" : value.ToString("0.######", CultureInfo.GetCultureInfo("ru-RU"));

    public static string RemainingText(decimal value) =>
        Math.Abs(value) <= Epsilon ? "✓" : Qty(value);

    public static bool TryParseNonnegative(string? input, out decimal qty)
    {
        qty = 0m;
        if (string.IsNullOrWhiteSpace(input)) return true;
        var parsed = NumberText.Parse(input);
        if (parsed is null || parsed < 0m || parsed > NumberText.MaxNumber)
            return false;
        qty = decimal.Round(parsed.Value, 6, MidpointRounding.ToEven);
        return true;
    }

    public static bool NeedsOverrunConfirmation(decimal full, IReadOnlyList<decimal> current,
        int stageIndex, decimal requested)
    {
        if (stageIndex < 0 || stageIndex >= current.Count)
            throw new ArgumentOutOfRangeException(nameof(stageIndex));
        // The inline stage snapshot uses decimal[]. Preserve the original
        // ordered enumeration for other implementations of IReadOnlyList.
        decimal others;
        if (current is decimal[] values)
        {
            others = 0m;
            for (var index = 0; index < values.Length; index++)
                if (index != stageIndex) others += values[index];
        }
        else
            others = EnumeratedOtherStages(current, stageIndex);
        return requested - (full - others) > Epsilon;

        // Keep the captured LINQ predicate out of the array fast path.
        static decimal EnumeratedOtherStages(IReadOnlyList<decimal> stages, int selected) =>
            stages.Where((_, index) => index != selected).Sum();
    }

    /// <summary>Format one row once; final cell is the automatic remainder.</summary>
    public static IReadOnlyList<string> CellLabels(IReadOnlyList<decimal> stages, decimal remaining)
    {
        var result = new string[stages.Count + 1];
        for (var i = 0; i < stages.Count; i++) result[i] = Qty(stages[i]);
        result[^1] = RemainingText(remaining);
        return Array.AsReadOnly(result);
    }

    // A single accepted edit changes one stage and the remainder. Borrow only
    // labels already published for this snapshot; never chain display overlays.
    public static IReadOnlyList<string> CellLabels(IReadOnlyList<decimal> stages, decimal remaining,
        int changedIndex, IReadOnlyList<string>? previous)
    {
        if (previous is null || previous.Count != stages.Count + 1 || (uint)changedIndex >= stages.Count)
            return CellLabels(stages, remaining);
        var quantity = Qty(stages[changedIndex]);
        var rest = RemainingText(remaining);
        if (previous[changedIndex] == quantity && previous[^1] == rest) return previous;
        var labels = previous.ToArray();
        labels[changedIndex] = quantity;
        labels[^1] = rest;
        return Array.AsReadOnly(labels);
    }

    /// <summary>Index actual top-level allocation sources once per snapshot, preserving membership.</summary>
    public static ILookup<long, long> IndexSourcesBySystem(IEnumerable<(long SystemId, long SourceId)> rows) =>
        rows.ToLookup(row => row.SystemId, row => row.SourceId);

    public sealed record Metrics(IReadOnlyList<int> AssignedCounts, int UnassignedCount,
        int OverrunCount, decimal RemainingAmount);

    /// <summary>All card and remainder statistics in one pass over the snapshot.</summary>
    public static Metrics Summarize(int stageCount,
        IEnumerable<(decimal Price, decimal Remaining, IReadOnlyList<decimal> PerStage)> rows) =>
        SummarizeCore(stageCount, rows, null);

    // Per-stage amounts use FULL-KP unit prices, never stage SMR/VAT/discount totals.
    public static Metrics Summarize(int stageCount,
        IEnumerable<(decimal Price, decimal Remaining, IReadOnlyList<decimal> PerStage)> rows,
        out decimal[] allocationAmounts)
    {
        allocationAmounts = new decimal[stageCount];
        return SummarizeCore(stageCount, rows, allocationAmounts);
    }

    private static Metrics SummarizeCore(int stageCount,
        IEnumerable<(decimal Price, decimal Remaining, IReadOnlyList<decimal> PerStage)> rows,
        decimal[]? allocationAmounts)
    {
        var assigned = new int[stageCount];
        int unassigned = 0, overrun = 0;
        decimal amount = 0;
        foreach (var row in rows)
        {
            for (var i = 0; i < stageCount; i++)
            {
                var quantity = row.PerStage[i];
                if (quantity > Epsilon) assigned[i]++;
                if (allocationAmounts is not null) allocationAmounts[i] += quantity * row.Price;
            }
            if (Math.Abs(row.Remaining) > Epsilon) unassigned++;
            if (row.Remaining < -Epsilon) overrun++;
            amount += Math.Max(row.Remaining, 0m) * row.Price;
        }
        return new Metrics(Array.AsReadOnly(assigned), unassigned, overrun, amount);
    }

    public static decimal AmountOfRemaining(
        IEnumerable<(decimal Price, decimal Remaining)> rows) =>
        rows.Sum(row => Math.Max(row.Remaining, 0m) * row.Price);
}
