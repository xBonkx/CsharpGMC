namespace GmcSmeta.Core.Domain;

/// <summary>Incremental, display-only financial projection for an ordinary stage
/// or computed remainder. Owned by the editor after the revision-fenced read.
/// Unsupported or inconsistent snapshots never produce a predicted total.</summary>
public sealed class StageFinancialPreview
{
    public sealed record Line(decimal Quantity, decimal Price, decimal WorkPrice);
    public sealed record Parent(string Mode, decimal Materials, decimal Smr,
        decimal Transport, decimal Pnr, bool Independent);

    private readonly TotalsContract _contract;
    private readonly bool _roundRows, _vatTop, _rest;
    private readonly Parent _parent;
    private readonly IReadOnlyDictionary<long, Line> _full;
    private readonly Dictionary<long, Line> _lines;
    private decimal _materials, _work;
    private bool _valid = true;

    private StageFinancialPreview(TotalsContract contract, bool roundRows, bool vatTop,
        bool rest, Parent parent, IReadOnlyDictionary<long, Line> full,
        Dictionary<long, Line> lines, decimal materials, decimal work)
    {
        _contract = contract;
        _roundRows = roundRows;
        _vatTop = vatTop;
        _rest = rest;
        _parent = parent;
        _full = full;
        _lines = lines;
        _materials = materials;
        _work = work;
    }

    public static StageFinancialPreview? TryCreate(TotalsContract contract, ContractTotals confirmed,
        bool roundRows, bool vatTop, bool rest, Parent parent,
        IReadOnlyDictionary<long, Line> full, IReadOnlyDictionary<long, Line> actual,
        IReadOnlyDictionary<long, decimal> expected)
    {
        // Linked system SMR depends on creation/deletion of actual system
        // trees. Keep those documents on the authoritative calculation.
        if (parent.Mode == "systems" || contract.SmrMode is not ("sum" or "percent" or "pos" or "") ||
            confirmed.Id != contract.Id || expected.Count != full.Count ||
            actual.Keys.Any(id => !full.ContainsKey(id))) return null;
        try
        {
            foreach (var (id, qty) in expected)
            {
                if (!full.TryGetValue(id, out var source) || qty < 0 ||
                    (qty > 0 && qty <= StageAllocationPresentation.Epsilon)) return null;
                if (qty == 0m)
                {
                    if (actual.ContainsKey(id)) return null;
                    continue;
                }
                if (!actual.TryGetValue(id, out var line) || line.Quantity != qty ||
                    (rest && (line.Price != source.Price || line.WorkPrice != source.WorkPrice))) return null;
            }
            var materials = actual.Values.Sum(l => StageMoneyAllocation.MaterialLine(l.Quantity, l.Price, roundRows));
            var work = actual.Values.Sum(l => l.Quantity * l.WorkPrice);
            var baseline = Totals.FinishStageQuantityPreview(contract, vatTop, materials, work, confirmed.Positions);
            if (baseline != confirmed) return null;
            return new(contract, roundRows, vatTop, rest, parent, full,
                actual.ToDictionary(x => x.Key, x => x.Value), materials, work);
        }
        catch (OverflowException) { return null; }
    }

    public decimal? Apply(long sourceId, decimal previousQuantity, decimal newQuantity)
    {
        if (!_valid) return null;
        try
        {
            if (!_full.TryGetValue(sourceId, out var source) || newQuantity < 0m ||
                (_rest && newQuantity > 0m && newQuantity <= StageAllocationPresentation.Epsilon))
                return Invalidate();
            var old = _lines.GetValueOrDefault(sourceId);
            if ((old?.Quantity ?? 0m) != previousQuantity) return Invalidate();
            // SQL SyncRestCore deliberately skips changes within epsilon.
            // Do not guess its physical row state for an ambiguous tiny change.
            if (_rest && old is not null && newQuantity > 0m &&
                old.Quantity != newQuantity &&
                StageAllocationCommandPolicy.MatchesQuantity(old.Quantity, newQuantity))
                return Invalidate();

            // Existing stage rows retain their own prices; a newly copied
            // stage row inherits full-KP rates. The remainder syncs source rates.
            var next = newQuantity == 0m ? null :
                (_rest ? source : old ?? source) with { Quantity = newQuantity };
            decimal Material(Line? line) => line is null ? 0m :
                StageMoneyAllocation.MaterialLine(line.Quantity, line.Price, _roundRows);
            decimal Work(Line? line) => line is null ? 0m : line.Quantity * line.WorkPrice;
            _materials += Material(next) - Material(old);
            _work += Work(next) - Work(old);
            if (next is null) _lines.Remove(sourceId);
            else _lines[sourceId] = next;

            var contract = _contract;
            if (!_parent.Independent)
            {
                var share = StageMoneyAllocation.Share(_parent.Materials, Money.Round2(_materials));
                contract = contract with
                {
                    SmrAmount = _parent.Mode == "sum"
                        ? StageMoneyAllocation.Proportional(_parent.Smr, share) : contract.SmrAmount,
                    Transport = StageMoneyAllocation.Proportional(_parent.Transport, share),
                    Pnr = StageMoneyAllocation.Proportional(_parent.Pnr, share)
                };
            }
            return Totals.FinishStageQuantityPreview(contract, _vatTop, _materials, _work, 0).Total;
        }
        catch (OverflowException) { return Invalidate(); }
    }

    private decimal? Invalidate()
    {
        _valid = false;
        return null;
    }
}

public static partial class Totals
{
    internal static ContractTotals FinishStageQuantityPreview(TotalsContract contract, bool vatTop,
        decimal materials, decimal work, int positions) =>
        FinishContract(new ContractRow
        {
            Id = contract.Id, Kind = contract.Kind, Form = contract.Form,
            VatRate = contract.VatRate, SmrMode = contract.SmrMode,
            SmrAmount = contract.SmrAmount, SmrPercent = contract.SmrPercent,
            Transport = contract.Transport, Pnr = contract.Pnr,
            DiscountPercent = contract.DiscountPercent
        }, vatTop, materials, work, 0m, positions);
}
