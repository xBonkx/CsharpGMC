using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedSummaryNativeOwnershipTests
{
    private sealed class Counted : Dictionary<(long,string),SqlScopedNumericCell>, IDictionary<(long,string),SqlScopedNumericCell>
    {
        internal int Lookups, Enumerations;
        bool IDictionary<(long,string),SqlScopedNumericCell>.ContainsKey((long,string) key) { Lookups++; return ContainsKey(key); }
        IEnumerator<KeyValuePair<(long,string),SqlScopedNumericCell>> IEnumerable<KeyValuePair<(long,string),SqlScopedNumericCell>>.GetEnumerator()
        { Enumerations++; return GetEnumerator(); }
    }

    private static SqlPurchasePriceOriginal Original(long contract,long id,Guid epoch, SqlPositionNumericField field,double? price)
    {
        using var r=ScriptedReader.Of((["epoch","system","object","name","unit","catalog","value","contract","systemName","form"],
            [[epoch,3L,2L,"Материал","шт",null,price,"КП","Раздел","kp"]]));
        r.Read();
        return new(new(r,contract,id,schema32Fixture:true),SqlWriteValue.From(price),SqlWriteValue.From(null),field);
    }

    [Fact]
    public void SupplierMergeOnlyProbesNewKeysAndKeepsTheEntire10000RowOrdinaryMap()
    {
        var epoch=Guid.NewGuid(); var cells=new Counted();
        var ordinary=new SqlScopedNumericCell[10000];
        for(int i=1;i<=ordinary.Length;i++)
            cells.Add((i,"qty"),ordinary[i-1]=SqlScopedNumericCell.From(Original(1,i,epoch,SqlPositionNumericField.Quantity,i)));
        var cost=Original(1,10001,epoch,SqlPositionNumericField.WorkCost,null);
        var sale=Original(1,10001,epoch,SqlPositionNumericField.WorkSell,Math.BitIncrement(12d));
        SqlServerCostSummary.AppendSupplierWorkNumbers(cells,[cost,sale],1,epoch,default);
        Assert.Equal(0,cells.Enumerations); Assert.Equal(2,cells.Lookups);
        Assert.Equal(10002,cells.Count);
        for(int i=1;i<=ordinary.Length;i++) Assert.Same(ordinary[i-1],cells[(i,"qty")]);
        Assert.Null(cells[(10001,"work_cost")].Value.Value);
        Assert.Equal(Math.BitIncrement(12d),cells[(10001,"work_sell")].Value.Value);
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("ordinary-collision")]
    [InlineData("wrong-contract")]
    [InlineData("wrong-epoch")]
    [InlineData("wrong-field")]
    public void RejectedSuffixCannotPartiallyPopulateThePrivateBuilder(string mode)
    {
        var epoch=Guid.NewGuid(); var cells=new Counted();
        var first=Original(1,6,epoch,SqlPositionNumericField.WorkCost,1d);
        var second=Original(mode=="wrong-contract" ? 9 : 1,7,mode=="wrong-epoch" ? Guid.NewGuid() : epoch,
            mode=="wrong-field" ? SqlPositionNumericField.Quantity : SqlPositionNumericField.WorkSell,3d);
        if (mode=="ordinary-collision") cells.Add((7,"work_sell"),SqlScopedNumericCell.From(second));
        int before=cells.Count;
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerCostSummary.AppendSupplierWorkNumbers(cells,
            [first,mode=="duplicate" ? first : second],1,epoch,default));
        Assert.Equal(before,cells.Count); Assert.False(cells.ContainsKey((6,"work_cost"))); Assert.Equal(0,cells.Enumerations);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Sealing10000DecodedCellsDoesNotAllocateAnotherWideDictionary(bool linked)
    {
        var positions=Enumerable.Range(1,10000).Select(i=>new object?[]{(long)i,(double)i}).ToArray();
        object?[][] contracts=linked ? [[1L,11L],[2L,11L]] : [[1L,11L]];
        (string[],object?[][]) empty=(["id"],[]);
        using var r=ScriptedReader.Of((["id","object_id"],contracts),empty,(["id","qty"],positions),empty,empty,empty,empty);
        long afterRows=0; int visited=0;
        var snap=SqlLinkedFinancialGraph.Read(1,r,new(_=>visited++,[0,1],()=>afterRows=GC.GetAllocatedBytesForCurrentThread()));
        long sealBytes=GC.GetAllocatedBytesForCurrentThread()-afterRows;
        Assert.NotNull(snap);
        Assert.Equal(10000,visited); Assert.Equal(10000+contracts.Length,snap.Cells.Count);
        Assert.Equal(linked,snap.HasOtherContract);
        // All remaining result sets are empty; cloning this many dictionary entries
        // would allocate hundreds of KB, independent of timing/machine throughput.
        Assert.InRange(sealBytes,0L,64L*1024);
        var target=new SqlWriteTarget(SqlWriteEntity.Position,10000,"qty");
        Assert.Equal(10000d,snap.Cells[target].Value);
        Assert.Throws<NotSupportedException>(()=>((IDictionary<SqlWriteTarget,SqlWriteValue>)snap.Cells).Remove(target));
    }

    [Fact]
    public void ExternalAndProjectedMapsStayIsolatedAndComputeActualMembership()
    {
        var key=new SqlWriteTarget(SqlWriteEntity.Contract,2,"object_id");
        var supplied=new Dictionary<SqlWriteTarget,SqlWriteValue> { [key]=SqlWriteValue.From(9L) };
        var snapshot=new SqlLinkedFinancialGraph.Snapshot(1,supplied);
        supplied.Clear();
        var projected=SqlLinkedFinancialGraph.Project(snapshot,[],false,false,[]);
        Assert.True(snapshot.HasOtherContract); Assert.True(projected.HasOtherContract);
        Assert.Equal(9L,projected.Cells[key].Value);
    }
}
