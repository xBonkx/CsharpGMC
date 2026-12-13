using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>First schema32 note writer candidate, strictly for the nonce-owned
/// synthetic LocalDB fixture. No normal UI or restored-copy admission.
/// Reuses the existing exact note batch, journal and transaction executor.</summary>
internal sealed class SqlSchema32NoteCommand : ISqlWriteAdapter
{
    internal const string CommandKind = "fixture32_position_note";
    internal string Nonce { get; }
    internal SqlWriteIntent Intent { get; }
    private readonly SqlNoteWriteBatchAdapter _implementation;
    public string Kind => CommandKind;

    private SqlSchema32NoteCommand(string nonce, SqlNoteWriteBaseline original,
        Guid operation, Guid session, string input)
    {
        Nonce = nonce;
        _implementation = new([original], CommandKind);
        Intent = _implementation.CreateIntent(operation, session,
            new Dictionary<long, string> { [original.PositionId] = input });
    }

    internal static IReadOnlyList<SqlNoteWriteBaseline> CaptureOwned(string cs, string nonce,
        IEnumerable<(long ContractId, long PositionId)> targets)
    {
        var requested = SqlNoteWriteBaseline.BoundedTargets(targets);
        using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
        using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
        var notes = SqlPlainPositionRead.ReadSchema32Notes(conn, tx, requested);
        tx.Commit();
        return notes;
    }

    internal static SqlSchema32NoteCommand Create(string nonce, SqlNoteWriteBaseline original,
        Guid operation, Guid session, string input)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (!Guid.TryParseExact(nonce, "N", out _) || !original.Schema32Fixture)
            throw new InvalidOperationException("Exact schema32 fixture original required.");
        return new(nonce, original, operation, session, input);
    }

    private void RequireExact(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("The submitted note is not this exact fixture command.", nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireExact(intent);
        return _implementation.PrepareScope(intent);
    }

    public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        RequireExact(intent);
        _implementation.Validate(connection, transaction, intent);
    }

    public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        RequireExact(intent);
        return _implementation.Apply(connection, transaction, intent);
    }
}
