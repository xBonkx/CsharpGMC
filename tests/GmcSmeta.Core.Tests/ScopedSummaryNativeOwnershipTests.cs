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

    private static SqlSectionIdentity Company(Guid epoch)=>new(1,2,epoch,"kp","kp",2,null,null,"",null,null,null,false,true);
    private static SqlPurchasePriceOriginal CompanyOriginal(SqlSectionIdentity owner,long id,SqlPositionNumericField field,double? number)
    {
        var original=Original(owner.ContractId,id,owner.ProtocolEpoch,field,number);
        return new(original.Identity.WithNumericOwner(owner),original.Price,original.Formulas,field);
    }

    [Theory]
    [InlineData(257)]
    [InlineData(422)]
    [InlineData(1024)]
    public void CompanyMissingWorkLargePacketPreservesCompleteNativePairsWithoutWideningSupplierMerge(int count)
    {
        var owner=Company(Guid.NewGuid());var cells=new Counted();
        var targets=Enumerable.Range(1,count).Select(i=>(owner.ContractId,(long)i)).ToArray();
        var native=targets.SelectMany(t=>new[]{CompanyOriginal(owner,t.Item2,SqlPositionNumericField.WorkCost,Math.BitIncrement(12d)),
            CompanyOriginal(owner,t.Item2,SqlPositionNumericField.WorkSell,null)}).ToArray();
        SqlServerCostSummary.AppendCompanyMissingWorkNumbers(cells,native,targets,owner,default);
        Assert.Equal(0,cells.Enumerations);Assert.Equal(count*2,cells.Count);
        foreach(var t in targets)
        {
            Assert.Equal(owner,cells[(t.Item2,"work_cost")].Identity.NumericOwner);
            Assert.Equal(Math.BitIncrement(12d),cells[(t.Item2,"work_cost")].Value.Value);
            Assert.Null(cells[(t.Item2,"work_sell")].Value.Value);
        }
        var ordinary=new Counted();
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerCostSummary.AppendSupplierWorkNumbers(ordinary,native,owner.ContractId,owner.ProtocolEpoch,default));
        Assert.Empty(ordinary);
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("wrong-owner")]
    [InlineData("foreign-id")]
    [InlineData("incomplete-pair")]
    [InlineData("wrong-field")]
    [InlineData("existing-collision")]
    [InlineData("duplicate-target")]
    [InlineData("over-budget")]
    public void CompanyMissingWorkPacketRejectsWholeInvalidSuffixBeforePublishingAnyPair(string mode)
    {
        var owner=Company(Guid.NewGuid());var cells=new Counted();
        var good=CompanyOriginal(owner,1,SqlPositionNumericField.WorkCost,1d);
        var sell=CompanyOriginal(owner,1,SqlPositionNumericField.WorkSell,null);
        var cost2=CompanyOriginal(owner,2,SqlPositionNumericField.WorkCost,2d);
        var sell2=CompanyOriginal(owner,2,SqlPositionNumericField.WorkSell,null);
        SqlPurchasePriceOriginal[] rows=[good,sell,cost2,sell2];
        (long ContractId,long PositionId)[] targets=[(owner.ContractId,1),(owner.ContractId,2)];
        switch(mode)
        {
            case "duplicate":rows[3]=cost2;break;
            case "wrong-owner":rows[3]=Original(owner.ContractId,2,owner.ProtocolEpoch,SqlPositionNumericField.WorkSell,null);break;
            case "foreign-id":rows[3]=CompanyOriginal(owner,3,SqlPositionNumericField.WorkSell,null);break;
            case "incomplete-pair":rows=rows[..3];break;
            case "wrong-field":rows[3]=CompanyOriginal(owner,2,SqlPositionNumericField.SalePrice,1d);break;
            case "existing-collision":cells.Add((2,"work_sell"),SqlScopedNumericCell.From(sell2));break;
            case "duplicate-target":targets=[(owner.ContractId,1),(owner.ContractId,1)];break;
            case "over-budget":targets=Enumerable.Range(1,1025).Select(i=>(owner.ContractId,(long)i)).ToArray();break;
        }
        var before=cells.Count;
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerCostSummary.AppendCompanyMissingWorkNumbers(cells,rows,targets,owner,default));
        Assert.Equal(before,cells.Count);Assert.False(cells.ContainsKey((1,"work_cost")));
    }

    [Fact]
    public void CompanyPacketCanReturnOnlyProvedCompletePairsForEligibleTargets()
    {
        var owner=Company(Guid.NewGuid());var cells=new Counted();
        SqlServerCostSummary.AppendCompanyMissingWorkNumbers(cells,[CompanyOriginal(owner,1,SqlPositionNumericField.WorkCost,null),
            CompanyOriginal(owner,1,SqlPositionNumericField.WorkSell,0d)],[(owner.ContractId,1),(owner.ContractId,2)],owner,default);
        Assert.Equal(2,cells.Count);Assert.False(cells.ContainsKey((2,"work_sell")));
        Assert.Null(cells[(1,"work_cost")].Value.Value);Assert.Equal(0d,cells[(1,"work_sell")].Value.Value);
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
