namespace GmcSmeta.Core.Tests;

public sealed class KsExtraQuantityCommitSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App"))) root=root.Parent;
        return File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App",name));
    }

    [Fact]
    public void CellEditEndingRetainsExactOwnerAndLeavesTheSharedReadGateClosedUntilWpfCommit()
    {
        var scoped=Source("ActsEditorView.ScopedWrites.cs");
        var start=scoped.IndexOf("if(row.OutOfKp)",scoped.IndexOf("private void CommitScopedQuantity(",StringComparison.Ordinal),StringComparison.Ordinal);
        var end=scoped.IndexOf("if(_scopedInputs?.Quantities.TryGetValue",start,StringComparison.Ordinal);
        var inline=scoped[start..end];
        Assert.DoesNotContain("CaptureScopedReadTarget()",inline);
        Assert.Contains("Window.GetWindow(this) is not {IsLoaded:true} owner",inline);
        Assert.Contains("ReferenceEquals(ScopedReadCursor,cursor)",inline);
        Assert.Contains("ReferenceEquals(_scopedInputs,inputs)",inline);
        Assert.Contains("ReferenceEquals(ActGrid.ItemsSource,source)",inline);
        Assert.Contains("ReferenceEquals(Window.GetWindow(this),owner)",inline);
        Assert.Contains("KsReadRevisionPolicy.IsSameGeneration(",inline);
        var prepare=scoped[scoped.IndexOf("private async Task CommitScopedExtraQuantityAsync(",StringComparison.Ordinal)..
            scoped.IndexOf("private bool NeedsScopedQuantityGraph(",StringComparison.Ordinal)];
        var yield=prepare.IndexOf("await Task.Yield();",StringComparison.Ordinal);
        var sameRow=prepare.IndexOf("ReferenceEquals(edit.CurrentEditItem,row)",StringComparison.Ordinal);
        var finish=prepare.IndexOf("GridEditInteraction.FinishIdleRowEdit(ActGrid)",StringComparison.Ordinal);
        var capture=prepare.IndexOf("CaptureScopedReadTarget()",StringComparison.Ordinal);
        Assert.True(yield>=0 && yield<sameRow && sameRow<finish && finish<capture);
        Assert.Contains("!SameView() || CaptureScopedReadTarget()",prepare);
        Assert.Equal(3,prepare.Split("!IsCurrentReadCommand(target) || !SameView()",StringSplitOptions.None).Length-1);
        var read=Source("ActsEditorView.Export.cs");
        Assert.Contains("GridEditInteraction.HasLayoutBlockingEdit(ActGrid) || ScopedChargeHasPendingInput()",read);
    }

    [Fact]
    public void SummaryStaysOnTheActUntilExtraPreflightAndWriteFinish()
    {
        var read=Source("ActsEditorView.xaml.cs");
        var workspace=read[read.IndexOf("private bool HasWorkspaceActivity(",StringComparison.Ordinal)..
            read.IndexOf("internal bool CanNavigateWorkspace",StringComparison.Ordinal)];
        Assert.Contains("_scopedExtraQuantityPreparing",workspace);
        var scoped=Source("ActsEditorView.ScopedWrites.cs");
        var begin=scoped.IndexOf("_scopedExtraQuantityPreparing=true;",StringComparison.Ordinal);
        var yield=scoped.IndexOf("await Task.Yield();",begin,StringComparison.Ordinal);
        Assert.True(begin>=0 && yield>begin);
        var prepare = scoped[scoped.IndexOf("private async Task CommitScopedExtraQuantityAsync(",StringComparison.Ordinal)..
            scoped.IndexOf("private bool NeedsScopedQuantityGraph(",StringComparison.Ordinal)];
        Assert.Contains("finally",prepare);
        Assert.Contains("if(draft is not null) row.CompleteQuantityPreview(draft,PendingCellOutcome.Rejected);",prepare);
        Assert.Contains("_scopedExtraQuantityPreparing=false;",prepare);
        var admission=scoped[scoped.IndexOf("private bool ScopedCommandReady",StringComparison.Ordinal)..
            scoped.IndexOf("private bool ScopedSignatureCanSubmit",StringComparison.Ordinal)];
        Assert.DoesNotContain("_scopedExtraQuantityPreparing",admission);
        Assert.DoesNotContain("HasCacheActivity",admission);
    }
}
