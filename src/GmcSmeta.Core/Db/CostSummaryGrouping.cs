using System.Collections.Immutable;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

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
