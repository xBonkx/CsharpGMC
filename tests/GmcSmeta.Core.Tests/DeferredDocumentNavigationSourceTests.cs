namespace GmcSmeta.Core.Tests;

public sealed class DeferredDocumentNavigationSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App",file)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App",file));
    }

    [Fact]
    public void DeferredNavigationOnlyConsumesConfirmedSameOwnerAndCancelsLaterInput()
    {
        var shell=Source("MainWindow.DeferredDocumentNavigation.cs");
        foreach(var guard in new[]{"PreviewMouseDown","PreviewKeyDown","PreviewGotKeyboardFocus","Deactivated",
            "pending.Owner.Matches(CaptureTreeSelectionOwner())","ReferenceEquals(target.Tag,pending.Destination)",
            "ReferenceEquals(Keyboard.FocusedElement,pending.Focus)","!pending.Confirmed()","!editor.CanTransferDocument","!CanLeaveScopedEstimate()"})
            Assert.Contains(guard,shell);
        Assert.DoesNotContain("Task.Delay",shell);
        Assert.DoesNotContain("DispatcherTimer",shell);
        var open=shell.IndexOf("OpenEstimate(pending.Destination.Id)",StringComparison.Ordinal);
        Assert.True(open>shell.LastIndexOf("CancelDeferredDocumentSelection(editor)",StringComparison.Ordinal));
        var editor=Source("EstimateView.DeferredDocumentNavigation.cs");
        foreach(var guard in new[]{"HasCellRecovery","_scopedUnresolved is not null","_serverConflict",
            "burst.Accepted.SequenceEqual(accepted","reservations.Count!=accepted.Length","IsCompletedContinuationOf(cursor)",
            "SqlWriteReceipt.IsConfirmed(session,a.Command.Intent,result)","OwnFinancialRootValue(own,session)","_scopedUndo.Any"})
            Assert.Contains(guard,editor);
        Assert.Contains("a.Field is (\"price\" or \"qty\" or \"purchase_price\") ||",editor);
        Assert.Contains("a.Field==\"work_price\" && !string.IsNullOrWhiteSpace(reservations[i].Input) &&",editor);
        Assert.Contains("NumberText.FormulaText(reservations[i].Input) is null",editor);
        Assert.Contains("a.Command.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true}",editor);
        Assert.Contains("series.OwnsCommand(graph,basis.Original,a.Id,a.Field,reservations[i])",editor);
        var collector=Source("EstimateView.ScopedCells.cs");
        var unknown=collector.IndexOf("bool uncertainPaint=unknown",StringComparison.Ordinal);
        Assert.True(unknown>=0);
        var cancellation=collector.IndexOf("shell.CancelDeferredDocumentSelectionFromEditor(this)",unknown,StringComparison.Ordinal);
        var reconcile=collector.IndexOf("SqlWriteExecutor.ReconcileOwnedSchema32",unknown,StringComparison.Ordinal);
        Assert.True(unknown>=0&&cancellation>unknown&&reconcile>cancellation,
            "Unknown outcome must cancel deferred click before reconciliation; no write replay.");
    }
}
