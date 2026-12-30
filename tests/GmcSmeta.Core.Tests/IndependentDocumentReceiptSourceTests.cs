namespace GmcSmeta.Core.Tests;

public sealed class IndependentDocumentReceiptSourceTests
{
    private static string Source(string file)
    {
        for(var dir=new DirectoryInfo(AppContext.BaseDirectory);dir is not null;dir=dir.Parent)
        {
            var path=Path.Combine(dir.FullName,"src","GmcSmeta.App",file);
            if(File.Exists(path))return File.ReadAllText(path);
        }
        throw new FileNotFoundException(file);
    }

    [Fact]
    public void ShellCertificateIsTypedAndRestrictedToASeparatePhysicalOwner()
    {
        var proof=Source("EstimateView.FinancialRootReadback.cs");
        Assert.Contains("burst.IndependentShellReceipt is null && CanRetainIndependentShellReceipt",proof);
        Assert.Contains("otherObject>0 && otherObject!=_objectId",proof);
        Assert.Contains("shellSession!=_scopedSession && SqlWriteReceipt.IsConfirmed",proof);
        Assert.Contains("command.Kind!=TrashCommand.PopulatedFixtureKind",proof);
        Assert.Contains("removed.Target!=new SqlWriteTarget(SqlWriteEntity.Contract,command.Basis.Id,\"exists\")",proof);
        Assert.Contains("!removed.Before.Equals(SqlWriteValue.From(true)) || !removed.After.Equals(SqlWriteValue.From(false))",proof);
        Assert.Contains("command.IsOrdinaryIndependentReceiptCopy",proof);
        Assert.Contains("copied.Target!=new SqlWriteTarget(SqlWriteEntity.Object,basis.ObjectId,\"kp_copy\")",proof);
        Assert.Contains("notification.ProtocolEpoch==Intent.ProtocolEpoch",proof);
        Assert.Contains("notification.RequestFingerprint==Intent.RequestFingerprint",proof);
        Assert.Contains("Command.ReadConfirmedEntry(conn,tx,ShellSession,Result,cursor,token)==Entry",proof);
        Assert.Contains("Command.ReadConfirmedTargetInSnapshot(conn,tx,ShellSession,Result,cursor,token)==Created",proof);
    }

    [Fact]
    public void CompleteWindowRequiresOnlyOneExactForeignReceiptAndFullNativeParity()
    {
        var proof=Source("EstimateView.FinancialRootReadback.cs");
        Assert.Contains("page.Notifications.Count!=receiptWindow.Count+1",proof);
        Assert.Contains("!SqlLinkedFinancialGraph.Same(graph,current.Original.Graph)",proof);
        Assert.Contains("!shell.Floor.IsSameCompletedCheckpoint(floor)",proof);
        Assert.Contains("!exactShell.Matches(change)",proof);
        Assert.Contains("if(independentShellReceipt is not null && !sawShell)return null",proof);
        Assert.Contains("!nativeShell.VerifyNative(conn,tx,current.Cursor,token)",proof);
        Assert.Contains("SqlFinancialGraphCommand.MatchesAddressedFinancialRootReceipts",proof);
        Assert.Contains("IndependentShellReceipt:burst.IndependentShellReceipt",Source("EstimateView.ScopedCells.cs"));
        var refresh=Source("EstimateView.ScopedDiscount.cs");
        Assert.Contains("sparse is {FinancialRootOriginal:not null,IndependentShellReceipt:null} rootRead",refresh);
        Assert.Contains("independentShellReceipt:fullRead.IndependentShellReceipt",refresh);
        var trash=Source("MainWindow.EmptyKpTrash.cs");
        Assert.True(trash.IndexOf("entry = command.ReadConfirmedEntry",StringComparison.Ordinal) <
            trash.IndexOf("owner.TryRetainIndependentKpTrashReceipt",StringComparison.Ordinal));
        Assert.True(trash.IndexOf("owner.TryRetainIndependentKpTrashReceipt",StringComparison.Ordinal) <
            trash.IndexOf("PublishScopedObjectRows(navigation)",StringComparison.Ordinal));
    }
}