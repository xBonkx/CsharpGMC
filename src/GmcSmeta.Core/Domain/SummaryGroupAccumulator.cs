namespace GmcSmeta.Core.Domain;

/// <summary>One-pass summary amounts, missing flags and uniform unit prices.
/// No rounding or price substitution: the presentation layer retains its rules.</summary>
public struct SummaryGroupAccumulator
{
    public decimal MaterialCost { get; private set; }
    public decimal MaterialSell { get; private set; }
    public decimal WorkCost { get; private set; }
    public decimal WorkSell { get; private set; }
    public bool NoCost { get; private set; }
    public bool NoPrice { get; private set; }
    public bool NowCost { get; private set; }
    public bool NowSell { get; private set; }
    public UniformPrice MaterialUnitCost;
    public UniformPrice MaterialUnitSell;
    public UniformPrice WorkUnitCost;
    public UniformPrice WorkUnitSell;

    public void Add(decimal materialCost, decimal materialSell, decimal workCost, decimal workSell,
        decimal? unitCost, decimal? unitSell, decimal? workUnitCost, decimal? workUnitSell,
        bool unitCostDiff, bool unitSellDiff, bool workUnitCostDiff, bool workUnitSellDiff,
        bool noCost, bool noPrice, bool nowCost, bool nowSell)
    {
        MaterialCost += materialCost;
        MaterialSell += materialSell;
        WorkCost += workCost;
        WorkSell += workSell;
        NoCost |= noCost;
        NoPrice |= noPrice;
        NowCost |= nowCost;
        NowSell |= nowSell;
        MaterialUnitCost.Add(unitCost, unitCostDiff);
        MaterialUnitSell.Add(unitSell, unitSellDiff);
        WorkUnitCost.Add(workUnitCost, workUnitCostDiff);
        WorkUnitSell.Add(workUnitSell, workUnitSellDiff);
    }

    // A removable exact group witness already owns the four sums, flag
    // counts and uniform-price multiplicities. Keep the rendering contract
    // identical to the ordinary one-pass accumulator.
    internal static SummaryGroupAccumulator FromExact(decimal mc,decimal ms,decimal wc,decimal ws,
        bool noCost,bool noPrice,bool nowCost,bool nowSell,UniformPrice unitCost,UniformPrice unitSell,
        UniformPrice workUnitCost,UniformPrice workUnitSell) => new()
    {
        MaterialCost=mc,MaterialSell=ms,WorkCost=wc,WorkSell=ws,
        NoCost=noCost,NoPrice=noPrice,NowCost=nowCost,NowSell=nowSell,
        MaterialUnitCost=unitCost,MaterialUnitSell=unitSell,WorkUnitCost=workUnitCost,WorkUnitSell=workUnitSell
    };

    public struct UniformPrice
    {
        private bool _seen;
        private bool _mixed;
        private decimal? _value;
        public bool IsUniform => _seen && !_mixed;
        public decimal? Value => IsUniform ? _value : null;

        internal static UniformPrice FromExact(bool uniform,decimal? value) =>
            new() {_seen=true,_mixed=!uniform,_value=value};

        internal void Add(decimal? value, bool differs)
        {
            if (!_seen)
            {
                _value = value;
                _seen = true;
            }
            else if (_value != value) _mixed = true;
            _mixed |= differs;
        }
    }
}
