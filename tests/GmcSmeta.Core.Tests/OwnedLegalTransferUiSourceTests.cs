namespace GmcSmeta.Core.Tests;

public sealed class OwnedLegalTransferUiSourceTests
{
    [Fact]
    public void BothEntriesRequireOwnedAdmissionAndCannotFallIntoLegacy()
    {
        var header = Source("EstimateView.DocumentActions.cs");
        var tree = Source("MainWindow.xaml.cs");
        var legacy = Source("MainWindow.ContractTransfer.cs");
        Assert.Contains("main.CanOfferOwnedLegalTransfer(document)", header);
        Assert.Contains("CanOfferOwnedLegalTransfer(doc)", tree);
        Assert.Contains("if (ScopedShellNonce is not null)", legacy);
        Assert.Contains("RunOwnedLegalTransferAsync(doc)", legacy);
    }

    [Fact]
    public void LegacyTransferRechecksLocalRootAndRepresentedMemberAdmissionAfterDialog()
    {
        var legacy = Source("MainWindow.ContractTransfer.cs");
        var route = legacy.Split("internal void MoveCurrentContract(")[1]
            .Split("private ObjectRow? PickContractTransferDestination(")[0];
        var modal = route.IndexOf("var target = PickContractTransferDestination(", StringComparison.Ordinal);
        var native = route.IndexOf("SqlServerWorkspace.TransferContract(", StringComparison.Ordinal);
        Assert.True(modal >= 0 && native > modal);
        var admission = route[modal..native];
        Assert.Contains("!ObjectMutationCurrent(parent, captured)", admission);
        Assert.Contains("!DocumentLocallyCurrent(doc)", admission);
        Assert.Contains("!_objects.Any(o => Equals(o, target))", admission);
        Assert.Contains("if (!CanStartDocumentMutation(doc))", admission);
        Assert.Contains("foreach(var id in snapshot.DocumentIds)", admission);
        Assert.Contains("var member = _docs.FirstOrDefault(d => d.Id == id);", admission);
        Assert.Contains("member is not null && (member.ObjectId != doc.ObjectId || !CanStartDocumentMutation(member))", admission);
        // Missing/unloaded native members keep the old cached-editor guard; native SQL owns group completeness.
        Assert.DoesNotContain("member is null ||", admission);
        Assert.Contains("_estimateCache.TryGetValue((int)id,out var cached)&&!cached.CanTransferDocument", admission);
        Assert.Contains("SqlServerWorkspace.TransferContract(captured.Connection,doc.Id,snapshot.SourceId,target.Id,snapshot.DocumentIds,snapshot.Revision)", route);
    }

    [Fact]
    public void TreeCanPrepareWithoutBypassingTheActiveEstimateOrSelectionGuards()
    {
        var tree = Source("MainWindow.xaml.cs");
        Assert.Contains("PrepareOwnedLegalTransferFromTree(doc, ValidDocumentTarget)", tree);
        var owned = Source("MainWindow.OwnedLegalTransfer.cs");
        var launch = owned.Split("private void PrepareOwnedLegalTransferFromTree(")[1]
            .Split("private async Task RunOwnedLegalTransferAsync(")[0];
        Assert.Contains("!targetCurrent() || !CanPrepareOwnedLegalTransfer(doc) || !CanLeaveScopedEstimate()", launch);
        Assert.Contains("OpenEstimate(doc.Id);", launch);
        Assert.Contains("IsCurrentEstimatePage(doc.Id, doc.ObjectId, view)", launch);
        var whenLoaded = launch[launch.IndexOf("view.RunAfterOwnedEstimateRead(", StringComparison.Ordinal)..];
        Assert.Contains("!ReferenceEquals(NavigationTree.SelectedItem, node)", whenLoaded);
        Assert.Contains("ScopedShellCursor?.IsCompletedContinuationOf(displayed) != true", whenLoaded);
        Assert.Contains("if (CanOfferOwnedLegalTransfer(doc)) return RunOwnedLegalTransferAsync(doc);", whenLoaded);
        Assert.Contains("showEstimateTab: false", whenLoaded);
        var editor = Source("EstimateView.ScopedContractHeader.cs");
        Assert.Contains("visit != _scopedEstimateVisit || mode != _visibleEstimateMode", editor);
    }

    [Fact]
    public void ConfirmationPrecedesOneFifoWriteAndRecoveryNeverReplays()
    {
        var owned = Source("MainWindow.OwnedLegalTransfer.cs");
        var capture = owned.IndexOf("CaptureOwnedTransferAsync(", StringComparison.Ordinal);
        var confirm = owned.IndexOf("MessageBoxButton.YesNo", StringComparison.Ordinal);
        var fifo = owned.IndexOf("queue.EnqueueScoped(", StringComparison.Ordinal);
        Assert.True(capture >= 0 && confirm > capture && fifo > confirm);
        var recovery = owned[owned.IndexOf("private async Task FinishOwnedLegalTransferAsync(", StringComparison.Ordinal)..];
        Assert.Contains("ReconcileOwnedSchema32(", recovery);
        Assert.DoesNotContain("EnqueueScoped(", recovery);
        Assert.Contains("RecoverOwnedLegalTransferAsync()", Source("MainWindow.Navigation.cs"));
    }

    [Fact]
    public void SourceAndDestinationPublishOnlyAfterSameSnapshotPostimage()
    {
        var owned = Source("MainWindow.OwnedLegalTransfer.cs");
        var verify = owned.IndexOf("ReadConfirmedTargetLegalIdInSnapshot(", StringComparison.Ordinal);
        var source = owned.IndexOf("PublishScopedObjectRows(fresh.Source)", StringComparison.Ordinal);
        var destination = owned.IndexOf("PublishScopedObjectRows(fresh.Destination)", StringComparison.Ordinal);
        Assert.True(verify >= 0 && source > verify && destination > source);
        Assert.Contains("RunOwnedSchema32Async(", owned);
        Assert.Contains("LegalTransferAffects(contractId)", Source("MainWindow.xaml.cs"));
    }

    [Fact]
    public void ReadbackReusesTheReceiptProofCursorForBothOwners()
    {
        var owned = Source("MainWindow.OwnedLegalTransfer.cs");
        Assert.DoesNotContain("CaptureSchema32ReadCursor(", owned);
        Assert.Contains("var (legal, next) = command.ReadConfirmedTargetLegalIdInSnapshot(", owned);
        Assert.Contains("pending.Source.Id, null, next, ct", owned);
        Assert.Contains("pending.Destination.Id, pending.Document, next, ct", owned);
    }

    private static string Source(string name)
    {
        const string app = "src/GmcSmeta.App";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, app))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, app, name));
    }
}
