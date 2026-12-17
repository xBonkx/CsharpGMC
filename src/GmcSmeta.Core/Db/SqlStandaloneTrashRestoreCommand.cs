using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Standalone object/KP restoration, with the original snapshot,
/// destination and detached source links fenced by the shared writer.</summary>
internal sealed class SqlStandaloneTrashRestoreCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_trash_restore";
    internal string FixtureNonce { get; }
    internal bool AffectsLiveContract(long id) => original.LinkedContracts.Contains(id);
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    internal sealed record Original(SqlServerTrash.TrashEntry Entry, string Digest, Guid Epoch,
        long ObjectId, long RootId, bool DestinationExists, long[] Contracts, long[] Agreements, long[] LinkedContracts);

    private readonly Original original;
    private readonly SqlWriteScopePlan scope;
    private string Marker => $" | S1:{Intent.OperationId:N}:trash:{original.Entry.Id}";

    private SqlStandaloneTrashRestoreCommand(string nonce, Original original, Guid operation, Guid session)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || original.Epoch == Guid.Empty ||
            original.Entry.Id <= 0 || original.Entry.Kind is not ("object" or "contract") ||
            original.ObjectId <= 0 || original.RootId <= 0 || string.IsNullOrWhiteSpace(original.Digest))
            throw new ArgumentException("Exact owned standalone restoration original required.");
        FixtureNonce = nonce;
        this.original = original with { Contracts = original.Contracts.ToArray(), Agreements = original.Agreements.ToArray(),
            LinkedContracts = original.LinkedContracts.ToArray() };
        var snapshot = new SqlWriteTarget(SqlWriteEntity.Trash, original.Entry.Id, "snapshot");
        var restored = new SqlWriteTarget(SqlWriteEntity.Object, original.ObjectId, "trash_restored");
        Intent = new(operation, session, FixtureKind,
            [new(snapshot, SqlWriteValue.From(original.Digest), SqlWriteValue.From(null)),
             new(restored, SqlWriteValue.From(null), SqlWriteValue.From(operation.ToString("N")))],
            [new(new(SqlWriteEntity.Trash, original.Entry.Id, "restore_original"),
                SqlWriteValue.From(Fingerprint(this.original)))], protocolEpoch: original.Epoch);
        var requests = new List<SqlWriteScopeRequest>
        {
            new(new(SqlWriteEntity.Trash, original.Entry.Id, SqlWriteScopeRole.State), SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.State),
                original.Entry.Kind == "contract" && original.DestinationExists ? SqlWriteLockMode.Shared : SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive),
            SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Trash, original.Entry.Id, "restore_original"), SqlWriteLockMode.Shared)
        };
        foreach (var id in original.Contracts.Concat(original.LinkedContracts).Distinct())
            foreach (var role in new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Identity, SqlWriteScopeRole.Membership })
                requests.Add(new(new(SqlWriteEntity.Contract, id, role), SqlWriteLockMode.Exclusive));
        foreach (var id in original.Agreements)
            foreach (var role in new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Identity, SqlWriteScopeRole.Membership })
                requests.Add(new(new(SqlWriteEntity.Agreement, id, role), SqlWriteLockMode.Exclusive));
        scope = new(requests.Concat(Intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
    }

    internal static SqlStandaloneTrashRestoreCommand CreateOwnedSchema32(string nonce, Original original,
        Guid operation, Guid session) => new(nonce, original, operation, session);

    private static string Fingerprint(Original value) => SqlActSignatureCommand.Digest(new
    {
        value.Entry.Id, value.Digest, value.Epoch, value.ObjectId, value.RootId,
        value.DestinationExists, value.Contracts, value.Agreements, value.LinkedContracts
    });

    private static Original Read(SqlConnection conn, SqlTransaction tx, SqlServerTrash.StageRestoreRecord record,
        Guid epoch, bool forWrite, CancellationToken token)
    {
        var entry = record.Entry;
        var root = record.Document.RootElement;
        TrashRestoreSafety.ValidateSnapshot(root, entry.Kind);
        long[] Ids(string section) => root.TryGetProperty(section, out var rows)
            ? rows.EnumerateArray().Select(row => row.GetProperty("id").GetInt64()).OrderBy(id => id).ToArray() : [];
        var contracts = Ids("contracts");
        var agreements = Ids("agreements");
        var links = Ids("kp_source_links");
        var objects = Ids("objects");
        var objectId = entry.Kind == "object" ? objects.Single() : root.GetProperty("contracts")[0].GetProperty("object_id").GetInt64();
        var rootId = entry.Kind == "object" ? objectId : contracts.Single();
        var destinationExists = false;
        if (entry.Kind == "contract")
        {
            using var cmd = new SqlCommand("SELECT archived FROM dbo.objects" +
                (forWrite ? " WITH (HOLDLOCK)" : "") + " WHERE id=@id", conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
            var archived = SqlReadCancellation.Scalar(cmd, token);
            destinationExists = archived is not null;
            if (destinationExists && archived is not false)
                throw new SqlWriteDependencyException("Восстановление в архивную карточку запрещено.");
            if (!destinationExists && links.Length != 0)
                throw new SqlWriteDependencyException("Исходный объект производных КП отсутствует.");
        }
        token.ThrowIfCancellationRequested();
        return new(entry, record.Digest, epoch, objectId, rootId, destinationExists, contracts, agreements, links);
    }

    internal static Task<Original> CaptureOwnedEntryAsync(string cs, string nonce,
        SqlServerTrash.TrashEntry displayed, Guid epoch, CancellationToken token = default, SqlWriteFeedCursor? shown = null) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            if (SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, shown).ProtocolEpoch != epoch)
                throw new SqlWriteDependencyException("Изменилось поколение протокола корзины.");
            using var record = SqlServerTrash.ReadStageRestoreRecord(conn, tx, displayed.Id, token: ct, allowObject: true);
            if (!SqlServerTrash.SameTrashMetadata(record.Entry, displayed))
                throw new SqlWriteDependencyException("Запись корзины изменилась. Обновите список.");
            return Read(conn, tx, record, epoch, false, ct);
        }, token);

    private long ReadRestoredId(SqlConnection conn, SqlTransaction tx, CancellationToken token) =>
        ReadRestoredId(conn, tx, token, out _);

    private long ReadRestoredId(SqlConnection conn, SqlTransaction tx, CancellationToken token, out long objectId)
    {
        // Match our own unique audit marker, never the latest similarly
        // named object. RestoreCore has already checked exact inserted rows.
        var isObject = original.Entry.Kind == "object";
        var join = isObject
            ? "JOIN dbo.objects o ON o.id=l.entity_id AND o.id=l.object_id WHERE o.archived=0 "
            : "JOIN dbo.contracts c ON c.id=l.entity_id AND c.id=l.contract_id AND c.object_id=l.object_id " +
              "JOIN dbo.objects o ON o.id=c.object_id WHERE c.kind=N'kp' AND c.stage_of IS NULL AND o.archived=0 " +
              "AND ((@existing=1 AND o.id=@object) OR (@existing=0 AND o.id<>@object)) ";
        using var cmd = new SqlCommand("SELECT TOP(2) l.entity_id,l.object_id FROM dbo.change_log l " + join +
            "AND l.entity=@kind AND l.action=N'restore' AND RIGHT(l.details,LEN(@marker)) COLLATE Latin1_General_100_BIN2=@marker " +
            "AND NOT EXISTS(SELECT 1 FROM dbo.trash WHERE id=@trash)", conn, tx);
        cmd.Parameters.Add("@kind", SqlDbType.NVarChar, 16).Value = original.Entry.Kind;
        cmd.Parameters.Add("@marker", SqlDbType.NVarChar, 100).Value = Marker;
        cmd.Parameters.Add("@trash", SqlDbType.BigInt).Value = original.Entry.Id;
        if (!isObject)
        {
            cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = original.ObjectId;
            cmd.Parameters.Add("@existing", SqlDbType.Bit).Value = original.DestinationExists;
        }
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!reader.Read()) throw new SqlWriteDependencyException("Нет подтверждённого ID восстановления.");
        var id = SqlInteger.ReadInt64(reader, 0);
        objectId = SqlInteger.ReadInt64(reader, 1);
        if (objectId <= 0 || id <= 0 || id == original.RootId || reader.Read() || reader.NextResult())
            throw new InvalidDataException("Неоднозначный ID восстановленной записи.");
        reader.Close();
        if (original.LinkedContracts.Length != 0)
        {
            // The common restore transaction repaired exactly these detached
            // links. A later peer change must not be presented as our result.
            var ids = string.Join(",", original.LinkedContracts.Select(link =>
                link.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            using var links = new SqlCommand(
                $"SELECT COUNT_BIG(*) FROM dbo.contracts WHERE id IN ({ids}) AND base_contract_id=@id AND object_id=@object",
                conn, tx);
            links.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            links.Parameters.Add("@object", SqlDbType.BigInt).Value = original.ObjectId;
            if (SqlInteger.RequireInt64(SqlReadCancellation.Scalar(links, token)) != original.LinkedContracts.Length)
                throw new SqlWriteDependencyException("Связи производных КП изменились после восстановления.");
        }
        return id;
    }

    private SqlWriteValue After(SqlWriteTarget target) => target.Entity == SqlWriteEntity.Trash
        ? SqlWriteValue.From(null) : SqlWriteValue.From(Intent.OperationId.ToString("N"));

    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadReceiptValues(
        SqlConnection conn, SqlTransaction tx, CancellationToken token)
        => ReadReceiptValues(conn, tx, token, out _, out _);

    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadReceiptValues(
        SqlConnection conn, SqlTransaction tx, CancellationToken token, out long objectId, out long? documentId)
    {
        var id = ReadRestoredId(conn, tx, token, out objectId);
        documentId = original.Entry.Kind == "contract" ? id : null;
        return Intent.Changes.ToDictionary(c => c.Target, c => After(c.Target));
    }

    internal Task<long> ReadConfirmedRestoredIdAsync(string cs, Guid owner, SqlWriteExecutionResult result)
    {
        _ = SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, FixtureNonce, (conn, tx, ct) =>
        {
            if (SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct).ProtocolEpoch != Intent.ProtocolEpoch)
                throw new SqlWriteDependencyException("Изменилось поколение протокола восстановления.");
            return ReadRestoredId(conn, tx, ct);
        }, default);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact standalone restore intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);
    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        using var record = SqlServerTrash.ReadStageRestoreRecord(conn, tx, original.Entry.Id, forWrite: true, allowObject: true);
        var current = Read(conn, tx, record, original.Epoch, true, default);
        if (Fingerprint(current) != Fingerprint(original))
            throw new SqlWriteDependencyException("Корзина или объект назначения изменились после подтверждения.");
        var restored = SqlServerTrash.RestoreCore(conn, tx, record,
            original.Entry.Kind == "contract" && original.DestinationExists ? original.ObjectId : null, intent.OperationId);
        if (restored.Kind != original.Entry.Kind || restored.Id != ReadRestoredId(conn, tx, default))
            throw new InvalidDataException("Не подтверждён восстановленный документ.");
        return new(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, After(c.Target))));
    }
}
