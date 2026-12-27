namespace GmcSmeta.Core.Tests;

public sealed class ContractSignatureAdmissionSourceTests
{
    [Fact]
    public void ConfirmedSignatureRechecksItsReviewedOwnerAtFifoAdmission()
    {
        var path = Path.Combine("src", "GmcSmeta.App", "EstimateView.ScopedContractLock.cs");
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, path));
        var visitStart = source.IndexOf("bool SameVisibleVisit()", StringComparison.Ordinal);
        var start = source.IndexOf("bool OwnerCurrent()", StringComparison.Ordinal);
        Assert.True(visitStart >= 0 && start > visitStart, "A separate owner check must survive the shared handoff's own pending state.");
        var end = source.IndexOf("bool Current()", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var visit = source[visitStart..start];
        var owner = source[start..end];
        foreach (var fence in new[] { "cancellation.IsCancellationRequested", "!_detached", "IsLoaded", "IsVisible",
            "EstimateTablePanel.IsVisible", "_visibleEstimateMode == \"estimate\"", "visit == _scopedEstimateVisit",
            "ReferenceEquals(main, Window.GetWindow(this))", "_scopedReadNonce == nonce", "_sqlConnectionString == connection",
            "_scopedSession == session", "_objectId == objectId", "_contractId == contract", "main.IsCurrentEstimatePage(contract, objectId, this)" })
            Assert.Contains(fence, visit);
        foreach (var fence in new[] { "SameVisibleVisit()", "ReferenceEquals(snapshot, _estimate)",
            "ReferenceEquals(document, _doc)", "ReferenceEquals(cursor, _scopedCursor)",
            "ScopedContractLockLifecycleCurrent(snapshot)" })
            Assert.Contains(fence, owner);
        Assert.DoesNotContain("ScopedEstimateReady", visit + owner);
        Assert.DoesNotContain("CanTransferDocument", visit + owner);
        Assert.Contains("bool Current() => OwnerCurrent() && ScopedEstimateReady(snapshot) && CanTransferDocument;", source);
        Assert.Contains("ownerBeforeAdmission: OwnerCurrent", source);
    }

    [Fact]
    public void TheVisibleLockNoticeUsesAdmissionAndReceiptWithoutPublishingRights()
    {
        var source=AppResourceSource.ReadSource("EstimateView.ScopedContractLock.cs");
        Assert.Contains("ShowContractLockProgressAsync(desired, OwnerCurrent, cancellation.Token, ReviewAndSubmit)",source);
        Assert.Contains("cellOutcome: outcome, displayAccepted: admitted",source);
        Assert.Contains("lostPage.Register(progress.Dispose)",source);
        Assert.Contains("(!_isKp || snapshot.Locked)",source);
        Assert.DoesNotContain("Locked =",source);
        Assert.DoesNotContain("SetContractLocked(",source);
    }
}
