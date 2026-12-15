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

    // Reserve the owned selector namespace: invalid owned requests are never
    // ordinary launches, regardless of argument position or other switches.
    internal static bool IsOwnedLaunchRequested(string[] args) =>
        args.Any(arg => arg.StartsWith(OwnedLaunchPrefix, StringComparison.OrdinalIgnoreCase));

    internal static bool TryParseOwnedProbe(string[] args, out string? nonce, out Guid epoch)
    {
        nonce = null;
        epoch = Guid.Empty;
        if (args is not [var selector, var candidate, var expected] ||
            !string.Equals(selector, OwnedProbeSwitch, StringComparison.OrdinalIgnoreCase) ||
            !IsCanonicalOwnedNonce(candidate) ||
            expected.Length != 32 || !Guid.TryParseExact(expected, "N", out var parsed) || parsed == Guid.Empty)
            return false;
        nonce = candidate;
        epoch = parsed;
        return true;
    }

    // The fixture generator writes a nonempty lowercase N-format token
    // into the database name and provenance. Do not normalize user input into
    // a different fixture identity or accept the all-zero placeholder.
    private static bool IsCanonicalOwnedNonce(string candidate) =>
        candidate.Length == 32 && Guid.TryParseExact(candidate, "N", out var value) &&
        value != Guid.Empty && string.Equals(candidate, value.ToString("N"), StringComparison.Ordinal);

    internal static void RequireTarget(string connectionString, SqlWorkspaceStartupProtocol protocol,
        string? ownedNonce, Guid? expectedEpoch)
    {
        switch (protocol)
        {
            case SqlWorkspaceStartupProtocol.Legacy when ownedNonce is null && expectedEpoch is null:
                return; // Normal legacy storage/schema and footprint checks still run on the opened connection.
            case SqlWorkspaceStartupProtocol.OwnedSchema32 when ownedNonce is not null &&
                IsCanonicalOwnedNonce(ownedNonce) && expectedEpoch is Guid epoch && epoch != Guid.Empty:
                SqlWriteClientAdmission.RequireOwnedFixtureTarget(connectionString, ownedNonce);
                // Admission is for the named local fixture only. Do not let a
                // connection-string option select a second server on failure.
                if (!string.IsNullOrEmpty(new SqlConnectionStringBuilder(connectionString).FailoverPartner))
                    throw new InvalidOperationException("Owned startup does not admit a failover partner.");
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
