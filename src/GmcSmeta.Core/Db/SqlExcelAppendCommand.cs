using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Owned schema32 append-only candidate for an independent draft KP.
/// Reuses the existing SQL batch and the executor's transaction and journal.</summary>
internal sealed partial class SqlExcelAppendCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_excel_append";
    private const int MaxRows = 100_000;
    private const int MaxSections = 10_000;
    internal sealed record Original(SqlSectionIdentity Identity, string Digest);
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    private readonly Original original;
    private readonly IReadOnlyList<ExcelImportBlock> blocks;
    private readonly IReadOnlyList<string> keys;
    private readonly string payloadDigest;
    private readonly SqlWriteScopePlan scope;

    private sealed record Payload(IReadOnlyList<ExcelImportBlock> Blocks, IReadOnlyList<string> Keys, string Digest);
    private sealed record History(Guid PreviousOperation, bool Undo);
    private readonly Payload payload;
    private readonly History? history;
    internal bool RemovesImport => history?.Undo == true;

    private SqlExcelAppendCommand(string nonce, Original original, Payload payload, Guid operation, Guid owner,
        History? history = null)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || !Eligible(original.Identity) ||
            original.Digest.Length != 64 || original.Digest.Any(c => !Uri.IsHexDigit(c)))
            throw new SqlWriteDependencyException("Требуется исходный снимок независимого черновика КП.");
        FixtureNonce = nonce;
        this.original = original;
        this.payload = payload;
        this.history = history;
        blocks = payload.Blocks;
        keys = payload.Keys;
        payloadDigest = payload.Digest;
        var id = original.Identity.ContractId;
        var target = new SqlWriteTarget(SqlWriteEntity.Contract, id, "excel_append_operation");
        var expected = RemovesImport ? history!.PreviousOperation.ToString("N") : null;
        var desired = RemovesImport ? null : operation.ToString("N");
        Intent = new(operation, owner, FixtureKind,
            [new(target, SqlWriteValue.From(expected), SqlWriteValue.From(desired))],
            original.Identity.Dependencies().Concat([
                new(new(SqlWriteEntity.Contract, id, "excel_append_original"), SqlWriteValue.From(original.Digest)),
                new(new(SqlWriteEntity.Contract, id, "excel_append_payload"), SqlWriteValue.From(payloadDigest)),
                new(new(SqlWriteEntity.Contract, id, "excel_append_previous"), SqlWriteValue.From(history?.PreviousOperation.ToString("N")))
            ]), protocolEpoch: original.Identity.ProtocolEpoch);
        scope = new(original.Identity.IdentityScopes().Concat([
            new(new(SqlWriteEntity.Contract, id, SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Exclusive)
        ]));
    }

    private static Payload PreparePayload(string sourceFile, IReadOnlyList<ExcelImportBlock> submitted)
    {
        ArgumentNullException.ThrowIfNull(submitted);
        if (submitted.Count is < 1 or > MaxSections ||
            submitted.Sum(b => (long)b.PositionCount) > MaxRows ||
            submitted.Sum(b => (long)b.Sections.Count) > MaxSections)
            throw new SqlWriteDependencyException("Импорт превышает предел одного атомарного пакета.");
        _ = SqlServerExcelAppend.ValidateInput(sourceFile, submitted, default);
        // Snapshot the persisted fields once, then reuse the same private
        // immutable-by-ownership payload across Undo/Redo without a second copy.
        var blocks = Array.AsReadOnly(submitted.Select(CopyBlock).ToArray());
        var keys = SqlServerExcelAppend.ValidateInput(sourceFile, blocks, default);
        var digest = SqlActSignatureCommand.Digest(new
        {
            Keys = keys,
            Blocks = blocks.Select(b => new
            {
                b.Sheet, b.FirstRow, b.LastRow,
                Sections = b.Sections.Select(section => new { section.Name, section.Parent,
                    section.Heading, section.SourceNumber, section.Positions })
            })
        });
        return new(blocks, keys, digest);
    }

    private static bool Eligible(SqlSectionIdentity identity) =>
        identity.Schema32Fixture && !identity.Locked && identity.Kind == "kp" &&
        identity.StageOf is null && identity.BaseContractId is null && identity.AgreementId is null;

    internal static SqlExcelAppendCommand CreateOwnedSchema32(string nonce, Original original,
        string sourceFile, IReadOnlyList<ExcelImportBlock> blocks, Guid operation, Guid owner) =>
        new(nonce, original, PreparePayload(sourceFile, blocks), operation, owner);

    private static ExcelImportBlock CopyBlock(ExcelImportBlock source)
    {
        var block = new ExcelImportBlock { Sheet = source.Sheet, FirstRow = source.FirstRow, LastRow = source.LastRow };
        foreach (var section in source.Sections)
        {
            var copy = new ExcelImportSection { Name = section.Name, Parent = section.Parent,
                Heading = section.Heading, SourceNumber = section.SourceNumber };
            foreach (var position in section.Positions)
            {
                var root = CopyPosition(position);
                foreach (var child in position.Children) root.Children.Add(CopyPosition(child));
                copy.Positions.Add(root);
            }
            block.Sections.Add(copy);
        }
        return block;
    }

    private static ExcelImportPosition CopyPosition(ExcelImportPosition source)
    {
        var copy = new ExcelImportPosition
        {
            Number = source.Number, Name = source.Name, Unit = source.Unit,
            Quantity = source.Quantity, Price = source.Price, PurchasePrice = source.PurchasePrice,
            WorkPrice = source.WorkPrice, Note = source.Note, SourceRow = source.SourceRow
        };
        foreach (var pair in source.Extra) copy.Extra.Add(pair.Key, pair.Value);
        return copy;
    }

    internal static Original ReadOriginal(SqlConnection conn, SqlTransaction tx, long contractId,
        CancellationToken token = default)
    {
        var identity = SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, contractId, token);
        return ReadOriginal(conn, tx, identity, token);
    }

    internal static Original ReadOriginal(SqlConnection conn, SqlTransaction tx, SqlSectionIdentity identity,
        CancellationToken token)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn, tx, identity.ContractId, token);
        if (!Eligible(identity))
            throw new SqlWriteDependencyException("Добавление Excel пока доступно только для независимого черновика КП.");
        RequireIndependent(conn, tx, identity.ContractId, token);
        return new(identity, ExistingDigest(conn, tx, identity.ContractId, token));
    }

    private static void RequireIndependent(SqlConnection conn, SqlTransaction tx, long id, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var cmd = new SqlCommand("""
            IF EXISTS(SELECT 1 FROM dbo.contracts WHERE stage_of=@id OR base_contract_id=@id)
              OR EXISTS(SELECT 1 FROM dbo.acts WHERE contract_id=@id)
              OR EXISTS(SELECT 1 FROM dbo.systems s WHERE s.contract_id=@id AND (
                    s.stage_sys_src IS NOT NULL OR
                    EXISTS(SELECT 1 FROM dbo.systems child WHERE child.stage_sys_src=s.id) OR
                    EXISTS(SELECT 1 FROM dbo.systems child WHERE child.parent_id=s.id AND child.contract_id<>@id) OR
                    EXISTS(SELECT 1 FROM dbo.systems parent WHERE parent.id=s.parent_id AND parent.contract_id<>@id)))
              OR EXISTS(SELECT 1 FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                WHERE s.contract_id=@id AND (
                    p.stage_src IS NOT NULL OR
                    EXISTS(SELECT 1 FROM dbo.positions child WHERE child.stage_src=p.id) OR
                    EXISTS(SELECT 1 FROM dbo.positions parent WHERE parent.id=p.parent_id AND parent.system_id<>p.system_id) OR
                    EXISTS(SELECT 1 FROM dbo.positions child JOIN dbo.systems sy ON sy.id=child.system_id
                           WHERE child.parent_id=p.id AND sy.contract_id<>@id) OR
                    EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id) OR
                    EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id) OR
                    EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id) OR
                    EXISTS(SELECT 1 FROM dbo.shipment_lines sl WHERE sl.position_id=p.id)))
              THROW 51007,'Excel append requires an independent unlinked draft',1;
            """, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        try { cmd.ExecuteNonQuery(); }
        catch (SqlException ex) when (ex.Number == 51007)
        { throw new SqlWriteDependencyException("КП имеет связанные документы или позиции; этот маршрут S-01 пока не допущен."); }
        token.ThrowIfCancellationRequested();
    }

    // Compare the entire original document and only its relevant import
    // history. Exclusions are exact generated IDs, never a text-key wildcard.
    private static string ExistingDigest(SqlConnection conn, SqlTransaction tx, long id, CancellationToken token,
        long[]? excludeSections = null, long[]? excludeAudit = null)
    {
        var sections = excludeSections is null ? "" :
            " AND NOT EXISTS(SELECT 1 FROM OPENJSON(@sections) WITH (id bigint '$') n WHERE n.id=s.id)";
        var audit = excludeAudit is null ? "" :
            " AND NOT EXISTS(SELECT 1 FROM OPENJSON(@audit) WITH (id bigint '$') n WHERE n.id=l.id)";
        using var cmd = new SqlCommand("""
            SELECT c.* FROM dbo.contracts c WHERE c.id=@id;
            SELECT s.* FROM dbo.systems s WHERE s.contract_id=@id
            """ + sections + " ORDER BY s.id; " + """
            SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
            WHERE s.contract_id=@id
            """ + sections + " ORDER BY p.id; " + """
            SELECT l.* FROM dbo.change_log l
            WHERE l.contract_id=@id AND ((l.entity=N'contract' AND l.action IN
              (N'excel_append',N'excel_append_operation',N'excel_append_undo'))
              OR (l.entity=N'excel_append' AND l.action=N'undo_key'))
            """ + audit + " ORDER BY l.id;", conn, tx) { CommandTimeout = 180 };
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        if (excludeSections is not null) AddIds(cmd, "@sections", excludeSections);
        if (excludeAudit is not null) AddIds(cmd, "@audit", excludeAudit);
        return DigestRows(cmd, token);
    }

    private static string ImportedDigest(SqlConnection conn, SqlTransaction tx, long id,
        long[] sectionIds, CancellationToken token)
    {
        using var cmd = new SqlCommand("""
            SELECT s.* FROM dbo.systems s JOIN OPENJSON(@sections) WITH (id bigint '$') n ON n.id=s.id
            WHERE s.contract_id=@id ORDER BY s.id;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
            JOIN OPENJSON(@sections) WITH (id bigint '$') n ON n.id=s.id
            WHERE s.contract_id=@id ORDER BY p.id;
            """, conn, tx) { CommandTimeout = 180 };
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        AddIds(cmd, "@sections", sectionIds);
        return DigestRows(cmd, token);
    }

    private static void AddIds(SqlCommand cmd, string parameter, long[] ids) =>
        cmd.Parameters.Add(parameter, SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(ids);

    // Same streaming row framing as the existing stage-rest digest, without
    // retaining a second full Undo snapshot or workbook-sized JSON string.
    private static string DigestRows(SqlCommand cmd, CancellationToken token)
    {
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        using var sha = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write);
        var count = 0;
        do
        {
            stream.WriteByte(0x1e);
            var fields = new object[reader.FieldCount];
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if (++count > MaxRows * 2 + MaxSections + 1)
                    throw new SqlWriteDependencyException("Исходный состав КП превышает проверенный предел импорта.");
                reader.GetValues(fields);
                for (var i = 0; i < fields.Length; i++)
                    if (fields[i] is DBNull) fields[i] = null!;
                JsonSerializer.Serialize(stream, fields);
                stream.WriteByte(0x0a);
            }
        } while (reader.NextResult());
        stream.FlushFinalBlock();
        return Convert.ToHexString(sha.Hash!);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (!StringComparer.Ordinal.Equals(intent.RequestFingerprint, Intent.RequestFingerprint))
            throw new ArgumentException("Expected exact Excel append intent.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var id = original.Identity.ContractId;
        if (ReadOriginal(conn, tx, id) != original)
            throw new SqlWriteDependencyException("Исходное КП изменилось; повторите импорт после обновления.");

        if (RemovesImport) return RemoveExactOwnImport(conn, tx);
        if (history is not null)
        {
            var undone = ReadMarker(conn, tx, history.PreviousOperation, undo: true, default);
            VerifyUndone(conn, tx, undone.Proof, history.PreviousOperation, default);
        }
        SqlServerExcelAppend.ApplyInTransaction(conn, tx, id, blocks, keys, default, scopedUndoKeys: true);
        var sections = ReadIds(conn, tx, "SELECT id FROM #excel_sections ORDER BY id", SectionCount);
        var positions = ReadIds(conn, tx, "SELECT id FROM #excel_ids UNION ALL SELECT id FROM #excel_child_ids ORDER BY id", PositionCount);
        var logs = ReadIds(conn, tx, "SELECT id FROM #excel_append_logs ORDER BY id", keys.Count);
        var proof = new Proof(sections, positions, logs, ImportedDigest(conn, tx, id, sections, default), []);
        var marker = WriteAndVerifyMarker(conn, tx, proof);
        // Neither the marker nor the audit triggers may modify the new graph
        // or the original document. Check native data after all business DML.
        SqlServerExcelPositionBatch.Verify(conn, tx, default);
        SqlServerExcelAppend.VerifyNewAudit(conn, tx, id, original.Identity.ObjectId, keys.Count);
        RequireIndependent(conn, tx, id);
        VerifyLive(conn, tx, proof, default);
        if (SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, id) != original.Identity ||
            ExistingDigest(conn, tx, id, default, sections, [.. logs, marker]) != original.Digest)
            throw new DBConcurrencyException("Добавление Excel изменило исходный документ.");
        return ExactReceipt();
    }

    private SqlWriteReceipt ExactReceipt() => new(Intent,
        Intent.Changes.Select(change => new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired)));

    internal SqlExcelAppendCommand CreateInverse(Guid owner, SqlWriteExecutionResult result, Guid operation,
        Original displayed, bool undo)
    {
        _ = SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
        if (operation == Intent.OperationId || operation == history?.PreviousOperation || undo == RemovesImport ||
            !Eligible(displayed.Identity) || displayed.Identity.ContractId != original.Identity.ContractId ||
            displayed.Identity.ObjectId != original.Identity.ObjectId ||
            displayed.Identity.ProtocolEpoch != original.Identity.ProtocolEpoch)
            throw new SqlWriteDependencyException("Требуется подтверждённая собственная операция и текущий снимок КП.");
        return new(FixtureNonce, displayed, payload, operation, owner, new(Intent.OperationId, undo));
    }

    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadReceiptValues(
        SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        var marker = ReadMarker(conn, tx, Intent.OperationId, RemovesImport, token);
        if (RemovesImport) VerifyUndone(conn, tx, marker.Proof, Intent.OperationId, token);
        else VerifyLive(conn, tx, marker.Proof, token);
        return Intent.Changes.ToDictionary(change => change.Target, change => change.Desired);
    }
}
