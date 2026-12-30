namespace GmcSmeta.Core.Tests;

public sealed class CleanDocumentDepartureSourceTests
{
    [Fact]
    public void DirectAndSelectedOrdinaryDocumentNavigationRetainOriginalTransferGuard()
    {
        var shell=AppResourceSource.ReadSource("MainWindow.xaml.cs");
        var selected=shell.Split("private void NavigationTree_SelectedItemChanged",2)[1]
            .Split("private DirectorView CreateDirectorView",2)[0];
        var retirement=selected.IndexOf("PrepareCleanDocumentDeparture(destination, owner, node)",StringComparison.Ordinal);
        var leave=selected.IndexOf("!CanLeaveScopedEstimate()",StringComparison.Ordinal);
        Assert.True(retirement>0&&leave>retirement);
        Assert.Contains("destination.Id != _openDocumentId",selected[..retirement]);
        Assert.Contains("RefuseReverseCopyOnlySelection(node)",selected[..retirement]);
        Assert.Contains("QueueBlockedNavigationSelection(owner)",selected[leave..]);
        Assert.Contains("if (!owner.Matches(CaptureTreeSelectionOwner())) return;",selected[leave..]);
        var direct=shell.Split("private async void OpenEstimate(int contractId",2)[1]
            .Split("ActivateDocumentsWorkspace();",2)[0];
        retirement=direct.IndexOf("PrepareCleanDocumentDeparture(target, CaptureTreeSelectionOwner())",StringComparison.Ordinal);
        leave=direct.IndexOf("if (!CanLeaveScopedEstimate()) return;",StringComparison.Ordinal);
        Assert.True(retirement>0&&leave>retirement);
        Assert.Contains("focusPosition is null && !showStages && !showActs",direct[..retirement]);
        Assert.Contains("OpenScopedEstimate(target",direct[leave..]);
        var strict=shell.Split("private bool CanLeaveScopedEstimate()",2)[1].Split("private void ShowHome()",2)[0];
        Assert.Contains("editing.CanTransferDocument || editing.CanLeaveCleanOpening",strict);
        Assert.DoesNotContain("HasNestedCacheActivity",strict);
        Assert.DoesNotContain("PrepareCleanDocumentDeparture",strict);
    }

    [Fact]
    public void PassiveReadRetirementRechecksExactShellPageCursorAndDestination()
    {
        var helper=AppResourceSource.ReadSource("MainWindow.DeferredDocumentNavigation.cs")
            .Split("private bool PrepareCleanDocumentDeparture",2)[1].Split("private bool TryDeferDocumentSelection",2)[0];
        var parts=helper.Split("TryRetireCleanSidebarRead(editor,destination);",2);
        Assert.Equal(2,parts.Length);
        var before=parts[0];
        Assert.Contains("!DeferredOrdinaryKp(destination)",before);
        Assert.Contains("!DeferredOrdinaryKp(source)",before);
        Assert.Contains("sourceId==destination.Id",before);
        Assert.Contains("editor.HasDocumentSwitchInput || editor.HasUnsettledCacheWrites || editor.HasCellRecovery",before);
        Assert.Contains("!RootLayout.IsEnabled",before);
        Assert.Contains("IsEnabled && RootLayout.IsEnabled",before);
        Assert.Contains("KpCopyUndoAffects(destination.Id) ||",before);
        Assert.Contains("!KpCopyUndoAffects(destination.Id)",before);
        Assert.Contains("owner.Matches(CaptureTreeSelectionOwner())",before);
        Assert.Contains("IsCurrentEstimatePage(sourceId,source.ObjectId,editor)",before);
        Assert.Contains("editor.MatchesDocumentIdentity(source)",before);
        Assert.Contains("DocumentLocallyCurrent(destination)",before);
        Assert.Contains("_docs.Any(d=>ReferenceEquals(d,destination))",before);
        Assert.Contains("ReferenceEquals(cursor,editor.ScopedCursor) && ReferenceEquals(shellCursor,ScopedShellCursor)",before);
        Assert.Contains("ReferenceEquals(selectedTarget.Tag,destination)",before);
        Assert.Contains("ReferenceEquals(NavigationTree.SelectedItem,selectedTarget)",before);
        Assert.Contains("!Application.Current.Windows.OfType<Window>()",before);
        Assert.Contains("return Current();",parts[1]);
        Assert.DoesNotContain("CancelMaterialsRead",helper);
        Assert.DoesNotContain("SqlWriteExecutor",helper);
    }
}