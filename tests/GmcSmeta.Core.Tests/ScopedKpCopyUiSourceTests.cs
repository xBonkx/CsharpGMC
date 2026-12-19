namespace GmcSmeta.Core.Tests;

public sealed class ScopedKpCopyUiSourceTests
{
    [Fact]
    public void TreeAndEstimateUseExactlyOneOwnedCopyRouteAndKeepTheLegacyRemainder()
    {
        var shell=AppResourceSource.ReadSource("MainWindow.xaml.cs");
        var relay=shell.Split("internal void CopyCurrentDocument(",2)[1]
            .Split("internal void CreateDopAgreement(",2)[0];
        Assert.Contains("ScopedShellNonce is { } nonce",relay);
        Assert.Contains("RunOwnedKpCopyAsync(doc, nonce)",relay);
        Assert.DoesNotContain("NewContractFlow",relay.Split("return; //",2)[0]);
        Assert.Contains("copyFrom: doc.Id, expectedRevision: revision",relay);
        var menu=shell.Split("var copy = ContextMenuIcons.Create",2)[1].Split("menu.Items.Add(copy);",2)[0];
        Assert.Contains("CanOfferOwnedKpCopy(doc)",menu);
        Assert.Contains("if (menuNonce is null) RunDocumentWrite",menu);
        Assert.Contains("else if (ValidDocumentTarget()",menu);
        Assert.Contains("RunOwnedKpCopyAsync(doc, menuNonce)",menu);
        var editor=AppResourceSource.ReadSource("EstimateView.DocumentActions.cs");
        Assert.Contains("main.CanOfferOwnedKpCopy(document)",editor);
        Assert.Contains("main.CanCopyStageRest(_contractId, _objectId)",editor);
    }

    [Fact]
    public void ExactSourceAndVisitSurviveTheFormAndPublicationDoesNotReplayPendingCopy()
    {
        var source=AppResourceSource.ReadSource("MainWindow.KpCopy.cs");
        var recovery=source.IndexOf("await FinishOwnedKpCopyAsync(previous",StringComparison.Ordinal);
        var capture=source.IndexOf("SqlKpCopyCommand.CaptureAsync(",StringComparison.Ordinal);
        var form=source.IndexOf("new ContractDialog(",StringComparison.Ordinal);
        var guard=source.IndexOf("value.CopyFrom != doc.Id",StringComparison.Ordinal);
        var write=source.IndexOf("_shellTrashOrder.Reserve()",StringComparison.Ordinal);
        Assert.True(recovery>=0 && recovery<capture && capture<form && form<guard && guard<write);
        Assert.Contains("basis.SourceId != doc.Id",source);
        Assert.Contains("copyFromId: doc.Id",source);
        Assert.Contains("dialog.KindCombo.IsEnabled = dialog.EmptyRadio.IsEnabled",source);
        Assert.Contains("allowExcelImport: false",source);
        Assert.Contains("ReferenceEquals(PageHost.Content, origin.Page)",source);
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32(",source);
        var confirm=source.IndexOf("SqlWriteReceipt.RequireConfirmed",StringComparison.Ordinal);
        var response=source.IndexOf("ReadConfirmedAsync(",StringComparison.Ordinal);
        var publish=source.IndexOf("PublishScopedObjectRows(",StringComparison.Ordinal);
        var open=source.IndexOf("OpenEstimate(target.Id);",StringComparison.Ordinal);
        Assert.True(confirm>=0 && confirm<response && response<publish && publish<open);
        Assert.Contains("read.Id == origin.Source.Id",source);
        Assert.Contains("Closing += GuardOwnedKpCopyClose",source);
        var refresh=AppResourceSource.ReadSource("MainWindow.Navigation.cs")
            .Split("private async void RefreshWorkspaceNavigation()",2)[1];
        var pending=refresh.IndexOf("await RecoverOwnedKpCopyAsync()",StringComparison.Ordinal);
        var refreshRead=refresh.IndexOf("Workspace.ReadOwnedNavigationAsync(",StringComparison.Ordinal);
        Assert.True(pending>=0 && pending<refreshRead);
    }

    [Fact]
    public void ExplicitClickExplainsFailureButF5DoesNotRaiseAnotherModal()
    {
        var source=AppResourceSource.ReadSource("MainWindow.KpCopy.cs");
        Assert.Contains("if (showDialog) MessageBox.Show(this, message",source);
        Assert.Contains("ReportOwnedKpCopyFailure(ex, showDialog: true)",source);
        Assert.Contains("ReportOwnedKpCopyFailure(ex, showDialog: false)",source);
        Assert.Contains("Нажмите F5 для сверки без повторной записи.",source);
    }


    [Fact]
    public void F5DoesNotRevealTheCopyWhileTheDocumentsWorkspaceIsHidden()
    {
        var source=AppResourceSource.ReadSource("MainWindow.KpCopy.cs");
        var gate=source.Split("private bool KpCopyViewCurrent(",2)[1]
            .Split("private void GuardOwnedKpCopyClose(",2)[0];
        Assert.Contains("DocumentsWorkspaceSurface.IsVisible",gate);
        var finish=source.Split("private async Task FinishOwnedKpCopyAsync(",2)[1];
        var sections=finish.Split("PublishScopedObjectRows(fresh);",2);
        Assert.Contains("!KpCopyViewCurrent(origin, origin.Generation)",sections[0]);
        Assert.Contains("KpCopyViewCurrent(origin, origin.Generation + 1)",sections[1]);
    }

}
