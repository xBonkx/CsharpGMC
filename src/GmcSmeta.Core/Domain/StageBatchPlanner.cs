namespace GmcSmeta.Core.Domain;

/// <summary>
/// Pure stage-mode selection planner (Python stage_mode.picked / put_rest /
/// take_out_all). It plans changes without mutating the source KP or SQL.
/// The SQL writer must independently recheck stage membership and all
/// quantities under one SERIALIZABLE transaction before using a plan.
/// </summary>
public static class StageBatchPlanner
{
    public enum Action { PutRemaining, ReturnSelected }

    public sealed record Snapshot(long PositionId, decimal FullQty, decimal Remaining,
        IReadOnlyList<decimal> PerStage);

    public sealed record Change(long PositionId, int StageIndex,
        decimal Before, decimal After);

    private const decimal Eps = StageAllocationPresentation.Epsilon;
    public const int MaxPositions = 10000;

    /// <summary>
    /// Only positive residual is transferred. A negative residual represents
    /// an existing over-allocation and must not silently *remove* a quantity
    /// when the user explicitly asked to put the remaining volume into a stage.
    /// </summary>
    public static IReadOnlyList<Change> Plan(
        IReadOnlyCollection<Snapshot> rows, IReadOnlyCollection<long> selected,
        int stageCount, Action action, int targetIndex = -1) =>
        Plan(rows, selected, stageCount, action, targetIndex, null);

    // The scoped caller can check its existing whole-intent budget before
    // each change is added. Legacy preview uses the same planner without it.
    internal static IReadOnlyList<Change> Plan(
        IReadOnlyCollection<Snapshot> rows, IReadOnlyCollection<long> selected,
        int stageCount, Action action, int targetIndex, System.Action<long>? beforeChange)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(selected);
        if (stageCount < 0 || stageCount > 1000)
            throw new ArgumentOutOfRangeException(nameof(stageCount));
        var aligned = beforeChange is null ? AlignedRows(rows, selected) : null;
        if (aligned is null && (selected.Count == 0 || selected.Count > MaxPositions ||
            selected.Any(x => x <= 0) || selected.Distinct().Count() != selected.Count))
            throw new ArgumentException("Выбери реальные позиции без повторений (не больше 10 000).",
                nameof(selected));
        if (action is not (Action.PutRemaining or Action.ReturnSelected))
            throw new ArgumentOutOfRangeException(nameof(action));
        if (action == Action.PutRemaining && (targetIndex < 0 || targetIndex >= stageCount))
            throw new ArgumentOutOfRangeException(nameof(targetIndex));

        Dictionary<long, Snapshot>? all = null;
        IEnumerable<long> ordered;
        if (aligned is null)
        {
            var indexed = rows.ToDictionary(r => r.PositionId);
            if (selected.Any(id => !indexed.ContainsKey(id)))
                throw new InvalidOperationException("Состав выделенных строк изменился. Обнови смету.");
            all = indexed;
            ordered = selected.OrderBy(x => x);
        }
        else ordered = selected;

        var changes = new List<Change>();
        void AddChange(long id, int index, decimal before, decimal after)
        {
            beforeChange?.Invoke(id);
            changes.Add(new Change(id, index, before, after));
        }
        var rowIndex = 0;
        foreach (var id in ordered)
        {
            var row = aligned is not null ? aligned[rowIndex++] : all![id];
            if (row.PerStage is null || row.PerStage.Count != stageCount ||
                row.FullQty < 0 || row.PerStage.Any(q => q < 0))
                throw new InvalidOperationException("Ошибка количества или состава этапов.");

            if (action == Action.PutRemaining)
            {
                if (row.Remaining <= Eps) continue;
                var current = row.PerStage[targetIndex];
                var updated = decimal.Round(current + row.Remaining, 6,
                    MidpointRounding.ToEven);
                if (updated > NumberText.MaxNumber)
                    throw new InvalidOperationException("Количество выходит за допустимый предел.");
                if (updated - current > Eps)
                    AddChange(id, targetIndex, current, updated);
            }
            else
            {
                for (var i = 0; i < stageCount; i++)
                {
                    var current = row.PerStage[i];
                    if (current > Eps)
                        AddChange(id, i, current, 0m);
                }
            }
        }
        return changes;
    }

    // The WPF selection is already sorted and its snapshot is assembled in
    // precisely that order. Prove the concrete selected-only arrays rather
    // than rebuilding membership, a row dictionary and the same sort. Any
    // unfamiliar representation or failed proof uses the original planner.
    private static Snapshot[]? AlignedRows(IReadOnlyCollection<Snapshot> rows,
        IReadOnlyCollection<long> selected)
    {
        if (rows is not Snapshot[] aligned || selected is not long[] ids ||
            ids.Length == 0 || ids.Length > MaxPositions || aligned.Length != ids.Length)
            return null;
        long previous = 0;
        for (var i = 0; i < ids.Length; i++)
        {
            var id = ids[i];
            // Custom quantity collections can have observable enumeration
            // behavior. Only use the direct path for the native array shape.
            if (id <= previous || aligned[i] is not { PerStage: decimal[] } row || row.PositionId != id)
                return null;
            previous = id;
        }
        return aligned;
    }

    /// <summary>
    /// All selected positions must exist and match the client's full-precision
    /// snapshot, including allocations in *other* stages and the remainder.
    /// A mismatch blocks the whole batch rather than saving a subset.
    /// </summary>
    public static bool Matches(IReadOnlyCollection<Snapshot> expected,
        IReadOnlyCollection<Snapshot> actual, IReadOnlyCollection<long> selected,
        int stageCount)
    {
        if (expected is null || actual is null || selected is null ||
            selected.Count == 0 || selected.Count > MaxPositions ||
            selected.Distinct().Count() != selected.Count)
            return false;
        var wanted = selected.ToHashSet();
        if (wanted.Any(x => x <= 0) ||
            expected.Count != wanted.Count ||
            expected.Select(x => x.PositionId).Distinct().Count() != expected.Count ||
            expected.Any(x => !wanted.Contains(x.PositionId)))
            return false;

        var present = actual.Where(x => wanted.Contains(x.PositionId)).ToArray();
        if (present.Length != wanted.Count ||
            present.Select(x => x.PositionId).Distinct().Count() != present.Length)
            return false;
        var known = expected.ToDictionary(x => x.PositionId);
        foreach (var current in present)
        {
            var prev = known[current.PositionId];
            if (prev.PerStage is null || current.PerStage is null ||
                prev.PerStage.Count != stageCount ||
                current.PerStage.Count != stageCount ||
                Math.Abs(prev.FullQty - current.FullQty) > Eps ||
                Math.Abs(prev.Remaining - current.Remaining) > Eps)
                return false;
            for (var i = 0; i < stageCount; i++)
                if (Math.Abs(prev.PerStage[i] - current.PerStage[i]) > Eps)
                    return false;
        }
        return true;
    }
}
