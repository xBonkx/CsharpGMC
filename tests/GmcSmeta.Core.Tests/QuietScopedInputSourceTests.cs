namespace GmcSmeta.Core.Tests;

public sealed class QuietScopedInputSourceTests
{
    [Fact]
    public void ScopedCellFailuresKeepManualRecoveryWithoutOpeningItsDialogAutomatically()
    {
        var recovery = Source("EstimateView.CellRecovery.cs");
        var scheduled = recovery.Split("internal void ScheduleCellRecoveryReport()",StringSplitOptions.None)[1]
            .Split("internal void ShowCellRecoveryReport(",StringSplitOptions.None)[0];
        Assert.Contains("if (_scopedReadNonce is not null)",scheduled);
        Assert.Contains("SetStatus(",scheduled);
        Assert.DoesNotContain("ShowCellRecoveryReport(Window.GetWindow(this));",scheduled[..scheduled.IndexOf("else",StringComparison.Ordinal)]);
        Assert.Contains("ShowCellRecoveryReport(Window.GetWindow(this))",Source("EstimateView.TemporaryView.cs"));
        Assert.Contains("_cellRecovery.Acknowledge(entries);",recovery);
    }

    [Fact]
    public void ConfirmedAndOrdinaryKsQuantityShowThePreparedNumberAndKeepRawDiagnostics()
    {
        var source=Source("ActsEditorView.ScopedWrites.cs");
        var regular=source[..source.IndexOf("private bool _scopedQuantityConfirmationOpen",StringComparison.Ordinal)];
        var overrun=source.Split("private async Task ConfirmScopedQuantityOverrunAsync(",StringSplitOptions.None)[1]
            .Split("private void LastRejectedQuantity_Click(",StringSplitOptions.None)[0];
        foreach(var code in new[]{regular,overrun})
        {
            var display=code.IndexOf("var displayed=PreparedQuantityText(prepared,basis.Rows.Single().Target,row.Now);",StringComparison.Ordinal);
            var begin=code.IndexOf("BeginScopedActWrite(prepared,row.Name+\": \"+raw)",StringComparison.Ordinal);
            var show=code.IndexOf("ShowScopedQuantityInputAsync(row,displayed,completion)",StringComparison.Ordinal);
            Assert.True(display>=0 && begin>display && show>begin);
        }
        Assert.Contains("SqlWriteReceipt.FindTarget(prepared.Intent,target)",source);
        Assert.Contains("double value => Qty(Money.FromDouble(value)),",source);
        Assert.Contains("if(index<0) return unchangedText;",source);
        Assert.Contains("null => \"\"",source);
    }
    private static string Source(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while(dir is not null && !File.Exists(Path.Combine(dir.FullName,"GmcSmeta.slnx"))) dir=dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir.FullName,"src","GmcSmeta.App",name));
    }
}
