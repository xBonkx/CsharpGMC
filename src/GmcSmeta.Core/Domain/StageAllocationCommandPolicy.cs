namespace GmcSmeta.Core.Domain;

/// <summary>
/// Pure preparation and quantity rules for stage allocation commands.
/// SQL adapters retain revision, document identity, dependency checks and
/// transaction ownership. No database or UI dependencies.
/// </summary>
public static class StageAllocationCommandPolicy
{
    private const decimal Eps = 0.000001m;

    public static (decimal Quantity, string? Error) PrepareQuantity(
        long stageId, long sourceId, decimal quantity, string? formula)
    {
        if (stageId <= 0 || sourceId <= 0 || quantity < 0m || quantity > NumberText.MaxNumber)
            return (quantity, "Недопустимый этап, позиция или количество.");
        quantity = decimal.Round(quantity, 6);
        if (!string.IsNullOrEmpty(formula) &&
            (quantity <= Eps || NumberText.Parse(formula) is not decimal calculated ||
             decimal.Round(calculated, 6) != quantity || NumberText.FormulaText(formula) != formula))
            return (quantity, "Формула этапа должна давать указанное положительное количество.");
        return (quantity, null);
    }

    public static bool MatchesQuantity(decimal actual, decimal expected) =>
        Math.Abs(actual - expected) <= Eps;

    // Raw distribution may contain a negative rest. Only the computed rest
    // document clamps it; a transfer never silently removes over-allocation.
    public static decimal ComputedRest(decimal rawRest) =>
        Math.Max(0m, decimal.Round(rawRest, 6));

    public static bool HasTransferableRest(decimal rawRest) => rawRest > Eps;

    // Preserve the historic double arithmetic and three-decimal, away-from-zero
    // rounding of child quantities; zero/tiny source quantities keep the child.
    public static double ScaleChild(double childQuantity, decimal sourceQuantity, decimal newQuantity) =>
        sourceQuantity > Eps
            ? Math.Round(childQuantity * (double)newQuantity / (double)sourceQuantity, 3, MidpointRounding.AwayFromZero)
            : childQuantity;

    public static string? BatchInputError(long fullId, long? targetStageId,
        StageBatchPlanner.Action action, IReadOnlyCollection<long>? positionIds,
        IReadOnlyList<long>? expectedStageIds,
        IReadOnlyCollection<StageBatchPlanner.Snapshot>? expectedRows)
    {
        if (fullId <= 0 || positionIds is null || expectedRows is null ||
            expectedStageIds is null || positionIds.Count == 0 ||
            positionIds.Count > StageBatchPlanner.MaxPositions ||
            positionIds.Any(x => x <= 0) ||
            positionIds.Distinct().Count() != positionIds.Count ||
            expectedStageIds.Count > 1000 ||
            expectedStageIds.Distinct().Count() != expectedStageIds.Count ||
            expectedStageIds.Any(x => x <= 0) ||
            expectedRows.Count != positionIds.Count)
            return "Недопустимое выделение или список этапов.";

        if (action is not (StageBatchPlanner.Action.PutRemaining or
                            StageBatchPlanner.Action.ReturnSelected))
            return "Недопустимая массовая операция.";
        if (action == StageBatchPlanner.Action.PutRemaining &&
            (targetStageId is not long target || !expectedStageIds.Contains(target)))
            return "Выбранного этапа нет в загруженном КП.";
        if (action == StageBatchPlanner.Action.ReturnSelected && targetStageId is not null)
            return "Для возврата строк не выбирают конкретный этап.";
        return null;
    }
}
