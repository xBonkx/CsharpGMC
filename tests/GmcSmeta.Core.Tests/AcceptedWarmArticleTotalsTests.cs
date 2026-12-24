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
    public static IEnumerable<object[]> DirectExpenseCases =>
        SqlTotalsArticlePolicy.Articles.Where(a=>SqlTotalsArticlePolicy.ExpenseLine(a) is not null)
            .SelectMany(a=>new[] {true,false}.SelectMany(vat=>new[]{new object[]{a,vat,false},new object[]{a,vat,true}}));

    [Theory]
    [MemberData(nameof(DirectExpenseCases))]
    public void OwnExpenseKeepsClientTotalAndUpdatesSameWarmCostLine(SqlTotalsArticle kind,bool vatTop,bool clear)
    {
        var f=OwnTotalsBothClientReadbackTests.Publish(vatTop,"sum",1);
        var expense=f.Write(kind,clear ? null : 27.1256m); var key=SqlTotalsArticlePolicy.ExpenseLine(kind)!;
        var before=expense.Document!;
        var doc=new EstimateDocument(before.Id,"КП","КП","","",before.Form,before.VatRate,vatTop,false,"",1,before.Positions,[],[],before)
            {SmrMode="sum",RoundRows=true,Statistics=EstimateReader.Statistics(before)};
        var image=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.FromArticles(doc,expense.Before,expense.Command.Intent.Changes));
        var read=new SqlServerCostTotals.OwnedTotals(f.Grid,f.Capture(f.Before),expense.Published,expense.Kinds,false){Document=before};
        var expected=f.Before.ToArray();
        expected[(int)kind]=expense.Command.Intent.Changes.Single().Desired;
        if(clear)
        {
            Assert.Null(expected[(int)kind].Value);
            var inverse=expense.Command.CreateInverse(f.Session,expense.Result,Guid.NewGuid());
            Assert.Null(inverse.Intent.Changes.Single().Expected.Value);
            Assert.Equal(f.Before[(int)kind],inverse.Intent.Changes.Single().Desired);
        }
        var result=Assert.IsType<CostTotalsData>(image.WarmArticleTotals(read,expense.Published));
        Assert.True(f.Full(expected).Grid.SameTotals(result));
        Assert.Equal(before,image.Document.Totals);
        Assert.Equal(f.Grid.Total,result.Total);
        Assert.Equal(f.Grid.NoCost,result.NoCost);
        for (var i=0;i<f.Grid.Lines.Count;i++)
            if (f.Grid.Lines[i].Key!=key && i is not (2 or 3)) Assert.Same(f.Grid.Lines[i],result.Lines[i]);
        Assert.Null(image.WarmArticleTotals(read with {Totals=f.Grid.WithExpense(key,99m)},expense.Published));
        Assert.Null(image.WarmArticleTotals(read with {HistoryLost=true},expense.Published));
    }
}
