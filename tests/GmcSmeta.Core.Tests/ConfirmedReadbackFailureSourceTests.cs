namespace GmcSmeta.Core.Tests;

public sealed class ConfirmedReadbackFailureSourceTests
{
    private static string App(string file)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App","App.xaml")))
            root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App",file)).Replace("\r\n","\n");
    }

    [Fact]
    public void ConfirmedReadFailurePreservesReadOnlyPacketBeforeRetiringPublication()
    {
        var route=App("EstimateView.xaml.cs");
        // The entire normal native route is unchanged. The retained packet
        // is admitted only after the actual current read preflight.
        var start=route.IndexOf("if(_scopedCellBurst?.ReadbackFailure is {} retainedFailure)",StringComparison.Ordinal);
        var native=route.IndexOf("ReadOwnedEstimateSnapshotAsync(scopedNonce, token",start,StringComparison.Ordinal);
        Assert.True(start>=0&&native>start);
        Assert.Contains("prefetchedScoped is not null || ownedMoveReadback || scopedNonce is null",route[start..native]);
        Assert.Contains("cellReadback is not null ||",route[start..native]);
        Assert.Contains("!TryCaptureRetainedConfirmedReadback(retainedFailure,request,cancellation,out cellReadback)",route[start..native]);
        Assert.Contains("return;",route[start..native]);
        Assert.Contains("sparse: cellReadback",route[native..]);
        var failure=route.IndexOf("if(!readbackPublicationBegun && confirmedReadbackFailure is {} sameOwner",StringComparison.Ordinal);
        var arm=route.IndexOf("TryRetainConfirmedReadbackFailure(sameOwner,request,cancellation);",failure,StringComparison.Ordinal);
        var blank=route.IndexOf("_publishedEstimateRevision = \"\";",arm,StringComparison.Ordinal);
        Assert.True(failure>=0&&arm>failure&&blank>arm);
        Assert.Contains("ex is not (SqlWriteDependencyException or OperationCanceledException)",route[failure..arm]);
        Assert.Contains("readbackPublicationBegun = true;\n                _estimateReadbackPublicationPending = true;",route);
        Assert.Contains("!VerifyScopedFinancialReadback(loaded, scopedContinuation)",route);
    }

    [Fact]
    public void OnlyTheExactRetainedOwnerCanRecollectKnownReceiptsWithoutRearmingFailure()
    {
        var owner=App("EstimateView.ConfirmedReadbackFailure.cs");
        var collector=App("EstimateView.ScopedCells.cs");
        Assert.Contains("private CellReadback? CollectCellReadback() => CollectCellReadbackCore(null);",collector);
        Assert.Contains("(_publishedEstimateRevision.Length == 0 || _publishedEstimateRevision != _serverRevision) &&\n                !CanCollectRetainedConfirmedReadback(retained)",collector);
        Assert.Contains("retained is not null && _publishedEstimateRevision.Length==0",owner);
        Assert.DoesNotContain("!retained.ReadStarted",owner);
        Assert.Contains("ReferenceEquals(retained.Owner.Burst.ReadbackFailure,retained)",owner);
        Assert.Contains("owner.Burst.ReadbackFailure is not null || !ConfirmedReadbackOwnerCurrent(owner)",owner);
        Assert.Contains("ReferenceEquals(owner.Queue,_scopedQueue)",owner);
        Assert.Contains("ReferenceEquals(owner.AttachFloor,_scopedAttachFloor)",owner);
        Assert.Contains("owner.Visit==_scopedEstimateVisit && owner.Mode==_visibleEstimateMode && owner.Revision==_serverRevision",owner);
        Assert.Contains("_saveError is null && _scopedUnresolved is null",owner);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(owner.Session,input.Command.Intent,input.Completion.Result.ScopedResult)",owner);
        Assert.Contains("terminal.Count==_scopedCellReadbacks.Count",owner);
        var recollect=owner.IndexOf("var fresh=CompleteCellReadback(CollectCellReadbackCore(retained));",StringComparison.Ordinal);
        var exact=owner.IndexOf("!SameConfirmedReadback(retained.Owner,fresh)",recollect,StringComparison.Ordinal);
        var consume=owner.IndexOf("retained.ReadStarted=true;",exact,StringComparison.Ordinal);
        Assert.True(recollect>=0&&exact>recollect&&consume>exact);
        Assert.DoesNotContain("ExecutePrepared",owner);
        Assert.DoesNotContain("_saveAwaitingReadback = false",owner);
        Assert.DoesNotContain("_publishedEstimateRevision =",owner);
    }
}
