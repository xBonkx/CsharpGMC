using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Display-only allocation preview; source rows remain immutable.
/// Every accepted command retains its pre-edit quantity and raw remainder
/// for the existing serializable SQL guards.</summary>
public static class StageQuantityPreview
{
    public sealed record Change(SqlServerStages.StageTableRow Row, decimal PreviousQuantity,
        decimal PreviousRest, decimal Quantity, string? Formula);

    public static Change? TryApply(SqlServerStages.StageTableRow source, int index,
        long stageId, decimal quantity, string? formula)
    {
        if (index < 0 || index >= source.PerStage.Length ||
            source.PerStage.Any(q => q < 0m)) return null;
        var prepared = StageAllocationCommandPolicy.PrepareQuantity(stageId, source.SrcId, quantity, formula);
        if (prepared.Error is not null) return null;
        try
        {
            var rest = StageAllocationPresentation.Remaining(source.Qty, source.PerStage);
            if (!StageAllocationCommandPolicy.MatchesQuantity(rest, source.Rest)) return null;
            // SQL deletes quantities at/below epsilon and stores the other values as FLOAT.
            var stored = prepared.Quantity <= StageAllocationPresentation.Epsilon
                ? 0m : Money.FromDouble((double)prepared.Quantity);
            var values = (decimal[])source.PerStage.Clone();
            var formulas = Enumerable.Range(0, values.Length)
                .Select(i => source.StageFormulas.ElementAtOrDefault(i) ?? "").ToArray();
            var old = values[index];
            values[index] = stored;
            formulas[index] = stored == 0m ? "" : formula ?? "";
            return new(source with
            {
                PerStage = values,
                Rest = StageAllocationPresentation.Remaining(source.Qty, values),
                StageFormulas = Array.AsReadOnly(formulas)
            }, old, source.Rest, prepared.Quantity, formula);
        }
        catch (OverflowException) { return null; }
    }

    // These are allocations at FULL-KP unit prices, not stage document totals
    // (which may have different rates, SMR, discounts, VAT and rounding).
    public static decimal[] AllocationAmounts(int stageCount,
        IEnumerable<SqlServerStages.StageTableRow> rows)
    {
        var amounts = new decimal[stageCount];
        foreach (var row in rows)
            for (var i = 0; i < stageCount; i++)
                amounts[i] += row.PerStage[i] * row.Price;
        return amounts;
    }
}
