using System.Threading;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class DirectorReadLifecycleTests
{
    [Theory]
    [InlineData("17", "17", 0, true)]
    [InlineData("17", "18", 0, false)]
    [InlineData("17", "17", 1, false)]
    [InlineData("", "", 0, false)]
    [InlineData(" ", " ", 0, false)]
    public void ReuseRequiresMatchingNonemptyRevisionAndDay(string cached, string current, int offset, bool expected)
    {
        var day = new DateTime(2026, 11, 28);
        Assert.Equal(expected, SqlServerDirector.CanReuseSnapshot(cached, current, day.AddDays(offset), day));
        Assert.False(SqlServerDirector.CanReuseSnapshot(cached, current, null, day));
    }

    [Fact]
    public void CancelledReadDoesNotOpenSql()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            SqlServerDirector.ReadIfChanged("", "kp", "", null, cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() =>
            SqlServerDirector.ReadOwned("", "", "kp", null, cancellation.Token));
    }

    [Fact]
    public void ViewChecksCurrentGenerationAndExportsCapturedRows()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "DirectorView.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "DirectorView.xaml.cs"));
        var shell = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.xaml.cs"));
        Assert.Contains("ScopedShellNonce == nonce ? ScopedShellCursor : null", shell);
        Assert.Contains("SqlFeedSnapshot.RequireRecoveryBasis(_ownedCursor, RequireCurrentOwnerCursor())", code);
        Assert.Contains("!OwnsCurrentProjection(data.Cursor)", code);
        Assert.Contains("OwnsCurrentProjection(_ownedCursor)", code);
        Assert.Contains("OwnsCurrentProjection(displayed)", code);
        Assert.Contains("_snapshots.GetValueOrDefault(mode)", code);
        Assert.Contains("_snapshots.Clear();", code);
        Assert.Contains("SqlServerDirector.ReadOwned(connectionString, nonce, mode, displayed, token,", code);
        Assert.Contains("cached?.Cursor, cached?.EnabledKinds, cached?.Day", code);
        Assert.Contains("_ownedPollTimer?.Stop();", code);
        Assert.Contains("_readCancellation is null && CanPublishOwnedPoll()", code);
        Assert.Contains("if (poll && !CanPublishOwnedPoll()) return;", code);
        Assert.Contains("if (poll && ReferenceEquals(cached?.Rows, data.Rows))", code);
        Assert.Contains("if (snapshot.ReusePublished)", code);
        Assert.Contains("_snapshots[mode] = data;", code);
        Assert.Contains("_ownedCursor = data.Cursor", code);
        var rebind = code.IndexOf("DirectorGrid.ItemsSource = data.Rows;", StringComparison.Ordinal);
        var restoreSelection = code.IndexOf("DirectorGrid.SelectedItem = selectedRow", rebind, StringComparison.Ordinal);
        var publish = code.IndexOf("_snapshots[mode] = data;", restoreSelection, StringComparison.Ordinal);
        var ready = code.IndexOf("_snapshotReady = true;", publish, StringComparison.Ordinal);
        const string generationGuard = "if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;";
        Assert.True(rebind > 0 && restoreSelection > rebind && publish > restoreSelection && ready > publish);
        Assert.Contains("_snapshotReady = false;", code[code.LastIndexOf("if (poll) selection = CaptureSelection(mode);", rebind, StringComparison.Ordinal)..rebind]);
        Assert.Contains(generationGuard, code[rebind..restoreSelection]);
        Assert.Contains(generationGuard, code[restoreSelection..publish]);
        var enableExport = code.IndexOf("ExportButton.IsEnabled = _exportCancellation is null;", restoreSelection, StringComparison.Ordinal);
        Assert.True(enableExport > restoreSelection && publish > enableExport);
        Assert.Contains(generationGuard, code[enableExport..publish]);
        var load = code.IndexOf("private async Task ReloadAsync", StringComparison.Ordinal);
        var setup = code.IndexOf("DirectorGrid.ItemsSource = null;", load, StringComparison.Ordinal);
        var tryStart = code.IndexOf("try", load, StringComparison.Ordinal);
        var gate = code.IndexOf("await _readGate.WaitAsync(token);", setup, StringComparison.Ordinal);
        Assert.True(tryStart > load && setup > tryStart && gate > setup);
        Assert.Contains(generationGuard, code[setup..gate]);
        var failure = code.IndexOf("catch (Exception ex)", ready, StringComparison.Ordinal);
        var disable = code.IndexOf("ExportButton.IsEnabled = false;", failure, StringComparison.Ordinal);
        var clear = code.IndexOf("DirectorGrid.ItemsSource = null;", disable, StringComparison.Ordinal);
        Assert.Contains(generationGuard, code[disable..clear]);
        Assert.Contains("if (poll && _snapshotReady && !CanPublishOwnedPoll()) return;", code);
        Assert.Contains("await _readGate.WaitAsync(token);", code);
        Assert.Contains("if (entered) _readGate.Release();", code);
        Assert.Contains("if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;", code);
        Assert.Contains("if (data.Day != DateTime.Today)", code);
        Assert.Contains("DirectorGrid.Items.OfType<DirectorPreviewRow>().ToArray()", code);
        Assert.Contains("await ContractDocumentSave.XlsxAsync", code);
        Assert.Contains("() => CreateWorkbook(rows, token), token", code);
        var export = code[code.IndexOf("private async void Export_Click", StringComparison.Ordinal)..
            code.IndexOf("private static XLWorkbook CreateWorkbook", StringComparison.Ordinal)];
        Assert.Contains("var generation = _loadGeneration;", export);
        Assert.Contains("var displayed = _ownedCursor;", export);
        Assert.Contains("var source = DirectorGrid.ItemsSource;", export);
        Assert.Contains("_snapshotReady && generation == _loadGeneration", export);
        Assert.Contains("ReferenceEquals(source, DirectorGrid.ItemsSource)", export);
        Assert.Contains("displayed is { IsPartial: false } && ReferenceEquals(displayed, _ownedCursor)", export);
        Assert.Contains("OwnedNonce is null ? null : CurrentExport", export);
        Assert.Contains("var basis = _snapshots.GetValueOrDefault(mode);", export);
        Assert.Contains("!ReferenceEquals(basis.Rows, source)", export);
        Assert.Contains("!ReferenceEquals(basis.Cursor, displayed)", export);
        Assert.Contains("basis.EnabledKinds is null", export);
        Assert.Contains("if (basis.Day != DateTime.Today)", export);
        Assert.Contains("basis!.Cursor, basis.EnabledKinds, basis.Day, ct", export);
        Assert.Contains("ReferenceEquals(basis, _snapshots.GetValueOrDefault(mode))", export);
        Assert.Contains("basis?.Day == DateTime.Today", export);
        Assert.Contains("requireFresh: OwnedNonce is null ? null : RequireFresh", export);
        Assert.Contains("if (ReferenceEquals(_exportCancellation, cancellation))", export);
        Assert.Contains("_exportCancellation?.Cancel();", code);
        Assert.DoesNotContain("foreach (var rowItem in DirectorGrid.Items", code);
    }

    [Fact]
    public void OwnedRefreshRestoresCurrentCellOnlyOnItsOwnReboundSnapshot()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.App/DirectorView.xaml.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var rebind = code.IndexOf("DirectorGrid.ItemsSource = data.Rows;", StringComparison.Ordinal);
        Assert.Contains("CaptureSelection(mode)", code[..rebind]);
        var end = code.IndexOf("TileTotalValue.Text = Money.Format", rebind, StringComparison.Ordinal);
        var restore = code[rebind..end];
        Assert.Contains("if (!SameBoundProjection())", restore);
        var predicate = code.IndexOf("bool SameBoundProjection()", StringComparison.Ordinal);
        Assert.True(predicate >= 0 && predicate < rebind);
        var bound = code[predicate..rebind];
        Assert.Contains("ReferenceEquals(DirectorGrid.ItemsSource, data.Rows)", bound);
        Assert.Contains("OwnsCurrentProjection(data.Cursor)", bound);
        Assert.Contains("row.ObjectId == currentId", restore);
        Assert.Contains("DirectorGrid.Columns.Contains(column)", restore);
        Assert.Contains("DirectorGrid.CurrentCell = new DataGridCellInfo", restore);
        Assert.DoesNotContain(".Focus(", restore);
    }

    [Fact]
    public void OwnedRecoveryAdvancesTheCursorOnlyWithTheSameAppliedProjection()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.App/DirectorView.xaml.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var load = code.IndexOf("private async Task ReloadAsync", StringComparison.Ordinal);
        var read = code.IndexOf("var data = await Task.Run", load, StringComparison.Ordinal);
        var reuse = code.IndexOf("if (poll && ReferenceEquals(cached?.Rows, data.Rows))", read, StringComparison.Ordinal);
        var bind = code.IndexOf("if (poll) selection = CaptureSelection(mode);", reuse, StringComparison.Ordinal);
        var finish = code.IndexOf("ExportButton.IsEnabled = _exportCancellation is null;", bind, StringComparison.Ordinal);
        var ready = code.IndexOf("_snapshotReady = true;", finish, StringComparison.Ordinal);
        const string cursor = "_ownedCursor = data.Cursor;";
        Assert.DoesNotContain("_ownedCursor = ", code[read..reuse]);
        Assert.Contains("bool SameBoundProjection() => ReferenceEquals(DirectorGrid.ItemsSource, data.Rows) &&", code[read..reuse]);
        Assert.Contains("mode == ((ModeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? \"contracts\")", code[read..reuse]);
        Assert.Contains("OwnsCurrentProjection(data.Cursor);", code[read..reuse]);
        Assert.Matches(@"(?s)if \(!SameBoundProjection\(\)\)\s*throw [^;]*;\s*if \(OwnedNonce is not null\) _ownedCursor = data\.Cursor;\s*_snapshots\[mode\] = data;", code[reuse..bind]);
        Assert.DoesNotContain("_ownedCursor = ", code[bind..finish]);
        Assert.Contains("if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;", code[finish..ready]);
        var final = code[finish..ready];
        var guard = final.IndexOf("if (OwnedNonce is not null && !SameBoundProjection())", StringComparison.Ordinal);
        var publishedCursor = final.IndexOf(cursor, StringComparison.Ordinal);
        var publishedSnapshot = final.IndexOf("_snapshots[mode] = data;", StringComparison.Ordinal);
        Assert.True(guard >= 0 && publishedCursor > guard && publishedSnapshot > publishedCursor);
    }

    [Fact]
    public async Task OwnedExportRejectsMissingSnapshotBeforeConnecting()
    {
        await Assert.ThrowsAsync<SqlWriteDependencyException>(() =>
            SqlServerDirector.RequireOwnedExportCurrentAsync("invalid", "invalid", null, null,
                DateTime.Today, CancellationToken.None));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SqlServerDirector.RequireOwnedExportCurrentAsync("invalid", "invalid", null, null,
                DateTime.Today, cancellation.Token));
    }

    [Fact]
    public void CancelledSelectedFinanceReadDoesNotEnumerateIdsOrOpenSql()
    {
        using var connection = new Microsoft.Data.SqlClient.SqlConnection();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        IEnumerable<int> Ids()
        {
            throw new InvalidOperationException("Cancelled input was enumerated.");
#pragma warning disable CS0162
            yield return 1;
#pragma warning restore CS0162
        }
        Assert.ThrowsAny<OperationCanceledException>(() =>
            GmcSmeta.Core.Domain.FinanceReader.ReadSelected(connection, Ids(), out _, cancellation.Token));
    }

    [Theory]
    [InlineData("Db/SqlServerDirector.cs", "SqlServerDatabase.OpenAsync(connectionString, token)")]
    [InlineData("Db/SqlServerDirector.cs", "string Revision() => SqlReadCancellation.Revision(conn, token);")]
    [InlineData("Db/SqlServerDirector.cs", "SqlServerAgreements.Enabled(conn, transaction, token)")]
    [InlineData("Db/SqlServerDirector.cs", "SqlReadCancellation.ExecuteReader(read, token)")]
    [InlineData("Db/SqlServerDirector.cs", "out var totals, token")]
    [InlineData("Db/SqlServerAgreements.cs", "cmd.ExecuteScalarAsync(token)")]
    [InlineData("Domain/Finance.cs", "Totals.ReadSqlBatch(conn, scope, out var rules, token: token,")]
    [InlineData("Domain/Finance.cs", "ReadFinance(conn, batchTotals, rules, scope, token, transaction, rehearsalSchema)")]
    [InlineData("Db/SqlServerDirector.cs", "SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct,")]
    [InlineData("Db/SqlServerDirector.cs", "probeCursor: cachedDay == day ? cachedCursor : null")]
    [InlineData("Db/SqlServerDirector.cs", "checkpoint.Cursor.IsPartial ||")]
    [InlineData("Db/SqlServerDirector.cs", "probeCursor: cursor, probeKinds: kinds")]
    [InlineData("Db/SqlServerDirector.cs", "if (!checkpoint.Unchanged || checkpoint.HistoryLost || day != DateTime.Today)")]
    [InlineData("Db/SqlServerDirector.cs", "!checkpoint.Cursor.IsCompletedContinuationOf(displayed)")]
    [InlineData("Db/SqlServerDirector.cs", "(c.kind=N'kp' OR c.kind IS NULL) AND c.stage_of IS NULL")]
    [InlineData("Db/SqlServerDirector.cs", "c.kind IN (N'main',N'dop')")]
    [InlineData("Db/SqlServerDirector.cs", "if (kpOnly) list.Clear();")]
    [InlineData("Db/SqlServerDirector.cs", "reuse ? Array.Empty<DirectorRow>() : ReadRows(conn, mode, day, ct, tx)")]
    [InlineData("Db/SqlServerDirector.cs", "read.Transaction = transaction;")]
    [InlineData("Domain/Finance.cs", "transaction: transaction, rehearsalSchema: rehearsalSchema")]
    [InlineData("Domain/Finance.cs", "SqlReadCancellation.ExecuteReader(cmd, token)")]
    [InlineData("Domain/Finance.cs", "ReadActAmounts(r, headers, token)")]
    [InlineData("Domain/Finance.Acts.cs", "token.ThrowIfCancellationRequested();")]
    public void ReadCancellationReachesEachSqlPhase(string relative, string expected)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", relative));
        Assert.Contains(expected, source);
    }
}
