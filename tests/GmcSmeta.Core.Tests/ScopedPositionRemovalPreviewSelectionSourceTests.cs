namespace GmcSmeta.Core.Tests;

public sealed class ScopedPositionRemovalPreviewSelectionSourceTests
{
    [Fact]
    public void RejectedAndUncertainOrdinaryDeletionRollbackPreservesNewerSelectionAndCurrentCell()
    {
        var source=Source("EstimateView.DeleteQueue.cs");
        var watch=source[source.IndexOf("internal sealed class DeletePreviewSelectionWatch",StringComparison.Ordinal)..
            source.IndexOf("private PositionDeleteSession?",StringComparison.Ordinal)];
        Assert.Contains("new ScopedTransferSelectionWatch(grid,watchItems:true)",watch);
        Assert.Contains("grid.CurrentCellChanged+=OnCurrentCellChanged;",watch);
        Assert.Contains("!_selection.Changed && !_cellChanged",watch);
        Assert.Contains("ReferenceEquals(_cell.Item,_grid.CurrentCell.Item)",watch);
        Assert.Contains("ReferenceEquals(_cell.Column,_grid.CurrentCell.Column)",watch);
        Assert.Contains("_grid.CurrentCellChanged-=OnCurrentCellChanged;",watch);
        Assert.Contains("_selection.Dispose();",watch);
        var ordinary=source[source.IndexOf("private async Task RemoveOrdinaryScopedPositionAsync",StringComparison.Ordinal)..
            source.IndexOf("private async Task RemoveScopedAreaAsync",StringComparison.Ordinal)];
        var preview=ordinary.IndexOf("if(PublishPreparedDeletePreview(preview,moneyPending,SameView))",StringComparison.Ordinal);
        var capture=ordinary.IndexOf("afterSelection=new DeletePreviewSelectionWatch(EstimateGrid);",StringComparison.Ordinal);
        var complete=ordinary.IndexOf("void Complete(PendingCellOutcome outcome)",StringComparison.Ordinal);
        var settle=ordinary.IndexOf("await SubmitScopedEstimateAsync",StringComparison.Ordinal);
        var cleanup=ordinary.IndexOf("finally{afterSelection?.Dispose();}",StringComparison.Ordinal);
        Assert.True(preview>=0 && preview<capture && capture<complete && complete<settle && settle<cleanup);
        Assert.Contains("outcome==PendingCellOutcome.Confirmed",ordinary[complete..settle]);
        Assert.Contains("!ReferenceEquals(preview,_deletePreview) || !SameView()",ordinary[complete..settle]);
        Assert.Contains("var sameSelection=afterSelection?.IsCurrent==true;",ordinary[complete..settle]);
        Assert.Contains("RestoreRejectedDelete(snapshot,sameSelection?selected:null,SameView)",ordinary[complete..settle]);
        Assert.Contains("ownerBeforeAdmission:OwnerCurrent,recoveryPositions:physical,displayAccepted:Begin,cellOutcome:Complete",ordinary[settle..cleanup]);
        var dispatch=Source("EstimateView.ScopedDiscount.cs");
        Assert.Contains("NotifyPendingCellOutcome(cellOutcome,PendingCellOutcome.Uncertain);",dispatch);
        Assert.Contains("NotifyPendingCellOutcome(cellOutcome, PendingCellOutcome.Rejected);",dispatch);
    }

    private static string Source(string name)
    {
        var root=new DirectoryInfo(AppContext.BaseDirectory);
        var relative=Path.Combine("src","GmcSmeta.App",name);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,relative)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,relative));
    }
}
