using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Owned schema32 metadata registration. File publication stays outside SQL.
/// Uses the same DML and primary-PDF rule as the ordinary writer.
/// Only the fixture owner may submit; no legacy revision or fallback.</summary>
internal sealed class SqlAttachmentRegisterCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_attachment_register";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;

    internal sealed record FileProof(string Name, string Path, long Size, string Role, bool Primary, string Note);
    private readonly long contractId, objectId;
    private readonly string objectFolder;
    private readonly SqlServerAttachments.NewFile[] files;
    private readonly bool signed;
    private readonly string folder;
    private readonly long[] primaryIds;
    private readonly FileProof[] expected;
    private readonly SqlWriteScopePlan scope;
    private readonly AttachmentReadbackOwner owner;
    private SqlServerAttachments.RegistrationAudit[]? provisionalAudit;
    private SqlServerAttachments.RegistrationAudit[]? verifiedAudit;

    private SqlAttachmentRegisterCommand(string cs, string nonce, SqlServerAttachments.ScopedSnapshot original,
        IReadOnlyList<SqlServerAttachments.NewFile> files, bool signed, Guid operation, Guid session)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(files);
        if (original.ContractId <= 0 || original.ObjectId <= 0 || original.Archived || original.Cursor.IsPartial)
            throw new SqlWriteDependencyException("Недоступен исходный документ вложений.");
        FixtureNonce = nonce;
        contractId = original.ContractId;
        objectId = original.ObjectId;
        objectFolder = original.Folder;
        owner = new(contractId, objectId, original.Cursor);
        this.files = files.ToArray();
        this.signed = signed;
        SqlServerAttachments.ValidateRegistration(this.files, signed);
        _ = SqlWriteGeneratedIds.PayloadBytes(this.files.Length);
        folder = SqlServerAttachments.StorageFolder(cs, original.ContractId, original.Folder);
        foreach (var file in this.files)
        {
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(file.Path)), folder, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Файл находится вне папки выбранного документа.");
        }
        primaryIds = signed ? SqlServerAttachments.SignedPrimaryIds(original).ToArray() : [];
        expected = this.files.Select((file, i) => new FileProof(file.Name, file.Path, file.Size,
            signed ? "signed_contract" : "", signed && primaryIds.Length == 0 && i == 0, "")).ToArray();
        var target = Target("attachments_register");
        Intent = new(operation, session, Kind,
            [new(target, SqlWriteValue.From(null), SqlWriteValue.From(SqlActSignatureCommand.Digest(expected)))],
            [new(Target("attachments_owner"), SqlWriteValue.From(original.ObjectId)),
             new(Target("attachments_folder"), SqlWriteValue.From(original.Folder)),
             new(Target("attachments_primary"), SqlWriteValue.From(SqlActSignatureCommand.Digest(primaryIds)))],
            protocolEpoch: original.Cursor.ProtocolEpoch);
        scope = SqlServerAttachments.MutationScope(objectId, contractId, target, readsFolder: true);
    }

    private SqlWriteTarget Target(string field) => new(SqlWriteEntity.Contract, contractId, field);

    internal static SqlAttachmentRegisterCommand CreateOwnedSchema32(string cs, string nonce,
        SqlServerAttachments.ScopedSnapshot original, IReadOnlyList<SqlServerAttachments.NewFile> files,
        bool signed, Guid operation, Guid session) => new(cs, nonce, original, files, signed, operation, session);

    // The transaction's receipt proves its historical outcome. A later peer
    // may legitimately change the rows, so a mismatch is reported, not replayed.
    internal bool MatchesReadback(SqlServerAttachments.ScopedSnapshot current, SqlWriteExecutionResult result)
    {
        var receipt = SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId, Intent, result);
        if (current.ContractId != contractId || current.ObjectId != objectId)
            throw new SqlWriteDependencyException("Владелец списка вложений изменился.");
        if (owner.Classify(current.ContractId, current.ObjectId, current.Cursor) != AttachmentReadbackOwner.Relation.SameHistory || current.Archived ||
            !string.Equals(current.Folder, objectFolder, StringComparison.Ordinal))
            return false;
        var ids = DecodeConfirmedReadbackIds(current.RegistrationIdentity, receipt, Intent, FixtureNonce, expected.Length);
        if (ids is null) return false;
        if (signed && !SqlServerAttachments.SignedPrimaryIds(current).SequenceEqual(
                primaryIds.Length == 0 ? new[] { ids[0] } : primaryIds))
            return false;
        // Historical/reconstructed v1 receipts retain their original scope:
        // the durable ordinal→ID payload and FileProof are unchanged. For the
        // live command, direct and journal ACKs also carry the local terminal proof.
        return RowsMatchGeneratedIds(current.Entries, ids, expected, Volatile.Read(ref verifiedAudit));
    }

    internal static long[]? DecodeConfirmedReadbackIds(byte[]? payload, SqlWriteReceipt confirmed,
        SqlWriteIntent intent, string nonce, int expectedCount)
    {
        if (payload is null || confirmed.GeneratedIdentity is { } emitted && !emitted.AsSpan().SequenceEqual(payload))
            return null;
        try { return SqlWriteGeneratedIds.Decode(payload, intent, nonce, expectedCount); }
        catch (InvalidDataException)
        {
            // The independently confirmed receipt proves historical COMMIT,
            // not the IDs in a malformed supplementary map. Publish the
            // fresh list as unverified, without inferring which rows are ours.
            return null;
        }
    }

    internal static bool RowsMatchGeneratedIds(IReadOnlyList<SqlServerAttachments.Entry> rows, long[] ids, FileProof[] expected,
        SqlServerAttachments.RegistrationAudit[]? audit = null)
    {
        if (ids.Length != expected.Length || audit is not null && audit.Length != ids.Length) return false;
        var offsets = new Dictionary<long, int>(ids.Length);
        for (var i = 0; i < ids.Length; i++) offsets.Add(ids[i], i);
        foreach (var row in rows)
        {
            if (!offsets.Remove(row.Id, out var ordinal)) continue;
            // Apply reads these fields as non-null. Display defaults are not SQL proof.
            const SqlServerAttachments.NullMetadata proven = SqlServerAttachments.NullMetadata.Note |
                SqlServerAttachments.NullMetadata.Role | SqlServerAttachments.NullMetadata.IsPrimary;
            if ((row.Nulls & proven) != 0 || audit is not null && !audit[ordinal].Matches(row)) return false;
            if (new FileProof(row.Name, row.Path, row.Size, row.Role, row.IsPrimary, row.Note) != expected[ordinal])
                return false;
        }
        return offsets.Count == 0;
    }

    internal byte[]? ReadConfirmedIdentity(SqlConnection conn, SqlTransaction tx, string nonce,
        SqlServerAttachments.ScopedSnapshot snapshot, SqlWriteExecutionResult result, CancellationToken token)
    {
        _ = SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId, Intent, result);
        if (!string.Equals(nonce, FixtureNonce, StringComparison.Ordinal) ||
            snapshot.ContractId != contractId || snapshot.ObjectId != objectId ||
            owner.Classify(snapshot.ContractId, snapshot.ObjectId, snapshot.Cursor) != AttachmentReadbackOwner.Relation.SameHistory)
            return null;
        return SqlWriteGeneratedIds.Read(conn, tx, Intent, expected.Length, token);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact attachment registration intent required.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return scope;
    }

    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var context = SqlServerAttachments.ReadContext(conn, tx, contractId, requireGeneratedIdentity: true, ownedMutation: true);
        if (context.Archived || context.ObjectId != objectId ||
            !string.Equals(context.Folder, objectFolder, StringComparison.Ordinal))
            throw new SqlWriteDependencyException("Карточка, владелец или папка вложений изменились.");
        if (!signed) return;
        using var cmd = new SqlCommand(SqlServerAttachments.SignedPrimaryIdsSql(" WITH (HOLDLOCK)"), conn, tx);
        cmd.Parameters.Add("@c", SqlDbType.BigInt).Value = contractId;
        using var reader = cmd.ExecuteReader();
        SqlServerAttachments.RequireSignedPrimaryIds(reader, primaryIds);
    }

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var audit = new SqlServerAttachments.RegistrationAudit[expected.Length];
        var ordinal = 0;
        var ids = SqlServerAttachments.ApplyRegistration(conn, tx, contractId, files, signed, folder,
            stamp => audit[ordinal++] = stamp);
        if (ids.Length != expected.Length || ordinal != ids.Length ||
            ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Length)
            throw new InvalidDataException("Неверные ID зарегистрированных вложений.");
        provisionalAudit = audit;
        var change = intent.Changes.Single();
        return new(intent, [new(change.Target, SqlWriteValue.From(null),
            SqlWriteValue.From(SqlActSignatureCommand.Digest(expected)))])
        { GeneratedIdentity = SqlWriteGeneratedIds.Encode(intent, FixtureNonce, ids) };
    }

    internal void VerifyTerminalRegistration(SqlConnection conn, SqlTransaction tx, SqlWriteReceipt receipt)
    {
        var ids = SqlWriteGeneratedIds.Decode(receipt.GeneratedIdentity ??
            throw new InvalidDataException("Нет подтверждения ID зарегистрированных вложений."),
            Intent, FixtureNonce, expected.Length);
        var audit = provisionalAudit;
        if (audit is null || !audit.Select(stamp => stamp.Id).SequenceEqual(ids))
            throw new InvalidDataException("Нет исходного аудита зарегистрированных вложений.");
        // Prove the provisional receipt after business DML and the journal INSERT.
        // Chunk only reads, not the transaction or user operation.
        const int rowsPerRead = 200;
        var actual = new FileProof[ids.Length];
        for (var start = 0; start < ids.Length; start += rowsPerRead)
        {
            var count = Math.Min(rowsPerRead, ids.Length - start);
            var offsets = new Dictionary<long, int>(count);
            using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
            cmd.Parameters.Add("@c", SqlDbType.BigInt).Value = contractId;
            for (var i = 0; i < count; i++)
            {
                offsets.Add(ids[start + i], start + i);
                cmd.Parameters.Add("@id" + i, SqlDbType.BigInt).Value = ids[start + i];
            }
            cmd.CommandText = "SELECT id,name,path,size,role,is_primary,note,added_by,added_at FROM dbo.attachments WHERE contract_id=@c AND id IN (" +
                string.Join(",", Enumerable.Range(0, count).Select(i => "@id" + i)) + ")";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (!offsets.Remove(SqlInteger.ReadInt64(reader, 0), out var offset))
                    throw new InvalidDataException("Неожиданный ID вложения.");
                actual[offset] = new(reader.GetString(1), reader.GetString(2), SqlInteger.ReadInt64(reader, 3),
                    reader.GetString(4), reader.GetBoolean(5), reader.GetString(6));
                if (SqlServerAttachments.ReadRegistrationAudit(reader, 7, 8) != audit[offset])
                    throw new InvalidDataException("SQL не подтвердил точного автора или дату вложения.");
            }
            if (offsets.Count != 0 || reader.NextResult())
                throw new InvalidDataException("Неполная регистрация вложений.");
        }
        if (!actual.SequenceEqual(expected))
            throw new InvalidDataException("SQL не подтвердил точные данные вложений.");
        if (signed)
        {
            // Preserve the complete prior signed-primary set, not just the
            // flags of the newly inserted files.
            using var primary = new SqlCommand(SqlServerAttachments.SignedPrimaryIdsSql(" WITH (HOLDLOCK)"), conn, tx);
            primary.Parameters.Add("@c", SqlDbType.BigInt).Value = contractId;
            using var reader = primary.ExecuteReader();
            SqlServerAttachments.RequireSignedPrimaryIds(reader,
                primaryIds.Length == 0 ? new[] { ids[0] } : primaryIds);
        }
        var finalContext = SqlServerAttachments.ReadContext(conn, tx, contractId, ownedMutation: true);
        if (finalContext.Archived || finalContext.ObjectId != objectId ||
            !string.Equals(finalContext.Folder, objectFolder, StringComparison.Ordinal))
            throw new SqlWriteDependencyException("Карточка, владелец или папка вложений изменились после записи.");
        // The confirmation still requires the transaction's own ACK. Keep
        // these exact fields for the same command even if that ACK is lost.
        if (Interlocked.CompareExchange(ref verifiedAudit, audit, null) is { } earlier &&
            !earlier.SequenceEqual(audit))
            throw new InvalidDataException("Аудит этой операции вложений уже закреплён.");
        provisionalAudit = null;
    }
}
