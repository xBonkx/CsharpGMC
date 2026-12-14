namespace GmcSmeta.Core.Tests;

public sealed class EagerWorkspaceStartupSourceTests
{
    [Fact]
    public void WorkerStartsBeforeShellAndConstructorFailureRetiresIt()
    {
        var code = Read("MainWindow.xaml.cs");
        var start = code.IndexOf("public MainWindow()", StringComparison.Ordinal);
        var end = code.IndexOf("private void InitializeStartupShell()", start, StringComparison.Ordinal);
        var body = code[start..end];
        Assert.True(body.IndexOf("_sqlConnectionString =", StringComparison.Ordinal) <
            body.IndexOf("BeginEarlyStartupRead();", StringComparison.Ordinal));
        Assert.True(body.IndexOf("BeginEarlyStartupRead();", StringComparison.Ordinal) <
            body.IndexOf("InitializeStartupShell();", StringComparison.Ordinal));
        Assert.Contains("catch { RetireEarlyStartupRead(); throw; }", body);
    }

    [Fact]
    public void BackgroundReadHasOneTransferAndFreshRetry()
    {
        var code = Read("MainWindow.StartupRead.cs");
        Assert.Contains("Task.Run(() => ReadStartupData(cancellation.Token), cancellation.Token)", code);
        Assert.Contains("return await Task.Run(() => ReadStartupData(token), token);", code);
        Assert.Contains("_earlyStartupRead = null;", code);
        Assert.Contains("using (token.Register(() => cancellation.Cancel()))", code);
        Assert.Contains("return await early.Claim();", code);
        Assert.DoesNotContain(".Wait()", code);
        Assert.DoesNotContain(".Result", code);
        var yield = code.IndexOf("await System.Windows.Threading.Dispatcher.Yield(", StringComparison.Ordinal);
        var guard = code.IndexOf("if (_startupClosed || token.IsCancellationRequested)", yield, StringComparison.Ordinal);
        var claim = code.IndexOf("return await early.Claim();", guard, StringComparison.Ordinal);
        Assert.True(yield >= 0 && guard > yield && claim > guard);
        Assert.Contains("RetireEarlyStartupRead();", code[guard..claim]);
    }

    [Fact]
    public void CloseRetiresUnclaimedReadAndNeverPublishesIt()
    {
        var main = Read("MainWindow.xaml.cs");
        var closed = main[main.IndexOf("protected override void OnClosed(", StringComparison.Ordinal)..];
        Assert.True(closed.IndexOf("_startupClosed = true;", StringComparison.Ordinal) <
            closed.IndexOf("RetireEarlyStartupRead();", StringComparison.Ordinal));
        var read = Read("MainWindow.StartupRead.cs");
        Assert.Contains("_startupReadRetirement = Task.Run(() => RetireStartupReadAsync(early, cancellation));", read);
        Assert.Contains("early.AbandonAsync(data => data.Connection.Dispose()).ConfigureAwait(false)", read);
        Assert.DoesNotContain("_serverConn =", read);
        Assert.DoesNotContain("_ready =", read);
    }

    [Fact]
    public void OriginalPublicationAndConsistentSqlGuardsStillFollowTheRead()
    {
        var main = Read("MainWindow.xaml.cs");
        var read = main.IndexOf("var loaded = await ReadInitialWorkspaceAsync(token);", StringComparison.Ordinal);
        var closed = main.IndexOf("if (_startupClosed || token.IsCancellationRequested)", read, StringComparison.Ordinal);
        var publish = main.IndexOf("_serverConn = loaded.Connection;", closed, StringComparison.Ordinal);
        Assert.True(read >= 0 && closed > read && publish > closed);
        Assert.Contains("loaded.Connection.Dispose();", main[closed..publish]);
        Assert.Contains("WorkspaceStartupPolicy.ReadOwned(connection, () =>", main);
        Assert.Contains("Workspace.ReadConsistentNavigation(connection, token)", main);
        Assert.Contains("if (_startupInProgress || _startupClosed) return false;", main);
    }

    [Fact]
    public void LegacyProtocolGuardRunsInsideOwnedBackgroundReadBeforeNavigation()
    {
        var main = Read("MainWindow.xaml.cs");
        var start = main.IndexOf("private StartupData ReadStartupData(", StringComparison.Ordinal);
        var owned = main.IndexOf("WorkspaceStartupPolicy.ReadOwned(connection, () =>", start, StringComparison.Ordinal);
        var admission = main.IndexOf("SqlWriteClientAdmission.RequireLegacyWorkspace(connection, token)", owned, StringComparison.Ordinal);
        var navigation = main.IndexOf("Workspace.ReadConsistentNavigation(connection, token)", admission, StringComparison.Ordinal);
        Assert.True(start >= 0 && owned > start && admission > owned && navigation > admission);
        var smoke = Read("App.xaml.cs");
        var check = smoke.IndexOf("SqlWriteClientAdmission.RequireLegacyWorkspace(conn)", StringComparison.Ordinal);
        Assert.True(check >= 0 && smoke.IndexOf("new EstimateView(conn, doc, cs)", check, StringComparison.Ordinal) > check);
    }

    [Fact]
    public void FirstDocumentLoadReadmitsItsOwnLegacyConnectionBeforeRevision()
    {
        var estimate = Read("EstimateView.xaml.cs");
        Assert.Contains("_ = ReloadDocumentAsync();", estimate);
        var capture = estimate.IndexOf("var initialEstimateLoad = _estimate is null;", StringComparison.Ordinal);
        Assert.True(capture >= 0);
        var scoped = estimate.IndexOf("return await ReadOwnedEstimateSnapshotAsync(scopedNonce", capture, StringComparison.Ordinal);
        Assert.True(scoped > capture);
        var open = estimate.IndexOf("using var read = opened;", scoped, StringComparison.Ordinal);
        Assert.True(open > scoped);
        var guard = estimate.IndexOf("if (initialEstimateLoad) SqlWriteClientAdmission.RequireLegacyWorkspace(read, token);", open, StringComparison.Ordinal);
        Assert.True(guard > open);
        var revision = estimate.IndexOf("SqlServerDatabase.RevisionAsync(read, token", open, StringComparison.Ordinal);
        Assert.True(revision > guard);
    }

    private static string Read(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App"))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }
}
