namespace GmcSmeta.Core.Tests;

public sealed class KsCloseSectionsSourceTests
{
    [Fact]
    public void ModalSelectionIsSeparateFromExistingBatchWrite()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App","KsCloseSectionsDialog.cs")))
            root=root.Parent;
        Assert.NotNull(root);
        var app=Path.Combine(root!.FullName,"src","GmcSmeta.App");
        var dialog=File.ReadAllText(Path.Combine(app,"KsCloseSectionsDialog.cs"));
        var editor=File.ReadAllText(Path.Combine(app,"ActsEditorView.xaml.cs"));
        Assert.Contains("IsChecked = rest > 0.005m",dialog);
        Assert.Contains("owner.FindResource",dialog);
        Assert.Contains("Window.GetWindow(owner)",dialog);
        Assert.DoesNotContain("SqlServer",dialog);
        Assert.Contains("KsCloseSectionsDialog.Show(this, current.Number,",editor);
        Assert.Contains("if (chosenTops is null) return;",editor);
        Assert.Contains("await SaveBatchAsync(edits,",editor);
        Assert.Contains("if (chosenTops.Count == 0) return;",editor);
        Assert.Contains("!IsCurrentActCommand(target) || !ReferenceEquals(sheet, _sheet) || _signed || _contractLocked",editor);
        Assert.Contains("if(chosen is null || !ScopedCanSubmit || !IsCurrentReadCommand(scopedTarget) ||",editor);
        Assert.Contains("!ReferenceEquals(_sheet,scopedSheet)) return;",editor);
        Assert.Contains("SaveScopedBatchAsync(scopedTarget,scopedPlan.EditsFor(chosen))",editor);

        var snapshot=dialog.IndexOf("chosen = checks.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToHashSet();",StringComparison.Ordinal);
        var save=dialog.IndexOf("ok.Click += ",StringComparison.Ordinal);
        var close=dialog.IndexOf("dialog.DialogResult = true;",StringComparison.Ordinal);
        var show=dialog.IndexOf("return dialog.ShowDialog() == true ? chosen : null;",StringComparison.Ordinal);
        Assert.True(save >= 0 && save < snapshot && snapshot < close && close < show);
        Assert.Contains("chosen = null; dialog.DialogResult = false;",dialog);
    }
}
