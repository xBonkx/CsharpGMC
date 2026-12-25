using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlCatalogUnusedMergeCommandTests
{
    private readonly string nonce=Guid.NewGuid().ToString("N");
    private readonly Guid session=Guid.NewGuid(),operation=Guid.NewGuid();
    private readonly SqlWriteFeedCursor floor=new(Guid.NewGuid(),13,9,47);
    private static SqlCatalogRenameCommand.Row Row(long id,string name)=>
        new(id,Catalog.Key(name,"шт"),name,"шт",0,SqlCatalogRenameCommand.EmptyLinksDigest);
    private SqlCatalogRenameCommand.Basis Source()=>new(nonce,floor,Row(27,"Лист"),true);
    private SqlCatalogUnusedMergeCommand.Review Destination()=>new(Row(42,"Другой"),floor);
    private SqlCatalogUnusedMergeCommand Command()=>new(Source(),Destination(),Destination().Target.Key,operation,session);

    [Fact]
    public void EmptyHistoryProofUsesTheSameExactNativeRenameDigestAndRequiresBothUnusedCards()
    {
        Assert.Equal(SqlActSignatureCommand.Digest(new {positions=new List<object?[]>(),prices=new List<object?[]>()}),
            SqlCatalogRenameCommand.EmptyLinksDigest);
        var source=Source();
        var target=Destination();
        Assert.True(source.Item.UnusedWithoutHistory);
        Assert.False((source.Item with { Uses=1 }).UnusedWithoutHistory);
        Assert.False((source.Item with { Links=new string('x',64) }).UnusedWithoutHistory); // history-only link is not empty
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogUnusedMergeCommand(source with { MergeReady=false },target,target.Target.Key,operation,session));
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogUnusedMergeCommand(source with { Item=source.Item with { Uses=1 } },target,target.Target.Key,operation,session));
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogUnusedMergeCommand(source,target with {
            Target=target.Target with { Links=new string('x',64) } },target.Target.Key,operation,session));
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogUnusedMergeCommand(source,new(source.Item,floor),source.Item.Key,operation,session));
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogUnusedMergeCommand(source,target,"other",operation,session));
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogUnusedMergeCommand(source,target with {
            Cursor=new(Guid.NewGuid(),13,9,47) },target.Target.Key,operation,session));
    }

    [Fact]
    public void SharedPreviewDispatchKeepsTheOriginalUnusedAndHistoryAdapterAdmission()
    {
        var source=Source() with { LeafMergeReady=true };
        var b=Destination().Target;
        var pair=new SqlCatalogUnusedMergeCommand.Pair(source.Item,b,true,new([],[]));
        var empty=SqlCatalogUnusedMergeCommand.ReviewPair(source,pair,floor,b.Key);
        var command=new SqlCatalogUnusedMergeCommand(source,empty,b.Key,operation,session);
        Assert.Equal(SqlCatalogUnusedMergeCommand.FixtureKind,command.Kind);
        Assert.Single(command.Intent.Changes);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlCatalogUnusedMergeCommand.ReviewPair(
            source with { MergeReady=false },pair,floor,b.Key)); // leaf alone cannot admit empty/empty
        Assert.Throws<SqlWriteDependencyException>(()=>SqlCatalogUnusedMergeCommand.ReviewPair(
            source,pair with { Target=b with { Uses=1 } },floor,b.Key)); // used target must use leaf review
        var rows=new object?[][]{[31L,7L,BitConverter.GetBytes(11L),null,"date ",new DateTime(2026,1,1)]};
        var a=source.Item with { Links=SqlCatalogRenameCommand.DigestLinks([],rows) };
        var native=new SqlCatalogUnusedMergeCommand.NativeHistory(rows,[]);
        var historyPair=new SqlCatalogUnusedMergeCommand.Pair(a,b,false,native);
        var historyBasis=source with { Item=a,MergeReady=false,HistoryMergeReady=true };
        var historyReview=SqlCatalogUnusedMergeCommand.ReviewPair(historyBasis,historyPair,floor,b.Key);
        Assert.Equal(SqlCatalogUnusedMergeCommand.ReviewHistory(native),historyReview.History);
        Assert.Equal(SqlCatalogUnusedMergeCommand.HistoryKind,
            new SqlCatalogUnusedMergeCommand(historyBasis,historyReview,b.Key,operation,session).Kind);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlCatalogUnusedMergeCommand.ReviewPair(
            historyBasis with { HistoryMergeReady=false },historyPair,floor,b.Key));
    }

    [Fact]
    public void OwnReceiptIsOneDeletionBoundToTheApprovedDestinationAndBothPhysicalIdentities()
    {
        var command=Command();
        var a=command.Original.Item;
        var b=command.Confirmed.Target;
        Assert.True(command.MatchesBefore(new(a,b,true)));
        Assert.False(command.MatchesBefore(new(a,b,false)));
        Assert.False(command.MatchesBefore(new(a,b with { Name="Изменён" },true)));
        Assert.False(command.MatchesBefore(new(a with { Name="Изменён" },b,true)));
        Assert.True(command.MatchesAfter(new(null,b,true)));
        Assert.False(command.MatchesAfter(new(a,b,true)));
        Assert.False(command.MatchesAfter(new(null,b,false)));
        Assert.False(command.MatchesAfter(new(null,null,true)));
        Assert.False(command.MatchesAfter(new(null,b with { Unit="м" },true)));
        var change=Assert.Single(command.Intent.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.CatalogItem,27,"merge_unused"),change.Target);
        Assert.Null(change.Desired.Value);
        Assert.Contains(new SqlWriteExpectation(new(SqlWriteEntity.CatalogItem,42,"merge_destination"),
            SqlWriteValue.From(SqlActSignatureCommand.Digest(b))),command.Intent.Expectations);
        var scopes=command.PrepareScope(command.Intent).Requests;
        Assert.Equal(4,scopes.Count);
        foreach(var id in new[]{27L,42L})
        {
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.CatalogItem,id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive),scopes);
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.CatalogItem,id,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive),scopes);
        }
        var receipt=new SqlWriteReceipt(command.Intent,[new(change.Target,change.Expected,change.Desired)]);
        Assert.Null(receipt.GeneratedIdentity);
        Assert.Equal(nonce,SqlWriteExecutor.Prepare(command.Intent,command).FixtureNonce);
        using var entry=new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(entry,command.Intent,schema32FixtureNonce:nonce);
        Assert.Contains("CONVERT(varbinary(128),@manifestCatalogMergeKind)",entry.CommandText);
        using var fence=new SqlCommand();
        SqlWriteProtocolAdmission.AppendOptionalRecoveryFence(fence,command.Kind);
        Assert.Equal(command.Kind,fence.Parameters["@catalogFenceKind"].Value);
    }

    [Fact]
    public void BothActualLinkAndHistoryRangesAreHeldThroughLegacyDeleteAuditAndReceipt()
    {
        var locked=SqlCatalogUnusedMergeCommand.PairSql("pos]ix","history ix",true);
        foreach(var id in new[]{"@source","@target"})
        {
            Assert.Contains("dbo.positions WITH (HOLDLOCK,ROWLOCK,FORCESEEK ([pos]]ix] (catalog_item_id))) WHERE catalog_item_id="+id,locked);
            Assert.Contains("dbo.price_history WITH (HOLDLOCK,ROWLOCK,FORCESEEK ([history ix] (item_id))) WHERE item_id="+id,locked);
        }
        Assert.Contains("WITH(UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK) WHERE id IN(@source,@target)",locked);
        Assert.Contains("THEN 0 ELSE 1 END",locked);
        Assert.DoesNotContain("HOLDLOCK",SqlCatalogUnusedMergeCommand.PairSql("pos","history",false));
        Assert.DoesNotContain("TABLOCK",locked);
        Assert.Contains("COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.catalog_items',N'U'))=4",SqlCatalogUnusedMergeCommand.MasterShapeSql);
        Assert.Contains("f.referenced_object_id=OBJECT_ID(N'dbo.catalog_items',N'U')",SqlCatalogUnusedMergeCommand.MasterShapeSql);
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var source=File.ReadAllText(Path.Combine(db,"SqlCatalogUnusedMergeCommand.cs"));
        var apply=source.Split("internal SqlWriteReceipt ApplyAndRecord(")[1].Split("internal Task<")[0];
        var read=apply.IndexOf("var pair=ReadPair(",StringComparison.Ordinal);
        var before=apply.IndexOf("MatchesBefore(pair)",StringComparison.Ordinal);
        Assert.True(read>=0 && read<before);
        var merge=apply.IndexOf("SqlServerCatalog.MergeRoot(conn,tx,a.Id,a.Name,b.Name)",StringComparison.Ordinal);
        var journal=apply.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        var after=apply.IndexOf("MatchesAfter(ReadPair(",StringComparison.Ordinal);
        Assert.True(before>=0 && before<merge && merge<journal && journal<after);
        Assert.DoesNotContain("UPDATE dbo.positions",source);
        Assert.DoesNotContain("UPDATE dbo.price_history",source);
        Assert.DoesNotContain("CreateInverse",source);
        Assert.DoesNotContain("CheckRevision",source);
        var legacy=File.ReadAllText(Path.Combine(db,"SqlServerCatalog.cs"));
        Assert.Contains("MergeRoot(conn,tx,itemId,oldName,otherName)",legacy);
        Assert.Contains("DeleteRoot(conn, tx, itemId);",legacy);
        var ui=File.ReadAllText(Path.Combine(app,"CatalogWindow.ScopedRename.cs"));
        Assert.Contains("PreviewAsync(_connectionString,basis,edit.Desired.Key)",ui);
        Assert.Contains("MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No",ui);
        Assert.Contains("review.Cursor.IsCompletedContinuationOf(RequireCatalogReadFloor(basis.Cursor))",ui);
        Assert.Contains("WriteOrResolveRenameAsync(null,false,merge)",ui);
        Assert.Contains("pending.Command is not null ? pending : null",ui);
        var price=File.ReadAllText(Path.Combine(db,"SqlServerWorkspaceNavigation.cs"));
        Assert.Contains("p.price,p.purchase_price FROM dbo.positions p",price);
    }
}
