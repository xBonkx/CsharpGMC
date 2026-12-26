namespace GmcSmeta.Core.Tests;

public sealed class ReplaceDialogResizePreviewSourceTests
{
    [Fact]
    public void ShrinkingReplacementShowsRemovedOldTailWithoutAddingWriterRowsOrMoney()
    {
        var source = AppResourceSource.ReadSource("ReplaceDialog.xaml.cs");
        var compute = source.IndexOf("internal IReadOnlyList<ReplaceField> ComputeResult()", StringComparison.Ordinal);
        var refresh = source.IndexOf("private void Refresh()", compute, StringComparison.Ordinal);
        var accept = source.IndexOf("private void Accept_Click", refresh, StringComparison.Ordinal);
        Assert.True(compute >= 0 && refresh > compute && accept > refresh);
        var writerChoices = source[compute..refresh];
        Assert.Contains("foreach (var n in _new)", writerChoices);
        Assert.Contains("return list;", writerChoices);
        var preview = source[refresh..accept];
        Assert.Contains("var n = Math.Max(_old.Count, _new.Count);", preview);
        Assert.Contains("var r = i < res.Count ? res[i] : null;", preview);
        Assert.Contains("if (r is not null) after += qty * price;", preview);
        Assert.Contains("NewName = r is null ? \"Удалено\" : name,", preview);
        Assert.Contains("NewUnit = r is null ? \"\" : unit,", preview);
        Assert.Contains("NewQty = r is null ? \"\" : QtyText(qty),", preview);
        Assert.Contains("NewPrice = r is null ? \"\" :", preview);
        Assert.Contains("var result = dialog.ComputeResult();", AppResourceSource.ReadSource("EstimateView.Clipboard.cs"));
        Assert.Contains("var choices=dialog.ComputeResult();", AppResourceSource.ReadSource("EstimateView.ExcelReplace.cs"));
    }
}
