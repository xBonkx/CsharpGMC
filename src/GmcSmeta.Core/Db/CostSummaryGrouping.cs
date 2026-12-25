using System.Collections.Immutable;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Grouping and ordering for the cost view. A group keeps member IDs so the
/// same action can be applied to every original row, without editing an aggregate.
/// No SQL, WPF or hidden mutation happens in this projection.
/// </summary>
public static class CostSummaryGrouping
{
    public sealed record Group(string Key, string Label, IReadOnlyList<CostSummaryRow> Rows,
        bool IsSystem, bool IsEmpty)
    {
        public IReadOnlyList<long> PositionIds => Rows.Select(r => r.Id).Distinct().ToList();
        public decimal MaterialPurchase => Rows.Sum(r => r.MCost);
        public decimal MaterialRetail => Rows.Sum(r => r.MSell);
        public decimal WorkPurchase => Rows.Sum(r => r.WCost);
        public decimal WorkRetail => Rows.Sum(r => r.WSell);
    }

    public static readonly string[] Modes = { "kp", "same", "sup", "sup_same" };
    public static readonly string[] Sorts =
        { "kp", "name", "cost_up", "cost_down", "costsum", "markup", "color" };

    private static int ColorSortOrder(string color) =>
        GmcSmeta.Core.Domain.RowColorPalette.Rank(color);

    private static IEnumerable<CostSummaryRow> Sort(IEnumerable<CostSummaryRow> rows, string sort) =>
        sort switch
        {
            "name" => rows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase),
            "cost_up" => rows.OrderBy(r => r.UCost is null ? 1 : 0)
                .ThenBy(r => r.UCost ?? 0m)
                .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase),
            "cost_down" => rows.OrderBy(r => r.UCost is null ? 1 : 0)
                .ThenByDescending(r => r.UCost ?? 0m)
                .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase),
            "costsum" => rows.OrderBy(r => r.UCost is null ? 1 : 0)
                .ThenByDescending(r => (r.UCost ?? 0m) * r.Qty),
            // Python cost_view._sort_key_now: markup asc; unpriced goes last.
            "markup" => rows.OrderBy(r => r.UCost is > 0m && r.UPrice != 0m ? 0 : 1)
                .ThenBy(r => r.UCost is > 0m && r.UPrice != 0m
                    ? r.UPrice / r.UCost.Value - 1m : 0m),
            "color" => rows.OrderBy(r => ColorSortOrder(r.CostColor)),
            _ => rows,
        };

    public static IReadOnlyList<Group> Build(CostSummaryData data, string mode, string sort)
    {
        if (!Modes.Contains(mode)) throw new ArgumentException("Unknown grouping.", nameof(mode));
        if (!Sorts.Contains(sort)) throw new ArgumentException("Unknown sorting.", nameof(sort));
        var rows = Sort(data.Rows, sort).ToArray();
        var result = new List<Group>();
        if (mode == "kp")
        {
            // Index once after sorting, preserving member order and empty
            // systems. Avoid scanning every position for every system.
            var bySystem = rows.ToLookup(r => r.SystemId);
            foreach (var sy in data.Systems)
            {
                var members = bySystem[sy.Id].ToArray();
                result.Add(new Group("sys:" + sy.Id, sy.Label, members, true, members.Length == 0));
            }
            return result;
        }

        if (mode == "same")
        {
            foreach (var g in rows.GroupBy(r => (r.Name, r.Unit)))
                result.Add(new Group("same:" + g.Key.Name + "|" + g.Key.Unit,
                    g.Key.Name + " · " + g.Key.Unit, g.ToArray(), false, false));
            return result;
        }

        foreach (var supplier in rows.GroupBy(r => r.Supplier ?? ""))
        {
            var supplierName = supplier.Key.Length == 0 ? "Без поставщика" : supplier.Key;
            if (mode == "sup")
            {
                result.Add(new Group("sup:" + supplier.Key, supplierName,
                    supplier.ToArray(), false, false));
                continue;
            }
            foreach (var g in supplier.GroupBy(r => (r.Name, r.Unit)))
                result.Add(new Group("sup_same:" + supplier.Key + "|" + g.Key.Name + "|" + g.Key.Unit,
                    supplierName + " · " + g.Key.Name + " · " + g.Key.Unit,
                    g.ToArray(), false, false));
        }
        return result;
    }
}


// Native, reversible aggregate for one exact physical KP system membership.
// It is built beside the normal projection, never by scanning mounted WPF
// rows. Each successful numeric overlay receives a new private postimage;
// the original native rows and the four histograms remain immutable.
internal sealed class CostSummaryGroupDelta
{
    private readonly record struct UnitKey(bool HasValue,decimal Value)
    {
        internal static UnitKey Of(decimal? value)=>new(value.HasValue,value.GetValueOrDefault());
        internal decimal? Price=>HasValue?Value:null;
    }

    private readonly ImmutableDictionary<long,CostSummaryRow> members;
    private readonly ImmutableDictionary<UnitKey,int> materialCost,materialSell,workCost,workSell;
    private readonly int noCost,noPrice,nowCost,nowSell;
    internal SummaryGroupAccumulator Amounts { get; }
    internal int Count=>members.Count;

    private CostSummaryGroupDelta(ImmutableDictionary<long,CostSummaryRow> members,
        ImmutableDictionary<UnitKey,int> materialCost,ImmutableDictionary<UnitKey,int> materialSell,
        ImmutableDictionary<UnitKey,int> workCost,ImmutableDictionary<UnitKey,int> workSell,
        int noCost,int noPrice,int nowCost,int nowSell,SummaryGroupAccumulator amounts)
    {
        this.members=members;this.materialCost=materialCost;this.materialSell=materialSell;
        this.workCost=workCost;this.workSell=workSell;
        this.noCost=noCost;this.noPrice=noPrice;this.nowCost=nowCost;this.nowSell=nowSell;Amounts=amounts;
    }

    internal bool Contains(long id)=>members.ContainsKey(id);
    internal bool Contains(CostSummaryRow row)=>members.TryGetValue(row.Id,out var prior)&&ReferenceEquals(prior,row);
    private static SummaryGroupAccumulator.UniformPrice Uniform(ImmutableDictionary<UnitKey,int> prices)=>
        prices.Count==1?SummaryGroupAccumulator.UniformPrice.FromExact(true,prices.Single().Key.Price):
            SummaryGroupAccumulator.UniformPrice.FromExact(false,null);

    private static bool SameUniform(SummaryGroupAccumulator.UniformPrice a,SummaryGroupAccumulator.UniformPrice b)=>
        a.IsUniform==b.IsUniform && a.Value==b.Value;

    internal sealed class Builder(long systemId)
    {
        private readonly ImmutableDictionary<long,CostSummaryRow>.Builder rows=ImmutableDictionary.CreateBuilder<long,CostSummaryRow>();
        private readonly ImmutableDictionary<UnitKey,int>.Builder mc=ImmutableDictionary.CreateBuilder<UnitKey,int>();
        private readonly ImmutableDictionary<UnitKey,int>.Builder ms=ImmutableDictionary.CreateBuilder<UnitKey,int>();
        private readonly ImmutableDictionary<UnitKey,int>.Builder wc=ImmutableDictionary.CreateBuilder<UnitKey,int>();
        private readonly ImmutableDictionary<UnitKey,int>.Builder ws=ImmutableDictionary.CreateBuilder<UnitKey,int>();
        private bool exact=true;
        private SummaryGroupAccumulator amounts;
        private int nc,np,nwc,nws;

        internal void Add(CostSummaryRow row)
        {
            if(!exact)return;
            if(row.Id<=0 || row.SystemId!=systemId || rows.Count>=ExactDecimalSum.MaxContributions ||
                rows.ContainsKey(row.Id) || !CostSummaryAmounts.Fits(row))
            {exact=false;return;}
            rows.Add(row.Id,row);
            amounts.Add(row.MCost,row.MSell,row.WCost,row.WSell,row.UCost,row.UPrice,row.UWcost,row.UWsell,
                false,false,false,false,row.NoCost,row.NoPrice,row.NowCost,row.NowSell);
            Add(mc,row.UCost);Add(ms,row.UPrice);Add(wc,row.UWcost);Add(ws,row.UWsell);
            nc+=row.NoCost?1:0;np+=row.NoPrice?1:0;nwc+=row.NowCost?1:0;nws+=row.NowSell?1:0;
        }

        private static void Add(ImmutableDictionary<UnitKey,int>.Builder map,decimal? value)
        {
            var key=UnitKey.Of(value);
            map[key]=map.TryGetValue(key,out var count)?count+1:1;
        }

        // The exact native rows own the canonical accumulator in the same visit.
        // If a member is unsafe, the caller retains the original sorted fold.
        internal CostSummaryGroupDelta? Build()
        {
            if(!exact || rows.Count==0 || amounts.NoCost!=(nc>0) || amounts.NoPrice!=(np>0) ||
                amounts.NowCost!=(nwc>0) || amounts.NowSell!=(nws>0))return null;
            var costs=mc.ToImmutable();var sales=ms.ToImmutable();var works=wc.ToImmutable();var workSales=ws.ToImmutable();
            if(!SameUniform(amounts.MaterialUnitCost,Uniform(costs)) ||
                !SameUniform(amounts.MaterialUnitSell,Uniform(sales)) ||
                !SameUniform(amounts.WorkUnitCost,Uniform(works)) ||
                !SameUniform(amounts.WorkUnitSell,Uniform(workSales)))return null;
            return new(rows.ToImmutable(),costs,sales,works,workSales,nc,np,nwc,nws,amounts);
        }
    }

    private static ImmutableDictionary<UnitKey,int> Replace(ImmutableDictionary<UnitKey,int> prices,decimal? old,decimal? next)
    {
        var before=UnitKey.Of(old);var after=UnitKey.Of(next);
        if(before==after)return prices;
        var count=prices[before];
        if(count==1)prices=prices.Remove(before);else prices=prices.SetItem(before,count-1);
        return prices.SetItem(after,prices.GetValueOrDefault(after)+1);
    }

    private static int Flag(int count,bool before,bool after)=>count-(before?1:0)+(after?1:0);

    // One/two mixed financial intents can touch the same root repeatedly;
    // only the exact prior row reference in this witness may be replaced.
    // Unknown membership, unsafe decimal magnitude and edited group identity
    // fall back instead of painting a speculative header.
    internal CostSummaryGroupDelta? TryAdvance(CostSummaryRow before,CostSummaryRow after)
    {
        if(!Contains(before) || before.Id!=after.Id || before.SystemId!=after.SystemId ||
            before.Name!=after.Name || before.Unit!=after.Unit || before.Supplier!=after.Supplier ||
            before.Work!=after.Work || before.Kids!=after.Kids || before.Fact!=after.Fact ||
            before.NativeProcurementId!=after.NativeProcurementId || before.ProcurementIdentityKnown!=after.ProcurementIdentityKnown ||
            !CostSummaryAmounts.Fits(after))return null;
        if(ReferenceEquals(before,after))return this;
        var mc=Replace(materialCost,before.UCost,after.UCost);
        var ms=Replace(materialSell,before.UPrice,after.UPrice);
        var wc=Replace(workCost,before.UWcost,after.UWcost);
        var ws=Replace(workSell,before.UWsell,after.UWsell);
        var nc=Flag(noCost,before.NoCost,after.NoCost);var np=Flag(noPrice,before.NoPrice,after.NoPrice);
        var nwc=Flag(nowCost,before.NowCost,after.NowCost);var nws=Flag(nowSell,before.NowSell,after.NowSell);
        var amounts=SummaryGroupAccumulator.FromExact(Amounts.MaterialCost-before.MCost+after.MCost,
            Amounts.MaterialSell-before.MSell+after.MSell,Amounts.WorkCost-before.WCost+after.WCost,
            Amounts.WorkSell-before.WSell+after.WSell,nc>0,np>0,nwc>0,nws>0,
            Uniform(mc),Uniform(ms),Uniform(wc),Uniform(ws));
        return new(members.SetItem(before.Id,after),mc,ms,wc,ws,nc,np,nwc,nws,amounts);
    }
}
