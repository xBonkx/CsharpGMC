using System.Data;
using GmcSmeta.Core.Isolation;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal enum SqlWorkspaceStartupProtocol
{
    Legacy,
    OwnedSchema32
}

/// <summary>Explicit startup admission; database names and failed reads never select another protocol.</summary>
internal static class SqlWorkspaceStartupAdmission
{
    // Reserve the entire S-01 option namespace, not just the current probe
    // spelling. A malformed or future S-01 switch must never launch legacy.
    private const string OwnedLaunchPrefix = "--s01";
    private const string OwnedProbeSwitch = OwnedLaunchPrefix + "-owned-startup-check";
    private const string OwnedShellSwitch = OwnedLaunchPrefix + "-owned-startup";

    // Only classify the reserved namespace here. Quoted leading whitespace
    // must not send a malformed owned request to the ordinary launcher.
    // The strict parser below still compares the original, untrimmed token.
    internal static bool IsOwnedLaunchRequested(string[] args) =>
        args.Any(arg => arg.AsSpan().TrimStart().StartsWith(OwnedLaunchPrefix, StringComparison.OrdinalIgnoreCase));

    internal static bool TryParseOwnedProbe(string[] args, out string? nonce, out Guid epoch) =>
        TryParse(args, OwnedProbeSwitch, out nonce, out epoch);

    internal static bool TryParseOwnedLaunch(string[] args, out string? nonce, out Guid epoch) =>
        TryParse(args, OwnedShellSwitch, out nonce, out epoch);

    private static bool TryParse(string[] args, string requiredSwitch, out string? nonce, out Guid epoch)
    {
        nonce = null;
        epoch = Guid.Empty;
        if (args is not [var selector, var candidate, var expected] ||
            !string.Equals(selector, requiredSwitch, StringComparison.OrdinalIgnoreCase) ||
            !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(candidate) ||
            expected.Length != 32 || !Guid.TryParseExact(expected, "N", out var parsed) || parsed == Guid.Empty)
            return false;
        nonce = candidate;
        epoch = parsed;
        return true;
    }

    internal static void RequireTarget(string connectionString, SqlWorkspaceStartupProtocol protocol,
        string? ownedNonce, Guid? expectedEpoch)
    {
        switch (protocol)
        {
            case SqlWorkspaceStartupProtocol.Legacy when ownedNonce is null && expectedEpoch is null:
                SqlWriteClientAdmission.RequireLegacyProcess();
                return; // Normal legacy storage/schema and footprint checks still run on the opened connection.
            case SqlWorkspaceStartupProtocol.OwnedSchema32 when ownedNonce is not null &&
                expectedEpoch is Guid epoch && epoch != Guid.Empty:
                SqlWriteClientAdmission.RequireOwnedFixtureTarget(connectionString, ownedNonce);
                IsolatedProfile.RequireOwnedProcessEpoch(epoch);
                return;
            default:
                throw new InvalidOperationException("Explicit and consistent startup protocol evidence required.");
        }
    }

    internal static void RequireEpoch(Guid expected, Guid actual)
    {
        if (expected == Guid.Empty || expected != actual)
            throw new InvalidOperationException("The selected S-01 protocol epoch is no longer admitted.");
    }

    // Probes carry detached data only. Only the explicit launch can retain
    // the admitted physical connection, and it can be transferred once.
    internal sealed class OwnedStartupLease : IDisposable
    {
        private SqlConnection? _connection;
        private OwnedStartupLease(string connectionString, string nonce, SqlWriteFeedCursor cursor,
            IReadOnlyList<ObjectRow> objects, IReadOnlyList<DocRow> documents, string installDirectory,
            SqlConnection? connection = null)
        {
            ConnectionString = connectionString;
            Nonce = nonce;
            Cursor = cursor;
            Objects = objects;
            Documents = documents;
            InstallDirectory = installDirectory;
            _connection = connection;
        }

        internal string ConnectionString { get; }
        internal string Nonce { get; }
        internal SqlWriteFeedCursor Cursor { get; }
        internal IReadOnlyList<ObjectRow> Objects { get; }
        internal IReadOnlyList<DocRow> Documents { get; }
        internal string InstallDirectory { get; }

        internal bool HasRetainedTransport => _connection is { State: ConnectionState.Open };

        internal SqlConnection TakeConnection()
        {
            var conn = Interlocked.Exchange(ref _connection, null)
                ?? throw new InvalidOperationException("Owned startup transport is absent or already transferred.");
            try { SqlWriteClientAdmission.RequireScopedPilot(conn); return conn; }
            catch { conn.Dispose(); throw; }
        }

        public void Dispose() => Interlocked.Exchange(ref _connection, null)?.Dispose();

        internal static Task<OwnedStartupLease> ReadForLaunchAsync(string connectionString, string nonce,
            Guid expectedEpoch, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var installDirectory = IsolatedProfile.RequireOwnedShellInstallation(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.ProcessPath, AppContext.BaseDirectory);
            RequireTarget(connectionString, SqlWorkspaceStartupProtocol.OwnedSchema32, nonce, expectedEpoch);
            return ReadRetainedLaunchAsync(connectionString, nonce, expectedEpoch, installDirectory, token);
        }

        // The ordinary application reuses the established retained transport,
        // Snapshot, projection and one-time handoff without a fixture profile.
        internal static Task<OwnedStartupLease> ReadForRuntimeAsync(string connectionString, string deployment,
            Guid expectedEpoch, CancellationToken token,int contractVersion=SqlRuntimeSecurity.LegacyContractVersion)
        {
            token.ThrowIfCancellationRequested();
            SqlRuntimeAdmission.BeginLaunch(connectionString, deployment, expectedEpoch,contractVersion);
            return ReadRetainedLaunchAsync(connectionString, deployment, expectedEpoch, AppContext.BaseDirectory, token);
        }

        private static Task<OwnedStartupLease> ReadRetainedLaunchAsync(string connectionString, string nonce,
            Guid expectedEpoch, string installDirectory, CancellationToken token) => Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(connectionString, nonce);
            try
            {
                if (SqlRuntimeAdmission.Active)
                    SqlRuntimeClientAccess.Ensure(conn, nonce, expectedEpoch, SqlRuntimeAdmission.ContractVersion, token);
                List<ObjectRow> objects;
                List<DocRow> documents;
                SqlWriteFeedCursor cursor;
                using (var tx = conn.BeginTransaction(IsolationLevel.Snapshot))
                {
                    SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce, token);
                    cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, token);
                    RequireEpoch(expectedEpoch, cursor.ProtocolEpoch);
                    if (cursor.IsPartial) throw new InvalidDataException("A complete S-01 startup cursor is required.");
                    (objects, documents) = Workspace.ReadOwnedNavigationProjection(conn, tx, token);
                    token.ThrowIfCancellationRequested();
                    tx.Commit();
                }
                token.ThrowIfCancellationRequested();
                if (SqlRuntimeAdmission.Active) SqlRuntimeAdmission.RetainCursor(cursor);
                return new OwnedStartupLease(connectionString, nonce, cursor,
                    objects.AsReadOnly(), documents.AsReadOnly(), installDirectory, conn);
            }
            catch { conn.Dispose(); throw; }
        }, token);

        internal static async Task ReadForProbeAsync(string connectionString, string nonce, Guid expectedEpoch,
            CancellationToken token) =>
            _ = await ReadNavigationAsync(connectionString, nonce, expectedEpoch, token).ConfigureAwait(false);

        internal static async Task<OwnedStartupLease> ReadForShellAsync(string connectionString, string nonce,
            Guid expectedEpoch, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var installDirectory = IsolatedProfile.RequireOwnedShellInstallation(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.ProcessPath, AppContext.BaseDirectory);
            var navigation = await ReadNavigationAsync(connectionString, nonce, expectedEpoch, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return new OwnedStartupLease(connectionString, nonce, navigation.Cursor,
                navigation.Objects.AsReadOnly(), navigation.Documents.AsReadOnly(), installDirectory);
        }

        private static async Task<(List<ObjectRow> Objects, List<DocRow> Documents, SqlWriteFeedCursor Cursor)>
            ReadNavigationAsync(string connectionString, string nonce, Guid expectedEpoch, CancellationToken token)
        {
            var navigation = await Workspace.ReadOwnedStartupNavigationAsync(connectionString, nonce, expectedEpoch, token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            RequireEpoch(expectedEpoch, navigation.Cursor.ProtocolEpoch);
            if (navigation.Cursor.IsPartial)
                throw new InvalidDataException("A complete owned startup cursor is required.");
            return navigation;
        }
    }

    // Projection and its proof must be obtained in the same owned Snapshot.
    // The delegate must return detached data rather than a live reader or HWND.
    internal static Task<T> ReadOwnedSchema32Async<T>(string connectionString, string nonce, Guid expectedEpoch,
        Func<SqlConnection, SqlTransaction, SqlWriteFeedCursor, CancellationToken, T> read,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(read);
        token.ThrowIfCancellationRequested();
        RequireTarget(connectionString, SqlWorkspaceStartupProtocol.OwnedSchema32, nonce, expectedEpoch);
        return SqlFeedSnapshot.RunOwnedSchema32Async(connectionString, nonce, (conn, tx, cancellation) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, cancellation);
            RequireEpoch(expectedEpoch, cursor.ProtocolEpoch);
            cancellation.ThrowIfCancellationRequested();
            return read(conn, tx, cursor, cancellation);
        }, token);
    }
}
