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
        var start = source.IndexOf("private void BuyGrid_CellEditEnding", StringComparison.Ordinal);
        Assert.True(start >= 0);
        Assert.Contains("TryEnqueueBuyCell(row, change)", source);
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ProcurementPane.CellQueue.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var queue = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "ProcurementPane.CellQueue.cs"));
        Assert.Contains("session.Attachment == _attachmentGeneration", queue);
        Assert.Contains("session.Generation == _reloadGeneration", queue);
        Assert.Contains("session.Edits[session.Confirmed]", queue);
        Assert.Contains("session.WriteRevision = saved.Revision;", queue);
        Assert.Contains("await RefreshCommittedBuyRowsAsync(ids, session.WriteRevision)", queue);
        Assert.Contains("ShowBuyQueueRecovery(session, failure, unknown)", queue);
        Assert.DoesNotContain("\n            IsEnabled = false;", queue);
    }

    [Fact]
    public void AutomaticStageChangeUsesOriginalStageNotMutableBinding()
    {
        Assert.Contains("cost, due, original.Stage", Source());
    }
}
