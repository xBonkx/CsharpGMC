using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedLeafCopyMoneyTests
{
    private static EstimateDocument Document(bool copied, string smr = "pos")
    {
        var rows = new List<EstimateRow>();
        void Header(int system, int? parent = null) =>
            rows.Add(new EstimateRow(RowKind.System,parent.HasValue ? 1 : 0,rows.Count,0,false,"","Раздел","",0,0,0,null,false,"")
                { SystemId=system, ParentSystemId=parent });
        void Position(int system, int id, decimal price, int? parent = null) =>
            rows.Add(new EstimateRow(RowKind.Position,parent.HasValue ? 3 : 2,rows.Count,id,parent.HasValue,"","Труба","шт",
                3,price,3*price,null,false,"") { SystemId=system, ParentPositionId=parent, WorkPrice=2 });
        void Leaf(int section, int id)
        {
            Header(section,5);
            Position(section,id,1.235m);
            Position(section,id+1,0,id);
        }
        Header(5); Position(5,100,10);
        Leaf(6,200);
        if(copied) Leaf(77,900);
        Header(8,5); Position(8,300,20);
        var positions=rows.Where(r=>!r.IsSystem).ToArray();
        var systems=rows.Where(r=>r.IsSystem).ToArray();
        var doc = new EstimateDocument(11,"КП","","","","",20,true,false,"",systems.Length,positions.Length,rows,positions,
            new(11,"kp","",20,0,0,0,0,0,positions.Length,0,0,5))
        {
            RoundRows=true, SmrMode=smr, SmrPercent=10,
            NativeSectionOrders=systems.Select((r,i)=>(r.SystemId,i)).ToDictionary(x=>x.SystemId,x=>(int?)x.i),
            NativeSectionSources=systems.ToDictionary(r=>r.SystemId,_=>(long?)null),
            NativePositionOrders=positions.ToDictionary(r=>r.Id,r=>(r.SystemId,r.ParentPositionId,(int?)r.SortKey,(long?)null,(bool?)false))
        };
        return EstimateDeletePreview.Calculate(doc, rows, true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WholeSectionUsesTheSameLocalGraphForRowsAndMoneyWithoutNativeIds(bool hideParts)
    {
        var doc=Document(false);
        var shape=SqlSystemCopyCommand.CaptureDisplayed(doc,5);
        var block=SqlSystemCopyCommand.LocalCopyRows(doc.Rows,shape,"Копия",-11,hideParts)!.Value;
        Assert.Equal(8,block.LastSystem);
        var headers=block.Rows.Where(r=>r.IsSystem).ToArray();
        Assert.Equal(new[]{"Копия","Раздел","Раздел"},headers.Select(r=>r.Name));
        Assert.Null(headers[0].ParentSystemId);
        Assert.All(headers.Skip(1),r=>Assert.Equal(headers[0].SystemId,r.ParentSystemId));
        Assert.All(block.Rows,r=>Assert.True(r.Id<0 && r.SystemId<0));
        Assert.Equal(block.Rows.Count,block.Rows.Select(r=>r.Id).Distinct().Count());
        if (!hideParts)
        {
            var part=Assert.Single(block.Rows.Where(r=>r.IsSub));
            Assert.Contains(block.Rows,r=>!r.IsSub && r.Id==part.ParentPositionId && r.SystemId==part.SystemId);
        }
        else Assert.DoesNotContain(block.Rows,r=>r.IsSub);
        Assert.Null(SqlSystemCopyCommand.LocalCopyRows(doc.Rows.Where(r=>r.SystemId!=6).ToArray(),shape,"Копия",-9,hideParts));
        var calc=Assert.IsType<SqlSystemCopyCommand.CopyMoney>(SqlSystemCopyCommand.PreviewCopyMoney(doc,5,false,shape));
        Assert.Equal(2*doc.Systems,calc.Money.Systems);
        Assert.Equal(2*doc.Positions,calc.Money.Positions);
        Assert.Equal(2*doc.Totals.Materials,calc.Money.Totals.Materials);
        Assert.Equal(2*doc.Totals.Smr,calc.Money.Totals.Smr);
        Assert.Equal(doc.Rows[0].Amount,calc.RootAmount);
    }

    [Theory]
    [InlineData("pos")]
    [InlineData("percent")]
    [InlineData("sum")]
    public void AddAndRemoveOnlyTheExactLeafPreservingSiblingMoneyAndComponentCounts(string mode)
    {
        var before = Document(false,mode);
        var copied = Document(true,mode);
        var added = Assert.IsType<SqlSystemCopyCommand.CopyMoney>(SqlSystemCopyCommand.PreviewCopyMoney(before,6,false));
        Assert.Equal(copied.Totals,added.Money.Totals);
        Assert.Equal(copied.Statistics,added.Money.Statistics);
        Assert.Equal(5,added.Parent);
        Assert.Equal(copied.Rows.Single(r=>r.IsSystem && r.SystemId==5).Amount,added.ParentAmount);
        Assert.Equal(copied.Rows.Single(r=>r.IsSystem && r.SystemId==77).Amount,added.RootAmount);
        Assert.Equal(copied.Positions,added.Money.Positions);
        Assert.Contains(added.Money.PositionsInOrder,r=>r.Id<0 && r.ParentPositionId<0);
        Assert.All(before.PositionsInOrder,r=>Assert.True(r.Id>0));
        var removed = Assert.IsType<SqlSystemCopyCommand.CopyMoney>(SqlSystemCopyCommand.PreviewCopyMoney(copied,77,true));
        Assert.Equal(before.Totals,removed.Money.Totals);
        Assert.Equal(before.Statistics,removed.Money.Statistics);
        Assert.Equal(before.Rows.Select(r=>r.SystemId),removed.Money.Rows.Select(r=>r.SystemId));
        Assert.Contains(removed.Money.Rows,r=>r.Id==200 && r.SystemId==6);
        Assert.Equal(before.Rows.Single(r=>r.IsSystem && r.SystemId==5).Amount,removed.ParentAmount);
    }

    [Fact]
    public void NoAmountIfCopiedSystemRateOrAnUnprovedDocumentCanAffectTheAnswer()
    {
        var d=Document(false);
        foreach (var unproved in new[] { d with { Locked=true },d with { MoneyFromStages=true },
            d with { RoundRows=null },d with { SmrMode="systems" },d with { NativePositionOrders=null },
            d with { Totals=d.Totals with { Total=d.Totals.Total+1 } }, d with { PositionsInOrder=[] } })
            Assert.Null(SqlSystemCopyCommand.PreviewCopyMoney(unproved,6,false));
        Assert.Null(SqlSystemCopyCommand.PreviewCopyMoney(d,5,true)); // a whole-branch Undo needs its own proved removal map
        var rows=d.Rows.Select(r=>r.Id==200 ? r with { Formulas="qty=1" } : r).ToArray();
        Assert.Null(SqlSystemCopyCommand.PreviewCopyMoney(d with { Rows=rows, PositionsInOrder=rows.Where(r=>!r.IsSystem).ToArray() },6,false));
    }
}
