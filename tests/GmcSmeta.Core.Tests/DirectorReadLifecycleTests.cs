using System.Threading;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class DirectorReadLifecycleTests
{
    [Fact]
    public void DirectorObjectOpenUsesTheCommonObjectNavigationAndCurrentOwner()
    {
        const string file = "src/GmcSmeta.App/MainWindow.xaml.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, file))) root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, file));
        var callback = code[code.IndexOf("view.ObjectOpenRequested +=", StringComparison.Ordinal)..
            code.IndexOf("return view;", code.IndexOf("view.ObjectOpenRequested +=", StringComparison.Ordinal), StringComparison.Ordinal)];
        Assert.Contains("if (!ReferenceEquals(PageHost.Content, view)) return;", callback);
        Assert.Contains("var obj = _objects.FirstOrDefault(o => o.Id == id);", callback);
        Assert.Contains("if (obj is not null) SelectObjectFromNavigation(obj);", callback);
        Assert.DoesNotContain("ShowObject(", callback);
    }

    [Fact]
    public void DirectorResumesRejectedSameGenerationPublicationOnExistingIdleTimer()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "DirectorView.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "DirectorView.xaml.cs"));
        Assert.Contains("await TickOwnedDirectorAsync()", code);
        Assert.Contains("await ReloadAsync(recovery: recovery)", code);
        Assert.Contains("SqlServerDirector.RequireDeferredViewFloor(rejectedProjection, live)", code);
        Assert.Contains("if (rejectedProjection is not null && OwnedNonce is not null)", code);
        Assert.Contains("recovery is null || rejectedProjection.IsCompletedContinuationOf(recoveryReadFloor)", code);
    }

    [Fact]
    public void DirectorDeferredFloorOnlyAcceptsANewerCompleteCursorOfTheSameGeneration()
    {
        var epoch = Guid.NewGuid();
        var rejected = new SqlWriteFeedCursor(epoch, 10, 5, 6);
        var live = new SqlWriteFeedCursor(epoch, 11, 5, 6);
        Assert.Same(live, SqlServerDirector.RequireDeferredViewFloor(rejected, live));
        Assert.Null(SqlServerDirector.RequireDeferredViewFloor(rejected, new SqlWriteFeedCursor(epoch, 10, 5, 6)));
        Assert.Null(SqlServerDirector.RequireDeferredViewFloor(rejected, new SqlWriteFeedCursor(epoch, 9, 5, 6)));
        Assert.Null(SqlServerDirector.RequireDeferredViewFloor(rejected, new SqlWriteFeedCursor(Guid.NewGuid(), 11, 5, 6)));
        Assert.Null(SqlServerDirector.RequireDeferredViewFloor(rejected, new SqlWriteFeedCursor(epoch, 11, 6, 6)));
        Assert.Null(SqlServerDirector.RequireDeferredViewFloor(rejected, new SqlWriteFeedCursor(epoch, 11, 5, 8)));
        var partial = new SqlWriteFeedCursor(epoch, 10, 5, 6, 12, 11, Guid.NewGuid());
        Assert.Null(SqlServerDirector.RequireDeferredViewFloor(partial, live));
        Assert.Null(SqlServerDirector.RequireDeferredViewFloor(rejected, partial));
        Assert.Null(SqlServerDirector.RequireDeferredViewFloor(null, live));
        Assert.Null(SqlServerDirector.RequireDeferredViewFloor(rejected, null));
    }

    [Fact]
    public void DirectorRecoveryUsesOneReadGateAndNeverPublishesAfterOwnerOrActivationIsLost()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "DirectorView.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "DirectorView.xaml.cs"));
        Assert.Equal(1, code.Split("new DispatcherTimer(", StringSplitOptions.None).Length - 1);
        Assert.Equal(1, code.Split("await _readGate.WaitAsync(token)", StringSplitOptions.None).Length - 1);
        Assert.Equal(1, code.Split("BuildSnapshot(_connectionString, mode, cached, token,", StringSplitOptions.None).Length - 1);
        var unloaded = code[code.IndexOf("Unloaded +=", StringComparison.Ordinal)..code.IndexOf("internal void RequestRefresh", StringComparison.Ordinal)];
        Assert.Contains("_deferredOwnedRefresh = null;", unloaded);
        Assert.Contains("++_loadGeneration;", unloaded);
        Assert.Contains("_readCancellation?.Cancel();", unloaded);
        var idle = code[code.IndexOf("private bool CanStartOwnedIdleRead()", StringComparison.Ordinal)..
            code.IndexOf("private SqlWriteFeedCursor RequireCurrentOwnerCursor", StringComparison.Ordinal)];
        Assert.Contains("IsLoaded && IsVisible && IsEnabled", idle);
        Assert.Contains("!System.Windows.Interop.ComponentDispatcher.IsThreadModal", idle);
        Assert.Contains("!ReferenceEquals(recovery, _deferredOwnedRefresh) || _readCancellation is not null", idle);
        Assert.Contains("recovery.Generation != _loadGeneration || recovery.Mode != SelectedDirectorMode()", idle);
        Assert.Contains("if (!live.IsCompletedContinuationOf(recovery.Floor))", idle);
        Assert.Contains("if (!recovery.Floor.IsCompletedContinuationOf(live)) _deferredOwnedRefresh = null;", idle);
        Assert.Contains("if (live is not { IsPartial: false }) return;", idle);

        var reload = code[code.IndexOf("private async Task ReloadAsync", StringComparison.Ordinal)..
            code.IndexOf("private static string Pct", StringComparison.Ordinal)];
        var run = reload.IndexOf("var data = await Task.Run", StringComparison.Ordinal);
        var publication = reload.IndexOf("// A failed or superseded bind never advances", run, StringComparison.Ordinal);
        var catchStart = reload.IndexOf("catch (Exception ex)", publication, StringComparison.Ordinal);
        Assert.True(run > 0 && publication > run && catchStart > publication);
        Assert.Contains("_deferredOwnedRefresh = null;", reload[..run]);
        Assert.Contains("displayed?.IsCompletedContinuationOf(recovery.Floor) != true", reload[..run]);
        Assert.Contains("if (recovery is not null && !CanStartOwnedIdleRead())", reload[run..publication]);
        Assert.Contains("(recovery is null || CanStartOwnedIdleRead())", reload[run..publication]);
        Assert.Contains("if (rejectedProjection is not null && OwnedNonce is not null)", reload[catchStart..]);
        Assert.Contains("recovery is null || rejectedProjection.IsCompletedContinuationOf(recoveryReadFloor)", reload[catchStart..]);
        Assert.DoesNotContain("await ReloadAsync", reload[catchStart..]);
        Assert.DoesNotContain("_ownedCursor = ", reload[catchStart..]);
        Assert.Contains("if (entered) _readGate.Release();", reload[catchStart..]);
    }

    [Fact]
    public void DirectorReconnectKeepsTheDeferredFloorWhenTheSameGenerationIsTemporarilyBehind()
    {
        var code = DirectorSource();
        var method = code[code.IndexOf("private async Task TickOwnedDirectorAsync()", StringComparison.Ordinal)..
            code.IndexOf("private SqlWriteFeedCursor RequireCurrentOwnerCursor", StringComparison.Ordinal)];
        var full = method.IndexOf("if (live is not { IsPartial: false }) return;", StringComparison.Ordinal);
        var lag = method.IndexOf("if (!live.IsCompletedContinuationOf(recovery.Floor))", StringComparison.Ordinal);
        var reset = method.IndexOf("if (!recovery.Floor.IsCompletedContinuationOf(live)) _deferredOwnedRefresh = null;", StringComparison.Ordinal);
        var reload = method.IndexOf("await ReloadAsync(recovery: recovery);", StringComparison.Ordinal);
        Assert.True(full >= 0 && full < lag && lag < reset && reset < reload);
    }

    [Fact]
    public void DirectorFailedRecoveryCanRearmOnlyAfterItsActualIssuedFloorAndCompleteReturnedCursor()
    {
        var code = DirectorSource();
        var read = code.IndexOf("recoveryReadFloor = displayed;", StringComparison.Ordinal);
        var dispatch = code.IndexOf("var data = await Task.Run", StringComparison.Ordinal);
        var catchStart = code.IndexOf("catch (Exception ex)", dispatch, StringComparison.Ordinal);
        var newer = code.IndexOf("SqlServerDirector.RequireDeferredViewFloor(rejectedProjection, live)", catchStart, StringComparison.Ordinal);
        var exactRead = code.IndexOf("rejectedProjection.IsCompletedContinuationOf(recoveryReadFloor)", catchStart, StringComparison.Ordinal);
        var rearm = code.IndexOf("_deferredOwnedRefresh = new(mode, generation, floor);", catchStart, StringComparison.Ordinal);
        Assert.True(read >= 0 && read < dispatch && dispatch < catchStart && catchStart < newer && newer < exactRead && exactRead < rearm);
    }

    private static string DirectorSource()
    {
        const string file = "src/GmcSmeta.App/DirectorView.xaml.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, file))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, file));
    }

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
    public void DirectorExportProvesActualModeDayProjectionAndVisibleSort()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "DirectorView.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "DirectorView.xaml.cs"));
        var sql = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerDirector.cs"));
        Assert.Contains("basis!.NativeRows, basis.Day, ct", app);
        Assert.Contains("DirectorGrid.Items.SortDescriptions.SequenceEqual(sort)", app);
        Assert.Contains("validatedCursor.IsCompletedContinuationOf(live)", app);
        Assert.Contains("SqlKpExportProjection.VerifyAsync(connectionString, nonce, cursor, kinds,", sql);
        Assert.Contains("ReadRows(conn, mode, day, ct, tx)", sql);
        Assert.Contains("SameExportRows(mode, expected, fresh)", sql);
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
        Assert.Contains("!OwnsProspectiveProjection(data.Cursor)", code);
        Assert.Contains("if (OwnsCurrentProjection(candidate)) return true;", code);
        Assert.Contains("OwnsCurrentProjection(_ownedCursor)", code);
        Assert.Contains("OwnsCurrentProjection(_ownedCursor)", code);
        Assert.Contains("validatedCursor.IsCompletedContinuationOf(live)", code);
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
        Assert.Contains("mode, basis?.Cursor, basis?.EnabledKinds, basis!.NativeRows, basis.Day, ct", export);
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
        Assert.Contains("OwnsProspectiveProjection(data.Cursor)", bound);
        var clear = restore.IndexOf("DirectorGrid.CurrentCell = default;", StringComparison.Ordinal);
        var select = restore.IndexOf("DirectorGrid.SelectedItem = selectedRow;", StringComparison.Ordinal);
        Assert.True(clear > 0 && select > clear);
        Assert.Contains("cell.Column.Visibility != Visibility.Visible", restore[..clear]);
        Assert.Contains("!DirectorGrid.Columns.Contains(cell.Column)", restore[..clear]);
        Assert.Contains("ReferenceEquals(row, cell.Item)", restore[..clear]);
        Assert.Contains("generation != _loadGeneration", restore[clear..select]);
        Assert.Contains("if (!SameBoundProjection())", restore[clear..select]);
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
        Assert.Contains("OwnsProspectiveProjection(data.Cursor);", code[read..reuse]);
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
            SqlServerDirector.RequireOwnedExportCurrentAsync("invalid", "invalid", "contracts", null, null, [],
                DateTime.Today, CancellationToken.None));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SqlServerDirector.RequireOwnedExportCurrentAsync("invalid", "invalid", "contracts", null, null, [],
                DateTime.Today, cancellation.Token));
    }

    [Fact]
    public async Task DirectorExportRejectsPreviousDayAndWrongModeBeforeConnecting()
    {
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 7, 2, 9);
        IReadOnlySet<string> kinds = new HashSet<string>();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqlServerDirector.RequireOwnedExportCurrentAsync("invalid", "invalid", "contracts", cursor, kinds, [],
                DateTime.Today.AddDays(-1), CancellationToken.None));
        await Assert.ThrowsAsync<SqlWriteDependencyException>(() =>
            SqlServerDirector.RequireOwnedExportCurrentAsync("invalid", "invalid", "contracts", cursor, kinds,
                [DirectorProofRow(kp: true)], DateTime.Today, CancellationToken.None));
    }

    private static DirectorRow DirectorProofRow(bool kp) =>
        new DirectorRow(4, "Стройка", kp, 120m, 60m, 50m, 90m, 40m,
            80m, 40m, 50m, 88.8m, 2m, 15m, 10m, 5m, 43m, 2, 60m)
        { LegalScope = kp ? null : new(2, 3, 0) };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DirectorModeIgnoresUnrelatedCommitButRejectsNativeChangesAndStaleProof(bool kp)
    {
        var epoch = Guid.NewGuid();
        var initial = new SqlWriteFeedCursor(epoch, 10, 2, 9);
        var last = new SqlWriteFeedCursor(epoch, 11, 2, 9);
        var changed = new SqlWriteNotification(Guid.NewGuid(), Guid.NewGuid(), epoch, "", 11,
            [new(SqlWriteEntity.Contract, 77, "number")]);
        var page = new SqlWriteFeedPage(last, [changed]);
        IReadOnlySet<string> manifest = new HashSet<string>();
        var row = DirectorProofRow(kp);
        var mode = kp ? "kp" : "contracts";
        Assert.Same(last, SqlKpExportProjection.Confirm(initial, manifest, page, 10, manifest, () =>
            SqlServerDirector.SameExportRows(mode, [row], [DirectorProofRow(kp)])));
        Assert.False(last.IsCompletedContinuationOf(new SqlWriteFeedCursor(epoch, 12, 2, 9)));
        Assert.Throws<SqlWriteDependencyException>(() => SqlKpExportProjection.Confirm(initial, manifest, page, 11, manifest,
            () => throw new InvalidOperationException("Expired history must not reread.")));
        var changedRows = new[]
        {
            row with { MarginPct = 50.01m }, row with { Coverage = null }, row with { Late = 3 },
            row with { Progress = null }, row with { KpOnly = !kp }, row with { LegalScope = new(0, 0, 1) }
        };
        foreach (var fresh in changedRows)
            Assert.Throws<SqlWriteDependencyException>(() => SqlKpExportProjection.Confirm(initial, manifest, page, 10, manifest,
                () => SqlServerDirector.SameExportRows(mode, [row], [fresh])));
        Assert.False(SqlServerDirector.SameExportRows(mode, [row], []));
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
    [InlineData("Db/SqlServerDirector.cs", "SqlKpExportProjection.VerifyAsync(connectionString, nonce, cursor, kinds,")]
    [InlineData("Db/SqlServerDirector.cs", "fresh => SameExportRows(mode, expected, fresh), token")]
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
