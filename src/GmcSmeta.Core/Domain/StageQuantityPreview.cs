using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Display-only allocation preview; source rows remain immutable.
/// Every accepted command retains its pre-edit quantity and raw remainder
/// for the existing serializable SQL guards.</summary>
public static class StageQuantityPreview
{
    public sealed record Change(SqlServerStages.StageTableRow Row, decimal PreviousQuantity,
        decimal PreviousRest, decimal Quantity, string? Formula);

    // Native stage capture publishes List<Allocation>.AsReadOnly(). The hot
    // admission comparison needs only display values by stage, not a second
    // dictionary for every unassigned/single-stage root. Multi-stage and
    // unfamiliar collections retain the original duplicate-checking map.
    internal readonly struct DisplayAllocationValues
    {
        private readonly Dictionary<long, decimal>? _many;
        private readonly long _singleStage;
        private readonly decimal _singleAmount;

        internal DisplayAllocationValues(IReadOnlyList<SqlStageAllocationCommand.Allocation> allocations)
        {
            this = default;
            if (!(allocations is SqlStageAllocationCommand.Allocation[] ||
                  allocations?.GetType() == typeof(System.Collections.ObjectModel.ReadOnlyCollection<SqlStageAllocationCommand.Allocation>)))
            {
                _many = allocations!.ToDictionary(q => q.Stage, DisplayQuantity);
                return;
            }
            var count = allocations!.Count;
            if (count is < 0 or > 1)
            {
                _many = allocations.ToDictionary(q => q.Stage, DisplayQuantity);
                return;
            }
            // ToDictionary also returns an empty map for a known zero count.
            if (count == 0) return;
            using var enumerator = allocations.GetEnumerator();
            if (!enumerator.MoveNext()) return;
            var first = enumerator.Current;
            var stage = first.Stage;
            var amount = DisplayQuantity(first);
            if (!enumerator.MoveNext())
            {
                _singleStage = stage;
                _singleAmount = amount;
                return;
            }
            // An unusual read-only wrapper can disagree with its Count. Do
            // not silently omit extra entries or their duplicate/value errors.
            var map = new Dictionary<long, decimal> { [stage] = amount };
            do
            {
                var item = enumerator.Current;
                map.Add(item.Stage, DisplayQuantity(item));
            }
            while (enumerator.MoveNext());
            _many = map;
        }

        private static decimal DisplayQuantity(SqlStageAllocationCommand.Allocation allocation) =>
            allocation.Quantity.Value is double value ? Money.FromDouble(value) : 0m;

        internal decimal GetValueOrDefault(long stage) => _many is { } many
            ? many.GetValueOrDefault(stage) : _singleStage == stage ? _singleAmount : 0m;
    }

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
            var values = new decimal[source.PerStage.Length];
            var formulas = new string[values.Length];
            var old = source.PerStage[index];
            decimal total = 0m;
            // Build the independent projected vectors and their sum in the
            // original stage order. Do not derive rest from a rounded delta.
            for (var i = 0; i < values.Length; i++)
            {
                var previousFormula = source.StageFormulas.ElementAtOrDefault(i) ?? "";
                values[i] = i == index ? stored : source.PerStage[i];
                formulas[i] = i == index ? (stored == 0m ? "" : formula ?? "") : previousFormula;
                total += values[i];
            }
            return new(source with
            {
                PerStage = values,
                Rest = source.Qty - total,
                StageFormulas = Array.AsReadOnly(formulas)
            }, old, source.Rest, prepared.Quantity, formula);
        }
        catch (OverflowException) { return null; }
    }

    /// <summary>
    /// Numeric group display, aggregated in original member order. A confirmed
    /// local display owner may advance one stage plus the remainder without
    /// traversing the member graph. This is not a financial or SQL receipt.
    /// </summary>
    public sealed class GroupProjection(int stageCount)
    {
        private readonly decimal[] _values = new decimal[stageCount];
        private decimal _remaining;
        private decimal _absoluteBudget;
        private bool _exact = true;
        public bool HasMember { get; private set; }
        public bool Overrun => HasMember && _remaining < -StageAllocationPresentation.Epsilon;

        // Quantities projected from SQL have six decimals. Only allow delta
        // arithmetic when every addition at that scale (including the old
        // member-order sums and intermediate subtraction) is exactly representable.
        // Leave considerable headroom below decimal's 96-bit coefficient.
        private const decimal ExactBudget = 1_000_000_000_000_000_000_000m;
        private static bool Track(decimal value, ref decimal budget)
        {
            if (decimal.Round(value, 6) != value || Math.Abs(value) > ExactBudget - budget)
                return false;
            budget += Math.Abs(value);
            return true;
        }

        public void Add(SqlServerStages.StageTableRow source)
        {
            HasMember = true;
            for (var i = 0; i < _values.Length; i++)
            {
                var value = source.PerStage[i];
                _values[i] += value;
                if (_exact) _exact = Track(value, ref _absoluteBudget);
            }
            _remaining += source.Rest;
            if (_exact) _exact = Track(source.Rest, ref _absoluteBudget);
        }

        public bool TryAdvance(int index, Change change)
        {
            if (!_exact || !HasMember || (uint)index >= _values.Length ||
                change.Row.PerStage.Length != _values.Length)
                return false;
            // Pessimistic magnitude budget: no requirement to reconstruct the
            // old sum of absolute values or assume a nonnegative remainder.
            var budget = _absoluteBudget;
            var quantity = change.Row.PerStage[index];
            var remaining = change.Row.Rest;
            if (!Track(change.PreviousQuantity, ref budget) || !Track(quantity, ref budget) ||
                !Track(change.PreviousRest, ref budget) || !Track(remaining, ref budget))
                return false;
            _values[index] += quantity - change.PreviousQuantity;
            _remaining += remaining - change.PreviousRest;
            _absoluteBudget = budget;
            return true;
        }

        public IReadOnlyList<string> Labels() =>
            StageAllocationPresentation.CellLabels(_values, _remaining);

        public IReadOnlyList<string> Labels(int changedIndex, IReadOnlyList<string>? previous) =>
            StageAllocationPresentation.CellLabels(_values, _remaining, changedIndex, previous);
    }

    // These are allocations at FULL-KP unit prices, not stage document totals
    // (which may have different rates, SMR, discounts, VAT and rounding).
    public static decimal[] AllocationAmounts(int stageCount,
        IEnumerable<SqlServerStages.StageTableRow> rows)
    {
        StageAllocationPresentation.Summarize(stageCount,
            rows.Select(row => (row.Price, 0m, (IReadOnlyList<decimal>)row.PerStage)), out var amounts);
        return amounts;
    }
}
