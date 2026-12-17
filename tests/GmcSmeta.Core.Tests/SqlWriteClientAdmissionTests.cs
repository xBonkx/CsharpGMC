using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Demo;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlWriteClientAdmissionTests
{
    [Fact]
    public void OrdinaryWorkspaceOnlyAcceptsExactAbsentProtocolEvidence()
    {
        SqlWriteClientAdmission.RequireLegacyFootprint(0);
        foreach (var value in new object?[] { null, DBNull.Value, 1, -1, 0L, "0" })
            Assert.Throws<InvalidOperationException>(() => SqlWriteClientAdmission.RequireLegacyFootprint(value));
        foreach (var name in new[] { "gmc_write_protocol", "gmc_write_adapters",
            "gmc_write_guard_manifest", "gmc_write_operations", "gmc[_]v2[_]guard[_]%" })
            Assert.Contains(name, SqlWriteClientAdmission.ProtocolFootprintSql);
        Assert.Contains(SqlWriteProtocolAdmission.MetadataVisiblePredicate, SqlWriteClientAdmission.ProtocolFootprintSql);
        Assert.Contains("THEN 0 ELSE -1 END", SqlWriteClientAdmission.ProtocolFootprintSql);
        Assert.Contains("sys.database_permissions denied JOIN sys.user_token tok", SqlWriteProtocolAdmission.MetadataVisiblePredicate);
        Assert.Contains("denied.state=N'D'", SqlWriteProtocolAdmission.MetadataVisiblePredicate);
        Assert.Contains("denied.permission_name IN (N'VIEW DEFINITION',N'CONTROL')", SqlWriteProtocolAdmission.MetadataVisiblePredicate);
        Assert.Contains("VIEW DEFINITION", Assert.Throws<InvalidOperationException>(() =>
            SqlWriteClientAdmission.RequireLegacyFootprint(-1)).Message);
        Assert.Contains("неполную установку", Assert.Throws<InvalidOperationException>(() =>
            SqlWriteClientAdmission.RequireLegacyFootprint(1)).Message);
    }

    [Fact]
    public void PublicRevisionReadersCannotBypassLegacyAdmission()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var relative = Path.Combine("src", "GmcSmeta.Core", "Db", "SqlServerDatabase.cs");
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var sync = source.IndexOf("public static string Revision(DbConnection conn)", StringComparison.Ordinal);
        Assert.True(sync >= 0);
        var asyncRead = source.IndexOf("public static async Task<string> RevisionAsync(", sync, StringComparison.Ordinal);
        Assert.True(asyncRead > sync);
        var end = source.IndexOf("public static async Task<SqlConnection> OpenAsync(", asyncRead, StringComparison.Ordinal);
        Assert.True(end > asyncRead);
        var synchronous = source[sync..asyncRead];
        var asynchronous = source[asyncRead..end];
        foreach (var reader in new[] { synchronous, asynchronous })
        {
            Assert.Contains("cmd.CommandText = SqlWriteClientAdmission.LegacyRevisionSql;", reader);
            Assert.Contains("SqlWriteClientAdmission.DecodeLegacyRevision(", reader);
            Assert.DoesNotContain("cmd.CommandText = RevisionSql;", reader);
        }
        Assert.Contains("cmd.Transaction = transaction;", asynchronous);
        Assert.Contains("ExecuteScalarAsync(token).ConfigureAwait(false)", asynchronous);
        using var closed = new SqlConnection();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            SqlServerDatabase.RevisionAsync(closed, new CancellationToken(true)).GetAwaiter().GetResult());
    }

    [Fact]
    public void LegacyWriterLocksTheProtocolBeforeReadingGlobalRevision()
    {
        var sql = SqlWriteClientAdmission.LegacyLockedRevisionSql;
        var acquire = sql.IndexOf("sys.sp_getapplock", StringComparison.Ordinal);
        var failure = sql.IndexOf("IF @lockResult<0 THROW", StringComparison.Ordinal);
        var visibility = sql.IndexOf(SqlWriteProtocolAdmission.MetadataVisiblePredicate, StringComparison.Ordinal);
        var legacy = sql.IndexOf("IF @footprint=0 BEGIN SELECT", StringComparison.Ordinal);
        var locked = sql.IndexOf("WITH (UPDLOCK,HOLDLOCK)", StringComparison.Ordinal);
        Assert.True(acquire >= 0 && failure > acquire && visibility > failure && legacy > visibility && locked > legacy);
        Assert.Contains("@Resource=@protocol,@LockMode=N'Shared',@LockOwner=N'Transaction',@LockTimeout=0", sql);
        Assert.Contains("ELSE SELECT @footprint", sql);
        var independent = SqlWriteClientAdmission.LegacyLockedFootprintSql;
        Assert.StartsWith(sql[..sql.IndexOf("DECLARE @footprint", StringComparison.Ordinal)], independent);
        Assert.EndsWith(SqlWriteClientAdmission.ProtocolFootprintSql, independent);
        Assert.DoesNotContain("dbo.meta", independent);
        foreach (var route in new[] {
            ("SqlServerPositions.cs", "SqlWriteClientAdmission.LockLegacyRevision(conn, tx)"),
            ("SqlServerDatabase.cs", "currentRev = LockRevision(conn, tx);"),
            ("SqlServerWorkspace.cs", "var actual = SqlServerDatabase.LockRevision(conn, tx);"),
            ("SqlServerWorkspace.ContractTransfer.cs", "var revision=SqlServerDatabase.LockRevision(conn,tx);"),
            ("SqlServerPeopleAccess.cs", "var rev = SqlServerDatabase.LockRevision(conn, tx) ??") })
        {
            DirectoryInfo? root = new(AppContext.BaseDirectory);
            var path = Path.Combine("src", "GmcSmeta.Core", "Db", route.Item1);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
            Assert.NotNull(root);
            var source = File.ReadAllText(Path.Combine(root!.FullName, path));
            Assert.Contains(route.Item2, source);
            Assert.DoesNotContain("FROM dbo.meta WITH (UPDLOCK,HOLDLOCK) WHERE [key]=N'rev'", source);
            Assert.DoesNotContain("FROM dbo.meta WITH (UPDLOCK, HOLDLOCK) WHERE [key] = N'rev'", source);
        }
    }

    [Fact]
    public void DirectBusinessBulkImportFiresGuardsAndExcelBulkStagesOnly()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var db = Path.Combine("src", "GmcSmeta.Core", "Db");
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, db))) root = root.Parent;
        Assert.NotNull(root);
        string Read(string name) => File.ReadAllText(Path.Combine(root!.FullName, db, name));
        var people = Read("SqlServerPeopleAccess.cs");
        var importCall = people.IndexOf("InsertImportedPeople(conn, tx, addPeople);", StringComparison.Ordinal);
        var carsBulk = people.IndexOf("Bulk(conn, tx, \"dbo.cars\", addCars);", StringComparison.Ordinal);
        var peopleHelper = people.IndexOf("private static void InsertImportedPeople(", StringComparison.Ordinal);
        var bulkHelper = people.IndexOf("private static void Bulk(", StringComparison.Ordinal);
        Assert.True(importCall >= 0 && carsBulk > importCall && peopleHelper > carsBulk && bulkHelper > peopleHelper);
        var peopleInsert = people[peopleHelper..bulkHelper];
        var stage = peopleInsert.IndexOf("Bulk(conn, tx, \"#people_import_stage\", data);", StringComparison.Ordinal);
        var insert = peopleInsert.IndexOf("using var insert = Command(conn, tx,", StringComparison.Ordinal);
        Assert.True(stage >= 0 && insert > stage);
        Assert.Contains("INSERT dbo.people(", peopleInsert[insert..]);
        Assert.Contains("FROM #people_import_stage WHERE ordinal", peopleInsert[insert..]);
        Assert.Contains("insert.ExecuteNonQuery();", peopleInsert[insert..]);
        Assert.DoesNotContain("Bulk(conn, tx, \"dbo.people\"", people);
        Assert.Contains("new SqlBulkCopy(conn, SqlBulkCopyOptions.CheckConstraints | SqlBulkCopyOptions.FireTriggers, tx)",
            people[bulkHelper..]);
        var excel = Read("SqlServerExcelExistingUpdate.cs");
        Assert.Contains("BulkCopy(conn, tx, \"#excel_area_preserve\", ids);", excel);
        var gate = excel.IndexOf("destination is not (\"#excel_changes\" or \"#excel_new\" or \"#excel_undo_qty\" or \"#excel_area_moves\" or \"#excel_area_preserve\")", StringComparison.Ordinal);
        Assert.True(gate >= 0 && excel.IndexOf("new SqlBulkCopy", gate, StringComparison.Ordinal) > gate);
        Assert.Contains("BulkCopy(conn, tx, \"#excel_undo_qty\", table)", Read("SqlServerExcelExistingUpdate.Undo.cs"));
        Assert.Contains("BulkCopy(conn, tx, \"#excel_area_moves\", moves)", Read("SqlServerExcelExistingUpdate.AreaAdditions.cs"));
    }

    [Fact]
    public void BuiltInBenchmarkCleanupRequiresLegacyAdmissionInItsWriteTransaction()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var relative = Path.Combine("src", "GmcSmeta.Cli", "Bench.cs");
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        foreach (var method in new[] { "RestoreQuantities", "CleanupCreated" })
        {
            var start = source.IndexOf("private static void " + method + "(", StringComparison.Ordinal);
            Assert.True(start >= 0);
            var end = source.IndexOf("private static void ", start + 1, StringComparison.Ordinal);
            Assert.True(end > start);
            var body = source[start..end];
            var begin = body.IndexOf("conn.BeginTransaction()", StringComparison.Ordinal);
            var admission = body.IndexOf("SqlWriteClientAdmission.RequireLegacyWriteAdmission(conn, tx);", StringComparison.Ordinal);
            var dml = body.IndexOf("new SqlCommand(", StringComparison.Ordinal);
            var commit = body.IndexOf("tx.Commit()", StringComparison.Ordinal);
            Assert.True(begin >= 0 && admission > begin && dml > admission && commit > dml);
        }
        using var closed = new SqlConnection();
        Assert.Throws<ArgumentNullException>(() =>
            SqlWriteClientAdmission.RequireLegacyWriteAdmission(closed, null!));
    }

    [Fact]
    public void LegacyCliProvesAdmissionBeforeProjectionOrWriteReadiness()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var relative = Path.Combine("src", "GmcSmeta.Cli", "SqlLive.cs");
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        foreach (var (method, guard, next) in new[] {
            ("Smoke", "SqlWriteClientAdmission.RequireLegacyWorkspace(conn);", "var ids = new List<long>();"),
            ("Schema31Acceptance", "SqlWriteClientAdmission.RequireLegacyWorkspace(conn);", "Check(true, "),
            ("TrashRoundtrip", "var revision = SqlServerDatabase.Revision(conn);", "var before = ContractShape("),
            ("TrashObjectRoundtrip", "var revision = SqlServerDatabase.Revision(conn);", "var before = ObjectShape(") })
        {
            var start = source.IndexOf("private static int " + method + "(", StringComparison.Ordinal);
            Assert.True(start >= 0);
            var end = source.IndexOf("private static int ", start + 1, StringComparison.Ordinal);
            Assert.True(end > start);
            var body = source[start..end];
            var open = body.IndexOf("SqlServerDatabase.Open(connectionString)", StringComparison.Ordinal);
            var admission = body.IndexOf(guard, StringComparison.Ordinal);
            var projection = body.IndexOf(next, StringComparison.Ordinal);
            Assert.True(open >= 0 && admission > open && projection > admission, method);
        }
    }

    [Fact]
    public void IndependentTechnicalWritersAndRuntimeSchemaInstallersUseCommonAdmission()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var db = Path.Combine("src", "GmcSmeta.Core", "Db");
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, db))) root = root.Parent;
        Assert.NotNull(root);
        string Read(string name) => File.ReadAllText(Path.Combine(root!.FullName, db, name));
        foreach (var (file, transactionCount, gateCount) in new[] {
            ("SqlServerPto.cs", 6, 6), ("SqlServerPtoBackup.cs", 2, 1),
            ("SqlServerPassports.cs", 4, 4), ("SqlServerMetalWarehouse.cs", 1, 1),
            ("SqlServerLettersBackup.cs", 2, 1) })
        {
            var source = Read(file);
            Assert.Equal(transactionCount, source.Split("BeginTransaction(", StringSplitOptions.None).Length - 1);
            Assert.Equal(gateCount, source.Split("SqlWriteClientAdmission.RequireLegacyWriteAdmission(", StringSplitOptions.None).Length - 1);
        }
        var pto = Read("SqlServerPto.cs");
        Assert.Contains("if(expectedSourceRevision is null)\n            SqlWriteClientAdmission.RequireLegacyWriteAdmission(conn,tx);", pto.Replace("\r\n", "\n"));
        Assert.Contains("SqlServerDatabase.LockRevision(conn,tx)", pto);
        Assert.Contains("ReadLegacyRevision(conn, transaction: tx)", Read("SqlServerMetalLegacyImport.cs"));
        Assert.Contains("ReadLegacyRevision(conn, token, tx)", Read("SqlServerMetalWarehouse.Reads.cs"));
        Assert.DoesNotContain("SELECT [value] FROM dbo.meta WHERE [key]=N'rev'", Read("SqlServerMetalWarehouse.Reads.cs"));
    }

    [Theory]
    [InlineData(@"localhost", "GmcSmetaPilot_Cutover_20261120_160840")]
    [InlineData(@".\SQLEXPRESS", "GmcSmetaPilot_Cutover_20261125")]
    [InlineData("tcp:DIMA,1433", "GmcSmetaPilot_Cutover_20261125")]
    [InlineData("localhost", "gmcsmetapilot_cutover_other")]
    [InlineData("localhost", "GmcSmetaProd")]
    [InlineData("localhost", "GmcSmetaPilot_Test_Csharp")]
    public void ScopedAdmissionNeverInheritsLegacyCutoverOrPreviewExceptions(string server, string database)
    {
        var cs = new SqlConnectionStringBuilder { DataSource = server, InitialCatalog = database,
            IntegratedSecurity = true }.ConnectionString;
        Assert.Throws<InvalidOperationException>(() => SqlWriteClientAdmission.RequireScopedPilot(cs));
    }

    [Fact]
    public void ScopedPilotGuardRejectsAttachedFilesAndClosedConnections()
    {
        var b = new SqlConnectionStringBuilder
        {
            DataSource = "localhost", InitialCatalog = "GmcSmetaPilot_Synthetic", IntegratedSecurity = true
        };
        SqlWriteClientAdmission.RequireScopedPilot(b.ConnectionString);
        foreach (var option in new[] { "Failover Partner=other;", "fAiLoVeR pArTnEr=other;",
            "User Instance=True;", "uSeR iNsTaNcE=true;", "Application Intent=ReadOnly;", "ApplicationIntent=ReadOnly;" })
            Assert.Throws<InvalidOperationException>(() =>
                SqlWriteClientAdmission.RequireScopedPilot(b.ConnectionString + ";" + option));
        using var closed = new SqlConnection(b.ConnectionString);
        Assert.Throws<InvalidOperationException>(() => SqlWriteClientAdmission.RequireScopedPilot(closed));
        b.AttachDBFilename = @"C:\not-an-authorized-fixture.mdf";
        Assert.Throws<InvalidOperationException>(() => SqlWriteClientAdmission.RequireScopedPilot(b.ConnectionString));

        // A case-sensitive instance can have distinct databases whose names
        // differ only by case. Preserve the active-connection fence, rather
        // than relying on the original connection string or an ignore-case match.
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var relative = Path.Combine("src", "GmcSmeta.Core", "Db", "SqlWriteClientAdmission.cs");
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var active = source.IndexOf("internal static void RequireScopedPilot(SqlConnection connection)", StringComparison.Ordinal);
        var nextMethod = source.IndexOf("internal static bool IsCanonicalOwnedFixtureNonce", active, StringComparison.Ordinal);
        Assert.True(active >= 0 && nextMethod > active);
        var guard = source[active..nextMethod];
        Assert.Contains("connection.State != ConnectionState.Open", guard);
        Assert.Contains("!string.Equals(configured, connection.Database, StringComparison.Ordinal)", guard);
        Assert.DoesNotContain("string.Equals(configured, connection.Database, StringComparison.OrdinalIgnoreCase)", guard);

        var transportStart = source.IndexOf("internal static SqlConnection OpenOwnedFixtureTransport", StringComparison.Ordinal);
        var transportEnd = source.IndexOf("internal const string OwnedFixturePredicate", transportStart, StringComparison.Ordinal);
        Assert.True(transportStart >= 0 && transportEnd > transportStart);
        var transport = source[transportStart..transportEnd];
        Assert.Contains("ConnectRetryCount = 0", transport);
        Assert.Contains("Pooling = false", transport);
        Assert.Contains("Enlist = false", transport);
        Assert.True(transport.IndexOf("RequireOwnedFixtureTarget(connectionString, nonce)", StringComparison.Ordinal) <
            transport.IndexOf("conn.Open()", StringComparison.Ordinal));
        Assert.Contains("conn.Open(); RequireScopedPilot(conn);", transport);
        Assert.Contains("ApplicationName = applicationName", transport);

        var review = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlWriteSchemaReview.cs"));
        var reviewStart = review.IndexOf("internal static Report CaptureOwned(", StringComparison.Ordinal);
        var reviewEnd = review.IndexOf("internal static Report Capture(", reviewStart, StringComparison.Ordinal);
        Assert.True(reviewStart >= 0 && reviewEnd > reviewStart);
        var ownedReview = review[reviewStart..reviewEnd];
        Assert.Contains("SqlWriteClientAdmission.OpenOwnedFixtureTransport(", ownedReview);
        Assert.Contains("connectionString, nonce, \"GMC S1 schema review\"", ownedReview);
        Assert.DoesNotContain("new SqlConnection(", ownedReview);
        Assert.True(ownedReview.IndexOf("token.ThrowIfCancellationRequested()", StringComparison.Ordinal) <
            ownedReview.IndexOf("OpenOwnedFixtureTransport(", StringComparison.Ordinal));
        Assert.Contains("Capture(conn, tx, nonce, token)", ownedReview);
    }

    [Fact]
    public void NewAdmissionRequiresReviewedBusinessSchemaBeforeSettingContext()
    {
        var intent = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "position_note",
            [new(new(SqlWriteEntity.Position, 1, "note"), SqlWriteValue.From("old"), SqlWriteValue.From("new"))],
            protocolEpoch: Guid.NewGuid());
        using var command = new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(command, intent);
        var schema = command.CommandText.IndexOf("[key]=N'schema_version' AND [value]=N'28'", StringComparison.Ordinal);
        var context = command.CommandText.IndexOf("sp_set_session_context", StringComparison.Ordinal);
        Assert.True(schema >= 0 && context > schema);
        Assert.Contains("Scoped business schema is not admitted", command.CommandText);
        Assert.Contains(SqlWriteSchemaReview.RuntimeDatabasePrivilegesPredicate, command.CommandText);
        Assert.Contains(SqlWriteSchemaReview.RuntimeServerPrivilegeScreenPredicate, command.CommandText);
        Assert.Contains("THEN 1 ELSE 0 END<>1 THROW 51006,'Restricted SQL runtime principal is not established'", command.CommandText);
        Assert.True(command.CommandText.IndexOf("Restricted SQL runtime principal is not established", StringComparison.Ordinal) < context);
        using var recovery = new SqlCommand();
        SqlWriteProtocolAdmission.AppendRequireEpoch(recovery, intent);
        Assert.DoesNotContain("schema_version", recovery.CommandText);
        Assert.DoesNotContain("Restricted SQL runtime principal", recovery.CommandText);
    }

    [Theory]
    [InlineData(@"(localdb)\GmcSqlConcur_12345678", "GmcSmetaPilot_SqlConcur_90abcdef1234", true, true)]
    [InlineData("localhost", "GmcSmetaPilot_SqlConcur_90abcdef1234", true, false)]
    [InlineData(@"(localdb)\MSSQLLocalDB", "GmcSmetaPilot_SqlConcur_90abcdef1234", true, false)]
    [InlineData(@"(localdb)\GmcSqlConcur_12345678", "GmcSmetaPilot_SqlConcur_90ABCDEF1234", true, false)]
    [InlineData(@"(localdb)\GmcSqlConcur_12345678", "GmcSmetaPilot_SqlConcur_90abcdef1234", false, false)]
    public void Schema28PrincipalAdmissionSelectsFixtureProofOnlyForExactTestTransport(
        string server, string catalog, bool integrated, bool fixture)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = server, InitialCatalog = catalog, IntegratedSecurity = integrated
        };
        using var connection = new SqlConnection(builder.ConnectionString);
        using var command = new SqlCommand { Connection = connection };
        Assert.Equal(fixture, SqlWriteClientAdmission.IsSchema28FixtureTransportCandidate(connection));
        SqlWriteProtocolAdmission.AppendRequireSchema28RuntimePrincipal(command);
        Assert.Equal(fixture, command.CommandText.Contains("Schema28 owned fixture provenance is not admitted", StringComparison.Ordinal));
        if (fixture)
        {
            Assert.Contains("SET @s01PrincipalFixtureNonce=(SELECT token FROM dbo.__pilot_provenance)", command.CommandText);
            Assert.Contains("Latin1_General_100_BIN2", command.CommandText);
            Assert.Contains("DATALENGTH(@s01PrincipalFixtureNonce)=64", command.CommandText);
            Assert.Contains("CONVERT(varbinary(256),DB_NAME())=CONVERT(varbinary(256),@s01PrincipalFixtureCatalog)", command.CommandText);
            Assert.Equal(catalog, command.Parameters["@s01PrincipalFixtureCatalog"].Value);
            Assert.Contains(SqlWriteClientAdmission.OwnedFixturePredicate.Replace("@nonce", "@s01PrincipalFixtureNonce", StringComparison.Ordinal), command.CommandText);
            Assert.DoesNotContain("Restricted SQL runtime principal is not established", command.CommandText);
        }
        else
        {
            Assert.Contains(SqlWriteSchemaReview.RuntimeDatabasePrivilegesPredicate, command.CommandText);
            Assert.Contains(SqlWriteSchemaReview.RuntimeServerPrivilegeScreenPredicate, command.CommandText);
            Assert.DoesNotContain("__pilot_provenance);", command.CommandText);
            Assert.False(command.Parameters.Contains("@s01PrincipalFixtureCatalog"));
        }
    }

    [Fact]
    public void BusinessGuardRequiresTheSharedProtocolBarrierAndEnabledKind()
    {
        var guard = SqlWriteProtocolSchema.GuardDdl("positions", 123);
        Assert.Contains(SqlWriteProtocolSchema.BusinessGuardGeneration, guard);
        Assert.Contains(SqlWriteProtocolSchema.BusinessGuardGeneration, SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate);
        Assert.DoesNotContain("{SqlWriteScopeKey", guard);
        Assert.Contains("SESSION_CONTEXT(N'GMC.SqlWrite.Kind')", guard);
        Assert.Contains("APPLOCK_MODE(N'public',N'" + SqlWriteScopeKey.ForProtocol().Resource + "',N'Transaction'),N'NoLock')<>N'Shared'", guard);
        Assert.Contains("WHERE kind=@kind AND protocol_version=2 AND enabled=1", guard);
        Assert.Contains("Missing operation ownership or terminal operation", guard);
        var intent = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "position_note",
            [new(new(SqlWriteEntity.Position, 1, "note"), SqlWriteValue.From("old"), SqlWriteValue.From("new"))],
            protocolEpoch: Guid.NewGuid());
        using var cmd = new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(cmd, intent);
        Assert.Contains("@key=N'GMC.SqlWrite.Kind',@value=@kind", cmd.CommandText);
        Assert.Contains(SqlWriteProtocolAdmission.MetadataVisiblePredicate, SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate);
        Assert.Contains("(SELECT COUNT_BIG(*) FROM dbo.gmc_write_guard_manifest)=", SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate);
        Assert.Contains(SqlWriteProtocolSchema.RuntimeEnvironmentPredicate, SqlWriteProtocolSchema.ActiveTrackingPredicate);
        Assert.Contains("ProductMajorVersion", SqlWriteProtocolSchema.RuntimeEnvironmentPredicate);
        Assert.Contains("compatibility_level>=130", SqlWriteProtocolSchema.RuntimeEnvironmentPredicate);
        Assert.Contains("snapshot_isolation_state=1 AND d.is_read_only=0", SqlWriteProtocolSchema.RuntimeEnvironmentPredicate);
        Assert.Contains(SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate, cmd.CommandText);
        Assert.True(cmd.CommandText.IndexOf("HAS_PERMS_BY_NAME", StringComparison.Ordinal) <
            cmd.CommandText.IndexOf("sp_set_session_context", StringComparison.Ordinal));
    }

    [Fact]
    public void AdmissionRequiresExactBusinessAndJournalTriggerEvents()
    {
        const string journal = "gmc_write_operations";
        var coverage = SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate;
        Assert.Contains("tr.parent_class=1", coverage);
        Assert.Contains("tr.type<>N'TR'", coverage);
        Assert.Contains("tr.is_instead_of_trigger=1", coverage);
        Assert.Contains("tr.is_not_for_replication=1", coverage);
        Assert.Contains("FROM sys.events e WHERE e.object_id=tr.object_id AND e.is_trigger_event=1", coverage);
        Assert.Contains("COUNT_BIG(DISTINCT CASE WHEN e.type_desc IN(N'UPDATE',N'DELETE') THEN e.type END)", coverage);
        Assert.Contains("ev.changes<>2", coverage);
        Assert.Contains($"ev.total<>CASE WHEN t.name=N'{journal}' THEN 2 ELSE 3 END", coverage);
        Assert.Contains($"ev.inserts<>CASE WHEN t.name=N'{journal}' THEN 0 ELSE 1 END", coverage);

        var intent = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "position_note",
            [new(new(SqlWriteEntity.Position, 1, "note"), SqlWriteValue.From("old"), SqlWriteValue.From("new"))],
            protocolEpoch: Guid.NewGuid());
        using var entry = new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(entry, intent);
        Assert.True(entry.CommandText.IndexOf(coverage, StringComparison.Ordinal) >= 0);
        Assert.True(entry.CommandText.IndexOf("ev.changes<>2", StringComparison.Ordinal) <
            entry.CommandText.IndexOf("sp_set_session_context", StringComparison.Ordinal));
        using var recovery = new SqlCommand();
        SqlWriteProtocolAdmission.AppendRequireEpoch(recovery, intent);
        Assert.DoesNotContain("sys.events", recovery.CommandText);
    }

    [Fact]
    public void InstallerAndFreezeRejectUnownedTargetBeforeAnySql()
    {
        const string cs = "Server=localhost;Database=GmcSmetaPilot_Synthetic;Integrated Security=True";
        var nonce = Guid.NewGuid().ToString("N");
        Assert.Throws<InvalidOperationException>(() => SqlWriteProtocolFixtureInstaller.InstallOwnedFixture(cs, nonce));
        Assert.Throws<InvalidOperationException>(() => SqlWriteProtocolFreeze.FreezeOwnedFixture(cs, nonce, Guid.NewGuid()));
    }

    [Theory]
    [InlineData("--s01-owned-startup-check", true)]
    [InlineData("--S01-OWNED-STARTUP-CHECK", true)]
    [InlineData("--s01-owned-startup-check=value", false)]
    [InlineData("--s01-owned-startup-chek", false)]
    [InlineData("--s01-owned", false)]
    [InlineData("--s01", false)]
    [InlineData("--s01-ownd", false)]
    [InlineData("--S01-future-mode", false)]
    [InlineData(" --s01-owned-startup-check", false)]
    [InlineData("\t--S01-future-mode", false)]
    public void OwnedStartupIntentNeverFallsThroughOnMalformedSelector(string selector, bool valid)
    {
        const string nonce = "90abcdef1234567890abcdef12345678";
        const string epochText = "00000000000000000000000000000001";
        Assert.True(SqlWorkspaceStartupAdmission.IsOwnedLaunchRequested([selector]));
        Assert.False(SqlWorkspaceStartupAdmission.IsOwnedLaunchRequested(["--demo", "--smoke-test"]));
        Assert.Equal(valid, SqlWorkspaceStartupAdmission.TryParseOwnedProbe(
            [selector, nonce, epochText], out var parsedNonce, out var epoch));
        Assert.Equal(valid ? nonce : null, parsedNonce);
        Assert.Equal(valid ? Guid.ParseExact(epochText, "N") : Guid.Empty, epoch);
        Assert.False(SqlWorkspaceStartupAdmission.TryParseOwnedProbe(
            ["--demo", selector, nonce, epochText], out _, out _));
        Assert.False(SqlWorkspaceStartupAdmission.TryParseOwnedProbe(
            [selector, nonce, epochText, "--demo"], out _, out _));
        Assert.False(SqlWorkspaceStartupAdmission.TryParseOwnedProbe(
            [selector, nonce, Guid.Empty.ToString("N")], out _, out _));
        Assert.False(SqlWorkspaceStartupAdmission.TryParseOwnedProbe(
            [selector, "not-a-nonce", epochText], out _, out _));
        Assert.True(SqlWorkspaceStartupAdmission.IsOwnedLaunchRequested(["--demo", selector]));
        Assert.False(SqlWorkspaceStartupAdmission.TryParseOwnedProbe(
            [selector, Guid.Empty.ToString("N"), epochText], out _, out _));
        Assert.False(SqlWorkspaceStartupAdmission.TryParseOwnedProbe(
            [selector, nonce.ToUpperInvariant(), epochText], out _, out _));
        Assert.False(SqlWorkspaceStartupAdmission.TryParseOwnedProbe(
            [selector, " " + nonce, epochText], out _, out _));
        Assert.False(SqlWorkspaceStartupAdmission.TryParseOwnedProbe(
            [selector, nonce, epochText + " "], out _, out _));
    }

    [Theory]
    [InlineData("--s01-owned-startup", true)]
    [InlineData("--S01-OWNED-STARTUP", true)]
    [InlineData("--s01-owned-startup-check", false)]
    [InlineData(" --s01-owned-startup", false)]
    [InlineData("--s01-owned-startup=value", false)]
    public void ExplicitOwnedLaunchAndHeadlessProbeHaveDistinctSelectors(string selector, bool valid)
    {
        const string nonce = "90abcdef1234567890abcdef12345678";
        const string epochText = "00000000000000000000000000000001";
        Assert.True(SqlWorkspaceStartupAdmission.IsOwnedLaunchRequested([selector]));
        Assert.Equal(valid, SqlWorkspaceStartupAdmission.TryParseOwnedLaunch(
            [selector, nonce, epochText], out var parsedNonce, out var epoch));
        Assert.Equal(valid ? nonce : null, parsedNonce);
        Assert.Equal(valid ? Guid.ParseExact(epochText, "N") : Guid.Empty, epoch);
        if (valid)
            Assert.False(SqlWorkspaceStartupAdmission.TryParseOwnedProbe([selector, nonce, epochText], out _, out _));
        Assert.False(SqlWorkspaceStartupAdmission.TryParseOwnedLaunch([selector, nonce, epochText, "--demo"], out _, out _));
        Assert.False(SqlWorkspaceStartupAdmission.TryParseOwnedLaunch([selector, nonce.ToUpperInvariant(), epochText], out _, out _));
        Assert.False(SqlWorkspaceStartupAdmission.TryParseOwnedLaunch([selector, nonce, Guid.Empty.ToString("N")], out _, out _));
    }

    [Fact]
    public void StartupAdmissionRequiresExplicitOwnedTargetAndNonemptyEpoch()
    {
        const string nonce = "90abcdef1234567890abcdef12345678";
        const string cs = @"Server=(localdb)\GmcSqlConcur_12345678;Database=GmcSmetaPilot_SqlConcur_90abcdef1234;Integrated Security=True;";
        var epoch = Guid.NewGuid();
        SqlWorkspaceStartupAdmission.RequireTarget(cs, SqlWorkspaceStartupProtocol.Legacy, null, null);
        SqlWorkspaceStartupAdmission.RequireTarget(cs, SqlWorkspaceStartupProtocol.OwnedSchema32, nonce, epoch);
        foreach (var protocol in new[] { SqlWorkspaceStartupProtocol.Legacy, (SqlWorkspaceStartupProtocol)99 })
            Assert.Throws<InvalidOperationException>(() =>
                SqlWorkspaceStartupAdmission.RequireTarget(cs, protocol, nonce, epoch));
        Assert.Throws<InvalidOperationException>(() =>
            SqlWorkspaceStartupAdmission.RequireTarget(cs, SqlWorkspaceStartupProtocol.OwnedSchema32, nonce, null));
        Assert.Throws<InvalidOperationException>(() =>
            SqlWorkspaceStartupAdmission.RequireTarget(cs, SqlWorkspaceStartupProtocol.OwnedSchema32, nonce, Guid.Empty));
        Assert.Throws<InvalidOperationException>(() =>
            SqlWorkspaceStartupAdmission.RequireTarget(cs, SqlWorkspaceStartupProtocol.OwnedSchema32, null, epoch));
        Assert.Throws<InvalidOperationException>(() =>
            SqlWorkspaceStartupAdmission.RequireTarget(cs.Replace("Integrated Security=True", "Integrated Security=False"),
                SqlWorkspaceStartupProtocol.OwnedSchema32, nonce, epoch));
        Assert.Throws<InvalidOperationException>(() =>
            SqlWorkspaceStartupAdmission.RequireTarget(cs + "Failover Partner=other;", SqlWorkspaceStartupProtocol.OwnedSchema32, nonce, epoch));
        Assert.Throws<InvalidOperationException>(() =>
            SqlWorkspaceStartupAdmission.RequireTarget(cs.Replace(nonce[..12], "000000000000"),
                SqlWorkspaceStartupProtocol.OwnedSchema32, Guid.Empty.ToString("N"), epoch));
        Assert.Throws<InvalidOperationException>(() =>
            SqlWorkspaceStartupAdmission.RequireTarget(cs.Replace(nonce[..12], nonce[..12].ToUpperInvariant()),
                SqlWorkspaceStartupProtocol.OwnedSchema32, nonce.ToUpperInvariant(), epoch));
        SqlWorkspaceStartupAdmission.RequireEpoch(epoch, epoch);
        Assert.Throws<InvalidOperationException>(() => SqlWorkspaceStartupAdmission.RequireEpoch(epoch, Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => SqlWorkspaceStartupAdmission.RequireEpoch(Guid.Empty, Guid.Empty));
    }

    [Theory]
    [InlineData("Failover Partner=other;")]
    [InlineData("fAiLoVeR pArTnEr=other;")]
    [InlineData("User Instance=True;")]
    [InlineData("uSeR iNsTaNcE=true;")]
    [InlineData("Application Intent=ReadOnly;")]
    [InlineData("ApplicationIntent=ReadOnly;")]
    [InlineData("MultipleActiveResultSets=True;")]
    [InlineData("mUlTiPlEaCtIvErEsUlTsEtS=true;")]
    public void OwnedSnapshotReconnectRejectsUnsafeConnectionOptionsBeforeTransport(string option)
    {
        const string nonce = "90abcdef1234567890abcdef12345678";
        const string cs = @"Server=(localdb)\GmcSqlConcur_12345678;Database=GmcSmetaPilot_SqlConcur_90abcdef1234;Integrated Security=True;";
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs + "MultipleActiveResultSets=False;", nonce);
        Assert.Throws<InvalidOperationException>(() =>
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs + option, nonce));
        Assert.Throws<InvalidOperationException>(() =>
            SqlWorkspaceStartupAdmission.RequireTarget(cs + option, SqlWorkspaceStartupProtocol.OwnedSchema32, nonce, Guid.NewGuid()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OwnedStartupAndReconnectRejectAmbientTransactionsBeforeTransport(bool enlist)
    {
        const string nonce = "90abcdef1234567890abcdef12345678";
        const string cs = @"Server=(localdb)\GmcSqlConcur_12345678;Database=GmcSmetaPilot_SqlConcur_90abcdef1234;Integrated Security=True;";
        var connection = new SqlConnectionStringBuilder(cs) { Enlist = enlist }.ConnectionString;
        var epoch = Guid.NewGuid();
        SqlWorkspaceStartupAdmission.RequireTarget(connection, SqlWorkspaceStartupProtocol.OwnedSchema32, nonce, epoch);
        using var scope = new System.Transactions.TransactionScope(
            System.Transactions.TransactionScopeOption.RequiresNew,
            System.Transactions.TransactionScopeAsyncFlowOption.Enabled);
        const string reason = "S-1 owned fixtures require an explicit local transaction, not an ambient transaction.";
        Assert.Equal(reason, Assert.Throws<InvalidOperationException>(() =>
            SqlWorkspaceStartupAdmission.RequireTarget(connection, SqlWorkspaceStartupProtocol.OwnedSchema32, nonce, epoch)).Message);
        Assert.Equal(reason, Assert.Throws<InvalidOperationException>(() =>
            SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection, nonce)).Message);
        Assert.Equal(reason, Assert.Throws<InvalidOperationException>(() =>
        {
            _ = SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce,
                (_, _, _) => 0, default);
        }).Message);
    }

    [Theory]
    [InlineData("90abcdef1234567890ABCDEF12345678", "90abcdef1234")]
    [InlineData("90abcdef1234567890abcdef12345678 ", "90abcdef1234")]
    [InlineData("00000000000000000000000000000000", "000000000000")]
    public void OwnedReconnectRequiresTheSameCanonicalNonceAsStartupBeforeTransport(string nonce, string catalogSuffix)
    {
        // Keep the catalog prefix exact: this rejection must come from the full
        // nonce identity, not from an incidental mismatch of the catalog name.
        var cs = $@"Server=(localdb)\GmcSqlConcur_12345678;Database=GmcSmetaPilot_SqlConcur_{catalogSuffix};Integrated Security=True;";
        Assert.Throws<InvalidOperationException>(() =>
            SqlWorkspaceStartupAdmission.RequireTarget(cs, SqlWorkspaceStartupProtocol.OwnedSchema32, nonce, Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce));
    }

    [Fact]
    public void OwnedProcessBindingRejectsAnotherValidFixtureBeforeTransport()
    {
        const string nonce = "90abcdef1234567890abcdef12345678";
        const string cs = @"Server=(localdb)\GmcSqlConcur_12345678;Database=GmcSmetaPilot_SqlConcur_90abcdef1234;Integrated Security=True;";
        var launch = new SqlWriteFeedCursor(Guid.NewGuid(), 20, 10, 12);
        var binding = new DemoMode.OwnedSessionBinding(cs, nonce, launch);
        binding.RequireTarget(new SqlConnectionStringBuilder(cs));
        binding.RequireTarget(new SqlConnectionStringBuilder(cs)
        {
            ConnectTimeout = 5, ConnectRetryCount = 0, Pooling = false,
            Enlist = false, ApplicationName = "GMC S1 schema review"
        });
        binding.RequireTarget(new SqlConnectionStringBuilder(@"Integrated Security=True;Initial Catalog=GmcSmetaPilot_SqlConcur_90abcdef1234;Data Source=(localdb)\GmcSqlConcur_12345678;"));
        binding.RequireNonce(nonce);
        Assert.Throws<InvalidOperationException>(() => binding.RequireNonce("90abcdef1234567890abcdef12345679"));
        Assert.Throws<InvalidOperationException>(() => binding.RequireTarget(
            new SqlConnectionStringBuilder(cs.Replace("12345678;", "87654321;"))));
        Assert.Throws<InvalidOperationException>(() => binding.RequireTarget(
            new SqlConnectionStringBuilder(cs.Replace("90abcdef1234;", "90abcdef1235;"))));
        Assert.Throws<InvalidOperationException>(() => binding.RequireTarget(
            new SqlConnectionStringBuilder(cs) { IntegratedSecurity = false }));
        Assert.Throws<InvalidOperationException>(() => binding.RequireTarget(
            new SqlConnectionStringBuilder(cs) { TrustServerCertificate = true }));
        Assert.Throws<InvalidOperationException>(() => binding.RequireTarget(
            new SqlConnectionStringBuilder(cs) { MultipleActiveResultSets = true }));
    }

    [Fact]
    public void OwnedProcessBindingRejectsNewEpochTrackingGenerationAndRewoundFloor()
    {
        const string nonce = "90abcdef1234567890abcdef12345678";
        const string cs = @"Server=(localdb)\GmcSqlConcur_12345678;Database=GmcSmetaPilot_SqlConcur_90abcdef1234;Integrated Security=True;";
        var epoch = Guid.NewGuid();
        var launch = new SqlWriteFeedCursor(epoch, 20, 10, 12);
        var binding = new DemoMode.OwnedSessionBinding(cs, nonce, launch);
        binding.RequireEpoch(epoch);
        Assert.Throws<InvalidOperationException>(() => binding.RequireEpoch(Guid.NewGuid()));
        Assert.True(binding.AllowsCursor(launch));
        Assert.True(binding.AllowsCursor(new SqlWriteFeedCursor(epoch, 21, 10, 12)));
        Assert.True(binding.AllowsCursor(new SqlWriteFeedCursor(epoch, 20, 10, 12, 22, 21, Guid.NewGuid())));
        Assert.False(binding.AllowsCursor(new SqlWriteFeedCursor(epoch, 19, 10, 12)));
        Assert.False(binding.AllowsCursor(new SqlWriteFeedCursor(Guid.NewGuid(), 21, 10, 12)));
        Assert.False(binding.AllowsCursor(new SqlWriteFeedCursor(epoch, 21, 11, 12)));
        Assert.False(binding.AllowsCursor(new SqlWriteFeedCursor(epoch, 21, 10, 13)));
        Assert.Throws<InvalidOperationException>(() => new DemoMode.OwnedSessionBinding(cs, nonce,
            new SqlWriteFeedCursor(epoch, 20, 10, 12, 22, 21, Guid.NewGuid())));
    }

    [Fact]
    public void PinnedGenerationUsesOneParameterizedProofWithoutRetentionFloorOrStandaloneChanges()
    {
        using var unbound = new SqlCommand();
        Assert.Equal("", SqlWriteProtocolAdmission.BindOwnedLaunchGeneration(unbound, null));
        Assert.Empty(unbound.Parameters.Cast<SqlParameter>());
        using var command = new SqlCommand();
        var launch = new SqlWriteFeedCursor(Guid.NewGuid(), 20, 10, 12);
        var guard = SqlWriteProtocolAdmission.BindOwnedLaunchGeneration(command, launch);
        Assert.Contains("launchProtocol.epoch=@s01LaunchEpoch", guard);
        Assert.Contains("launchTracking.begin_version=@s01LaunchBegin", guard);
        Assert.Contains("launchTracking.object_id=@s01LaunchTable", guard);
        Assert.Contains("CHANGE_TRACKING_CURRENT_VERSION()>=@s01LaunchFloor", guard);
        Assert.DoesNotContain("CHANGE_TRACKING_MIN_VALID_VERSION", guard);
        Assert.Equal(4, command.Parameters.Count);
        Assert.Equal(launch.ProtocolEpoch, Assert.IsType<Guid>(command.Parameters["@s01LaunchEpoch"].Value));
        Assert.Equal(launch.TrackingStartVersion, Assert.IsType<long>(command.Parameters["@s01LaunchBegin"].Value));
        Assert.Equal(launch.JournalTableObjectId, Assert.IsType<int>(command.Parameters["@s01LaunchTable"].Value));
        Assert.Equal(launch.Version, Assert.IsType<long>(command.Parameters["@s01LaunchFloor"].Value));
    }

    [Theory]
    [InlineData(IsolationLevel.ReadCommitted, true)]
    [InlineData(IsolationLevel.RepeatableRead, true)]
    [InlineData(IsolationLevel.Serializable, true)]
    [InlineData(IsolationLevel.Snapshot, true)]
    [InlineData(IsolationLevel.ReadUncommitted, false)]
    [InlineData(IsolationLevel.Chaos, false)]
    [InlineData(IsolationLevel.Unspecified, false)]
    [InlineData((IsolationLevel)123456, false)]
    public void OwnedFixtureProvenanceRequiresCommittedIsolation(IsolationLevel isolation, bool admitted)
    {
        if (admitted)
            SqlWriteClientAdmission.RequireOwnedFixtureIsolation(isolation);
        else
            Assert.Throws<InvalidOperationException>(() =>
                SqlWriteClientAdmission.RequireOwnedFixtureIsolation(isolation));
    }

    [Fact]
    public void OwnedFixtureProvenanceKeepsTheTokenSeekButRequiresExactStoredBytes()
    {
        var proof = SqlWriteClientAdmission.OwnedFixturePredicate;
        Assert.Contains("FROM dbo.__pilot_provenance WHERE token=@nonce", proof);
        Assert.Contains("DATALENGTH(token)=DATALENGTH(@nonce)", proof);
        Assert.Contains("CONVERT(varbinary(80),token)=CONVERT(varbinary(80),@nonce)", proof);
        Assert.Contains("database_name=DB_NAME() AND server_name=@@SERVERNAME", proof);
        Assert.Contains("DATALENGTH(database_name)=DATALENGTH(DB_NAME())", proof);
        Assert.Contains("CONVERT(varbinary(256),database_name)=CONVERT(varbinary(256),DB_NAME())", proof);
        Assert.Contains("DATALENGTH(server_name)=DATALENGTH(@@SERVERNAME)", proof);
        Assert.Contains("CONVERT(varbinary(512),server_name)=CONVERT(varbinary(512),@@SERVERNAME)", proof);
    }

    [Fact]
    public void OwnedStartupRejectsIneligibleAndCancelledRequestsBeforeAnySqlOrProjection()
    {
        var projected = false;
        int Read(SqlConnection _, SqlTransaction __, SqlWriteFeedCursor ___, CancellationToken ____)
        {
            projected = true;
            return 0;
        }
        const string cs = "Server=localhost;Database=GmcSmetaProd;Integrated Security=True";
        var nonce = Guid.NewGuid().ToString("N");
        Assert.Throws<InvalidOperationException>(() =>
        {
            _ = SqlWorkspaceStartupAdmission.ReadOwnedSchema32Async(cs, nonce, Guid.NewGuid(), Read, default);
        });
        Assert.Throws<OperationCanceledException>(() =>
        {
            _ = SqlWorkspaceStartupAdmission.ReadOwnedSchema32Async(cs, nonce, Guid.NewGuid(), Read, new CancellationToken(true));
        });
        Assert.False(projected);
        Assert.Throws<InvalidOperationException>(() =>
        {
            _ = GmcSmeta.Core.Domain.Workspace.ReadOwnedStartupNavigationAsync(cs, nonce, Guid.NewGuid(), default);
        });
        Assert.Throws<OperationCanceledException>(() =>
        {
            _ = GmcSmeta.Core.Domain.Workspace.ReadOwnedStartupNavigationAsync(cs, nonce, Guid.NewGuid(), new CancellationToken(true));
        });
    }
}
