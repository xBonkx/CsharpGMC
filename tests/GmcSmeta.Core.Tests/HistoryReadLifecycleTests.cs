using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class HistoryReadLifecycleTests
{
    [Fact]
    public void CancelledReadsDoNotOpenSql()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            SqlServerHistory.ContractScope("invalid connection", 1, cancellation.Token));
        Assert.Throws<OperationCanceledException>(() =>
            SqlServerHistory.List("invalid connection", token: cancellation.Token));
        Assert.Throws<OperationCanceledException>(() =>
            SqlServerHistory.ReadSnapshot("invalid connection", 1, token: cancellation.Token));
        Assert.Throws<OperationCanceledException>(() =>
            SqlServerHistory.ReadSnapshot("invalid connection", token: cancellation.Token));
        Assert.Throws<OperationCanceledException>(() =>
            SqlServerHistory.ReadOwnedSchema32OnWorker("invalid connection", "invalid nonce",
                1, 2, null, token: cancellation.Token));
        Assert.Throws<OperationCanceledException>(() =>
            SqlServerHistory.ReadOwnedSchema32OnWorker("invalid connection", "invalid nonce",
                null, null, null, token: cancellation.Token));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3001)]
    public void SnapshotRejectsInvalidLimitsBeforeOpeningSql(int limit)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SqlServerHistory.ReadSnapshot("invalid connection", 1, limit));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SqlServerHistory.ReadOwnedSchema32OnWorker("invalid connection", "invalid nonce", 1, 2, null, limit));
    }

    [Theory]
    [InlineData(1L, null)]
    [InlineData(null, 2L)]
    public void OwnedHistoryRejectsAnUnpairedDocumentAndObjectBeforeOpeningSql(long? contractId, long? objectId)
    {
        var error = Assert.Throws<ArgumentException>(() =>
            SqlServerHistory.ReadOwnedSchema32OnWorker("invalid connection", "invalid nonce",
                contractId, objectId, displayed: null));
        Assert.Equal("expectedObjectId", error.ParamName);
    }

    [Fact]
    public void ScopedHistoryReadsUseOneConnectionAndRejectMixedRevisions()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerHistory.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerHistory.cs"));
        var start = source.IndexOf("public static HistorySnapshot ReadSnapshot(", StringComparison.Ordinal);
        var end = source.IndexOf("private static void ValidateLimit(", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var snapshot = source[start..end];
        Assert.Equal(1, snapshot.Split("SqlReadCancellation.Open(connectionString, token)", StringSplitOptions.None).Length - 1);
        Assert.Contains("if (contractId is not long id)", snapshot);
        Assert.Contains("List(conn, null, limit, token)", snapshot);
        Assert.Contains("for (var attempt = 0; attempt < 2; attempt++)", snapshot);
        var before = snapshot.IndexOf("var before = Revision();", StringComparison.Ordinal);
        var scope = snapshot.IndexOf("ContractScope(conn, id, token)", StringComparison.Ordinal);
        var rows = snapshot.IndexOf("List(conn, id, limit, token)", StringComparison.Ordinal);
        var after = snapshot.IndexOf("var after = Revision();", StringComparison.Ordinal);
        var guard = snapshot.IndexOf("!string.IsNullOrWhiteSpace(before) && before == after", StringComparison.Ordinal);
        Assert.True(before >= 0 && before < scope && scope < rows && rows < after && after < guard);
        Assert.Contains("scope is null", snapshot);
        Assert.Contains("Array.Empty<HistoryEntry>()", snapshot);
        Assert.Contains("throw new InvalidOperationException", snapshot);
        var owned = source[source.IndexOf("ReadOwnedSchema32OnWorker(string connectionString", StringComparison.Ordinal)..end];
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32OnWorker", owned);
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, ct, displayed)", owned);
        Assert.Contains("return (snapshot, cursor);", owned);
        Assert.Contains("ReadDocumentProjection(conn, tx, id, expectedObjectId!.Value, limit, ct)", owned);
        Assert.Contains("List(conn, null, limit, ct, tx)", owned);
        var projection = source[source.IndexOf("private static HistorySnapshot ReadDocumentProjection", StringComparison.Ordinal)..
            source.IndexOf("private static HistoryScope? ContractScope(SqlConnection", StringComparison.Ordinal)];
        Assert.Contains("AddListParameters(cmd, contractId, limit)", projection);
        Assert.Contains("ScopeSql + \" AND c.object_id=@expectedObjectId; IF @@ROWCOUNT = 0 RETURN; \" + ListSql", projection);
        Assert.Contains("cmd.Parameters.Add(\"@expectedObjectId\", SqlDbType.BigInt).Value = expectedObjectId;", projection);
        Assert.Contains("reader.Read() ? ReadScope(reader) : null", projection);
        Assert.Contains("entries = ReadEntries(reader, token)", projection);
        Assert.Contains("if (!reader.NextResult())", projection);
        Assert.Contains("if (reader.NextResult())", projection);
        Assert.Equal(1, projection.Split("SqlReadCancellation.ExecuteReader", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("Revision(", owned);
        Assert.Equal(2, source.Split("conn, transaction) { CommandTimeout = 20 }").Length - 1);
    }

    [Fact]
    public void OwnedHistoryRetainsOnlyAnExactlyPublishedSameOwnerContinuation()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.App/HistoryWindow.xaml.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        Assert.Contains("_refreshOwnedHistory = nonce is not null\n", source.Replace("\r\n", "\n"));
        Assert.Contains("if (_historyLoaded) CheckHistoryContext();", source);
        Assert.Contains("if (_historyNeedsRefresh && !_contextRevoked && _refreshOwnedHistory is { } refresh)", source);
        Assert.Contains("await refresh();", source);
        Assert.Contains("displayed = SqlFeedSnapshot.RequireRecoveryBasis(live, _acceptedHistoryCursor);", source);
        var candidate = source.IndexOf("_all = snapshot.Rows;", StringComparison.Ordinal);
        var verifyBound = source.IndexOf("if (applied && PublicationCurrent())", StringComparison.Ordinal);
        var assign = source.IndexOf("_acceptedHistoryCursor = snapshot.Cursor;", StringComparison.Ordinal);
        Assert.True(candidate >= 0 && candidate < verifyBound && verifyBound < assign);
        var filter = source[source.IndexOf("private async Task<bool> TryApplyFilterAsync()", StringComparison.Ordinal)..
            source.IndexOf("private async void HistoryWindow_PreviewKeyDown", StringComparison.Ordinal)];
        Assert.Contains("return Current() && ReferenceEquals(HistoryGrid.ItemsSource, visible);", filter);
        var context = source[source.IndexOf("private bool CheckHistoryContext()", StringComparison.Ordinal)..
            source.IndexOf("private void SearchBox_TextChanged", StringComparison.Ordinal)];
        Assert.Contains("if (_initialPublicationCurrent is { } candidate) return candidate();", context);
        Assert.Contains("accepted.IsCompletedContinuationOf(live)", context);
        var outdated = context[context.IndexOf("private bool RejectStaleHistory", StringComparison.Ordinal)..
            context.IndexOf("private bool RevokeHistoryContext", StringComparison.Ordinal)];
        Assert.Contains("live?.IsCompletedContinuationOf(accepted) != true", outdated);
        Assert.Contains("return RevokeHistoryContext();", outdated);
        Assert.Contains("ClearHistoryRows();", outdated);
        Assert.Contains("_historyNeedsRefresh = true;", outdated);
        Assert.DoesNotContain("_acceptedHistoryCursor = null;", outdated);
        Assert.Contains("_acceptedHistoryCursor = null;", context);
        var catchStart = source.IndexOf("catch (Exception ex)", StringComparison.Ordinal);
        var finallyStart = source.IndexOf("finally", catchStart, StringComparison.Ordinal);
        Assert.Contains("ClearHistoryRows();", source[catchStart..finallyStart]);
        Assert.DoesNotContain("_acceptedHistoryCursor = null;", source[catchStart..finallyStart]);
        Assert.Contains("e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None && _refreshOwnedHistory is { } refresh", source);
        Assert.Contains("ReferenceEquals(rows, _all) && CheckHistoryContext()", source);
    }

    [Fact]
    public void HistoryWindowLoadsOnWorkerAndDoesNotPublishAfterClose()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "HistoryWindow.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "HistoryWindow.xaml.cs"));
        Assert.Contains("Loaded += async", source);
        Assert.Contains("Closed += (_, _) => { _closed = true; _loadCancellation?.Cancel(); _searchTimer.Stop(); }", source);
        Assert.Contains("await Task.Run", source);
        Assert.Contains("SqlServerHistory.ReadSnapshot(connectionString, contractId, token: token)", source);
        Assert.Contains("SqlServerHistory.ReadOwnedSchema32OnWorker(connectionString, nonce, contractId, expectedObjectId, displayed, token: token)", source);
        Assert.Contains("if (_scopedContextCurrent?.Invoke() == false) return RevokeHistoryContext();", source);
        Assert.Contains("live?.IsCompletedContinuationOf(displayed) != true", source);
        Assert.Contains("!snapshot.Cursor.IsCompletedContinuationOf(liveFloor)", source);
        Assert.Contains("Rows: rows, Cursor: cursor", source);
        var app = Path.Combine(root.FullName, "src", "GmcSmeta.App");
        var shell = File.ReadAllText(Path.Combine(app, "MainWindow.xaml.cs"));
        Assert.Contains("new HistoryWindow(connection, contractId, target?.ObjectId, route.Nonce, route.Cursor,", shell);
        Assert.Contains("route.Nonce is null ? null : ContextCurrent", shell);
        Assert.Contains("route.Nonce is null ? null : () => ScopedShellCursor", shell);
        var editor = File.ReadAllText(Path.Combine(app, "EstimateView.Header.cs"));
        Assert.Contains("main.OpenHistory(_contractId);", editor);
        Assert.Contains("var scope = data.Scope;", source);
        Assert.Contains("var entries = data.Entries;", source);
        Assert.DoesNotContain("SqlServerHistory.ContractScope(", source);
        Assert.DoesNotContain("SqlServerHistory.List(", source);
        Assert.Contains("ReferenceEquals(_loadCancellation, cancellation)", source);
        Assert.Contains("if (!PublicationCurrent()) return;", source);
        Assert.Contains("_contextRevoked = true;", source);
        Assert.Contains("_all = snapshot.Rows;", source);
        Assert.Contains("var words = HistoryPresentation.SearchWords(query);", source);
        Assert.Contains("HistoryPresentation.MatchesSearchWords(words, row.SearchLine)", source);
        Assert.Contains("words.Length == 0 ? rows", source);
        Assert.Contains("public string SearchLine { get; }", source);
        var filter = source[source.IndexOf("private async void ApplyFilter()", StringComparison.Ordinal)..
            source.IndexOf("private async void HistoryWindow_PreviewKeyDown", StringComparison.Ordinal)];
        Assert.Contains("generation == _filterGeneration", filter);
        Assert.Contains("ReferenceEquals(rows, _all) && CheckHistoryContext()", filter);
        Assert.Contains("var visible = await OpeningGridRows.BindReadOnly(HistoryGrid, shown, Current, ActualHeight);\n        if (visible is null || !Current()) return false;", filter.Replace("\r\n", "\n"));
        Assert.Contains("if (!Current()) return false;", filter);
        Assert.Contains("if (Current()) EmptyText.Visibility", filter);
    }
}
