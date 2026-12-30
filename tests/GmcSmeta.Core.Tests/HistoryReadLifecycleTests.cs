using System.Data;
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
        var projectionCall = snapshot.IndexOf("ReadDocumentProjection(conn, null, id, null, limit, token)", StringComparison.Ordinal);
        var after = snapshot.IndexOf("var after = Revision();", StringComparison.Ordinal);
        var guard = snapshot.IndexOf("!string.IsNullOrWhiteSpace(before) && before == after", StringComparison.Ordinal);
        Assert.True(before >= 0 && before < projectionCall && projectionCall < after && after < guard);
        Assert.DoesNotContain("ContractScope(conn, id, token)", snapshot);
        Assert.DoesNotContain("List(conn, id, limit, token)", snapshot);
        Assert.Contains("return snapshot;", snapshot);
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
        Assert.Contains("expectedObjectId.HasValue ? \" AND c.object_id=@expectedObjectId\" : \"\"", projection);
        Assert.Contains("ScopeSql + ownerFilter + \"; IF @@ROWCOUNT = 0 RETURN; \" + ListSql", projection);
        Assert.Contains("if (expectedObjectId is long ownerId)", projection);
        Assert.Contains("cmd.Parameters.Add(\"@expectedObjectId\", SqlDbType.BigInt).Value = ownerId;", projection);
        Assert.Contains("reader.Read() ? ReadScope(reader) : null", projection);
        Assert.Contains("entries = ReadEntries(reader, token)", projection);
        Assert.Contains("if (!reader.NextResult())", projection);
        Assert.Contains("if (reader.NextResult())", projection);
        Assert.Equal(1, projection.Split("SqlReadCancellation.ExecuteReader", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("Revision(", owned);
        Assert.Equal(2, source.Split("conn, transaction) { CommandTimeout = 20 }").Length - 1);
    }

    private static DataTable Heading(bool exists)
    {
        var table = new DataTable();
        for (var i = 0; i < 5; i++) table.Columns.Add("c" + i, typeof(string));
        if (exists) table.Rows.Add("kp", "17", DBNull.Value, "Example", DBNull.Value);
        return table;
    }

    private static DataTable Journal()
    {
        var table = new DataTable();
        Type[] types = [typeof(long), typeof(DateTime), typeof(string), typeof(string),
            typeof(long), typeof(string), typeof(string), typeof(long), typeof(long)];
        for (var i = 0; i < types.Length; i++) table.Columns.Add("c" + i, types[i]);
        return table;
    }

    [Fact]
    public void BatchedProjectionPreservesReturnedOrderAndNulls()
    {
        using var heading = Heading(true);
        using var journal = Journal();
        var date = new DateTime(2026, 12, 31);
        journal.Rows.Add(42L, date, "user", "position", 8L, "update", "text", 17L, 3L);
        journal.Rows.Add(41L, DBNull.Value, DBNull.Value, "object", DBNull.Value,
            "update", DBNull.Value, DBNull.Value, 3L);
        using var reader = new DataTableReader([heading, journal]);
        var result = SqlServerHistory.ReadDocumentProjectionRows(reader, CancellationToken.None);
        Assert.NotNull(result.Scope);
        Assert.Equal("", result.Scope!.ObjectName);
        Assert.Contains("Example", result.Scope.Title);
        Assert.Collection(result.Entries,
            row => Assert.Equal(new SqlServerHistory.HistoryEntry(42, date, "user", "position", 8,
                "update", "text", 17, 3), row),
            row => Assert.Equal(new SqlServerHistory.HistoryEntry(41, null, "", "object", null,
                "update", "", null, 3), row));
    }

    [Fact]
    public void BatchedProjectionHandlesMissingHeadingAndEmptyJournal()
    {
        using var absent = Heading(false);
        using var missingReader = absent.CreateDataReader();
        var missing = SqlServerHistory.ReadDocumentProjectionRows(missingReader, CancellationToken.None);
        Assert.Null(missing.Scope);
        Assert.Empty(missing.Entries);
        using var heading = Heading(true);
        using var journal = Journal();
        using var presentReader = new DataTableReader([heading, journal]);
        var present = SqlServerHistory.ReadDocumentProjectionRows(presentReader, CancellationToken.None);
        Assert.NotNull(present.Scope);
        Assert.Empty(present.Entries);
    }

    [Fact]
    public void BatchedProjectionFailsClosedForMalformedResultSetsAndCancelledReads()
    {
        using var heading = Heading(true);
        using var absent = Heading(false);
        using var journal = Journal();
        using var extra = Journal();
        using var missingJournal = heading.CreateDataReader();
        Assert.Throws<InvalidDataException>(() => SqlServerHistory.ReadDocumentProjectionRows(missingJournal, CancellationToken.None));
        using var leakedJournal = new DataTableReader([absent, journal]);
        Assert.Throws<InvalidDataException>(() => SqlServerHistory.ReadDocumentProjectionRows(leakedJournal, CancellationToken.None));
        using var excessive = new DataTableReader([heading, journal, extra]);
        Assert.Throws<InvalidDataException>(() => SqlServerHistory.ReadDocumentProjectionRows(excessive, CancellationToken.None));
        using var cancelled = new DataTableReader([heading, journal]);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => SqlServerHistory.ReadDocumentProjectionRows(cancelled, cancellation.Token));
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
