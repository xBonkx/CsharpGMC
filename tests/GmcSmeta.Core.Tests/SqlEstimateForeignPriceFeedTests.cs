using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlEstimateForeignPriceFeedTests
{
    private readonly Guid _epoch=Guid.NewGuid();
    private SqlWriteFeedCursor Cursor(long version)=>new(_epoch,version,1,21);
    private SqlWriteNotification Change(long id,string field="price",SqlWriteEntity entity=SqlWriteEntity.Position,long version=11)=>
        new(Guid.NewGuid(),Guid.NewGuid(),_epoch,new string('A',64),version,[new(entity,id,field)]);

    [Fact]
    public void CompleteWindowRequiresExactNativeProofOfEveryDistinctForeignPosition()
    {
        var page=new SqlWriteFeedPage(Cursor(12),[Change(39),Change(39,version:12),Change(40,version:12)]);
        Assert.True(SqlEstimateForeignPriceFeed.CanReuse(Cursor(10),page,id=>id==20066,ids=>ids.SetEquals([39L,40L])));
        Assert.False(SqlEstimateForeignPriceFeed.CanReuse(Cursor(10),page,id=>id==39,_=>throw new InvalidOperationException()));
        Assert.False(SqlEstimateForeignPriceFeed.CanReuse(Cursor(10),page,_=>false,ids=>!ids.Contains(40)));
    }

    [Theory]
    [InlineData(SqlWriteEntity.Position,"formulas")]
    [InlineData(SqlWriteEntity.Position,"qty")]
    [InlineData(SqlWriteEntity.Position,"parent_id")]
    [InlineData(SqlWriteEntity.Position,"unknown_field")]
    [InlineData(SqlWriteEntity.Contract,"agreement_id")]
    [InlineData(SqlWriteEntity.Contract,"stage_of")]
    [InlineData(SqlWriteEntity.System,"parent_id")]
    [InlineData(SqlWriteEntity.Procurement,"supplier_id")]
    [InlineData(SqlWriteEntity.CatalogItem,"price")]
    public void AnyOtherTargetForcesFullRead(SqlWriteEntity entity,string field)
    {
        var page=new SqlWriteFeedPage(Cursor(11),[Change(39),Change(40,field,entity)]);
        Assert.False(SqlEstimateForeignPriceFeed.CanReuse(Cursor(10),page,_=>false,_=>throw new InvalidOperationException()));
    }

    [Fact]
    public void LostPartialSilentOrOversizedFeedNeverQualifies()
    {
        var partial=new SqlWriteFeedCursor(_epoch,10,1,21,12,11,Guid.NewGuid());
        var wrong=new SqlWriteFeedCursor(Guid.NewGuid(),11,1,21);
        var pages=new[]
        {
            new SqlWriteFeedPage(Cursor(11),[],reason:"CursorExpired"),
            new SqlWriteFeedPage(partial,[Change(39)],more:true),
            new SqlWriteFeedPage(wrong,[]),
            new SqlWriteFeedPage(Cursor(11),[Change(39,version:12)]),
            new SqlWriteFeedPage(Cursor(11),[Change(39)],silentJournalEntries:true),
            new SqlWriteFeedPage(Cursor(11),Enumerable.Range(1,65).Select(i=>Change(i))),
            new SqlWriteFeedPage(Cursor(11),[])
        };
        foreach(var page in pages)
            Assert.False(SqlEstimateForeignPriceFeed.CanReuse(Cursor(10),page,_=>false,_=>throw new InvalidOperationException()));
    }

    [Fact]
    public void SameSnapshotNativeProofUsesExistingIdentityAndIndexedRootAbsences()
    {
        var sql=SqlEstimateForeignPriceFeed.ForeignRootSql(2);
        Assert.True(sql.StartsWith(SqlSectionOrderOriginal.EstimateCellIdentitySql.TrimEnd().TrimEnd(';'),StringComparison.Ordinal));
        foreach(var guard in new[]{"VALUES","p.id=requested.position_id","c.id<>displayed.id","c.object_id<>displayed.object_id",
            "c.stage_of IS NULL","c.base_contract_id IS NULL","c.agreement_id IS NULL","o.archived=0",
            "dbo.agreement_migration_links","d.stage_of=displayed.id","d.base_contract_id=displayed.id",
            "a.contract_id=displayed.id","a.contract_id=c.id","p.parent_id IS NULL","p.stage_src IS NULL",
            "ch.parent_id=p.id","ch.stage_src=p.id","al.position_id=p.id","sl.position_id=p.id","m.position_id=p.id",
            "linked.stage_sys_src=sy.id","linked.contract_id<>c.id","p.formulas IS NULL","p.area_manual IS NULL"})
            Assert.Contains(guard,sql);
        Assert.Contains("@foreign0",sql);Assert.Contains("@foreign1",sql);
        Assert.DoesNotContain("HOLDLOCK",sql);
        Assert.Throws<ArgumentOutOfRangeException>(()=>SqlEstimateForeignPriceFeed.ForeignRootSql(65));
    }
}
