using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class AcceptedWarmArticleTotalsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ComposedClientHeaderUsesWarmTotalsWithoutOpeningSummary(bool vatTop)
    {
        var f=OwnTotalsBothClientReadbackTests.Publish(vatTop,"percent",3);
        var p=f.Write(SqlTotalsArticle.PnrAmount,30.12578m);
        var t=f.Write(SqlTotalsArticle.TransportAmount,7.23m);
        var s=f.Write(SqlTotalsArticle.SmrPercent,13.81875m);
        var before=p.Document!;
        var doc=new EstimateDocument(before.Id,"КП","КП","","",before.Form,before.VatRate,vatTop,false,"",1,before.Positions,[],[],before)
            {SmrMode="percent",SmrPercent=4.015m,RoundRows=true,Statistics=EstimateReader.Statistics(before)};
        var inputs=new[]{s,t,p}.Select(e=>e.Command.Intent.Changes.Single()).ToArray();
        var header=p.Before.ProjectPercentHeader(doc,inputs)!;
        var image=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.FromArticles(doc,p.Before,inputs,header));
        var read=new SqlServerCostTotals.OwnedTotals(f.Grid,f.Capture(f.Before),p.Published,p.Kinds,false){Document=before};
        var expected=f.Before.ToArray();
        foreach(var c in inputs)
        { Assert.True(SqlTotalsArticlePolicy.TryFind(c.Target.Field,out var a)); expected[(int)a]=c.Desired; }
        var result=Assert.IsType<CostTotalsData>(image.WarmArticleTotals(read,p.Published));
        Assert.True(f.Full(expected).Grid.SameTotals(result)); Assert.Same(f.Grid.Lines[0],result.Lines[0]);
        Assert.Equal(f.Grid.NoCost,result.NoCost);Assert.Null(read.Opening);

        var invisible=f.Before.ToArray();var ix=(int)SqlTotalsArticle.PnrAmount;
        invisible[ix]=SqlWriteValue.From(Math.BitIncrement((double)invisible[ix].Value!));
        Assert.True(f.Full(invisible).Grid.SameTotals(f.Grid));
        Assert.Null(image.WarmArticleTotals(read with {Original=f.Capture(invisible)},p.Published));
        Assert.Null(image.WarmArticleTotals(read with {Original=f.Capture(f.Before,locked:true)},p.Published));
        Assert.Null(image.WarmArticleTotals(read with {HistoryLost=true},p.Published));
        Assert.Null(image.WarmArticleTotals(read with {Cursor=f.End},p.Published));
        Assert.Null(image.WarmArticleTotals(read with {Totals=f.Grid with {Vat=f.Grid.Vat+1m}},p.Published));
    }
}
