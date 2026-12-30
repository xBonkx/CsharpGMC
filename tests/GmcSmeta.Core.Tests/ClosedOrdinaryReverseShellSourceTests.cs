namespace GmcSmeta.Core.Tests;

public sealed class ClosedOrdinaryReverseShellSourceTests
{
    [Fact]
    public void ActualRestrictedLayoutKeepsOnlyCounterpartTreeRouteAndRestoresOwnedControls()
    {
        var helper=AppResourceSource.ReadSource("MainWindow.ReverseOrdinaryShell.cs");
        var xaml=AppResourceSource.ReadSource("MainWindow.xaml");
        Assert.Contains("x:Name=\"SidebarHeaderControls\"",xaml);
        Assert.Contains("x:Name=\"WorkspaceControls\"",xaml);
        Assert.Contains("SidebarHeaderControls.IsEnabled=false",helper);
        Assert.Contains("WorkspaceControls.IsEnabled=false",helper);
        Assert.Contains("SidebarSplitter.IsEnabled=false",helper);
        Assert.Contains("shell.SidebarHeaderControls.IsEnabled=headerEnabled",helper);
        Assert.Contains("shell.WorkspaceControls.IsEnabled=workspaceEnabled",helper);
        Assert.Contains("shell.SidebarSplitter.IsEnabled=splitterEnabled",helper);
        Assert.DoesNotContain("RootLayout.IsEnabled =",helper);
        Assert.DoesNotContain("RootLayout.IsEnabled=",helper);
        var shell=AppResourceSource.ReadSource("MainWindow.xaml.cs");
        var menu=shell.Split("internal ContextMenu BuildNavigationContextMenu",2)[1];
        Assert.Contains("if(ReverseCopyOnlyActive)return BuildReverseCopyOnlyMenu(target);",menu);
        var restricted=helper.Split("private ContextMenu BuildReverseCopyOnlyMenu",2)[1]
            .Split("private bool ReverseTreeExpander",2)[0];
        Assert.Contains("ReferenceEquals(node,target)",restricted);
        Assert.Contains("CanJoinReverseFirstTrash(doc)",restricted);
        Assert.Contains("BindOwnedKpCopyFromTree(menu,item,doc,first.Nonce,Current)",restricted);
        Assert.DoesNotContain("ExecutePrepared",restricted);
        Assert.DoesNotContain("OpenEstimate",restricted);
        Assert.DoesNotContain("RunOwnedEmptyTrashAsync",restricted);
    }

    [Fact]
    public void RestrictedTreeSelectionAndGlobalKeyboardFailClosedEvenWhenRootStaysEnabled()
    {
        var helper=AppResourceSource.ReadSource("MainWindow.ReverseOrdinaryShell.cs");
        var shell=AppResourceSource.ReadSource("MainWindow.xaml.cs");
        Assert.Contains("HandleReverseCopyOnlyTreeInput(e)",shell);
        Assert.Contains("ToggleButton{Name:\"Expander\"}",helper);
        Assert.Contains("!ReverseTreeExpander",helper);
        Assert.Contains("KeyboardFocusChangedEventArgs{NewFocus:TreeViewItem}",helper);
        var select=shell.Split("private void NavigationTree_SelectedItemChanged",2)[1]
            .Split("private DirectorView",2)[0];
        Assert.True(select.IndexOf("++_treeSelectionVersion",StringComparison.Ordinal) <
            select.IndexOf("RefuseReverseCopyOnlySelection(node)",StringComparison.Ordinal));
        Assert.True(select.IndexOf("RefuseReverseCopyOnlySelection(node)",StringComparison.Ordinal) <
            select.IndexOf("OpenEstimate(doc.Id)",StringComparison.Ordinal));
        var refusal=helper.Split("private bool RefuseReverseCopyOnlySelection",2)[1]
            .Split("private bool RefuseReverseCopyOnlyKeyboard",2)[0];
        Assert.Contains("selection!=_treeSelectionVersion",refusal);
        Assert.Contains("visit!=_estimateOpenGeneration",refusal);
        Assert.Contains("PageHost.Content is not null||_openDocumentId is not null",refusal);
        Assert.Contains("node.IsSelected=false",refusal);
        Assert.DoesNotContain("OpenEstimate",refusal);
        Assert.Contains("RefuseReverseCopyOnlyKeyboard(e) || !_ready",shell);
        Assert.Contains("RefuseReverseCopyOnlyKeyboard(e)",AppResourceSource.ReadSource("MainWindow.Navigation.cs"));
        Assert.Contains("!ReverseCopyOnlyActive",AppResourceSource.ReadSource("MainWindow.ExcelImport.cs"));
        Assert.Contains("e.Handled=true",helper.Split("private bool RefuseReverseCopyOnlyKeyboard",2)[1]);
    }

    [Fact]
    public void OnlyExactNeutralDifferentObjectPairMayUseAddressedQueueAndUnknownRemainsBlocked()
    {
        var helper=AppResourceSource.ReadSource("MainWindow.ReverseOrdinaryShell.cs");
        Assert.Contains("NavigationTree.SelectedItem is null",helper);
        Assert.Contains("PageHost.Content is null && _openDocumentId is null",helper);
        Assert.Contains("TrashCommand {Kind:TrashCommand.PopulatedFixtureKind}",helper);
        Assert.Contains("ReferenceEquals(trash.Command.Adapter,first.Prepared.Adapter)",helper);
        Assert.Contains("doc.ObjectId!=first.Source.ObjectId && doc.Id!=first.Source.Id",helper);
        Assert.Contains("LayoutActive:true,NativePending:true",helper);
        Assert.Contains("_emptyKpTrashBusy||_emptyKpTrashPending is not null",helper);
        var pair=AppResourceSource.ReadSource("MainWindow.IndependentOrdinaryShell.cs");
        Assert.Contains("reverse.Prepared.DomainScope.ConflictsWith(prepared.DomainScope)",pair);
        Assert.Contains("origin.TreeAdmission.Selection!=reverse.Selection",pair);
        var copy=AppResourceSource.ReadSource("MainWindow.KpCopy.cs");
        Assert.Contains("(!HasForwardTrashToSettle || CanJoinReverseFirstTrash(doc))",copy);
        Assert.Contains("if(HasForwardTrashToSettle && closed?.ReverseFirst is null)",copy);
        Assert.Contains("if(ticket.HasQueueAdmission && closed.ReverseFirst is {} first)",copy);
        Assert.Contains("closed.Trash=first.Prepared",copy);
        var trash=AppResourceSource.ReadSource("MainWindow.EmptyKpTrash.cs");
        Assert.Contains("restricted=EnterReverseCopyOnlyLayout(first)",trash);
        Assert.Contains("RootLayout.IsEnabled = false",trash);
        Assert.Contains("restricted?.Dispose()",trash);
        Assert.Contains("overlap is null && first is null ? _shellTrashOrder.Reserve()",trash);
        Assert.Contains("if(first is not null)first.NativePending=false",trash);
    }
}
