using System.Collections;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class NestedEstimateHeaderFoldTests
{
    private sealed class Counted(IReadOnlyList<EstimateRow> rows) : IReadOnlyList<EstimateRow>
    {
        public int Count => rows.Count;
        public EstimateRow this[int index] => rows[index];
        public int Scans { get; set; }
        public IEnumerator<EstimateRow> GetEnumerator() { Scans++; return rows.GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Theory]
    [InlineData(true,true)]
    [InlineData(false,false)]
    public void IndependentEditsAndDiscountValidateNestedHeadersWithoutRematerializingTheSource(bool rounded,bool vatTop)
    {
        const int n=2500;
        var (_,seed)=FixedSmrPriceDiscountPreviewTests.Basis(vatTop:vatTop,mode:"pos");
        var root=seed.Rows[0];
        var child=root with {SystemId=root.SystemId+1, ParentSystemId=root.SystemId, Name="Вложенный раздел"};
        var positions=Enumerable.Range(1,n).Select(i=>seed.Rows[1] with {Id=i,SystemId=i%2==0?root.SystemId:child.SystemId,
            Name=i%7==0 ? "Монтаж трубы" : "Труба",Qty=3m,Price=1.005m,WorkPrice=.125m,Amount=Money.Amount(3m,1.005m)}).ToArray();
        // Both section and position partitions preserve encounter order, including a non-adjacent child header.
        EstimateRow[] rows=[root, ..positions, child];
        var basis=EstimateDeletePreview.Calculate(seed with {RoundRows=rounded,Systems=2},rows,rounded);
        var counted=new Counted(basis.Rows);
        var estimate=basis with {Rows=counted};
        var a=1; var b=n;
        var edits=new[]{new EstimateEditPreview.Edit(a,"qty","5.555"),new EstimateEditPreview.Edit(b,"price","42.025")};
        var next=EstimateEditPreview.TryCreate(estimate,edits);
        // Was 5 whole-source walks: partition, before positions + children + display, final assembly.
        Assert.Equal(2,counted.Scans); Assert.NotNull(next);
        var expectedRows=basis.Rows.Select(r=>r.IsSystem ? r : r.Id==a ? r with {Qty=5.555m,Amount=Money.Amount(5.555m,r.Price)}
            : r.Id==b ? r with {Price=42.025m,Amount=Money.Amount(r.Qty,42.025m)} : r).ToArray();
        var expected=EstimateDeletePreview.Calculate(basis,expectedRows,rounded);
        Assert.Equal(expected.Totals,next.Totals); Assert.Equal(expected.Statistics,next.Statistics);
        Assert.Equal(expected.Rows[0].Amount,next.Rows[0].Amount); Assert.Equal(expected.Rows[^1].Amount,next.Rows[^1].Amount);
        Assert.Null(EstimateEditPreview.TryCreate(estimate with {Locked=true},edits));
        Assert.Null(EstimateEditPreview.TryCreate(estimate with {MoneyFromStages=true},edits));

        var graphBasis=estimate with {Statistics=EstimateReader.Statistics(estimate.Totals)};
        var discountEdits=new[]{new EstimateEditPreview.Edit(b,"work_price","0.1")};
        // The former discount basis also compared the complete old display a second time.
        counted.Scans=0;
        var projected=EstimateEditPreview.TrySmrPriceDiscount(graphBasis,discountEdits,null);
        Assert.NotNull(projected); Assert.Equal(2,counted.Scans); // 6 -> 2
        Assert.Equal(new[]{root.SystemId,child.SystemId},projected.Rows.Where(r=>r.IsSystem).Select(r=>r.SystemId));
        Assert.Equal(Money.Round2(3m*.125m*(n-1)+3m*.1m),projected.Totals.Smr);
        // Same contract money and positions do not excuse a stale child/header amount in this stronger route.
        foreach (var id in new[]{root.SystemId,child.SystemId})
            Assert.Null(EstimateEditPreview.TrySmrPriceDiscount(graphBasis with {Rows=basis.Rows.Select(r=>
                r.IsSystem && r.SystemId==id ? r with {Amount=r.Amount+.01m} : r).ToArray()},discountEdits,null));
    }

    [Fact]
    public void HeaderOverflowStillRefusesEvenWhenContractTotalsFit()
    {
        var (_,doc)=FixedSmrPriceDiscountPreviewTests.Basis(mode:"pos");
        var own=doc.Rows[0]; var other=own with {SystemId=8};
        var child=own with {SystemId=9,ParentSystemId=own.SystemId};
        EstimateRow[] sections=[own,other,child];
        var row=doc.Rows[1] with {Qty=1m,WorkPrice=0m};
        EstimateRow[] items=[row with {Id=1,SystemId=own.SystemId,Price=decimal.MaxValue},
            row with {Id=2,SystemId=other.SystemId,Price=-decimal.MaxValue},row with {Id=3,SystemId=child.SystemId,Price=1m}];
        Assert.Throws<OverflowException>(()=>EstimateDeletePreview.Calculate(doc,[..sections,..items],true));
        Assert.Throws<OverflowException>(()=>EstimateDeletePreview.MatchesMoneyBasis(doc,items,sections,true,default));
    }
}
