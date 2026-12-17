using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Owned attachment role changes and metadata-only removal.
/// Exact displayed rows and the primary set are checked in the same transaction.
/// Files on disk are never deleted by these operations.</summary>
internal sealed class SqlAttachmentMetadataCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_attachment_metadata";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    internal bool IsDelete => delete;

    private readonly long contractId, objectId;
    private readonly AttachmentReadbackOwner owner;
    private readonly long[] selected, affected;
    private readonly bool delete, signed, primary, includePrimary;
    private readonly SqlServerAttachments.Entry[] before, after;
    private readonly SqlWriteScopePlan scope;

    private SqlAttachmentMetadataCommand(string cs, string nonce, SqlServerAttachments.ScopedSnapshot original,
        IReadOnlyList<long> ids, bool delete, bool signed, bool primary, Guid operation, Guid session)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(ids);
        if (original.ContractId <= 0 || original.ObjectId <= 0 || original.Archived || original.Cursor.IsPartial)
            throw new SqlWriteDependencyException("Недоступен исходный документ вложений.");
        if (ids.Count == 0 || ids.Count > SqlWriteBinaryCodec.MaxItems || !delete && ids.Count != 1 ||
            primary && !signed)
            throw new ArgumentException("Некорректный выбор вложений.");
        selected = ids.OrderBy(id => id).ToArray();
        if (selected.Any(id => id <= 0) || selected.Distinct().Count() != selected.Length)
            throw new ArgumentException("Некорректный выбор вложений.");
        FixtureNonce = nonce;
        contractId = original.ContractId;
        objectId = original.ObjectId;
        owner = new(contractId, objectId, original.Cursor);
        this.delete = delete;
        this.signed = signed;
        includePrimary = !delete && signed;
        var chosen = selected.ToHashSet();
        before = original.Entries.Where(row => chosen.Contains(row.Id) || includePrimary && row.IsPrimary)
            .OrderBy(row => row.Id).ToArray();
        if (before.Select(row => row.Id).Distinct().Count() != before.Length ||
            before.Count(row => chosen.Contains(row.Id)) != selected.Length)
            throw new SqlWriteDependencyException("Выбранные вложения не совпадают с исходным списком.");
        affected = before.Select(row => row.Id).ToArray();
        if (delete)
            after = [];
        else
        {
            var row = before.Single(entry => entry.Id == selected[0]);
            if (signed && !Path.GetExtension(row.Path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Выберите PDF.");
            this.primary = signed && (primary || !before.Any(entry => entry.Role == "signed_contract" && entry.IsPrimary));
            // Preserve the established behavior: no automatic replacement after
            // removal or unmarking, and only explicit/automatic promotion resets peers.
            after = before.Select(entry => entry.Id == row.Id
                ? WithRole(entry, signed, this.primary)
                : this.primary ? entry with { IsPrimary = false,
                    Nulls = entry.Nulls & ~SqlServerAttachments.NullMetadata.IsPrimary } : entry).ToArray();
        }
        var target = new SqlWriteTarget(SqlWriteEntity.Contract, contractId, "attachments_metadata");
        Intent = new(operation, session, Kind,
            [new(target, Proof(before), Proof(after))],
            [new(new(SqlWriteEntity.Contract, contractId, "attachments_owner"), SqlWriteValue.From(objectId)),
             new(new(SqlWriteEntity.Contract, contractId, "attachments_selection"),
                 SqlWriteValue.From(SqlActSignatureCommand.Digest(selected))),
             new(new(SqlWriteEntity.Contract, contractId, "attachments_action"),
                 SqlWriteValue.From(delete ? "delete" : signed ? this.primary ? "primary" : "sign" : "unmark"))],
            protocolEpoch: original.Cursor.ProtocolEpoch);
        scope = SqlServerAttachments.MutationScope(objectId, contractId, target);
    }

    private static SqlServerAttachments.Entry WithRole(SqlServerAttachments.Entry entry, bool signed, bool promote)
    {
        // SQL preserves the existing BIT (including NULL) only for an already
        // signed row that is not being promoted.
        var keepPrimary = signed && !promote && entry.Role == "signed_contract";
        var overwritten = SqlServerAttachments.NullMetadata.Role |
            (keepPrimary ? SqlServerAttachments.NullMetadata.None : SqlServerAttachments.NullMetadata.IsPrimary);
        return entry with { Role = signed ? "signed_contract" : "",
            IsPrimary = signed && (promote || keepPrimary && entry.IsPrimary),
            Nulls = entry.Nulls & ~overwritten };
    }

    private static SqlWriteValue Proof(SqlServerAttachments.Entry[] entries) =>
        SqlWriteValue.From(entries.All(entry => entry.Nulls == SqlServerAttachments.NullMetadata.None)
            ? SqlActSignatureCommand.Digest(entries)
            : SqlActSignatureCommand.Digest(new { Entries = entries, Nulls = entries.Select(entry => (byte)entry.Nulls) }));

    internal static SqlAttachmentMetadataCommand CreateRole(string cs, string nonce,
        SqlServerAttachments.ScopedSnapshot original, long id, bool signed, bool primary, Guid operation, Guid session) =>
        new(cs, nonce, original, [id], false, signed, primary, operation, session);

    internal static SqlAttachmentMetadataCommand CreateDelete(string cs, string nonce,
        SqlServerAttachments.ScopedSnapshot original, IReadOnlyList<long> ids, Guid operation, Guid session) =>
        new(cs, nonce, original, ids, true, false, false, operation, session);

    internal bool MatchesReadback(SqlServerAttachments.ScopedSnapshot current, SqlWriteExecutionResult result)
    {
        SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId, Intent, result);
        if (current.ContractId != contractId || current.ObjectId != objectId)
            throw new SqlWriteDependencyException("Владелец списка вложений изменился.");
        if (current.Archived ||
            owner.Classify(current.ContractId, current.ObjectId, current.Cursor) != AttachmentReadbackOwner.Relation.SameHistory)
            return false;
        if (delete && current.AbsentDeleteOperation != Intent.OperationId)
            return false;
        var ids = affected.ToHashSet();
        return current.Entries.Where(row => ids.Contains(row.Id) || includePrimary && row.IsPrimary)
            .OrderBy(row => row.Id).SequenceEqual(after);
    }

    internal bool ReadConfirmedDeleteAbsence(SqlConnection conn, SqlTransaction tx, string nonce,
        SqlServerAttachments.ScopedSnapshot current, SqlWriteExecutionResult result, CancellationToken token)
    {
        _ = SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId, Intent, result);
        if (!delete || !string.Equals(nonce, FixtureNonce, StringComparison.Ordinal) || current.Archived ||
            owner.Classify(current.ContractId, current.ObjectId, current.Cursor) != AttachmentReadbackOwner.Relation.SameHistory)
            return false;
        // These are PK probes in the same Snapshot as the owner/feed read,
        // not locks or scans of other contracts. A reintroduced/moved ID
        // is not absence even if it is gone from the displayed document.
        foreach (var batch in selected.Chunk(200))
        {
            using var cmd = new SqlCommand("SELECT TOP (1) id FROM dbo.attachments WHERE id IN (" +
                string.Join(",", Enumerable.Range(0, batch.Length).Select(i => "@id" + i)) + ")", conn, tx);
            for (var i = 0; i < batch.Length; i++)
                cmd.Parameters.Add("@id" + i, System.Data.SqlDbType.BigInt).Value = batch[i];
            if (SqlReadCancellation.Scalar(cmd, token) is not null) return false;
        }
        token.ThrowIfCancellationRequested();
        return true;
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact attachment metadata intent required.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return scope;
    }

    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var context = SqlServerAttachments.ReadContext(conn, tx, contractId, ownedMutation: true);
        if (context.Archived || context.ObjectId != objectId)
            throw new SqlWriteDependencyException("Карточка или владелец вложений изменились.");
        var actualBefore = SqlServerAttachments.ReadMutationEntries(conn, tx, contractId, affected, includePrimary);
        if (!actualBefore.SequenceEqual(before))
            throw new SqlWriteDependencyException("Выбранные вложения или основной PDF изменились.");
        if (delete)
            SqlServerAttachments.ApplyDelete(conn, tx, contractId, selected);
        else
            SqlServerAttachments.ApplyRole(conn, tx, contractId, selected[0], signed, primary);
        // The receipt is provisional until the executor checks the native
        // selected rows and any primary peers after recording the journal.
        return new(intent, [new(intent.Changes.Single().Target, Proof(actualBefore), Proof(after))]);
    }

    internal void RequireActiveOwnerAfterWrite(SqlConnection conn, SqlTransaction tx)
    {
        var finalContext = SqlServerAttachments.ReadContext(conn, tx, contractId, ownedMutation: true);
        if (finalContext.Archived || finalContext.ObjectId != objectId)
            throw new SqlWriteDependencyException("Владелец вложений изменился после записи.");
        // The journal can reintroduce a deleted physical ID, including under another
        // owner. Use the same global PK-based proof as before, but after that DML.
        RequireExactAfter(conn, tx);
    }

    private void RequireExactAfter(SqlConnection conn, SqlTransaction tx)
    {
        var actualAfter = SqlServerAttachments.ReadMutationEntries(conn, tx, contractId, affected, includePrimary);
        if (!actualAfter.SequenceEqual(after))
            throw new InvalidDataException("SQL не подтвердил точные изменения вложений.");
    }
}
