namespace GmcSmeta.Core.Tests;

public sealed class ScopedHistoryContextSourceTests
{
    [Fact]
    public void StaleHistoryContextCannotReadOrRebindOldRows()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.App/HistoryWindow.xaml.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var entry = source.IndexOf("private async Task LoadHistoryAsync", StringComparison.Ordinal);
        var before = source.IndexOf("!CheckHistoryContext()", entry, StringComparison.Ordinal);
        var worker = source.IndexOf("await Task.Run", before, StringComparison.Ordinal);
        var after = source.IndexOf("if (!CheckHistoryContext()) return;", worker, StringComparison.Ordinal);
        var publish = source.IndexOf("_all = snapshot.Rows;", after, StringComparison.Ordinal);
        Assert.True(before > entry && worker > before && after > worker && publish > after);
        Assert.Contains("token.IsCancellationRequested || !IsLoaded || !CheckHistoryContext()", source);
        Assert.Contains("Activated += (_, _) => { if (_historyLoaded) CheckHistoryContext(); };", source);
        Assert.Contains("if (!_historyLoaded || !CheckHistoryContext()) return;", source);
        Assert.Contains("HistoryGrid.ItemsSource = null;", source);
        Assert.Contains("if (_scopedContextCurrent?.Invoke() != false) return true;", source);
    }
}
