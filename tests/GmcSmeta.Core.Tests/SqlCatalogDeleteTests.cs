using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlCatalogDeleteTests
{
    private readonly string nonce=Guid.NewGuid().ToString("N");
    private readonly Guid session=Guid.NewGuid();
    private readonly SqlWriteFeedCursor floor=new(Guid.NewGuid(),13,9,47);

    private SqlCatalogRenameCommand.Basis Source(int uses=0)=>new(nonce,floor,
        new(10,Catalog.Key("Лист","шт"),"Лист","шт",uses,new string('A',64)),DeleteReady:true);
    private SqlCatalogLeafMergeCommand.NativeLeaf Leaf()=>new(
        new(31,32,floor.ProtocolEpoch,"kp","kp",null,null,null,"",null,null,null,false,true),
        new SqlEstimateIdentityOriginal.Row(40,41,null,null,false,SqlWriteValue.From("Лист "),SqlWriteValue.From("шт"),
            SqlWriteValue.From(10L),SqlWriteValue.From(2.67543249d),SqlWriteValue.From(null),SqlWriteValue.From("{}"),
            SqlWriteValue.From("{}")) {Price=SqlWriteValue.From(11.25d),Purchase=SqlWriteValue.From(null),Order=SqlWriteValue.From(3)},
        SqlWriteValue.From(19.125000000000004d),"Объект","КП","Раздел");
    private static object?[][] History()=>[[99L,31L,BitConverter.GetBytes(2.675d),null,"01.01.2026",new DateTime(2026,1,1)]];
    private SqlCatalogDeleteCommand Command(SqlCatalogRenameCommand.Basis source,
        IReadOnlyList<SqlCatalogLeafMergeCommand.NativeLeaf> leaves,IReadOnlyList<object?[]> history)
        =>new(source,new(leaves,floor,history.Select(SqlCatalogUnusedMergeCommand.HistoryId).ToArray(),
            SqlCatalogUnusedMergeCommand.ExactHistoryDigest(history)),Guid.NewGuid(),session);

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void DeleteIsOwnOneReceiptWithoutSyntheticDestination(bool used,bool history)
    {
        var source=Source(used?1:0);
        var leaves=used?new[]{Leaf()}:Array.Empty<SqlCatalogLeafMergeCommand.NativeLeaf>();
        object?[][] prices=history?History():[];
        var command=Command(source,leaves,prices);
        Assert.Equal(SqlCatalogDeleteCommand.FixtureKind,command.Intent.Kind);
        Assert.Equal(used?2:1,command.Intent.Changes.Count);
        Assert.All(command.Intent.Changes,c=>Assert.Null(c.Desired.Value));
        Assert.DoesNotContain(command.Intent.Expectations,e=>e.Target.Field=="merge_destination");
        Assert.Equal(nonce,SqlWriteExecutor.Prepare(command.Intent,command).FixtureNonce);
        var scopes=command.PrepareScope(command.Intent).Requests;
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.CatalogItem,10,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive),scopes);
        if(used)
        {
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Position,40,SqlWriteScopeRole.Field,"catalog_item_id"),SqlWriteLockMode.Exclusive),scopes);
            Assert.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Position,40,"work_price"),leaves[0].Work),command.Intent.Expectations);
        }
        Assert.True(command.MatchesBefore(source.Item,leaves,prices));
        Assert.False(command.MatchesBefore(source.Item with {Name="Changed"},leaves,prices));
        Assert.True(command.MatchesDetached(leaves.Select(l=>l.Redirected(null)).ToArray()));
        if(used)
        {
            Assert.False(command.MatchesDetached([]));
            Assert.False(command.MatchesDetached(leaves));
            Assert.False(command.MatchesDetached([leaves[0].Redirected(null) with { Work=SqlWriteValue.From(9d) }]));
        }
        if(history) Assert.False(command.MatchesBefore(source.Item,leaves,[]));
    }

    [Fact]
    public void UsedDeletionRejectsProtectedOrIncompleteNativePacket()
    {
        var source=Source(1);var leaf=Leaf();
        foreach(var changed in new[]{leaf with {Owner=leaf.Owner with {Locked=true}},
            leaf with {Owner=leaf.Owner with {StageOf=5}},leaf with {Row=leaf.Row with {Parent=8}},
            leaf with {Row=leaf.Row with {Catalog=SqlWriteValue.From(null)}}})
            Assert.Throws<SqlWriteDependencyException>(()=>Command(source,[changed],[]));
        Assert.Throws<SqlWriteDependencyException>(()=>Command(source,[],[]));
        Assert.Throws<SqlWriteDependencyException>(()=>Command(source with {DeleteReady=false},[leaf],[]));
    }

    [Fact]
    public void ExistingLeafDecoderRereadsOnlyDetachedPhysicalIdsAndOwnReceiptPrecedesTerminalChecks()
    {
        var sql=SqlCatalogLeafMergeCommand.LeafSql("ix",true,2);
        Assert.Contains("p.catalog_item_id IS NULL AND p.id IN (SELECT id FROM (VALUES",sql);
        Assert.Contains("WITH(UPDLOCK,HOLDLOCK,FORCESEEK)",sql);
        Assert.DoesNotContain("catalog_item_id=@catalog",sql);
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var source=File.ReadAllText(Path.Combine(db,"SqlCatalogDeleteCommand.cs"));
        var apply=source.Split("internal SqlWriteReceipt ApplyAndRecord(")[1].Split("private bool ReadAndMatchAfter")[0];
        var before=apply.IndexOf("MatchesBefore(card.Item,leaves,card.History)",StringComparison.Ordinal);
        var detach=apply.IndexOf("RedirectCatalogPositions(conn,tx,a.Id,null",StringComparison.Ordinal);
        var history=apply.IndexOf("DELETE dbo.price_history WHERE item_id=@id AND id IN",StringComparison.Ordinal);
        var root=apply.IndexOf("RemoveCatalogRoot(conn,tx,a.Id,a.Name)",StringComparison.Ordinal);
        var journal=apply.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        var terminal=apply.IndexOf("ReadAndMatchAfter(conn,tx,ranges,true,default)",StringComparison.Ordinal);
        Assert.True(before>=0 && before<detach && detach<history && history<root && root<journal && journal<terminal);
        Assert.Contains("RequireSourceRemoved(conn,tx,a.Id,ranges,pin)",source);
        Assert.Contains("Confirmed.Leaves.Select(leaf=>leaf.Id).ToArray()",source);
        Assert.DoesNotContain(".Commit(",source);
        var ui=File.ReadAllText(Path.Combine(app,"CatalogWindow.ScopedRename.cs"));
        Assert.Contains("SqlCatalogDeleteCommand.PreviewAsync",ui);
        Assert.Contains("WorkspaceDeletionDialog.Confirm(this,\"Удаление карточки справочника\",message)",ui);
        Assert.Contains("WriteOrResolveRenameAsync(null,false,delete:command)",ui);
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32",ui);
        Assert.Contains("removed.ReadbackAsync",ui);
        Assert.Contains("pending.Command is not null ? pending : null",ui);
    }

    [Fact]
    public void AdapterManifestBindsSeparateExactDeleteKind()
    {
        using var entry=new SqlCommand();
        SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(entry);
        Assert.Equal(SqlCatalogDeleteCommand.FixtureKind,entry.Parameters["@manifestCatalogDeleteKind"].Value);
        Assert.Contains(SqlCatalogDeleteCommand.FixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
    }
}
