using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class LinkedExistingKeyLabelSourceTests
{
    private static string Source(string project,string path)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"src",project,path)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src",project,path));
    }
    [Fact]
    public void ExistingOtherKeyIsSeparateNameOrUnitShapeAndNotNativeAuthority()
    {
        static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
        var row=new SqlEstimateIdentityOriginal.Row(10,3,null,null,false,V("Кран"),V("шт"),V(71L),V(8d),V(null),V("{}"),V("{}"));
        Assert.True(SqlEstimateIdentityCommand.TryLinkedExistingKeyText(row,"name","Клапан",out var changed));
        Assert.NotNull(changed);Assert.Equal(V("Кран"),changed!.Expected);Assert.Equal(V("Клапан"),changed.Desired);
        Assert.False(SqlEstimateIdentityCommand.TryLinkedExistingKeyText(row,"name","кран",out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedExistingKeyText(row,"name","Кран",out _));
        Assert.True(SqlEstimateIdentityCommand.TryLinkedExistingKeyText(row,"unit","м",out var unitChange));
        Assert.NotNull(unitChange);Assert.Equal(V("шт"),unitChange!.Expected);Assert.Equal(V("м"),unitChange.Desired);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Position,10,"unit"),unitChange.Target);
        Assert.False(SqlEstimateIdentityCommand.TryLinkedExistingKeyText(row,"unit","шт",out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedExistingKeyText(row,"unit","ШТ",out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedExistingKeyText(row,"unit","",out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedExistingKeyText(row,"unit",new string('x',33),out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedExistingKeyText(row,"unit","м2",out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedExistingKeyText(row with {Unit=V(null)},"unit","м",out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedExistingKeyText(row with {Catalog=V(null)},"unit","м",out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedExistingKeyText(row with {Manual=V(1d)},"unit","м",out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedExistingKeyText(row with {StageSource=2},"unit","м",out _));
        Assert.True(SqlEstimateIdentityCommand.TryLinkedRetainedText(row,"unit","ШТ",out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedRetainedText(row,"unit","м",out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedExistingKeyText(row,"name","",out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedExistingKeyText(row with {Catalog=V(null)},"name","Клапан",out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedExistingKeyText(row with {Manual=V(1d)},"name","Клапан",out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedExistingKeyText(row with {StageSource=2},"name","Клапан",out _));
        Assert.True(SqlEstimateIdentityCommand.TryLinkedRetainedText(row,"name","кран",out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedRetainedText(row,"name","Клапан",out _));
        var native=new SqlEstimateIdentityOriginal(Guid.NewGuid().ToString("N"),new SqlSectionIdentity(13,2,Guid.NewGuid(),"kp","kp",8,null,null,"",null,null,null,false,true),[row]){EstimateCells=true};
        var ordinary=SqlEstimateIdentityCommand.Create(native,"name",[10L],"Клапан",Guid.NewGuid(),Guid.NewGuid());
        Assert.False(ordinary.IsLinkedExistingKeyText);Assert.Null(ordinary.ExistingKeyCatalogBefore);Assert.Null(ordinary.ExistingKeyCatalogAfter);
        Assert.False(ordinary.IsLinkedRetainedCatalogText);Assert.Null(ordinary.RetainedCatalogId);
    }
    [Fact]
    public void FreshNativeExistingKeyAndDirectionalDurableArtifactNeverAllocate()
    {
        var core=Source("GmcSmeta.Core","Db/SqlEstimateIdentityCommand.LinkedExistingKeyLabel.cs");
        foreach(var guard in new[]{"oldKey==newKey","fresh.IsLinkedReadIn(tx)","checkpoint.IsLinkedReadIn(tx)",
            "LinkedRestCopyWitness.Capture(conn,tx,fresh,checkpoint,[root],token)","pair.Copy!=copy","pair.MatchesIdentity(row)",
            "ReadLinkedCopyCatalog(conn,tx,copy,token)","ReadLinkedExistingCatalogKey(conn,tx,oldKey,token)!=oldId",
            "ReadLinkedExistingCatalogKey(conn,tx,newKey,token) is not long newId||newId==oldId","reader.GetString(1)==key&&!reader.Read()&&!reader.NextResult()",
            "row==opening?oldId:row==changed?newId","beforeDml&&!inverse?CatalogFor(from):CatalogFor(to)",
            "pair.RetainedLabelDependencies(labelField)","linked-existing-key-name-v1","linked-existing-key-unit-v1","memberField==labelField","pair.SharedScopes()","SqlWriteEntity.CatalogItem,oldId,SqlWriteScopeRole.Identity",
            "SqlWriteEntity.CatalogItem,newId,SqlWriteScopeRole.Identity","actualCatalog!=CatalogFor(expected)","CheckBothKeys(conn,tx,token)",
            "pair.CheckRetainedLabelNative(conn,tx,labelField,labelField==\"name\"?expected.Name:expected.Unit,token)","OrderBy(e=>e.Item3,StringComparer.Ordinal)",
            "requiredId:id","native.TryGetValue(id,out var actual)","proof.MatchesCatalogs(before[proof.Root],after[proof.Root],delta)",
            "estimate_linked_existing_old_catalog","estimate_linked_existing_new_catalog","estimate_linked_existing_pair"})Assert.Contains(guard,core);
        Assert.DoesNotContain("INSERT INTO",core);
        var ctor=Source("GmcSmeta.Core","Db/SqlEstimateIdentityCommand.cs");
        Assert.Contains("linkedExistingKeyLabel:linkedExistingKeyLabel",ctor);Assert.Contains("MatchesLinkedExistingKeyArtifact(existingReceipt)",ctor);
        Assert.Contains("linkedExistingKeyLabel?.Scopes()",ctor);
        var sql=Source("GmcSmeta.Core","Db/SqlEstimateIdentityCommand.Sql.cs");
        Assert.Contains("requiredCatalogId:RequiredExistingKeyForwardCatalogId??RetainedCatalogId",sql);
        Assert.Contains("existingKey.MatchesCatalogs(before[existingKey.Root],after[existingKey.Root],existingDelta,beforeDml:true,inverse:previous is not null)",sql);
        Assert.Contains("existingTerminal.MatchesCatalogs(before[existingTerminal.Root],after[existingTerminal.Root],terminalDelta)",sql);
        Assert.Contains("existingKey.RequireCurrent(conn,tx,expected[selected[0]],catalogs.GetValueOrDefault(selected[0]),token)",sql);
        Assert.Contains("existingKey.MatchesCatalogs(before[existingKey.Root],after[existingKey.Root],existingDelta)",sql);
        Assert.Contains("!IsLinkedRetainedCatalogText && !IsLinkedExistingKeyText &&",sql);
        var history=Source("GmcSmeta.App","EstimateView.CostTabIdentity.cs");
        Assert.Contains("text.MatchesLinkedExistingKeyIntent(original)",history);
        Assert.Contains("text.MatchesLinkedExistingKeyArtifact(receipt)",history);
    }
    [Fact]
    public void PendingLiteralDoesNotGuessCatalogIdAndOnlyExactExistingKeyDispatchOwnsB()
    {
        var app=Source("GmcSmeta.App","EstimateView.DeferredLinkedLabel.cs");
        foreach(var guard in new[]{"bool ExistingOtherKey","TryLinkedRetainedText(native!,field,input,out var change)",
            "!retained&&!SqlEstimateIdentityCommand.TryLinkedExistingKeyText(native!,field,input,out change)","ui_input_deferred_linked_other_key_label",
            "writer.IsLinkedExistingKeyText&&!writer.IsLinkedRetainedCatalogText&&writer.RetainedCatalogId is null",
            "writer.ExistingKeyCatalogBefore==(h.Tail.Native.Catalog.Value as long?)","writer.ExistingKeyCatalogAfter is >0",
            "writer.ExistingKeyCatalogAfter!=writer.ExistingKeyCatalogBefore","TryCreateLinkedOtherKeyLabel(conn,tx,identity,fresh,checkpoint",
            "TryCreateLinkedRetainedLabel(conn,tx,identity,fresh,checkpoint","prepared.Intent.Changes.SequenceEqual([h.Tail.Change])",
            "preparedRecovery:tail.Recovery,linkedLabelDispatch:h","no catalog created","LinkedCompanyTextTerminal(terminal,prepared,_scopedUndo[^1].Result,tail.Session)"})
            Assert.Contains(guard,app);
        var classifier=Source("GmcSmeta.Core","Db/SqlEstimateIdentityCommand.LinkedNewKeyLabel.cs");
        Assert.Contains("if(probe.State==LinkedCatalogKeyState.Present)",classifier);
        Assert.Contains("TryCreateLinkedExistingKeyLabel(conn,tx,opening,fresh,checkpoint",classifier);
        Assert.Contains("deferred_linked_existing_key_selected",classifier);
        Assert.DoesNotContain("SqlWriteExecutor.Execute",app);
    }
}
