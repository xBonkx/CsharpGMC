using System.Text.Json;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class OrderHistoryFileResolverTests
{
    private static AccessHistory History(string folder, string data) =>
        new(1, 2, "order", DateTime.Today, folder, "test", data);

    [Theory]
    [InlineData("Files")]
    [InlineData("files")]
    public void PrefersExistingFilesInHistoryOrderOverDirectories(string key)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var first = Path.Combine(dir.FullName, "first.docx");
            var second = Path.Combine(dir.FullName, "second.docx");
            File.WriteAllText(first, "test");
            File.WriteAllText(second, "test");
            var data = JsonSerializer.Serialize(new Dictionary<string, string[]>
            {
                [key] = new[] { dir.FullName, Path.Combine(dir.FullName, "missing.docx"), first, second }
            });
            Assert.Equal(first, OrderHistoryFileResolver.Resolve(History(dir.FullName, data)));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void UsesLegacyFolderOnlyWhenNoPathsWereSpecified()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            Assert.Equal(dir.FullName, OrderHistoryFileResolver.Resolve(History(dir.FullName, "{}")));
            var data = JsonSerializer.Serialize(new { Files = new[] { Path.Combine(dir.FullName, "missing.docx") } });
            Assert.Throws<FileNotFoundException>(() => OrderHistoryFileResolver.Resolve(History(dir.FullName, data)));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void CancelledReadDoesNotParseOrProbe()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            OrderHistoryFileResolver.Resolve(History("", "invalid json"), cancellation.Token));
    }

    [Fact]
    public void WindowRejectsLateResultsAfterSelectionChangeOrClose()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "OrdersWindow.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "OrdersWindow.xaml.cs"));
        var open = source[source.IndexOf("private async void OpenHistory_Click", StringComparison.Ordinal)..
            source.IndexOf("private async void Make_Click", StringComparison.Ordinal)];
        Assert.Contains("await Task.Run(() => OrderHistoryFileResolver.Resolve(selected.History, token), token)", open);
        Assert.Contains("!ReferenceEquals(OrderHistory.SelectedItem, selected)", open);
        Assert.True(open.IndexOf("if (_closed || token.IsCancellationRequested", StringComparison.Ordinal) <
            open.IndexOf("Process.Start(", StringComparison.Ordinal));
        Assert.Contains("MakeButton.IsEnabled = false;", open);
        Assert.Contains("if (_historyOpenCancellation is not null) return;", source);
        Assert.Equal(2, source.Split("_historyOpenCancellation?.Cancel();", StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void WindowSharesSelectedCurrentHistoryAvailabilityForPaintAndDispatch()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "OrdersWindow.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var source = File.ReadAllText(Path.Combine(app, "OrdersWindow.xaml.cs"));
        var markup = File.ReadAllText(Path.Combine(app, "OrdersWindow.xaml"));
        var scoped = File.ReadAllText(Path.Combine(app, "OrdersWindow.Scoped.cs"));
        Assert.Contains("<Button x:Name=\"OpenHistoryButton\" IsEnabled=\"False\"", markup);
        var rule = source[source.IndexOf("private bool HistoryReadOwnerCurrent", StringComparison.Ordinal)..
            source.IndexOf("private void UpdateInflection()", StringComparison.Ordinal)];
        Assert.Contains("HistoryReadOwnerCurrent => !IsScoped || ScopedAdmissionCurrent", rule);
        Assert.DoesNotContain("LegacyAdmissionCurrent", rule);
        Assert.Contains("OrderHistory.ItemsSource is OrderHistoryItem[] history", rule);
        Assert.Contains("history.Any(item => ReferenceEquals(item, selected))", rule);
        Assert.Contains("_closed || _initializing || _issuing || _folderActionBusy || _historyOpenCancellation is not null", rule);
        Assert.Contains("!HistoryReadOwnerCurrent || OrderHistory?.SelectedItem is not OrderHistoryItem selected", rule);
        Assert.Contains("!HistorySelectionBelongs(selected)", rule);
        Assert.Contains("OpenHistoryButton.IsEnabled = HistorySelectionToOpen() is not null;", rule);
        var click = source[source.IndexOf("private async void OpenHistory_Click", StringComparison.Ordinal)..
            source.IndexOf("private async void Make_Click", StringComparison.Ordinal)];
        var admission = click.IndexOf("if (HistorySelectionToOpen() is not { } selected) return;", StringComparison.Ordinal);
        var reserve = click.IndexOf("_historyOpenCancellation = cancellation;", StringComparison.Ordinal);
        var resolver = click.IndexOf("await Task.Run(() => OrderHistoryFileResolver.Resolve", StringComparison.Ordinal);
        Assert.True(admission >= 0 && reserve > admission && resolver > reserve);
        var after = click.IndexOf("!HistorySelectionBelongs(selected)", resolver, StringComparison.Ordinal);
        Assert.True(after > resolver);
        var owner = click.IndexOf("!HistoryReadOwnerCurrent", after, StringComparison.Ordinal);
        Assert.True(owner > after && click.IndexOf("Process.Start(", StringComparison.Ordinal) > owner);
        Assert.DoesNotContain("OpenHistoryButton.IsEnabled = true;", click);
        Assert.Contains("OpenHistoryButton.Content = originalLabel;", click);
        Assert.Equal(2, click.Split("UpdateHistoryAvailability();", StringSplitOptions.None).Length - 1);
        var apply = source[source.IndexOf("private void ApplyHistory", StringComparison.Ordinal)..
            source.IndexOf("private bool HistoryReadOwnerCurrent", StringComparison.Ordinal)];
        var selection = source[source.IndexOf("private void History_SelectionChanged", StringComparison.Ordinal)..
            source.IndexOf("private async void OpenHistory_Click", StringComparison.Ordinal)];
        Assert.Contains("UpdateHistoryAvailability();", apply);
        Assert.Contains("_historyOpenCancellation?.Cancel();", selection);
        Assert.Contains("UpdateHistoryAvailability();", selection);
        Assert.Contains("UpdateHistoryAvailability();", scoped[scoped.IndexOf("private void UpdateScopedControls()", StringComparison.Ordinal)..
            scoped.IndexOf("private async Task MakeScopedAsync()", StringComparison.Ordinal)]);
    }
}
