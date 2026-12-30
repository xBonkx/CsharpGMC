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
    internal bool MatchesNative(long id,string? name) =>
        id==Id && string.Equals(name,Name,StringComparison.Ordinal);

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

    private const int DirectoryPageSize = 100;
    internal sealed record DirectoryPage(IReadOnlyList<SqlSupplierChoice> Choices, long? NextAfterId);

    // Read one bounded raw ID page before narrow client-side discovery.
    // The filter never authorizes assignment; the operator chooses a physical ID.
    internal static Task<DirectoryPage> ReadDirectoryPageOwnedSchema32Async(string connectionString,
        string nonce, SqlWriteFeedCursor observed, string search, long afterId, CancellationToken token)
    {
        search = search.Trim();
        if (afterId < 0 || search.Length > SqlServerSuppliers.NameLimit || observed.IsPartial)
            throw new ArgumentException("Некорректная страница справочника поставщиков.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(connectionString, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, observed, out _, SqlPositionFeedFields.Supplier);
            return ReadDirectoryPage(conn,tx,cursor.ProtocolEpoch,search,afterId,ct);
        }, token);
    }

    internal static DirectoryPage ReadDirectoryPage(SqlConnection conn,SqlTransaction tx,Guid epoch,
        string search,long afterId,CancellationToken ct)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        search=search.Trim();
        if (afterId<0 || search.Length>SqlServerSuppliers.NameLimit || epoch==Guid.Empty)
            throw new ArgumentException("Invalid supplier directory page.");
        using var cmd = new SqlCommand("""
            SELECT TOP (@limit) id,name FROM dbo.suppliers
            WHERE id>@after
            ORDER BY id;
            """, conn, tx) { CommandTimeout = 5 };
        cmd.Parameters.Add("@limit", SqlDbType.Int).Value = DirectoryPageSize + 1;
        cmd.Parameters.Add("@after", SqlDbType.BigInt).Value = afterId;
        using var cancellation = SqlReadCancellation.Register(cmd, ct);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, ct);
        var rows = new List<(long Id, string Name)>(DirectoryPageSize + 1);
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (rows.Count > DirectoryPageSize || reader.IsDBNull(1))
                throw new InvalidDataException("Некорректная страница справочника поставщиков.");
            rows.Add((SqlInteger.ReadInt64(reader, 0), reader.GetString(1)));
        }
        if (reader.NextResult()) throw new InvalidDataException("Unexpected supplier directory result.");
        return MakeDirectoryPage(afterId,rows,epoch,search);
    }

    internal static DirectoryPage MakeDirectoryPage(long afterId, IReadOnlyList<(long Id, string Name)> rows, Guid epoch,
        string search = "")
    {
        if (afterId < 0 || rows.Count > DirectoryPageSize + 1 || epoch == Guid.Empty)
            throw new InvalidDataException("Invalid supplier page.");
        var choices = new List<SqlSupplierChoice>();
        long previous = afterId;
        for (var i = 0; i < rows.Count; ++i)
        {
            var (id, name) = rows[i];
            if (id <= previous || name is null || name.Length > SqlServerSuppliers.NameLimit)
                throw new InvalidDataException("Invalid supplier page row.");
            previous = id;
            if (i < DirectoryPageSize && !string.IsNullOrWhiteSpace(name) &&
                name.Contains(search, StringComparison.CurrentCultureIgnoreCase))
                choices.Add(new(id, name, epoch));
        }
        // The extra row is a next-page signal, not an offered selection. Base
        // the cursor on the last consumed physical ID, even when a name is blank.
        return new(choices.AsReadOnly(), rows.Count > DirectoryPageSize ? rows[DirectoryPageSize - 1].Id : null);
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
            if (!reader.Read() || !choice.MatchesNative(SqlInteger.ReadInt64(reader, 0),reader.GetString(1)))
                throw new SqlWriteDependencyException("Supplier identity/name changed after selection.");
        if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Unexpected supplier evidence.");
    }
}
