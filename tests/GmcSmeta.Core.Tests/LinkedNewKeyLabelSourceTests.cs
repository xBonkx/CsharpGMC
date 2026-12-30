using System.Data;
using GmcSmeta.Core.Db;
using State=GmcSmeta.Core.Db.SqlEstimateIdentityCommand.LinkedCatalogKeyState;

namespace GmcSmeta.Core.Tests;

public sealed class LinkedNewKeyLabelSourceTests
{
    private static string Source(string project,string path)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"src",project,path)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src",project,path));
    }
    private static DataTable NativeKeyRows(params (long Id,string Key,string? Name,string? Unit)[] rows)
    {
        var table=new DataTable();table.Columns.Add("id",typeof(long));table.Columns.Add("key",typeof(string));
        table.Columns.Add("name",typeof(string));table.Columns.Add("unit",typeof(string));
        foreach(var row in rows)table.Rows.Add(row.Id,row.Key,(object?)row.Name??DBNull.Value,(object?)row.Unit??DBNull.Value);
        return table;
    }
    [Fact]
    public void KeyProbeDistinguishesRealZeroFromAliasMalformedDuplicateOrExtraResult()
    {
        const string key="кран|шт";
        using(var absent=NativeKeyRows().CreateDataReader())Assert.Equal(State.Absent,SqlEstimateIdentityCommand.DecodeLinkedCatalogKeyProbe(absent,key).State);
        using(var present=NativeKeyRows((71,key,"Кран","шт")).CreateDataReader())
        {
            var actual=SqlEstimateIdentityCommand.DecodeLinkedCatalogKeyProbe(present,key);
            Assert.Equal(State.Present,actual.State);Assert.Equal(71L,actual.Id);Assert.Equal("Кран",actual.Name);Assert.Equal("шт",actual.Unit);
        }
        using(var alias=NativeKeyRows((71,"КРАН|шт","Кран","шт")).CreateDataReader())Assert.Equal(State.Invalid,SqlEstimateIdentityCommand.DecodeLinkedCatalogKeyProbe(alias,key).State);
        using(var invalidId=NativeKeyRows((0,key,"Кран","шт")).CreateDataReader())Assert.Equal(State.Invalid,SqlEstimateIdentityCommand.DecodeLinkedCatalogKeyProbe(invalidId,key).State);
        using(var duplicate=NativeKeyRows((71,key,"Кран","шт"),(72,key,"Кран","шт")).CreateDataReader())Assert.Equal(State.Invalid,SqlEstimateIdentityCommand.DecodeLinkedCatalogKeyProbe(duplicate,key).State);
        using(var extra=new DataTableReader([NativeKeyRows(),NativeKeyRows()]))Assert.Equal(State.Invalid,SqlEstimateIdentityCommand.DecodeLinkedCatalogKeyProbe(extra,key).State);
        var wrong=new DataTable();wrong.Columns.Add("only",typeof(string));
        using(var missingColumns=wrong.CreateDataReader())Assert.Equal(State.Invalid,SqlEstimateIdentityCommand.DecodeLinkedCatalogKeyProbe(missingColumns,key).State);
    }
    [Fact]
    public void ClassifierChoosesOnceAndNewAllocationUsesProtectedOrdinaryResolver()
    {
        var core=Source("GmcSmeta.Core","Db/SqlEstimateIdentityCommand.LinkedNewKeyLabel.cs");
        foreach(var guard in new[]{"internal enum LinkedCatalogKeyState { Invalid,Present,Absent }","if(probe.State==LinkedCatalogKeyState.Present)",
            "TryCreateLinkedExistingKeyLabel(conn,tx,opening,fresh,checkpoint","return existing;",
            "if(field!=\"name\"||probe.State!=LinkedCatalogKeyState.Absent||ProbeLinkedCatalogKey(conn,tx,key,token,named:true).State!=LinkedCatalogKeyState.Absent","if(field!=\"name\")return null;",
            "TryCreateLinkedNewKeyLabel(conn,tx,opening,fresh,checkpoint","SqlRootPositionInsertCommand.ExcelCatalogKeySeek(conn,tx,pin:tx.IsolationLevel==IsolationLevel.ReadCommitted)",
            "reader.FieldCount!=4","if(!reader.Read())return reader.NextResult()?new(LinkedCatalogKeyState.Invalid):new(LinkedCatalogKeyState.Absent)",
            "raw!=key||reader.Read()||reader.NextResult()","LinkedRestCopyWitness.Capture(conn,tx,fresh,checkpoint,[root],token)",
            "ProbeLinkedCatalogKey(conn,tx,newKey,token,named:true).State!=LinkedCatalogKeyState.Absent",
            "OrderBy(e=>e.Item3,StringComparer.Ordinal)","tx.IsolationLevel!=IsolationLevel.ReadCommitted||ProbeLinkedCatalogKey(conn,tx,key,token,named:true).State!=LinkedCatalogKeyState.Absent",
            "requiredId:id","probe.Name!=(row.Name.Value as string??\"\")||probe.Unit!=(row.Unit.Value as string??\"\")",
            "ReadLinkedCopyCatalog(conn,tx,pair.Copy,token)","pair.CheckRetainedLabelNative(conn,tx,\"name\",expected.Name,token)"})
            Assert.Contains(guard,core);
        Assert.DoesNotContain("INSERT INTO",core);
        var resolver=Source("GmcSmeta.Core","Db/SqlServerDatabase.cs");
        Assert.Contains("bool requireNewCatalog=false",resolver);Assert.Contains("bool requireNew=false",resolver);
        Assert.Contains("requireNew:requireNewCatalog",resolver);
        Assert.Contains("if(requireNew&&found.HasValue)",resolver);
        Assert.Contains("INSERT INTO dbo.catalog_items ([key],name,unit) OUTPUT inserted.id INTO @created",resolver);
        var adapter=Source("GmcSmeta.Core","Db/SqlEstimateIdentityCommand.Sql.cs");
        Assert.Contains("requireNewCatalog:RequiresNewKeyForwardCatalog",adapter);
        Assert.Contains("newKey.MatchesCatalogs(before[newKey.Root],after[newKey.Root],newDelta,beforeDml:true,inverse:previous is not null)",adapter);
        Assert.Contains("newTerminal.MatchesCatalogs(before[newTerminal.Root],after[newTerminal.Root],newTerminalDelta)",adapter);
    }
    [Fact]
    public void NewCatalogArtifactBindsOnlyActualCreatedIdForUndoRedoAndNoGenericLane()
    {
        var core=Source("GmcSmeta.Core","Db/SqlEstimateIdentityCommand.LinkedNewKeyLabel.cs");
        foreach(var guard in new[]{"NewKeyCreatedCatalogId=>linkedNewKeyLabel?.CreatedId","CreatedId:null}&&previous is null",
            "row==opening?oldId:row==changed?createdId","delta.After is >0&&delta.After!=oldId","proof.MatchesCatalogs(before[proof.Root],after[proof.Root],delta)",
            "proof.CreatedId??delta.After","proof.WithCreatedId(created)","SqlWriteEntity.CatalogItem,oldId,SqlWriteScopeRole.Identity",
            "createdId is long id?[new SqlWriteScopeRequest(new(SqlWriteEntity.CatalogItem,id,SqlWriteScopeRole.Identity)",
            "estimate_linked_new_key_old_catalog","estimate_linked_new_key_name","estimate_linked_new_key_pair","estimate_linked_new_key_absent","estimate_linked_new_key_created_catalog"})Assert.Contains(guard,core);
        var ctor=Source("GmcSmeta.Core","Db/SqlEstimateIdentityCommand.cs");
        Assert.Contains("linkedNewKeyLabel:NewKeyInverseWitness(result)",ctor);Assert.Contains("linkedNewKeyLabel?.Scopes()",ctor);
        var native=Source("GmcSmeta.Core","Db/SqlEstimateIdentityCommand.Sql.cs");
        Assert.Contains("!IsLinkedRetainedCatalogText && !IsLinkedExistingKeyText && !IsCostTabFamilyText && !IsLinkedNewKeyText",native);
        Assert.Contains("newKey.RequireCurrent(conn,tx,expected[selected[0]],catalogs.GetValueOrDefault(selected[0]),token)",native);
        Assert.Contains("newKey.MatchesCatalogs(before[newKey.Root],after[newKey.Root],newDelta)",native);
        var history=Source("GmcSmeta.App","EstimateView.CostTabIdentity.cs");
        Assert.Contains("text.MatchesLinkedNewKeyIntent(original,receipt)",history);
        Assert.Contains("text.MatchesLinkedNewKeyArtifact(receipt)",history);
        var app=Source("GmcSmeta.App","EstimateView.DeferredLinkedLabel.cs");
        Assert.Contains("ui_input_deferred_linked_other_key_label",app);
        Assert.Contains("TryCreateLinkedOtherKeyLabel(conn,tx,identity,fresh,checkpoint",app);
        Assert.Contains("writer.NewKeyCreatedCatalogId is null",app);
        Assert.Contains("h.Tail.Field==\"name\"&&writer.IsLinkedNewKeyText",app);
        Assert.Contains("writer.NewKeyCatalogAfter is null",app);
        Assert.Contains("prepared.Intent.Changes.SequenceEqual([h.Tail.Change])",app);
        Assert.Contains("preparedRecovery:tail.Recovery,linkedLabelDispatch:h",app);
    }
}
