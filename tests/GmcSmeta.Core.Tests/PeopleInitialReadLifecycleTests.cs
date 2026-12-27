using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class PeopleInitialReadLifecycleTests
{
    [Fact]
    public void InitialReadRunsOnWorkerAndPublishesOnlyWhileWindowIsOpen()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "PeopleWindow.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "PeopleWindow.xaml.cs"));
        var ctor = source[source.IndexOf("public PeopleView(", StringComparison.Ordinal)..source.IndexOf("private async Task InitializeAsync", StringComparison.Ordinal)];
        Assert.DoesNotContain("new SqlServerPeopleAccess(", ctor);
        Assert.DoesNotContain("Reload();", ctor);
        Assert.Contains("content.IsEnabled = false;", ctor);
        Assert.Contains("await InitializeAsync(connectionString, content)", ctor);
        Assert.Contains("_initialCancellation?.Cancel();", ctor);
        Assert.Contains("var snapshot = await Task.Run", source);
        Assert.Contains("var db = new SqlServerPeopleAccess(connectionString, token);", source);
        Assert.Contains("db.ReadInitialSnapshot(_objectId, showInactive, token)", source);
        Assert.Contains("if (_closed || token.IsCancellationRequested) return;", source);
        var worker = source.IndexOf("var snapshot = await Task.Run", StringComparison.Ordinal);
        var closed = source.IndexOf("if (_closed || token.IsCancellationRequested) return;", worker, StringComparison.Ordinal);
        var admission = source.IndexOf("if (!LegacyAdmissionCurrent)", closed, StringComparison.Ordinal);
        var publish = source.IndexOf("_db = snapshot.Db;", closed, StringComparison.Ordinal);
        Assert.True(worker >= 0 && closed > worker && admission > closed && publish > admission);
        Assert.Contains("ApplyHistory(snapshot.History);", source);
        Assert.Contains("ApplyDirectory(snapshot.Directory.People, snapshot.Directory.Cars, snapshot.Directory.Revision, null, null);", source);
        Assert.Contains("content.IsEnabled = true;", source);
        Assert.Contains("if (_closed || _loading || _operationBusy || !LegacyAdmissionCurrent) return;", source);
        Assert.Contains("finally { _loading = wasLoading; }", source);
    }
    [Theory]
    [InlineData("r1", "r1", true)]
    [InlineData("r1", "r2", false)]
    [InlineData("r1", "R1", false)]
    [InlineData("", "", false)]
    [InlineData(" ", " ", false)]
    [InlineData("r1", "", false)]
    public void ReadRevisionRequiresNonEmptyExactMatch(string before, string after, bool expected) =>
        Assert.Equal(expected, SqlServerPeopleAccess.IsSameReadRevision(before, after));

    [Fact]
    public void InitialSnapshotReadsAllPartsOnSameConnectionWithinRevisionFence()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerPeopleAccess.Snapshot.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerPeopleAccess.Snapshot.cs"));
        var snapshot = source[source.IndexOf("ReadInitialSnapshot(", StringComparison.Ordinal)..];
        Assert.Equal(1, snapshot.Split("using var conn = Open(token)").Length - 1);
        Assert.Contains("attempt < 3", snapshot);
        var before = snapshot.IndexOf("var before = ReadAccessRevision(conn, token)", StringComparison.Ordinal);
        var site = snapshot.IndexOf("ReadSite(conn, id, token)", StringComparison.Ordinal);
        var companies = snapshot.IndexOf("ReadCompanies(conn, token)", StringComparison.Ordinal);
        var history = snapshot.IndexOf("ReadHistory(conn, historyId, \"list\", token)", StringComparison.Ordinal);
        var directory = snapshot.IndexOf("ReadDirectory(conn, showInactive, token)", StringComparison.Ordinal);
        var after = snapshot.IndexOf("var after = ReadAccessRevision(conn, token)", StringComparison.Ordinal);
        var fence = snapshot.IndexOf("if (IsSameReadRevision(before, after))", StringComparison.Ordinal);
        Assert.True(before >= 0 && before < site && site < companies && companies < history &&
            history < directory && directory < after && after < fence);
        Assert.Contains("throw new DBConcurrencyException", snapshot);
        var directoryRead = source[source.IndexOf(" ReadDirectory(", StringComparison.Ordinal)..
            source.IndexOf("ReadInitialSnapshot(", StringComparison.Ordinal)];
        Assert.Equal(1, directoryRead.Split("using (var cmd = Command(conn, tx,").Length - 1);
        Assert.Contains("FROM dbo.people", source);
        Assert.Contains("PersonRows +", directoryRead);
        Assert.Contains("FROM dbo.cars", source);
        Assert.Contains("CarRows +", directoryRead);
        Assert.Contains("active + \"ORDER BY sort_order,id;\"", directoryRead);
        Assert.Contains("var hasCars = reader.NextResult();", directoryRead);
        Assert.Contains("if (!hasCars) throw", directoryRead);
        Assert.Contains("if (reader.NextResult())", directoryRead);
        Assert.Contains("PeopleRules.SortPeople(people)", directoryRead);
    }

    [Fact]
    public void AccessHistorySqlQuotesReservedFileIdentifier()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerPeopleAccess.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerPeopleAccess.cs"));
        Assert.Contains("a.created_at,a.[file],a.[user],a.[data]", source);
        Assert.DoesNotContain("a.file", source);
        Assert.Contains("INSERT dbo.access_lists(object_id,kind,created_at,[user],[file],[data])", source);
    }

    [Fact]
    public void CancelledServiceConstructionDoesNotConnect()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => new SqlServerPeopleAccess(
            "Server=invalid;Database=GmcSmetaPilot_People;Integrated Security=true", cancellation.Token));
    }

    [Fact]
    public void CancellationDoesNotBypassPilotGuard()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<InvalidOperationException>(() => new SqlServerPeopleAccess(
            "Server=invalid;Database=GmcSmeta;Integrated Security=true", cancellation.Token));
    }

    [Fact]
    public void DirectorySearchUsesAuthoritativeSnapshotAndRejectsMissingRevision()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "PeopleWindow.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "PeopleWindow.xaml.cs"));
        var apply = source[source.IndexOf("private bool ApplyDirectory", StringComparison.Ordinal)..source.IndexOf("private void UpdateCounts", StringComparison.Ordinal)];
        Assert.Contains("string.IsNullOrWhiteSpace(revision)", apply);
        Assert.Contains("_peopleSearch = _people.ToDictionary", apply);
        Assert.Contains("_carSearch = _cars.ToDictionary", apply);
        var filter = apply[apply.IndexOf("private void ApplyFilter", StringComparison.Ordinal)..];
        Assert.Contains("_peopleSearch.TryGetValue(p.Id", filter);
        Assert.Contains("_carSearch.TryGetValue(c.Id", filter);
        Assert.DoesNotContain("p.Fio +", filter);
        Assert.DoesNotContain("c.Model +", filter);
        Assert.Contains("StringComparison.CurrentCultureIgnoreCase", filter);
    }

    [Fact]
    public void DirectoryShownCounterUsesCurrentFilteredGridWithoutChangingAccessTotals()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "PeopleWindow.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "PeopleWindow.xaml.cs"));
        var filter = source[source.IndexOf("private void ApplyFilter", StringComparison.Ordinal)..
            source.IndexOf("private void UpdateCounts", StringComparison.Ordinal)];
        var counts = source[source.IndexOf("private void UpdateCounts", StringComparison.Ordinal)..
            source.IndexOf("private void Search_Changed", StringComparison.Ordinal)];
        var apply = filter.IndexOf("view.Filter =", StringComparison.Ordinal);
        var current = filter.LastIndexOf("if (publicationCurrent?.Invoke() == false) return;", StringComparison.Ordinal);
        Assert.True(apply >= 0 && current > apply && filter.IndexOf("UpdateCounts();", StringComparison.Ordinal) > current);
        Assert.Contains("if (_loading) return;", counts);
        Assert.Contains("var selectedPeople = IsAccess ? _people.Count(x => x.Selected) : 0;", counts);
        Assert.Contains("var selectedCars = IsAccess ? _cars.Count(x => x.Selected) : 0;", counts);
        Assert.Contains("$\"\u0440\u0430\u0431\u043e\u0442\u0430\u044e\u0442 {_people.Count(x => x.Active)}, \u043f\u043e\u043a\u0430\u0437\u0430\u043d\u043e {PeopleGrid.Items.Count}\"", counts);
        Assert.Contains("$\"\u0432 \u0441\u043f\u0438\u0441\u043a\u0435 {selectedPeople} \u0438\u0437 {_people.Count}\"", counts);
        Assert.Contains("$\"\u0432 \u0441\u043f\u0438\u0441\u043a\u0435 {selectedCars} \u0438\u0437 {_cars.Count}\"", counts);
        Assert.Contains("$\"{_cars.Count} \u0430\u0432\u0442\u043e\"", counts);
    }

    [Fact]
    public void ReadOnlyRefreshPreservesSelectionAndGuardsWritesUntilReadback()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "PeopleWindow.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "PeopleWindow.xaml.cs"));
        var reload = source[source.IndexOf("private async Task ReloadReadOnlyAsync", StringComparison.Ordinal)..
            source.IndexOf("private bool ApplyDirectory", StringComparison.Ordinal)];
        Assert.Contains("RememberChecks();", reload);
        Assert.Contains("_revision = \"\";", reload);
        Assert.Contains("content.IsEnabled = false;", reload);
        Assert.Contains("await Task.Run(() => _db.Load(showInactive, token), token)", reload);
        Assert.Contains("if (_closed || token.IsCancellationRequested) return;", reload);
        Assert.Contains("if (history is not null) RestoreHistory(history);", reload);
        Assert.True(reload.IndexOf("RestoreHistory(history)", StringComparison.Ordinal) <
            reload.IndexOf("ApplyDirectory(data.People", StringComparison.Ordinal));
        Assert.Contains("ApplyDirectory(data.People, data.Cars, data.Revision, selectedP, selectedC);", reload);
        Assert.Contains("if (!_closed) content.IsEnabled = true;", reload);
        Assert.Contains("_reloadCancellation?.Cancel();", source);
        Assert.Contains("await ReloadReadOnlyAsync();", source);
        Assert.Contains("await ReloadReadOnlyAsync(option.History);", source);
        Assert.Contains("if (string.IsNullOrWhiteSpace(_revision))", source);
        Assert.Contains("private async Task ReloadMutationAsync", source);
    }

    [Fact]
    public void OwnedDirectoryReadsKeepLiveFloorAndVisitThroughOrdinaryPublication()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "PeopleWindow.Scoped.cs"))) root = root.Parent;
        Assert.NotNull(root);
        var scoped = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "PeopleWindow.Scoped.cs")).ReplaceLineEndings("\n");
        Assert.Contains("SqlFeedSnapshot.RequireRecoveryBasis(_displayedScopedCursor, _scopedObservedCursor)", scoped);
        Assert.Contains("SqlFeedSnapshot.RequireRecoveryBasis(retained, live)", scoped);
        Assert.Contains("visit != _scopedDirectoryVisit", scoped);
        Assert.Contains("!IsLoaded || !base.IsVisible || !ScopedAdmissionCurrent", scoped);
        Assert.Contains("cursor.IsCompletedContinuationOf(ScopedDirectoryReadFloor())", scoped);
        foreach (var (begin, end, image) in new[]
        {
            ("private async Task InitializeScopedAsync", "private void ApplyScopedMode", "snapshot"),
            ("private async Task ReloadScopedDirectoryAsync", "private Task ChangeCarActiveScopedAsync", "fresh")
        })
        {
            var read = scoped[scoped.IndexOf(begin, StringComparison.Ordinal)..scoped.IndexOf(end, StringComparison.Ordinal)];
            var floor = read.IndexOf("var floor = ScopedDirectoryReadFloor();", StringComparison.Ordinal);
            var query = read.IndexOf("await SqlCarActiveCommand.CaptureOwnedSchema32Async(", StringComparison.Ordinal);
            var bind = read.IndexOf("if (!ApplyDirectory(", StringComparison.Ordinal);
            var ready = read.IndexOf("_scopedBasis = " + image + ";", StringComparison.Ordinal);
            Assert.True(floor >= 0 && query > floor && bind > query && ready > bind);
            Assert.Contains("showInactive, floor, token)", read);
            Assert.Contains("() => ScopedDirectoryReadCurrent(visit, token, " + image + ".Cursor)", read);
            Assert.Contains("if (!ScopedDirectoryReadCurrent(visit, token, " + image + ".Cursor)) return;", read);
            Assert.Contains("visit != _scopedDirectoryVisit && IsLoaded && base.IsVisible", read);
        }
        var owner = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "PeopleWindow.xaml.cs"));
        Assert.Contains("await ScopedDirectoryVisibilityChangedAsync(content)", owner);
    }

    [Fact]
    public void DirectoryRebindChecksOwnershipAfterEverySynchronousGridCallback()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "PeopleWindow.xaml.cs"))) root = root.Parent;
        Assert.NotNull(root);
        var owner = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "PeopleWindow.xaml.cs")).ReplaceLineEndings("\n");
        var start = owner.IndexOf("private bool ApplyDirectory(", StringComparison.Ordinal);
        Assert.True(start >= 0, "Directory binder must return whether its guarded publication completed.");
        var bind = owner[start..owner.IndexOf("private void ApplyFilter(", start, StringComparison.Ordinal)];
        Assert.Contains("Func<bool>? publicationCurrent = null", bind);
        foreach (var call in new[] { "PeopleGrid.ItemsSource = _people;", "CarsGrid.ItemsSource = _cars;",
            "PeopleGrid.SelectedItem = _people.FirstOrDefault(x => x.Id == selectedP);",
            "CarsGrid.SelectedItem = _cars.FirstOrDefault(x => x.Id == selectedC);" })
        {
            var after = bind[(bind.IndexOf(call, StringComparison.Ordinal) + call.Length)..].TrimStart();
            Assert.StartsWith("if (publicationCurrent?.Invoke() == false) return false;", after);
        }
        Assert.Contains("ApplyFilter(publicationCurrent);", bind);
        Assert.Contains("return publicationCurrent?.Invoke() != false;", bind);
    }

}
