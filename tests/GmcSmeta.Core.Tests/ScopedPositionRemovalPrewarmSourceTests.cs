namespace GmcSmeta.Core.Tests;

public sealed class ScopedPositionRemovalPrewarmSourceTests
{
    [Fact]
    public void DelDefersOnlyPassiveMaterialsPrewarmUntilItsOwnConfirmationAndSubmitSettle()
    {
        var deletion=Source("EstimateView.DeleteQueue.cs");
        var admission=deletion[deletion.IndexOf("private bool CanRemoveScopedPosition",StringComparison.Ordinal)..
            deletion.IndexOf("private async Task RemoveScopedPositionAsync",StringComparison.Ordinal)];
        Assert.Contains("!_scopedPositionRemovalPreparing",admission);
        Assert.Contains("!HasNestedCacheActivity",admission);
        Assert.Contains("SupportsPositionRemoval",admission);
        var remove=deletion[deletion.IndexOf("private async Task RemoveScopedPositionAsync",StringComparison.Ordinal)..
            deletion.IndexOf("private bool CanQueuePositionDelete",StringComparison.Ordinal)];
        var pin=remove.IndexOf("_scopedPositionRemovalPreparing=true;",StringComparison.Ordinal);
        var prepare=remove.IndexOf("await SqlEstimateIdentityCommand.PreparePositionRemovalAsync",StringComparison.Ordinal);
        var dialog=remove.IndexOf("new DeletePositionsDialog",StringComparison.Ordinal);
        var submit=remove.IndexOf("await SubmitScopedEstimateAsync",StringComparison.Ordinal);
        var unwind=remove.IndexOf("finally",StringComparison.Ordinal);
        var release=remove.IndexOf("_scopedPositionRemovalPreparing=false;",StringComparison.Ordinal);
        var prewarmAgain=remove.IndexOf("ScheduleMaterialsPrewarm();",StringComparison.Ordinal);
        Assert.True(pin>=0 && pin<unwind && unwind<release && release<prewarmAgain);
        Assert.Contains("await RemoveOrdinaryScopedPositionAsync(selected,snapshot)",remove[pin..unwind]);
        Assert.Contains("await RemoveScopedAreaAsync(selected,snapshot)",remove[pin..unwind]);
        Assert.True(prewarmAgain<prepare && prepare<dialog && dialog<submit);
        Assert.Contains("if(!ConfirmCurrent())return;",remove[prepare..dialog]);
        Assert.Contains("if(!ConfirmCurrent())return;",remove[dialog..submit]);
        Assert.Contains("ownerBeforeAdmission:OwnerCurrent",remove);
        Assert.Contains("_scopedFeedCursor.Version==cursor.Version",remove);
        Assert.Contains("!watch.Changed",remove);
        Assert.Contains("!HasActiveEstimateEdit() && !HasNestedCacheActivity",remove);
        Assert.Contains("bool Current()=>OwnerCurrent() && ScopedEstimateReady(snapshot)",remove);
        Assert.DoesNotContain("_pendingWrites",remove); // this is not a document write lock

        var prewarm=Source("EstimateView.Materials.Prewarm.cs");
        var callback=prewarm[prewarm.IndexOf("private void ScheduleMaterialsPrewarm()",StringComparison.Ordinal)..
            prewarm.IndexOf("private bool CanPrewarmMaterials",StringComparison.Ordinal)];
        Assert.Contains("if (!CanPrewarmMaterials || _scopedCursor is not { } current) return;",callback);
        Assert.Contains("DispatcherPriority.ApplicationIdle",callback);
        var gate=prewarm[prewarm.IndexOf("private bool CanPrewarmMaterials",StringComparison.Ordinal)..
            prewarm.IndexOf("private bool MaterialsPreparedCurrent",StringComparison.Ordinal)];
        Assert.Contains("!_scopedPositionRemovalPreparing",gate);
        Assert.Contains("CanReadSettledEstimate",gate);
        Assert.Contains("!HasActiveCostGridEdit()",gate);
        // No changes to explicit foreground loading, nested write admission or
        // otherwise independent Estimate keyboard edits are needed for this race.
        Assert.DoesNotContain("_scopedPositionRemovalPreparing",Source("EstimateView.Materials.cs"));
        Assert.DoesNotContain("_scopedPositionRemovalPreparing",Source("EstimateView.ScopedCells.cs"));
        Assert.DoesNotContain("_scopedPositionRemovalPreparing",Source("EstimateView.xaml.cs"));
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
