using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class IndexedPreparedMoneyRowsTests
{
    private static CostSummaryRow Row(long id) => new(id,7,"Труба","шт",3m,"",0m,0m,0m,0m,
        true,false,true,true,null,1.005m,null,null,false,null,false,false);
    private static SqlWriteChange Change(long id,string field,double old,double next) =>
        new(new(SqlWriteEntity.Position,id,field),SqlWriteValue.From(old),SqlWriteValue.From(next));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TwoIndependentNativeMoneyChangesPreserveOrderCentsAndPartialRefusal(bool round)
    {
        const int n=2500;
        var rows=Enumerable.Range(1,n).Select(i=>SqlServerCostSummary.FinalizeRow(Row(i),roundClientRows:round)).ToArray();
        var plain=new CostSummaryData([],rows,[],[],0m){RoundClientRows=round};
        var indexed=plain with {Rows=SqlServerCostSummary.OwnFinancialRows(rows,default)};
        // Reverse operation/selection order to distinguish it from the real source row order.
        long[] ids=[n,1]; SqlWriteChange[] changes=[Change(n,"price",1.005,2.675),Change(1,"qty",3,1.5)];
        var expected=SqlServerCostSummary.PreparedMoneyRows(plain,ids,changes);
        var actual=SqlServerCostSummary.PreparedMoneyRows(indexed,ids,changes);
        Assert.Equal(new long[]{1,n},actual.Keys); Assert.Equal(expected.ToArray(),actual.ToArray());
        var first=SqlServerCostSummary.FinalizeRow(rows[0] with {Qty=1.5m},roundClientRows:round);
        var last=SqlServerCostSummary.FinalizeRow(rows[^1] with {UPrice=2.675m},roundClientRows:round);
        Assert.Equal(first,actual[1]); Assert.Equal(last,actual[n]);

        // Ambiguous membership affects only its own row, stale native originals and
        // unsupported folded families must still be rejected with the same scope.
        IReadOnlyList<CostSummaryRow> Own(CostSummaryRow[] source)=>SqlServerCostSummary.OwnFinancialRows(source,default);
        var duplicate=indexed with {Rows=Own([..rows,rows[^1]])};
        Assert.Equal(1L,Assert.Single(SqlServerCostSummary.PreparedMoneyRows(duplicate,ids,changes)).Key);
        Assert.Equal(1L,Assert.Single(SqlServerCostSummary.PreparedMoneyRows(indexed,ids,[Change(n,"price",99,2.675),changes[1]])).Key);
        var mixed=indexed with {Rows=Own([..rows[..^1],rows[^1] with {Kids=true}])};
        Assert.Equal(1L,Assert.Single(SqlServerCostSummary.PreparedMoneyRows(mixed,ids,changes)).Key);
    }

    [Fact]
    public void SparseScannerVisitsTwoOfTenThousandAndNeverBorrowsAnotherSelectorOrSource()
    {
        const int n=10000;
        var rows=Enumerable.Range(1,n).Select(i=>Row(i)).ToArray();
        Func<CostSummaryRow,long> key=r=>r.Id;
        var owned=CostRowPreview.OwnIndexedSnapshot(rows,key);
        HashSet<long> chosen=[n,1];
        // Count the physical candidates delivered to the before-image validator; no timing assumptions.
        Assert.Equal(n,CostRowPreview.IndexedCandidatesOrAll(rows,chosen,key).Count());
        var hits=CostRowPreview.IndexedCandidatesOrAll(owned,chosen,key).ToArray();
        Assert.Equal(2,hits.Length); Assert.Same(rows[0],hits[0]); Assert.Same(rows[^1],hits[1]);
        Assert.Equal(n,CostRowPreview.IndexedCandidatesOrAll(owned,chosen,r=>r.SystemId).Count());
        Assert.Equal(n,CostRowPreview.IndexedCandidatesOrAll(owned,Enumerable.Range(1,129).Select(i=>(long)i).ToHashSet(),key).Count());
        var dup=CostRowPreview.OwnIndexedSnapshot<CostSummaryRow>([..rows,rows[0]],key);
        Assert.Equal(new long[]{1,n,1},CostRowPreview.IndexedCandidatesOrAll(dup,chosen,key).Select(r=>r.Id));
    }
}
