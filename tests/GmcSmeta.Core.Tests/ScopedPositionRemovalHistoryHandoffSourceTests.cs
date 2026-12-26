namespace GmcSmeta.Core.Tests;

public sealed class ScopedPositionRemovalHistoryHandoffSourceTests
{
    [Fact]
    public void IdentityHistorySeparatesIdlePreflightFromReservedFifoHandoffAndDefersPassivePrewarm()
    {
        var source=Source("EstimateView.ExcelReplace.cs");
        var route=source[source.IndexOf("private async Task<bool> TryRunScopedExcelReplacementHistoryAsync",StringComparison.Ordinal)..];
        var owner=route.IndexOf("bool Current()=>",StringComparison.Ordinal);
        var handoff=route.IndexOf("bool Handoff()=>Current() && ScopedIdentityHandoffReady();",StringComparison.Ordinal);
        var pin=route.IndexOf("if(removal)_scopedPositionRemovalPreparing=true;",StringComparison.Ordinal);
        var inverse=route.IndexOf("var inverse=await Task.Run",StringComparison.Ordinal);
        var check=route.IndexOf("if(!Current() || !Ready())return true;",StringComparison.Ordinal);
        var submit=route.IndexOf("await SubmitScopedEstimateAsync",StringComparison.Ordinal);
        var release=route.IndexOf("_scopedPositionRemovalPreparing=false;",StringComparison.Ordinal);
        Assert.True(owner>=0 && owner<handoff && handoff<pin && pin<inverse && inverse<check && check<submit && submit<release);
        Assert.DoesNotContain("ScopedIdentityHandoffReady()",route[owner..handoff]);
        Assert.Contains("ReferenceEquals(steps[^1].Command,previous.Command)",route[owner..handoff]);
        Assert.Contains("ReferenceEquals(steps[^1].Result,previous.Result)",route[owner..handoff]);
        Assert.Contains("ReferenceEquals(cursor,_scopedCursor)",route[owner..handoff]);
        Assert.Contains("_scopedFeedCursor?.IsCompletedContinuationOf(cursor)==true",route[owner..handoff]);
        Assert.Contains("!HasActiveEstimateEdit() && !HasNestedCacheActivity",route[owner..handoff]);
        Assert.Contains("if(!Ready())throw",route[..owner]);
        Assert.Contains("ownerBeforeAdmission:Handoff",route[submit..release]);
        Assert.Contains("finally",route[submit..release]);
        Assert.Contains("ScheduleMaterialsPrewarm();",route[release..]);
        Assert.Contains("UpdateUndoButtons();",route[release..]);
        var identity=Source("EstimateView.IdentityCells.cs");
        Assert.Contains("_scopedWritePending && Volatile.Read(ref _pendingWrites) == 1",identity);
        var history=Source("EstimateView.ScopedDiscount.cs");
        var ready=history[history.IndexOf("private bool ScopedHistoryReady",StringComparison.Ordinal)..
            history.IndexOf("private async Task ScopedUndoRedoAsync",StringComparison.Ordinal)];
        Assert.Contains("SqlEstimateIdentityCommand { IsPositionRemoval: true } && _scopedPositionRemovalPreparing",ready);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_scopedSession, source, steps[^1].Result)",ready);
        var reserve=history.IndexOf("_scopedWritePending = true;",history.IndexOf("private async Task SubmitScopedEstimateAsync",StringComparison.Ordinal),StringComparison.Ordinal);
        var dispatch=history.IndexOf("await DispatchScopedEstimateAsync",reserve,StringComparison.Ordinal);
        Assert.True(reserve>=0 && dispatch>reserve);
        Assert.Contains("Interlocked.Increment(ref _pendingWrites)",history[reserve..dispatch]);
        var deletion=Source("EstimateView.DeleteQueue.cs");
        var finish=deletion.IndexOf("_scopedPositionRemovalPreparing=false;",StringComparison.Ordinal);
        Assert.Contains("UpdateUndoButtons();",deletion[finish..deletion.IndexOf("private bool CanQueuePositionDelete",StringComparison.Ordinal)]);
    }

    private static string Source(string name)
    {
        var root=new DirectoryInfo(AppContext.BaseDirectory);
        var relative=Path.Combine("src","GmcSmeta.App",name);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,relative)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,relative));
    }
}
