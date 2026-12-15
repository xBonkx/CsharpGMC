using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Exact ID and name captured from the existing supplier directory.
/// Selection is not authorization to create a supplier or modify its name.</summary>
public sealed class SqlSupplierChoice
{
    public long Id { get; }
    public string Name { get; }
    public Guid ProtocolEpoch { get; }

    internal SqlSupplierChoice(long id, string name, Guid epoch)
    {
        if (id <= 0 || epoch == Guid.Empty || string.IsNullOrWhiteSpace(name) || name.Length > 255)
            throw new ArgumentException("Invalid supplier identity.");
        Id = id; Name = name; ProtocolEpoch = epoch;
    }

    public static Task<SqlSupplierChoice> CaptureOwnedSchema32Async(string connectionString, string nonce,
        long id, CancellationToken token = default)
    {
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
        return SqlFeedSnapshot.RunOwnedSchema32Async(connectionString, nonce, (conn, tx, ct) =>
        {
            if (!SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, SqlPositionFeedFields.Supplier, ct))
                throw new InvalidOperationException("Owned supplier selection admission changed.");
            var cursor = SqlWriteNotificationFeed.CaptureCursor(conn, tx, ct, requireCompleteGuardCoverage: true);
            var choice = Capture(conn, tx, id, ct);
            if (choice.ProtocolEpoch != cursor.ProtocolEpoch)
                throw new SqlWriteDependencyException("Supplier selection epoch changed.");
            return choice;
        }, token);
    }

    // Directory evidence is taken with the displayed buy rows. Do not silently
    // use a truncated result: a name might be ambiguous outside that result.
    private const int MaxDirectoryChoices = 5000;

    internal static IReadOnlyList<SqlSupplierChoice>? ReadDirectory(SqlConnection conn, SqlTransaction tx,
        Guid epoch, CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        using var cmd = new SqlCommand("SELECT TOP (@limit) id,name FROM dbo.suppliers ORDER BY id", conn, tx);
        cmd.Parameters.Add("@limit", SqlDbType.Int).Value = MaxDirectoryChoices + 1;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var choices = new List<SqlSupplierChoice>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (choices.Count == MaxDirectoryChoices) return null;
            var id = SqlInteger.ReadInt64(reader, 0);
            if (reader.IsDBNull(1) || string.IsNullOrWhiteSpace(reader.GetString(1))) return null;
            choices.Add(new(id, reader.GetString(1), epoch));
        }
        if (reader.NextResult()) throw new InvalidDataException("Unexpected supplier directory result.");
        return choices.AsReadOnly();
    }

    internal static bool TryResolveDirectoryName(IReadOnlyList<SqlSupplierChoice>? directory,
        string input, out SqlSupplierChoice? choice)
    {
        choice = null;
        input = input.Trim();
        if (input.Length == 0) return true;
        if (directory is null) return false;
        foreach (var candidate in directory)
        {
            if (!string.Equals(candidate.Name.Trim(), input, StringComparison.OrdinalIgnoreCase)) continue;
            if (choice is not null) { choice = null; return false; }
            choice = candidate;
        }
        return choice is not null;
    }

    public static SqlSupplierChoice Capture(SqlConnection conn, SqlTransaction tx, long id,
        CancellationToken token = default)
    {
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Snapshot || id <= 0)
            throw new InvalidOperationException("Supplier capture requires active Snapshot and exact ID.");
        SqlWriteClientAdmission.RequireScopedPilot(conn);
        using var cmd = new SqlCommand("""
            SELECT s.name,p.epoch FROM dbo.suppliers s CROSS JOIN dbo.gmc_write_protocol p
            WHERE s.id=@id AND p.id=1 AND p.protocol_version=2
            """, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!reader.Read()) throw new SqlWriteDependencyException("Supplier not found.");
        var choice = new SqlSupplierChoice(id, reader.GetString(0), reader.GetGuid(1));
        if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Ambiguous supplier identity.");
        return choice;
    }

    internal static void RequireCurrent(SqlConnection conn, SqlTransaction tx, IReadOnlyList<SqlSupplierChoice> choices)
    {
        if (choices.Count == 0) return;
        if (choices.Count > SqlProcurementFieldCommand.MaxOwnedPositions + 1)
            throw new ArgumentException("Supplier choice budget exceeded.");
        foreach (var batch in choices.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
            RequireBatch(conn, tx, batch);
    }

    private static void RequireBatch(SqlConnection conn, SqlTransaction tx, IReadOnlyList<SqlSupplierChoice> choices)
    {
        using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
        var parameters = new string[choices.Count];
        for (var i = 0; i < choices.Count; i++)
        {
            parameters[i] = "@s" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            cmd.Parameters.Add(parameters[i], SqlDbType.BigInt).Value = choices[i].Id;
        }
        cmd.CommandText = "SELECT id,name FROM dbo.suppliers WHERE id IN (" + string.Join(",", parameters) + ") ORDER BY id";
        using var reader = cmd.ExecuteReader();
        foreach (var choice in choices)
            if (!reader.Read() || SqlInteger.ReadInt64(reader, 0) != choice.Id ||
                !string.Equals(reader.GetString(1), choice.Name, StringComparison.Ordinal))
                throw new SqlWriteDependencyException("Supplier identity/name changed after selection.");
        if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Unexpected supplier evidence.");
    }
}
