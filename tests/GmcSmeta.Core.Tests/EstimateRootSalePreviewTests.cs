using System.Data;
using GmcSmeta.Core;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateRootSalePreviewTests
{
    private static EstimateDocument Source(bool roundRows,string mode,decimal tiny=0m)
    {
        using var table=new DataTable();
        table.Columns.Add("key",typeof(string));table.Columns.Add("rules",typeof(string));
        table.Rows.Add("qa",roundRows?"{\"round_rows\":true,\"vat_top\":true}":"{}");
        using var reader=table.CreateDataReader();
        var rules=TagRules.Read(reader);
        var terms=new TotalsContract(13,"kp","qa",22m,mode,9m,13m,5m,7m,2.5m);
        var systems=new[]{new TotalsSystem(7,3m),new TotalsSystem(8,4m),new TotalsSystem(9,2m)};
        EstimateRow Section(int i,int id,int? parent=null)=>new(RowKind.System,parent is null?0:1,i,0,false,
            "",$"Section {id}","",0m,0m,0m,null,false,""){SystemId=id,ParentSystemId=parent};
        EstimateRow Row(int i,int id,int system,int? parent,decimal qty,decimal price,string name,bool outside=false)=>
            new(RowKind.Position,parent is null?1:2,i,id,parent is not null,id.ToString(),name,"unit",qty,price,
                Money.Amount(qty,price),null,outside,""){SystemId=system,ParentPositionId=parent,WorkPrice=.125m};
        var a=Row(1,1,7,null,3m,1.005m,"Material");
        var b=Row(3,2,8,null,3m,2.005m,"\u041c\u043e\u043d\u0442\u0430\u0436");
        var child=Row(4,3,8,2,99m,999m,"Child");
        var c=Row(6,4,9,null,tiny==0m?3m:tiny,tiny==0m?4.125m:tiny,"Material");
        var outside=Row(7,5,9,null,3m,999m,"Outside",true);
        var positions=new[]{a,b,child,c,outside};
        var rows=new[]{Section(0,7),a,Section(2,8,7),b,child,Section(5,9),c,outside};
        var totals=Totals.CalculateOne(rules,terms,systems,
            positions.Select(r=>new TotalsPosition(r.SystemId,r.Qty,r.Price,r.WorkPrice??0m,r.OutOfKp,r.IsSub)).ToArray(),positions.Length);
        var source=new EstimateDocument(13,"","","","","qa",22m,roundRows,false,"",systems.Length,positions.Length,rows,positions,totals)
        {RoundRows=roundRows,SmrMode=mode,SmrPercent=13m};
        // Produce the same canonical section amounts/statistics as the existing
        // full display calculation from the exact decimal fixture.
        return EstimateDeletePreview.Calculate(source,rows,roundRows);
    }

    [Theory]
    [InlineData(true,"sum")]
    [InlineData(false,"sum")]
    [InlineData(true,"percent")]
    [InlineData(false,"percent")]
    [InlineData(true,"pos")]
    [InlineData(false,"pos")]
    [InlineData(true,"systems")]
    [InlineData(false,"systems")]
    public void DistinctLiteralSalesMatchTheFullCanonicalPrefix(bool roundRows,string mode)
    {
        var source=Source(roundRows,mode);
        var initial=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(
            EstimateDeletePreview.RootSaleProjection.Capture(source,CancellationToken.None));
        Assert.Same(source,initial.Document);
        var e1=new EstimateEditPreview.Edit(2,"price","7.255");
        var e2=new EstimateEditPreview.Edit(1,"price","3.005");
        var first=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(initial.Append(e1));
        var one=Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(source,[e1]));
        Assert.Equal(one.Totals,first.Document.Totals);
        Assert.Equal(one.Statistics,first.Document.Statistics);
        Assert.Equal(one.Rows.ToArray(),first.Document.Rows.ToArray());
        Assert.Equal(new[]{8,7},first.AffectedSections(0));
        Assert.Same(source.Rows[4],first.Document.Rows[4]); // child unchanged
        Assert.Same(source.Rows[5],first.Document.Rows[5]); // unrelated section unchanged
        Assert.Same(source.Rows[6],first.Document.Rows[6]);
        Assert.True(first.TrySection(8,out var original,out var next));
        Assert.Same(source.Rows[2],original);
        Assert.Equal(one.Rows[2],next);

        var second=Assert.IsType<EstimateDeletePreview.RootSaleProjection>(first.Append(e2));
        var two=Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(source,[e1,e2]));
        Assert.Equal(two.Totals,second.Document.Totals);
        Assert.Equal(two.Statistics,second.Document.Statistics);
        Assert.Equal(two.Rows.ToArray(),second.Document.Rows.ToArray());
        Assert.Equal(two.PositionsInOrder.ToArray(),second.Document.PositionsInOrder.ToArray());
        Assert.Equal(new[]{7},second.AffectedSections(1));
        Assert.Equal(0,initial.Applied);
        Assert.Equal(1,first.Applied);
        Assert.Equal(2,second.Applied);
        Assert.Equal(2.005m,source.PositionsInOrder[1].Price);
        Assert.Equal(7.255m,first.Document.PositionsInOrder[1].Price);
        Assert.Null(second.Append(e1)); // same physical root is not this independent lane
        Assert.Null(second.Append(new(4,"price","=1+2")));
        Assert.Null(second.Append(new(3,"price","3")));
        Assert.Null(second.Append(new(5,"price","3")));
        Assert.Null(second.Append(new(4,"qty","3")));
    }

    [Fact]
    public void NoSparseProofForInexactOrStaleSources()
    {
        var source=Source(false,"sum");
        Assert.Null(EstimateDeletePreview.RootSaleProjection.Capture(source with {MoneyFromStages=true},default));
        Assert.Null(EstimateDeletePreview.RootSaleProjection.Capture(source with {RoundRows=null},default));
        var rows=source.Rows.ToArray();
        rows[0]=rows[0] with {Amount=rows[0].Amount+1m};
        Assert.Null(EstimateDeletePreview.RootSaleProjection.Capture(source with {Rows=rows},default));
        Assert.Null(EstimateDeletePreview.RootSaleProjection.Capture(Source(false,"sum",.000001m),default));
    }
}
