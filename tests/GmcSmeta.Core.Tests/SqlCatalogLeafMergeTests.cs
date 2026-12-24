using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlCatalogLeafMergeTests
{
    private readonly string nonce=Guid.NewGuid().ToString("N");
    private readonly Guid operation=Guid.NewGuid(),session=Guid.NewGuid();
    private readonly SqlWriteFeedCursor floor=new(Guid.NewGuid(),13,9,47);
    private SqlCatalogRenameCommand.Basis Source()=>new(nonce,floor,
        new(10,Catalog.Key("Лист","шт"),"Лист","шт",1,new string('A',64)),LeafMergeReady:true);
    private static SqlCatalogRenameCommand.Row Target()=>new(20,Catalog.Key("Другой","шт"),"Другой","шт",0,
        SqlCatalogRenameCommand.EmptyLinksDigest);
    private SqlCatalogLeafMergeCommand.NativeLeaf Leaf()=>new(
        new(31,32,floor.ProtocolEpoch,"kp","kp",null,null,null,"",null,null,null,false,true),
        new SqlEstimateIdentityOriginal.Row(40,41,null,null,false,SqlWriteValue.From("Лист "),SqlWriteValue.From("шт"),
            SqlWriteValue.From(10L),SqlWriteValue.From(2.67543249d),SqlWriteValue.From(null),SqlWriteValue.From("{}"),
            SqlWriteValue.From("{}")) { Price=SqlWriteValue.From(11.25d),Purchase=SqlWriteValue.From(null),Order=SqlWriteValue.From(3) },
        SqlWriteValue.From(19.125000000000004d),"Объект","КП","Раздел");
    private SqlCatalogLeafMergeCommand Command()=>new(Source(),new(Target(),Leaf(),floor),Target().Key,operation,session);

    [Fact]
    public void OneLeafOrdinaryKpKeepsExactNativeOwnerAndOnlyChangesTheCatalogLink()
    {
        var command=Command(); var original=command.Confirmed.Leaf;
        Assert.True(original.Eligible(10));
        Assert.False(original.Eligible(20));
        Assert.False((original with { Owner=original.Owner with { Locked=true } }).Eligible(10));
        Assert.False((original with { Owner=original.Owner with { StageOf=42 } }).Eligible(10));
        Assert.False((original with { Owner=original.Owner with { CompanyId=5 } }).Eligible(10));
        Assert.False((original with { Row=original.Row with { Parent=41 } }).Eligible(10));
        Assert.False((original with { Row=original.Row with { StageSource=42 } }).Eligible(10));
        Assert.False((original with { Row=original.Row with { Formulas=SqlWriteValue.From("{\"qty\":\"1+2\"}") } }).Eligible(10));
        Assert.False((original with { Row=original.Row with { Extra=SqlWriteValue.From("{\"m2\":1}") } }).Eligible(10));
        Assert.True(command.MatchesBefore(command.Original.Item,command.Confirmed.Target,original));
        Assert.False(command.MatchesBefore(command.Original.Item,command.Confirmed.Target,original with {
            Row=original.Row with { Quantity=SqlWriteValue.From(2.675d) }}));
        Assert.False(command.MatchesBefore(command.Original.Item,command.Confirmed.Target,original with { DocumentName="Переименован" }));
        Assert.True(command.MatchesAfter(command.ExpectedTarget,original.Redirected(20)));
        Assert.False(command.MatchesAfter(command.ExpectedTarget,original.Redirected(20) with {
            Row=original.Redirected(20).Row with { Price=SqlWriteValue.From(11.24d) }}));
        Assert.Equal(2,command.Intent.Changes.Count);
        var link=Assert.Single(command.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position));
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Position,40,"catalog_item_id"),link.Target);
        Assert.Equal(10L,link.Expected.Value); Assert.Equal(20L,link.Desired.Value);
        Assert.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Contract,31,"name"),SqlWriteValue.From("КП")),command.Intent.Expectations);
        Assert.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Position,40,"work_price"),original.Work),command.Intent.Expectations);
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,31,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
            command.PrepareScope(command.Intent).Requests);
        Assert.Equal(nonce,SqlWriteExecutor.Prepare(command.Intent,command).FixtureNonce);
        using var entry=new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(entry,command.Intent,schema32FixtureNonce:nonce);
        Assert.Contains("CONVERT(varbinary(128),@manifestCatalogLeafMergeKind)",entry.CommandText);
    }

    [Fact]
    public void ExactOwnerProofAndGuardRunBeforeCasAndAfterReceiptWithNoHistoryRedirect()
    {
        var sql=SqlCatalogLeafMergeCommand.LeafSql("ix]leaf",true);
        Assert.Contains("dbo.positions p WITH (HOLDLOCK,ROWLOCK,FORCESEEK ([ix]]leaf] (catalog_item_id)))",sql);
        Assert.Contains("JOIN dbo.contracts c WITH(HOLDLOCK)",sql);
        Assert.Contains("WHERE p.catalog_item_id=@catalog",sql);
        Assert.DoesNotContain("HOLDLOCK",SqlCatalogLeafMergeCommand.LeafSql("ix",false));
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var source=File.ReadAllText(Path.Combine(db,"SqlCatalogLeafMergeCommand.cs"));
        Assert.Contains("SqlSectionOrderOriginal.OwnedIdentitySql",source);
        Assert.Contains("RequireIndependentExchangeRows(conn,tx,owner,[position],standalone:true",source);
        Assert.Contains("BuildLeadingRangeProof([(\"acts\",\"contract_id\")])",source);
        Assert.Contains("RequireNoActs(conn,tx,owner.ContractId,pin,token)",source);
        Assert.Contains("RequireNoHistory(conn,tx,a.Id,b.Id,ranges[2],true",source);
        var apply=source.Split("internal SqlWriteReceipt ApplyAndRecord(")[1].Split("internal Task<")[0];
        var before=apply.IndexOf("MatchesBefore(source,target,leaf)",StringComparison.Ordinal);
        var redirect=apply.IndexOf("RedirectCatalogPositions(conn,tx,a.Id,b.Id,1,leaf.Id,ranges[1])",StringComparison.Ordinal);
        var merge=apply.IndexOf("MergeRoot(conn,tx,a.Id,a.Name,b.Name)",StringComparison.Ordinal);
        var journal=apply.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        var after=apply.IndexOf("MatchesAfter(SqlCatalogRenameCommand.Read(",StringComparison.Ordinal);
        Assert.True(before>=0 && before<redirect && redirect<merge && merge<journal && journal<after);
        Assert.DoesNotContain("RedirectCatalogHistory",source);
        Assert.DoesNotContain("CreateInverse",source);
        var old=File.ReadAllText(Path.Combine(db,"SqlServerCatalog.cs"));
        Assert.Contains("UPDATE dbo.positions SET catalog_item_id=@other WHERE catalog_item_id=@id",old);
        Assert.Contains("position.HasValue?\" AND id=@position\":\"\"",old);
        Assert.Contains("expectedUses is long uses && redirected != uses",old);
        var ui=File.ReadAllText(Path.Combine(app,"CatalogWindow.ScopedRename.cs"));
        Assert.Contains("SqlCatalogLeafMergeCommand.PreviewAsync",ui);
        Assert.Contains("leaf.Owner.ContractId",ui);
        Assert.Contains("leaf.Owner.ObjectId",ui);
        Assert.Contains("leaf.Id",ui);
        Assert.Contains("MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No",ui);
        Assert.Contains("WriteOrResolveRenameAsync(null,false,leaf:mergeLeaf)",ui);
    }
}
