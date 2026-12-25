using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlCatalogHistoryMergeTests
{
    private readonly string nonce=Guid.NewGuid().ToString("N");
    private readonly Guid operation=Guid.NewGuid(),session=Guid.NewGuid();
    private readonly SqlWriteFeedCursor floor=new(Guid.NewGuid(),13,9,47);
    private static object?[] Price(long id,long? contract=7L,string? date="date ",long bits=11L,long? purchase=null)=>
        [id,contract,BitConverter.GetBytes(bits),purchase is long raw?BitConverter.GetBytes(raw):null,date,
            new DateTime(2026,1,1).AddTicks(1234567)];
    private static SqlCatalogRenameCommand.Row Card(long id,string name,IReadOnlyList<object?[]> prices)=>
        new(id,Catalog.Key(name,"шт"),name,"шт",0,SqlCatalogRenameCommand.DigestLinks([],prices));
    private SqlCatalogUnusedMergeCommand Command(SqlCatalogUnusedMergeCommand.NativeHistory native)
    {
        var source=new SqlCatalogRenameCommand.Basis(nonce,floor,Card(10,"Лист",native.Source),false,true);
        var target=Card(20,"Другой лист",native.Target);
        return new(source,new(target,floor,SqlCatalogUnusedMergeCommand.ReviewHistory(native)),target.Key,operation,session);
    }

    [Fact]
    public void HistoryOnlyPairPreservesExactNativeIdsContractBitsNullsDateAndBothMasterCards()
    {
        var source=Price(3,contract:null,purchase:null);
        var target=Price(1,purchase:0L);
        var original=new SqlCatalogUnusedMergeCommand.NativeHistory([source],[target]);
        var command=Command(original);
        var a=command.Original.Item;
        var b=command.Confirmed.Target;
        Assert.Equal(SqlCatalogUnusedMergeCommand.HistoryKind,command.Kind);
        Assert.True(command.MatchesBefore(new(a,b,false,original)));
        Assert.False(command.MatchesBefore(new(a,b,false))); // missing native price rows
        var changed=Price(3,contract:8L);
        // Even a forged matching old display digest cannot replace exact raw proof.
        Assert.False(command.MatchesBefore(new(a,b,false,new([changed],[target]))));
        Assert.False(command.MatchesBefore(new(a,b,false,new([Price(3,contract:null,date:"date")],[target]))));
        Assert.False(command.MatchesBefore(new(a,b,false,new([Price(3,contract:null,purchase:0L)],[target]))));
        Assert.False(command.MatchesBefore(new(a,b,false,new([Price(3,contract:null,bits:12L)],[target]))));
        var changedTicks=source.ToArray();
        changedTicks[5]=((DateTime)changedTicks[5]!).AddTicks(1);
        Assert.False(command.MatchesBefore(new(a,b,false,new([changedTicks],[target]))));
        var exact=SqlCatalogUnusedMergeCommand.ExactHistoryDigest([Price(5,date:"\ud800")]);
        Assert.NotEqual(exact,SqlCatalogUnusedMergeCommand.ExactHistoryDigest([Price(5,date:"\ud801")]));
        var combined=new object?[][]{target,source}; // same native rows sorted by physical history ID
        var merged=Card(20,"Другой лист",combined);
        Assert.True(command.MatchesAfter(new(null,merged,false,new([],combined))));
        Assert.False(command.MatchesAfter(new(null,merged,false,new([source],combined))));
        Assert.False(command.MatchesAfter(new(null,merged,false,new([],[target]))));
        Assert.False(command.MatchesAfter(new(a,merged,false,new([],combined))));
        Assert.False(command.MatchesAfter(new(null,merged with { Name="Изменён" },false,new([],combined))));
        Assert.Equal(2,command.Intent.Changes.Count);
        Assert.Contains(command.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.CatalogItem,20,"merged_history") &&
            c.Desired.Equals(SqlWriteValue.From(command.Confirmed.History!.MergedDigest)));
        Assert.Equal(nonce,SqlWriteExecutor.Prepare(command.Intent,command).FixtureNonce);
        Assert.Throws<ArgumentException>(()=>SqlWriteProtocolAdmission.RequireFixtureNonce(SqlCatalogUnusedMergeCommand.FixtureKind,command));
        using var entry=new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(entry,command.Intent,schema32FixtureNonce:nonce);
        Assert.Contains("CONVERT(varbinary(128),@manifestCatalogHistoryMergeKind)",entry.CommandText);
    }

    [Fact]
    public void EmptySourceWithTargetHistoryIsStillDeletionOnlyAndBoundedProofRejectsDuplicates()
    {
        var target=Price(19);
        var command=Command(new([], [target]));
        Assert.Single(command.Intent.Changes);
        Assert.True(command.MatchesAfter(new(null,command.Confirmed.Target,false,new([],[target]))));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlCatalogUnusedMergeCommand.ReviewHistory(new([target],[target])));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlCatalogUnusedMergeCommand.ReviewHistory(
            new(Enumerable.Range(1,SqlCatalogRenameCommand.MaxHistoryRows).Select(i=>Price(i)).ToArray(),[Price(SqlCatalogRenameCommand.MaxHistoryRows+1L)])));
    }

    [Theory]
    [InlineData(257,0)]
    [InlineData(1025,1023)]
    [InlineData(2048,0)]
    [InlineData(0,2048)]
    [InlineData(2049,0)]
    [InlineData(4097,5903)]
    [InlineData(10000,0)]
    [InlineData(0,10000)]
    public void WideHistoryUsesOneExactPairDigestReceiptAndSameCatalogScopes(int sourceCount,int targetCount)
    {
        var source=Enumerable.Range(targetCount+1,sourceCount).Select(i=>Price(i,contract:null)).ToArray();
        var target=Enumerable.Range(1,targetCount).Select(i=>Price(i,purchase:0L)).ToArray();
        var command=Command(new(source,target));
        var a=command.Original.Item;
        var b=command.Confirmed.Target;
        var merged=target.Concat(source).ToArray();
        var expected=Card(20,b.Name,merged);
        Assert.True(command.MatchesBefore(new(a,b,false,new(source,target))));
        Assert.True(command.MatchesAfter(new(null,expected,false,new([],merged))));
        var changed=merged.ToArray();
        changed[^1]=Price(sourceCount+targetCount,bits:12L);
        Assert.False(command.MatchesAfter(new(null,expected,false,new([],changed))));
        if(sourceCount>SqlCatalogFillWorkRanges.MaxHistoryTotal)
        {
            // A transfer that stopped after one DML chunk must NOT pass the
            // one terminal receipt or hide a later chunk's exact bit drift.
            var first=source.Take(SqlCatalogFillWorkRanges.MaxHistoryTotal).ToArray();
            var remainder=source.Skip(first.Length).ToArray();
            Assert.False(command.MatchesAfter(new(null,expected,false,new(remainder,target.Concat(first).ToArray()))));
            var middle=merged.ToArray();
            middle[targetCount+first.Length]=Price((long)source[first.Length][0]!,contract:null,bits:12L);
            Assert.False(command.MatchesAfter(new(null,expected,false,new([],middle))));
        }
        Assert.Equal(sourceCount>0?2:1,command.Intent.Changes.Count);
        Assert.Equal(4,command.PrepareScope(command.Intent).Requests.Count);
        Assert.Equal(nonce,SqlWriteExecutor.Prepare(command.Intent,command).FixtureNonce);
    }

    [Fact]
    public void HistoryReaderAndRedirectShareBoundWithoutRelaxingPositionLimit()
    {
        var max=SqlCatalogRenameCommand.MaxHistoryRows;
        Assert.Equal(10000,max);
        Assert.Equal(2048,SqlCatalogFillWorkRanges.MaxHistoryTotal);
        Assert.Equal(256,SqlCatalogRenameCommand.MaxLinks);
        using var table=new DataTable();
        table.Columns.Add("id",typeof(long));
        foreach(var id in Enumerable.Range(1,max)) table.Rows.Add((long)id);
        using(var reader=table.CreateDataReader())
            Assert.Equal(max,SqlCatalogRenameCommand.Rows(reader,default,max)!.Count);
        using(var reader=table.CreateDataReader())
            Assert.Null(SqlCatalogRenameCommand.Rows(reader,default));
        table.Rows.Add((long)max+1);
        using(var reader=table.CreateDataReader())
            Assert.Null(SqlCatalogRenameCommand.Rows(reader,default,max));
        using(var reader=table.CreateDataReader())
            Assert.Null(SqlCatalogRenameCommand.Rows(reader,default,0));
        table.Clear();
        using(var reader=table.CreateDataReader())
            Assert.Empty(SqlCatalogRenameCommand.Rows(reader,default,0)!);

        // The existing binder still uses at most 2050 parameters, now for
        // each exact contiguous portion of a single reviewed native ID set.
        // Bigint values and the original source order are retained.
        var ids=Enumerable.Range(1,max).Select(i=>long.MaxValue-i).ToArray();
        var batches=SqlServerCatalog.CatalogHistoryRedirectBatches(ids);
        Assert.Equal(new[]{2048,2048,2048,2048,1808},batches.Select(b=>b.Length));
        Assert.Equal(ids,batches.SelectMany(b=>b).ToArray());
        Assert.Empty(SqlServerCatalog.CatalogHistoryRedirectBatches([]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerCatalog.CatalogHistoryRedirectBatches([..ids,1L]));
        var repeated=ids.ToArray();repeated[^1]=ids[0];
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerCatalog.CatalogHistoryRedirectBatches(repeated));
        repeated[^1]=0L;
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerCatalog.CatalogHistoryRedirectBatches(repeated));
        foreach(var batch in batches)
        {
            using var cmd=new SqlCommand();
            cmd.Parameters.Add("@other",SqlDbType.BigInt).Value=20L;
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=10L;
            SqlCatalogFillWorkRanges.BindKeys(cmd,batch);
            var values=SqlCatalogFillWorkRanges.Values(batch.Length);
            Assert.Equal(batch.Length+2,cmd.Parameters.Count);
            Assert.True(cmd.Parameters.Count<=2050);
            Assert.Equal(batch[^1],cmd.Parameters["@id"+(batch.Length-1)].Value);
            Assert.EndsWith("(@id"+(batch.Length-1)+")",values);
        }
    }

    [Fact]
    public void HistorySqlUsesHeldNativeRangesAndSameLegacyRedirectBoundByExactPhysicalIds()
    {
        var sql=SqlCatalogUnusedMergeCommand.PairSql("pos","history",true,history:true);
        Assert.Contains("dbo.positions WITH (HOLDLOCK,ROWLOCK,FORCESEEK ([pos] (catalog_item_id))) WHERE catalog_item_id=@source",sql);
        Assert.Contains("dbo.positions WITH (HOLDLOCK,ROWLOCK,FORCESEEK ([pos] (catalog_item_id))) WHERE catalog_item_id=@target",sql);
        Assert.Contains("SELECT TOP(10001) "+SqlCatalogRenameCommand.HistoryColumns,sql);
        Assert.Equal(2,sql.Split("SELECT TOP(10001)").Length-1);
        Assert.Contains("dbo.price_history WITH (HOLDLOCK,ROWLOCK,FORCESEEK ([history] (item_id))) WHERE item_id=@source ORDER BY id",sql);
        Assert.Contains("dbo.price_history WITH (HOLDLOCK,ROWLOCK,FORCESEEK ([history] (item_id))) WHERE item_id=@target ORDER BY id",sql);
        Assert.Contains("COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.price_history',N'U'))=7",SqlCatalogUnusedMergeCommand.HistoryShapeSql);
        Assert.Contains("name=N'created_at' AND scale=7",SqlCatalogUnusedMergeCommand.HistoryShapeSql);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM sys.foreign_keys WHERE referenced_object_id=OBJECT_ID(N'dbo.price_history',N'U'))",SqlCatalogUnusedMergeCommand.HistoryShapeSql);
        var db=Path.Combine(AppResourceSource.AppDirectory(),"..","GmcSmeta.Core","Db");
        var old=File.ReadAllText(Path.Combine(db,"SqlServerCatalog.cs"));
        Assert.Contains("RedirectCatalogHistory(conn,tx,itemId,mergeInto)",old);
        Assert.Contains("UPDATE dbo.price_history SET item_id=@other WHERE item_id=@id",old);
        Assert.Contains("AND id IN (SELECT id FROM (VALUES ",old);
        Assert.Contains("affected!=ids.Count",old);
        Assert.Contains("exactIds.Count>SqlCatalogRenameCommand.MaxHistoryRows",old);
        var redirectCore=old.Split("internal static void RedirectCatalogHistory(")[1].Split("internal static void MergeRoot(")[0];
        Assert.Contains("CatalogHistoryRedirectBatches(exactIds)",redirectCore);
        Assert.Contains("Redirect(batches[i],i==batches.Length-1)",redirectCore);
        Assert.Contains("SqlDmlCount.Execute(prices,last?requireAbsent",redirectCore);
        Assert.Contains("new SqlCommand(\"UPDATE dbo.price_history SET item_id=@other WHERE item_id=@id\"+scope,conn,tx)",redirectCore);
        Assert.DoesNotContain(".Commit(",redirectCore);
        Assert.DoesNotContain("SqlWriteReceiptStore.Record",redirectCore);
        var rename=File.ReadAllText(Path.Combine(db,"SqlCatalogRenameCommand.cs"));
        Assert.Contains("SELECT TOP(257) id,system_id,parent_id",rename);
        Assert.Contains("SELECT TOP({MaxHistoryRows+1}) {HistoryColumns}",rename);
        Assert.Contains("var prices=Rows(r,ct,MaxHistoryRows)",rename);
        var source=File.ReadAllText(Path.Combine(db,"SqlCatalogUnusedMergeCommand.cs"));
        Assert.Contains("Rows(r,token,SqlCatalogRenameCommand.MaxHistoryRows-ah.Count)",source);
        var apply=source.Split("internal SqlWriteReceipt ApplyAndRecord(")[1].Split("internal Task<")[0];
        var before=apply.IndexOf("MatchesBefore(pair)",StringComparison.Ordinal);
        var redirect=apply.IndexOf("RedirectCatalogHistory(conn,tx,a.Id,b.Id,pair.History!.Source.Select(HistoryId).ToArray(),ranges[2])",StringComparison.Ordinal);
        var merge=apply.IndexOf("MergeRoot(conn,tx,a.Id,a.Name,b.Name)",StringComparison.Ordinal);
        var journal=apply.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        var after=apply.IndexOf("MatchesAfter(ReadPair(",StringComparison.Ordinal);
        Assert.True(before>=0 && before<redirect && redirect<merge && merge<journal && journal<after);
        Assert.DoesNotContain("UPDATE dbo.positions",source);
        Assert.DoesNotContain("CreateInverse",source);
        Assert.DoesNotContain("CheckRevision",source);
    }
}
