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

    [Fact]
    public void ResizeMakesMandatoryIncomingFieldsNonOptionalWithoutChangingPayload()
    {
        var source = AppResourceSource.ReadSource("ReplaceDialog.xaml.cs");
        var constructor = source[source.IndexOf("public ReplaceDialog(", StringComparison.Ordinal)..
            source.IndexOf("private void OnChanged", StringComparison.Ordinal)];
        Assert.Contains("if (!SameCount) TakeName.IsChecked = TakeUnit.IsChecked = true;", constructor);
        Assert.Contains("TakeName.IsEnabled = TakeUnit.IsEnabled = SameCount;", constructor);
        Assert.Contains("TakeQty.IsChecked = !SameCount || LastReplaceQty;", constructor);
        Assert.Contains("TakeQty.IsEnabled = SameCount;", constructor);
        Assert.Contains("if (TakeName.IsEnabled) TakeName.Focus();", constructor);
        Assert.Contains("else (ModePrice.IsChecked == true ? ModePrice : ModeMarkup.IsChecked == true ? ModeMarkup :", constructor);
        Assert.Contains("ModeNone.IsChecked == true ? ModeNone : ModePurch).Focus();", constructor);
        var choices = source[source.IndexOf("private IReadOnlyList<ReplaceField> ComputeResult(decimal? markup)", StringComparison.Ordinal)..
            source.IndexOf("private const string InvalidMarkupMessage", StringComparison.Ordinal)];
        Assert.Contains("if (takeName || !same) name = n.Name;", choices);
        Assert.Contains("if ((takeUnit || !same) && n.Unit.Length > 0) unit = n.Unit;", choices);
        Assert.Contains("if (takeQty || !same) qty = n.Qty;", choices);
        Assert.Contains("list.Add(new ReplaceField(name, unit, qty, price, purchase));", choices);
    }
}
