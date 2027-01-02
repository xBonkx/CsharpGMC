using GmcSmeta.Core.Db;
using GmcSmeta.Core.Isolation;

namespace GmcSmeta.Core.Tests;

public sealed class OwnedWorkspaceStartupProbeSourceTests
{
    [Fact]
    public void OrdinaryRuntimeCaptionDoesNotAdvertiseAnIsolatedFixture()
    {
        var shell=Source("MainWindow.xaml.cs");
        Assert.Contains("Title = SqlRuntimeAdmission.Active",shell);
        Assert.Contains("SqlRuntimeAdmission.Active ? \"S-01 · \" : \"S-01 · изолированная база · \"",shell);
    }
    [Fact]
    public void ExplicitOwnedProbeCannotFallThroughToOrdinaryWpf()
    {
        var startup = Source("StartupEntryPoint.cs");
        var gate = startup.IndexOf("return OwnedWorkspaceStartupProbe.Run(args);", StringComparison.Ordinal);
        Assert.True(gate >= 0);
        Assert.True(gate < startup.IndexOf("IsolatedProfile.IsRetiredLaunch", StringComparison.Ordinal));
        Assert.True(startup.IndexOf("return RunApplication();", StringComparison.Ordinal) > gate);
        var probe = Source("OwnedWorkspaceStartupProbe.cs");
        var parse = probe.IndexOf("SqlWorkspaceStartupAdmission.TryParseOwnedProbe", StringComparison.Ordinal);
        var admission = probe.IndexOf("SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForProbeAsync(connectionString, nonce!, epoch, timeout.Token)", StringComparison.Ordinal);
        Assert.True(parse >= 0 && admission > parse);
        Assert.DoesNotContain("new MainWindow", probe);
        Assert.DoesNotContain("SqlServerDatabase.Open(", probe);
        // Malformed feed metadata is an expected admission rejection, not an
        // unhandled process error or a reason to print the underlying payload.
        var rejection = probe.IndexOf("catch (Exception ex) when (", admission, StringComparison.Ordinal);
        Assert.True(rejection > admission);
        Assert.Contains("or InvalidDataException or", probe[rejection..]);
        Assert.Contains("ex.GetType().Name", probe[rejection..]);
        Assert.Contains("return 1;", probe[rejection..]);
        Assert.DoesNotContain("ex.Message", probe[rejection..]);
        var app = Source("App.xaml.cs");
        var directGate = app.IndexOf("SqlWorkspaceStartupAdmission.IsOwnedLaunchRequested(e.Args)", StringComparison.Ordinal);
        Assert.True(directGate >= 0);
        Assert.True(directGate < app.IndexOf("IsolatedProfile.IsRetiredLaunch(e.Args)", StringComparison.Ordinal));
        Assert.True(directGate < app.IndexOf("InstallWindowBranding(owned", StringComparison.Ordinal));
        Assert.True(directGate < app.IndexOf("window = new MainWindow();", StringComparison.Ordinal));
        Assert.Contains("Shutdown(2);", app[directGate..app.IndexOf("IsolatedProfile.IsRetiredLaunch(e.Args)", StringComparison.Ordinal)]);
    }

    [Fact]
    public void OwnedInstallCannotEnterOfficeLifecycleWithoutASelector()
    {
        var entry = Source("StartupEntryPoint.cs");
        AssertOrdered(entry, "return OwnedWorkspaceStartupProbe.Run(args);",
            "IsolatedProfile.RequireNotOwnedShellInstallation(", "IsolatedProfile.RequireExplicitLaunch(", "return RunApplication();");
        var app = Source("App.xaml.cs");
        AssertOrdered(app, "IsolatedProfile.IsOwnedShellInstallation(", "Shutdown(2);",
            "UpdateRestartCoordinator.WaitForPreviousProcess", "OfficeTaskbarLaunch.TryRedirect()",
            "window = new MainWindow();", "UpdateRestartCoordinator.Attach(window)");
        // The ordinary updater does not carry an owned startup lease. Both
        // the initial scheduling gate and the final relaunch gate must refuse it.
        var shell = Source("MainWindow.UpdateRestart.cs");
        Assert.Contains("CanUseLegacyAutoRestart => ScopedShellNonce is null;", shell);
        Assert.Contains("CanUseLegacyAutoRestart && _ready", shell);
        var restart = Source("UpdateRestartCoordinator.cs");
        AssertOrdered(restart, "internal static void Attach(MainWindow window)",
            "if (!window.CanUseLegacyAutoRestart ||", "new UpdateRestartCoordinator(window",
            "!_window.CanRestartForUpdate", "_window.Close();",
            "if (_pending is null || !_window.CanUseLegacyAutoRestart) return;",
            "Start(target.Exe, autoRestart: true)", "Start(_currentExe, autoRestart: false)");
    }

    [Fact]
    public void OwnedInstallGuardChecksBothExecutableAndAssemblyBaseWithoutTouchingOtherInstalls()
    {
        var local = Path.Combine(Path.GetTempPath(), "local-data");
        var testRoot = Path.Combine(local, "GMC-Smeta-Demo", "CSharp");
        var owned = Path.Combine(testRoot, "owned-s01", "apps", "candidate");
        var office = Path.Combine(local, "GMC-Smeta-Office", "apps", "release");
        var ordinaryDemo = Path.Combine(testRoot, "apps", "demo");
        Assert.Throws<InvalidOperationException>(() =>
            IsolatedProfile.RequireNotOwnedShellInstallation(local, Path.Combine(owned, "app.exe"), office));
        Assert.Throws<InvalidOperationException>(() =>
            IsolatedProfile.RequireNotOwnedShellInstallation(local, Path.Combine(office, "dotnet.exe"), owned));
        IsolatedProfile.RequireNotOwnedShellInstallation(local, Path.Combine(office, "app.exe"), office);
        IsolatedProfile.RequireNotOwnedShellInstallation(local, Path.Combine(ordinaryDemo, "app.exe"), ordinaryDemo);
        IsolatedProfile.RequireNotOwnedShellInstallation(local, null, Path.Combine(testRoot, "owned-s01-other"));
    }

    [Fact]
    public void StartupAndRefreshUseTheSameProjectionWithEpochBoundSnapshot()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var relative = Path.Combine("src", "GmcSmeta.Core", "Domain", "Workspace.cs");
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var workspace = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var projection = workspace.IndexOf("internal static (List<ObjectRow> Objects, List<DocRow> Documents) ReadOwnedNavigationProjection", StringComparison.Ordinal);
        Assert.True(projection >= 0);
        var refresh = workspace.IndexOf("ReadOwnedNavigationAsync(", projection, StringComparison.Ordinal);
        var startup = workspace.IndexOf("ReadOwnedStartupNavigationAsync(", refresh, StringComparison.Ordinal);
        var end = workspace.IndexOf("internal sealed record ScopedObjectNavigation", startup, StringComparison.Ordinal);
        Assert.True(refresh > projection && startup > refresh && end > startup);
        Assert.Contains("Totals.ReadSqlBatch(conn, null, out _, rehearsalSchema: 32, token: token, transaction: tx)", workspace[projection..refresh]);
        Assert.Contains("ReadNavigationMetadata(conn, null, totals, token, tx)", workspace[projection..refresh]);
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, ct, displayed)", workspace[refresh..startup]);
        Assert.Contains("ReadOwnedNavigationProjection(conn, tx, ct)", workspace[refresh..startup]);
        Assert.Contains("ArgumentNullException.ThrowIfNull(displayed);", workspace[refresh..startup]);
        Assert.Contains("return (navigation.Objects, navigation.Documents, cursor);", workspace[refresh..startup]);
        Assert.Contains("SqlWorkspaceStartupAdmission.ReadOwnedSchema32Async(connection, nonce, expectedEpoch", workspace[startup..end]);
        Assert.Contains("ReadOwnedNavigationProjection(conn, tx, ct)", workspace[startup..end]);
        Assert.Contains("return (navigation.Objects, navigation.Documents, cursor);", workspace[startup..end]);
        Assert.DoesNotContain("SqlServerDatabase.Revision", workspace[projection..end]);
        var admission = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlWorkspaceStartupAdmission.cs"));
        var epoch = admission.IndexOf("RequireEpoch(expectedEpoch, cursor.ProtocolEpoch);", StringComparison.Ordinal);
        var read = admission.IndexOf("return read(conn, tx, cursor, cancellation);", StringComparison.Ordinal);
        Assert.True(epoch >= 0 && read > epoch);
    }

    [Fact]
    public void ProbeWaitsForOwnedSnapshotTransportCleanupBeforeReportingSuccess()
    {
        var probe = Source("OwnedWorkspaceStartupProbe.cs");
        AssertOrdered(probe, "IsolatedProfile.IsOwnedShellInstallation(", "ReadForShellAsync(",
            ".GetAwaiter().GetResult();", "else", "ReadForProbeAsync(", ".GetAwaiter().GetResult();",
            "PASS owned_schema32_startup_admission");
        var snapshot = Source("SqlPositionFeedBootstrap.cs", "GmcSmeta.Core", "Db");
        var worker = snapshot.IndexOf("internal static T RunOwnedSchema32OnWorker<T>", StringComparison.Ordinal);
        var end = snapshot.IndexOf("internal sealed record OwnedProjectionCheckpoint", worker, StringComparison.Ordinal);
        Assert.True(worker >= 0 && end > worker);
        AssertOrdered(snapshot[worker..end], "token.ThrowIfCancellationRequested();",
            "using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(connectionString, nonce);",
            "token.ThrowIfCancellationRequested();",
            "using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);",
            "SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce, token);",
            "var result = read(conn, tx, token);", "token.ThrowIfCancellationRequested();",
            "tx.Commit();", "token.ThrowIfCancellationRequested();", "return result;");
    }

    [Fact]
    public void ShellAdmissionCannotReadBeforeIsolatedInstallationOrLoseInitialCursor()
    {
        var admission = Source("SqlWorkspaceStartupAdmission.cs", "GmcSmeta.Core", "Db");
        AssertOrdered(admission, "ReadForShellAsync(", "RequireOwnedShellInstallation(",
            "await ReadNavigationAsync(connectionString, nonce, expectedEpoch, token)",
            "token.ThrowIfCancellationRequested();", "return new OwnedStartupLease(connectionString, nonce, navigation.Cursor");
        AssertOrdered(admission, "ReadNavigationAsync(string connectionString, string nonce, Guid expectedEpoch",
            "Workspace.ReadOwnedStartupNavigationAsync(connectionString, nonce, expectedEpoch, token)",
            "token.ThrowIfCancellationRequested();", "RequireEpoch(expectedEpoch, navigation.Cursor.ProtocolEpoch);",
            "navigation.Cursor.IsPartial", "return navigation;");
        Assert.DoesNotContain("AppConfig", admission);
        Assert.DoesNotContain("Environment.GetEnvironmentVariable", admission);
    }

    [Fact]
    public void IsolatedInstallRejectsMissingMixedAndCrossVersionExecutable()
    {
        var local = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "s01-rejected"));
        var owned = Path.Combine(local, "GMC-Smeta-Demo", "CSharp", "owned-s01", "apps");
        var office = Path.Combine(local, "office", "app.exe");
        var install = Path.Combine(owned, "candidate");
        var missing = Path.Combine(install, "app.exe");
        Assert.Throws<InvalidOperationException>(() =>
            IsolatedProfile.RequireOwnedShellInstallation(local, office, install));
        Assert.Throws<InvalidOperationException>(() =>
            IsolatedProfile.RequireOwnedShellInstallation(local, missing, Path.Combine(local, "office")));
        Assert.Throws<InvalidOperationException>(() =>
            IsolatedProfile.RequireOwnedShellInstallation(local, missing, Path.Combine(owned, "other")));
        Assert.Throws<InvalidOperationException>(() =>
            IsolatedProfile.RequireOwnedShellInstallation(local, missing, install));
    }

    [Fact]
    public void IsolatedInstallAdmitsItsOwnExecutable()
    {
        var local = Directory.CreateTempSubdirectory("gmc-s01-");
        try
        {
            var install = local.CreateSubdirectory(Path.Combine("GMC-Smeta-Demo", "CSharp", "owned-s01", "apps", "candidate"));
            var exe = Path.Combine(install.FullName, "app.exe");
            File.WriteAllBytes(exe, []);
            Assert.Equal(install.FullName, IsolatedProfile.RequireOwnedShellInstallation(local.FullName, exe, install.FullName));
        }
        finally { local.Delete(recursive: true); }
    }

    [Fact]
    public async Task CancelledShellStartupRejectsBeforeProfileAndTransport()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForShellAsync(
                "not a connection string", "", Guid.Empty, new CancellationToken(canceled: true)));
    }

    [Fact]
    public void ExplicitLaunchRetainsSameAdmittedTransportAndNeverUsesProbeAsLease()
    {
        var admission = Source("SqlWorkspaceStartupAdmission.cs", "GmcSmeta.Core", "Db");
        AssertOrdered(admission, "ReadForLaunchAsync(", "RequireOwnedShellInstallation(",
            "RequireTarget(connectionString, SqlWorkspaceStartupProtocol.OwnedSchema32",
            "OpenOwnedFixtureTransport(connectionString, nonce)", "BeginTransaction(IsolationLevel.Snapshot)",
            "RequireOwnedFixture(conn, tx, nonce, token)", "CaptureSchema32ReadCursor(conn, tx, token)",
            "RequireEpoch(expectedEpoch, cursor.ProtocolEpoch);", "if (cursor.IsPartial)",
            "Workspace.ReadOwnedNavigationProjection(conn, tx, token)", "token.ThrowIfCancellationRequested();",
            "tx.Commit();", "token.ThrowIfCancellationRequested();",
            "return new OwnedStartupLease(connectionString, nonce, cursor",
            "installDirectory, conn);", "catch { conn.Dispose(); throw; }");
        Assert.Contains("Interlocked.Exchange(ref _connection, null)", admission);
        Assert.Contains("public void Dispose() => Interlocked.Exchange(ref _connection, null)?.Dispose();", admission);
        var entry = Source("StartupEntryPoint.cs");
        AssertOrdered(entry, "TryParseOwnedLaunch(args", "return RunOwnedApplication(nonce!, epoch);",
            "return OwnedWorkspaceStartupProbe.Run(args);");
        AssertOrdered(entry, "private static int RunOwnedApplication(", "using var lease",
            ".ReadForLaunchAsync(", "IsolatedProfile.ConfigureOwnedProcess(lease);", "return RunApplication(lease);");
    }

    [Fact]
    public void OwnedShellPublishesPinnedNonceAndCursorBeforeNavigationWithoutLegacyRetry()
    {
        var app = Source("App.xaml.cs");
        Assert.Contains("!IsolatedProfile.OwnedShellActive || !lease.HasRetainedTransport", app);
        AssertOrdered(app, "if ((_officeLaunchArgs is null) != (_officeInvocationArgs is null)",
            "!OfficeRuntimeLaunchProfile.IsOfficeTransitionArguments(e.Args)", "!e.Args.SequenceEqual(_officeInvocationArgs, StringComparer.Ordinal)",
            "!IsolatedProfile.OwnedShellActive || !lease.HasRetainedTransport", "SqlRuntimeAdmission.TryParseCurrent(_officeLaunchArgs ?? e.Args", "nonce != lease.Nonce");
        Assert.Contains("nonce != lease.Nonce || epoch != lease.Cursor.ProtocolEpoch || lease.Cursor.IsPartial", app);
        Assert.Contains("if (owned) window = new MainWindow(_ownedStartupLease!);", app);
        Assert.Contains("if (!owned && !UpdateRestartCoordinator.WaitForPreviousProcess", app);
        Assert.Contains("if (!owned) OfficeTaskbarLaunch.Attach(window);", app);
        Assert.Contains("if (!owned) UpdateRestartCoordinator.Attach(window);", app);
        Assert.Contains("InitializeWorkspaceAsync(offerRetry: !owned)", app);
        var shell = Source("MainWindow.xaml.cs");
        AssertOrdered(shell, "internal MainWindow(SqlWorkspaceStartupAdmission.OwnedStartupLease lease)",
            "_sqlConnectionString = lease.ConnectionString;", "_ownedShellNonce = lease.Nonce;",
            "_ownedShellCursor = lease.Cursor;", "_ownedStartupLease = lease;", "InitializeStartupShell();");
        AssertOrdered(shell, "if (_ownedShellNonce is not null || IsolatedProfile.OwnedShellActive)",
            "throw new InvalidOperationException", "SqlServerDatabase.OpenAsync(cs, token)");
        AssertOrdered(shell, "_serverConn = loaded.Connection;", "if (_ownedShellNonce is not null)",
            "Undo = null!;", "else", "Undo = new UndoManager(");
        Assert.Contains("if (!offerRetry || _ownedShellNonce is not null) return false;", shell);
        var read = Source("MainWindow.StartupRead.cs");
        AssertOrdered(read, "ReadInitialWorkspaceAsync(", "if (_ownedShellNonce is not null)",
            "var lease = _ownedStartupLease", "lease.TakeConnection();", "_ownedStartupLease = null;",
            "return new StartupData(connection, objects, documents);", "ReadStartupData(token)");
        AssertContainsRetirement(read);
    }

    private static void AssertContainsRetirement(string source) =>
        AssertOrdered(source, "private void RetireEarlyStartupRead()", "_ownedStartupLease?.Dispose();",
            "_ownedStartupLease = null;");

    [Fact]
    public void OwnedProcessReusesIsolatedProfileAndRefusesLegacySqlOpener()
    {
        var demo = Source("IsolatedProfile.cs", "GmcSmeta.Core", "Isolation");
        AssertOrdered(demo, "ConfigureOwnedProcess(", "!lease.HasRetainedTransport",
            "RequireOwnedShellInstallation(", "RequireTarget(lease.ConnectionString",
            "owned-s01-profiles", "_ = ProtectedExportRoots;",
            "_ownedProfileRoot = RequireUnredirectedProfilePath(", "ConfigureIsolatedProfile(lease.ConnectionString);");
        Assert.Contains("ProfileRoot => _ownedProfileRoot ?? throw new InvalidOperationException", demo);
        Assert.Contains("Active => _ownedProfileRoot is not null;", demo);
        Assert.Contains("OwnedShellActive => _ownedProfileRoot is not null || SqlRuntimeAdmission.Active", demo);
        Assert.Contains("_ownedBinding = new OwnedSessionBinding(lease.ConnectionString, lease.Nonce, lease.Cursor);", demo);
        Assert.Contains("RequireOwnedProcessTarget(builder);", demo);
        Assert.Contains("!expected.EquivalentTo(ComparableTarget(candidate))", demo);
        var database = Source("SqlServerDatabase.cs", "GmcSmeta.Core", "Db");
        AssertOrdered(database, "private static void RequireLegacySession(",
            "if (GmcSmeta.Core.Isolation.IsolatedProfile.OwnedShellActive)",
            "throw new InvalidOperationException", "private static SqlConnectionStringBuilder BuildGuardedConnectionString(",
            "RequireLegacySession();", "var builder = new SqlConnectionStringBuilder");
    }

    [Fact]
    public void ReconnectUsesLaunchBindingAndLegacyRevisionsRejectBeforeSql()
    {
        var admission = Source("SqlWriteClientAdmission.cs", "GmcSmeta.Core", "Db");
        AssertOrdered(admission, "private static void RequireScopedPilot(SqlConnectionStringBuilder builder)",
            "IsolatedProfile.RequireOwnedProcessTarget(builder);");
        AssertOrdered(admission, "internal static void RequireScopedPilot(SqlConnection connection)",
            "RequireScopedPilot(builder);", "IsolatedProfile.OwnedShellActive && (builder.Pooling || builder.ConnectRetryCount != 0",
            "builder.Enlist || builder.MultipleActiveResultSets", "connection.State != ConnectionState.Open");
        AssertOrdered(admission, "internal static void RequireOwnedFixtureTarget(", "IsolatedProfile.RequireOwnedProcessNonce(nonce);",
            "RequireScopedPilot(builder);");
        foreach (var method in new[] { "public static void RequireLegacyWriteAdmission(",
            "internal static string? LockLegacyRevision(", "internal static string ReadLegacyRevision(",
            "internal static async Task<string> ReadLegacyRevisionAsync(", "public static void RequireLegacyWorkspace(" })
            AssertOrdered(admission, method, "RequireLegacyProcess();", "using var command");
        var database = Source("SqlServerDatabase.cs", "GmcSmeta.Core", "Db");
        AssertOrdered(database, "public static string Revision(DbConnection conn)", "RequireLegacyProcess();", "conn.CreateCommand()");
        AssertOrdered(database, "public static async Task<string> RevisionAsync(", "RequireLegacyProcess();", "conn.CreateCommand()");
        var startup = Source("SqlWorkspaceStartupAdmission.cs", "GmcSmeta.Core", "Db");
        AssertOrdered(startup, "case SqlWorkspaceStartupProtocol.Legacy when", "RequireLegacyProcess();",
            "case SqlWorkspaceStartupProtocol.OwnedSchema32 when", "RequireOwnedFixtureTarget(connectionString, ownedNonce);",
            "IsolatedProfile.RequireOwnedProcessEpoch(epoch);");
    }

    [Fact]
    public void ReconnectGenerationGuardDoesNotDiscardPreviouslyConfirmedTerminalReceipts()
    {
        var admission = Source("SqlWriteClientAdmission.cs", "GmcSmeta.Core", "Db");
        AssertOrdered(admission, "internal static void RequireOwnedFixture(", "RequireOwnedFixtureTarget(conn.ConnectionString, nonce);",
            "tx.IsolationLevel == IsolationLevel.Snapshot", "SqlWriteProtocolAdmission.BindOwnedLaunchGeneration(identity)",
            "identity.ExecuteScalar()");
        var protocol = Source("SqlWriteProtocolAdmission.cs", "GmcSmeta.Core", "Db");
        AssertOrdered(protocol, "internal static void AppendRequireEpoch(", "IsolatedProfile.RequireOwnedProcessEpoch(epoch);",
            "BindOwnedLaunchGeneration(command)", "command.Parameters.Add(\"@epoch\"");
        AssertOrdered(protocol, "internal static void AppendEnter(", "if (schema32FixtureNonce is null) SqlWriteClientAdmission.RequireLegacyProcess();",
            "else IsolatedProfile.RequireOwnedProcessNonce(schema32FixtureNonce);", "AppendRequireEpoch(command, intent);");
        var preparation = Source("SqlWritePreparation.cs", "GmcSmeta.Core", "Db");
        AssertOrdered(preparation, "SqlWriteReceiptStore.AppendLookup(command, intent, kpCopy);",
            "command.CommandText += \"IF @@ROWCOUNT=0 BEGIN \"", "SqlWriteProtocolAdmission.AppendEnter(command, intent",
            "SqlWriteProtocolAdmission.AppendRequireEpoch(command, intent);", "command.CommandText += \" END; \"");
        var feed = Source("SqlWriteNotificationFeed.cs", "GmcSmeta.Core", "Db");
        AssertOrdered(feed, "private static SqlWriteFeedPage ReadCore(", "if (!IsolatedProfile.OwnedProcessCursorAllowed(cursor))",
            "reason: \"StartupGenerationChanged\"", "var metadata = ReadMetadata(");
        AssertOrdered(feed, "private static Metadata ReadMetadata(", "reader.NextResult()", "IsolatedProfile.OwnedShellActive",
            "IsolatedProfile.OwnedProcessCursorAllowed(", "return metadata with { Ready = false };", "return metadata;");
    }

    [Fact]
    public void CancelledExplicitLaunchRejectsBeforeOpeningTransport()
    {
        Assert.Throws<OperationCanceledException>(() =>
        {
            _ = SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForLaunchAsync(
                "not a connection string", "", Guid.Empty, new CancellationToken(canceled: true));
        });
    }

    private static void AssertOrdered(string source, params string[] tokens)
    {
        var offset = 0;
        foreach (var token in tokens)
        {
            var next = source.IndexOf(token, offset, StringComparison.Ordinal);
            Assert.True(next >= 0, $"Expected after offset {offset}: {token}");
            offset = next + token.Length;
        }
    }

    private static string Source(string name, params string[] projectPath)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        string RelativePath(string directory) => Path.Combine([directory, "src", .. (projectPath.Length == 0 ? ["GmcSmeta.App"] : projectPath), name]);
        while (root is not null && !File.Exists(RelativePath(root.FullName)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(RelativePath(root!.FullName));
    }
}
