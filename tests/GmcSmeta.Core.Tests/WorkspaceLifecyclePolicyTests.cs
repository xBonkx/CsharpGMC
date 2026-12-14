using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class WorkspaceLifecyclePolicyTests
{
    [Theory]
    [InlineData(2, 2, "a", "a", false, true, true)]
    [InlineData(2, 3, "a", "a", false, true, false)]
    [InlineData(2, 2, "a", "b", false, true, false)]
    [InlineData(2, 2, "a", "a", true, true, false)]
    [InlineData(2, 2, "a", "a", false, false, false)]
    public void SearchContinuationRequiresOriginalNavigationAndReadyWorkspace(long captured, long current,
        string connection, string active, bool closed, bool ready, bool expected) =>
        Assert.Equal(expected, WorkspaceNavigationPolicy.CanContinueCommand(captured, current,
            connection, active, closed, ready));

    [Fact]
    public void LaunchIntentPreservesFirstMatchingArguments()
    {
        var intent = WorkspaceStartupPolicy.ParseIntent(
            new[] { "app.exe", "--open", "17", "first.GMCS", "--open", "88", "second.gmcs" });
        Assert.Equal(17, intent.DocumentId);
        Assert.Equal("first.GMCS", intent.LinkPath);
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("2147483648")]
    public void InvalidLaunchIdDoesNotSuppressPortableLink(string input)
    {
        var intent = WorkspaceStartupPolicy.ParseIntent(new[] { "app.exe", "--open", input, "x.gmcs" });
        Assert.Equal(0, intent.DocumentId);
        Assert.Equal("x.gmcs", intent.LinkPath);
    }

    [Fact]
    public void MissingLaunchArgumentIsEmpty()
    {
        var intent = WorkspaceStartupPolicy.ParseIntent(new[] { "app.exe", "--open" });
        Assert.Equal(0, intent.DocumentId);
        Assert.Null(intent.LinkPath);
    }

    [Fact]
    public void SuccessfulStartupTransfersConnectionOwnership()
    {
        var connection = new Resource();
        Assert.Same(connection, WorkspaceStartupPolicy.ReadOwned(connection, () => connection));
        Assert.Equal(0, connection.Disposals);
        connection.Dispose();
        Assert.Equal(1, connection.Disposals);
    }

    [Fact]
    public void FailedOrCancelledStartupDisposesUnpublishedConnection()
    {
        var failed = new Resource();
        Assert.Throws<InvalidOperationException>(() =>
            WorkspaceStartupPolicy.ReadOwned<int>(failed, () => throw new InvalidOperationException()));
        Assert.Equal(1, failed.Disposals);
        var cancelled = new Resource();
        Assert.Throws<OperationCanceledException>(() =>
            WorkspaceStartupPolicy.ReadOwned<int>(cancelled, () => throw new OperationCanceledException()));
        Assert.Equal(1, cancelled.Disposals);
    }

    [Fact]
    public void SearchAndSelectionFenceNavigationAfterAsyncRead()
    {
        var nav = Source("MainWindow.Navigation.cs");
        foreach (var name in new[] { "OpenGlobalSearch()", "ReloadAndSelect(int objectId)" })
        {
            var start = nav.IndexOf("private async void " + name, StringComparison.Ordinal);
            Assert.True(start >= 0);
            var end = nav.IndexOf("\n    private ", start + 1, StringComparison.Ordinal);
            var code = end < 0 ? nav[start..] : nav[start..end];
            var capture = code.IndexOf("var navigation = _estimateOpenGeneration;", StringComparison.Ordinal);
            var read = code.IndexOf("await ReloadNavigationDataAsync(", StringComparison.Ordinal);
            Assert.True(read > capture);
            var guard = code.IndexOf("if (!Current()) return;", read, StringComparison.Ordinal);
            Assert.True(capture >= 0 && read > capture && guard > read);
        }
    }

    private sealed class Resource : IDisposable
    {
        public int Disposals { get; private set; }
        public void Dispose() => Disposals++;
    }

    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }
}
