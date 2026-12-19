namespace GmcSmeta.Core.Tests;

public sealed class OwnedContractTransferUiSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App"))) root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root.FullName,"src",file));
    }

    [Fact]
    public void UsesOneSelectionThenRequiresCurrentOwnerAndExplicitApprovalBeforeFifo()
    {
        var entry=Source("GmcSmeta.App/MainWindow.ContractTransfer.cs");
        Assert.True(entry.IndexOf("MoveOwnedContractAsync",StringComparison.Ordinal) <
            entry.IndexOf("SqlServerWorkspace.DescribeContractTransfer",StringComparison.Ordinal));
        var owned=Source("GmcSmeta.App/MainWindow.ContractTransfer.Owned.cs");
        var pick=owned.IndexOf("PickOwnedTransferDestination(candidates)",StringComparison.Ordinal);
        var capture=owned.IndexOf("TransferCommand.CaptureAsync(",StringComparison.Ordinal);
        var approve=owned.IndexOf("MessageBoxResult.No",StringComparison.Ordinal);
        var fifo=owned.IndexOf("_shellTrashOrder.Reserve()",StringComparison.Ordinal);
        Assert.True(pick>=0 && capture>pick && approve>capture && fifo>approve);
        Assert.Contains("if (!Current())",owned[approve..fifo]);
        Assert.Contains("source, target, shown",owned[capture..approve]);
        Assert.Contains("MessageBoxResult.Yes",owned[approve..fifo]);
        Assert.DoesNotContain("SqlServerWorkspace.TransferContract(",owned);
    }

    [Fact]
    public void RecoveryReadsThePriorIntentAndNeverEnqueuesAnotherTransfer()
    {
        var owned=Source("GmcSmeta.App/MainWindow.ContractTransfer.Owned.cs");
        var recovery=owned[owned.IndexOf("private async Task RecoverOwnedContractTransferAsync",StringComparison.Ordinal)..];
        Assert.Contains("ReconcileOwnedSchema32",recovery);
        Assert.Contains("command.Intent",recovery);
        Assert.DoesNotContain("EnqueueScoped",recovery);
        var proof=recovery.IndexOf("ReadConfirmedNavigationAsync",StringComparison.Ordinal);
        var owner=recovery.IndexOf("TransferOwnerCurrent(pending)",proof,StringComparison.Ordinal);
        var publish=recovery.IndexOf("_docs.RemoveAll",StringComparison.Ordinal);
        Assert.True(proof>=0 && owner>proof && publish>owner);
        Assert.Contains("AgreementId != loaded.LegalId",recovery[owner..publish]);
        Assert.Contains("_estimateCache.Remove(moved.Id)",recovery[publish..]);
    }

    [Fact]
    public void BothNavigationEndpointsAreReadInTheSameConfirmedSnapshot()
    {
        var core=Source("GmcSmeta.Core/Db/SqlServerWorkspace.ContractTransfer.Scoped.cs");
        var publish=core[core.IndexOf("ReadConfirmedNavigationAsync",StringComparison.Ordinal)..];
        var read=publish.IndexOf("ReadGenerated",StringComparison.Ordinal);
        var proof=publish.IndexOf("RequirePostimage",StringComparison.Ordinal);
        var source=publish.IndexOf("ReadScopedObjectNavigation(conn, tx, checked((int)Source)",StringComparison.Ordinal);
        var target=publish.IndexOf("ReadScopedObjectNavigation(conn, tx, checked((int)Target)",StringComparison.Ordinal);
        Assert.Contains("RunOwnedSchema32Async",publish[..read]);
        Assert.True(read>=0 && proof>read && source>proof && target>source);
    }
}
