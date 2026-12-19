namespace GmcSmeta.Core.Tests;

public sealed class RateTransferOwnedUiSourceTests
{
    [Fact]
    public void OwnedHeaderRoutesExclusivelyToOwnedDialogAndOneFifoCommand()
    {
        var header = AppResourceSource.ReadSource("EstimateView.Header.cs");
        var handler = header[header.IndexOf("private void TransferRates_Click", StringComparison.Ordinal)..];
        Assert.Contains("if (_scopedReadNonce is not null)", handler);
        Assert.Contains("OpenScopedRateTransfer(snapshot);\n            return;", handler);
        var route = AppResourceSource.ReadSource("EstimateView.ScopedRateTransfer.cs");
        Assert.Contains("CaptureOwnedAsync", route);
        Assert.Contains("reviewed.Prepare(", AppResourceSource.ReadSource("RateTransferDialog.xaml.cs"));
        Assert.Contains("SubmitScopedEstimateAsync", route);
        Assert.DoesNotContain("ApplyTransferWithReceipt", route);
    }

    [Fact]
    public void ReadbackAndInverseUseExistingScopedOwnerAndReceipt()
    {
        var host = AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        Assert.Contains("RateTransferReadbackOperation", host);
        Assert.Contains("await TryRunScopedRateTransferHistoryAsync(undo, previous)", host);
        var route = AppResourceSource.ReadSource("EstimateView.ScopedRateTransfer.cs");
        Assert.Contains("CreateInverse(Guid.NewGuid(), _scopedSession, previous.Result)", route);
        Assert.Contains("ReferenceEquals(steps[^1].Command, previous.Command)", route);
    }
}
