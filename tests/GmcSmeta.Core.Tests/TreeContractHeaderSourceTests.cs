namespace GmcSmeta.Core.Tests;

public sealed class TreeContractHeaderSourceTests
{
    [Fact]
    public void ContractTreeCanOpenUnopenedDocumentAndWaitForItsExactOwnedHeader()
    {
        var tree = AppResourceSource.ReadSource("MainWindow.xaml.cs");
        var menu = tree.Split("bool CanPrepareTreeHeader()", StringSplitOptions.None)[1]
            .Split("if (menuNonce is not null && SqlRuntimeAdmission.Active", StringSplitOptions.None)[0];
        Assert.Contains("menuMode == NavigationMode.Contracts", menu);
        Assert.Contains("_openDocumentId != doc.Id", menu);
        Assert.Contains("parent is { Archived: false }", menu);
        Assert.Contains("EstimateView.IsOwnedContractHeaderDocument(doc)", menu);
        Assert.Contains("ownedEdit is not null || CanPrepareTreeHeader()", menu);
        Assert.Contains("PageHost.Content is not EstimateView { CanTransferDocument: false }", menu);
        Assert.Contains("OpenEstimate(doc.Id);", menu);
        Assert.Contains("ReferenceEquals(NavigationTree.SelectedItem, target)", menu);
        Assert.Contains("ScopedShellCursor?.IsCompletedContinuationOf(shown) == true", menu);
        Assert.Contains("view.RequestOwnedHeaderEdit(doc, connection, nonce, shown,", menu);
        Assert.Contains("editOwner: SameSelection", menu);
    }

    [Fact]
    public void ExistingEditorRechecksTreeOwnerBeforeModalAndFifoWithoutWideningDocumentKinds()
    {
        var source = AppResourceSource.ReadSource("EstimateView.ScopedContractHeader.cs");
        Assert.Contains("!doc.Locked && !doc.IsKpArchived", source);
        Assert.Contains("Kind: \"kp\" or \"dop\", IsStage: false, StageRest: false,", source);
        Assert.Contains("LegalIdentity: { ActiveCard: true, AgreementId: > 0 }", source);
        var request = source.Split("internal void RequestOwnedHeaderEdit(", StringSplitOptions.None)[1]
            .Split("internal void RunAfterOwnedEstimateRead(", StringSplitOptions.None)[0];
        Assert.Contains("RunAfterOwnedEstimateRead(target, connection, nonce,", request);
        Assert.Contains("editOwner?.Invoke() == false", request);
        var editor = source.Split("private async Task EditScopedContractHeaderAsync(", StringSplitOptions.None)[1]
            .Split("private async Task OpenScopedKpPhaseAsync", StringSplitOptions.None)[0];
        Assert.Contains("bool OwnerBeforeAdmission() => editOwner?.Invoke() != false", editor);
        Assert.Contains("bool Current() => OwnerBeforeAdmission() && ScopedContractHeaderCurrent(snapshot)", editor);
        Assert.Contains("ownerBeforeAdmission: OwnerBeforeAdmission", editor);
    }
}
