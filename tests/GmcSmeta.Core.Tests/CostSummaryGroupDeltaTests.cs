using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class CostSummaryGroupDeltaTests
{
    private static CostSummaryRow Row(long id,decimal? cost,decimal sale,decimal? workCost=0m,decimal? workSale=0m)=>
        new(id,37,"Material","ea",2m,"Supplier",(cost??0m)*2m,sale*2m,(workCost??0m)*2m,(workSale??0m)*2m,
            cost is null,sale==0m,workCost is null,workSale is null,cost,sale,workCost,workSale,false,cost,false,false);

    private static SummaryGroupAccumulator Fold(IEnumerable<CostSummaryRow> rows)
    {
        var result=new SummaryGroupAccumulator();
        foreach(var row in rows)result.Add(row.MCost,row.MSell,row.WCost,row.WSell,row.UCost,row.UPrice,
            row.UWcost,row.UWsell,false,false,false,false,row.NoCost,row.NoPrice,row.NowCost,row.NowSell);
        return result;
    }

    private static CostSummaryGroupDelta? Build(IEnumerable<CostSummaryRow> rows)
    {
        var builder=new CostSummaryGroupDelta.Builder(37);
        foreach(var row in rows)builder.Add(row);
        return builder.Build();
    }

    private static void EqualGroup(SummaryGroupAccumulator expected,SummaryGroupAccumulator actual)
    {
        Assert.Equal((expected.MaterialCost,expected.MaterialSell,expected.WorkCost,expected.WorkSell),
            (actual.MaterialCost,actual.MaterialSell,actual.WorkCost,actual.WorkSell));
        Assert.Equal((expected.NoCost,expected.NoPrice,expected.NowCost,expected.NowSell),
            (actual.NoCost,actual.NoPrice,actual.NowCost,actual.NowSell));
        static (bool,decimal?) Uniform(SummaryGroupAccumulator.UniformPrice p)=>(p.IsUniform,p.Value);
        Assert.Equal(Uniform(expected.MaterialUnitCost),Uniform(actual.MaterialUnitCost));
        Assert.Equal(Uniform(expected.MaterialUnitSell),Uniform(actual.MaterialUnitSell));
        Assert.Equal(Uniform(expected.WorkUnitCost),Uniform(actual.WorkUnitCost));
        Assert.Equal(Uniform(expected.WorkUnitSell),Uniform(actual.WorkUnitSell));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(280)]
    [InlineData(616)]
    public void SameLargeSystemRetainsAThenBExactSumsUniformityNullZeroAndMissingFlags(int count)
    {
        var rows=Enumerable.Range(1,count).Select(id=>Row(id,id==1?0m:null,id==2?0m:3m,id==1?null:0m,id==2?null:0m)).ToArray();
        var original=Assert.IsType<CostSummaryGroupDelta>(Build(rows));
        var index=new CostMissingPriceIndex(rows);
        Assert.Equal(count,original.Count);
        Assert.False(original.Amounts.MaterialUnitCost.IsUniform); // NULL != actual zero
        Assert.False(original.Amounts.MaterialUnitSell.IsUniform);
        Assert.False(original.Amounts.WorkUnitCost.IsUniform);
        Assert.False(original.Amounts.WorkUnitSell.IsUniform);
        EqualGroup(Fold(rows),original.Amounts);
        var oldA=rows[0];var a=Row(oldA.Id,null,3m);
        var next=Assert.IsType<CostSummaryGroupDelta>(original.TryAdvance(oldA,a));
        var afterA=Assert.IsType<CostMissingPriceIndex>(index.TryAdvance(original,oldA,a));
        rows[0]=a;
        EqualGroup(Fold(rows),next.Amounts);
        Assert.True(next.Amounts.MaterialUnitCost.IsUniform);Assert.Null(next.Amounts.MaterialUnitCost.Value);
        Assert.True(next.Amounts.WorkUnitCost.IsUniform);Assert.Equal(0m,next.Amounts.WorkUnitCost.Value);
        Assert.False(next.Amounts.NowCost);Assert.True(next.Amounts.NoPrice);
        Assert.True(original.Contains(oldA));Assert.False(next.Contains(oldA));Assert.True(next.Contains(a));
        Assert.Null(next.TryAdvance(oldA,a));Assert.Null(next.TryAdvance(a with {},oldA));
        Assert.Null(afterA.TryAdvance(next,oldA,a));
        var oldB=rows[1];var b=Row(oldB.Id,null,3m);
        var combined=Assert.IsType<CostSummaryGroupDelta>(next.TryAdvance(oldB,b));
        var afterB=Assert.IsType<CostMissingPriceIndex>(afterA.TryAdvance(next,oldB,b));
        rows[1]=b;
        EqualGroup(Fold(rows),combined.Amounts);
        Assert.True(combined.Amounts.MaterialUnitSell.IsUniform);Assert.Equal(3m,combined.Amounts.MaterialUnitSell.Value);
        Assert.True(combined.Amounts.WorkUnitSell.IsUniform);Assert.Equal(0m,combined.Amounts.WorkUnitSell.Value);
        Assert.False(combined.Amounts.NoPrice);Assert.False(combined.Amounts.NowSell);
        Assert.Equal(0,afterB.CountAny(CostMissingPrice.MaterialPrice|CostMissingPrice.WorkSell));
        Assert.Equal(count,afterB.CountAny(CostMissingPrice.MaterialCost));
        Assert.Equal(1,index.CountAny(CostMissingPrice.MaterialPrice)); // original index immutable
        Assert.True(original.Amounts.NoPrice);
        foreach(CostMissingPrice mask in Enum.GetValues<CostMissingPrice>())
            Assert.Equal(new CostMissingPriceIndex(rows).Count(mask),afterB.Count(mask));

        var undoB=Assert.IsType<CostSummaryGroupDelta>(combined.TryAdvance(b,oldB));
        var backB=Assert.IsType<CostMissingPriceIndex>(afterB.TryAdvance(combined,b,oldB));
        rows[1]=oldB;
        EqualGroup(Fold(rows),undoB.Amounts);
        Assert.False(undoB.Amounts.MaterialUnitSell.IsUniform);
        Assert.True(backB.Includes(oldB.Id,CostMissingPrice.MaterialPrice));
        var undoA=Assert.IsType<CostSummaryGroupDelta>(undoB.TryAdvance(a,oldA));
        var backA=Assert.IsType<CostMissingPriceIndex>(backB.TryAdvance(undoB,a,oldA));
        rows[0]=oldA;
        EqualGroup(Fold(rows),undoA.Amounts);EqualGroup(original.Amounts,undoA.Amounts);
        Assert.False(undoA.Amounts.MaterialUnitCost.IsUniform);
        Assert.Equal(index.CountAny(CostMissingPrice.MaterialCost),backA.CountAny(CostMissingPrice.MaterialCost));
        Assert.False(backA.Includes(oldA.Id,CostMissingPrice.MaterialCost));
        Assert.Null(undoA.TryAdvance(oldA,oldA with {SystemId=38}));
        Assert.Null(undoA.TryAdvance(oldA,oldA with {Supplier="Peer"}));
        Assert.Null(undoA.TryAdvance(oldA,oldA with {MCost=1_000_000_000_000.01m}));
        Assert.Null(Build([oldA,oldA])); // duplicate physical membership
        Assert.Null(Build([oldA with {MCost=1_000_000_000_000.01m}]));
        Assert.Null(new CostMissingPriceIndex([oldA,oldA,oldB]).TryAdvance(undoA,oldA,a));
    }

    [Fact]
    public void CachedNativeSummaryBuildsAndAdvancesOneExactGroupWitnessForForwardJointInput()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App")))root=root.Parent;
        Assert.NotNull(root);
        string App(string file)=>File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App",file));
        var build=App("EstimateView.CostSummary.Projection.cs");
        Assert.Contains("removable?.Add(member)",build);
        Assert.Contains("var delta=removable?.Build()",build);
        Assert.Contains("delta?.Amounts ?? AccumulateSummaryGroup(records)",build);
        Assert.Contains("templates,delta",build);
        var projection=App("SummaryKpGroupProjection.cs");
        Assert.Contains("ReferenceEquals(mounted.LiveMembers,header.MemberIds)",projection);
        Assert.Contains("template.MemberIds",projection);
        Assert.Contains("Amounts, templates,Delta",projection);
        var forward=App("EstimateView.CostSummary.FinancialRoot.cs");
        Assert.Contains("CaptureMountedDelta(header)",forward);
        Assert.Contains("delta.TryAdvance(before,after)",forward);
        Assert.Contains("missing.TryAdvance(delta,before,after)",forward);
        var joint = forward[forward.IndexOf("private CrossSummaryJoint? PrepareCrossSummaryJoint",StringComparison.Ordinal)..
            forward.IndexOf("private sealed record SummaryFinancialRootOffer",StringComparison.Ordinal)];
        Assert.Contains("var prior=frame.Prefix;",joint);
        Assert.Contains("prior.View.Labels.ContainsKey(scope.Header) && !prior.View.Deltas.ContainsKey(scope.SystemId)",joint);
        Assert.Contains("scope=scope with {Delta=null}",joint);
        Assert.Contains("prior.Prepare(frame.Source,ticket",joint);
        Assert.Contains("PrepareCrossSummarySparse(view.Projection,next,scope,view.Labels,view.Missing,view.Deltas,default)",joint);
        Assert.Contains("SummaryRowWithGroupAmounts(scope.DetachedHeader with {},delta.Amounts,delta.Count)",forward);
        var publish=App("EstimateView.AddressedPurchaseCostTabs.cs");
        Assert.Contains("CrossSummaryHeaderCurrent(joint.Scope,SummaryGrid)",publish);
        Assert.Contains("ReferenceEquals(scope.MountedMembers,scope.Header.MemberIds)",forward);
        Assert.Contains("ReferenceEquals(scope.MountedGroups,_summaryPublishedKpGroups)",forward);
        Assert.Contains("ReferenceEquals(scope.MountedMembership,_summaryPublishedKpMembership)",forward);
        Assert.Contains("KpGroups=null,KpMembership=null",App("EstimateView.CostSummary.cs"));
        Assert.DoesNotContain("ReferenceEquals(baseline.KpGroups,groups)",forward);
        Assert.Contains("ReferenceEquals(_summaryPublishedAmounts,baseline.AmountSnapshot)",forward);
        Assert.Contains("ReferenceEquals(groups,member.Groups)",forward);
        Assert.Contains("member.Matches(MakeSummaryProjectionInput(data,_summarySearchIndex,_summaryLabels,options))",forward);
        Assert.Contains("joint.Frame.Owner() && ReferenceEquals(joint.Frame.Prefix,joint.Before)",publish);
        Assert.Contains("joint.After.Parent.Document.Totals,JointOwner)",publish);
        Assert.Contains("PublishCrossSummaryMoney(joint.After.View.Projection,joint.After.View.Missing,joint.After.View.Labels",publish);
    }
}
