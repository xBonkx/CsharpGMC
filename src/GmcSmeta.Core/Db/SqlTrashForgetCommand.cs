using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One reviewed irreversible discard of an independent trash
/// snapshot. No live document is changed; legacy protected-stage, archive
/// and legal-history safeguards remain in the common ForgetCore.</summary>
internal sealed class SqlTrashForgetCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_trash_forget";
    internal static bool IsTrashOnlyTarget(SqlWriteTarget target) =>
        target.Entity == SqlWriteEntity.Trash && target.Field == "snapshot";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;

    internal sealed record Original(SqlServerTrash.TrashEntry Entry, string Digest, Guid Epoch);
    private readonly Original original;
    private readonly SqlWriteScopePlan scope;

    private SqlTrashForgetCommand(string nonce, Original original, Guid operation, Guid session)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) ||
            original.Entry.Id <= 0 || original.Entry.Kind is not ("object" or "contract") ||
            string.IsNullOrWhiteSpace(original.Digest) || original.Epoch == Guid.Empty)
            throw new ArgumentException("Exact owned trash original required.");
        FixtureNonce = nonce;
        this.original = original;
        var target = new SqlWriteTarget(SqlWriteEntity.Trash, original.Entry.Id, "snapshot");
        Intent = new(operation, session, FixtureKind,
            [new(target, SqlWriteValue.From(original.Digest), SqlWriteValue.From(null))],
            protocolEpoch: original.Epoch);
        scope = new([
            new(new(SqlWriteEntity.Trash, original.Entry.Id, SqlWriteScopeRole.State), SqlWriteLockMode.Exclusive),
            SqlPlainPositionRead.FieldScope(target, SqlWriteLockMode.Exclusive)
        ]);
    }

    internal static SqlTrashForgetCommand CreateOwnedSchema32(string nonce, Original original,
        Guid operation, Guid session) => new(nonce, original, operation, session);

    internal static Task<Original> CaptureOwnedEntryAsync(string cs, string nonce,
        SqlServerTrash.TrashEntry displayed, Guid epoch, CancellationToken token = default, SqlWriteFeedCursor? shown = null) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            if (SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, shown).ProtocolEpoch != epoch)
                throw new SqlWriteDependencyException("Изменилось поколение протокола корзины.");
            using var record = SqlServerTrash.ReadStageRestoreRecord(conn, tx, displayed.Id, token: ct, allowObject: true);
            if (!SqlServerTrash.SameTrashMetadata(record.Entry, displayed))
                throw new SqlWriteDependencyException("Запись корзины изменилась. Обновите список.");
            TrashRestoreSafety.ValidateForget(record.Document.RootElement, record.Entry.Kind);
            return new Original(record.Entry, record.Digest, epoch);
        }, token);

    private string Marker => $"S1:{Intent.OperationId:N}:trash:{original.Entry.Id}:{original.Digest}";

    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadReceiptValues(
        SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        VerifyTerminalForget(conn, tx, token);
        return new Dictionary<SqlWriteTarget, SqlWriteValue>
        { [Intent.Changes[0].Target] = SqlWriteValue.From(null) };
    }

    internal void VerifyTerminalForget(SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        // Absence alone is not proof: a different employee may have restored
        // or discarded the entry. Require our exact immutable journal marker.
        using var cmd = new SqlCommand("""
            SELECT COUNT_BIG(*) FROM dbo.change_log
            WHERE entity=N'trash' AND entity_id=@id AND action=N'forget'
              AND DATALENGTH(details)=DATALENGTH(@marker)
              AND CONVERT(varbinary(max),details)=CONVERT(varbinary(max),@marker)
              AND NOT EXISTS(SELECT 1 FROM dbo.trash WHERE id=@id);
            """, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = original.Entry.Id;
        cmd.Parameters.Add("@marker", SqlDbType.NVarChar, 200).Value = Marker;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        if (SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd, token)) != 1)
            throw new SqlWriteDependencyException("Не подтверждено окончательное удаление этой записи корзины.");
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact trash deletion intent required.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        using var record = SqlServerTrash.ReadStageRestoreRecord(conn, tx, original.Entry.Id,
            forWrite: true, allowObject: true);
        if (record.Digest != original.Digest || !SqlServerTrash.SameTrashMetadata(record.Entry, original.Entry))
            throw new SqlWriteDependencyException("Снимок корзины изменился после подтверждения.");
        if (!SqlServerTrash.ForgetCore(conn, tx, original.Entry.Id, record.Entry.Kind,
            record.Document.RootElement, Marker))
            throw new SqlWriteDependencyException("Запись корзины уже отсутствует.");
        // This receipt remains provisional until exact absence and our audit
        // marker are proved after recording it, in the same transaction.
        var change = intent.Changes[0];
        return new(intent, [new(change.Target, change.Expected, SqlWriteValue.From(null))]);
    }
}
