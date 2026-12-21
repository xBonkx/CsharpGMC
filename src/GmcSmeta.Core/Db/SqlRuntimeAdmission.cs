using System.Data;
using GmcSmeta.Core.Demo;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Explicit ordinary-program S-01 entry. Never installs or repairs a database.</summary>
internal static class SqlRuntimeAdmission
{
    internal const string Switch = "--s01-runtime";
    private static LaunchBinding? _launch;
    internal static bool Active => _launch is not null;
    internal static SqlWriteFeedCursor? LaunchCursor => _launch?.Cursor;

    internal static bool TryParse(string[] args, out string? deployment, out Guid epoch)
    {
        deployment = null;
        epoch = Guid.Empty;
        if (args is not [var selector, var candidate, var expected] ||
            !string.Equals(selector, Switch, StringComparison.OrdinalIgnoreCase) ||
            !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(candidate) ||
            !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(expected)) return false;
        deployment = candidate;
        epoch = Guid.ParseExact(expected, "N");
        return true;
    }

    // Published before the first physical open. Failure is terminal for this
    // process: no reset API, no fallback and no replacement of this identity.
    internal static void BeginLaunch(string connectionString, string deployment, Guid epoch)
    {
        var binding = new LaunchBinding(connectionString, deployment, epoch);
        if (DemoMode.OwnedShellActive || Interlocked.CompareExchange(ref _launch, binding, null) is not null)
            throw new InvalidOperationException("S-01 launch already selected.");
    }

    internal static void RequireTarget(SqlConnectionStringBuilder target) =>
        (_launch ?? throw new InvalidOperationException("Explicit runtime launch required.")).RequireTarget(target);

    internal static void RequireDeployment(string deployment) =>
        (_launch ?? throw new InvalidOperationException("Explicit runtime launch required.")).RequireDeployment(deployment);

    internal static void RequireEpoch(Guid epoch) =>
        SqlWorkspaceStartupAdmission.RequireEpoch(_launch?.Epoch ?? Guid.Empty, epoch);

    internal static bool AllowsCursor(SqlWriteFeedCursor cursor) => _launch?.AllowsCursor(cursor) ?? false;

    internal static void RetainCursor(SqlWriteFeedCursor cursor) =>
        (_launch ?? throw new InvalidOperationException("Runtime launch required.")).RetainCursor(cursor);

    internal static void RequireIdentity(SqlConnection conn, SqlTransaction tx, string deployment,
        CancellationToken token)
    {
        ValidateIdentityOwner(conn, tx, deployment);
        token.ThrowIfCancellationRequested();
        using var cmd = new SqlCommand { Connection = conn, Transaction = tx, CommandTimeout = 5 };
        // Confirmed journal evidence can still be recovered if live epoch has
        // changed. A new read or missing-operation admission must prove it.
        BindIdentity(cmd, deployment, tx.IsolationLevel == IsolationLevel.Snapshot, LaunchCursor);
        using var cancel = SqlReadCancellation.Register(cmd, token);
        if (!Equals(cmd.ExecuteScalar(), 1)) throw new InvalidOperationException("S-01 runtime admission rejected.");
        token.ThrowIfCancellationRequested();
    }

    internal static void ValidateIdentityOwner(SqlConnection conn, SqlTransaction tx, string deployment)
    {
        RequireDeployment(deployment);
        SqlWriteClientAdmission.RequireScopedPilot(conn);
        if (!ReferenceEquals(tx.Connection, conn)) throw new InvalidOperationException("Caller transaction required.");
        SqlWriteClientAdmission.RequireOwnedFixtureIsolation(tx.IsolationLevel);
    }

    // Before even the operation lock. An old receipt is still recoverable after
    // an epoch change. AppendWriteAdmission guards a missing operation separately.
    internal static void PrependWriterIdentity(SqlCommand command, string deployment)
    {
        command.CommandText = "IF CASE WHEN (" + SqlRuntimeSecurity.IdentityPredicate +
            ") THEN 1 ELSE 0 END<>1 THROW 51006,'Runtime identity mismatch',1; " + command.CommandText;
        command.Parameters.Add("@nonce", SqlDbType.NVarChar, 40).Value = deployment;
    }

    internal static void BindIdentity(SqlCommand cmd, string deployment, bool snapshot, SqlWriteFeedCursor? launch)
    {
        cmd.CommandText = "SELECT CASE WHEN (" + (snapshot
                ? IdentityPredicate : SqlRuntimeSecurity.IdentityPredicate) +
            (snapshot ? SqlWriteProtocolAdmission.BindOwnedLaunchGeneration(cmd, launch) : "") +
            ") THEN 1 ELSE 0 END;";
        cmd.Parameters.Add("@nonce", SqlDbType.NVarChar, 40).Value = deployment;
    }

    internal static string IdentityPredicate => "(" + SqlRuntimeSecurity.IdentityPredicate + ") AND (" +
        SqlRuntimeSecurity.ActiveDeploymentPredicate + ") AND (" +
        SqlWriteProtocolSchema.RuntimeEnvironmentPredicate +
        ") AND (" + SqlWriteProtocolAdmission.Fixture32SchemaPredicate + ")";

    internal static void AppendWriteAdmission(SqlCommand cmd)
    {
        if (!Active) return;
        AppendWriteAdmission(cmd, _launch!.Deployment);
    }

    internal static void AppendWriteAdmission(SqlCommand cmd, string deployment)
    {
        // This is the existing missing-operation batch, not receipt lookup.
        cmd.CommandText += "IF CASE WHEN (" + IdentityPredicate.Replace("@nonce", "@runtimeDeployment", StringComparison.Ordinal) +
            ") THEN 1 ELSE 0 END<>1 THROW 51006,'Runtime deployment changed',1; ";
        cmd.Parameters.Add("@runtimeDeployment", SqlDbType.NVarChar, 40).Value = deployment;
    }

    internal sealed class LaunchBinding
    {
        private readonly SqlConnectionStringBuilder _target;
        internal string Deployment { get; }
        internal Guid Epoch { get; }
        internal SqlWriteFeedCursor? Cursor { get; private set; }

        internal LaunchBinding(string connectionString, string deployment, Guid epoch)
        {
            if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(deployment) || epoch == Guid.Empty)
                throw new InvalidOperationException("Exact runtime deployment and epoch required.");
            var builder = new SqlConnectionStringBuilder(connectionString);
            ValidateTransport(builder);
            Deployment = deployment;
            Epoch = epoch;
            _target = DemoMode.OwnedSessionBinding.ComparableTarget(builder);
        }

        internal static void ValidateTransport(SqlConnectionStringBuilder builder)
        {
            if (string.IsNullOrWhiteSpace(builder.DataSource) || string.IsNullOrWhiteSpace(builder.InitialCatalog) ||
                builder.InitialCatalog.StartsWith("GmcSmetaPilot_SqlConcur_", StringComparison.OrdinalIgnoreCase) ||
                builder.DataSource.StartsWith("(localdb)", StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrEmpty(builder.AttachDBFilename) || !string.IsNullOrEmpty(builder.FailoverPartner) ||
                builder.UserInstance || builder.MultipleActiveResultSets || builder.ApplicationIntent != ApplicationIntent.ReadWrite)
                throw new InvalidOperationException("A direct ordinary S-01 database target is required.");
            if (new[] { "master", "model", "msdb", "tempdb" }.Contains(builder.InitialCatalog, StringComparer.OrdinalIgnoreCase) ||
                builder.Encrypt == SqlConnectionEncryptOption.Optional || builder.TrustServerCertificate ||
                !string.IsNullOrEmpty(builder.ServerCertificate) || !string.IsNullOrEmpty(builder.HostNameInCertificate))
                throw new InvalidOperationException("S-01 runtime requires a user database and verified TLS.");
        }

        internal void RequireTarget(SqlConnectionStringBuilder target)
        {
            if (System.Transactions.Transaction.Current is not null)
                throw new InvalidOperationException("S-01 requires an explicit local transaction.");
            ValidateTransport(target);
            DemoMode.OwnedSessionBinding.RequireTargetMatch(_target, target);
        }

        internal void RequireDeployment(string deployment)
        {
            if (!string.Equals(deployment, Deployment, StringComparison.Ordinal))
                throw new InvalidOperationException("Runtime deployment cannot be replaced.");
        }
        internal bool AllowsCursor(SqlWriteFeedCursor cursor) => cursor.ProtocolEpoch == Epoch &&
            (Cursor is null || cursor.ProtocolEpoch == Cursor.ProtocolEpoch &&
              cursor.TrackingStartVersion == Cursor.TrackingStartVersion &&
              cursor.JournalTableObjectId == Cursor.JournalTableObjectId && cursor.Version >= Cursor.Version);

        internal void RetainCursor(SqlWriteFeedCursor cursor)
        {
            if (Cursor is not null || cursor.IsPartial || !AllowsCursor(cursor))
                throw new InvalidOperationException("An unused complete runtime launch cursor is required.");
            Cursor = cursor;
        }
    }
}
