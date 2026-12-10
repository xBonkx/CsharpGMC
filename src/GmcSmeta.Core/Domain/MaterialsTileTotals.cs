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

    public sealed record GroupedCounts(
        (decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice) Total,
        IReadOnlyDictionary<long, (decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice)> BySystem);

    /// <summary>Calculate the overall and system-specific totals together, preserving
    /// row order, exact decimal contributions and the existing component/work rules.</summary>
    public static GroupedCounts CountBySystem(IEnumerable<CostMaterialsPosition> positions)
    {
        var total = new Accumulator();
        var systems = new Dictionary<long, Accumulator>();
        foreach (var p in positions)
        {
            var contribution = Contribution(p);
            total.Add(contribution);
            systems.TryGetValue(p.SystemId, out var group);
            group.Add(contribution);
            systems[p.SystemId] = group;
        }
        return new(total.Values, systems.ToDictionary(pair => pair.Key, pair => pair.Value.Values));
    }

    private struct Accumulator
    {
        public decimal Rev, Cost, Cov;
        public int Missing, NoPrice;
        public readonly (decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice) Values =>
            (Rev, Cost, Cov, Missing, NoPrice);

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
        return new Accumulator
        {
            Rev = revenue ? sell : 0m,
            Cost = cu is decimal unit ? unit * p.Qty : 0m,
            Cov = covered ? sell : 0m,
            Missing = !sub && cu is null && p.Price != 0m && !p.Work ? 1 : 0,
            NoPrice = !sub && p.Price == 0m ? 1 : 0,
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
