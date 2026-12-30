using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class LinkedRetainedLabelSourceTests
{
    private static string Source(string project,string path)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"src",project,path)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src",project,path));
    }
    [Fact]
    public void PureSpellingGuardNeverMintsNativeCatalogAuthority()
    {
        static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
        var row=new SqlEstimateIdentityOriginal.Row(10,3,null,null,false,V("Кран"),V("шт"),V(71L),V(8d),V(null),V("{}"),V("{}"));
        Assert.True(SqlEstimateIdentityCommand.TryLinkedRetainedText(row,"name","кран",out var changed));
        Assert.NotNull(changed);Assert.Equal(V("Кран"),changed!.Expected);Assert.Equal(V("кран"),changed.Desired);
        Assert.True(SqlEstimateIdentityCommand.TryLinkedRetainedText(row,"unit","ШТ",out var unit));Assert.Equal(V("ШТ"),unit!.Desired);
        Assert.False(SqlEstimateIdentityCommand.TryLinkedRetainedText(row,"name","Кран",out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedRetainedText(row,"name","Клапан",out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedRetainedText(row,"unit","м",out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedRetainedText(row with {Catalog=V(null)},"name","кран",out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedRetainedText(row with {Catalog=V(0L)},"name","кран",out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedRetainedText(row with {Manual=V(1d)},"name","кран",out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedRetainedText(row with {StageSource=2},"name","кран",out _));
        Assert.False(SqlEstimateIdentityCommand.TryLinkedRetainedText(row,"qty","7",out _));
        var identity=new SqlEstimateIdentityOriginal(Guid.NewGuid().ToString("N"),new SqlSectionIdentity(13,2,Guid.NewGuid(),"kp","kp",8,null,null,"",null,null,null,false,true),[row]){EstimateCells=true};
        var ordinary=SqlEstimateIdentityCommand.Create(identity,"name",[10L],"кран",Guid.NewGuid(),Guid.NewGuid());
        Assert.False(ordinary.IsLinkedRetainedCatalogText);Assert.Null(ordinary.RetainedCatalogId);
    }
    [Fact]
    public void SeparateNativeCopyAndRetainedKeyProofBothDirections()
    {
        var core=Source("GmcSmeta.Core","Db/SqlEstimateIdentityCommand.LinkedRetainedLabel.cs");
        foreach(var guard in new[]{"key!=Catalog.Key(name,unit)","fresh.IsLinkedReadIn(tx)","checkpoint.IsLinkedReadIn(tx)",
            "LinkedRestCopyWitness.Capture(conn,tx,fresh,checkpoint,[root],token)","pair.Copy!=copy","pair.MatchesIdentity(row)",
            "ReadLinkedCopyCatalog(conn,tx,copy,token)","if(!proof.CheckBoundKey(conn,tx,row,token))return null;","pair.RetainedLabelDependencies(field)","SqlWriteBinaryCodec.Target(writer,e.Target)",
            "SqlWriteBinaryCodec.Scalar(writer,e.Expected)","pair.SharedScopes()","SqlWriteEntity.CatalogItem,Bound,SqlWriteScopeRole.Identity",
            "before==opening&&after==changed||before==changed&&after==opening","CheckBoundKey(conn,tx,expected,token)",
            "pair.CheckRetainedLabelNative(conn,tx,field","requiredId:Bound","native.TryGetValue(Bound,out var value)&&value.MatchesNative(key)",
            "delta.Before==proof.Bound&&delta.After==proof.Bound","estimate_linked_retained_catalog","estimate_linked_retained_pair"})Assert.Contains(guard,core);
        var command=Source("GmcSmeta.Core","Db/SqlEstimateIdentityCommand.cs");
        Assert.Contains("RetainedCatalogId=retained.Bound",command);Assert.Contains("linkedRetainedLabel:linkedRetainedLabel",command);
        Assert.Contains("MatchesLinkedRetainedCatalogArtifact(receipt)",command);Assert.Contains("linkedRetainedLabel?.Scopes()",command);
        var sql=Source("GmcSmeta.Core","Db/SqlEstimateIdentityCommand.Sql.cs");
        Assert.Contains("retained.RequireCurrent(conn,tx,expected[selected[0]],token)",sql);
        Assert.Contains("bound.Before!=retained.Bound||bound.After!=retained.Bound",sql);
        Assert.Contains("boundTerminal.Before!=retainedTerminal.Bound||boundTerminal.After!=retainedTerminal.Bound",sql);
        Assert.Contains("!IsLinkedRetainedCatalogText &&",sql);
        var pair=Source("GmcSmeta.Core","Db/SqlEstimateIdentityCommand.LinkedRestCopyWitness.cs");
        Assert.Contains("RetainedLabelDependencies(string field)",pair);Assert.Contains("CheckRetainedLabelNative(SqlConnection",pair);
        Assert.Contains("lockRanges:tx.IsolationLevel==IsolationLevel.ReadCommitted",pair);
        var history=Source("GmcSmeta.App","EstimateView.CostTabIdentity.cs");
        Assert.Contains("text.MatchesLinkedRetainedCatalogIntent(original)",history);
        Assert.Contains("text.MatchesLinkedRetainedCatalogArtifact(receipt)",history);
    }
    [Fact]
    public void OneDeferredLabelOnlyAfterActualQuantityReceiptAndNativeCurrentPublication()
    {
        var app=Source("GmcSmeta.App","EstimateView.DeferredLinkedLabel.cs");
        foreach(var guard in new[]{"Running:true,CompanyRows:{Count:1} roots,LinkedQuantities:{} series,Accepted:[var prior]",
            "prior.Command.Adapter is not SqlEstimateIdentityCommand {IsLinkedRestCopyQuantity:true}","series.MatchesForwardCommand(writer,original,prior.Id)",
            "new[]{prior.Id,priorCopy,row.Id,child}.Distinct().Count()!=4","series.HasRestCopy(row.Id)","series.CanReserve(original,parent.Original,document,parent.Cursor,row.Source)",
            "ReferenceEquals(edit.Original,identity)","TryLinkedRetainedText(native!,field,input,out var change)","CaptureDeferredPositionPair(row.Id,copy)",
            "row.Name==desired||row.Name==tail.Input","row.Unit==desired||row.Unit==tail.Input",
            "tail.Session==_scopedSession&&tail.Visit==_scopedEstimateVisit","ReferenceEquals(tail.Items,EstimateGrid.ItemsSource)&&ReferenceEquals(tail.Burst.Document,_estimate)",
            "proof.SetEquals([receipt.OperationId])","OwnReceipt(writer,receipt,tail.Session,tail.Identity)","FromOwnReadback:true",
            "SqlLinkedFinancialGraph.IsExactCellChange(tail.Opening.Original.Graph,basis.Original.Graph","native==tail.Native",
            "checkpoint.Cursor.IsSameCompletedCheckpoint(cursor)","SqlLinkedFinancialGraph.Same(fresh.Graph,basis.Original.Graph)",
            "TryCreateLinkedRetainedLabel(conn,tx,identity,fresh,checkpoint","ReferenceEquals(h.Prepared,prepared)",
            "prepared.Intent.Changes.SequenceEqual([h.Tail.Change])","preparedRecovery:tail.Recovery,linkedLabelDispatch:h",
            "LinkedCompanyTextTerminal(terminal,prepared,_scopedUndo[^1].Result,tail.Session)","if(!StartupTrace.Enabled)return;","ReferenceEquals(_scopedUndo[^2].Result.Receipt,h.Receipt)","_scopedConfirmedReadback is null",
            "after.Cursor.IsCompletedContinuationOf(basis.Cursor)","nativeBefore.Graph.HasCompleteNativeSnapshot&&after.Original.Graph.HasCompleteNativeSnapshot",
            "SqlLinkedFinancialGraph.Same(nativeBefore.Graph,basis.Original.Graph)","old.Equals(tail.Change.Expected)",
            "SqlLinkedFinancialGraph.Same(nativeBefore.Graph.ProjectCell(tail.Change),after.Original.Graph)","mask==31?\"deferred_linked_label_confirmed_exact\""})Assert.Contains(guard,app);
        Assert.DoesNotContain("new ContractCellSaveQueue",app);Assert.DoesNotContain("SqlWriteExecutor.Execute",app);
        var ready=Source("GmcSmeta.App","EstimateView.ScopedDiscount.cs");
        Assert.Contains("OwnsDeferredLinkedLabelDispatch(linkedLabelDispatch)",ready);Assert.Contains("DeferredLinkedLabelPreparedCurrent(linkedLabelDispatch,prepared)",ready);
        Assert.Contains("RejectDeferredLinkedLabelTail(labelBurst,",ready);
        Assert.Contains("DeferredLinkedLabelPending||",Source("GmcSmeta.App","EstimateView.DeferredFinancialCell.cs"));
        var reload=Source("GmcSmeta.App","EstimateView.xaml.cs");
        Assert.Contains("StageDeferredLinkedLabelReadback(loaded,scopedContinuation,request)",reload);
        Assert.Contains("MarkDeferredLinkedLabelPublished(loaded,request)",reload);
        Assert.Contains("FinishDeferredLinkedLabelReadback(request,token)",reload);
    }
}
