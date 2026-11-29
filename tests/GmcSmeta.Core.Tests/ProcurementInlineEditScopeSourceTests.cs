namespace GmcSmeta.Core.Tests;

public sealed class ProcurementInlineEditScopeSourceTests
{
    private static string Source()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ProcurementPane.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "ProcurementPane.xaml.cs"));
    }

    [Fact]
    public void InlineEditMustRetainExactOriginalRowColumnAndRevision()
    {
        var source = Source();
        Assert.Contains("new BuyEditSnapshot(row, e.Column, field, _revision", source);
        Assert.Contains("!ReferenceEquals(original.Row, row) || !ReferenceEquals(original.Column, e.Column)", source);
        Assert.Contains("original.Revision != _revision", source);
        Assert.Contains("original.Attachment != _attachmentGeneration || original.Generation != _reloadGeneration", source);
        Assert.Contains("_buyEditSnapshot is not { } original", source);
    }

    [Fact]
    public void DeferredEditorCannotCommitAfterTargetChanges()
    {
        var source = Source();
        var start = source.IndexOf("private async void BuyGrid_CellEditEnding", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var yield = source.IndexOf("Dispatcher.Yield", start, StringComparison.Ordinal);
        var check = source.IndexOf("!operation.IsCurrent() || !CurrentBuyingRow(row)", yield, StringComparison.Ordinal);
        var commit = source.IndexOf("BuyGrid.CommitEdit", check, StringComparison.Ordinal);
        var write = source.IndexOf("operation.BeginWrite()", commit, StringComparison.Ordinal);
        Assert.True(yield > start && check > yield && commit > check && write > commit);
    }

    [Fact]
    public void AutomaticStageChangeUsesOriginalStageNotMutableBinding()
    {
        Assert.Contains("(original.Stage is \"\" or \"skip\" or \"plan\")", Source());
    }
}
