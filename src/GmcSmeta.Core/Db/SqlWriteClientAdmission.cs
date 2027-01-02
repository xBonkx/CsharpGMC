using System.Data;
using GmcSmeta.Core.Isolation;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Separate S-1 admission from legacy storage-schema compatibility.
/// No DDL, auto-upgrade, adapter enabling or fallback.</summary>
public static class SqlWriteClientAdmission
{
    // Reject even incomplete protocol installation. Ordinary UI uses global
    // revision readers and legacy writers, so it must not open this workspace.
    internal const string ProtocolFootprintPresentPredicate = """
        EXISTS(
            SELECT 1 FROM sys.objects o JOIN sys.schemas s ON s.schema_id=o.schema_id
            WHERE s.name=N'dbo' AND (o.name IN (N'gmc_write_protocol',N'gmc_write_adapters',
                N'gmc_write_guard_manifest',N'gmc_write_operations',N'gmc_write_runtime',N'gmc_write_runtime_principals')
                OR o.name LIKE N'gmc[_]v2[_]guard[_]%'))
        """;

    private const string ProtocolFootprintExpression =
        "CASE WHEN " + ProtocolFootprintPresentPredicate + " THEN 1 WHEN " +
        SqlWriteProtocolAdmission.MetadataVisiblePredicate + " THEN 0 ELSE -1 END";

    internal const string ProtocolFootprintSql = "SELECT " + ProtocolFootprintExpression + ";";

    // Read the legacy revision only if the same SQL batch proves eligibility.
    // The branch tags rejection with int; dbo.meta.value is text. This is a
    // reconnect/read fence, not serialization of concurrent schema migration.
    internal const string LegacyRevisionSql = "DECLARE @footprint int = " +
        ProtocolFootprintExpression + "; IF @footprint=0 BEGIN " +
        SqlServerDatabase.RevisionSql + "; END ELSE SELECT @footprint;";

    // The legacy writer and installer must not pass one another between
    // admission and COMMIT. Shared protocol ownership does not serialize
    // legacy clients; the existing meta.rev lock still determines their order.
    // Refuse an exclusive installation immediately, before reading meta.rev.
    private const string LegacyProtocolLockSql =
        "DECLARE @lockResult int; EXEC @lockResult=sys.sp_getapplock " +
        "@Resource=@protocol,@LockMode=N'Shared',@LockOwner=N'Transaction',@LockTimeout=0; " +
        "IF @lockResult<0 THROW 51005,'Legacy write protocol admission blocked',1; ";

    internal const string LegacyLockedFootprintSql = LegacyProtocolLockSql + ProtocolFootprintSql;

    internal const string LegacyLockedRevisionSql = LegacyProtocolLockSql +
        "DECLARE @footprint int = " + ProtocolFootprintExpression + "; " +
        "IF @footprint=0 BEGIN SELECT [value] FROM dbo.meta WITH (UPDLOCK,HOLDLOCK) WHERE [key]=N'rev'; " +
        "END ELSE SELECT @footprint;";

    // A once-admitted owned process must not switch to legacy even if a
    // reconnect sees a missing protocol footprint or an older schema.
    internal static void RequireLegacyProcess()
    {
        if (IsolatedProfile.OwnedShellActive)
            throw new InvalidOperationException("Legacy admission is unavailable in the owned S-01 shell.");
    }

    // Independent technical stores already have their own revisions and
    // transaction-local locks. Do not introduce meta.rev into those writers.
    // The protocol lock and absence proof must precede any module DDL/DML.
    public static void RequireLegacyWriteAdmission(SqlConnection connection, SqlTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        RequireLegacyProcess();
        if (!ReferenceEquals(transaction.Connection, connection) || connection.State != ConnectionState.Open)
            throw new InvalidOperationException("Active legacy write transaction required.");
        using var command = new SqlCommand(LegacyLockedFootprintSql, connection, transaction);
        command.Parameters.Add("@protocol", SqlDbType.NVarChar, 255).Value = SqlWriteScopeKey.ForProtocol().Resource;
        RequireLegacyFootprint(command.ExecuteScalar());
    }

    internal static string? LockLegacyRevision(SqlConnection connection, SqlTransaction transaction)
    {
        RequireLegacyProcess();
        using var command = new SqlCommand(LegacyLockedRevisionSql, connection, transaction);
        command.Parameters.Add("@protocol", SqlDbType.NVarChar, 255).Value = SqlWriteScopeKey.ForProtocol().Resource;
        var revision = DecodeLegacyRevision(command.ExecuteScalar());
        return string.IsNullOrWhiteSpace(revision) ? null : revision;
    }

    internal static string ReadLegacyRevision(SqlConnection connection, CancellationToken token = default,
        SqlTransaction? transaction = null)
    {
        token.ThrowIfCancellationRequested();
        RequireLegacyProcess();
        // Existing serializable previews retain their shared revision lock.
        if (transaction is not null && transaction.IsolationLevel != IsolationLevel.Serializable)
            throw new InvalidOperationException("Legacy preview requires a Serializable transaction.");
        using var command = new SqlCommand(LegacyRevisionSql, connection, transaction)
            { CommandTimeout = transaction is null ? 5 : 30 };
        return DecodeLegacyRevision(SqlReadCancellation.Scalar(command, token));
    }

    internal static async Task<string> ReadLegacyRevisionAsync(SqlConnection connection, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RequireLegacyProcess();
        using var command = new SqlCommand(LegacyRevisionSql, connection) { CommandTimeout = 5 };
        var value = await command.ExecuteScalarAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return DecodeLegacyRevision(value);
    }

    internal static string DecodeLegacyRevision(object? value)
    {
        if (value is string revision) return revision;
        if (value is null or DBNull) return "";
        // Only the two rejection flags are admissible here. Unexpected scalar
        // types/integers imply no usable proof, even if they look like a revision.
        throw LegacyFootprintRejection(value);
    }

    public static void RequireLegacyWorkspace(SqlConnection connection, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        token.ThrowIfCancellationRequested();
        RequireLegacyProcess();
        using var command = new SqlCommand(ProtocolFootprintSql, connection) { CommandTimeout = 5 };
        using var cancellation = SqlReadCancellation.Register(command, token);
        var footprint = command.ExecuteScalar();
        token.ThrowIfCancellationRequested();
        RequireLegacyFootprint(footprint);
    }

    internal static void RequireLegacyFootprint(object? value)
    {
        if (value is int flag && flag == 0) return;
        throw LegacyFootprintRejection(value);
    }

    private static InvalidOperationException LegacyFootprintRejection(object? value)
    {
        if (value is int present && present == 1)
            return new InvalidOperationException("База содержит новый протокол S-1 или неполную установку. " +
                "Обычный редактор пока не поддерживает этот режим. Автоматический откат запрещён.");
        // SQL catalog rows are permission-filtered. An empty visible result
        // without database metadata visibility is not proof of absence.
        return new InvalidOperationException("Не удалось подтвердить отсутствие протокола S-1. " +
            "Не найдены обязательные таблицы базы. Открытие старого редактора запрещено.");
    }

    // Existing legacy admission has explicitly approved Cutover exceptions.
    // These must NEVER be inherited by experimental S-1 writers/readers.
    internal static void RequireScopedPilot(string connectionString) =>
        RequireScopedPilot(new SqlConnectionStringBuilder(connectionString));

    private static void RequireScopedPilot(SqlConnectionStringBuilder builder)
    {
        if (SqlRuntimeAdmission.Active)
        {
            SqlRuntimeAdmission.RequireTarget(builder);
            return;
        }
        IsolatedProfile.RequireOwnedProcessTarget(builder);
        if (builder.InitialCatalog.StartsWith("GmcSmetaPilot_Cutover", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(builder.AttachDBFilename))
            throw new InvalidOperationException("S-1 is not admitted on Cutover or attached databases.");
        // A mirrored partner can redirect the connection away from the reviewed Pilot.
        if (!string.IsNullOrEmpty(builder.FailoverPartner))
            throw new InvalidOperationException("S-1 does not admit a failover partner.");
        // User instances and read-only routing may select a different server.
        if (builder.UserInstance || builder.ApplicationIntent != ApplicationIntent.ReadWrite)
            throw new InvalidOperationException("S-1 requires direct read-write Pilot admission.");
        if (!SqlSchemaCompatibility.IsWritablePilot(builder.InitialCatalog, builder.DataSource))
            throw new InvalidOperationException("S-1 requires a separate writable Pilot database.");
    }
    // Caller-owned connections can be switched with ChangeDatabase. Do not
    // authorize an active transaction from its original connection string alone.
    internal static void RequireScopedPilot(SqlConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var builder = new SqlConnectionStringBuilder(connection.ConnectionString);
        RequireScopedPilot(builder);
        // The pre-open string may contain defaults which the owned opener
        // overrides, but an already-open shell transport must actually use
        // the pinned no-pooling/no-reconnect/no-enlist policy.
        if (IsolatedProfile.OwnedShellActive && (builder.Pooling || builder.ConnectRetryCount != 0 ||
            builder.Enlist || builder.MultipleActiveResultSets))
            throw new InvalidOperationException("Owned shell transport policy changed.");
        var configured = builder.InitialCatalog;
        // Instance collation may distinguish database names by case. A
        // caller-owned connection switched to a differently cased catalog
        // must not inherit the original test admission.
        if (connection.State != ConnectionState.Open ||
            !string.Equals(configured, connection.Database, StringComparison.Ordinal) ||
            (!SqlRuntimeAdmission.Active && connection.Database.StartsWith("GmcSmetaPilot_Cutover", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("S-1 requires the original admitted open database.");
    }

    // The generator writes the exact lowercase nonempty N-format token to
    // both the fixture catalog prefix and its provenance. Never normalize a
    // caller's different identity (even if it has the same catalog prefix).
    internal static bool IsCanonicalOwnedFixtureNonce(string? nonce) =>
        nonce is { Length: 32 } && Guid.TryParseExact(nonce, "N", out var value) &&
        value != Guid.Empty && string.Equals(nonce, value.ToString("N"), StringComparison.Ordinal);

    private static bool IsOwnedFixtureServer(string dataSource) =>
        System.Text.RegularExpressions.Regex.IsMatch(dataSource,
            @"\A\(localdb\)\\GmcSqlConcur_[0-9a-f]{8}\z", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    // Schema28's original test harness predates the explicit schema32 nonce
    // route. This is only a transport classifier, never a proof of ownership.
    // The admission batch still proves the native LocalDB provenance.
    internal static bool IsSchema28FixtureTransportCandidate(SqlConnection? connection)
    {
        if (connection is null) return false;
        var builder = new SqlConnectionStringBuilder(connection.ConnectionString);
        return builder.IntegratedSecurity && IsOwnedFixtureServer(builder.DataSource) &&
            System.Text.RegularExpressions.Regex.IsMatch(builder.InitialCatalog,
                @"\AGmcSmetaPilot_SqlConcur_[0-9a-f]{12}\z") &&
            !builder.MultipleActiveResultSets && !builder.UserInstance &&
            builder.ApplicationIntent == ApplicationIntent.ReadWrite &&
            string.IsNullOrEmpty(builder.AttachDBFilename) &&
            string.IsNullOrEmpty(builder.FailoverPartner);
    }

    internal static void RequireOwnedFixtureTarget(string connectionString, string nonce)
    {
        if (!IsCanonicalOwnedFixtureNonce(nonce))
            throw new InvalidOperationException("Canonical nonzero owned SQL fixture nonce required.");
        IsolatedProfile.RequireOwnedProcessNonce(nonce);
        if (SqlRuntimeAdmission.Active)
        {
            SqlRuntimeAdmission.RequireDeployment(nonce);
            SqlRuntimeAdmission.RequireTarget(new SqlConnectionStringBuilder(connectionString));
            return;
        }
        // Every owned read/write/recovery owns an explicit local SqlTransaction.
        // Do not enlist in an outer transaction or commit independently of one.
        if (System.Transactions.Transaction.Current is not null)
            throw new InvalidOperationException("S-1 owned fixtures require an explicit local transaction, not an ambient transaction.");
        var builder = new SqlConnectionStringBuilder(connectionString);
        RequireScopedPilot(builder);
        // SESSION_CONTEXT is shared by the sequential owned transaction. MARS
        // batches can observe a different context until the setting batch ends.
        if (builder.MultipleActiveResultSets)
            throw new InvalidOperationException("S-1 owned fixtures require a single active SQL batch.");
        if (!IsOwnedFixtureServer(builder.DataSource) ||
            !string.Equals(builder.InitialCatalog, "GmcSmetaPilot_SqlConcur_" + nonce[..12], StringComparison.Ordinal) ||
            !builder.IntegratedSecurity)
            throw new InvalidOperationException("Owned SQL concurrency fixture required.");
    }

    // A caller-owned transaction must not prove its identity from dirty data.
    // Keep Snapshot and the normal committed/stronger isolation levels.
    internal static void RequireOwnedFixtureIsolation(IsolationLevel isolation)
    {
        if (isolation is not (IsolationLevel.ReadCommitted or IsolationLevel.RepeatableRead or
            IsolationLevel.Serializable or IsolationLevel.Snapshot))
            throw new InvalidOperationException("Owned fixture identity requires committed transaction isolation.");
    }

    // Verify provenance within the caller's transaction before scoped reads,
    // writes, inventory, DDL or admission changes.
    internal static void RequireOwnedFixture(SqlConnection conn, SqlTransaction tx,
        string nonce, CancellationToken token = default)
    {
        if (SqlRuntimeAdmission.Active)
        {
            SqlRuntimeAdmission.RequireIdentity(conn, tx, nonce, token);
            return;
        }
        RequireOwnedFixtureTarget(conn.ConnectionString, nonce);
        RequireScopedPilot(conn);
        if (!ReferenceEquals(tx.Connection, conn))
            throw new InvalidOperationException("Active owned fixture transaction required.");
        RequireOwnedFixtureIsolation(tx.IsolationLevel);
        token.ThrowIfCancellationRequested();
        using var identity = new SqlCommand { Connection = conn, Transaction = tx, CommandTimeout = 5 };
        // Direct original readers also use this Snapshot provenance query.
        // Do not impose the live generation on ReadCommitted journal lookup:
        // a previously confirmed terminal receipt remains recoverable.
        identity.CommandText = "SELECT CASE WHEN " + OwnedFixturePredicate +
            (tx.IsolationLevel == IsolationLevel.Snapshot
                ? SqlWriteProtocolAdmission.BindOwnedLaunchGeneration(identity) : "") +
            " THEN 1 ELSE 0 END;";
        identity.Parameters.Add("@nonce", SqlDbType.NVarChar, 40).Value = nonce;
        using var cancel = SqlReadCancellation.Register(identity, token);
        if (!Equals(identity.ExecuteScalar(), 1))
            throw new InvalidOperationException("Owned fixture identity mismatch.");
        token.ThrowIfCancellationRequested();
    }

    // The ordinary opener intentionally refuses schema32 on synthetic catalogs.
    // This is a separate internal transport for the exact owned fixture only;
    // every caller must verify nonce provenance inside its transaction.
    internal static SqlConnection OpenOwnedFixtureTransport(string connectionString, string nonce,
        string applicationName = "GMC S1 owned fixture")
    {
        RequireOwnedFixtureTarget(connectionString, nonce);
        var conn = new SqlConnection(new SqlConnectionStringBuilder(connectionString)
        {
            // A lost owned transport must return to the explicit admission/recovery path.
            // Do not let idle connection resiliency obscure a physical reconnect in the Pilot.
            ConnectTimeout = 5, ConnectRetryCount = 0, Pooling = false, Enlist = false, ApplicationName = applicationName
        }.ConnectionString);
        try { conn.Open(); RequireScopedPilot(conn); return conn; }
        catch { conn.Dispose(); throw; }
    }

    // Keep the native token PK lookup, then verify the exact nvarchar(40)
    // provenance and native catalog/server names. Collation equality alone
    // can accept case or padding drift.
    internal const string OwnedFixturePredicate = """
        CONVERT(int,SERVERPROPERTY('IsLocalDB'))=1
        AND (SELECT COUNT(*) FROM dbo.__pilot_provenance WHERE token=@nonce
             AND DATALENGTH(token)=DATALENGTH(@nonce)
             AND CONVERT(varbinary(80),token)=CONVERT(varbinary(80),@nonce)
             AND database_name=DB_NAME() AND server_name=@@SERVERNAME
             AND DATALENGTH(database_name)=DATALENGTH(DB_NAME())
             AND CONVERT(varbinary(256),database_name)=CONVERT(varbinary(256),DB_NAME())
             AND DATALENGTH(server_name)=DATALENGTH(@@SERVERNAME)
             AND CONVERT(varbinary(512),server_name)=CONVERT(varbinary(512),@@SERVERNAME))=1
        """;

    // Runtime has its own principal/deployment proof. Fixture installers keep
    // the constant LocalDB predicate and cannot inherit this dispatch.
    internal static string ScopedIdentityPredicate => SqlRuntimeAdmission.Active
        ? SqlRuntimeAdmission.IdentityPredicate : OwnedFixturePredicate;

}
